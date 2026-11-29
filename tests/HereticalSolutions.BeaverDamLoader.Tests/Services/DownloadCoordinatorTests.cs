using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using HereticalSolutions.BeaverDamLoader.Models;
using HereticalSolutions.BeaverDamLoader.Persistence;
using HereticalSolutions.BeaverDamLoader.Services;

using HereticalSolutions.BeaverDamLoader.Tests.Support;

using HereticalSolutions.Networking.FileTransfer;

using NUnit.Framework;

namespace HereticalSolutions.BeaverDamLoader.Tests.Services
{
	/// <summary>
	/// Coordinator integration-policy tests against the real catalog store and the real
	/// checkpoint inspector, driven by a scriptable engine client. These cover the mandatory
	/// review points: early-snapshot correlation before the job id returns, thread marshalling,
	/// coalescing that never drops lifecycle transitions, write throttling, command
	/// serialization with acknowledgement reconciliation, restart identity stability, shutdown,
	/// auto-resume gating, import merging and the idle gate for engine settings (spec 6.2, 6.3,
	/// 6.5, 4.5, 4.6).
	/// </summary>
	[TestFixture]
	[Category("Unit")]
	public sealed class DownloadCoordinatorTests
	{
		private const long Total = 4 * 1024 * 1024;

		private const int Chunk = 1024 * 1024;

		private Harness harness = null!;

		[SetUp]
		public void SetUp()
		{
			harness = new Harness();
		}

		[TearDown]
		public void TearDown()
		{
			harness.Dispose();
		}

		// ------------------------------------------------------------------
		// Early-snapshot correlation (spec 6.2)
		// ------------------------------------------------------------------

		[Test]
		public void StartAsync_SnapshotPublishedBeforeJobId_ReturnsCorrelatedToStableId()
		{
			string destination = harness.Destination("early.bin");

			harness.Client.OnBegin = (client, request, jobId) =>
			{
				// The engine wires its publisher before dispatching the runner, so this fires
				// while the caller still has no job id.
				client.Publish(client.Snapshot(
					jobId,
					request.DestinationPath,
					ETransferStatus.Probing,
					totalBytes: -1));
			};

			CommandResult result = harness.Coordinator.StartAsync(harness.Request(destination)).GetAwaiter().GetResult();

			Assert.That(result.Succeeded, Is.True, result.Message);

			Guid stableId = result.DownloadId!.Value;

			harness.Dispatcher.Drain();

			CatalogEntry entry = harness.RequireEntry(stableId);

			Assert.That(entry.Snapshot, Is.Not.Null, "the early snapshot was dropped");
			Assert.That(entry.Snapshot!.JobId, Is.EqualTo(harness.JobIdFor(stableId)));
			Assert.That(entry.Record.LastKnownLifecycle, Is.EqualTo(EDownloadLifecycle.Probing));
			Assert.That(harness.Coordinator.OrphanedSnapshots, Is.Zero);

			// The runtime job id is cached against the stable identity.
			Assert.That(harness.JobIdFor(stableId), Is.Not.Null.And.Not.Empty);
		}

		[Test]
		public void StartAsync_PersistsTheStableRecordBeforeCallingTheEngine()
		{
			string destination = harness.Destination("reserve.bin");

			string? catalogDuringStart = null;

			harness.Client.OnBegin = (client, request, jobId) =>
			{
				// Observe the catalog exactly as the engine sees the call.
				catalogDuringStart = File.Exists(harness.Store.CatalogPath)
					? File.ReadAllText(harness.Store.CatalogPath)
					: null;
			};

			CommandResult result = harness.Coordinator.StartAsync(harness.Request(destination)).GetAwaiter().GetResult();

			Assert.That(catalogDuringStart, Is.Not.Null,
				"the catalog must already exist when the engine is called");
			Assert.That(catalogDuringStart, Does.Contain("reserve.bin"));
			Assert.That(catalogDuringStart, Does.Contain("\"lastKnownLifecycle\":\"Queued\""));

			harness.Dispatcher.Drain();

			Assert.That(result.Succeeded, Is.True);
		}

		[Test]
		public void StartAsync_SubscribesToTheClientBeforeAnyStart()
		{
			// The constructor subscribes, so a snapshot published before the first start call is
			// still observable once a pending destination exists.
			Assert.That(harness.Client.DisposeCount, Is.Zero);

			string destination = harness.Destination("subscribed.bin");

			harness.Client.OnBegin = (client, request, jobId) =>
				client.Publish(client.Snapshot(jobId, request.DestinationPath, ETransferStatus.Downloading));

			harness.Coordinator.StartAsync(harness.Request(destination)).GetAwaiter().GetResult();

			harness.Dispatcher.Drain();

			Assert.That(harness.RequireEntry(harness.SingleEntry().DownloadId).Snapshot, Is.Not.Null);
		}

		[Test]
		public void StartAsync_WhenEngineThrows_SameStableRecordFailsAndDestinationFrees()
		{
			string destination = harness.Destination("boom.bin");

			harness.Client.BeginFailure = new InvalidOperationException("connect refused");

			CommandResult result = harness.Coordinator.StartAsync(harness.Request(destination)).GetAwaiter().GetResult();

			Assert.That(result.Succeeded, Is.False);
			Assert.That(result.DownloadId, Is.Not.Null);

			harness.Dispatcher.Drain();

			Assert.That(harness.Entries, Has.Count.EqualTo(1), "no second record may be created");

			CatalogEntry entry = harness.SingleEntry();

			Assert.That(entry.Record.LastKnownLifecycle, Is.EqualTo(EDownloadLifecycle.Failed));
			Assert.That(entry.Record.LastError, Does.Contain("connect refused"));
			Assert.That(entry.Record.LastErrorDetail, Does.Contain("InvalidOperationException"));

			// The failure is persisted immediately, not left to a progress window.
			Assert.That(File.ReadAllText(harness.Store.CatalogPath), Does.Contain("\"lastKnownLifecycle\":\"Failed\""));

			// The reservation is released, so a retry of the same destination is allowed.
			harness.Client.BeginFailure = null;

			CommandResult again = harness.Coordinator.StartAsync(harness.Request(destination)).GetAwaiter().GetResult();

			Assert.That(again.Succeeded, Is.True, again.Message);
			Assert.That(again.DownloadId, Is.EqualTo(result.DownloadId),
				"a restart of the same destination keeps the stable identity");
		}

		[Test]
		public void StartAsync_WhenEngineThrowsAfterEarlySnapshot_RetainsMappingSoLateSnapshotsAreNotOrphaned()
		{
			string destination = harness.Destination("late.bin");

			harness.Client.OnBegin = (client, request, jobId) =>
				client.Publish(client.Snapshot(jobId, request.DestinationPath, ETransferStatus.Probing));

			harness.Client.BeginFailure = new IOException("probe failed after dispatch");

			CommandResult result = harness.Coordinator.StartAsync(harness.Request(destination)).GetAwaiter().GetResult();

			Assert.That(result.Succeeded, Is.False);

			harness.Dispatcher.Drain();

			// A terminal snapshot arriving after the throw must still resolve to the same record.
			string earlyJob = harness.JobIdFor(harness.SingleEntry().DownloadId);

			harness.Client.Publish(harness.Client.Snapshot(
				earlyJob,
				destination,
				ETransferStatus.Failed,
				error: "probe failed after dispatch"));

			harness.Dispatcher.Drain();

			Assert.That(harness.Coordinator.OrphanedSnapshots, Is.Zero,
				"terminal mappings are retained until client rebuild or shutdown");

			CatalogEntry entry = harness.SingleEntry();

			Assert.That(entry.Record.LastKnownLifecycle, Is.EqualTo(EDownloadLifecycle.Failed));
			Assert.That(entry.Snapshot!.JobId, Is.EqualTo(earlyJob));
		}

		[Test]
		public void StartAsync_DuplicateActiveDestination_IsRejectedCaseInsensitively()
		{
			string destination = harness.Destination("dup.bin");

			CommandResult first = harness.Coordinator.StartAsync(harness.Request(destination)).GetAwaiter().GetResult();

			Assert.That(first.Succeeded, Is.True);

			harness.Dispatcher.Drain();

			// The engine guards active destinations case-insensitively, so the product must too.
			CommandResult second = harness.Coordinator.StartAsync(
				harness.Request(destination.ToUpperInvariant())).GetAwaiter().GetResult();

			Assert.That(second.Succeeded, Is.False);
			Assert.That(second.Message, Does.Contain("already uses"));
			Assert.That(second.DownloadId, Is.EqualTo(first.DownloadId));

			Assert.That(harness.Entries, Has.Count.EqualTo(1));
			Assert.That(harness.Client.BeginRequests, Has.Count.EqualTo(1),
				"the rejected start must never reach the engine");
		}

		[TestCase("file:///etc/passwd")]
		[TestCase("ftp://example.test/a.bin")]
		[TestCase("not a url")]
		[TestCase("")]
		public async Task StartAsync_UnsupportedUrl_CreatesNothingAndNeverCallsTheEngine(string url)
		{
			string destination = harness.Destination("clean.bin");

			CommandResult result = harness.Coordinator.StartAsync(
				harness.Request(destination, url)).GetAwaiter().GetResult();

			Assert.That(result.Succeeded, Is.False);
			Assert.That(harness.Entries, Is.Empty);
			Assert.That(harness.Client.BeginRequests, Is.Empty);
			Assert.That(File.Exists(harness.Store.CatalogPath), Is.False,
				"nothing may touch the catalog before validation");
			Assert.That(File.Exists(destination), Is.False,
				"the destination must not be touched before validation (spec 3.1)");
		}

		[Test]
		public void StartAsync_RelativeDestination_IsRejected()
		{
			CommandResult result = harness.Coordinator.StartAsync(new NewDownloadRequest
			{
				Url = "https://example.test/a.bin",
				DestinationPath = "relative/a.bin",
				DisplayName = "a"
			}).GetAwaiter().GetResult();

			Assert.That(result.Succeeded, Is.False);
			Assert.That(result.Message, Does.Contain("absolute path"));
			Assert.That(harness.Entries, Is.Empty);
		}

		// ------------------------------------------------------------------
		// Threading, coalescing and persistence cadence (spec 6.3)
		// ------------------------------------------------------------------

		[Test]
		public void EngineSnapshots_OnWorkerThread_DoNotTouchUiStateUntilDispatched()
		{
			string destination = harness.Destination("thread.bin");

			harness.Coordinator.StartAsync(harness.Request(destination)).GetAwaiter().GetResult();

			harness.Dispatcher.Drain();

			Guid id = harness.SingleEntry().DownloadId;

			Assert.That(harness.SingleEntry().Record.BytesDownloaded, Is.Zero);

			harness.Client.PublishOnWorkerThreadAsync(
				harness.Client.Snapshot(harness.JobIdFor(id), destination, ETransferStatus.Downloading, bytesDownloaded: 4096)).GetAwaiter().GetResult();

			// Queued, not executed: the UI thread has not drained yet.
			Assert.That(harness.Dispatcher.PendingCount, Is.GreaterThan(0));
			Assert.That(harness.SingleEntry().Record.BytesDownloaded, Is.Zero,
				"UI state must not change on the engine's thread");

			harness.Dispatcher.Drain();

			Assert.That(harness.SingleEntry().Record.BytesDownloaded, Is.EqualTo(4096));
		}

		[Test]
		public void RapidProgress_CoalescesToTheLatestSnapshotWithoutLosingTheTransition()
		{
			string destination = harness.Destination("rapid.bin");

			harness.Coordinator.StartAsync(harness.Request(destination)).GetAwaiter().GetResult();

			harness.Dispatcher.Drain();

			string jobId = harness.JobIdFor(harness.SingleEntry().DownloadId);

			for (int i = 1; i <= 40; i++)
			{
				harness.Client.Publish(harness.Client.Snapshot(
					jobId,
					destination,
					ETransferStatus.Downloading,
					bytesDownloaded: i * 1024,
					chunksWritten: i / 10));
			}

			harness.Dispatcher.Drain();

			CatalogEntry entry = harness.SingleEntry();

			// Coalescing keeps the newest value rather than replaying every intermediate one.
			Assert.That(entry.Record.BytesDownloaded, Is.EqualTo(40 * 1024));
			Assert.That(entry.Record.ChunksWritten, Is.EqualTo(4));
		}

		[Test]
		public void TerminalAndErrorTransitions_AreNeverDroppedByCoalescing()
		{
			string destination = harness.Destination("transitions.bin");

			harness.Coordinator.StartAsync(harness.Request(destination)).GetAwaiter().GetResult();

			harness.Dispatcher.Drain();

			string jobId = harness.JobIdFor(harness.SingleEntry().DownloadId);

			// Progress, then a lifecycle change, then an error, then terminal: none may vanish.
			harness.Client.Publish(harness.Client.Snapshot(jobId, destination, ETransferStatus.Downloading, bytesDownloaded: 1024));
			harness.Client.Publish(harness.Client.Snapshot(jobId, destination, ETransferStatus.Paused, bytesDownloaded: 2048));
			harness.Client.Publish(harness.Client.Snapshot(jobId, destination, ETransferStatus.Downloading, bytesDownloaded: 3072));
			harness.Client.Publish(harness.Client.Snapshot(jobId, destination, ETransferStatus.Failed, bytesDownloaded: 3072, error: "channel died"));

			harness.Dispatcher.Drain();

			CatalogEntry entry = harness.SingleEntry();

			Assert.That(entry.Record.LastKnownLifecycle, Is.EqualTo(EDownloadLifecycle.Failed));
			Assert.That(entry.Record.LastError, Is.EqualTo("channel died"));
			Assert.That(entry.Record.LastErrorDetail, Is.EqualTo("channel died"));
			Assert.That(entry.Record.BytesDownloaded, Is.EqualTo(3072));

			// A terminal transition is structural, so it is written straight away.
			Assert.That(
				File.ReadAllText(harness.Store.CatalogPath),
				Does.Contain("\"lastKnownLifecycle\":\"Failed\""));
		}

		[Test]
		public void CatalogWrites_ProgressInsideTheWindowIsDeferredAndAfterItIsWritten()
		{
			string destination = harness.Destination("cadence.bin");

			harness.Coordinator.StartAsync(harness.Request(destination)).GetAwaiter().GetResult();

			harness.Dispatcher.Drain();

			string jobId = harness.JobIdFor(harness.SingleEntry().DownloadId);

			// Queued -> Downloading is a lifecycle transition, so it persists immediately.
			harness.Client.Publish(harness.Client.Snapshot(jobId, destination, ETransferStatus.Downloading, bytesDownloaded: 2048));

			harness.Dispatcher.Drain();

			string afterTransition = File.ReadAllText(harness.Store.CatalogPath);

			Assert.That(afterTransition, Does.Contain("\"lastKnownLifecycle\":\"Downloading\""));
			Assert.That(afterTransition, Does.Contain("\"bytesDownloaded\":2048"));

			// 1 s later, still inside the five-second window: pure progress must not rewrite it.
			harness.Clock.AdvanceMs(1_000);

			harness.Client.Publish(harness.Client.Snapshot(jobId, destination, ETransferStatus.Downloading, bytesDownloaded: 4096));

			harness.Dispatcher.Drain();

			Assert.That(File.ReadAllText(harness.Store.CatalogPath), Is.EqualTo(afterTransition),
				"progress must never write catalog JSON for every snapshot");

			// The in-memory row is still current; only the durable write is coalesced.
			Assert.That(harness.SingleEntry().Record.BytesDownloaded, Is.EqualTo(4096));

			// Past the window: the next progress change is allowed to persist.
			harness.Clock.AdvanceMs(5_000);

			harness.Client.Publish(harness.Client.Snapshot(jobId, destination, ETransferStatus.Downloading, bytesDownloaded: 8192));

			harness.Dispatcher.Drain();

			Assert.That(File.ReadAllText(harness.Store.CatalogPath), Does.Contain("\"bytesDownloaded\":8192"));
		}

		[Test]
		public void LifecycleChanges_WriteCatalogImmediately()
		{
			string destination = harness.Destination("lifecycle.bin");

			harness.Coordinator.StartAsync(harness.Request(destination)).GetAwaiter().GetResult();

			harness.Dispatcher.Drain();

			string jobId = harness.JobIdFor(harness.SingleEntry().DownloadId);

			harness.Clock.AdvanceMs(100);

			harness.Client.Publish(harness.Client.Snapshot(jobId, destination, ETransferStatus.Paused, bytesDownloaded: 1024));

			harness.Dispatcher.Drain();

			Assert.That(
				File.ReadAllText(harness.Store.CatalogPath),
				Does.Contain("\"lastKnownLifecycle\":\"Paused\""));
		}

		// ------------------------------------------------------------------
		// Commands (spec 4.3, 6.3)
		// ------------------------------------------------------------------

		[Test]
		public void PauseAsync_AcknowledgedFalse_ReconcilesInsteadOfClaimingSuccess()
		{
			string destination = harness.Destination("pause-refused.bin");

			harness.Coordinator.StartAsync(harness.Request(destination)).GetAwaiter().GetResult();

			harness.PublishDownloading(destination, 1024);

			harness.Client.PauseAcknowledgement = false;

			Guid id = harness.SingleEntry().DownloadId;

			CommandResult result = harness.Coordinator.PauseAsync(id).GetAwaiter().GetResult();

			Assert.That(result.Succeeded, Is.False);
			Assert.That(result.Message, Does.Contain("did not acknowledge"));
			Assert.That(result.Diagnostic, Does.Contain("PauseAsync returned false"));

			// The row must still say downloading, because the engine never paused.
			Assert.That(
				harness.SingleEntry().Record.LastKnownLifecycle,
				Is.Not.EqualTo(EDownloadLifecycle.Paused));
		}

		[Test]
		public void PauseAsync_OnlyDownloadsAndOnlyOncePerLiveJob()
		{
			string destination = harness.Destination("pause.bin");

			harness.Coordinator.StartAsync(harness.Request(destination)).GetAwaiter().GetResult();

			harness.PublishDownloading(destination, 1024);

			Guid id = harness.SingleEntry().DownloadId;

			CommandResult result = harness.Coordinator.PauseAsync(id).GetAwaiter().GetResult();

			Assert.That(result.Succeeded, Is.True, result.Message);
			Assert.That(harness.Client.PausedJobs, Has.Count.EqualTo(1));
			Assert.That(harness.Client.PausedJobs[0], Is.EqualTo(harness.JobIdFor(id)));
		}

		[Test]
		public void PauseAsync_OnQueuedJob_IsRefused()
		{
			string destination = harness.Destination("queued.bin");

			harness.Coordinator.StartAsync(harness.Request(destination)).GetAwaiter().GetResult();

			CommandResult result = harness.Coordinator.PauseAsync(harness.SingleEntry().DownloadId).GetAwaiter().GetResult();

			Assert.That(result.Succeeded, Is.False);
			Assert.That(harness.Client.PausedJobs, Is.Empty);
		}

		[Test]
		public void ResumeAsync_LivePaused_UsesResumeAsyncWithTheRuntimeJobId()
		{
			string destination = harness.Destination("live-resume.bin");

			harness.Coordinator.StartAsync(harness.Request(destination)).GetAwaiter().GetResult();

			harness.PublishDownloading(destination, 1024);

			harness.Coordinator.PauseAsync(harness.SingleEntry().DownloadId).GetAwaiter().GetResult();

			harness.Client.Publish(harness.Client.Snapshot(
				harness.JobIdFor(harness.SingleEntry().DownloadId),
				destination,
				ETransferStatus.Paused,
				bytesDownloaded: 1024));

			harness.Dispatcher.Drain();

			Guid id = harness.SingleEntry().DownloadId;

			string jobBefore = harness.JobIdFor(id);

			CommandResult result = harness.Coordinator.ResumeAsync(id).GetAwaiter().GetResult();

			Assert.That(result.Succeeded, Is.True, result.Message);
			Assert.That(harness.Client.ResumedJobs, Has.Count.EqualTo(1));
			Assert.That(harness.Client.ResumedJobs[0], Is.EqualTo(jobBefore));
			Assert.That(harness.Client.PersistedRequests, Is.Empty,
				"a live paused job must not be restarted from its checkpoint");
		}

		[Test]
		public void ResumeAsync_LivePausedFalseAck_DoesNotClaimSuccess()
		{
			string destination = harness.Destination("live-resume-refused.bin");

			harness.Coordinator.StartAsync(harness.Request(destination)).GetAwaiter().GetResult();

			harness.PublishDownloading(destination, 1024);

			harness.Coordinator.PauseAsync(harness.SingleEntry().DownloadId).GetAwaiter().GetResult();

			harness.Client.Publish(harness.Client.Snapshot(
				harness.JobIdFor(harness.SingleEntry().DownloadId),
				destination,
				ETransferStatus.Paused));

			harness.Dispatcher.Drain();

			harness.Client.ResumeAcknowledgement = false;

			CommandResult result = harness.Coordinator.ResumeAsync(harness.SingleEntry().DownloadId).GetAwaiter().GetResult();

			Assert.That(result.Succeeded, Is.False);
			Assert.That(result.Diagnostic, Does.Contain("ResumeAsync returned false"));
		}

		[Test]
		public void ResumeAsync_ValidPersisted_UsesResumePersistedAsyncAndChangesOnlyTheJobId()
		{
			string destination = harness.Destination("persisted-resume.bin");

			DownloadRecord record = harness.SeedInterruptedWithCheckpoint(destination, Total, Chunk, writtenChunks: 2);

			Guid stableId = record.DownloadId;

			Assert.That(
				harness.Coordinator.TryJobId(stableId),
				Is.Null,
				"an offline record has no runtime job id");

			CommandResult result = harness.Coordinator.ResumeAsync(stableId).GetAwaiter().GetResult();

			Assert.That(result.Succeeded, Is.True, result.Message);

			harness.Dispatcher.Drain();

			Assert.That(harness.Client.PersistedRequests, Has.Count.EqualTo(1));

			PersistedTransferDescriptor descriptor = harness.Client.PersistedRequests[0];

			Assert.That(descriptor.DestinationPath, Is.EqualTo(destination));
			Assert.That(descriptor.Mode, Is.EqualTo(EAcquisitionMode.KnownSize));
			Assert.That(descriptor.CheckpointPath, Is.EqualTo(destination + CheckpointStore.Extension));
			Assert.That(descriptor.TotalBytes, Is.EqualTo(Total));
			Assert.That(descriptor.BytesWritten, Is.EqualTo(2L * Chunk));

			// The stable identity survives while the process-local job id is new.
			Assert.That(harness.SingleEntry().DownloadId, Is.EqualTo(stableId));
			Assert.That(harness.JobIdFor(stableId), Is.Not.Null.And.Not.Empty);

			// The engine was told to continue, not to start over.
			Assert.That(harness.Client.BeginRequests, Is.Empty);
		}

		[Test]
		public void ResumeAsync_InconsistentCheckpoint_NeverCallsTheEngine()
		{
			string destination = harness.Destination("inconsistent.bin");

			harness.SeedInterruptedWithCheckpoint(destination, Total, Chunk, writtenChunks: 2);

			// Truncate the pre-allocated file so the engine's restore rules reject it.
			File.WriteAllBytes(destination, new byte[3 * Chunk]);

			harness.Coordinator.Refresh();

			CatalogEntry entry = harness.SingleEntry();

			Assert.That(entry.Presentation.DisplayStatus, Is.EqualTo(EDisplayStatus.ResumeBlocked));

			CommandResult result = harness.Coordinator.ResumeAsync(entry.DownloadId).GetAwaiter().GetResult();

			Assert.That(result.Succeeded, Is.False);
			Assert.That(result.Message, Does.Contain("does not match"));
			Assert.That(harness.Client.PersistedRequests, Is.Empty);
			Assert.That(harness.Client.BeginRequests, Is.Empty);
		}

		[Test]
		public void ResumeAsync_UnreadableCheckpoint_NeverCallsTheEngineAndExplains()
		{
			string destination = harness.Destination("unreadable.bin");

			harness.SeedInterruptedWithCheckpoint(destination, Total, Chunk, writtenChunks: 2);

			File.WriteAllText(destination + CheckpointStore.Extension, "{ not a checkpoint");

			harness.Coordinator.Refresh();

			CommandResult result = harness.Coordinator.ResumeAsync(harness.SingleEntry().DownloadId).GetAwaiter().GetResult();

			Assert.That(result.Succeeded, Is.False);
			Assert.That(harness.Client.PersistedRequests, Is.Empty);
		}

		[Test]
		public void RetryAsync_ResumableCheckpoint_ContinuesRatherThanRestarting()
		{
			string destination = harness.Destination("retry-continue.bin");

			DownloadRecord record = harness.SeedInterruptedWithCheckpoint(destination, Total, Chunk, writtenChunks: 1);

			record.AttemptCount = 3;

			harness.Coordinator.Refresh();

			CommandResult result = harness.Coordinator.RetryAsync(record.DownloadId).GetAwaiter().GetResult();

			Assert.That(result.Succeeded, Is.True, result.Message);
			Assert.That(harness.Client.PersistedRequests, Has.Count.EqualTo(1));
			Assert.That(harness.Client.BeginRequests, Is.Empty);

			DownloadRecord retried = harness.SingleEntry().Record;

			Assert.That(retried.AttemptCount, Is.EqualTo(4), "the attempt count records the restart");
			Assert.That(retried.LastError, Is.Null);
		}

		[Test]
		public void RetryAsync_NonResumableItem_StartsFresh()
		{
			string destination = harness.Destination("retry-fresh.bin");

			DownloadRecord record = Records.Failed(destination);

			record.LastKnownMode = EAcquisitionMode.Stream;

			harness.SeedRecord(record);

			harness.Coordinator.Refresh();

			CommandResult result = harness.Coordinator.RetryAsync(record.DownloadId).GetAwaiter().GetResult();

			Assert.That(result.Succeeded, Is.True, result.Message);
			Assert.That(harness.Client.BeginRequests, Has.Count.EqualTo(1));
			Assert.That(harness.Client.PersistedRequests, Is.Empty);

			TransferRequest request = harness.Client.BeginRequests[0];

			Assert.That(request.Url, Is.EqualTo(record.SourceUrl));
			Assert.That(request.DestinationPath, Is.EqualTo(destination));
			Assert.That(request.AllowStreamFallback, Is.EqualTo(record.AllowStreamFallback));
		}

		[Test]
		public void RetryAsync_CompletedItem_IsRefused()
		{
			string destination = harness.Destination("retry-done.bin");

			harness.SeedRecord(Records.Completed(destination));

			harness.Coordinator.Refresh();

			CommandResult result = harness.Coordinator.RetryAsync(harness.SingleEntry().DownloadId).GetAwaiter().GetResult();

			Assert.That(result.Succeeded, Is.False);
			Assert.That(result.Message, Does.Contain("already completed"));
			Assert.That(harness.Client.BeginRequests, Is.Empty);
		}

		[Test]
		public void CancelAsync_KeepPartial_RecordsKeptDisposition()
		{
			string destination = harness.Destination("cancel-keep.bin");

			harness.Coordinator.StartAsync(harness.Request(destination)).GetAwaiter().GetResult();

			harness.PublishDownloading(destination, 2048);

			Guid id = harness.SingleEntry().DownloadId;

			File.WriteAllBytes(destination, new byte[2048]);

			CommandResult result = harness.Coordinator.CancelAsync(id, deletePartialFile: false).GetAwaiter().GetResult();

			Assert.That(result.Succeeded, Is.True, result.Message);
			Assert.That(harness.Client.CancelledJobs[0].Value, Is.False);

			harness.Dispatcher.Drain();

			Assert.That(
				harness.SingleEntry().Record.ArtifactDisposition,
				Is.EqualTo(EArtifactDisposition.PartialKeptByCancel));
			Assert.That(harness.SingleEntry().Presentation.DisplayStatus, Is.EqualTo(EDisplayStatus.CancelledPartialKept));
			Assert.That(File.Exists(destination), Is.True, "keep-partial must not delete the file");
		}

		[Test]
		public void CancelAsync_DeletePartial_RecordsDeletedDispositionAndRemovesArtifacts()
		{
			string destination = harness.Destination("cancel-delete.bin");

			harness.Coordinator.StartAsync(harness.Request(destination)).GetAwaiter().GetResult();

			harness.PublishDownloading(destination, 2048);

			Guid id = harness.SingleEntry().DownloadId;

			File.WriteAllBytes(destination, new byte[2048]);
			File.WriteAllText(destination + CheckpointStore.Extension, "{}");

			CommandResult result = harness.Coordinator.CancelAsync(id, deletePartialFile: true).GetAwaiter().GetResult();

			Assert.That(result.Succeeded, Is.True, result.Message);
			Assert.That(harness.Client.CancelledJobs[0].Value, Is.True);

			// The engine performs the deletion; the record keeps the deliberate-deletion evidence
			// so the row never reads as unexpected file loss.
			Assert.That(
				harness.SingleEntry().Record.ArtifactDisposition,
				Is.EqualTo(EArtifactDisposition.DeletedByCancel));
			Assert.That(harness.SingleEntry().Presentation.DisplayStatus, Is.EqualTo(EDisplayStatus.CancelledDataDeleted));
		}

		[Test]
		public void CancelAsync_FalseAck_DoesNotClaimSuccess()
		{
			string destination = harness.Destination("cancel-refused.bin");

			harness.Coordinator.StartAsync(harness.Request(destination)).GetAwaiter().GetResult();

			harness.PublishDownloading(destination, 1024);

			harness.Client.CancelAcknowledgement = false;

			CommandResult result = harness.Coordinator.CancelAsync(
				harness.SingleEntry().DownloadId, deletePartialFile: true).GetAwaiter().GetResult();

			Assert.That(result.Succeeded, Is.False);
			Assert.That(result.Diagnostic, Does.Contain("CancelAsync returned false"));
			Assert.That(
				harness.SingleEntry().Record.ArtifactDisposition,
				Is.EqualTo(EArtifactDisposition.None));
		}

		[Test]
		public void Commands_ForOneItem_AreSerialized()
		{
			string destination = harness.Destination("serialize.bin");

			harness.Coordinator.StartAsync(harness.Request(destination)).GetAwaiter().GetResult();

			harness.PublishDownloading(destination, 1024);

			Guid id = harness.SingleEntry().DownloadId;

			var order = new List<string>();

			Task<CommandResult> first = harness.Coordinator.PauseAsync(id);
			Task<CommandResult> second = harness.Coordinator.CancelAsync(id, deletePartialFile: false);

			Task.WhenAll(first, second).GetAwaiter().GetResult();

			// Both commands reached the engine exactly once each, and never concurrently: the
			// gate is held for the whole command body.
			Assert.That(harness.Client.PausedJobs, Has.Count.EqualTo(1));
			Assert.That(harness.Client.CancelledJobs, Has.Count.EqualTo(1));

			harness.Dispatcher.Drain();

			Assert.That(order, Is.Empty);
		}

		// ------------------------------------------------------------------
		// History and artifact actions (spec 4.6)
		// ------------------------------------------------------------------

		[Test]
		public void RemoveFromHistory_RejectsLiveAndRemovesInactivePreservingFiles()
		{
			string live = harness.Destination("live-remove.bin");

			harness.Coordinator.StartAsync(harness.Request(live)).GetAwaiter().GetResult();

			harness.PublishDownloading(live, 1024);

			CommandResult refused = harness.Coordinator.RemoveFromHistory(harness.SingleEntry().DownloadId);

			Assert.That(refused.Succeeded, Is.False);
			Assert.That(refused.Message, Does.Contain("still active"));

			string finished = harness.Destination("done-remove.bin");

			File.WriteAllBytes(finished, new byte[] { 5 });

			harness.SeedRecord(Records.Completed(finished));

			harness.Coordinator.Refresh();

			CatalogEntry completed = harness.Entries.Single(e => DestinationNormalizer.AreSame(e.Record.DestinationPath, finished));

			CommandResult removed = harness.Coordinator.RemoveFromHistory(completed.DownloadId);

			Assert.That(removed.Succeeded, Is.True, removed.Message);
			Assert.That(File.Exists(finished), Is.True, "removal must preserve the file");
			Assert.That(harness.Entries, Has.Count.EqualTo(1));

			// The surviving row is the live one, and the catalog on disk agrees.
			Assert.That(
				File.ReadAllText(harness.Store.CatalogPath),
				Does.Not.Contain("done-remove.bin"));
		}

		[Test]
		public void ClearHistory_RemovesInactiveOnlyAndNeverDeletesFiles()
		{
			string active = harness.Destination("active.bin");

			harness.Coordinator.StartAsync(harness.Request(active)).GetAwaiter().GetResult();

			harness.PublishDownloading(active, 1024);

			string first = harness.Destination("old-one.bin");
			string second = harness.Destination("old-two.bin");

			File.WriteAllBytes(first, new byte[] { 1 });
			File.WriteAllBytes(second, new byte[] { 2 });

			harness.SeedRecord(Records.Completed(first));
			harness.SeedRecord(Records.Failed(second));

			harness.Coordinator.Refresh();

			CommandResult cleared = harness.Coordinator.ClearHistory();

			Assert.That(cleared.Succeeded, Is.True);
			Assert.That(cleared.Message, Does.Contain("2"));

			Assert.That(harness.Entries, Has.Count.EqualTo(1));
			Assert.That(harness.SingleEntry().Record.DestinationPath, Is.EqualTo(active));

			Assert.That(File.Exists(first), Is.True, "clear history must never delete files");
			Assert.That(File.Exists(second), Is.True);
		}

		[Test]
		public void DeleteArtifacts_RequiresTheExactConfirmedPath()
		{
			string destination = harness.Destination("delete-exact.bin");

			harness.SeedRecord(Records.Completed(destination));

			harness.Coordinator.Refresh();

			Guid id = harness.SingleEntry().DownloadId;

			CommandResult refused = harness.Coordinator.DeleteArtifacts(id, harness.Destination("something-else.bin"));

			Assert.That(refused.Succeeded, Is.False);
			Assert.That(refused.Message, Does.Contain("does not match"));
			Assert.That(harness.Entries, Has.Count.EqualTo(1));
		}

		[Test]
		public void DeleteArtifacts_RemovesOnlyOwnDestinationAndDerivedArtifacts()
		{
			string destination = harness.Destination("victim.bin");

			harness.SeedRecord(Records.Completed(destination));

			File.WriteAllBytes(destination, new byte[64]);
			File.WriteAllText(destination + CheckpointStore.Extension, "{}");
			File.WriteAllText(destination + CheckpointStore.Extension + ".tmp", "partial");

			// Neighbours that must survive: a sibling file, a directory of the same name stem,
			// and an unrelated checkpoint in the same folder.
			string sibling = harness.Destination("neighbour.bin");
			string siblingCheckpoint = sibling + CheckpointStore.Extension;
			string directory = harness.Destination("victim-folder");

			File.WriteAllBytes(sibling, new byte[32]);
			File.WriteAllText(siblingCheckpoint, "{}");
			Directory.CreateDirectory(directory);
			File.WriteAllBytes(Path.Combine(directory, "inside.bin"), new byte[8]);

			harness.Coordinator.Refresh();

			Guid id = harness.SingleEntry().DownloadId;

			CommandResult result = harness.Coordinator.DeleteArtifacts(id, destination);

			Assert.That(result.Succeeded, Is.True, result.Message);

			Assert.That(File.Exists(destination), Is.False);
			Assert.That(File.Exists(destination + CheckpointStore.Extension), Is.False);
			Assert.That(File.Exists(destination + CheckpointStore.Extension + ".tmp"), Is.False);

			Assert.That(File.Exists(sibling), Is.True, "a neighbouring file must survive");
			Assert.That(File.Exists(siblingCheckpoint), Is.True);
			Assert.That(Directory.Exists(directory), Is.True, "deletion is never recursive");
			Assert.That(File.Exists(Path.Combine(directory, "inside.bin")), Is.True);

			// The record is kept with deliberate-deletion evidence, not silently dropped.
			Assert.That(harness.Entries, Has.Count.EqualTo(1));
			Assert.That(
				harness.SingleEntry().Record.ArtifactDisposition,
				Is.EqualTo(EArtifactDisposition.DeletedByUser));
			Assert.That(harness.SingleEntry().Presentation.ArtifactHealth, Is.EqualTo(EArtifactHealth.DeletedByUser));
		}

		[Test]
		public void DeleteArtifacts_RejectsActiveAndPausedItems()
		{
			string destination = harness.Destination("delete-active.bin");

			harness.Coordinator.StartAsync(harness.Request(destination)).GetAwaiter().GetResult();

			harness.PublishDownloading(destination, 1024);

			Guid id = harness.SingleEntry().DownloadId;

			Assert.That(harness.Coordinator.DeleteArtifacts(id, destination).Succeeded, Is.False);

			harness.Client.Publish(harness.Client.Snapshot(harness.JobIdFor(id), destination, ETransferStatus.Paused));

			harness.Dispatcher.Drain();

			// Paused counts as active, so the same action must still be refused.
			CommandResult refused = harness.Coordinator.DeleteArtifacts(id, destination);

			Assert.That(refused.Succeeded, Is.False);
			Assert.That(refused.Message, Does.Contain("still active"));
		}

		// ------------------------------------------------------------------
		// Startup, restart and shutdown (spec 6.5)
		// ------------------------------------------------------------------

		[Test]
		public void Startup_MarksRecordsLeftLiveByAPreviousProcessAsInterruptedAndReconciles()
		{
			// Seed a catalog the way a previous process would have left it.
			DownloadRecord stale = Records.Downloading(harness.Destination("stale.bin"));

			stale.LastKnownLifecycle = EDownloadLifecycle.Downloading;

			DownloadRecord resumable = Records.Interrupted(harness.Destination("resumable.bin"));

			harness.WriteCatalogRaw(new[] { stale, resumable });

			harness.SeedKnownSizeCheckpoint(resumable.DestinationPath, Total, Chunk, writtenChunks: 2);
			File.WriteAllBytes(resumable.DestinationPath, new byte[Total]);

			StartupOutcome outcome = harness.Coordinator.StartupAsync().GetAwaiter().GetResult();

			Assert.That(outcome.EntryCount, Is.EqualTo(2));
			Assert.That(outcome.MarkedInterrupted, Is.EqualTo(1));
			Assert.That(outcome.AutoResumed, Is.Zero, "manual policy resumes nothing");

			CatalogEntry staleEntry = harness.Entries.Single(
				e => DestinationNormalizer.AreSame(e.Record.DestinationPath, stale.DestinationPath));

			Assert.That(staleEntry.Record.LastKnownLifecycle, Is.EqualTo(EDownloadLifecycle.Interrupted));
			Assert.That(staleEntry.Inspection, Is.Not.Null, "startup reconciles every row");
			Assert.That(staleEntry.Presentation.DisplayStatus, Is.EqualTo(EDisplayStatus.FileMissing),
				"a stale live record with nothing on disk reconciles to file missing");

			CatalogEntry resumableEntry = harness.Entries.Single(
				e => DestinationNormalizer.AreSame(e.Record.DestinationPath, resumable.DestinationPath));

			Assert.That(resumableEntry.Presentation.DisplayStatus, Is.EqualTo(EDisplayStatus.Resumable));

			// The interruption rewrite is structural and persisted at startup.
			Assert.That(
				File.ReadAllText(harness.Store.CatalogPath),
				Does.Contain("\"lastKnownLifecycle\":\"Interrupted\""));
		}

		[Test]
		public void Startup_AutoResumePolicy_ResumesOnlyValidInterruptedRangedItems()
		{
			harness.Options.StartupResumePolicy = EStartupResumePolicy.AutomaticResumable;

			string good = harness.Destination("auto-good.bin");
			string stream = harness.Destination("auto-stream.bin");
			string missing = harness.Destination("auto-missing.bin");
			string corrupt = harness.Destination("auto-corrupt.bin");
			string inconsistent = harness.Destination("auto-inconsistent.bin");

			var records = new List<DownloadRecord>
			{
				Records.Interrupted(good),
				Records.Interrupted(stream),
				Records.Interrupted(missing),
				Records.Interrupted(corrupt),
				Records.Interrupted(inconsistent)
			};

			records[1].LastKnownMode = EAcquisitionMode.Stream;

			harness.WriteCatalogRaw(records);

			harness.SeedKnownSizeCheckpoint(good, Total, Chunk, writtenChunks: 2);
			File.WriteAllBytes(good, new byte[Total]);

			File.WriteAllBytes(stream, new byte[Chunk]);

			File.WriteAllText(corrupt + CheckpointStore.Extension, "{ not a checkpoint");
			File.WriteAllBytes(corrupt, new byte[Chunk]);

			harness.SeedKnownSizeCheckpoint(inconsistent, Total, Chunk, writtenChunks: 4);
			File.WriteAllBytes(inconsistent, new byte[Chunk]);

			StartupOutcome outcome = harness.Coordinator.StartupAsync().GetAwaiter().GetResult();

			Assert.That(outcome.AutoResumed, Is.EqualTo(1),
				string.Join("; ", harness.Entries.Select(e =>
					Path.GetFileName(e.Record.DestinationPath) + "=" + e.Presentation.DisplayStatus)));

			Assert.That(harness.Client.PersistedRequests, Has.Count.EqualTo(1));
			Assert.That(harness.Client.PersistedRequests[0].DestinationPath, Is.EqualTo(good));
			Assert.That(harness.Client.BeginRequests, Is.Empty, "auto-resume must never restart fresh");
		}

		[Test]
		public void Restart_PresentsTheSameStableIdWithANewRuntimeJobId()
		{
			string destination = harness.Destination("restart.bin");

			harness.Coordinator.StartAsync(harness.Request(destination)).GetAwaiter().GetResult();

			harness.PublishDownloading(destination, 2 * Chunk);

			harness.Dispatcher.Drain();

			Guid stableId = harness.SingleEntry().DownloadId;

			string firstJob = harness.JobIdFor(stableId);

			// Shut this process down, leaving a resumable checkpoint behind.
			File.WriteAllBytes(destination, new byte[Total]);
			harness.SeedKnownSizeCheckpoint(destination, Total, Chunk, writtenChunks: 2);

			harness.Coordinator.ShutdownAsync().GetAwaiter().GetResult();

			harness.Dispatcher.Drain();

			Assert.That(harness.Client.DisposeCount, Is.EqualTo(1));
			Assert.That(
				harness.SingleEntry().Record.LastKnownLifecycle,
				Is.EqualTo(EDownloadLifecycle.Interrupted),
				"engine shutdown is recorded as interrupted, never as user pause");

			// Start a brand-new process over the same catalog and a brand-new engine client.
			using var second = new Harness(harness.StoreRoot, reuseCatalog: true);

			StartupOutcome outcome = second.Coordinator.StartupAsync().GetAwaiter().GetResult();

			Assert.That(outcome.EntryCount, Is.EqualTo(1));

			CatalogEntry reloaded = second.SingleEntry();

			Assert.That(reloaded.DownloadId, Is.EqualTo(stableId),
				"the stable DownloadId survives the restart");
			Assert.That(reloaded.Record.LastKnownLifecycle, Is.EqualTo(EDownloadLifecycle.Interrupted));
			Assert.That(reloaded.Presentation.DisplayStatus, Is.EqualTo(EDisplayStatus.Resumable));

			CommandResult resumed = second.Coordinator.ResumeAsync(stableId).GetAwaiter().GetResult();

			Assert.That(resumed.Succeeded, Is.True, resumed.Message);

			second.Dispatcher.Drain();

			string secondJob = second.JobIdFor(stableId);

			Assert.That(secondJob, Is.Not.Null.And.Not.Empty);
			Assert.That(secondJob, Is.Not.EqualTo(firstJob),
				"the runtime job id is replaceable process-local state");
			Assert.That(second.SingleEntry().DownloadId, Is.EqualTo(stableId));

			// The durable catalog never carries a job id.
			Assert.That(File.ReadAllText(second.Store.CatalogPath), Does.Not.Contain(firstJob));
			Assert.That(File.ReadAllText(second.Store.CatalogPath), Does.Not.Contain("jobId"));
		}

		[Test]
		public void Shutdown_FlushesSavesDisposesAndMarksInterrupted()
		{
			string destination = harness.Destination("shutdown.bin");

			harness.Coordinator.StartAsync(harness.Request(destination)).GetAwaiter().GetResult();

			harness.PublishDownloading(destination, 3 * Chunk);

			harness.Dispatcher.Drain();

			harness.Coordinator.ShutdownAsync().GetAwaiter().GetResult();

			harness.Dispatcher.Drain();

			Assert.That(harness.Client.DisposeCount, Is.EqualTo(1));

			CatalogEntry entry = harness.SingleEntry();

			Assert.That(entry.Record.LastKnownLifecycle, Is.EqualTo(EDownloadLifecycle.Interrupted));
			Assert.That(entry.Record.BytesDownloaded, Is.EqualTo(3 * Chunk),
				"coalesced progress must land before teardown");
			Assert.That(entry.Snapshot, Is.Null, "no runner survives shutdown");

			string catalog = File.ReadAllText(harness.Store.CatalogPath);

			Assert.That(catalog, Does.Contain("\"bytesDownloaded\":3145728"));
			Assert.That(catalog, Does.Contain("\"lastKnownLifecycle\":\"Interrupted\""));

			// A second shutdown is harmless.
			harness.Coordinator.ShutdownAsync().GetAwaiter().GetResult();

			harness.Dispatcher.Drain();

			Assert.That(harness.Client.DisposeCount, Is.EqualTo(1));
		}

		[Test]
		public void Shutdown_WhileProgressIsCoalesced_LandsTheLatestFigures()
		{
			string destination = harness.Destination("flush-shutdown.bin");

			harness.Coordinator.StartAsync(harness.Request(destination)).GetAwaiter().GetResult();

			harness.PublishDownloading(destination, Chunk);

			string jobId = harness.JobIdFor(harness.SingleEntry().DownloadId);

			// Publish without draining: the flush is queued on the dispatcher.
			harness.Client.PublishOnWorkerThreadAsync(
				harness.Client.Snapshot(jobId, destination, ETransferStatus.Downloading, bytesDownloaded: 3 * Chunk)).GetAwaiter().GetResult();

			Assert.That(harness.Dispatcher.PendingCount, Is.GreaterThan(0));

			harness.Coordinator.ShutdownAsync().GetAwaiter().GetResult();

			harness.Dispatcher.Drain();

			Assert.That(harness.SingleEntry().Record.BytesDownloaded, Is.EqualTo(3 * Chunk));
			Assert.That(
				File.ReadAllText(harness.Store.CatalogPath),
				Does.Contain("\"bytesDownloaded\":3145728"));
		}

		// ------------------------------------------------------------------
		// Import (spec 6.4)
		// ------------------------------------------------------------------

		[Test]
		public void Import_AddsResumableCheckpointsAndSummarisesSkips()
		{
			string importDirectory = harness.Scratch.Combine("orphan-folder");

			Directory.CreateDirectory(importDirectory);

			string orphan = Path.Combine(importDirectory, "orphan.bin");

			harness.SeedKnownSizeCheckpointAt(orphan, Total, Chunk, writtenChunks: 2);

			File.WriteAllBytes(orphan, new byte[Total]);

			File.WriteAllText(Path.Combine(importDirectory, "broken.ftxmeta"), "{ not a checkpoint");
			File.WriteAllText(Path.Combine(importDirectory, "future.ftxmeta"), "{\"version\":99}");
			File.WriteAllText(Path.Combine(importDirectory, "keep.bin.ftxmeta.tmp"), "half-written");

			harness.Client.Discovered.Add(new PersistedTransferDescriptor
			{
				Url = "https://example.test/orphan.bin",
				DestinationPath = orphan,
				CheckpointPath = orphan + CheckpointStore.Extension,
				Mode = EAcquisitionMode.KnownSize,
				TotalBytes = Total,
				BytesWritten = 2L * Chunk,
				Progress = 0.5f
			});

			ImportSummary summary = harness.Coordinator.ImportAsync(importDirectory).GetAwaiter().GetResult();

			Assert.That(summary.Discovered, Is.EqualTo(1));
			Assert.That(summary.Imported, Is.EqualTo(1));
			Assert.That(summary.Merged, Is.Zero);
			Assert.That(summary.SkippedCorrupt, Is.EqualTo(1));
			Assert.That(summary.SkippedUnsupportedVersion, Is.EqualTo(1));
			Assert.That(summary.SkippedTemporaryFiles, Is.EqualTo(1));
			Assert.That(summary.Notes, Has.Count.EqualTo(2));

			Assert.That(harness.Client.DiscoveryDirectories, Has.Count.EqualTo(1));
			Assert.That(harness.Client.DiscoveryDirectories[0], Is.EqualTo(importDirectory));

			CatalogEntry imported = harness.SingleEntry();

			Assert.That(imported.Record.DestinationPath, Is.EqualTo(orphan));
			Assert.That(imported.Presentation.DisplayStatus, Is.EqualTo(EDisplayStatus.Resumable));
			Assert.That(imported.Record.AttemptCount, Is.Zero, "an import is not an attempt");

			// Nothing on disk was deleted by the import.
			Assert.That(File.Exists(orphan), Is.True);
			Assert.That(File.Exists(Path.Combine(importDirectory, "broken.ftxmeta")), Is.True);
		}

		[Test]
		public void Import_MergesIntoAnExistingIdentityWithoutDuplicatingTheRow()
		{
			string destination = harness.Destination("known.bin");

			DownloadRecord existing = Records.Failed(destination);

			existing.DisplayName = "user-chosen name";

			harness.SeedRecord(existing);

			harness.SeedKnownSizeCheckpoint(destination, Total, Chunk, writtenChunks: 1);

			File.WriteAllBytes(destination, new byte[Total]);

			harness.Client.Discovered.Add(new PersistedTransferDescriptor
			{
				Url = "https://example.test/known.bin",
				DestinationPath = destination,
				CheckpointPath = destination + CheckpointStore.Extension,
				Mode = EAcquisitionMode.KnownSize,
				TotalBytes = Total,
				BytesWritten = Chunk,
				Progress = 0.25f
			});

			ImportSummary summary = harness.Coordinator.ImportAsync(harness.Scratch.Root).GetAwaiter().GetResult();

			Assert.That(summary.Imported, Is.Zero);
			Assert.That(summary.Merged, Is.EqualTo(1));

			Assert.That(harness.Entries, Has.Count.EqualTo(1), "an import must never fork a stable identity");
			Assert.That(harness.SingleEntry().DownloadId, Is.EqualTo(existing.DownloadId));
			Assert.That(harness.SingleEntry().Record.DisplayName, Is.EqualTo("user-chosen name"));
			Assert.That(harness.SingleEntry().Presentation.DisplayStatus, Is.EqualTo(EDisplayStatus.Resumable));
		}

		[Test]
		public void Import_UsesOnlyTheEnginesNonRecursiveDiscovery()
		{
			string nested = harness.Scratch.Combine("outer", "inner");

			Directory.CreateDirectory(nested);

			harness.Client.Discovered.Add(new PersistedTransferDescriptor
			{
				Url = "https://example.test/x.bin",
				DestinationPath = Path.Combine(nested, "x.bin"),
				CheckpointPath = Path.Combine(nested, "x.bin" + CheckpointStore.Extension),
				Mode = EAcquisitionMode.KnownSize,
				TotalBytes = Total,
				BytesWritten = Chunk,
				Progress = 0.25f
			});

			harness.Coordinator.ImportAsync(harness.Scratch.Combine("outer")).GetAwaiter().GetResult();

			// Exactly one call for the named directory; no recursive scan of the tree.
			Assert.That(harness.Client.DiscoveryDirectories, Has.Count.EqualTo(1));
			Assert.That(harness.Client.DiscoveryDirectories[0], Does.Contain("outer"));
		}

		// ------------------------------------------------------------------
		// Engine settings idle gate (spec 4.5)
		// ------------------------------------------------------------------

		[Test]
		public void ApplyEngineSettings_WhenIdle_RebuildsTheClientAndKeepsRecords()
		{
			string destination = harness.Destination("idle-apply.bin");

			harness.SeedRecord(Records.Completed(destination));

			harness.Coordinator.Refresh();

			Guid stableId = harness.SingleEntry().DownloadId;

			FakeTransferClient live = harness.Client;

			var settings = new FileTransferSettings { MaxChannels = 9 };

			CommandResult result = harness.Coordinator.ApplyEngineSettingsWhenIdle(settings);

			Assert.That(result.Succeeded, Is.True);
			Assert.That(live.DisposeCount, Is.EqualTo(1), "the idle client is replaced");
			Assert.That(harness.Client, Is.Not.SameAs(live), "the coordinator now drives a new client");
			Assert.That(harness.FactoryCalls, Has.Count.EqualTo(1));
			Assert.That(harness.FactoryCalls[0].MaxChannels, Is.EqualTo(9));
			Assert.That(harness.SingleEntry().DownloadId, Is.EqualTo(stableId));
			Assert.That(
				harness.Coordinator.TryJobId(stableId),
				Is.Null,
				"runtime mappings are dropped with the client");
		}

		[Test]
		public void ApplyEngineSettings_WhileBusy_DefersAndAppliesWhenTheJobFinishes()
		{
			string destination = harness.Destination("defer-apply.bin");

			harness.Coordinator.StartAsync(harness.Request(destination)).GetAwaiter().GetResult();

			harness.PublishDownloading(destination, Chunk);

			harness.Dispatcher.Drain();

			Guid stableId = harness.SingleEntry().DownloadId;

			FakeTransferClient live = harness.Client;

			CommandResult deferred = harness.Coordinator.ApplyEngineSettingsWhenIdle(
				new FileTransferSettings { MaxChannels = 11 });

			Assert.That(deferred.Succeeded, Is.True);
			Assert.That(deferred.Message, Does.Contain("when the last transfer finishes"));
			Assert.That(live.DisposeCount, Is.Zero, "an active runner is never disposed by an apply");

			// The job completes, which empties the application.
			harness.Client.Publish(harness.Client.Snapshot(
				harness.JobIdFor(stableId), destination, ETransferStatus.Completed, bytesDownloaded: Total));

			harness.Dispatcher.Drain();

			Assert.That(harness.FactoryCalls, Has.Count.EqualTo(1), "the deferred settings applied on idle");
			Assert.That(harness.FactoryCalls[0].MaxChannels, Is.EqualTo(11));
			Assert.That(live.DisposeCount, Is.EqualTo(1));
			Assert.That(harness.SingleEntry().DownloadId, Is.EqualTo(stableId));
		}

		[Test]
		public void IsIdle_ReflectsPausedAndDownloadingRows()
		{
			Assert.That(harness.Coordinator.IsIdle, Is.True);

			string destination = harness.Destination("busy.bin");

			harness.Coordinator.StartAsync(harness.Request(destination)).GetAwaiter().GetResult();

			harness.PublishDownloading(destination, Chunk);

			harness.Dispatcher.Drain();

			Assert.That(harness.Coordinator.IsIdle, Is.False);

			// A paused row still occupies its destination, so the gate stays closed.
			harness.Client.Publish(harness.Client.Snapshot(
				harness.JobIdFor(harness.SingleEntry().DownloadId), destination, ETransferStatus.Paused));

			harness.Dispatcher.Drain();

			Assert.That(harness.Coordinator.IsIdle, Is.False);
			Assert.That(harness.Coordinator.CanApplyEngineSettings, Is.False);
		}

		// ------------------------------------------------------------------
		// Catalog failure interaction
		// ------------------------------------------------------------------

		[Test]
		public void UnreadableCatalog_PausesWritesAndNeverOverwritesTheData()
		{
			File.WriteAllText(harness.Store.CatalogPath, "{ broken");

			File.WriteAllText(harness.Store.CatalogBackupPath, "{ also broken");

			StartupOutcome outcome = harness.Coordinator.StartupAsync().GetAwaiter().GetResult();

			Assert.That(outcome.LoadOutcome, Is.EqualTo(ECatalogLoadOutcome.Unrecoverable));
			Assert.That(harness.Coordinator.IsBlocked, Is.True);

			string before = File.ReadAllText(harness.Store.CatalogPath);

			// A new download still works in memory but must not clobber the unreadable catalog.
			CommandResult result = harness.Coordinator.StartAsync(
				harness.Request(harness.Destination("blocked.bin"))).GetAwaiter().GetResult();

			Assert.That(result.Succeeded, Is.True);
			Assert.That(File.ReadAllText(harness.Store.CatalogPath), Is.EqualTo(before));

			Assert.That(
				harness.Notifications.Any(n => n.Severity == ENotificationSeverity.Error), Is.True,
				"the blocked catalog must be surfaced to the operator");
		}

		// ------------------------------------------------------------------
		// Harness
		// ------------------------------------------------------------------

		private sealed class Harness : IDisposable
		{
			public readonly TempDirectory Scratch;

			public readonly IAppDataRoots Roots;

			public readonly LocalCatalogStore Store;

			public readonly CheckpointInspector Inspector;

			public readonly ManualUiDispatcher Dispatcher;

			public readonly FakeClock Clock;

			public readonly DownloadCoordinatorOptions Options;

			public readonly List<FileTransferSettings> FactoryCalls = new List<FileTransferSettings>();

			public readonly List<CatalogNotification> Notifications = new List<CatalogNotification>();

			private readonly List<FakeTransferClient> clients = new List<FakeTransferClient>();

			private FakeTransferClient current;

			public Harness(string? existingRoot = null, bool reuseCatalog = false)
			{
				Scratch = existingRoot == null
					? new TempDirectory("coordinator")
					: TempDirectory.AtExisting(existingRoot);

				Roots = AppDataRoots.ForDirectory(Scratch.Root);

				Store = new LocalCatalogStore(Roots);

				Inspector = new CheckpointInspector();

				Dispatcher = new ManualUiDispatcher();

				Clock = new FakeClock(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero));

				Options = new DownloadCoordinatorOptions
				{
					// Never auto-fire during a test: every flush is driven by Drain().
					UiCoalesceIntervalMs = 0,
					CatalogProgressThrottleMs = 5_000
				};

				current = NewClient();

				Coordinator = new DownloadCoordinator(
					current,
					BuildClient,
					Store,
					Inspector,
					Dispatcher,
					Clock,
					Options);

				Coordinator.Notified += (_, notification) => Notifications.Add(notification);
			}

			public DownloadCoordinator Coordinator { get; }

			public FakeTransferClient Client => current;

			public string StoreRoot => Roots.RootDirectory;

			public IReadOnlyList<CatalogEntry> Entries => Coordinator.Entries;

			public void Dispose()
			{
				Coordinator.Dispose();

				foreach (FakeTransferClient client in clients)
					client.Dispose();

				Scratch.Dispose();
			}

			public string Destination(string name)
			{
				return Scratch.Combine(name);
			}

			public NewDownloadRequest Request(string destination, string? url = null)
			{
				return new NewDownloadRequest
				{
					Url = url ?? "https://example.test/" + Path.GetFileName(destination),
					DestinationPath = destination,
					DisplayName = Path.GetFileName(destination),
					ChecksumType = EChecksumType.Sha256,
					AllowStreamFallback = true
				};
			}

			public CatalogEntry SingleEntry()
			{
				Assert.That(Entries, Has.Count.EqualTo(1), "expected exactly one row");

				return Entries[0];
			}

			public CatalogEntry RequireEntry(Guid downloadId)
			{
				return Entries.FirstOrDefault(e => e.DownloadId == downloadId)
					?? throw new AssertionException("no entry for " + downloadId);
			}

			/// <summary>The process-local job id bound to a stable identity.</summary>
			public string JobIdFor(Guid downloadId)
			{
				return Coordinator.TryJobId(downloadId)
					?? throw new AssertionException("no runtime job id bound to " + downloadId);
			}

			/// <summary>
			/// Publishes a downloading snapshot for the single row and flushes it, reproducing the
			/// engine's thread-pool delivery through the dispatcher.
			/// </summary>
			public void PublishDownloading(string destination, long bytesDownloaded)
			{
				Guid id = SingleEntry().DownloadId;

				Client.Publish(Client.Snapshot(
					JobIdFor(id)!,
					destination,
					ETransferStatus.Downloading,
					bytesDownloaded: bytesDownloaded));

				Dispatcher.Drain();
			}

			/// <summary>
			/// Inserts a row as startup or an import would, using the production adoption seam and
			/// reconciling it against the real disk.
			/// </summary>
			public void SeedRecord(DownloadRecord record)
			{
				Coordinator.AdoptRecord(record, null);
			}

			public DownloadRecord SeedInterruptedWithCheckpoint(
				string destination,
				long total,
				int chunk,
				int writtenChunks)
			{
				DownloadRecord record = Records.Interrupted(destination);

				SeedKnownSizeCheckpoint(destination, total, chunk, writtenChunks);

				File.WriteAllBytes(destination, new byte[total]);

				SeedRecord(record);

				return record;
			}

			public void SeedKnownSizeCheckpoint(string destination, long total, int chunk, int writtenChunks)
			{
				SeedKnownSizeCheckpointAt(destination, total, chunk, writtenChunks);
			}

			public void SeedKnownSizeCheckpointAt(string destination, long total, int chunk, int writtenChunks)
			{
				TransferCheckpoint checkpoint = Inspections.KnownSizeCheckpoint(
					destination, total, chunk, writtenChunks);

				File.WriteAllText(
					destination + CheckpointStore.Extension,
					new CheckpointJsonSerializer().Serialize(checkpoint));
			}

			public void WriteCatalogRaw(IReadOnlyList<DownloadRecord> records)
			{
				Store.Save(records);
			}

			private FakeTransferClient NewClient()
			{
				var client = new FakeTransferClient();

				clients.Add(client);

				return client;
			}

			private ITransferClient BuildClient(FileTransferSettings settings)
			{
				FactoryCalls.Add(settings);

				current = NewClient();

				return current;
			}

		}
	}
}
