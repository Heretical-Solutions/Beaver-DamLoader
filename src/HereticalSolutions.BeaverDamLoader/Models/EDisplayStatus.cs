namespace HereticalSolutions.BeaverDamLoader.Models
{
	/// <summary>
	/// The single derived status shown in the catalog. It combines the lifecycle, the live
	/// snapshot when present, and reconciled artifact/checkpoint evidence (design 7.1).
	/// </summary>
	public enum EDisplayStatus
	{
		/// <summary>Accepted, not yet handed to a runner.</summary>
		Queued,

		/// <summary>Probing the resource.</summary>
		Probing,

		/// <summary>Transferring now.</summary>
		Downloading,

		/// <summary>Deliberately paused with the runner still alive.</summary>
		PausedPartiallyDownloaded,

		/// <summary>Assembling and flushing written data.</summary>
		Finalizing,

		/// <summary>Verifying the payload.</summary>
		Verifying,

		/// <summary>Finished and the destination is present.</summary>
		Completed,

		/// <summary>Finished, but the destination disappeared afterwards.</summary>
		CompletedFileMissing,

		/// <summary>Finished, and the operator later deleted its local artifacts.</summary>
		CompletedDataDeleted,

		/// <summary>Terminal failure.</summary>
		Failed,

		/// <summary>Cancelled with no artifact evidence either way.</summary>
		Cancelled,

		/// <summary>Cancelled and the partial file was kept.</summary>
		CancelledPartialKept,

		/// <summary>Cancelled and the local data was deleted.</summary>
		CancelledDataDeleted,

		/// <summary>Offline with a valid checkpoint and destination: continue when ready.</summary>
		Resumable,

		/// <summary>Was live when the previous process ended; reconciled as resumable.</summary>
		Interrupted,

		/// <summary>Destination expected but absent, and not a deliberate deletion.</summary>
		FileMissing,

		/// <summary>A partial file exists with no checkpoint to continue from.</summary>
		PartialNotResumable,

		/// <summary>The checkpoint cannot be read or uses an unsupported schema.</summary>
		CheckpointUnreadable,

		/// <summary>Checkpoint and destination disagree; resume is refused.</summary>
		ResumeBlocked,

		/// <summary>A stream-mode transfer, which is never resumable.</summary>
		StreamNotResumable
	}
}
