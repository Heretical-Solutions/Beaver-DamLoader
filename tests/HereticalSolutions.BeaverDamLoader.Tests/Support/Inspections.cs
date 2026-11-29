using HereticalSolutions.BeaverDamLoader.Models;

using HereticalSolutions.Networking.FileTransfer;

namespace HereticalSolutions.BeaverDamLoader.Tests.Support
{
	/// <summary>
	/// Builds <see cref="ArtifactInspection"/> values whose restore verdicts come from the real
	/// engine <c>CheckpointRestoreLogic</c>, so presentation tests cannot drift from the
	/// packaged restore rules (spec 6.4).
	/// </summary>
	public static class Inspections
	{
		/// <summary>Creates a known-size checkpoint whose total matches its written chunks.</summary>
		public static TransferCheckpoint KnownSizeCheckpoint(
			string destination,
			long totalBytes,
			int chunkSize,
			int writtenChunks)
		{
			var checkpoint = new TransferCheckpoint
			{
				Version = TransferCheckpoint.CurrentVersion,
				Url = Records.UrlFor(destination),
				ResolvedUrl = Records.UrlFor(destination),
				DestinationPath = destination,
				Mode = EAcquisitionMode.KnownSize,
				TotalBytes = totalBytes,
				DiscoveryComplete = true,
				ChecksumType = EChecksumType.Sha256,
				CreatedUtc = Records.Epoch,
				UpdatedUtc = Records.Epoch
			};

			for (long start = 0; start < totalBytes; start += chunkSize)
			{
				long end = start + chunkSize - 1;

				if (end >= totalBytes)
					end = totalBytes - 1;

				bool written = start / chunkSize < writtenChunks;

				checkpoint.Chunks.Add(new CheckpointChunkEntry(start, end, written));
			}

			return checkpoint;
		}

		/// <summary>Creates a range-discovery checkpoint with no known total.</summary>
		public static TransferCheckpoint DiscoveryCheckpoint(
			string destination,
			int chunkSize,
			int chunkCount,
			int writtenChunks)
		{
			var checkpoint = new TransferCheckpoint
			{
				Version = TransferCheckpoint.CurrentVersion,
				Url = Records.UrlFor(destination),
				ResolvedUrl = Records.UrlFor(destination),
				DestinationPath = destination,
				Mode = EAcquisitionMode.RangeDiscovery,
				TotalBytes = -1,
				DiscoveryComplete = false,
				ChecksumType = EChecksumType.Sha256,
				CreatedUtc = Records.Epoch,
				UpdatedUtc = Records.Epoch
			};

			for (int i = 0; i < chunkCount; i++)
			{
				long start = (long)i * chunkSize;

				checkpoint.Chunks.Add(
					new CheckpointChunkEntry(start, start + chunkSize - 1, i < writtenChunks));
			}

			return checkpoint;
		}

		/// <summary>Inspection for a valid, resumable checkpoint over a matching destination.</summary>
		public static ArtifactInspection Resumable(TransferCheckpoint checkpoint, long destinationLength)
		{
			return FromCheckpoint(checkpoint, true, destinationLength);
		}

		/// <summary>Inspection for a checkpoint whose destination is absent.</summary>
		public static ArtifactInspection CheckpointWithoutDestination(TransferCheckpoint checkpoint)
		{
			return FromCheckpoint(checkpoint, false, -1);
		}

		/// <summary>Inspection for a partial destination with no checkpoint at all.</summary>
		public static ArtifactInspection PartialWithoutCheckpoint(long destinationLength)
		{
			return new ArtifactInspection
			{
				DestinationExists = true,
				DestinationLength = destinationLength,
				CheckpointExists = false,
				Checkpoint = null,
				RestorePlan = null,
				CheckpointProblem = ECheckpointProblem.Missing
			};
		}

		/// <summary>Inspection for a missing destination with no checkpoint.</summary>
		public static ArtifactInspection NothingOnDisk()
		{
			return new ArtifactInspection
			{
				DestinationExists = false,
				DestinationLength = -1,
				CheckpointExists = false,
				Checkpoint = null,
				RestorePlan = null,
				CheckpointProblem = ECheckpointProblem.Missing
			};
		}

		/// <summary>Inspection for an unreadable checkpoint file.</summary>
		public static ArtifactInspection UnreadableCheckpoint(bool destinationExists, long destinationLength)
		{
			return new ArtifactInspection
			{
				DestinationExists = destinationExists,
				DestinationLength = destinationExists ? destinationLength : -1,
				CheckpointExists = true,
				Checkpoint = null,
				RestorePlan = null,
				CheckpointProblem = ECheckpointProblem.Unreadable,
				CheckpointDetail = "Checkpoint text is not valid JSON."
			};
		}

		/// <summary>Inspection for a checkpoint using an unsupported schema version.</summary>
		public static ArtifactInspection UnsupportedCheckpoint(bool destinationExists, long destinationLength)
		{
			return new ArtifactInspection
			{
				DestinationExists = destinationExists,
				DestinationLength = destinationExists ? destinationLength : -1,
				CheckpointExists = true,
				Checkpoint = null,
				RestorePlan = null,
				CheckpointProblem = ECheckpointProblem.UnsupportedSchema,
				CheckpointDetail = "Checkpoint version 99 is newer than this build supports."
			};
		}

		/// <summary>Inspection for a checkpoint belonging to a different transfer.</summary>
		public static ArtifactInspection MismatchedCheckpoint(bool destinationExists, long destinationLength)
		{
			return new ArtifactInspection
			{
				DestinationExists = destinationExists,
				DestinationLength = destinationExists ? destinationLength : -1,
				CheckpointExists = true,
				Checkpoint = null,
				RestorePlan = null,
				CheckpointProblem = ECheckpointProblem.IdentityMismatch,
				CheckpointDetail = "The checkpoint's destination path differs from this record."
			};
		}

		/// <summary>Inspection for a stream-mode artifact, which is never resumable.</summary>
		public static ArtifactInspection StreamArtifact(long destinationLength)
		{
			return new ArtifactInspection
			{
				DestinationExists = destinationLength >= 0,
				DestinationLength = destinationLength,
				CheckpointExists = false,
				Checkpoint = null,
				RestorePlan = null,
				CheckpointProblem = ECheckpointProblem.StreamNotResumable,
				CheckpointDetail = "Stream transfers are never checkpointed."
			};
		}

		/// <summary>
		/// Runs the real restore rules over a checkpoint and destination, then reports the
		/// engine verdict. This is the only way tests build a restore plan, so the product can
		/// never invent or duplicate a restore rule.
		/// </summary>
		public static ArtifactInspection FromCheckpoint(
			TransferCheckpoint checkpoint,
			bool destinationExists,
			long destinationLength)
		{
			CheckpointRestorePlan plan = CheckpointRestoreLogic.Evaluate(
				checkpoint,
				destinationExists,
				destinationLength);

			return new ArtifactInspection
			{
				DestinationExists = destinationExists,
				DestinationLength = destinationExists ? destinationLength : -1,
				CheckpointExists = true,
				Checkpoint = checkpoint,
				RestorePlan = plan,
				CheckpointProblem = ECheckpointProblem.None,
				CheckpointDetail = plan.Reason
			};
		}
	}
}
