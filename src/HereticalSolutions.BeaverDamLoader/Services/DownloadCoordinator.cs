using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using HereticalSolutions.BeaverDamLoader.Models;
using HereticalSolutions.BeaverDamLoader.Persistence;

using HereticalSolutions.Networking.FileTransfer;

namespace HereticalSolutions.BeaverDamLoader.Services
{
	/// <summary>
	/// The only product service permitted to call <see cref="ITransferClient"/> start, control or
	/// discovery operations (spec 8). It owns the stable catalog identity, correlates engine job
	/// ids to it, marshals engine events onto the UI thread, serialises conflicting per-item
	/// commands, and persists structural change immediately while throttling progress writes.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Correlation discipline (spec 6.2): the engine assigns job ids itself and may publish
	/// snapshots before <c>BeginAsync</c> or <c>ResumePersistedAsync</c> returns that id, because
	/// the client wires the snapshot publisher before dispatching the runner. So a stable record
	/// is created and saved, and a pending registration keyed on the normalized absolute
	/// destination, is installed <em>before</em> the start call. An arriving snapshot with an
	/// unknown job id resolves through that mapping; the returned id then confirms it. Awaiting
	/// the start call before subscribing or mapping would orphan those early snapshots.
	/// </para>
	/// <para>
	/// Runtime job ids are process-local and are never persisted; the stable <c>DownloadId</c>
	/// survives retry, resume and restart (spec 4.1).
	/// </para>
	/// </remarks>
	public sealed class DownloadCoordinator : IDownloadService, IDisposable
	{
		private readonly object correlationSync = new object();

		private readonly object pendingSync = new object();

		private readonly ILocalCatalogStore catalogStore;

		private readonly ICheckpointInspector inspector;

		private readonly IUiDispatcher dispatcher;

		private readonly IClock clock;

		private readonly DownloadCoordinatorOptions options;

		private readonly Func<FileTransferSettings, ITransferClient> clientFactory;

		private readonly List<CatalogEntry> entries = new List<CatalogEntry>();

		private readonly Dictionary<string, Guid> downloadByDestination =
			new Dictionary<string, Guid>(DestinationNormalizer.Comparer);

		private readonly Dictionary<string, Guid> downloadByJobId =
			new Dictionary<string, Guid>(StringComparer.Ordinal);

		private readonly Dictionary<Guid, string> jobIdByDownload = new Dictionary<Guid, string>();

		private readonly HashSet<Guid> pendingStarts = new HashSet<Guid>();

		private readonly Dictionary<Guid, SemaphoreSlim> commandLocks = new Dictionary<Guid, SemaphoreSlim>();

		private Dictionary<Guid, TransferSnapshot> pendingSnapshots =
			new Dictionary<Guid, TransferSnapshot>();

		private readonly Dictionary<Guid, ETransferStatus> lastObservedStatus =
			new Dictionary<Guid, ETransferStatus>();

		private ITransferClient client;

		private Timer? coalesceTimer;

		private Timer? progressWriteTimer;

		private bool coalesceScheduled;

		private bool shuttingDown;

		private bool disposed;

		private bool catalogBlockedNotified;

		private DateTimeOffset lastCatalogWriteUtc = DateTimeOffset.MinValue;

		private bool catalogProgressDirty;

		private FileTransferSettings? pendingSettings;

		private long orphanedSnapshots;

		private int deferredInterrupted;

		private readonly SemaphoreSlim importGate = new SemaphoreSlim(1, 1);

		/// <summary>Raises when the visible rows changed, always on the UI thread.</summary>
		public event EventHandler<IReadOnlyList<CatalogEntry>>? EntriesChanged;

		/// <summary>Raises an in-app notification, always on the UI thread.</summary>
		public event EventHandler<CatalogNotification>? Notified;

		/// <summary>Creates a coordinator over an already-constructed engine client.</summary>
		/// <param name="client">The transfer engine. Subscribed to before any start call.</param>
		/// <param name="clientFactory">Builds a replacement client when engine settings are applied.</param>
		/// <param name="catalogStore">Where the catalog is persisted.</param>
		/// <param name="inspector">Reads and interprets checkpoint artifacts.</param>
		/// <param name="dispatcher">Marshals engine events onto the UI thread.</param>
		/// <param name="clock">Time source.</param>
		/// <param name="options">Coalescing and startup policy.</param>
		public DownloadCoordinator(
			ITransferClient client,
			Func<FileTransferSettings, ITransferClient> clientFactory,
			ILocalCatalogStore catalogStore,
			ICheckpointInspector inspector,
			IUiDispatcher dispatcher,
			IClock clock,
			DownloadCoordinatorOptions options)
		{
			this.client = client ?? throw new ArgumentNullException(nameof(client));
			this.clientFactory = clientFactory ?? throw new ArgumentNullException(nameof(clientFactory));
			this.catalogStore = catalogStore ?? throw new ArgumentNullException(nameof(catalogStore));
			this.inspector = inspector ?? throw new ArgumentNullException(nameof(inspector));
			this.dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
			this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
			this.options = options ?? throw new ArgumentNullException(nameof(options));

			// Subscription happens at construction, long before any start call, so no snapshot
			// can be missed (spec 6.2).
			this.client.SnapshotChanged += OnSnapshotChanged;
		}

		/// <summary>True when no job is queued, probing, downloading, paused, finalizing or verifying.</summary>
		public bool IsIdle
		{
			get
			{
				lock (correlationSync)
				{
					if (pendingStarts.Count > 0)
						return false;

					foreach (CatalogEntry entry in entries)
					{
						if (entry.Presentation.OccupiesDestination
							|| DownloadLifecycle.IsLiveState(entry.Record.LastKnownLifecycle))
						{
							return false;
						}
					}
				}

				return true;
			}
		}

		/// <summary>True when engine settings can be applied without disturbing a runner.</summary>
		public bool CanApplyEngineSettings => IsIdle;

		/// <inheritdoc/>
		public EStartupResumePolicy StartupResumePolicy
		{
			get => options.StartupResumePolicy;
			set => options.StartupResumePolicy = value;
		}

		/// <summary>Number of snapshots that could not be correlated. Diagnostics only.</summary>
		public long OrphanedSnapshots => Interlocked.Read(ref orphanedSnapshots);

		/// <summary>The current rows, in catalog order. Read on the UI thread.</summary>
		public IReadOnlyList<CatalogEntry> Entries
		{
			get
			{
				EnsureUiThread();

				return entries.ToList();
			}
		}

		/// <summary>Looks one row up by stable identity. Read on the UI thread.</summary>
		public CatalogEntry? Find(Guid downloadId)
		{
			EnsureUiThread();

			return entries.FirstOrDefault(e => e.DownloadId == downloadId);
		}

		/// <summary>The engine client, for diagnostics and read-only snapshot queries.</summary>
		public ITransferClient Client => client;

		/// <summary>True when the catalog is unreadable and writes are paused (spec 4.4).</summary>
		public bool IsBlocked => catalogStore.IsBlocked;

		/// <summary>
		/// The process-local runtime job id currently bound to a stable identity, or null when the
		/// item has no runner in this process. Job ids are never persisted (spec 4.1).
		/// </summary>
		public string? TryJobId(Guid downloadId)
		{
			lock (correlationSync)
			{
				return jobIdByDownload.TryGetValue(downloadId, out string? jobId) ? jobId : null;
			}
		}

		/// <summary>
		/// Adds or replaces a row from a non-engine source: the catalog at startup, or an explicit
		/// checkpoint import. The record is reconciled against the disk and its destination
		/// mapping is refreshed, so the stable identity is the only thing callers must supply.
		/// </summary>
		public CatalogEntry AdoptRecord(DownloadRecord record, ArtifactInspection? inspection)
		{
			if (record == null)
				throw new ArgumentNullException(nameof(record));

			return MutateOnUiValue(() =>
			{
				ArtifactInspection evidence = inspection ?? inspector.Inspect(record);

				CatalogEntry entry;

				lock (correlationSync)
				{
					int index = entries.FindIndex(e => e.DownloadId == record.DownloadId);

					entry = new CatalogEntry(record, null, evidence);

					if (index >= 0)
						entries[index] = entry;
					else
						entries.Add(entry);

					downloadByDestination[record.DestinationKey] = record.DownloadId;
				}

				// Adoption is a structural catalog change (startup load or explicit import), so
				// the UI must see it rather than waiting for the next snapshot.
				RaiseChanged(entry);

				return entry;
			});
		}

		// ------------------------------------------------------------------
		// Startup and shutdown
		// ------------------------------------------------------------------

		/// <summary>
		/// Loads the catalog, marks records a previous process left live as product-owned
		/// <see cref="EDownloadLifecycle.Interrupted"/>, reconciles every row against the disk,
		/// and optionally auto-resumes valid interrupted ranged items (spec 6.5).
		/// </summary>
		public async Task<StartupOutcome> StartupAsync(CancellationToken ct = default)
		{
			EnsureUiThread();

			CatalogLoadResult loaded = catalogStore.Load();

			var records = new List<DownloadRecord>(loaded.Records);

			int markedInterrupted = 0;

			foreach (DownloadRecord record in records)
			{
				// A record cannot have a runner from a previous process, so any live lifecycle
				// in the catalog is stale and must be reconciled, never trusted as active.
				if (DownloadLifecycle.IsLiveState(record.LastKnownLifecycle))
				{
					record.LastKnownLifecycle = EDownloadLifecycle.Interrupted;

					record.UpdatedUtc = clock.UtcNow;

					markedInterrupted++;
				}
			}

			entries.Clear();

			lock (correlationSync)
			{
				downloadByDestination.Clear();
			}

			foreach (DownloadRecord record in records)
				AdoptRecord(record, null);

			if (loaded.BlocksWrites)
			{
				Raise(new CatalogNotification(
					ENotificationSeverity.Error,
					"The download catalog could not be read and has not been overwritten.",
					loaded.Detail));

				catalogBlockedNotified = true;
			}
			else if (loaded.Outcome == ECatalogLoadOutcome.RecoveredFromBackup)
			{
				Raise(new CatalogNotification(
					ENotificationSeverity.Warning,
					"The catalog was damaged, so the previous valid generation was restored.",
					loaded.Detail));

				PersistNow();
			}
			else if (markedInterrupted > 0)
			{
				// Lifecycle rewriting is structural, so it is written immediately.
				PersistNow();
			}

			var autoResumed = new List<Guid>();

			if (options.StartupResumePolicy == EStartupResumePolicy.AutomaticResumable
				&& !loaded.BlocksWrites)
			{
				// Only valid interrupted ranged items: never Stream, never a missing file, never
				// an unreadable or inconsistent checkpoint (spec 6.5).
				List<CatalogEntry> candidates = entries
					.Where(e =>
						e.Record.LastKnownLifecycle == EDownloadLifecycle.Interrupted
						&& e.Record.LastKnownMode != EAcquisitionMode.Stream
						&& e.Presentation.ResumeCapability == EResumeCapability.PersistedResume)
					.ToList();

				foreach (CatalogEntry candidate in candidates)
				{
					ct.ThrowIfCancellationRequested();

					CommandResult result = await ResumeAsync(candidate.DownloadId, ct);

					if (result.Succeeded)
						autoResumed.Add(candidate.DownloadId);
				}

				if (candidates.Count > 0)
				{
					Raise(new CatalogNotification(
						autoResumed.Count == candidates.Count
							? ENotificationSeverity.Success
							: ENotificationSeverity.Warning,
						"Automatic resume started " + autoResumed.Count + " of " +
							candidates.Count + " interrupted downloads."));
				}
			}

			return new StartupOutcome(
				loaded.Outcome,
				entries.Count,
				markedInterrupted,
				autoResumed.Count,
				loaded.Detail,
				loaded.EvidencePaths);
		}

		/// <summary>
		/// Coordinates process teardown so process exit cannot bypass a catalog save or client
		/// disposal, and so the UI thread is never blocked waiting on itself (spec 6.5).
		/// </summary>
		/// <remarks>
		/// Phase one runs on the calling thread and is pure in-memory work: coalesced progress
		/// lands, engine events detach, and rows a live process owned are marked
		/// <see cref="EDownloadLifecycle.Interrupted"/>. Phase two runs off the UI thread and does
		/// the slow part — disposing the engine, which aborts runners and flushes resumable
		/// checkpoints — then reconciles those rows against the disk, writes the catalog, and
		/// <em>posts</em> the refreshed rows. Posting rather than invoking is deliberate: an
		/// <c>Invoke</c> here would block the closing UI thread, which is already awaiting this
		/// call, and deadlock the shutdown.
		/// </remarks>
		public Task ShutdownAsync(CancellationToken ct = default)
		{
			IReadOnlyList<DownloadRecord> marked = BeginTeardown();

			return Task.Run(() => CompleteTeardown(marked, notify: true), ct);
		}

		/// <inheritdoc/>
		/// <remarks>
		/// A synchronous safety net for hosts that cannot await. It performs both phases on the
		/// calling thread, so the composition root prefers <see cref="ShutdownAsync"/> and only
		/// uses disposal as a last resort.
		/// </remarks>
		public void Dispose()
		{
			if (disposed)
				return;

			disposed = true;

			IReadOnlyList<DownloadRecord> marked = BeginTeardown();

			CompleteTeardown(marked, notify: false);
		}

		private IReadOnlyList<DownloadRecord> BeginTeardown()
		{
			lock (correlationSync)
			{
				if (shuttingDown)
					return Array.Empty<DownloadRecord>();

				shuttingDown = true;
			}

			// Land anything already coalesced so the final save carries the last progress.
			ApplyPendingSnapshots();

			client.SnapshotChanged -= OnSnapshotChanged;

			coalesceTimer?.Dispose();

			coalesceTimer = null;

			progressWriteTimer?.Dispose();

			progressWriteTimer = null;

			int interrupted = 0;

			List<DownloadRecord> marked;

			lock (correlationSync)
			{
				for (int i = 0; i < entries.Count; i++)
				{
					CatalogEntry entry = entries[i];

					if (!DownloadLifecycle.IsLiveState(entry.Record.LastKnownLifecycle))
						continue;

					DownloadRecord record = entry.Record.Clone();

					// Engine shutdown aborts runners; this is not a user pause, so the row is
					// recorded as interrupted and reconciled at the next startup (spec 6.5).
					record.LastKnownLifecycle = EDownloadLifecycle.Interrupted;
					record.UpdatedUtc = clock.UtcNow;

					entries[i] = new CatalogEntry(record, null, null);

					interrupted++;
				}

				marked = entries.Select(e => e.Record).ToList();
			}

			deferredInterrupted = interrupted;

			return marked;
		}

		private void CompleteTeardown(IReadOnlyList<DownloadRecord> marked, bool notify)
		{
			// A second shutdown request is a no-op: BeginTeardown returned nothing because the
			// engine had already been taken down.
			if (marked.Count == 0)
				return;

			string? disposeFailure = null;

			try
			{
				client.Dispose();
			}
			catch (Exception ex)
			{
				disposeFailure = ex.Message;
			}

			// Inspection is plain IO over the now-flushed checkpoints and never touches observable
			// UI state, so it is safe off the UI thread.
			List<CatalogEntry> refreshed = new List<CatalogEntry>(marked.Count);

			foreach (DownloadRecord record in marked)
				refreshed.Add(new CatalogEntry(record, null, inspector.Inspect(record)));

			PersistCatalog(marked);

			int interrupted = deferredInterrupted;

			dispatcher.Post(() =>
			{
				lock (correlationSync)
				{
					entries.Clear();

					entries.AddRange(refreshed);
				}

				RaiseChanged();

				if (disposeFailure != null)
				{
					Raise(new CatalogNotification(
						ENotificationSeverity.Warning,
						"The transfer engine did not dispose cleanly.",
						disposeFailure));
				}

				if (!notify)
					return;

				Raise(new CatalogNotification(
					ENotificationSeverity.Information,
					interrupted > 0
						? "Saved " + refreshed.Count + " downloads; " + interrupted +
							" running " + (interrupted == 1 ? "transfer was" : "transfers were") +
							" recorded as interrupted."
						: "Saved " + refreshed.Count + " downloads."));
			});
		}

		private void PersistCatalog(IReadOnlyList<DownloadRecord> records)
		{
			if (catalogStore.IsBlocked)
			{
				NotifyCatalogBlocked();

				return;
			}

			try
			{
				catalogStore.Save(records);

				lastCatalogWriteUtc = clock.UtcNow;

				catalogProgressDirty = false;
			}
			catch (CatalogWriteBlockedException ex)
			{
				catalogBlockedNotified = true;

				Raise(new CatalogNotification(
					ENotificationSeverity.Error,
					"The catalog could not be written because it is unreadable.",
					ex.Message));
			}
			catch (Exception ex)
			{
				Raise(new CatalogNotification(
					ENotificationSeverity.Error,
					"The catalog could not be written.",
					ex.Message));
			}
		}

		// ------------------------------------------------------------------
		// Operator commands
		// ------------------------------------------------------------------

		/// <summary>
		/// Validates a new download, creates and persists its stable record, reserves the
		/// destination, and only then starts the engine job (spec 3.1, 3.2, 6.2).
		/// </summary>
		public async Task<CommandResult> StartAsync(NewDownloadRequest request, CancellationToken ct = default)
		{
			if (request == null)
				throw new ArgumentNullException(nameof(request));

			if (shuttingDown)
				return CommandResult.Fail(null, "The application is closing.", null);

			// Nothing may touch the destination before validation succeeds (spec 3.1).
			string? urlError = SourceUrlValidator.TryValidate(request.Url, out Uri? url);

			if (urlError != null)
				return CommandResult.Fail(null, urlError);

			if (!DestinationNormalizer.IsAbsolutePath(request.DestinationPath))
			{
				return CommandResult.Fail(
					null,
					"The destination must be an absolute path.");
			}

			string destination = DestinationNormalizer.Normalize(request.DestinationPath);

			DownloadRecord record;

			try
			{
				// Reserve, persist and register before the start call, all as one step.
				record = ReserveDestination(destination, request, url!);
			}
			catch (DuplicateDestinationException ex)
			{
				return CommandResult.Fail(ex.ExistingDownloadId, ex.Message);
			}

			Guid downloadId = record.DownloadId;

			SemaphoreSlim gate = CommandGate(downloadId);

			await gate.WaitAsync(ct);

			try
			{
				string jobId;

				try
				{
					jobId = await client.BeginAsync(BuildRequest(record), ct);
				}
				catch (Exception ex)
				{
					// The same stable record is updated, and only the pending registration is
					// cleaned up; any job id an early snapshot already resolved stays mapped
					// so its later snapshots are not orphaned (spec 6.2).
					ReleasePendingRegistration(downloadId, destination);

					MutateOnUi(() =>
					{
						DownloadRecord failed = MutableRecord(downloadId) ?? record;

						failed.LastKnownLifecycle = EDownloadLifecycle.Failed;
						failed.LastError = SummarizeError(ex);
						failed.LastErrorDetail = DescribeError(ex, destination);
						failed.UpdatedUtc = clock.UtcNow;

						ReplaceEntryWithoutRunner(downloadId, failed, null);

						PersistNow();

						Raise(new CatalogNotification(
							ENotificationSeverity.Error,
							"Could not start '" + failed.DisplayName + "'.",
							failed.LastErrorDetail,
							downloadId));
					});

					return CommandResult.Fail(downloadId, "Could not start the download.", DescribeError(ex, destination));
				}

				ConfirmJobId(downloadId, jobId);

				MutateOnUi(() =>
				{
					DownloadRecord started = MutableRecord(downloadId)!;

					started.UpdatedUtc = clock.UtcNow;

					// Snapshots may already have advanced the record before this call returned,
					// so only the identity is confirmed and the catalog is written.
					ReplaceEntry(downloadId, started, SnapshotFor(downloadId), InspectionFor(downloadId));

					PersistNow();
				});

				return CommandResult.Ok(downloadId, "Started '" + record.DisplayName + "'.");
			}
			finally
			{
				gate.Release();
			}
		}

		/// <summary>Pauses a live downloading job (spec 4.3).</summary>
		public Task<CommandResult> PauseAsync(Guid downloadId, CancellationToken ct = default)
		{
			return RunCommandAsync(downloadId, ct, async () =>
			{
				CatalogEntry entry = RequireEntry(downloadId);

				if (!entry.Presentation.HasLiveRunner
					|| entry.Presentation.DisplayStatus != EDisplayStatus.Downloading)
				{
					return CommandResult.Fail(downloadId, entry.Commands.PauseReason ?? "Cannot pause.");
				}

				string jobId = RequireJobId(downloadId);

				bool acknowledged = await client.PauseAsync(jobId);

				if (!acknowledged)
				{
					// A false acknowledgement means the engine refused; reconcile instead of
					// presenting a pause that never happened (spec 6.3).
					Reconcile(downloadId);

					return CommandResult.Fail(
						downloadId,
						"The engine did not acknowledge the pause.",
						"PauseAsync returned false for job '" + jobId + "'.");
				}

				Reconcile(downloadId);

				PersistNow();

				return CommandResult.Ok(downloadId, "Paused '" + entry.Record.DisplayName + "'.");
			});
		}

		/// <summary>
		/// Resumes through whichever route is actually valid: <c>ResumeAsync</c> for a live paused
		/// runner, <c>ResumePersistedAsync</c> for a valid persisted item (spec 4.3).
		/// </summary>
		public Task<CommandResult> ResumeAsync(Guid downloadId, CancellationToken ct = default)
		{
			return RunCommandAsync(downloadId, ct, async () =>
			{
				CatalogEntry entry = RequireEntry(downloadId);

				if (entry.Presentation.HasLiveRunner
					&& entry.Presentation.DisplayStatus == EDisplayStatus.PausedPartiallyDownloaded)
				{
					string jobId = RequireJobId(downloadId);

					bool acknowledged = await client.ResumeAsync(jobId, ct);

					if (!acknowledged)
					{
						Reconcile(downloadId);

						return CommandResult.Fail(
							downloadId,
							"The engine did not acknowledge the resume.",
							"ResumeAsync returned false for job '" + jobId + "'.");
					}

					Reconcile(downloadId);

					PersistNow();

					return CommandResult.Ok(downloadId, "Resumed '" + entry.Record.DisplayName + "'.");
				}

				if (entry.Presentation.HasLiveRunner)
				{
					return CommandResult.Fail(
						downloadId,
						entry.Commands.ResumeReason ?? "This transfer is already running.");
				}

				// Offline: reconcile before deciding, because restore eligibility is the engine's
				// verdict on the current disk state, not a remembered flag (spec 6.4).
				ArtifactInspection inspection = inspector.Inspect(entry.Record);

				ReplaceEntry(downloadId, entry.Record, null, inspection);

				if (!inspection.CanResumeFromCheckpoint || inspection.Checkpoint == null)
				{
					PersistNow();

					return CommandResult.Fail(
						downloadId,
						PresentationStateDeriver
							.Derive(entry.Record, inspection, null)
							.ResumeBlockReason ?? "This item cannot be resumed.");
				}

				return await StartPersistedAsync(
					entry.Record,
					inspection,
					ct,
					"Resumed '" + entry.Record.DisplayName + "' from its checkpoint.");
			});
		}

		/// <summary>
		/// Restarts a failed, interrupted, cancelled or artifact-missing item according to its
		/// actual resume capability: continue from a valid checkpoint, otherwise start fresh
		/// (spec 4.3, design 5.4).
		/// </summary>
		public Task<CommandResult> RetryAsync(Guid downloadId, CancellationToken ct = default)
		{
			return RunCommandAsync(downloadId, ct, async () =>
			{
				CatalogEntry entry = RequireEntry(downloadId);

				if (!entry.Commands.CanRetry)
					return CommandResult.Fail(downloadId, entry.Commands.RetryReason ?? "Cannot restart.");

				DownloadRecord record = entry.Record.Clone();

				record.LastError = null;
				record.LastErrorDetail = null;
				record.CompletedUtc = null;
				record.UpdatedUtc = clock.UtcNow;

				ReplaceEntry(downloadId, record, null, entry.Inspection);

				PersistNow();

				ArtifactInspection inspection = inspector.Inspect(record);

				ReplaceEntry(downloadId, record, null, inspection);

				if (inspection.CanResumeFromCheckpoint && inspection.Checkpoint != null)
				{
					return await StartPersistedAsync(
						record,
						inspection,
						ct,
						"Restarted '" + record.DisplayName + "' from its checkpoint.");
				}

				return await StartFreshAsync(record, inspection, ct, "Restarted '" + record.DisplayName + "'.");
			});
		}

		/// <summary>
		/// Cancels a live job, keeping or deleting the partial download as the operator chose
		/// (spec 4.3, 4.6).
		/// </summary>
		public Task<CommandResult> CancelAsync(
			Guid downloadId,
			bool deletePartialFile,
			CancellationToken ct = default)
		{
			return RunCommandAsync(downloadId, ct, async () =>
			{
				CatalogEntry entry = RequireEntry(downloadId);

				if (!entry.Commands.CanCancel)
					return CommandResult.Fail(downloadId, entry.Commands.CancelReason ?? "Cannot cancel.");

				string jobId = RequireJobId(downloadId);

				bool acknowledged = await client.CancelAsync(jobId, deletePartialFile);

				if (!acknowledged)
				{
					Reconcile(downloadId);

					return CommandResult.Fail(
						downloadId,
						"The engine did not acknowledge the cancellation.",
						"CancelAsync returned false for job '" + jobId + "'.");
				}

				DownloadRecord record = MutableRecord(downloadId)!;

				// The acknowledgement is the engine confirming the runner ended, so the terminal
				// lifecycle is known now and must not wait on a coalesced snapshot to land. The
				// runner is gone, so the live snapshot is dropped and the row derives its status
				// from the record plus reconciled artifacts (spec 6.3, 4.6).
				record.LastKnownLifecycle = EDownloadLifecycle.Cancelled;
				record.ArtifactDisposition = deletePartialFile
					? EArtifactDisposition.DeletedByCancel
					: EArtifactDisposition.PartialKeptByCancel;

				record.UpdatedUtc = clock.UtcNow;

				ReplaceEntryWithoutRunner(downloadId, record, null);

				Reconcile(downloadId);

				PersistNow();

				return CommandResult.Ok(
					downloadId,
					deletePartialFile
						? "Cancelled '" + record.DisplayName + "' and deleted the partial download."
						: "Cancelled '" + record.DisplayName + "' and kept the partial download.");
			});
		}

		/// <summary>
		/// Removes one inactive entry from the catalog. Files and checkpoints are preserved
		/// (spec 4.6).
		/// </summary>
		public CommandResult RemoveFromHistory(Guid downloadId)
		{
			return MutateOnUiResult(() =>
			{
				CatalogEntry entry = RequireEntry(downloadId);

				if (!entry.Commands.CanRemoveFromHistory)
					return CommandResult.Fail(downloadId, entry.Commands.RemoveReason ?? "Cannot remove.");

				lock (correlationSync)
				{
					entries.RemoveAll(e => e.DownloadId == downloadId);

					commandLocks.Remove(downloadId, out SemaphoreSlim? gate);

					gate?.Dispose();
				}

				PersistNow();

				RaiseChanged();

				return CommandResult.Ok(downloadId, "Removed '" + entry.Record.DisplayName + "' from history.");
			});
		}

		/// <summary>
		/// Removes every inactive entry. Active and paused rows are preserved and no file is ever
		/// deleted (spec 4.6).
		/// </summary>
		public CommandResult ClearHistory()
		{
			return MutateOnUiResult(() =>
			{
				List<CatalogEntry> removable;

				lock (correlationSync)
				{
					removable = entries.Where(e => e.Commands.CanRemoveFromHistory).ToList();

					if (removable.Count == 0)
						return CommandResult.Ok(null, "There is no inactive history to clear.");

					foreach (CatalogEntry entry in removable)
					{
						entries.RemoveAll(e => e.DownloadId == entry.DownloadId);

						commandLocks.Remove(entry.DownloadId, out SemaphoreSlim? gate);

						gate?.Dispose();
					}
				}

				PersistNow();

				RaiseChanged();

				return CommandResult.Ok(
					null,
					"Cleared " + removable.Count + " inactive " +
					(removable.Count == 1 ? "entry" : "entries") +
					". Files and checkpoints were not touched.");
			});
		}

		/// <summary>
		/// Deletes an inactive item's own destination and derived engine artifacts. The caller
		/// must pass the exact confirmed path, which is re-checked here, and deletion is never
		/// recursive (spec 4.6, 8).
		/// </summary>
		public CommandResult DeleteArtifacts(Guid downloadId, string confirmedDestinationPath)
		{
			return MutateOnUiResult(() =>
			{
				CatalogEntry entry = RequireEntry(downloadId);

				if (!entry.Commands.CanDeleteArtifacts)
					return CommandResult.Fail(downloadId, entry.Commands.DeleteReason ?? "Cannot delete.");

				// Exact-path confirmation: the confirmed string must denote the same file the
				// record owns, so a stale or edited dialog can never delete something else.
				if (!DestinationNormalizer.AreSame(confirmedDestinationPath, entry.Record.DestinationPath))
				{
					return CommandResult.Fail(
						downloadId,
						"The confirmed path does not match this download's destination.",
						"Confirmed '" + confirmedDestinationPath + "' but the record owns '" +
							entry.Record.DestinationPath + "'.");
				}

				var deleted = new List<string>();
				var failures = new List<string>();

				foreach (string path in ArtifactPathsFor(entry.Record.DestinationPath))
				{
					if (!File.Exists(path))
						continue;

					try
					{
						File.Delete(path);

						deleted.Add(path);
					}
					catch (Exception ex)
					{
						failures.Add(Path.GetFileName(path) + ": " + ex.Message);
					}
				}

				DownloadRecord record = entry.Record.Clone();

				record.ArtifactDisposition = EArtifactDisposition.DeletedByUser;
				record.UpdatedUtc = clock.UtcNow;

				ReplaceEntry(downloadId, record, null, null);

				Reconcile(downloadId);

				PersistNow();

				if (failures.Count > 0)
				{
					return CommandResult.Fail(
						downloadId,
						"Deleted " + deleted.Count + " of " + (deleted.Count + failures.Count) + " artifacts.",
						string.Join(Environment.NewLine, failures));
				}

				return CommandResult.Ok(
					downloadId,
					deleted.Count == 0
						? "There were no local artifacts to delete."
						: "Deleted " + deleted.Count + " local " + (deleted.Count == 1 ? "artifact" : "artifacts") + ".");
			});
		}

		/// <summary>
		/// Re-inspects every row against the disk, the manual refresh path (spec 6.4).
		/// </summary>
		public CommandResult Refresh()
		{
			return MutateOnUiResult(() =>
			{
				int reconciled = 0;

				lock (correlationSync)
				{
					for (int i = 0; i < entries.Count; i++)
					{
						CatalogEntry entry = entries[i];

						entries[i] = entry.WithInspection(inspector.Inspect(entry.Record));

						reconciled++;
					}
				}

				PersistNow();

				RaiseChanged();

				return CommandResult.Ok(null, "Reconciled " + reconciled + " " + (reconciled == 1 ? "download" : "downloads") + " with the disk.");
			});
		}

		/// <summary>
		/// Imports resumable checkpoints from one operator-selected directory through the
		/// engine's non-recursive <c>DiscoverPersisted</c>, merging into existing identities
		/// instead of duplicating them, and summarising what was skipped (spec 6.4).
		/// </summary>
		public Task<ImportSummary> ImportAsync(string directory, CancellationToken ct = default)
		{
			if (string.IsNullOrWhiteSpace(directory))
				throw new ArgumentException("A directory is required.", nameof(directory));

			if (shuttingDown)
			{
				return Task.FromResult(new ImportSummary
				{
					Directory = directory,
					Notes = { "The application is closing." }
				});
			}

			return ImportCoreAsync(directory, ct);
		}

		private async Task<ImportSummary> ImportCoreAsync(string directory, CancellationToken ct)
		{
			await importGate.WaitAsync(ct);

			try
			{
				var summary = new ImportSummary { Directory = directory };

				IReadOnlyList<PersistedTransferDescriptor> discovered = client.DiscoverPersisted(directory);

				summary.Discovered = discovered.Count;

				HashSet<string> resumablePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

				foreach (PersistedTransferDescriptor descriptor in discovered)
				{
					ct.ThrowIfCancellationRequested();

					resumablePaths.Add(CheckpointStore.GetCheckpointPath(descriptor.DestinationPath));

					CommandResult result = MergeDescriptor(descriptor, summary);

					if (!result.Succeeded)
						summary.Notes.Add(result.Message);
				}

				// Explain what the engine silently skipped, using only a single non-recursive
				// directory listing. No recursive scan and no partial-download relinking.
				ClassifySkippedArtifacts(directory, resumablePaths, summary);

				MutateOnUi(() =>
				{
					PersistNow();

					RaiseChanged();
				});

				Raise(new CatalogNotification(
					summary.Imported + summary.Merged > 0
						? ENotificationSeverity.Success
						: ENotificationSeverity.Information,
					"Import found " + summary.Discovered + " resumable " +
						(summary.Discovered == 1 ? "checkpoint" : "checkpoints") +
						"; added " + summary.Imported + ", merged " + summary.Merged + ".",
					summary.Notes.Count > 0 ? string.Join(Environment.NewLine, summary.Notes) : null));

				return summary;
			}
			catch (OperationCanceledException)
			{
				return new ImportSummary
				{
					Directory = directory,
					Notes = { "The import was cancelled." }
				};
			}
			catch (Exception ex)
			{
				return new ImportSummary
				{
					Directory = directory,
					Notes = { "The import failed: " + ex.Message }
				};
			}
			finally
			{
				importGate.Release();
			}
		}

		/// <inheritdoc/>
		public CommandResult AcknowledgeUnreadableCatalog()
		{
			return MutateOnUiResult(() =>
			{
				if (!catalogStore.IsBlocked)
					return CommandResult.Ok(null, "The catalog is readable; nothing to acknowledge.");

				IReadOnlyList<string> evidence = catalogStore.AcknowledgeAndStartFresh();

				catalogBlockedNotified = false;

				lock (correlationSync)
					entries.Clear();

				PersistNow();

				RaiseChanged();

				Raise(new CatalogNotification(
					ENotificationSeverity.Warning,
					"The unreadable catalog was archived and a fresh catalog started.",
					"Preserved: " + string.Join(", ", evidence)));

				return CommandResult.Ok(
					null,
					"Archived " + evidence.Count + " unreadable " +
					(evidence.Count == 1 ? "catalog file" : "catalog files") +
					" and started a fresh catalog.");
			});
		}

		/// <summary>
		/// Applies client-wide engine settings when nothing occupies a destination, otherwise
		/// defers them until the application becomes idle. Active and paused runners are never
		/// disposed by an apply (spec 4.5).
		/// </summary>
		public CommandResult ApplyEngineSettingsWhenIdle(FileTransferSettings settings)
		{
			if (settings == null)
				throw new ArgumentNullException(nameof(settings));

			return MutateOnUiResult(() =>
			{
				if (IsIdle)
				{
					RebuildClient(settings);

					return CommandResult.Ok(null, "Engine settings applied.");
				}

				pendingSettings = settings;

				return CommandResult.Ok(
					null,
					"Engine settings will apply when the last transfer finishes.");
			});
		}

		// ------------------------------------------------------------------
		// Snapshot ingestion, correlation and coalescing
		// ------------------------------------------------------------------

		private void OnSnapshotChanged(TransferSnapshot snapshot)
		{
			// Engine events arrive on thread-pool threads. Nothing here may touch UI state.
			// A malformed snapshot must not take the process down, so it is counted and dropped.
			if (snapshot == null || string.IsNullOrEmpty(snapshot.JobId))
			{
				Interlocked.Increment(ref orphanedSnapshots);

				return;
			}

			if (shuttingDown)
				return;

			Guid downloadId = Correlate(snapshot);

			if (downloadId == Guid.Empty)
			{
				Interlocked.Increment(ref orphanedSnapshots);

				return;
			}

			bool significant;

			lock (pendingSync)
			{
				TransferSnapshot? previous;

				pendingSnapshots.TryGetValue(downloadId, out previous);

				pendingSnapshots[downloadId] = snapshot;

				significant = IsSignificant(previous, snapshot);

				if (previous == null || previous.Status != snapshot.Status)
					lastObservedStatus[downloadId] = snapshot.Status;
			}

			if (significant)
				FlushSnapshots();
			else
				ScheduleCoalescedFlush();
		}

		private Guid Correlate(TransferSnapshot snapshot)
		{
			lock (correlationSync)
			{
				if (downloadByJobId.TryGetValue(snapshot.JobId, out Guid known))
					return known;

				if (string.IsNullOrEmpty(snapshot.DestinationPath))
					return Guid.Empty;

				string key = DestinationNormalizer.Normalize(snapshot.DestinationPath);

				if (downloadByDestination.TryGetValue(key, out Guid resolved))
				{
					// An unknown runtime job id resolved through the pending destination
					// mapping, then cached both ways (spec 6.2).
					downloadByJobId[snapshot.JobId] = resolved;

					jobIdByDownload[resolved] = snapshot.JobId;

					pendingStarts.Remove(resolved);

					return resolved;
				}

				return Guid.Empty;
			}
		}

		private static bool IsSignificant(TransferSnapshot? previous, TransferSnapshot next)
		{
			// Lifecycle, terminal and error transitions are never coalesced away.
			if (previous == null)
				return true;

			if (previous.Status != next.Status)
				return true;

			if (!string.IsNullOrEmpty(next.Error))
				return true;

			return DownloadLifecycle.IsTerminal(DownloadLifecycle.FromEngineStatus(next.Status));
		}

		private void ScheduleCoalescedFlush()
		{
			lock (pendingSync)
			{
				if (coalesceScheduled || shuttingDown)
					return;

				coalesceScheduled = true;

				// A non-positive interval means the host drives flushes explicitly, which keeps
				// tests deterministic and lets production pick its own cadence.
				if (options.UiCoalesceIntervalMs <= 0)
					return;

				coalesceTimer ??= new Timer(
					_ =>
					{
						try
						{
							FlushSnapshots();
						}
						catch (Exception ex)
						{
							Raise(new CatalogNotification(
								ENotificationSeverity.Warning,
								"A coalesced progress flush did not complete.",
								ex.Message));
						}
					},
					null,
					TimeSpan.FromMilliseconds(options.UiCoalesceIntervalMs),
					Timeout.InfiniteTimeSpan);
			}
		}

		private void FlushSnapshots()
		{
			// Coalesced flushes are queued onto the UI thread rather than blocking the engine's
			// thread-pool thread, so a burst of progress cannot stall the transfer.
			if (dispatcher.CheckAccess())
				ApplyPendingSnapshots();
			else
				dispatcher.Post(ApplyPendingSnapshots);
		}

		/// <summary>
		/// Applies whatever is still unapplied. Taking the pending set under the lock makes this
		/// idempotent: a queued flush that runs after teardown has already applied the same
		/// snapshots finds nothing to do instead of overwriting the torn-down rows.
		/// </summary>
		private void ApplyPendingSnapshots()
		{
			Dictionary<Guid, TransferSnapshot> drained;

			lock (pendingSync)
			{
				coalesceScheduled = false;

				if (pendingSnapshots.Count == 0)
					return;

				drained = pendingSnapshots;

				pendingSnapshots = new Dictionary<Guid, TransferSnapshot>();
			}

			ApplyDrainedSnapshots(drained);
		}

		private void ApplyDrainedSnapshots(Dictionary<Guid, TransferSnapshot> drained)
		{
			bool structural = false;

			var changed = new List<CatalogEntry>();

			lock (correlationSync)
			{
				for (int i = 0; i < entries.Count; i++)
				{
					CatalogEntry entry = entries[i];

					if (!drained.TryGetValue(entry.DownloadId, out TransferSnapshot? snapshot) || snapshot == null)
						continue;

					DownloadRecord record = entry.Record.Clone();

					EDownloadLifecycle before = record.LastKnownLifecycle;

					// A terminal state the user or engine already established must never be
					// resurrected by a snapshot that was still in flight when the job ended. The
					// engine publishes on thread-pool threads and progress is coalesced, so a
					// pre-cancel "Downloading" snapshot can arrive after an acknowledged cancel.
					// Showing the row as live again would be a false state (spec 6.3), so the
					// stale non-terminal snapshot is dropped and the terminal record stands.
					if (DownloadLifecycle.IsTerminal(before)
						&& !DownloadLifecycle.IsTerminal(DownloadLifecycle.FromEngineStatus(snapshot.Status)))
					{
						continue;
					}

					ApplySnapshot(record, snapshot);

					ArtifactInspection? inspection = entry.Inspection;

					// A lifecycle transition — pause, resume, cancel, failure, completion — is
					// structural and persists at once. Only progress within one status is
					// coalesced (spec 6.3).
					bool transitioned = before != record.LastKnownLifecycle;

					if (transitioned)
						structural = true;

					// Terminal transitions reconcile against the disk so the row reports the
					// real artifact state, not a remembered one (spec 6.4).
					if (DownloadLifecycle.IsTerminal(record.LastKnownLifecycle))
						inspection = inspector.Inspect(record);

					var updated = new CatalogEntry(record, snapshot, inspection);

					entries[i] = updated;

					changed.Add(updated);

					if (DownloadLifecycle.IsTerminal(record.LastKnownLifecycle))
						MaybeApplyDeferredSettings();
				}
			}

			if (changed.Count == 0)
				return;

			RaiseChanged(changed);

			WriteCatalog(structural: structural);
		}

		private void ApplySnapshot(DownloadRecord record, TransferSnapshot snapshot)
		{
			record.LastKnownLifecycle = DownloadLifecycle.FromEngineStatus(snapshot.Status);
			record.LastKnownMode = snapshot.Mode;
			record.TotalBytes = snapshot.TotalBytes;
			record.BytesDownloaded = snapshot.BytesDownloaded;
			record.ChunksTotal = snapshot.ChunksTotal;
			record.ChunksWritten = snapshot.ChunksWritten;
			record.Resumable = snapshot.Resumable;
			record.UpdatedUtc = clock.UtcNow;

			if (!string.IsNullOrEmpty(snapshot.Error))
			{
				record.LastError = SummarizeError(snapshot.Error);
				record.LastErrorDetail = snapshot.Error;
			}

			switch (snapshot.Status)
			{
				case ETransferStatus.Completed:
					record.CompletedUtc = clock.UtcNow;
					record.LastError = null;
					record.LastErrorDetail = null;
					record.TotalBytes = snapshot.TotalBytes;
					record.BytesDownloaded = snapshot.BytesDownloaded;

					// The engine retires the checkpoint on completion; the catalog is the only
					// completed history (spec 1).
					record.ArtifactDisposition = EArtifactDisposition.CheckpointRetiredOnCompletion;
					break;

				case ETransferStatus.Failed:
					record.CompletedUtc = null;
					break;
			}
		}

		// ------------------------------------------------------------------
		// Persistence
		// ------------------------------------------------------------------

		private void WriteCatalog(bool structural)
		{
			if (catalogStore.IsBlocked)
			{
				NotifyCatalogBlocked();

				return;
			}

			if (!structural)
			{
				double sinceLastMs = (clock.UtcNow - lastCatalogWriteUtc).TotalMilliseconds;

				if (sinceLastMs < options.CatalogProgressThrottleMs)
				{
					// Progress-only change: coalesce to at most one write per window, never a
					// write per 250 ms snapshot (spec 6.3).
					catalogProgressDirty = true;

					ScheduleProgressWrite(options.CatalogProgressThrottleMs - sinceLastMs);

					return;
				}
			}

			PersistNow();
		}

		private void PersistNow()
		{
			List<DownloadRecord> snapshotOfCatalog;

			lock (correlationSync)
				snapshotOfCatalog = entries.Select(e => e.Record).ToList();

			PersistCatalog(snapshotOfCatalog);
		}

		private void ScheduleProgressWrite(double delayMs)
		{
			if (delayMs < 0)
				delayMs = 0;

			// The timer fires on a thread-pool thread and nothing waits for it, so it must POST
			// its work onto the UI thread. Blocking on Invoke here would stall the pool thread
			// waiting for a UI thread that may be busy, and an unhandled timeout would take the
			// process down.
			Timer timer = progressWriteTimer ??= new Timer(
				_ => dispatcher.Post(() =>
				{
					try
					{
						if (!catalogProgressDirty || catalogStore.IsBlocked)
							return;

						PersistNow();
					}
					catch (Exception ex)
					{
						// A coalesced write must never bring the application down.
						Raise(new CatalogNotification(
							ENotificationSeverity.Warning,
							"The deferred catalog write did not complete.",
							ex.Message));
					}
				}),
				null,
				TimeSpan.FromMilliseconds(delayMs),
				Timeout.InfiniteTimeSpan);

			timer.Change(TimeSpan.FromMilliseconds(delayMs), Timeout.InfiniteTimeSpan);
		}

		private void NotifyCatalogBlocked()
		{
			if (catalogBlockedNotified)
				return;

			catalogBlockedNotified = true;

			Raise(new CatalogNotification(
				ENotificationSeverity.Error,
				"Catalog writes are paused until the unreadable catalog is acknowledged."));
		}

		// ------------------------------------------------------------------
		// Start helpers
		// ------------------------------------------------------------------

		private DownloadRecord ReserveDestination(
			string destination,
			NewDownloadRequest request,
			Uri url)
		{
			return MutateOnUiValue(() =>
			{
				lock (correlationSync)
				{
					string key = DestinationNormalizer.Normalize(destination);

					if (downloadByDestination.TryGetValue(key, out Guid existing))
					{
						CatalogEntry? occupant = entries.FirstOrDefault(e => e.DownloadId == existing);

						bool occupying = pendingStarts.Contains(existing)
							|| (occupant != null
								&& (occupant.Presentation.OccupiesDestination
									|| DownloadLifecycle.IsLiveState(occupant.Record.LastKnownLifecycle)));

						if (occupying)
						{
							throw new DuplicateDestinationException(
								existing,
								"Another operation already uses '" + destination + "'.");
						}
					}

					var record = new DownloadRecord
					{
						DownloadId = Guid.NewGuid(),
						SourceUrl = url.ToString(),
						DestinationPath = destination,
						DisplayName = string.IsNullOrWhiteSpace(request.DisplayName)
							? Path.GetFileName(destination)
							: request.DisplayName,
						CreatedUtc = clock.UtcNow,
						UpdatedUtc = clock.UtcNow,
						LastKnownLifecycle = EDownloadLifecycle.Queued,
						TotalBytes = -1,
						BytesDownloaded = 0,
						ExpectedChecksum = string.IsNullOrWhiteSpace(request.ExpectedChecksum)
							? null
							: request.ExpectedChecksum.Trim(),
						ChecksumType = request.ChecksumType,
						AllowStreamFallback = request.AllowStreamFallback,
						AttemptCount = 1
					};

					entries.Add(new CatalogEntry(record, null, null));

					downloadByDestination[key] = record.DownloadId;

					pendingStarts.Add(record.DownloadId);
				}

				// Record creation is structural and is written immediately (spec 6.3).
				PersistNow();

				RaiseChanged();

				return entries.First(e => e.Record.DestinationPath == destination).Record;
			});
		}

		private void ConfirmJobId(Guid downloadId, string jobId)
		{
			lock (correlationSync)
			{
				if (string.IsNullOrEmpty(jobId))
					return;

				pendingStarts.Remove(downloadId);

				downloadByJobId[jobId] = downloadId;

				jobIdByDownload[downloadId] = jobId;
			}
		}

		private void ReleasePendingRegistration(Guid downloadId, string destination)
		{
			lock (correlationSync)
			{
				bool anyJobResolved = jobIdByDownload.ContainsKey(downloadId);

				pendingStarts.Remove(downloadId);

				// Clean up only the pending registration. If an early snapshot already resolved a
				// runtime job id, its mappings are retained so later snapshots cannot orphan
				// (spec 6.2).
				if (!anyJobResolved && !pendingStarts.Contains(downloadId))
				{
					string key = DestinationNormalizer.Normalize(destination);

					if (downloadByDestination.TryGetValue(key, out Guid owner) && owner == downloadId)
						downloadByDestination.Remove(key);
				}
			}
		}

		private Task<CommandResult> StartPersistedAsync(
			DownloadRecord record,
			ArtifactInspection inspection,
			CancellationToken ct,
			string successMessage)
		{
			TransferCheckpoint checkpoint = inspection.Checkpoint!;

			var descriptor = new PersistedTransferDescriptor
			{
				Url = string.IsNullOrEmpty(checkpoint.ResolvedUrl) ? checkpoint.Url : checkpoint.ResolvedUrl,
				DestinationPath = record.DestinationPath,
				CheckpointPath = CheckpointStore.GetCheckpointPath(record.DestinationPath),
				Mode = checkpoint.Mode,
				TotalBytes = checkpoint.TotalBytes,
				BytesWritten = inspection.RestorePlan?.WrittenChunks
					?.Sum(c => c.End - c.Start + 1) ?? checkpoint.Chunks
					.Where(c => c.Written).Sum(c => c.End - c.Start + 1),
				Progress = checkpoint.TotalBytes > 0
					? (float)Math.Clamp(
						(double)inspection.RestorePlan!.Value.WrittenChunks.Sum(c => c.End - c.Start + 1)
							/ checkpoint.TotalBytes,
						0d,
						1d)
					: -1f
			};

			return LaunchAsync(
				record,
				descriptor.DestinationPath,
				token => client.ResumePersistedAsync(descriptor, token),
				ct,
				successMessage);
		}

		private Task<CommandResult> StartFreshAsync(
			DownloadRecord record,
			ArtifactInspection? inspection,
			CancellationToken ct,
			string successMessage)
		{
			// A fresh restart reclaims its own destination: whatever is there is about to be
			// overwritten by the engine, which is the operator's explicit intent when they
			// press Restart on a non-resumable item.
			return LaunchAsync(
				record,
				record.DestinationPath,
				token => client.BeginAsync(BuildRequest(record), token),
				ct,
				successMessage);
		}

		private async Task<CommandResult> LaunchAsync(
			DownloadRecord record,
			string destination,
			Func<CancellationToken, Task<string>> start,
			CancellationToken ct,
			string successMessage)
		{
			MutateOnUi(() =>
			{
				DownloadRecord launching = MutableRecord(record.DownloadId) ?? record;

				launching.AttemptCount++;

				ReplaceEntry(record.DownloadId, launching, null, null);
			});
			Guid downloadId = record.DownloadId;

			// Register the pending destination before the start call, exactly as a new download
			// does, so early snapshots correlate (spec 6.2). The attempt counter records this
			// launch, whether it continues a checkpoint or starts over (spec 4.1).
			MutateOnUi(() =>
			{
				DownloadRecord launching = MutableRecord(downloadId) ?? record;

				lock (correlationSync)
				{
					downloadByDestination[DestinationNormalizer.Normalize(destination)] = downloadId;

					pendingStarts.Add(downloadId);
				}

				ReplaceEntry(downloadId, launching, null, null);

				PersistNow();
			});

			string jobId;

			try
			{
				jobId = await start(ct);
			}
			catch (Exception ex)
			{
				ReleasePendingRegistration(downloadId, destination);

				MutateOnUi(() =>
				{
					DownloadRecord failed = MutableRecord(downloadId) ?? record;

					failed.LastKnownLifecycle = EDownloadLifecycle.Failed;
					failed.LastError = SummarizeError(ex);
					failed.LastErrorDetail = DescribeError(ex, destination);
					failed.UpdatedUtc = clock.UtcNow;

					ReplaceEntryWithoutRunner(downloadId, failed, null);

					PersistNow();

					Raise(new CatalogNotification(
						ENotificationSeverity.Error,
						"Could not restart '" + failed.DisplayName + "'.",
						failed.LastErrorDetail,
						downloadId));
				});

				return CommandResult.Fail(downloadId, "Could not restart the download.", DescribeError(ex, destination));
			}

			ConfirmJobId(downloadId, jobId);

			MutateOnUi(() =>
			{
				DownloadRecord started = MutableRecord(downloadId)!;

				// A new runner is acknowledged and alive, so the record leaves any terminal state
				// and becomes live again. Without this, the terminal-resurrection guard in the
				// snapshot path would correctly treat the retry's own first Queued snapshot as
				// stale and the row would never progress (spec 4.3, 6.3).
				started.LastKnownLifecycle = EDownloadLifecycle.Queued;
				started.UpdatedUtc = clock.UtcNow;

				ReplaceEntry(downloadId, started, SnapshotFor(downloadId), InspectionFor(downloadId));

				PersistNow();
			});

			return CommandResult.Ok(downloadId, successMessage);
		}

		private static TransferRequest BuildRequest(DownloadRecord record)
		{
			return new TransferRequest
			{
				Url = record.SourceUrl,
				DestinationPath = record.DestinationPath,
				ExpectedChecksum = record.ExpectedChecksum,
				ChecksumType = record.ChecksumType,
				AllowStreamFallback = record.AllowStreamFallback
			};
		}

		// ------------------------------------------------------------------
		// Entry helpers (UI thread)
		// ------------------------------------------------------------------

		private void Reconcile(Guid downloadId)
		{
			MutateOnUi(() =>
			{
				DownloadRecord? record = MutableRecord(downloadId);

				if (record == null)
					return;

				ReplaceEntry(downloadId, record, SnapshotFor(downloadId), inspector.Inspect(record));
			});
		}

		/// <summary>
		/// Replaces a row and drops its runner state. Used when a start call threw: the engine may
		/// have published a queued or probing snapshot before failing, and leaving that snapshot
		/// attached would keep the row presenting as live with no runner behind it.
		/// </summary>
		private void ReplaceEntryWithoutRunner(
			Guid downloadId,
			DownloadRecord record,
			ArtifactInspection? inspection)
		{
			lock (correlationSync)
			{
				for (int i = 0; i < entries.Count; i++)
				{
					if (entries[i].DownloadId != downloadId)
						continue;

					var updated = new CatalogEntry(record, null, inspection ?? entries[i].Inspection);

					entries[i] = updated;

					RaiseChanged(updated);

					return;
				}
			}
		}

		private void ReplaceEntry(Guid downloadId, DownloadRecord record, TransferSnapshot? snapshot, ArtifactInspection? inspection)
		{
			lock (correlationSync)
			{
				for (int i = 0; i < entries.Count; i++)
				{
					if (entries[i].DownloadId != downloadId)
						continue;

					var updated = new CatalogEntry(record, snapshot ?? entries[i].Snapshot, inspection ?? entries[i].Inspection);

					entries[i] = updated;

					RaiseChanged(updated);

					return;
				}
			}
		}

		private DownloadRecord? MutableRecord(Guid downloadId)
		{
			lock (correlationSync)
				return entries.FirstOrDefault(e => e.DownloadId == downloadId)?.Record;
		}

		private TransferSnapshot? SnapshotFor(Guid downloadId)
		{
			lock (correlationSync)
				return entries.FirstOrDefault(e => e.DownloadId == downloadId)?.Snapshot;
		}

		private ArtifactInspection? InspectionFor(Guid downloadId)
		{
			lock (correlationSync)
				return entries.FirstOrDefault(e => e.DownloadId == downloadId)?.Inspection;
		}

		private CatalogEntry RequireEntry(Guid downloadId)
		{
			EnsureUiThread();

			CatalogEntry? entry = entries.FirstOrDefault(e => e.DownloadId == downloadId);

			return entry ?? throw new InvalidOperationException(
				"Download '" + downloadId + "' is not in the catalog.");
		}

		private string RequireJobId(Guid downloadId)
		{
			lock (correlationSync)
			{
				if (jobIdByDownload.TryGetValue(downloadId, out string? jobId) && !string.IsNullOrEmpty(jobId))
					return jobId;
			}

			throw new InvalidOperationException(
				"This download has no running transfer in this process.");
		}

		private static IEnumerable<string> ArtifactPathsFor(string destinationPath)
		{
			string checkpoint = CheckpointStore.GetCheckpointPath(destinationPath);

			yield return destinationPath;
			yield return checkpoint;
			yield return checkpoint + ".tmp";
		}

		private void MaybeApplyDeferredSettings()
		{
			FileTransferSettings? deferred = pendingSettings;

			if (deferred == null || !IsIdle)
				return;

			pendingSettings = null;

			RebuildClient(deferred);

			Raise(new CatalogNotification(
				ENotificationSeverity.Success,
				"Deferred engine settings applied."));
		}

		private void RebuildClient(FileTransferSettings settings)
		{
			ITransferClient previous = client;

			previous.SnapshotChanged -= OnSnapshotChanged;

			var next = clientFactory(settings);

			next.SnapshotChanged += OnSnapshotChanged;

			client = next;

			lock (correlationSync)
			{
				// Runtime job ids and destination mappings are process-local state tied to the
				// client, so a rebuild is exactly the point at which they may be dropped.
				downloadByJobId.Clear();

				jobIdByDownload.Clear();

				pendingStarts.Clear();

				downloadByDestination.Clear();

				foreach (CatalogEntry entry in entries)
					downloadByDestination[entry.Record.DestinationKey] = entry.DownloadId;
			}

			try
			{
				previous.Dispose();
			}
			catch (Exception ex)
			{
				Raise(new CatalogNotification(
					ENotificationSeverity.Warning,
					"The previous transfer engine did not dispose cleanly.",
					ex.Message));
			}
		}

		// ------------------------------------------------------------------
		// Command serialization
		// ------------------------------------------------------------------

		private async Task<CommandResult> RunCommandAsync(
			Guid downloadId,
			CancellationToken ct,
			Func<Task<CommandResult>> body)
		{
			if (shuttingDown)
				return CommandResult.Fail(downloadId == Guid.Empty ? null : downloadId, "The application is closing.");

			// Conflicting commands for one item are serialized, and every engine acknowledgement
			// is awaited rather than assumed (spec 6.3).
			SemaphoreSlim gate = CommandGate(downloadId);

			await gate.WaitAsync(ct);

			try
			{
				return await body();
			}
			catch (OperationCanceledException)
			{
				return CommandResult.Fail(
					downloadId == Guid.Empty ? null : downloadId,
					"The operation was cancelled.");
			}
			catch (Exception ex)
			{
				return CommandResult.Fail(
					downloadId == Guid.Empty ? null : downloadId,
					"The operation failed.",
					ex.Message);
			}
			finally
			{
				gate.Release();
			}
		}

		private SemaphoreSlim CommandGate(Guid downloadId)
		{
			lock (correlationSync)
			{
				if (!commandLocks.TryGetValue(downloadId, out SemaphoreSlim? gate))
				{
					gate = new SemaphoreSlim(1, 1);

					commandLocks[downloadId] = gate;
				}

				return gate;
			}
		}

		// ------------------------------------------------------------------
		// Dispatch helpers
		// ------------------------------------------------------------------

		private void EnsureUiThread()
		{
			if (!dispatcher.CheckAccess())
			{
				throw new InvalidOperationException(
					"Catalog state may only be read on the UI thread; engine events are marshalled " +
					"through IUiDispatcher.");
			}
		}

		private void MutateOnUi(Action action)
		{
			if (dispatcher.CheckAccess())
			{
				action();

				return;
			}

			dispatcher.Invoke(action);
		}

		private T MutateOnUiValue<T>(Func<T> function)
		{
			if (dispatcher.CheckAccess())
				return function();

			T value = default!;

			dispatcher.Invoke(() => value = function());

			return value;
		}

		private CommandResult MutateOnUiResult(Func<CommandResult> function)
		{
			return MutateOnUiValue(function);
		}

		private void RaiseChanged()
		{
			List<CatalogEntry> snapshot;

			lock (correlationSync)
				snapshot = entries.ToList();

			EntriesChanged?.Invoke(this, snapshot);
		}

		private void RaiseChanged(CatalogEntry changed)
		{
			EntriesChanged?.Invoke(this, new[] { changed });
		}

		private void RaiseChanged(IReadOnlyList<CatalogEntry> changed)
		{
			if (changed.Count > 0)
				EntriesChanged?.Invoke(this, changed);
		}

		private void Raise(CatalogNotification notification)
		{
			Notified?.Invoke(this, notification);
		}

		// ------------------------------------------------------------------
		// Teardown
		// ------------------------------------------------------------------

		private void Teardown(bool notifyComplete)
		{
			if (shuttingDown)
				return;

			shuttingDown = true;

			// Anything already coalesced must land before the engine goes away.
			FlushSnapshotsIgnoringShutdown();

			client.SnapshotChanged -= OnSnapshotChanged;

			try
			{
				// Disposing the engine aborts runners and flushes resumable checkpoints. This is
				// not a user pause, so the rows are recorded as Interrupted (spec 6.5).
				client.Dispose();
			}
			catch (Exception ex)
			{
				Raise(new CatalogNotification(
					ENotificationSeverity.Warning,
					"The transfer engine did not dispose cleanly.",
					ex.Message));
			}

			int interrupted = 0;

			lock (correlationSync)
			{
				for (int i = 0; i < entries.Count; i++)
				{
					CatalogEntry entry = entries[i];

					if (!DownloadLifecycle.IsLiveState(entry.Record.LastKnownLifecycle))
						continue;

					DownloadRecord record = entry.Record.Clone();

					record.LastKnownLifecycle = EDownloadLifecycle.Interrupted;
					record.UpdatedUtc = clock.UtcNow;

					entries[i] = new CatalogEntry(record, null, inspector.Inspect(record));

					interrupted++;
				}
			}

			PersistNow();

			coalesceTimer?.Dispose();

			coalesceTimer = null;

			progressWriteTimer?.Dispose();

			progressWriteTimer = null;

			lock (pendingSync)
				pendingSnapshots.Clear();

			if (interrupted > 0 && notifyComplete)
			{
				Raise(new CatalogNotification(
					ENotificationSeverity.Information,
					"Saved " + entries.Count + " downloads; " + interrupted +
						" running " + (interrupted == 1 ? "transfer" : "transfers") +
						" were recorded as interrupted."));
			}
		}

		private void FlushSnapshotsIgnoringShutdown()
		{
			Dictionary<Guid, TransferSnapshot> drained;

			lock (pendingSync)
			{
				if (pendingSnapshots.Count == 0)
					return;

				drained = pendingSnapshots;

				pendingSnapshots = new Dictionary<Guid, TransferSnapshot>();
			}

			// Re-apply the latest state without correlating new events: the records still need
			// their final progress figures before the catalog is written.
			bool previous = shuttingDown;

			shuttingDown = false;

			try
			{
				ApplyDrainedSnapshots(drained);
			}
			finally
			{
				shuttingDown = previous;
			}
		}

		// ------------------------------------------------------------------
		// Import
		// ------------------------------------------------------------------

		private CommandResult MergeDescriptor(
			PersistedTransferDescriptor descriptor,
			ImportSummary summary)
		{
			string destination = DestinationNormalizer.Normalize(descriptor.DestinationPath);

			string fileName = Path.GetFileName(destination);

			CatalogEntry? existing = FindByDestination(destination);

			if (existing != null)
			{
				// Merge into the existing stable identity. The DownloadId is the row's identity
				// across restarts, so an import must never fork it into a second row (spec 6.4).
				DownloadRecord record = existing.Record.Clone();

				if (!string.IsNullOrWhiteSpace(descriptor.Url))
					record.SourceUrl = descriptor.Url;

				record.TotalBytes = descriptor.TotalBytes;
				record.BytesDownloaded = descriptor.BytesWritten;
				record.LastKnownMode = descriptor.Mode;
				record.LastKnownLifecycle = EDownloadLifecycle.Interrupted;
				record.Resumable = true;
				record.UpdatedUtc = clock.UtcNow;

				AdoptRecord(record, null);

				summary.Merged++;

				return CommandResult.Ok(
					record.DownloadId,
					"Merged '" + fileName + "' into the existing catalog entry.");
			}

			var created = new DownloadRecord
			{
				DownloadId = Guid.NewGuid(),
				SourceUrl = descriptor.Url,
				DestinationPath = destination,
				DisplayName = fileName,
				CreatedUtc = clock.UtcNow,
				UpdatedUtc = clock.UtcNow,
				LastKnownLifecycle = EDownloadLifecycle.Interrupted,
				LastKnownMode = descriptor.Mode,
				TotalBytes = descriptor.TotalBytes,
				BytesDownloaded = descriptor.BytesWritten,
				Resumable = true,
				ChecksumType = EChecksumType.Sha256,
				AllowStreamFallback = true,
				AttemptCount = 0
			};

			AdoptRecord(created, null);

			summary.Imported++;

			return CommandResult.Ok(created.DownloadId, "Imported '" + fileName + "'.");
		}

		private CatalogEntry? FindByDestination(string destination)
		{
			lock (correlationSync)
			{
				return entries.FirstOrDefault(
					e => DestinationNormalizer.AreSame(e.Record.DestinationPath, destination));
			}
		}

		private void ClassifySkippedArtifacts(
			string directory,
			ISet<string> resumablePaths,
			ImportSummary summary)
		{
			string[] entries;

			try
			{
				// Strictly one directory, no recursion: the operator named this folder (spec 6.4).
				entries = Directory.GetFiles(
					directory,
					"*",
					SearchOption.TopDirectoryOnly);
			}
			catch (Exception ex)
			{
				summary.Notes.Add("Could not list '" + directory + "': " + ex.Message);

				return;
			}

			var checkpoints = new List<string>();

			foreach (string path in entries)
			{
				if (path.EndsWith(CheckpointStore.TempExtension, StringComparison.OrdinalIgnoreCase))
				{
					summary.SkippedTemporaryFiles++;

					continue;
				}

				if (!path.EndsWith(CheckpointStore.Extension, StringComparison.OrdinalIgnoreCase))
					continue;

				checkpoints.Add(path);
			}

			summary.Examined = checkpoints.Count + summary.SkippedTemporaryFiles;

			foreach (string path in checkpoints)
			{
				if (resumablePaths.Contains(path))
					continue;

				CheckpointFileSummary classification = inspector.SummarizeFile(path);

				string name = Path.GetFileName(path);

				switch (classification.Status)
				{
					case ECheckpointFileStatus.UnsupportedVersion:
						summary.SkippedUnsupportedVersion++;

						summary.Notes.Add(name + ": " + classification.Detail);

						break;

					case ECheckpointFileStatus.StreamArtifact:
						summary.SkippedStreamArtifacts++;

						summary.Notes.Add(name + ": " + classification.Detail);

						break;

					case ECheckpointFileStatus.Corrupt:
						summary.SkippedCorrupt++;

						summary.Notes.Add(name + ": " + classification.Detail);

						break;

					default:
						// The engine refused a checkpoint it could read, most often because its
						// destination is already occupied by a live job. Report it as skipped
						// rather than pretending it was imported.
						summary.SkippedCorrupt++;

						summary.Notes.Add(
							name + ": skipped by the transfer engine (" + classification.Status + ").");

						break;
				}
			}
		}

		// ------------------------------------------------------------------
		// Errors
		// ------------------------------------------------------------------

		private static string SummarizeError(string text)
		{
			if (string.IsNullOrWhiteSpace(text))
				return "The transfer failed.";

			string trimmed = text.Trim();

			int newline = trimmed.IndexOfAny(new[] { '\r', '\n' });

			// A concise first line for the row, with the full copyable text kept alongside.
			return newline > 0 ? trimmed.Substring(0, newline) : trimmed;
		}

		private static string SummarizeError(Exception ex)
		{
			return ex is AggregateException aggregate && aggregate.InnerExceptions.Count > 0
				? SummarizeError(aggregate.InnerExceptions[0].Message)
				: SummarizeError(ex.Message);
		}

		private static string DescribeError(Exception ex, string destination)
		{
			return ex.GetType().Name + " while starting '" + destination + "': " + ex.Message;
		}

		/// <summary>
		/// Raised when another pending or active operation already owns the destination.
		/// </summary>
		public sealed class DuplicateDestinationException : Exception
		{
			/// <summary>Creates the failure.</summary>
			public DuplicateDestinationException(Guid existingDownloadId, string message)
				: base(message)
			{
				ExistingDownloadId = existingDownloadId;
			}

			/// <summary>The stable identity already occupying the destination.</summary>
			public Guid ExistingDownloadId { get; }
		}
	}
}
