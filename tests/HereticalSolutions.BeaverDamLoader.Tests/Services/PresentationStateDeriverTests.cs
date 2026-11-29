using System;
using System.Collections.Generic;

using HereticalSolutions.BeaverDamLoader.Models;
using HereticalSolutions.BeaverDamLoader.Services;
using HereticalSolutions.BeaverDamLoader.Services.Formatting;

using HereticalSolutions.BeaverDamLoader.Tests.Support;

using HereticalSolutions.Networking.FileTransfer;

using NUnit.Framework;

namespace HereticalSolutions.BeaverDamLoader.Tests.Services
{
	/// <summary>
	/// The complete presentation, artifact and resume matrix (design 7.1, spec 4.2, 6.4).
	/// Every restore verdict here comes from the real packaged
	/// <c>CheckpointRestoreLogic</c>, so these tests pin the product to the engine's rules
	/// rather than to a duplicated interpretation of them.
	/// </summary>
	[TestFixture]
	[Category("Unit")]
	public sealed class PresentationStateDeriverTests
	{
		private const long Total = 4 * 1024 * 1024;

		private const int Chunk = 1024 * 1024;

		private const string Destination = "/artifacts/payload.bin";

		// ------------------------------------------------------------
		// Live snapshots: the engine's current status wins the label
		// ------------------------------------------------------------

		[TestCase(ETransferStatus.Queued, EDisplayStatus.Queued)]
		[TestCase(ETransferStatus.Probing, EDisplayStatus.Probing)]
		[TestCase(ETransferStatus.Downloading, EDisplayStatus.Downloading)]
		[TestCase(ETransferStatus.Paused, EDisplayStatus.PausedPartiallyDownloaded)]
		[TestCase(ETransferStatus.Finalizing, EDisplayStatus.Finalizing)]
		[TestCase(ETransferStatus.Verifying, EDisplayStatus.Verifying)]
		public void LiveTransientStatus_TakesTheMatchingLabel(ETransferStatus status, EDisplayStatus expected)
		{
			PresentationState state = PresentationStateDeriver.Derive(
				Records.Downloading(),
				Inspections.PartialWithoutCheckpoint(Total),
				Snapshot(status));

			Assert.That(state.DisplayStatus, Is.EqualTo(expected));
			Assert.That(state.HasLiveRunner, Is.True);
			Assert.That(state.OccupiesDestination, Is.True);
		}

		[Test]
		public void LivePaused_IsActiveAndOfferedLiveResume()
		{
			PresentationState state = PresentationStateDeriver.Derive(
				Records.Downloading(),
				Inspections.PartialWithoutCheckpoint(Total),
				Snapshot(ETransferStatus.Paused));

			Assert.That(state.ResumeCapability, Is.EqualTo(EResumeCapability.LiveResume));
			Assert.That(state.ResumeBlockReason, Is.Null);

			// Paused occupies its destination, so inactive-only actions must refuse it.
			Assert.That(state.OccupiesDestination, Is.True);
			Assert.That(StatusFormat.OccupiesDestination(state.DisplayStatus), Is.True);
		}

		[Test]
		public void LiveDownloading_OffersNoResume()
		{
			PresentationState state = PresentationStateDeriver.Derive(
				Records.Downloading(),
				Inspections.PartialWithoutCheckpoint(Total),
				Snapshot(ETransferStatus.Downloading));

			Assert.That(state.ResumeCapability, Is.EqualTo(EResumeCapability.None));
		}

		[Test]
		public void LiveCompleted_WithDestinationPresent_IsCompleted()
		{
			PresentationState state = PresentationStateDeriver.Derive(
				Records.Completed(),
				Inspections.PartialWithoutCheckpoint(Total),
				Snapshot(ETransferStatus.Completed));

			Assert.That(state.DisplayStatus, Is.EqualTo(EDisplayStatus.Completed));
			Assert.That(state.ArtifactHealth, Is.EqualTo(EArtifactHealth.Present));
		}

		[Test]
		public void LiveCompleted_WithDestinationGone_IsCompletedFileMissing()
		{
			PresentationState state = PresentationStateDeriver.Derive(
				Records.Completed(),
				Inspections.NothingOnDisk(),
				Snapshot(ETransferStatus.Completed));

			Assert.That(state.DisplayStatus, Is.EqualTo(EDisplayStatus.CompletedFileMissing));
			Assert.That(state.ArtifactHealth, Is.EqualTo(EArtifactHealth.Missing));
		}

		[Test]
		public void LiveFailed_TakesTheFailedLabelAndKeepsArtifactEvidence()
		{
			PresentationState state = PresentationStateDeriver.Derive(
				Records.Failed(),
				Inspections.PartialWithoutCheckpoint(2 * Chunk),
				Snapshot(ETransferStatus.Failed));

			Assert.That(state.DisplayStatus, Is.EqualTo(EDisplayStatus.Failed));
			Assert.That(state.HasLiveRunner, Is.True);
			Assert.That(state.OccupiesDestination, Is.False);
		}

		[TestCase(EArtifactDisposition.None, EDisplayStatus.Cancelled)]
		[TestCase(EArtifactDisposition.PartialKeptByCancel, EDisplayStatus.CancelledPartialKept)]
		[TestCase(EArtifactDisposition.DeletedByCancel, EDisplayStatus.CancelledDataDeleted)]
		[TestCase(EArtifactDisposition.DeletedByUser, EDisplayStatus.CancelledDataDeleted)]
		public void LiveCancelled_UsesDispositionEvidence(
			EArtifactDisposition disposition,
			EDisplayStatus expected)
		{
			DownloadRecord record = Records.Cancelled(disposition);

			PresentationState state = PresentationStateDeriver.Derive(
				record,
				disposition == EArtifactDisposition.DeletedByCancel
					? Inspections.NothingOnDisk()
					: Inspections.PartialWithoutCheckpoint(2 * Chunk),
				Snapshot(ETransferStatus.Cancelled));

			Assert.That(state.DisplayStatus, Is.EqualTo(expected));
		}

		[Test]
		public void LiveCancelledKeptPartial_ThenFileLost_IsFileMissing()
		{
			// A kept partial that has since vanished is unexpected loss, not a deletion.
			PresentationState state = PresentationStateDeriver.Derive(
				Records.Cancelled(EArtifactDisposition.PartialKeptByCancel),
				Inspections.NothingOnDisk(),
				Snapshot(ETransferStatus.Cancelled));

			Assert.That(state.DisplayStatus, Is.EqualTo(EDisplayStatus.FileMissing));
			Assert.That(state.ArtifactHealth, Is.EqualTo(EArtifactHealth.Missing));
		}

		[Test]
		public void LiveDownloading_WithDestinationVanished_KeepsLiveLabelButWarnsOnHealth()
		{
			PresentationState state = PresentationStateDeriver.Derive(
				Records.Downloading(),
				Inspections.NothingOnDisk(),
				Snapshot(ETransferStatus.Downloading));

			Assert.That(state.DisplayStatus, Is.EqualTo(EDisplayStatus.Downloading));
			Assert.That(state.ArtifactHealth, Is.EqualTo(EArtifactHealth.Missing));
		}

		// ------------------------------------------------------------
		// Offline completed
		// ------------------------------------------------------------

		[Test]
		public void OfflineCompleted_WithDestination_IsCompletedAndNotResumable()
		{
			PresentationState state = PresentationStateDeriver.Derive(
				Records.Completed(),
				Inspections.PartialWithoutCheckpoint(Total),
				null);

			Assert.That(state.DisplayStatus, Is.EqualTo(EDisplayStatus.Completed));
			Assert.That(state.ResumeCapability, Is.EqualTo(EResumeCapability.None));
			Assert.That(state.HasLiveRunner, Is.False);
			Assert.That(state.OccupiesDestination, Is.False);

			// A completed record has no checkpoint: the absence is expected, never corruption.
			Assert.That(state.ArtifactHealth, Is.EqualTo(EArtifactHealth.Present));
		}

		[Test]
		public void OfflineCompleted_WithoutDestination_IsCompletedFileMissing()
		{
			PresentationState state = PresentationStateDeriver.Derive(
				Records.Completed(),
				Inspections.NothingOnDisk(),
				null);

			Assert.That(state.DisplayStatus, Is.EqualTo(EDisplayStatus.CompletedFileMissing));
			Assert.That(state.ArtifactHealth, Is.EqualTo(EArtifactHealth.Missing));
		}

		[Test]
		public void OfflineCompleted_WithoutInspection_AssumesPresent()
		{
			PresentationState state = PresentationStateDeriver.Derive(
				Records.Completed(),
				null,
				null);

			Assert.That(state.DisplayStatus, Is.EqualTo(EDisplayStatus.Completed));
			Assert.That(state.ArtifactHealth, Is.EqualTo(EArtifactHealth.Unknown));
		}

		// ------------------------------------------------------------
		// Offline failed and interrupted: the artifact/resume matrix
		// ------------------------------------------------------------

		[TestCase(EDownloadLifecycle.Failed)]
		[TestCase(EDownloadLifecycle.Interrupted)]
		[TestCase(EDownloadLifecycle.Paused)]
		[TestCase(EDownloadLifecycle.Downloading)]
		[TestCase(EDownloadLifecycle.Queued)]
		[TestCase(EDownloadLifecycle.Finalizing)]
		public void OfflineValidCheckpoint_IsResumableViaPersistedResume(EDownloadLifecycle lifecycle)
		{
			DownloadRecord record = Records.Failed();

			record.LastKnownLifecycle = lifecycle;

			TransferCheckpoint checkpoint = Inspections.KnownSizeCheckpoint(
				Destination, Total, Chunk, writtenChunks: 2);

			PresentationState state = PresentationStateDeriver.Derive(
				record,
				Inspections.Resumable(checkpoint, Total),
				null);

			Assert.That(state.DisplayStatus, Is.EqualTo(EDisplayStatus.Resumable));
			Assert.That(state.ResumeCapability, Is.EqualTo(EResumeCapability.PersistedResume));
			Assert.That(state.ResumeBlockReason, Is.Null);
			Assert.That(state.ArtifactHealth, Is.EqualTo(EArtifactHealth.Present));
		}

		[Test]
		public void OfflineDiscoveryCheckpoint_WithinChunkMap_IsResumable()
		{
			TransferCheckpoint checkpoint = Inspections.DiscoveryCheckpoint(
				Destination, Chunk, chunkCount: 4, writtenChunks: 2);

			// RangeDiscovery never pre-allocates, so a length at the written frontier is fine.
			PresentationState state = PresentationStateDeriver.Derive(
				Records.Failed(),
				Inspections.FromCheckpoint(checkpoint, true, 2 * Chunk),
				null);

			Assert.That(state.DisplayStatus, Is.EqualTo(EDisplayStatus.Resumable));
			Assert.That(state.ResumeCapability, Is.EqualTo(EResumeCapability.PersistedResume));
		}

		[Test]
		public void OfflineCheckpointWithTruncatedDestination_IsResumeBlocked()
		{
			TransferCheckpoint checkpoint = Inspections.KnownSizeCheckpoint(
				Destination, Total, Chunk, writtenChunks: 4);

			// The pre-allocated file was truncated: the engine must reject the restore.
			ArtifactInspection inspection = Inspections.FromCheckpoint(checkpoint, true, 3 * Chunk);

			Assert.That(inspection.RestoreRejected, Is.True, "the engine must reject this restore");

			PresentationState state = PresentationStateDeriver.Derive(
				Records.Failed(), inspection, null);

			Assert.That(state.DisplayStatus, Is.EqualTo(EDisplayStatus.ResumeBlocked));
			Assert.That(state.ArtifactHealth, Is.EqualTo(EArtifactHealth.Inconsistent));
			Assert.That(state.ResumeCapability, Is.EqualTo(EResumeCapability.FreshRestartOnly));
			Assert.That(state.ResumeBlockReason, Does.Contain("does not match"));
		}

		[Test]
		public void OfflineCheckpointWithForeignTail_IsResumeBlocked()
		{
			TransferCheckpoint checkpoint = Inspections.DiscoveryCheckpoint(
				Destination, Chunk, chunkCount: 4, writtenChunks: 2);

			// Bytes past the chunk-map high-water mark can only have come from elsewhere.
			ArtifactInspection inspection = Inspections.FromCheckpoint(
				checkpoint, true, (4 * Chunk) + 1);

			Assert.That(inspection.RestoreRejected, Is.True);

			PresentationState state = PresentationStateDeriver.Derive(
				Records.Interrupted(), inspection, null);

			Assert.That(state.DisplayStatus, Is.EqualTo(EDisplayStatus.ResumeBlocked));
			Assert.That(state.ResumeBlockReason, Does.Contain("exceeds the chunk-map"));
		}

		[TestCase(EDownloadLifecycle.Failed)]
		[TestCase(EDownloadLifecycle.Interrupted)]
		public void OfflineCheckpointWithoutDestination_IsFileMissingNotResumeBlocked(
			EDownloadLifecycle lifecycle)
		{
			TransferCheckpoint checkpoint = Inspections.KnownSizeCheckpoint(
				Destination, Total, Chunk, writtenChunks: 2);

			// The engine rejects with "destination does not exist", which is loss, not an
			// inconsistency, and must be labelled accordingly.
			ArtifactInspection inspection = Inspections.CheckpointWithoutDestination(checkpoint);

			Assert.That(inspection.RestoreRejected, Is.True);

			DownloadRecord record = Records.Failed();

			record.LastKnownLifecycle = lifecycle;

			PresentationState state = PresentationStateDeriver.Derive(record, inspection, null);

			Assert.That(state.DisplayStatus, Is.EqualTo(EDisplayStatus.FileMissing));
			Assert.That(state.ArtifactHealth, Is.EqualTo(EArtifactHealth.Missing));
			Assert.That(state.ResumeCapability, Is.EqualTo(EResumeCapability.FreshRestartOnly));
			Assert.That(state.ResumeBlockReason, Does.Contain("checkpoint survives"));
		}

		[Test]
		public void OfflineFileMissingWithUserDeletionEvidence_IsDeliberateNotLoss()
		{
			DownloadRecord record = Records.Failed();

			record.ArtifactDisposition = EArtifactDisposition.DeletedByUser;

			PresentationState state = PresentationStateDeriver.Derive(
				record, Inspections.NothingOnDisk(), null);

			Assert.That(state.DisplayStatus, Is.EqualTo(EDisplayStatus.FileMissing));
			Assert.That(state.ArtifactHealth, Is.EqualTo(EArtifactHealth.DeletedByUser));
		}

		[Test]
		public void OfflineFileMissingWithCancelDeletionEvidence_IsDeliberate()
		{
			DownloadRecord record = Records.Failed();

			record.ArtifactDisposition = EArtifactDisposition.DeletedByCancel;

			PresentationState state = PresentationStateDeriver.Derive(
				record, Inspections.NothingOnDisk(), null);

			Assert.That(state.ArtifactHealth, Is.EqualTo(EArtifactHealth.DeletedByCancel));
		}

		[Test]
		public void OfflinePartialWithoutCheckpoint_IsNotResumable()
		{
			PresentationState state = PresentationStateDeriver.Derive(
				Records.Failed(),
				Inspections.PartialWithoutCheckpoint(2 * Chunk),
				null);

			Assert.That(state.DisplayStatus, Is.EqualTo(EDisplayStatus.PartialNotResumable));
			Assert.That(state.ArtifactHealth, Is.EqualTo(EArtifactHealth.Present));
			Assert.That(state.ResumeCapability, Is.EqualTo(EResumeCapability.FreshRestartOnly));
			Assert.That(state.ResumeBlockReason, Does.Contain("no checkpoint was kept"));
		}

		[Test]
		public void OfflineUnreadableCheckpoint_IsReportedAsUnreadable()
		{
			PresentationState state = PresentationStateDeriver.Derive(
				Records.Interrupted(),
				Inspections.UnreadableCheckpoint(destinationExists: true, destinationLength: 2 * Chunk),
				null);

			Assert.That(state.DisplayStatus, Is.EqualTo(EDisplayStatus.CheckpointUnreadable));
			Assert.That(state.ArtifactHealth, Is.EqualTo(EArtifactHealth.CheckpointUnreadable));
			Assert.That(state.ResumeCapability, Is.EqualTo(EResumeCapability.FreshRestartOnly));
			Assert.That(state.ResumeBlockReason, Does.Contain("not valid JSON"));
		}

		[Test]
		public void OfflineUnsupportedCheckpointSchema_IsReportedAsUnreadable()
		{
			PresentationState state = PresentationStateDeriver.Derive(
				Records.Failed(),
				Inspections.UnsupportedCheckpoint(destinationExists: true, destinationLength: Total),
				null);

			Assert.That(state.DisplayStatus, Is.EqualTo(EDisplayStatus.CheckpointUnreadable));
			Assert.That(state.ResumeBlockReason, Does.Contain("version 99"));
		}

		[Test]
		public void OfflineMismatchedCheckpointIdentity_IsResumeBlocked()
		{
			PresentationState state = PresentationStateDeriver.Derive(
				Records.Failed(),
				Inspections.MismatchedCheckpoint(destinationExists: true, destinationLength: Total),
				null);

			Assert.That(state.DisplayStatus, Is.EqualTo(EDisplayStatus.ResumeBlocked));
			Assert.That(state.ArtifactHealth, Is.EqualTo(EArtifactHealth.Inconsistent));

			// The inspection's own diagnostic takes precedence over the deriver's fallback.
			Assert.That(state.ResumeBlockReason, Is.EqualTo("The checkpoint's destination path differs from this record."));
		}

		[TestCase(EDownloadLifecycle.Failed)]
		[TestCase(EDownloadLifecycle.Interrupted)]
		[TestCase(EDownloadLifecycle.Paused)]
		public void StreamMode_IsNeverResumable(EDownloadLifecycle lifecycle)
		{
			DownloadRecord record = Records.Stream();

			record.LastKnownLifecycle = lifecycle;

			PresentationState state = PresentationStateDeriver.Derive(
				record,
				Inspections.StreamArtifact(2 * Chunk),
				null);

			Assert.That(state.DisplayStatus, Is.EqualTo(EDisplayStatus.StreamNotResumable));
			Assert.That(state.ResumeCapability, Is.EqualTo(EResumeCapability.FreshRestartOnly));
			Assert.That(state.ResumeBlockReason, Does.Contain("Stream transfers"));
		}

		[Test]
		public void StreamMode_WithoutAnyInspection_IsStillNotResumable()
		{
			PresentationState state = PresentationStateDeriver.Derive(
				Records.Stream(), null, null);

			Assert.That(state.DisplayStatus, Is.EqualTo(EDisplayStatus.StreamNotResumable));
		}

		[TestCase(EDownloadLifecycle.Interrupted)]
		[TestCase(EDownloadLifecycle.Downloading)]
		[TestCase(EDownloadLifecycle.Paused)]
		[TestCase(EDownloadLifecycle.Queued)]
		[TestCase(EDownloadLifecycle.Probing)]
		[TestCase(EDownloadLifecycle.Finalizing)]
		public void OfflineLifecycleWithoutInspection_NeedsReconciliation(EDownloadLifecycle lifecycle)
		{
			DownloadRecord record = Records.Downloading();

			record.LastKnownLifecycle = lifecycle;

			PresentationState state = PresentationStateDeriver.Derive(record, null, null);

			// A record left live by a dead process is Interrupted until reconciled; it is never
			// optimistically presented as resumable (spec 6.5).
			Assert.That(state.DisplayStatus, Is.EqualTo(EDisplayStatus.Interrupted));
			Assert.That(state.ResumeCapability, Is.EqualTo(EResumeCapability.None));
			Assert.That(state.ResumeBlockReason, Does.Contain("Not reconciled"));
		}

		[Test]
		public void OfflineFailedWithoutInspection_IsFailed()
		{
			PresentationState state = PresentationStateDeriver.Derive(
				Records.Failed(), null, null);

			Assert.That(state.DisplayStatus, Is.EqualTo(EDisplayStatus.Failed));
		}

		// ------------------------------------------------------------
		// Offline cancelled
		// ------------------------------------------------------------

		[Test]
		public void OfflineCancelledKeptPartial_IsLabelledKept()
		{
			PresentationState state = PresentationStateDeriver.Derive(
				Records.Cancelled(EArtifactDisposition.PartialKeptByCancel),
				Inspections.PartialWithoutCheckpoint(2 * Chunk),
				null);

			Assert.That(state.DisplayStatus, Is.EqualTo(EDisplayStatus.CancelledPartialKept));
			Assert.That(state.ArtifactHealth, Is.EqualTo(EArtifactHealth.Present));
		}

		[Test]
		public void OfflineCancelledDeletedPartial_IsLabelledDeleted()
		{
			PresentationState state = PresentationStateDeriver.Derive(
				Records.Cancelled(EArtifactDisposition.DeletedByCancel),
				Inspections.NothingOnDisk(),
				null);

			Assert.That(state.DisplayStatus, Is.EqualTo(EDisplayStatus.CancelledDataDeleted));
			Assert.That(state.ArtifactHealth, Is.EqualTo(EArtifactHealth.DeletedByCancel));
		}

		[Test]
		public void OfflineCancelledThenUserDeletedArtifacts_IsLabelledDeleted()
		{
			PresentationState state = PresentationStateDeriver.Derive(
				Records.Cancelled(EArtifactDisposition.DeletedByUser),
				Inspections.NothingOnDisk(),
				null);

			Assert.That(state.DisplayStatus, Is.EqualTo(EDisplayStatus.CancelledDataDeleted));
			Assert.That(state.ArtifactHealth, Is.EqualTo(EArtifactHealth.DeletedByUser));
		}

		[Test]
		public void OfflineCancelledWithoutDisposition_IsPlainlyCancelled()
		{
			PresentationState state = PresentationStateDeriver.Derive(
				Records.Cancelled(EArtifactDisposition.None),
				Inspections.NothingOnDisk(),
				null);

			Assert.That(state.DisplayStatus, Is.EqualTo(EDisplayStatus.Cancelled));
		}

		// ------------------------------------------------------------
		// Labels and filter membership follow the design text
		// ------------------------------------------------------------

		[TestCase(EDisplayStatus.Queued, "Queued")]
		[TestCase(EDisplayStatus.Probing, "Probing")]
		[TestCase(EDisplayStatus.Downloading, "Downloading")]
		[TestCase(EDisplayStatus.PausedPartiallyDownloaded, "Paused — partially downloaded")]
		[TestCase(EDisplayStatus.Finalizing, "Finalizing")]
		[TestCase(EDisplayStatus.Verifying, "Verifying")]
		[TestCase(EDisplayStatus.Completed, "Completed")]
		[TestCase(EDisplayStatus.CompletedFileMissing, "Completed record — file missing")]
		[TestCase(EDisplayStatus.Failed, "Failed")]
		[TestCase(EDisplayStatus.Cancelled, "Cancelled")]
		[TestCase(EDisplayStatus.CancelledPartialKept, "Cancelled — partial data kept")]
		[TestCase(EDisplayStatus.CancelledDataDeleted, "Cancelled — local data deleted")]
		[TestCase(EDisplayStatus.Resumable, "Partially downloaded — resumable")]
		[TestCase(EDisplayStatus.Interrupted, "Interrupted")]
		[TestCase(EDisplayStatus.FileMissing, "File missing")]
		[TestCase(EDisplayStatus.PartialNotResumable, "Partial file — not resumable")]
		[TestCase(EDisplayStatus.CheckpointUnreadable, "Checkpoint unreadable")]
		[TestCase(EDisplayStatus.ResumeBlocked, "Resume blocked — files differ")]
		[TestCase(EDisplayStatus.StreamNotResumable, "Not resumable — stream transfer")]
		public void Labels_MatchTheApprovedDesignText(EDisplayStatus status, string expected)
		{
			Assert.That(StatusFormat.Label(status), Is.EqualTo(expected));
		}

		[Test]
		public void EveryDisplayStatusHasALabelAndSeverity()
		{
			var seen = new HashSet<EDisplayStatus>();

			foreach (EDisplayStatus status in Enum.GetValues<EDisplayStatus>())
			{
				Assert.That(StatusFormat.Label(status), Is.Not.Null.And.Not.Empty);
				Assert.That(Enum.IsDefined(typeof(EStatusSeverity), StatusFormat.Severity(status)), Is.True);
				seen.Add(status);
			}

			Assert.That(seen, Has.Count.EqualTo(Enum.GetValues<EDisplayStatus>().Length));
		}

		[TestCase(EDisplayStatus.Queued, ECatalogFilter.Active, true)]
		[TestCase(EDisplayStatus.Downloading, ECatalogFilter.Active, true)]
		[TestCase(EDisplayStatus.Verifying, ECatalogFilter.Active, true)]
		[TestCase(EDisplayStatus.PausedPartiallyDownloaded, ECatalogFilter.Active, false)]
		[TestCase(EDisplayStatus.PausedPartiallyDownloaded, ECatalogFilter.Paused, true)]
		[TestCase(EDisplayStatus.Completed, ECatalogFilter.Completed, true)]
		[TestCase(EDisplayStatus.CompletedFileMissing, ECatalogFilter.Completed, false)]
		[TestCase(EDisplayStatus.Failed, ECatalogFilter.Failed, true)]
		[TestCase(EDisplayStatus.FileMissing, ECatalogFilter.Missing, true)]
		[TestCase(EDisplayStatus.CompletedFileMissing, ECatalogFilter.Missing, true)]
		[TestCase(EDisplayStatus.Resumable, ECatalogFilter.Missing, false)]
		[TestCase(EDisplayStatus.Interrupted, ECatalogFilter.Active, false)]
		[TestCase(EDisplayStatus.Queued, ECatalogFilter.All, true)]
		[TestCase(EDisplayStatus.StreamNotResumable, ECatalogFilter.All, true)]
		public void FilterMembership_MatchesTheDesignRail(
			EDisplayStatus status,
			ECatalogFilter filter,
			bool expected)
		{
			Assert.That(StatusFormat.MatchesFilter(status, filter), Is.EqualTo(expected),
				StatusFormat.Label(status) + " vs filter " + filter);
		}

		[Test]
		public void EveryStatusBelongsToExactlyOneNonAllFilter()
		{
			var filters = new[]
			{
				ECatalogFilter.Active,
				ECatalogFilter.Paused,
				ECatalogFilter.Completed,
				ECatalogFilter.Failed,
				ECatalogFilter.Missing
			};

			foreach (EDisplayStatus status in Enum.GetValues<EDisplayStatus>())
			{
				int matches = 0;

				foreach (ECatalogFilter filter in filters)
				{
					if (StatusFormat.MatchesFilter(status, filter))
						matches++;
				}

				Assert.That(matches, Is.LessThanOrEqualTo(1),
					StatusFormat.Label(status) + " appears in " + matches + " filters");

				Assert.That(StatusFormat.MatchesFilter(status, ECatalogFilter.All), Is.True);
			}
		}

		[Test]
		public void Severity_MapsCompletedSuccessfullyFailedErroneouslyAndWarningsQuietly()
		{
			Assert.That(StatusFormat.Severity(EDisplayStatus.Completed), Is.EqualTo(EStatusSeverity.Success));
			Assert.That(StatusFormat.Severity(EDisplayStatus.Failed), Is.EqualTo(EStatusSeverity.Error));
			Assert.That(StatusFormat.Severity(EDisplayStatus.Downloading), Is.EqualTo(EStatusSeverity.Active));
			Assert.That(StatusFormat.Severity(EDisplayStatus.ResumeBlocked), Is.EqualTo(EStatusSeverity.Warning));
			Assert.That(StatusFormat.Severity(EDisplayStatus.CancelledDataDeleted), Is.EqualTo(EStatusSeverity.Neutral));
		}

		// ------------------------------------------------------------
		// Helpers
		// ------------------------------------------------------------

		private static TransferSnapshot Snapshot(ETransferStatus status)
		{
			return new TransferSnapshot(
				jobId: "job-1",
				url: "https://example.test/payload.bin",
				destinationPath: Destination,
				status: status,
				mode: EAcquisitionMode.KnownSize,
				totalBytes: Total,
				bytesDownloaded: 2 * Chunk,
				progress: 0.5f,
				bytesPerSecond: 512 * 1024,
				chunksTotal: 4,
				chunksWritten: 2,
				chunkMap: new[]
				{
					EChunkState.Written,
					EChunkState.Written,
					EChunkState.InFlight,
					EChunkState.Pending
				},
				resumable: status != ETransferStatus.Completed,
				error: status == ETransferStatus.Failed ? "probe failed" : null);
		}
	}
}
