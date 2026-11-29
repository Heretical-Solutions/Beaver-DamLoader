using System;

using HereticalSolutions.BeaverDamLoader.Services;

using HereticalSolutions.Networking.FileTransfer;

namespace HereticalSolutions.BeaverDamLoader.Models
{
	/// <summary>
	/// The stable catalog record for one download. <see cref="DownloadId"/> is product-owned
	/// and survives retry, resume and process restart; the engine's runtime job id is never
	/// stored here (spec 4.1).
	/// </summary>
	public sealed class DownloadRecord
	{
		/// <summary>Stable product identity.</summary>
		public Guid DownloadId { get; set; }

		/// <summary>Absolute HTTP(S) source URL.</summary>
		public string SourceUrl { get; set; } = string.Empty;

		/// <summary>Absolute destination file path.</summary>
		public string DestinationPath { get; set; } = string.Empty;

		/// <summary>User-visible name, independent of the filename on disk.</summary>
		public string DisplayName { get; set; } = string.Empty;

		/// <summary>Creation time, UTC.</summary>
		public DateTimeOffset CreatedUtc { get; set; }

		/// <summary>Last mutation time, UTC. Drives the "recent update" sort.</summary>
		public DateTimeOffset UpdatedUtc { get; set; }

		/// <summary>Completion time, UTC, when the entry completed.</summary>
		public DateTimeOffset? CompletedUtc { get; set; }

		/// <summary>Most recent lifecycle, persisted across restarts.</summary>
		public EDownloadLifecycle LastKnownLifecycle { get; set; } = EDownloadLifecycle.Queued;

		/// <summary>
		/// Most recent acquisition mode. Null until the engine probe decides; null also means
		/// "unknown", which reconciliation must not treat as resumable.
		/// </summary>
		public EAcquisitionMode? LastKnownMode { get; set; }

		/// <summary>Total bytes, or -1 when unknown.</summary>
		public long TotalBytes { get; set; } = -1;

		/// <summary>Bytes committed at the last observation.</summary>
		public long BytesDownloaded { get; set; }

		/// <summary>Declared chunk count.</summary>
		public int ChunksTotal { get; set; }

		/// <summary>Committed chunk count.</summary>
		public int ChunksWritten { get; set; }

		/// <summary>Whether the last observation considered the job resumable.</summary>
		public bool Resumable { get; set; }

		/// <summary>Expected checksum digest, when the user supplied one.</summary>
		public string? ExpectedChecksum { get; set; }

		/// <summary>Checksum algorithm; <see cref="EChecksumType.None"/> disables verification.</summary>
		public EChecksumType ChecksumType { get; set; } = EChecksumType.Sha256;

		/// <summary>Whether this entry may fall back to the whole-body stream pipeline.</summary>
		public bool AllowStreamFallback { get; set; } = true;

		/// <summary>Latest user-facing error summary.</summary>
		public string? LastError { get; set; }

		/// <summary>Latest copyable diagnostic context for <see cref="LastError"/>.</summary>
		public string? LastErrorDetail { get; set; }

		/// <summary>Start attempts recorded for this entry, including retries.</summary>
		public int AttemptCount { get; set; }

		/// <summary>Evidence of deliberate artifact removal, separating it from file loss.</summary>
		public EArtifactDisposition ArtifactDisposition { get; set; } = EArtifactDisposition.None;

		/// <summary>The checkpoint path derived from the destination.</summary>
		public string CheckpointPath => CheckpointStore.GetCheckpointPath(DestinationPath);

		/// <summary>The normalized destination key used for correlation and collision checks.</summary>
		public string DestinationKey => DestinationNormalizer.Normalize(DestinationPath);

		/// <summary>True when the entry currently occupies its destination.</summary>
		public bool IsActive => DownloadLifecycle.OccupiesDestination(LastKnownLifecycle);

		/// <summary>True when the entry finished successfully.</summary>
		public bool IsCompleted => LastKnownLifecycle == EDownloadLifecycle.Completed;

		/// <summary>
		/// Creates a deep copy. Row view models and the catalog mutate records through this so
		/// persisted state and live state never alias accidentally.
		/// </summary>
		public DownloadRecord Clone()
		{
			return new DownloadRecord
			{
				DownloadId = DownloadId,
				SourceUrl = SourceUrl,
				DestinationPath = DestinationPath,
				DisplayName = DisplayName,
				CreatedUtc = CreatedUtc,
				UpdatedUtc = UpdatedUtc,
				CompletedUtc = CompletedUtc,
				LastKnownLifecycle = LastKnownLifecycle,
				LastKnownMode = LastKnownMode,
				TotalBytes = TotalBytes,
				BytesDownloaded = BytesDownloaded,
				ChunksTotal = ChunksTotal,
				ChunksWritten = ChunksWritten,
				Resumable = Resumable,
				ExpectedChecksum = ExpectedChecksum,
				ChecksumType = ChecksumType,
				AllowStreamFallback = AllowStreamFallback,
				LastError = LastError,
				LastErrorDetail = LastErrorDetail,
				AttemptCount = AttemptCount,
				ArtifactDisposition = ArtifactDisposition
			};
		}
	}
}
