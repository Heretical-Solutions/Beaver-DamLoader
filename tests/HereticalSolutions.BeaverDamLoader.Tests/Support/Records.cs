using System;
using System.Collections.Generic;

using HereticalSolutions.BeaverDamLoader.Models;

using HereticalSolutions.Networking.FileTransfer;

namespace HereticalSolutions.BeaverDamLoader.Tests.Support
{
	/// <summary>
	/// Builds catalog records for tests with sensible, explicit defaults.
	/// </summary>
	public static class Records
	{
		/// <summary>Fixed creation time so timestamp assertions are deterministic.</summary>
		public static readonly DateTimeOffset Epoch =
			new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

		/// <summary>The source URL matching a destination, so identity checks line up.</summary>
		public static string UrlFor(string destination)
		{
			return "https://example.test/" + System.IO.Path.GetFileName(destination);
		}

		/// <summary>Creates a downloading record for a 4 MiB known-size transfer.</summary>
		public static DownloadRecord Downloading(
			string destination = "/artifacts/payload.bin",
			string? url = null)
		{
			return new DownloadRecord
			{
				DownloadId = Guid.NewGuid(),
				SourceUrl = url ?? UrlFor(destination),
				DestinationPath = destination,
				DisplayName = System.IO.Path.GetFileName(destination),
				CreatedUtc = Epoch,
				UpdatedUtc = Epoch.AddMinutes(1),
				LastKnownLifecycle = EDownloadLifecycle.Downloading,
				LastKnownMode = EAcquisitionMode.KnownSize,
				TotalBytes = 4 * 1024 * 1024,
				BytesDownloaded = 1024 * 1024,
				ChunksTotal = 4,
				ChunksWritten = 1,
				Resumable = true,
				ChecksumType = EChecksumType.Sha256,
				AllowStreamFallback = true,
				AttemptCount = 1
			};
		}

		/// <summary>Creates a completed record.</summary>
		public static DownloadRecord Completed(string destination = "/artifacts/payload.bin")
		{
			DownloadRecord record = Downloading(destination);

			record.LastKnownLifecycle = EDownloadLifecycle.Completed;
			record.CompletedUtc = Epoch.AddMinutes(5);
			record.BytesDownloaded = record.TotalBytes;
			record.ChunksWritten = record.ChunksTotal;

			return record;
		}

		/// <summary>Creates a failed record.</summary>
		public static DownloadRecord Failed(string destination = "/artifacts/payload.bin")
		{
			DownloadRecord record = Downloading(destination);

			record.LastKnownLifecycle = EDownloadLifecycle.Failed;
			record.LastError = "Transfer failed.";
			record.LastErrorDetail = "InvalidOperationException: remote host closed.";

			return record;
		}

		/// <summary>Creates a cancelled record.</summary>
		public static DownloadRecord Cancelled(
			EArtifactDisposition disposition,
			string destination = "/artifacts/payload.bin")
		{
			DownloadRecord record = Downloading(destination);

			record.LastKnownLifecycle = EDownloadLifecycle.Cancelled;
			record.ArtifactDisposition = disposition;

			return record;
		}

		/// <summary>Creates an interrupted record from a previous process.</summary>
		public static DownloadRecord Interrupted(string destination = "/artifacts/payload.bin")
		{
			DownloadRecord record = Downloading(destination);

			record.LastKnownLifecycle = EDownloadLifecycle.Interrupted;

			return record;
		}

		/// <summary>Creates a stream-mode record, which is never resumable.</summary>
		public static DownloadRecord Stream(string destination = "/artifacts/payload.bin")
		{
			DownloadRecord record = Downloading(destination);

			record.LastKnownLifecycle = EDownloadLifecycle.Failed;
			record.LastKnownMode = EAcquisitionMode.Stream;
			record.TotalBytes = -1;
			record.ChunksTotal = 0;
			record.ChunksWritten = 0;
			record.Resumable = false;

			return record;
		}

		/// <summary>Creates a record with every field set distinctly, for round-trip checks.</summary>
		public static DownloadRecord FullyPopulated()
		{
			return new DownloadRecord
			{
				DownloadId = Guid.Parse("2b8b9c1a-3f47-4a52-9d6e-7f0c1a2b3d4e"),
				SourceUrl = "https://example.test/a/b/big%20file.zip?token=x#frag",
				DestinationPath = "/var/downloads/big file.zip",
				DisplayName = "Big file",
				CreatedUtc = new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.Zero),
				UpdatedUtc = new DateTimeOffset(2026, 3, 4, 5, 9, 10, TimeSpan.Zero),
				CompletedUtc = new DateTimeOffset(2026, 3, 4, 5, 12, 0, TimeSpan.Zero),
				LastKnownLifecycle = EDownloadLifecycle.Completed,
				LastKnownMode = EAcquisitionMode.RangeDiscovery,
				TotalBytes = 12345678901,
				BytesDownloaded = 12345678901,
				ChunksTotal = 1024,
				ChunksWritten = 1024,
				Resumable = false,
				ExpectedChecksum = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
				ChecksumType = EChecksumType.Md5,
				AllowStreamFallback = false,
				LastError = "checksum mismatch",
				LastErrorDetail = "Expected abc, got def (SHA-256).",
				AttemptCount = 7,
				ArtifactDisposition = EArtifactDisposition.CheckpointRetiredOnCompletion
			};
		}

		/// <summary>Compares two records field by field, returning the mismatching names.</summary>
		public static IReadOnlyList<string> Differences(DownloadRecord left, DownloadRecord right)
		{
			var diffs = new List<string>();

			void Check(string name, object? a, object? b)
			{
				if (!Equals(a, b))
					diffs.Add(name + ": <" + a + "> vs <" + b + ">");
			}

			Check(nameof(DownloadRecord.DownloadId), left.DownloadId, right.DownloadId);
			Check(nameof(DownloadRecord.SourceUrl), left.SourceUrl, right.SourceUrl);
			Check(nameof(DownloadRecord.DestinationPath), left.DestinationPath, right.DestinationPath);
			Check(nameof(DownloadRecord.DisplayName), left.DisplayName, right.DisplayName);
			Check(nameof(DownloadRecord.CreatedUtc), left.CreatedUtc, right.CreatedUtc);
			Check(nameof(DownloadRecord.UpdatedUtc), left.UpdatedUtc, right.UpdatedUtc);
			Check(nameof(DownloadRecord.CompletedUtc), left.CompletedUtc, right.CompletedUtc);
			Check(nameof(DownloadRecord.LastKnownLifecycle), left.LastKnownLifecycle, right.LastKnownLifecycle);
			Check(nameof(DownloadRecord.LastKnownMode), left.LastKnownMode, right.LastKnownMode);
			Check(nameof(DownloadRecord.TotalBytes), left.TotalBytes, right.TotalBytes);
			Check(nameof(DownloadRecord.BytesDownloaded), left.BytesDownloaded, right.BytesDownloaded);
			Check(nameof(DownloadRecord.ChunksTotal), left.ChunksTotal, right.ChunksTotal);
			Check(nameof(DownloadRecord.ChunksWritten), left.ChunksWritten, right.ChunksWritten);
			Check(nameof(DownloadRecord.Resumable), left.Resumable, right.Resumable);
			Check(nameof(DownloadRecord.ExpectedChecksum), left.ExpectedChecksum, right.ExpectedChecksum);
			Check(nameof(DownloadRecord.ChecksumType), left.ChecksumType, right.ChecksumType);
			Check(nameof(DownloadRecord.AllowStreamFallback), left.AllowStreamFallback, right.AllowStreamFallback);
			Check(nameof(DownloadRecord.LastError), left.LastError, right.LastError);
			Check(nameof(DownloadRecord.LastErrorDetail), left.LastErrorDetail, right.LastErrorDetail);
			Check(nameof(DownloadRecord.AttemptCount), left.AttemptCount, right.AttemptCount);
			Check(nameof(DownloadRecord.ArtifactDisposition), left.ArtifactDisposition, right.ArtifactDisposition);

			return diffs;
		}
	}
}
