namespace HereticalSolutions.BeaverDamLoader.Models
{
	/// <summary>
	/// Why a record's local artifacts may be absent. This is the deliberate-action evidence
	/// that lets the UI tell an intentional deletion apart from unexpected file loss
	/// (spec 4.1, 7.1).
	/// </summary>
	public enum EArtifactDisposition
	{
		/// <summary>No user action removed anything; absence would be unexpected loss.</summary>
		None,

		/// <summary>Cancel kept the partial file and checkpoint.</summary>
		PartialKeptByCancel,

		/// <summary>Cancel deleted the partial file and checkpoint.</summary>
		DeletedByCancel,

		/// <summary>Delete local artifacts removed the destination and derived files.</summary>
		DeletedByUser,

		/// <summary>Completion retired the checkpoint; only the destination should remain.</summary>
		CheckpointRetiredOnCompletion
	}

	/// <summary>
	/// The health of a record's local artifacts as observed by reconciliation.
	/// </summary>
	public enum EArtifactHealth
	{
		/// <summary>Nothing to inspect yet.</summary>
		Unknown,

		/// <summary>Destination exists and is consistent with the checkpoint.</summary>
		Present,

		/// <summary>Destination is expected but absent.</summary>
		Missing,

		/// <summary>Destination absent because the user deliberately deleted it.</summary>
		DeletedByUser,

		/// <summary>Destination absent because cancel deleted it.</summary>
		DeletedByCancel,

		/// <summary>Checkpoint cannot be read or uses an unsupported schema.</summary>
		CheckpointUnreadable,

		/// <summary>Checkpoint and destination disagree in a way that blocks resume.</summary>
		Inconsistent
	}

	/// <summary>
	/// Whether and how an entry can continue.
	/// </summary>
	public enum EResumeCapability
	{
		/// <summary>Resume does not apply (completed, or nothing to continue).</summary>
		None,

		/// <summary>A live paused runner can continue with <c>ResumeAsync</c>.</summary>
		LiveResume,

		/// <summary>A valid persisted checkpoint can continue with <c>ResumePersistedAsync</c>.</summary>
		PersistedResume,

		/// <summary>Only a fresh restart is possible; partial progress cannot be reused.</summary>
		FreshRestartOnly
	}

	/// <summary>
	/// Why a checkpoint could not be used for resume.
	/// </summary>
	public enum ECheckpointProblem
	{
		/// <summary>No problem.</summary>
		None,

		/// <summary>No checkpoint file exists.</summary>
		Missing,

		/// <summary>The file exists but is not readable as JSON.</summary>
		Unreadable,

		/// <summary>The file uses a schema version this build cannot read.</summary>
		UnsupportedSchema,

		/// <summary>The checkpoint belongs to a different destination or URL.</summary>
		IdentityMismatch,

		/// <summary>Stream-mode transfers are never resumable.</summary>
		StreamNotResumable
	}
}
