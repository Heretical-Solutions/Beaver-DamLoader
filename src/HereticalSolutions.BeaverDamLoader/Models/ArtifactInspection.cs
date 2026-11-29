using System;

using HereticalSolutions.Networking.FileTransfer;

namespace HereticalSolutions.BeaverDamLoader.Models
{
	/// <summary>
	/// Reconciled on-disk evidence for one record, produced by <c>ICheckpointInspector</c>
	/// (spec 6.4). Immutable once built.
	/// </summary>
	public sealed class ArtifactInspection
	{
		/// <summary>Whether the destination file exists.</summary>
		public bool DestinationExists { get; init; }

		/// <summary>Destination length, or -1 when absent.</summary>
		public long DestinationLength { get; init; } = -1;

		/// <summary>Whether a checkpoint file exists at the derived path.</summary>
		public bool CheckpointExists { get; init; }

		/// <summary>The loaded checkpoint, or null when missing/corrupt/unusable.</summary>
		public TransferCheckpoint? Checkpoint { get; init; }

		/// <summary>The engine's restore verdict, or null when no checkpoint loaded.</summary>
		public CheckpointRestorePlan? RestorePlan { get; init; }

		/// <summary>Why the checkpoint could not be used, when it could not.</summary>
		public ECheckpointProblem CheckpointProblem { get; init; } = ECheckpointProblem.None;

		/// <summary>Extra diagnostic text for <see cref="CheckpointProblem"/>.</summary>
		public string? CheckpointDetail { get; init; }

		/// <summary>An inspection with no artifacts observed.</summary>
		public static ArtifactInspection Empty { get; } = new ArtifactInspection
		{
			DestinationExists = false,
			DestinationLength = -1,
			CheckpointExists = false,
			Checkpoint = null,
			RestorePlan = null,
			CheckpointProblem = ECheckpointProblem.Missing
		};

		/// <summary>True when the restore verdict allows continuation.</summary>
		public bool CanResumeFromCheckpoint =>
			RestorePlan.HasValue
				&& RestorePlan.Value.Status == ECheckpointRestoreStatus.Resume;

		/// <summary>True when a checkpoint exists but the engine rejected it as inconsistent.</summary>
		public bool RestoreRejected =>
			RestorePlan.HasValue
				&& RestorePlan.Value.Status == ECheckpointRestoreStatus.FreshStartRequired;

		/// <summary>The engine's rejection reason, when a resume was refused.</summary>
		public string? RestoreReason => RestorePlan.HasValue ? RestorePlan.Value.Reason : null;
	}

	/// <summary>
	/// The presentation derived for one catalog row: what the operator sees plus which
	/// commands are legal. Immutable, recomputed on reconciliation and snapshot arrival.
	/// </summary>
	public sealed class PresentationState
	{
		/// <summary>The single status label category.</summary>
		public EDisplayStatus DisplayStatus { get; init; }

		/// <summary>Artifact health behind the label.</summary>
		public EArtifactHealth ArtifactHealth { get; init; } = EArtifactHealth.Unknown;

		/// <summary>How the entry can continue.</summary>
		public EResumeCapability ResumeCapability { get; init; } = EResumeCapability.None;

		/// <summary>Why resume is unavailable, when it is.</summary>
		public string? ResumeBlockReason { get; init; }

		/// <summary>True when a live runner backs this entry right now.</summary>
		public bool HasLiveRunner { get; init; }

		/// <summary>True when the entry occupies its destination and so blocks inactive-only actions.</summary>
		public bool OccupiesDestination { get; init; }

		/// <summary>True when the entry is a terminal, offline record.</summary>
		public bool IsInactive => !OccupiesDestination;
	}
}
