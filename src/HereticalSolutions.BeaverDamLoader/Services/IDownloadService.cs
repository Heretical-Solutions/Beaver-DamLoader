using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using HereticalSolutions.BeaverDamLoader.Models;

using HereticalSolutions.Networking.FileTransfer;

namespace HereticalSolutions.BeaverDamLoader.Services
{
	/// <summary>
	/// The catalog-and-transfer surface the UI consumes. Views and view models never touch
	/// <see cref="ITransferClient"/> or the catalog files directly; they go through this contract,
	/// which <see cref="DownloadCoordinator"/> implements (spec 8).
	/// </summary>
	public interface IDownloadService
	{
		/// <summary>The current rows, in catalog order. Read on the UI thread.</summary>
		IReadOnlyList<CatalogEntry> Entries { get; }

		/// <summary>Raises when rows changed, always on the UI thread.</summary>
		event EventHandler<IReadOnlyList<CatalogEntry>>? EntriesChanged;

		/// <summary>Raises an in-app notification, always on the UI thread.</summary>
		event EventHandler<CatalogNotification>? Notified;

		/// <summary>True when the catalog is unreadable and writes are paused.</summary>
		bool IsBlocked { get; }

		/// <summary>True when no transfer occupies a destination.</summary>
		bool CanApplyEngineSettings { get; }

		/// <summary>
		/// Startup resume policy. Assigning it takes effect on the next startup without waiting
		/// for a restart (spec 4.5, 6.5).
		/// </summary>
		EStartupResumePolicy StartupResumePolicy { get; set; }

		/// <summary>Loads the catalog, reconciles every row and applies the startup policy.</summary>
		Task<StartupOutcome> StartupAsync(CancellationToken ct = default);

		/// <summary>Validates and starts a new download.</summary>
		Task<CommandResult> StartAsync(NewDownloadRequest request, CancellationToken ct = default);

		/// <summary>Pauses a live downloading job.</summary>
		Task<CommandResult> PauseAsync(Guid downloadId, CancellationToken ct = default);

		/// <summary>Continues a live paused job or a valid persisted item.</summary>
		Task<CommandResult> ResumeAsync(Guid downloadId, CancellationToken ct = default);

		/// <summary>Restarts an offline item by its actual resume capability.</summary>
		Task<CommandResult> RetryAsync(Guid downloadId, CancellationToken ct = default);

		/// <summary>Cancels a live job, keeping or deleting the partial download.</summary>
		Task<CommandResult> CancelAsync(Guid downloadId, bool deletePartialFile, CancellationToken ct = default);

		/// <summary>Drops an inactive entry, preserving files and checkpoints.</summary>
		CommandResult RemoveFromHistory(Guid downloadId);

		/// <summary>Drops every inactive entry and never deletes files.</summary>
		CommandResult ClearHistory();

		/// <summary>Deletes an inactive item's own artifacts after exact-path confirmation.</summary>
		CommandResult DeleteArtifacts(Guid downloadId, string confirmedDestinationPath);

		/// <summary>Re-inspects every row against the disk.</summary>
		CommandResult Refresh();

		/// <summary>Imports resumable checkpoints from one operator-selected directory.</summary>
		Task<ImportSummary> ImportAsync(string directory, CancellationToken ct = default);

		/// <summary>Flushes state, disposes the engine and saves the catalog.</summary>
		Task ShutdownAsync(CancellationToken ct = default);

		/// <summary>Applies engine settings now when idle, otherwise on becoming idle.</summary>
		CommandResult ApplyEngineSettingsWhenIdle(FileTransferSettings settings);

		/// <summary>The process-local runtime job id for a stable identity, when it has one.</summary>
		string? TryJobId(Guid downloadId);

		/// <summary>
		/// Acknowledges an unreadable catalog: every existing byte of both generations is
		/// preserved as evidence, then writes are unblocked so a fresh catalog can start.
		/// </summary>
		CommandResult AcknowledgeUnreadableCatalog();
	}
}
