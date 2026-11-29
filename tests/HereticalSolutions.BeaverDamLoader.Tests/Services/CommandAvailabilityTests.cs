using System;
using System.IO;

using HereticalSolutions.BeaverDamLoader.Models;
using HereticalSolutions.BeaverDamLoader.Services;

using HereticalSolutions.BeaverDamLoader.Tests.Support;

using HereticalSolutions.Networking.FileTransfer;

using NUnit.Framework;

namespace HereticalSolutions.BeaverDamLoader.Tests.Services
{
	/// <summary>
	/// Command availability tests (spec 6.3, design 5.4). A command is offered only when it can
	/// actually succeed, and inactive-only destructive actions must refuse live and paused jobs.
	/// </summary>
	[TestFixture]
	[Category("Unit")]
	public sealed class CommandAvailabilityTests
	{
		private TempDirectory scratch = null!;

		private string destination = null!;

		[SetUp]
		public void SetUp()
		{
			scratch = new TempDirectory("commands");

			destination = scratch.Combine("payload.bin");
		}

		[TearDown]
		public void TearDown()
		{
			scratch.Dispose();
		}

		[Test]
		public void LiveDownloading_CanPauseAndCancelButNotResumeRetryOrDestroy()
		{
			DownloadRecord record = Records.Downloading(destination);

			PresentationState state = PresentationStateDeriver.Derive(
				record, Inspections.PartialWithoutCheckpoint(1024), Snapshot(ETransferStatus.Downloading));

			CommandAvailability commands = CommandAvailability.Derive(record, state, null);

			Assert.That(commands.CanPause, Is.True);
			Assert.That(commands.CanCancel, Is.True);
			Assert.That(commands.CanResume, Is.False);
			Assert.That(commands.CanRetry, Is.False, "retry must never touch a live job");
			Assert.That(commands.CanRemoveFromHistory, Is.False);
			Assert.That(commands.CanDeleteArtifacts, Is.False);
			Assert.That(commands.RemoveReason, Does.Contain("still active"));
			Assert.That(commands.DeleteReason, Does.Contain("still active"));
			Assert.That(commands.RetryReason, Does.Contain("running transfer"));
		}

		[Test]
		public void LivePaused_CanResumeAndCancelButNotPauseOrDestroy()
		{
			DownloadRecord record = Records.Downloading(destination);

			PresentationState state = PresentationStateDeriver.Derive(
				record, Inspections.PartialWithoutCheckpoint(1024), Snapshot(ETransferStatus.Paused));

			CommandAvailability commands = CommandAvailability.Derive(record, state, null);

			Assert.That(commands.CanResume, Is.True);
			Assert.That(commands.CanCancel, Is.True);
			Assert.That(commands.CanPause, Is.False);
			Assert.That(commands.PauseReason, Does.Contain("Only a downloading job"));

			// Paused counts as active, so removal and artifact deletion are refused (spec 4.6).
			Assert.That(commands.CanRemoveFromHistory, Is.False);
			Assert.That(commands.CanDeleteArtifacts, Is.False);
			Assert.That(commands.CanRetry, Is.False);
		}

		[Test]
		public void LiveFinalizingOrVerifying_CannotBePausedButCanBeCancelled()
		{
			foreach (ETransferStatus status in new[]
			{
				ETransferStatus.Finalizing,
				ETransferStatus.Verifying,
				ETransferStatus.Queued,
				ETransferStatus.Probing
			})
			{
				DownloadRecord record = Records.Downloading(destination);

				PresentationState state = PresentationStateDeriver.Derive(
					record, Inspections.PartialWithoutCheckpoint(1024), Snapshot(status));

				CommandAvailability commands = CommandAvailability.Derive(record, state, null);

				Assert.That(commands.CanPause, Is.False, status + " must not offer pause");
				Assert.That(commands.CanCancel, Is.True, status + " must offer cancel");
				Assert.That(commands.CanRemoveFromHistory, Is.False, status + " occupies its destination");
			}
		}

		[Test]
		public void LiveFailed_IsTerminalSoNeitherCancelNorRetryIsOffered()
		{
			DownloadRecord record = Records.Failed(destination);

			PresentationState state = PresentationStateDeriver.Derive(
				record, Inspections.PartialWithoutCheckpoint(1024), Snapshot(ETransferStatus.Failed));

			CommandAvailability commands = CommandAvailability.Derive(record, state, null);

			// The runner already ended: restart is the offline action, not cancel.
			Assert.That(commands.CanCancel, Is.False);
			Assert.That(commands.CanRetry, Is.False);
			Assert.That(commands.CancelReason, Does.Contain("no running transfer"));
		}

		[Test]
		public void LiveCompleted_WithPresentFile_CanOpenAndRemoveButNotRetry()
		{
			File.WriteAllBytes(destination, new byte[] { 1, 2, 3 });

			DownloadRecord record = Records.Completed(destination);

			ArtifactInspection inspection = Inspections.PartialWithoutCheckpoint(3);

			PresentationState state = PresentationStateDeriver.Derive(
				record, inspection, Snapshot(ETransferStatus.Completed));

			CommandAvailability commands = CommandAvailability.Derive(record, state, inspection);

			Assert.That(commands.CanOpenFile, Is.True);
			Assert.That(commands.CanOpenContainingFolder, Is.True);
			Assert.That(commands.CanRemoveFromHistory, Is.True);
			Assert.That(commands.CanRetry, Is.False);
			Assert.That(commands.RetryReason, Does.Contain("already completed"));
			Assert.That(commands.CanCancel, Is.False);
		}

		[Test]
		public void OfflineResumable_CanResumeRetryRemoveAndDelete()
		{
			DownloadRecord record = Records.Failed(destination);

			TransferCheckpoint checkpoint = Inspections.KnownSizeCheckpoint(
				destination, 4 * 1024 * 1024, 1024 * 1024, writtenChunks: 2);

			ArtifactInspection inspection = Inspections.Resumable(checkpoint, 4 * 1024 * 1024);

			File.WriteAllBytes(destination, new byte[4 * 1024 * 1024]);

			PresentationState state = PresentationStateDeriver.Derive(record, inspection, null);

			Assert.That(state.ResumeCapability, Is.EqualTo(EResumeCapability.PersistedResume));

			CommandAvailability commands = CommandAvailability.Derive(record, state, inspection);

			Assert.That(commands.CanResume, Is.True);
			Assert.That(commands.CanRetry, Is.True);
			Assert.That(commands.CanRemoveFromHistory, Is.True);
			Assert.That(commands.CanDeleteArtifacts, Is.True);
			Assert.That(commands.CanCancel, Is.False);
			Assert.That(commands.CancelReason, Does.Contain("no running transfer"));
		}

		[Test]
		public void OfflineFreshRestart_CanRetryButCannotResume()
		{
			DownloadRecord record = Records.Failed(destination);

			ArtifactInspection inspection = Inspections.PartialWithoutCheckpoint(1024);

			PresentationState state = PresentationStateDeriver.Derive(record, inspection, null);

			Assert.That(state.DisplayStatus, Is.EqualTo(EDisplayStatus.PartialNotResumable));

			CommandAvailability commands = CommandAvailability.Derive(record, state, inspection);

			Assert.That(commands.CanRetry, Is.True);
			Assert.That(commands.CanResume, Is.False);
			Assert.That(commands.ResumeReason, Does.Contain("partial file exists"));
		}

		[Test]
		public void OfflineFileMissing_CanRetryButCannotOpenTheFile()
		{
			DownloadRecord record = Records.Failed(destination);

			ArtifactInspection inspection = Inspections.NothingOnDisk();

			PresentationState state = PresentationStateDeriver.Derive(record, inspection, null);

			CommandAvailability commands = CommandAvailability.Derive(record, state, inspection);

			Assert.That(commands.CanRetry, Is.True);
			Assert.That(commands.CanResume, Is.False);
			Assert.That(commands.CanOpenFile, Is.False);
			Assert.That(commands.CanRemoveFromHistory, Is.True);
			Assert.That(commands.CanOpenContainingFolder, Is.True, "the parent folder still exists");
		}

		[Test]
		public void OfflineCompleted_WithMissingFile_CannotOpenButCanRemove()
		{
			DownloadRecord record = Records.Completed(destination);

			ArtifactInspection inspection = Inspections.NothingOnDisk();

			PresentationState state = PresentationStateDeriver.Derive(record, inspection, null);

			CommandAvailability commands = CommandAvailability.Derive(record, state, inspection);

			Assert.That(commands.CanOpenFile, Is.False);
			Assert.That(commands.OpenFileReason, Does.Contain("no longer present"));
			Assert.That(commands.CanRemoveFromHistory, Is.True);
			Assert.That(commands.CanRetry, Is.False);
		}

		[Test]
		public void OfflineCancelled_CanRetryRemoveAndDelete()
		{
			DownloadRecord record = Records.Cancelled(
				EArtifactDisposition.PartialKeptByCancel, destination);

			ArtifactInspection inspection = Inspections.PartialWithoutCheckpoint(1024);

			PresentationState state = PresentationStateDeriver.Derive(record, inspection, null);

			CommandAvailability commands = CommandAvailability.Derive(record, state, inspection);

			Assert.That(commands.CanRetry, Is.True);
			Assert.That(commands.CanRemoveFromHistory, Is.True);
			Assert.That(commands.CanDeleteArtifacts, Is.True);
		}

		[Test]
		public void InterruptedUnreconciled_CanRetryButCannotResume()
		{
			DownloadRecord record = Records.Interrupted(destination);

			PresentationState state = PresentationStateDeriver.Derive(record, null, null);

			Assert.That(state.DisplayStatus, Is.EqualTo(EDisplayStatus.Interrupted));

			CommandAvailability commands = CommandAvailability.Derive(record, state, null);

			Assert.That(commands.CanRetry, Is.True, "an interrupted item is restartable");
			Assert.That(commands.CanResume, Is.False);
			Assert.That(commands.ResumeReason, Does.Contain("Not reconciled"));
		}

		[Test]
		public void StaleLiveLifecycleWithoutRunner_IsNotRetryableUntilReconciled()
		{
			// Phase 2 rewrites these lifecycles to Interrupted at startup; until then the
			// availability layer refuses restart so a stale live record cannot be double-run.
			// Nothing occupies the destination, so history removal is still legal and, like
			// every inactive-only action, preserves the files and checkpoint.
			DownloadRecord record = Records.Downloading(destination);

			PresentationState state = PresentationStateDeriver.Derive(record, null, null);

			CommandAvailability commands = CommandAvailability.Derive(record, state, null);

			Assert.That(commands.CanRetry, Is.False);
			Assert.That(commands.RetryReason, Does.Contain("Pause or cancel it first"));
			Assert.That(commands.CanRemoveFromHistory, Is.True);
			Assert.That(commands.CanResume, Is.False);
		}

		[Test]
		public void StreamNotResumable_CanRetryButCannotResume()
		{
			DownloadRecord record = Records.Stream(destination);

			ArtifactInspection inspection = Inspections.StreamArtifact(1024);

			PresentationState state = PresentationStateDeriver.Derive(record, inspection, null);

			CommandAvailability commands = CommandAvailability.Derive(record, state, inspection);

			Assert.That(commands.CanRetry, Is.True);
			Assert.That(commands.CanResume, Is.False);
			Assert.That(commands.ResumeReason, Does.Contain("Stream transfers"));
		}

		[Test]
		public void CopyUrl_IsAvailableForEverySourcedItem()
		{
			DownloadRecord record = Records.Downloading(destination);

			PresentationState state = PresentationStateDeriver.Derive(record, null, null);

			Assert.That(CommandAvailability.Derive(record, state, null).CanCopyUrl, Is.True);

			record.SourceUrl = string.Empty;

			state = PresentationStateDeriver.Derive(record, null, null);

			Assert.That(CommandAvailability.Derive(record, state, null).CanCopyUrl, Is.False);
		}

		[Test]
		public void OpenContainingFolder_RequiresAnExistingParentDirectory()
		{
			DownloadRecord record = Records.Completed(
				Path.Combine(scratch.Root, "gone-folder", "payload.bin"));

			ArtifactInspection inspection = Inspections.NothingOnDisk();

			PresentationState state = PresentationStateDeriver.Derive(record, inspection, null);

			CommandAvailability commands = CommandAvailability.Derive(record, state, inspection);

			Assert.That(commands.CanOpenContainingFolder, Is.False);
			Assert.That(commands.OpenFolderReason, Does.Contain("no longer exists"));
		}

		[Test]
		public void EveryUnavailableCommandCarriesAReason()
		{
			DownloadRecord record = Records.Downloading(destination);

			PresentationState state = PresentationStateDeriver.Derive(
				record, Inspections.PartialWithoutCheckpoint(1024), Snapshot(ETransferStatus.Downloading));

			CommandAvailability commands = CommandAvailability.Derive(record, state, null);

			void Require(string name, bool available, string? reason)
			{
				if (!available)
					Assert.That(reason, Is.Not.Null.And.Not.Empty, name + " has no refusal reason");
			}

			Require(nameof(commands.CanPause), commands.CanPause, commands.PauseReason);
			Require(nameof(commands.CanResume), commands.CanResume, commands.ResumeReason);
			Require(nameof(commands.CanRetry), commands.CanRetry, commands.RetryReason);
			Require(nameof(commands.CanCancel), commands.CanCancel, commands.CancelReason);
			Require(nameof(commands.CanRemoveFromHistory), commands.CanRemoveFromHistory, commands.RemoveReason);
			Require(nameof(commands.CanDeleteArtifacts), commands.CanDeleteArtifacts, commands.DeleteReason);
			Require(nameof(commands.CanOpenFile), commands.CanOpenFile, commands.OpenFileReason);
			Require(nameof(commands.CanOpenContainingFolder), commands.CanOpenContainingFolder, commands.OpenFolderReason);
		}

		private TransferSnapshot Snapshot(ETransferStatus status)
		{
			return new TransferSnapshot(
				jobId: "job-1",
				url: "https://example.test/payload.bin",
				destinationPath: destination,
				status: status,
				mode: EAcquisitionMode.KnownSize,
				totalBytes: 4 * 1024 * 1024,
				bytesDownloaded: 1024,
				progress: 0.25f,
				bytesPerSecond: 0,
				chunksTotal: 4,
				chunksWritten: 1,
				chunkMap: new[] { EChunkState.Written, EChunkState.Pending, EChunkState.Pending, EChunkState.Pending },
				resumable: false,
				error: null);
		}
	}
}
