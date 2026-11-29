using HereticalSolutions.BeaverDamLoader.Models;
using HereticalSolutions.BeaverDamLoader.Services.Formatting;

namespace HereticalSolutions.BeaverDamLoader.Services
{
	/// <summary>
	/// Which per-item commands are legal right now, with the reason each disabled command is
	/// unavailable (spec 6.3, design 5.4). Commands are enabled only when they can succeed, so
	/// the UI never has to guess and never offers a destructive action for a live job.
	/// </summary>
	public sealed class CommandAvailability
	{
		/// <summary>Pause a live downloading job.</summary>
		public bool CanPause { get; private init; }

		/// <summary>Continue a live paused job or a valid persisted item.</summary>
		public bool CanResume { get; private init; }

		/// <summary>Restart a failed, cancelled, interrupted or artifact-missing item.</summary>
		public bool CanRetry { get; private init; }

		/// <summary>Cancel a live job.</summary>
		public bool CanCancel { get; private init; }

		/// <summary>Drop an inactive catalog entry, preserving files and checkpoints.</summary>
		public bool CanRemoveFromHistory { get; private init; }

		/// <summary>Delete the entry's own destination and derived artifacts.</summary>
		public bool CanDeleteArtifacts { get; private init; }

		/// <summary>Open the completed file with the OS default association.</summary>
		public bool CanOpenFile { get; private init; }

		/// <summary>Reveal the file in its parent directory.</summary>
		public bool CanOpenContainingFolder { get; private init; }

		/// <summary>Copy the source URL.</summary>
		public bool CanCopyUrl { get; private init; }

		/// <summary>Why pause is refused.</summary>
		public string? PauseReason { get; private init; }

		/// <summary>Why resume is refused.</summary>
		public string? ResumeReason { get; private init; }

		/// <summary>Why retry is refused.</summary>
		public string? RetryReason { get; private init; }

		/// <summary>Why cancel is refused.</summary>
		public string? CancelReason { get; private init; }

		/// <summary>Why removal from history is refused.</summary>
		public string? RemoveReason { get; private init; }

		/// <summary>Why artifact deletion is refused.</summary>
		public string? DeleteReason { get; private init; }

		/// <summary>Why opening the file is refused.</summary>
		public string? OpenFileReason { get; private init; }

		/// <summary>Why revealing the folder is refused.</summary>
		public string? OpenFolderReason { get; private init; }

		/// <summary>
		/// Derives availability from the record, its presentation state and reconciled evidence.
		/// </summary>
		public static CommandAvailability Derive(
			DownloadRecord record,
			PresentationState presentation,
			ArtifactInspection? inspection)
		{
			bool live = presentation.HasLiveRunner;

			bool occupies = presentation.OccupiesDestination;

			bool downloading = live && presentation.DisplayStatus == EDisplayStatus.Downloading;

			bool paused = live && presentation.DisplayStatus == EDisplayStatus.PausedPartiallyDownloaded;

			// Openability keys on the record being completed plus reconciled presence, not on the
			// display label, so a "Completed record — file missing" row reports the real cause.
			bool recordCompleted = record.LastKnownLifecycle == EDownloadLifecycle.Completed;

			bool destinationPresent = inspection == null || inspection.DestinationExists;

			bool parentExists = !string.IsNullOrWhiteSpace(record.DestinationPath)
				&& ParentDirectoryExists(record.DestinationPath);

			// Retry is for offline, non-completed records only. It never touches a live job,
			// and a completed record is not re-run from the catalog (design 5.4).
			bool retryEligible = !live
				&& !recordCompleted
				&& !DownloadLifecycle.IsLiveState(record.LastKnownLifecycle);

			string? retryReason;

			if (retryEligible)
				retryReason = null;
			else if (recordCompleted)
				retryReason = "This download already completed.";
			else if (live || DownloadLifecycle.IsLiveState(record.LastKnownLifecycle))
				retryReason = "A running transfer cannot be restarted. Pause or cancel it first.";
			else
				retryReason = "There is nothing to restart.";

			string? openFileReason;

			if (recordCompleted && destinationPresent)
				openFileReason = null;
			else if (recordCompleted)
				openFileReason = "The completed file is no longer present.";
			else
				openFileReason = "Only a completed download can be opened.";

			return new CommandAvailability
			{
				CanPause = downloading,
				PauseReason = downloading
					? null
					: live
						? "Only a downloading job can be paused."
						: "This item has no running transfer.",

				CanResume = paused || presentation.ResumeCapability == EResumeCapability.PersistedResume,
				ResumeReason = paused || presentation.ResumeCapability == EResumeCapability.PersistedResume
					? null
					: presentation.ResumeBlockReason ?? "There is nothing valid to resume.",

				CanRetry = retryEligible,
				RetryReason = retryReason,

				// Cancel only stops a job that is still running. A live snapshot in a terminal
				// status has already ended its runner, so offering cancel would be a false
				// affordance the engine can only acknowledge with false.
				CanCancel = live && StatusFormat.IsLive(presentation.DisplayStatus),
				CancelReason = live && StatusFormat.IsLive(presentation.DisplayStatus)
					? null
					: "This item has no running transfer.",

				// Paused jobs count as active and cannot be removed or deleted through
				// inactive-only actions (spec 4.6).
				CanRemoveFromHistory = !occupies,
				RemoveReason = occupies
					? "This item is still active. Pause and cancel it before removing it."
					: null,

				CanDeleteArtifacts = !occupies,
				DeleteReason = occupies
					? "This item is still active. Cancel it before deleting local artifacts."
					: null,

				CanOpenFile = recordCompleted && destinationPresent,
				OpenFileReason = openFileReason,

				CanOpenContainingFolder = parentExists,
				OpenFolderReason = parentExists
					? null
					: "The destination folder no longer exists.",

				CanCopyUrl = !string.IsNullOrWhiteSpace(record.SourceUrl)
			};
		}

		private static bool ParentDirectoryExists(string destinationPath)
		{
			string? parent = System.IO.Path.GetDirectoryName(destinationPath);

			return !string.IsNullOrEmpty(parent) && System.IO.Directory.Exists(parent);
		}
	}
}
