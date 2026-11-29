using System;
using System.IO;

using HereticalSolutions.BeaverDamLoader.Models;
using HereticalSolutions.BeaverDamLoader.Services;

using HereticalSolutions.Networking.FileTransfer;

namespace HereticalSolutions.BeaverDamLoader.Services
{
	/// <summary>
	/// Why a checkpoint file exists but cannot be used (spec 6.4).
	/// </summary>
	public enum ECheckpointFileStatus
	{
		/// <summary>The file loaded as a usable checkpoint.</summary>
		Loaded,

		/// <summary>The file does not exist.</summary>
		Missing,

		/// <summary>The bytes are not readable as a checkpoint of the supported version.</summary>
		Corrupt,

		/// <summary>The file is a newer checkpoint version than this build understands.</summary>
		UnsupportedVersion,

		/// <summary>The file is a Stream-mode artifact, which is never resumable.</summary>
		StreamArtifact,

		/// <summary>The checkpoint's identity does not match the record that owns the path.</summary>
		IdentityMismatch
	}

	/// <summary>
	/// The classification of one checkpoint file, used both for record inspection and for the
	/// skipped/corrupt summary of an explicit import (spec 6.4).
	/// </summary>
	public sealed class CheckpointFileSummary
	{
		/// <summary>Absolute checkpoint path examined.</summary>
		public string CheckpointPath { get; init; } = string.Empty;

		/// <summary>Classification of the file.</summary>
		public ECheckpointFileStatus Status { get; init; }

		/// <summary>The loaded checkpoint, when usable.</summary>
		public TransferCheckpoint? Checkpoint { get; init; }

		/// <summary>Diagnostic text explaining a non-usable classification.</summary>
		public string? Detail { get; init; }
	}

	/// <summary>
	/// Loads and interprets checkpoint artifacts for the product. This is the only place
	/// checkpoint files are read, and restore eligibility always comes from the engine's
	/// <c>CheckpointRestoreLogic</c> rather than from a product-side rule (spec 6.4).
	/// </summary>
	public interface ICheckpointInspector
	{
		/// <summary>
		/// Reconciles a record against its destination and checkpoint, returning the evidence the
		/// presentation layer and the resume decisions consume.
		/// </summary>
		ArtifactInspection Inspect(DownloadRecord record);

		/// <summary>
		/// Classifies a single checkpoint file without reference to a record. Used to explain what
		/// an explicit import skipped.
		/// </summary>
		CheckpointFileSummary SummarizeFile(string checkpointPath);
	}

	/// <summary>
	/// Inspector built on the public Framework primitives <c>CheckpointStore</c>,
	/// <c>CheckpointJsonSerializer</c> and <c>CheckpointRestoreLogic</c>.
	/// </summary>
	/// <remarks>
	/// <c>CheckpointStore.TryLoad</c> deliberately collapses every unreadable case to null, so
	/// the product re-reads the text through the engine's own serializer only to separate
	/// "newer version" from "corrupt" from "Stream artifact". Those distinctions are required by
	/// the presentation rules and by the import summary, and the classification still comes from
	/// engine exceptions rather than invented parsing.
	/// </remarks>
	public sealed class CheckpointInspector : ICheckpointInspector
	{
		private readonly CheckpointStore store;

		private readonly CheckpointJsonSerializer serializer;

		/// <summary>Creates an inspector with its own engine store and serializer.</summary>
		public CheckpointInspector()
			: this(new CheckpointStore(new CheckpointJsonSerializer(), minIntervalMs: 0))
		{
		}

		/// <summary>Creates an inspector over an existing engine checkpoint store.</summary>
		public CheckpointInspector(CheckpointStore store)
		{
			this.store = store ?? throw new ArgumentNullException(nameof(store));

			serializer = new CheckpointJsonSerializer();
		}

		/// <inheritdoc/>
		public ArtifactInspection Inspect(DownloadRecord record)
		{
			if (record == null)
				throw new ArgumentNullException(nameof(record));

			DestinationFacts destination = ReadDestination(record.DestinationPath);

			string checkpointPath = CheckpointStore.GetCheckpointPath(record.DestinationPath);

			if (!File.Exists(checkpointPath))
			{
				// No checkpoint: a Stream transfer legitimately has none, and a deliberate
				// deletion removes it. Both are reported through the destination facts and the
				// record's own disposition, never as corruption.
				return new ArtifactInspection
				{
					DestinationExists = destination.Exists,
					DestinationLength = destination.Length,
					CheckpointExists = false,
					Checkpoint = null,
					RestorePlan = null,
					CheckpointProblem = record.LastKnownMode == EAcquisitionMode.Stream
						? ECheckpointProblem.StreamNotResumable
						: ECheckpointProblem.Missing,
					CheckpointDetail = record.LastKnownMode == EAcquisitionMode.Stream
						? "Stream transfers are never checkpointed."
						: null
				};
			}

			CheckpointFileSummary summary = SummarizeFile(checkpointPath);

			if (summary.Status == ECheckpointFileStatus.Missing)
			{
				return new ArtifactInspection
				{
					DestinationExists = destination.Exists,
					DestinationLength = destination.Length,
					CheckpointExists = false,
					CheckpointProblem = ECheckpointProblem.Missing
				};
			}

			if (summary.Status == ECheckpointFileStatus.Corrupt)
			{
				return new ArtifactInspection
				{
					DestinationExists = destination.Exists,
					DestinationLength = destination.Length,
					CheckpointExists = true,
					CheckpointProblem = ECheckpointProblem.Unreadable,
					CheckpointDetail = summary.Detail
				};
			}

			if (summary.Status == ECheckpointFileStatus.UnsupportedVersion)
			{
				return new ArtifactInspection
				{
					DestinationExists = destination.Exists,
					DestinationLength = destination.Length,
					CheckpointExists = true,
					CheckpointProblem = ECheckpointProblem.UnsupportedSchema,
					CheckpointDetail = summary.Detail
				};
			}

			if (summary.Status == ECheckpointFileStatus.StreamArtifact)
			{
				return new ArtifactInspection
				{
					DestinationExists = destination.Exists,
					DestinationLength = destination.Length,
					CheckpointExists = true,
					CheckpointProblem = ECheckpointProblem.StreamNotResumable,
					CheckpointDetail = summary.Detail
				};
			}

			TransferCheckpoint checkpoint = summary.Checkpoint!;

			// A checkpoint that describes a different destination or source belongs to another
			// transfer. Resuming it would write someone else's bytes into this file, so it is
			// reported as an inconsistency rather than trusted.
			string? mismatch = DescribeIdentityMismatch(record, checkpoint);

			if (mismatch != null)
			{
				return new ArtifactInspection
				{
					DestinationExists = destination.Exists,
					DestinationLength = destination.Length,
					CheckpointExists = true,
					Checkpoint = checkpoint,
					CheckpointProblem = ECheckpointProblem.IdentityMismatch,
					CheckpointDetail = mismatch
				};
			}

			if (summary.Status == ECheckpointFileStatus.IdentityMismatch)
			{
				return new ArtifactInspection
				{
					DestinationExists = destination.Exists,
					DestinationLength = destination.Length,
					CheckpointExists = true,
					Checkpoint = checkpoint,
					CheckpointProblem = ECheckpointProblem.IdentityMismatch,
					CheckpointDetail = summary.Detail
				};
			}

			// The engine owns the restore verdict. The product only reports it.
			CheckpointRestorePlan plan = CheckpointRestoreLogic.Evaluate(
				checkpoint,
				destination.Exists,
				destination.Length);

			return new ArtifactInspection
			{
				DestinationExists = destination.Exists,
				DestinationLength = destination.Length,
				CheckpointExists = true,
				Checkpoint = checkpoint,
				RestorePlan = plan,
				CheckpointProblem = ECheckpointProblem.None,
				CheckpointDetail = plan.Reason
			};
		}

		/// <inheritdoc/>
		public CheckpointFileSummary SummarizeFile(string checkpointPath)
		{
			if (string.IsNullOrWhiteSpace(checkpointPath))
			{
				return new CheckpointFileSummary
				{
					CheckpointPath = checkpointPath ?? string.Empty,
					Status = ECheckpointFileStatus.Missing
				};
			}

			if (!File.Exists(checkpointPath))
			{
				return new CheckpointFileSummary
				{
					CheckpointPath = checkpointPath,
					Status = ECheckpointFileStatus.Missing
				};
			}

			TransferCheckpoint? checkpoint = store.TryLoad(checkpointPath);

			if (checkpoint != null)
				return new CheckpointFileSummary
				{
					CheckpointPath = checkpointPath,
					Status = ECheckpointFileStatus.Loaded,
					Checkpoint = checkpoint
				};

			// TryLoad collapsed the reason to null. Separate the cases with the engine's own
			// serializer so the product never invents a checkpoint format of its own.
			string text;

			try
			{
				text = File.ReadAllText(checkpointPath);
			}
			catch (Exception ex)
			{
				return new CheckpointFileSummary
				{
					CheckpointPath = checkpointPath,
					Status = ECheckpointFileStatus.Corrupt,
					Detail = "The checkpoint file could not be read: " + ex.Message
				};
			}

			try
			{
				TransferCheckpoint reread = serializer.Deserialize(text);

				// The engine refuses to hand back Stream artifacts; report that explicitly.
				return new CheckpointFileSummary
				{
					CheckpointPath = checkpointPath,
					Status = reread.Mode == EAcquisitionMode.Stream
						? ECheckpointFileStatus.StreamArtifact
						: ECheckpointFileStatus.Corrupt,
					Checkpoint = reread.Mode == EAcquisitionMode.Stream ? reread : null,
					Detail = reread.Mode == EAcquisitionMode.Stream
						? "The checkpoint is a Stream-mode artifact, which is never resumable."
						: "The checkpoint could not be interpreted as a resumable transfer."
				};
			}
			catch (CheckpointVersionException ex)
			{
				return new CheckpointFileSummary
				{
					CheckpointPath = checkpointPath,
					Status = ECheckpointFileStatus.UnsupportedVersion,
					Detail = "Checkpoint version " + ex.FoundVersion + " is newer than this build " +
						"understands (version " + ex.ExpectedVersion + ")."
				};
			}
			catch (CheckpointSerializationException ex)
			{
				return new CheckpointFileSummary
				{
					CheckpointPath = checkpointPath,
					Status = ECheckpointFileStatus.Corrupt,
					Detail = "The checkpoint is corrupt: " + ex.Message
				};
			}
			catch (Exception ex)
			{
				return new CheckpointFileSummary
				{
					CheckpointPath = checkpointPath,
					Status = ECheckpointFileStatus.Corrupt,
					Detail = "The checkpoint is not readable: " + ex.Message
				};
			}
		}

		private static string? DescribeIdentityMismatch(
			DownloadRecord record,
			TransferCheckpoint checkpoint)
		{
			if (!DestinationNormalizer.AreSame(checkpoint.DestinationPath, record.DestinationPath))
			{
				return "The checkpoint describes destination '" +
					checkpoint.DestinationPath + "', not this record's destination.";
			}

			bool sourceMatches =
				string.Equals(checkpoint.Url, record.SourceUrl, StringComparison.Ordinal)
				|| string.Equals(checkpoint.ResolvedUrl, record.SourceUrl, StringComparison.Ordinal);

			if (!sourceMatches && !string.IsNullOrEmpty(checkpoint.Url))
			{
				return "The checkpoint describes source '" +
					checkpoint.Url + "', not this record's source.";
			}

			return null;
		}

		private static DestinationFacts ReadDestination(string destinationPath)
		{
			try
			{
				if (File.Exists(destinationPath))
				{
					var info = new FileInfo(destinationPath);

					return new DestinationFacts(true, info.Length);
				}
			}
			catch (Exception)
			{
				// An unreadable destination is reported as absent-but-present-evidence later by
				// the presentation layer only through length/existence, never as a crash.
				return new DestinationFacts(true, -1);
			}

			return new DestinationFacts(false, -1);
		}

		private readonly struct DestinationFacts
		{
			public DestinationFacts(bool exists, long length)
			{
				Exists = exists;
				Length = length;
			}

			public bool Exists { get; }

			public long Length { get; }
		}
	}
}
