using HereticalSolutions.BeaverDamLoader.Models;

using HereticalSolutions.Networking.FileTransfer;

namespace HereticalSolutions.BeaverDamLoader.Services
{
	/// <summary>
	/// Derives the single presentation state for a catalog row (design 7.1, spec 4.2).
	/// </summary>
	/// <remarks>
	/// Three inputs decide everything: the stable record, the optional live immutable snapshot,
	/// and the optional reconciled artifact/checkpoint inspection. A live snapshot always wins
	/// for the status label because it is the engine's current truth. Offline records are
	/// classified from reconciled evidence, never from a guessed checkpoint map, and restore
	/// eligibility comes exclusively from the engine's <c>CheckpointRestoreLogic</c> verdict as
	/// surfaced in the inspection (spec 6.4).
	/// </remarks>
	public static class PresentationStateDeriver
	{
		/// <summary>
		/// Derives presentation for a record.
		/// </summary>
		/// <param name="record">The stable catalog record.</param>
		/// <param name="inspection">Reconciled disk evidence, or null before reconciliation.</param>
		/// <param name="snapshot">The live engine snapshot, or null when offline.</param>
		public static PresentationState Derive(
			DownloadRecord record,
			ArtifactInspection? inspection,
			TransferSnapshot? snapshot)
		{
			return snapshot != null
				? DeriveLive(record, inspection, snapshot)
				: DeriveOffline(record, inspection);
		}

		private static PresentationState DeriveLive(
			DownloadRecord record,
			ArtifactInspection? inspection,
			TransferSnapshot snapshot)
		{
			EDownloadLifecycle lifecycle = DownloadLifecycle.FromEngineStatus(snapshot.Status);

			EArtifactHealth health = HealthOf(record, inspection);

			EDisplayStatus display;

			switch (lifecycle)
			{
				case EDownloadLifecycle.Queued:
					display = EDisplayStatus.Queued;
					break;
				case EDownloadLifecycle.Probing:
					display = EDisplayStatus.Probing;
					break;
				case EDownloadLifecycle.Downloading:
					display = EDisplayStatus.Downloading;
					break;
				case EDownloadLifecycle.Paused:
					display = EDisplayStatus.PausedPartiallyDownloaded;
					break;
				case EDownloadLifecycle.Finalizing:
					display = EDisplayStatus.Finalizing;
					break;
				case EDownloadLifecycle.Verifying:
					display = EDisplayStatus.Verifying;
					break;
				case EDownloadLifecycle.Completed:
					display = inspection != null && !inspection.DestinationExists
						? EDisplayStatus.CompletedFileMissing
						: EDisplayStatus.Completed;
					break;
				case EDownloadLifecycle.Failed:
					display = EDisplayStatus.Failed;
					break;
				default:
					display = CancelledDisplay(record.ArtifactDisposition, inspection);
					break;
			}

			EResumeCapability capability = lifecycle == EDownloadLifecycle.Paused
				? EResumeCapability.LiveResume
				: EResumeCapability.None;

			string? blockReason = capability == EResumeCapability.LiveResume
				? null
				: LiveBlockReason(display);

			return new PresentationState
			{
				DisplayStatus = display,
				ArtifactHealth = health,
				ResumeCapability = capability,
				ResumeBlockReason = blockReason,
				HasLiveRunner = true,
				OccupiesDestination = DownloadLifecycle.OccupiesDestination(lifecycle)
			};
		}

		private static PresentationState DeriveOffline(
			DownloadRecord record,
			ArtifactInspection? inspection)
		{
			switch (record.LastKnownLifecycle)
			{
				case EDownloadLifecycle.Completed:
					return DeriveCompleted(record, inspection);

				case EDownloadLifecycle.Failed:
				case EDownloadLifecycle.Cancelled:
				default:
					// Failed, cancelled and interrupted records are all classified from the
					// same reconciled evidence; only their labels differ.
					return record.LastKnownLifecycle == EDownloadLifecycle.Cancelled
						? DeriveCancelled(record, inspection)
						: DeriveInterruptible(record, inspection);
			}
		}

		private static PresentationState DeriveCompleted(
			DownloadRecord record,
			ArtifactInspection? inspection)
		{
			// Completion retires the checkpoint: the catalog is the only completed history, so
			// an absent checkpoint here is expected and must not read as corruption.
			bool destinationPresent = inspection == null || inspection.DestinationExists;

			if (destinationPresent)
			{
				return new PresentationState
				{
					DisplayStatus = EDisplayStatus.Completed,
					ArtifactHealth = inspection == null
						? EArtifactHealth.Unknown
						: EArtifactHealth.Present,
					ResumeCapability = EResumeCapability.None,
					ResumeBlockReason = null,
					HasLiveRunner = false,
					OccupiesDestination = false
				};
			}

			// The file is gone. Deliberate deletion must never be presented as unexpected loss,
			// so the record's own disposition evidence decides the label (spec 4.6).
			EArtifactHealth health = record.ArtifactDisposition switch
			{
				EArtifactDisposition.DeletedByUser => EArtifactHealth.DeletedByUser,
				EArtifactDisposition.DeletedByCancel => EArtifactHealth.DeletedByCancel,
				_ => EArtifactHealth.Missing
			};

			bool deliberate = health == EArtifactHealth.DeletedByUser
				|| health == EArtifactHealth.DeletedByCancel;

			return new PresentationState
			{
				DisplayStatus = deliberate
					? EDisplayStatus.CompletedDataDeleted
					: EDisplayStatus.CompletedFileMissing,
				ArtifactHealth = health,
				ResumeCapability = EResumeCapability.None,
				ResumeBlockReason = null,
				HasLiveRunner = false,
				OccupiesDestination = false
			};
		}

		private static PresentationState DeriveCancelled(
			DownloadRecord record,
			ArtifactInspection? inspection)
		{
			EArtifactHealth health = HealthOf(record, inspection);

			EDisplayStatus display = CancelledDisplay(record.ArtifactDisposition, inspection);

			return new PresentationState
			{
				DisplayStatus = display,
				ArtifactHealth = health,
				ResumeCapability = EResumeCapability.None,
				ResumeBlockReason = null,
				HasLiveRunner = false,
				OccupiesDestination = false
			};
		}

		/// <summary>
		/// Classifies a paused, failed or interrupted offline record from reconciled evidence.
		/// </summary>
		private static PresentationState DeriveInterruptible(
			DownloadRecord record,
			ArtifactInspection? inspection)
		{
			// A record left in a live lifecycle with no runner is exactly the interrupted case:
			// the previous process died mid-transfer and the truth must come from the disk.
			bool needsReconciliation =
				record.LastKnownLifecycle == EDownloadLifecycle.Interrupted
				|| DownloadLifecycle.IsLiveState(record.LastKnownLifecycle);

			// A stream transfer is never resumable, whatever is on disk.
			if (record.LastKnownMode == EAcquisitionMode.Stream
				|| inspection?.CheckpointProblem == ECheckpointProblem.StreamNotResumable)
			{
				return State(
					EDisplayStatus.StreamNotResumable,
					HealthOf(record, inspection),
					EResumeCapability.FreshRestartOnly,
					"Stream transfers download sequentially in one request and cannot be resumed.");
			}

			// Nothing reconciled yet: an interrupted record stays visibly interrupted rather
			// than being optimistically labelled resumable (spec 6.5).
			if (inspection == null)
			{
				return State(
					needsReconciliation ? EDisplayStatus.Interrupted : EDisplayStatus.Failed,
					EArtifactHealth.Unknown,
					EResumeCapability.None,
					"Not reconciled with the disk yet. Refresh or resume to inspect the artifacts.");
			}

			switch (inspection.CheckpointProblem)
			{
				case ECheckpointProblem.Unreadable:
				case ECheckpointProblem.UnsupportedSchema:
					return State(
						EDisplayStatus.CheckpointUnreadable,
						EArtifactHealth.CheckpointUnreadable,
						EResumeCapability.FreshRestartOnly,
						inspection.CheckpointDetail ?? "The checkpoint cannot be read.");

				case ECheckpointProblem.IdentityMismatch:
					return State(
						EDisplayStatus.ResumeBlocked,
						EArtifactHealth.Inconsistent,
						EResumeCapability.FreshRestartOnly,
						inspection.CheckpointDetail ?? "The checkpoint belongs to a different transfer.");

				case ECheckpointProblem.StreamNotResumable:
					return State(
						EDisplayStatus.StreamNotResumable,
						HealthOf(record, inspection),
						EResumeCapability.FreshRestartOnly,
						inspection.CheckpointDetail ?? "Stream transfers are never resumable.");

				case ECheckpointProblem.Missing:
					if (!inspection.DestinationExists)
						return FileMissingState(record, inspection);

					return State(
						EDisplayStatus.PartialNotResumable,
						EArtifactHealth.Present,
						EResumeCapability.FreshRestartOnly,
						"A partial file exists but no checkpoint was kept, so progress cannot be reused.");

				default:
					// A checkpoint loaded successfully. If the destination itself is gone the
					// engine verdict is "destination does not exist", which is file loss rather
					// than an inconsistency, so it is classified before the restore verdict.
					if (!inspection.DestinationExists)
						return FileMissingState(record, inspection);

					if (inspection.CanResumeFromCheckpoint)
					{
						return State(
							EDisplayStatus.Resumable,
							EArtifactHealth.Present,
							EResumeCapability.PersistedResume,
							null);
					}

					if (inspection.RestoreRejected)
					{
						return State(
							EDisplayStatus.ResumeBlocked,
							EArtifactHealth.Inconsistent,
							EResumeCapability.FreshRestartOnly,
							inspection.RestoreReason
								?? "The checkpoint and the destination file disagree.");
					}

					return State(
						EDisplayStatus.CheckpointUnreadable,
						EArtifactHealth.CheckpointUnreadable,
						EResumeCapability.FreshRestartOnly,
						inspection.CheckpointDetail ?? "The checkpoint cannot be used.");
			}
		}

		/// <summary>
		/// Classifies an absent destination, separating deliberate deletion from unexpected
		/// loss using the record's own disposition evidence (spec 4.6, 7.1).
		/// </summary>
		private static PresentationState FileMissingState(
			DownloadRecord record,
			ArtifactInspection inspection)
		{
			EArtifactHealth health = record.ArtifactDisposition switch
			{
				EArtifactDisposition.DeletedByUser => EArtifactHealth.DeletedByUser,
				EArtifactDisposition.DeletedByCancel => EArtifactHealth.DeletedByCancel,
				_ => EArtifactHealth.Missing
			};

			return State(
				EDisplayStatus.FileMissing,
				health,
				EResumeCapability.FreshRestartOnly,
				inspection.CheckpointExists
					? "The checkpoint survives but the destination file is gone, so a restart downloads the file again."
					: "The destination file is gone and no checkpoint exists. Restarting downloads the file again.");
		}

		private static EDisplayStatus CancelledDisplay(
			EArtifactDisposition disposition,
			ArtifactInspection? inspection)
		{
			switch (disposition)
			{
				case EArtifactDisposition.DeletedByCancel:
				case EArtifactDisposition.DeletedByUser:
					return EDisplayStatus.CancelledDataDeleted;

				case EArtifactDisposition.PartialKeptByCancel:
					// A kept partial that has since vanished is unexpected loss, not a
					// deliberate deletion (spec 4.6).
					return inspection != null && !inspection.DestinationExists
						? EDisplayStatus.FileMissing
						: EDisplayStatus.CancelledPartialKept;

				default:
					return EDisplayStatus.Cancelled;
			}
		}

		private static EArtifactHealth HealthOf(
			DownloadRecord record,
			ArtifactInspection? inspection)
		{
			if (inspection == null)
				return EArtifactHealth.Unknown;

			switch (record.ArtifactDisposition)
			{
				case EArtifactDisposition.DeletedByUser:
					return EArtifactHealth.DeletedByUser;
				case EArtifactDisposition.DeletedByCancel:
					return EArtifactHealth.DeletedByCancel;
			}

			if (inspection.CheckpointProblem == ECheckpointProblem.Unreadable
				|| inspection.CheckpointProblem == ECheckpointProblem.UnsupportedSchema)
			{
				return EArtifactHealth.CheckpointUnreadable;
			}

			if (inspection.RestoreRejected)
				return EArtifactHealth.Inconsistent;

			return inspection.DestinationExists
				? EArtifactHealth.Present
				: EArtifactHealth.Missing;
		}

		private static string? LiveBlockReason(EDisplayStatus display)
		{
			switch (display)
			{
				case EDisplayStatus.Completed:
				case EDisplayStatus.CompletedFileMissing:
					return null;
				case EDisplayStatus.Failed:
					return "The job has failed; restarting it downloads from the beginning unless a valid checkpoint exists.";
				case EDisplayStatus.Cancelled:
				case EDisplayStatus.CancelledPartialKept:
				case EDisplayStatus.CancelledDataDeleted:
					return null;
				default:
					return null;
			}
		}

		private static PresentationState State(
			EDisplayStatus display,
			EArtifactHealth health,
			EResumeCapability capability,
			string? blockReason)
		{
			return new PresentationState
			{
				DisplayStatus = display,
				ArtifactHealth = health,
				ResumeCapability = capability,
				ResumeBlockReason = blockReason,
				HasLiveRunner = false,
				OccupiesDestination = false
			};
		}
	}
}
