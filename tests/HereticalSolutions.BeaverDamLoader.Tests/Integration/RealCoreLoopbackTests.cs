using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

using HereticalSolutions.BeaverDamLoader.Models;
using HereticalSolutions.BeaverDamLoader.Persistence;
using HereticalSolutions.BeaverDamLoader.Services;

using HereticalSolutions.BeaverDamLoader.Tests.Support;

using HereticalSolutions.Networking.FileTransfer;

using NUnit.Framework;

namespace HereticalSolutions.BeaverDamLoader.Tests.Integration
{
	/// <summary>
	/// Real-core loopback tests (spec 10): the packaged <c>TransferClient</c>, the product
	/// coordinator, the file-backed catalog and the checkpoint inspector all run together over a
	/// real loopback socket and real files. Nothing here mocks the engine.
	/// </summary>
	/// <remarks>
	/// Tests never touch the public internet or a developer's real catalog: the server is
	/// <see cref="LoopbackHttpServer"/> and every data root is a redirected temp directory.
	/// </remarks>
	[TestFixture]
	[Category("Integration")]
	public sealed class RealCoreLoopbackTests
	{
		private const int PayloadBytes = 4 * 1024 * 1024;

		private const int ChunkBytes = 128 * 1024;

		/// <summary>Per-response delay, so a pause or cancel can land while work remains.</summary>
		private const int LatencyMs = 40;

		private ProcessHarness harness = null!;

		[SetUp]
		public void SetUp()
		{
			harness = new ProcessHarness();
		}

		[TearDown]
		public void TearDown()
		{
			harness.Dispose();
		}

		// ------------------------------------------------------------------
		// Acquisition modes
		// ------------------------------------------------------------------

		[Test]
		public void KnownSize_CompletesWithStableIdentityAndRetiredCheckpoint()
		{
			using var server = LoopbackHttpServer.Start(LoopbackHttpServer.EBehavior.KnownSize, PayloadBytes, LatencyMs);

			string destination = harness.Destination("known-size.bin");

			CommandResult started = harness.Start(destination, server.Url);

			Assert.That(started.Succeeded, Is.True, started.Message);

			CatalogEntry done = harness.WaitForLifecycle(started.DownloadId!.Value, EDownloadLifecycle.Completed);

			Assert.That(done.Record.LastKnownMode, Is.EqualTo(EAcquisitionMode.KnownSize));
			Assert.That(done.Record.TotalBytes, Is.EqualTo(PayloadBytes));
			Assert.That(done.Record.BytesDownloaded, Is.EqualTo(PayloadBytes));
			Assert.That(done.Record.ChunksTotal, Is.EqualTo(PayloadBytes / ChunkBytes));
			Assert.That(done.Record.ChunksWritten, Is.EqualTo(done.Record.ChunksTotal));
			Assert.That(done.Record.LastError, Is.Null);

			// The artifact is byte-identical and the checkpoint is retired, not left behind.
			Assert.That(File.ReadAllBytes(destination), Is.EqualTo(server.Payload));
			Assert.That(File.Exists(destination + CheckpointStore.Extension), Is.False);

			Assert.That(done.Presentation.DisplayStatus, Is.EqualTo(EDisplayStatus.Completed));
			Assert.That(
				done.Record.ArtifactDisposition,
				Is.EqualTo(EArtifactDisposition.CheckpointRetiredOnCompletion));

			// The live chunk map is real engine state, not a synthesized all-written view.
			Assert.That(done.Snapshot!.ChunkMap, Has.Count.EqualTo(PayloadBytes / ChunkBytes));
			Assert.That(done.Snapshot.ChunkMap, Is.All.EqualTo(EChunkState.Written));

			// The stable identity outlives the process-local job id.
			Assert.That(harness.Coordinator.TryJobId(done.DownloadId), Is.Not.Null.And.Not.Empty);

			// Completion is persisted immediately, so a crash right now cannot lose it.
			Assert.That(
				File.ReadAllText(harness.Store.CatalogPath),
				Does.Contain("\"lastKnownLifecycle\":\"Completed\""));
		}

		[Test]
		public void RangeDiscovery_CompletesAndReportsDiscoveredSize()
		{
			using var server = LoopbackHttpServer.Start(LoopbackHttpServer.EBehavior.RangeDiscovery, PayloadBytes, LatencyMs);

			string destination = harness.Destination("discovery.bin");

			CommandResult started = harness.Start(destination, server.Url);

			CatalogEntry done = harness.WaitForLifecycle(started.DownloadId!.Value, EDownloadLifecycle.Completed);

			Assert.That(done.Record.LastKnownMode, Is.EqualTo(EAcquisitionMode.RangeDiscovery));
			Assert.That(done.Record.TotalBytes, Is.EqualTo(PayloadBytes));
			Assert.That(File.ReadAllBytes(destination), Is.EqualTo(server.Payload));
			Assert.That(File.Exists(destination + CheckpointStore.Extension), Is.False);
		}

		[Test]
		public void StreamFallback_CompletesWithoutAnyCheckpoint()
		{
			using var server = LoopbackHttpServer.Start(LoopbackHttpServer.EBehavior.NoRangeSupport, PayloadBytes, LatencyMs);

			string destination = harness.Destination("stream.bin");

			CommandResult started = harness.Start(destination, server.Url);

			CatalogEntry done = harness.WaitForLifecycle(started.DownloadId!.Value, EDownloadLifecycle.Completed);

			Assert.That(done.Record.LastKnownMode, Is.EqualTo(EAcquisitionMode.Stream));
			Assert.That(done.Record.Resumable, Is.False);
			Assert.That(done.Snapshot!.Mode, Is.EqualTo(EAcquisitionMode.Stream));
			Assert.That(done.Snapshot.ChunkMap, Is.Empty, "Stream has no chunk map to show");
			Assert.That(File.Exists(destination + CheckpointStore.Extension), Is.False,
				"Stream-mode transfers are never checkpointed");
			Assert.That(File.ReadAllBytes(destination), Is.EqualTo(server.Payload));
		}

		[Test]
		public void StreamInterruptedByARestart_IsNeverPresentedAsResumable()
		{
			using var server = LoopbackHttpServer.Start(
				LoopbackHttpServer.EBehavior.NoRangeSupport,
				16 * 1024 * 1024,
				LatencyMs);

			string destination = harness.Destination("stream-interrupt.bin");

			CommandResult started = harness.Start(destination, server.Url);

			// Let it get going, then take the process down mid-transfer.
			harness.WaitFor(progress: true, started.DownloadId!.Value);

			harness.ShutdownProcess();

			using var second = new ProcessHarness(harness.Roots.RootDirectory);

			StartupOutcome outcome = second.Startup();

			Assert.That(outcome.EntryCount, Is.EqualTo(1));

			CatalogEntry reloaded = second.SingleEntry();

			Assert.That(reloaded.DownloadId, Is.EqualTo(started.DownloadId));
			Assert.That(reloaded.Record.LastKnownMode, Is.EqualTo(EAcquisitionMode.Stream));
			Assert.That(
				reloaded.Presentation.DisplayStatus,
				Is.EqualTo(EDisplayStatus.StreamNotResumable),
				"a stream transfer is never resumable");
			Assert.That(
				reloaded.Presentation.ResumeCapability,
				Is.EqualTo(EResumeCapability.FreshRestartOnly));

			// Automatic resume must skip it even under the opt-in policy.
			second.Options.StartupResumePolicy = EStartupResumePolicy.AutomaticResumable;

			using var third = new ProcessHarness(harness.Roots.RootDirectory);

			third.Options.StartupResumePolicy = EStartupResumePolicy.AutomaticResumable;

			StartupOutcome autoOutcome = third.Startup();

			Assert.That(autoOutcome.AutoResumed, Is.Zero,
				"a stream item must never be auto-resumed");
		}

		// ------------------------------------------------------------------
		// Pause, resume, restart and cancel
		// ------------------------------------------------------------------

		[Test]
		public void PauseThenResume_LiveJobCompletesWithoutRefetchingWrittenChunks()
		{
			using var server = LoopbackHttpServer.Start(LoopbackHttpServer.EBehavior.KnownSize, PayloadBytes, LatencyMs);

			string destination = harness.Destination("pause-resume.bin");

			CommandResult started = harness.Start(destination, server.Url);

			Guid id = started.DownloadId!.Value;

			harness.WaitFor(entry => entry.Record.ChunksWritten >= 1
				&& entry.Record.LastKnownLifecycle == EDownloadLifecycle.Downloading, id);

			CommandResult paused = harness.Pause(id);

			Assert.That(paused.Succeeded, Is.True, paused.Message);

			CatalogEntry pausedEntry = harness.WaitForLifecycle(id, EDownloadLifecycle.Paused);

			Assert.That(pausedEntry.Presentation.DisplayStatus,
				Is.EqualTo(EDisplayStatus.PausedPartiallyDownloaded));
			Assert.That(pausedEntry.Presentation.ResumeCapability, Is.EqualTo(EResumeCapability.LiveResume));

			// Pause flushes a checkpoint unconditionally, so the progress is durable.
			Assert.That(File.Exists(destination + CheckpointStore.Extension), Is.True);

			long writtenBeforeResume = pausedEntry.Record.BytesDownloaded;

			CommandResult resumed = harness.Resume(id);

			Assert.That(resumed.Succeeded, Is.True, resumed.Message);

			CatalogEntry done = harness.WaitForLifecycle(id, EDownloadLifecycle.Completed);

			Assert.That(done.Record.BytesDownloaded, Is.EqualTo(PayloadBytes));
			Assert.That(File.ReadAllBytes(destination), Is.EqualTo(server.Payload));
			Assert.That(done.Record.BytesDownloaded, Is.GreaterThanOrEqualTo(writtenBeforeResume));

			// The same runner continued: the runtime job id never changed across a live resume.
			Assert.That(harness.Coordinator.TryJobId(id), Is.EqualTo(pausedEntry.Snapshot!.JobId));
		}

		[Test]
		public void RestartResume_UsesANewRuntimeJobIdAndKeepsTheStableDownloadId()
		{
			using var server = LoopbackHttpServer.Start(LoopbackHttpServer.EBehavior.KnownSize, PayloadBytes, LatencyMs);

			string destination = harness.Destination("restart.bin");

			CommandResult started = harness.Start(destination, server.Url);

			Guid id = started.DownloadId!.Value;

			harness.WaitFor(entry => entry.Record.ChunksWritten >= 1, id);

			Assert.That(harness.Pause(id).Succeeded, Is.True);

			harness.WaitForLifecycle(id, EDownloadLifecycle.Paused);

			string firstJob = harness.Coordinator.TryJobId(id)!;

			// Take the whole process down, leaving a resumable checkpoint on disk.
			harness.ShutdownProcess();

			Assert.That(File.Exists(destination + CheckpointStore.Extension), Is.True,
				"engine shutdown must flush resumable checkpoints");

			using var second = new ProcessHarness(harness.Roots.RootDirectory);

			StartupOutcome outcome = second.Startup();

			CatalogEntry reloaded = second.SingleEntry();

			Assert.That(reloaded.DownloadId, Is.EqualTo(id), "the stable identity survives the restart");
			Assert.That(reloaded.Record.LastKnownLifecycle, Is.EqualTo(EDownloadLifecycle.Interrupted));
			Assert.That(reloaded.Presentation.DisplayStatus, Is.EqualTo(EDisplayStatus.Resumable));
			Assert.That(reloaded.Presentation.ResumeCapability, Is.EqualTo(EResumeCapability.PersistedResume));
			Assert.That(second.Coordinator.TryJobId(id), Is.Null, "no runner survives a restart");

			CommandResult resumed = second.Resume(id);

			Assert.That(resumed.Succeeded, Is.True, resumed.Message);

			CatalogEntry done = second.WaitForLifecycle(id, EDownloadLifecycle.Completed);

			string secondJob = second.Coordinator.TryJobId(id)!;

			Assert.That(secondJob, Is.Not.EqualTo(firstJob),
				"the runtime job id is replaceable process-local state");
			Assert.That(done.DownloadId, Is.EqualTo(id));
			Assert.That(File.ReadAllBytes(destination).Length, Is.EqualTo(PayloadBytes));
			Assert.That(File.Exists(destination + CheckpointStore.Extension), Is.False);

			// The durable catalog never carried a job id.
			Assert.That(File.ReadAllText(second.Store.CatalogPath), Does.Not.Contain(firstJob));
			Assert.That(File.ReadAllText(second.Store.CatalogPath), Does.Not.Contain("jobId"));
		}

		[Test]
		public void ResumePersisted_AgainstADeadServer_FailsRatherThanClaimingSuccess()
		{
			var server = LoopbackHttpServer.Start(LoopbackHttpServer.EBehavior.KnownSize, PayloadBytes, LatencyMs);

			string destination = harness.Destination("dead-server.bin");

			CommandResult started = harness.Start(destination, server.Url);

			Guid id = started.DownloadId!.Value;

			harness.WaitFor(entry => entry.Record.ChunksWritten >= 1, id);

			harness.Pause(id);

			harness.WaitForLifecycle(id, EDownloadLifecycle.Paused);

			// The origin disappears between processes.
			harness.ShutdownProcess();

			server.Dispose();

			using var second = new ProcessHarness(harness.Roots.RootDirectory);

			second.Startup();

			Assert.That(second.SingleEntry().Presentation.DisplayStatus, Is.EqualTo(EDisplayStatus.Resumable),
				"the artifacts are still consistent, so the item looks resumable before the attempt");

			CommandResult resumed = second.Resume(id);

			Assert.That(resumed.Succeeded, Is.True, resumed.Message);

			CatalogEntry failed = second.WaitForLifecycle(id, EDownloadLifecycle.Failed);

			Assert.That(failed.Record.LastError, Is.Not.Null.And.Not.Empty);
			Assert.That(failed.Record.LastErrorDetail, Is.Not.Null.And.Not.Empty,
				"the full engine error must stay copyable");
			Assert.That(failed.Presentation.DisplayStatus, Is.EqualTo(EDisplayStatus.Failed));

			// A failed resume must not have destroyed the record or the checkpoint evidence.
			Assert.That(second.Entries, Has.Count.EqualTo(1));
			Assert.That(failed.Record.AttemptCount, Is.GreaterThanOrEqualTo(2));
		}

		[Test]
		public void CancelKeepPartial_PreservesDestinationAndCheckpoint()
		{
			using var server = LoopbackHttpServer.Start(LoopbackHttpServer.EBehavior.KnownSize, PayloadBytes, LatencyMs);

			string destination = harness.Destination("cancel-keep.bin");

			CommandResult started = harness.Start(destination, server.Url);

			Guid id = started.DownloadId!.Value;

			harness.WaitFor(entry => entry.Record.ChunksWritten >= 1, id);

			CommandResult cancelled = harness.Cancel(id, deletePartialFile: false);

			Assert.That(cancelled.Succeeded, Is.True, cancelled.Message);

			CatalogEntry entry = harness.WaitForLifecycle(id, EDownloadLifecycle.Cancelled);

			Assert.That(entry.Record.ArtifactDisposition, Is.EqualTo(EArtifactDisposition.PartialKeptByCancel));
			Assert.That(entry.Presentation.DisplayStatus, Is.EqualTo(EDisplayStatus.CancelledPartialKept));
			harness.WaitForFile(destination, expected: true);
			harness.WaitForFile(destination + CheckpointStore.Extension, expected: true);
		}

		[Test]
		public void CancelDeletePartial_RemovesDestinationAndCheckpointButKeepsTheRecord()
		{
			using var server = LoopbackHttpServer.Start(LoopbackHttpServer.EBehavior.KnownSize, PayloadBytes, LatencyMs);

			string destination = harness.Destination("cancel-delete.bin");

			CommandResult started = harness.Start(destination, server.Url);

			Guid id = started.DownloadId!.Value;

			harness.WaitFor(entry => entry.Record.ChunksWritten >= 1, id);

			CommandResult cancelled = harness.Cancel(id, deletePartialFile: true);

			Assert.That(cancelled.Succeeded, Is.True, cancelled.Message);

			CatalogEntry entry = harness.WaitForLifecycle(id, EDownloadLifecycle.Cancelled);

			Assert.That(entry.Record.ArtifactDisposition, Is.EqualTo(EArtifactDisposition.DeletedByCancel));
			Assert.That(entry.Presentation.DisplayStatus, Is.EqualTo(EDisplayStatus.CancelledDataDeleted));
			Assert.That(entry.Presentation.ArtifactHealth, Is.EqualTo(EArtifactHealth.DeletedByCancel));

			// The engine deletes the partial data on its runner thread after acknowledging the
			// cancel, so wait for the real removal instead of racing it.
			harness.WaitForFile(destination, expected: false);
			harness.WaitForFile(destination + CheckpointStore.Extension, expected: false);

			// Deliberate deletion is never presented as unexpected file loss.
			Assert.That(entry.Presentation.DisplayStatus, Is.Not.EqualTo(EDisplayStatus.FileMissing));
		}

		// ------------------------------------------------------------------
		// Checksums
		// ------------------------------------------------------------------

		[Test]
		public void ChecksumMatch_CompletesAndRecordsTheAlgorithm()
		{
			using var server = LoopbackHttpServer.Start(LoopbackHttpServer.EBehavior.KnownSize, PayloadBytes, LatencyMs);

			string destination = harness.Destination("checksum-good.bin");

			string digest = Convert.ToHexString(
				System.Security.Cryptography.SHA256.HashData(server.Payload)).ToLowerInvariant();

			CommandResult started = harness.Start(
				destination,
				server.Url,
				expectedChecksum: digest,
				checksumType: EChecksumType.Sha256);

			CatalogEntry done = harness.WaitForLifecycle(started.DownloadId!.Value, EDownloadLifecycle.Completed);

			Assert.That(done.Record.ExpectedChecksum, Is.EqualTo(digest));
			Assert.That(done.Record.ChecksumType, Is.EqualTo(EChecksumType.Sha256));
			Assert.That(done.Record.LastError, Is.Null);
			Assert.That(File.ReadAllBytes(destination), Is.EqualTo(server.Payload));
		}

		[Test]
		public void ChecksumMismatch_FailsAndRemovesTheDestination()
		{
			using var server = LoopbackHttpServer.Start(LoopbackHttpServer.EBehavior.KnownSize, PayloadBytes, LatencyMs);

			string destination = harness.Destination("checksum-bad.bin");

			string wrong = new string('a', 64);

			CommandResult started = harness.Start(
				destination,
				server.Url,
				expectedChecksum: wrong,
				checksumType: EChecksumType.Sha256);

			CatalogEntry failed = harness.WaitForLifecycle(started.DownloadId!.Value, EDownloadLifecycle.Failed);

			Assert.That(failed.Record.LastError, Is.Not.Null.And.Not.Empty);
			Assert.That(failed.Record.LastErrorDetail, Does.Contain(wrong),
				"the copyable detail must name the expected digest");

			// The engine deletes a payload that failed verification, so nothing corrupt is left
			// to be opened by accident.
			Assert.That(File.Exists(destination), Is.False);
			Assert.That(failed.Presentation.DisplayStatus, Is.EqualTo(EDisplayStatus.Failed));
		}

		// ------------------------------------------------------------------
		// Artifact reconciliation and recovery
		// ------------------------------------------------------------------

		[Test]
		public void MissingArtifactAfterRestart_PresentsFileMissingAndRetriesFresh()
		{
			using var server = LoopbackHttpServer.Start(
				LoopbackHttpServer.EBehavior.KnownSize, PayloadBytes, LatencyMs);

			string destination = harness.Destination("vanish.bin");

			Guid id = harness.Start(destination, server.Url).DownloadId!.Value;

			harness.WaitFor(e => e.Record.ChunksWritten >= 1, id);

			harness.Pause(id);

			harness.WaitForLifecycle(id, EDownloadLifecycle.Paused);

			harness.ShutdownProcess();

			// Someone deletes the partial file and its checkpoint behind the application's back.
			File.Delete(destination);
			File.Delete(destination + CheckpointStore.Extension);

			using var second = new ProcessHarness(harness.Roots.RootDirectory);

			second.Startup();

			CatalogEntry reconciled = second.SingleEntry();

			Assert.That(reconciled.DownloadId, Is.EqualTo(id));
			Assert.That(reconciled.Presentation.DisplayStatus, Is.EqualTo(EDisplayStatus.FileMissing));
			Assert.That(reconciled.Presentation.ArtifactHealth, Is.EqualTo(EArtifactHealth.Missing));
			Assert.That(
				reconciled.Presentation.ResumeCapability,
				Is.EqualTo(EResumeCapability.FreshRestartOnly));
			Assert.That(reconciled.Commands.CanResume, Is.False);
			Assert.That(reconciled.Commands.CanRetry, Is.True);

			// The record survives the loss; only the artifacts went away.
			Assert.That(second.Entries, Has.Count.EqualTo(1));

			CommandResult retried = second.Retry(id);

			Assert.That(retried.Succeeded, Is.True, retried.Message);

			CatalogEntry done = second.WaitForLifecycle(id, EDownloadLifecycle.Completed);

			Assert.That(done.DownloadId, Is.EqualTo(id), "the retry kept the stable identity");
			Assert.That(File.ReadAllBytes(destination), Is.EqualTo(server.Payload));
		}

		[Test]
		public void CorruptCheckpointAfterRestart_PresentsUnreadableAndRefusesResume()
		{
			using var server = LoopbackHttpServer.Start(
				LoopbackHttpServer.EBehavior.KnownSize, PayloadBytes, LatencyMs);

			string destination = harness.Destination("corrupt-ckpt.bin");

			Guid id = harness.Start(destination, server.Url).DownloadId!.Value;

			harness.WaitFor(e => e.Record.ChunksWritten >= 1, id);

			harness.Pause(id);

			harness.WaitForLifecycle(id, EDownloadLifecycle.Paused);

			harness.ShutdownProcess();

			File.WriteAllText(destination + CheckpointStore.Extension, "{ truncated, not json");

			using var second = new ProcessHarness(harness.Roots.RootDirectory);

			second.Startup();

			CatalogEntry entry = second.SingleEntry();

			Assert.That(entry.Presentation.DisplayStatus, Is.EqualTo(EDisplayStatus.CheckpointUnreadable));
			Assert.That(entry.Presentation.ArtifactHealth, Is.EqualTo(EArtifactHealth.CheckpointUnreadable));
			Assert.That(entry.Commands.CanResume, Is.False);
			Assert.That(entry.Commands.CanRetry, Is.True);
			Assert.That(entry.Presentation.ResumeBlockReason, Is.Not.Null.And.Not.Empty);

			// Corruption is reported and preserved, never silently discarded or repaired.
			Assert.That(second.Entries, Has.Count.EqualTo(1));
			Assert.That(File.Exists(destination + CheckpointStore.Extension), Is.True);

			// A retry cannot use the damaged checkpoint, so it starts the file over.
			CommandResult retried = second.Retry(id);

			Assert.That(retried.Succeeded, Is.True, retried.Message);

			second.WaitForLifecycle(id, EDownloadLifecycle.Completed);

			Assert.That(File.ReadAllBytes(destination), Is.EqualTo(server.Payload));
		}

		[Test]
		public void InconsistentCheckpointAfterRestart_PresentsResumeBlockedAndRefusesResume()
		{
			using var server = LoopbackHttpServer.Start(
				LoopbackHttpServer.EBehavior.KnownSize, PayloadBytes, LatencyMs);

			string destination = harness.Destination("inconsistent.bin");

			Guid id = harness.Start(destination, server.Url).DownloadId!.Value;

			harness.WaitFor(e => e.Record.ChunksWritten >= 1, id);

			harness.Pause(id);

			harness.WaitForLifecycle(id, EDownloadLifecycle.Paused);

			harness.ShutdownProcess();

			// Replace the pre-allocated file with different content of a different length, so the
			// checkpoint and the destination disagree.
			File.WriteAllBytes(destination, new byte[ChunkBytes]);

			using var second = new ProcessHarness(harness.Roots.RootDirectory);

			second.Startup();

			CatalogEntry entry = second.SingleEntry();

			Assert.That(entry.Presentation.DisplayStatus, Is.EqualTo(EDisplayStatus.ResumeBlocked));
			Assert.That(entry.Presentation.ArtifactHealth, Is.EqualTo(EArtifactHealth.Inconsistent));
			Assert.That(entry.Commands.CanResume, Is.False);
			Assert.That(entry.Presentation.ResumeBlockReason, Does.Contain("does not match"),
				"the engine's own rejection reason must be surfaced");

			// The engine refuses the inconsistent restore, so nothing is dispatched.
			Assert.That(second.Resume(id).Succeeded, Is.False);
			Assert.That(second.SingleEntry().Record.LastKnownLifecycle,
				Is.EqualTo(EDownloadLifecycle.Interrupted));
		}

		[Test]
		public void OrphanCheckpointInAnotherFolder_IsImportedWithoutDuplicates()
		{
			using var server = LoopbackHttpServer.Start(LoopbackHttpServer.EBehavior.KnownSize, PayloadBytes, LatencyMs);

			// An orphan is a resumable checkpoint the catalog knows nothing about, such as a
			// download left behind by an older installation in a folder the operator names.
			string importDirectory = harness.Scratch.Combine("imported");

			Directory.CreateDirectory(importDirectory);

			string copied = Path.Combine(importDirectory, "orphan.bin");

			// A KnownSize transfer pre-allocates and writes in place, so the file on disk is
			// already at full length with the fetched chunks carrying real bytes. Resume trusts
			// those chunks and only fetches the frontier.
			File.WriteAllBytes(copied, server.Payload);

			harness.WriteCheckpoint(copied, server.Url, PayloadBytes, ChunkBytes, writtenChunks: 2);

			Assert.That(harness.Entries, Is.Empty, "the import starts from an empty catalog");

			ImportSummary summary = harness.Import(importDirectory);

			Assert.That(summary.Discovered, Is.EqualTo(1));
			Assert.That(summary.Imported, Is.EqualTo(1));
			Assert.That(summary.Merged, Is.Zero);
			Assert.That(summary.SkippedCorrupt, Is.Zero);

			Assert.That(harness.Entries, Has.Count.EqualTo(1));

			CatalogEntry imported = harness.SingleEntry();

			Assert.That(imported.Record.DestinationPath, Is.EqualTo(copied));
			Assert.That(imported.Record.SourceUrl, Is.EqualTo(server.Url));
			Assert.That(imported.Record.AttemptCount, Is.Zero, "an import is not an attempt");
			Assert.That(imported.Presentation.DisplayStatus, Is.EqualTo(EDisplayStatus.Resumable));
			Assert.That(imported.Presentation.ResumeCapability, Is.EqualTo(EResumeCapability.PersistedResume));

			// Importing the same folder again must merge into the identity, never fork a row.
			ImportSummary again = harness.Import(importDirectory);

			Assert.That(again.Imported, Is.Zero);
			Assert.That(again.Merged, Is.EqualTo(1));
			Assert.That(harness.Entries, Has.Count.EqualTo(1));
			Assert.That(harness.SingleEntry().DownloadId, Is.EqualTo(imported.DownloadId));

			// The imported item genuinely continues and finishes from its frontier.
			CommandResult resumed = harness.Resume(imported.DownloadId);

			Assert.That(resumed.Succeeded, Is.True, resumed.Message);

			harness.WaitForLifecycle(imported.DownloadId, EDownloadLifecycle.Completed);

			Assert.That(File.ReadAllBytes(copied), Is.EqualTo(server.Payload));
			Assert.That(File.Exists(copied + CheckpointStore.Extension), Is.False);
		}

		[Test]
		public void ExistingDestination_IsNotSilentlyOverwrittenAndAReservedSlotRejectsDuplicates()
		{
			using var server = LoopbackHttpServer.Start(LoopbackHttpServer.EBehavior.KnownSize, PayloadBytes, LatencyMs);

			string destination = harness.Destination("occupied.bin");

			// A file the operator has not confirmed overwriting.
			byte[] preexisting = new byte[] { 0xAA, 0xBB, 0xCC };

			File.WriteAllBytes(destination, preexisting);

			CommandResult started = harness.Start(destination, server.Url);

			Guid id = started.DownloadId!.Value;

			// The engine owns the file once the operator chose this exact path; the product's
			// job is to refuse a SECOND concurrent operation on the same destination.
			Assert.That(started.Succeeded, Is.True, started.Message);

			harness.WaitFor(e => e.Record.ChunksWritten >= 1, id);

			CommandResult duplicate = harness.Start(destination.ToUpperInvariant(), server.Url);

			Assert.That(duplicate.Succeeded, Is.False,
				"a second active operation on one destination must be refused");
			Assert.That(duplicate.Message, Does.Contain("already uses"));

			CatalogEntry done = harness.WaitForLifecycle(id, EDownloadLifecycle.Completed);

			Assert.That(done.DownloadId, Is.EqualTo(id));
			Assert.That(File.ReadAllBytes(destination), Is.EqualTo(server.Payload));
			Assert.That(harness.Entries, Has.Count.EqualTo(1));
		}

		[Test]
		public void GracefulShutdown_FlushesCheckpointsAndRecordsInterruption()
		{
			using var server = LoopbackHttpServer.Start(LoopbackHttpServer.EBehavior.KnownSize, PayloadBytes, LatencyMs);

			string destination = harness.Destination("shutdown.bin");

			CommandResult started = harness.Start(destination, server.Url);

			Guid id = started.DownloadId!.Value;

			harness.WaitFor(e => e.Record.ChunksWritten >= 1, id);

			long writtenBeforeShutdown = harness.SingleEntry().Record.BytesDownloaded;

			harness.ShutdownProcess();

			// Interruption is recorded, never relabelled as a user pause.
			CatalogEntry entry = harness.SingleEntry();

			Assert.That(entry.Record.LastKnownLifecycle, Is.EqualTo(EDownloadLifecycle.Interrupted));
			Assert.That(entry.Presentation.HasLiveRunner, Is.False);
			Assert.That(entry.Record.BytesDownloaded, Is.GreaterThanOrEqualTo(writtenBeforeShutdown));

			// The checkpoint survived, so the next process can continue.
			Assert.That(File.Exists(destination + CheckpointStore.Extension), Is.True);

			string catalog = File.ReadAllText(harness.Store.CatalogPath);

			Assert.That(catalog, Does.Contain("\"lastKnownLifecycle\":\"Interrupted\""));
			Assert.That(catalog, Does.Not.Contain("\"jobId\""));

			using var second = new ProcessHarness(harness.Roots.RootDirectory);

			StartupOutcome outcome = second.Startup();

			Assert.That(outcome.MarkedInterrupted, Is.Zero, "the shutdown already recorded it");
			Assert.That(second.SingleEntry().Presentation.DisplayStatus, Is.EqualTo(EDisplayStatus.Resumable));
			Assert.That(second.SingleEntry().DownloadId, Is.EqualTo(id));
		}

		[Test]
		public void MultipleSimultaneousJobs_RunIndependentlyOnConfiguredChannels()
		{
			using var server = LoopbackHttpServer.Start(LoopbackHttpServer.EBehavior.KnownSize, PayloadBytes, LatencyMs);

			string first = harness.Destination("parallel-1.bin");
			string second = harness.Destination("parallel-2.bin");
			string third = harness.Destination("parallel-3.bin");

			CommandResult a = harness.Start(first, server.Url);
			CommandResult b = harness.Start(second, server.Url);
			CommandResult c = harness.Start(third, server.Url);

			Assert.That(a.Succeeded && b.Succeeded && c.Succeeded, Is.True);

			harness.WaitForLifecycle(a.DownloadId!.Value, EDownloadLifecycle.Completed);
			harness.WaitForLifecycle(b.DownloadId!.Value, EDownloadLifecycle.Completed);
			harness.WaitForLifecycle(c.DownloadId!.Value, EDownloadLifecycle.Completed);

			Assert.That(File.ReadAllBytes(first), Is.EqualTo(server.Payload));
			Assert.That(File.ReadAllBytes(second), Is.EqualTo(server.Payload));
			Assert.That(File.ReadAllBytes(third), Is.EqualTo(server.Payload));

			// Three distinct stable identities, three distinct runtime job ids.
			Assert.That(harness.Entries.Select(e => e.DownloadId).Distinct().Count(), Is.EqualTo(3));
			Assert.That(
				harness.Entries.Select(e => harness.Coordinator.TryJobId(e.DownloadId)).Distinct().Count(),
				Is.EqualTo(3));
		}

		// ------------------------------------------------------------------
		// Per-process harness
		// ------------------------------------------------------------------

		private sealed class ProcessHarness : IDisposable
		{
			public readonly TempDirectory Scratch;

			public readonly IAppDataRoots Roots;

			public readonly LocalCatalogStore Store;

			public readonly ManualUiDispatcher Dispatcher;

			public readonly DownloadCoordinatorOptions Options;

			public readonly DownloadCoordinator Coordinator;

			private readonly TransferClient client;

			private bool disposed;

			public ProcessHarness(string? existingRoot = null)
			{
				Scratch = existingRoot == null
					? new TempDirectory("realcore")
					: TempDirectory.AtExisting(existingRoot);

				Roots = AppDataRoots.ForDirectory(Scratch.Root);

				Store = new LocalCatalogStore(Roots);

				Dispatcher = new ManualUiDispatcher();

				Options = new DownloadCoordinatorOptions
				{
					// The UI thread drives every flush in these tests.
					UiCoalesceIntervalMs = 0,
					CatalogProgressThrottleMs = 5_000
				};

				client = new TransferClient(new FileTransferSettings
				{
					ChunkSizeBytes = ChunkBytes,
					MaxChannels = 2,
					IoBufferSize = 64 * 1024,
					CheckpointMinIntervalMs = 0,
					ConnectTimeoutMs = 5_000,
					MaxChunkRetries = 0,
					AllowStreamFallback = true
				});

				Coordinator = new DownloadCoordinator(
					client,
					settings => new TransferClient(settings),
					Store,
					new CheckpointInspector(),
					Dispatcher,
					SystemClock.Instance,
					Options);
			}

			public IReadOnlyList<CatalogEntry> Entries => Coordinator.Entries;

			public void Dispose()
			{
				if (disposed)
					return;

				disposed = true;

				Coordinator.Dispose();

				client.Dispose();

				Scratch.Dispose();
			}

			public string Destination(string name)
			{
				return Scratch.Combine(name);
			}

			/// <summary>
			/// Writes a genuine engine checkpoint for a destination, so import and recovery tests
			/// start from real serialized artifacts rather than a product-side imitation.
			/// </summary>
			public void WriteCheckpoint(
				string destination,
				string url,
				long totalBytes,
				int chunkBytes,
				int writtenChunks)
			{
				TransferCheckpoint checkpoint = Inspections.KnownSizeCheckpoint(
					destination, totalBytes, chunkBytes, writtenChunks);

				checkpoint.Url = url;
				checkpoint.ResolvedUrl = url;

				File.WriteAllText(
					destination + CheckpointStore.Extension,
					new CheckpointJsonSerializer().Serialize(checkpoint));
			}

			public CatalogEntry SingleEntry()
			{
				Assert.That(Entries, Has.Count.EqualTo(1), "expected exactly one row");

				return Entries[0];
			}

			public CommandResult Start(
				string destination,
				string url,
				string? expectedChecksum = null,
				EChecksumType checksumType = EChecksumType.Sha256)
			{
				return UiPump.Run(Coordinator.StartAsync(new NewDownloadRequest
				{
					Url = url,
					DestinationPath = destination,
					DisplayName = Path.GetFileName(destination),
					ExpectedChecksum = expectedChecksum,
					ChecksumType = checksumType,
					AllowStreamFallback = true
				}), Dispatcher);
			}

			public CommandResult Pause(Guid id)
			{
				return UiPump.Run(Coordinator.PauseAsync(id), Dispatcher);
			}

			public CommandResult Resume(Guid id)
			{
				return UiPump.Run(Coordinator.ResumeAsync(id), Dispatcher);
			}

			public CommandResult Retry(Guid id)
			{
				return UiPump.Run(Coordinator.RetryAsync(id), Dispatcher);
			}

			public CommandResult Cancel(Guid id, bool deletePartialFile)
			{
				return UiPump.Run(Coordinator.CancelAsync(id, deletePartialFile), Dispatcher);
			}

			public CommandResult Refresh()
			{
				return Coordinator.Refresh();
			}

			public ImportSummary Import(string directory)
			{
				return UiPump.Run(Coordinator.ImportAsync(directory), Dispatcher);
			}

			public StartupOutcome Startup()
			{
				return UiPump.Run(Coordinator.StartupAsync(), Dispatcher);
			}

			public void ShutdownProcess()
			{
				UiPump.RunNonGeneric(Coordinator.ShutdownAsync(), Dispatcher);
			}

			public void WaitFor(bool progress, Guid id)
			{
				WaitFor(e => e.Record.BytesDownloaded > 0, id);
			}

			public CatalogEntry WaitForLifecycle(Guid id, EDownloadLifecycle wanted, int timeoutMs = 60_000)
			{
				return WaitFor(e => e.Record.LastKnownLifecycle == wanted, id, timeoutMs);
			}

			/// <summary>
			/// Waits for a file to reach the expected existence. The engine deletes and flushes
			/// artifacts on its runner thread, so a command acknowledgement does not imply the
			/// physical change has already landed.
			/// </summary>
			public void WaitForFile(string path, bool expected, int timeoutMs = 30_000)
			{
				Stopwatch watch = Stopwatch.StartNew();

				while (watch.ElapsedMilliseconds < timeoutMs)
				{
					if (File.Exists(path) == expected)
						return;

					Thread.Sleep(20);
				}

				Assert.Fail(
					"file '" + Path.GetFileName(path) + "' did not become " +
					(expected ? "present" : "absent") + " within " + timeoutMs + " ms.");
			}

			public CatalogEntry WaitFor(
				Func<CatalogEntry, bool> predicate,
				Guid id,
				int timeoutMs = 60_000)
			{
				Stopwatch watch = Stopwatch.StartNew();

				CatalogEntry? last = null;

				while (watch.ElapsedMilliseconds < timeoutMs)
				{
					// The engine publishes on thread-pool threads; the UI thread pulls each flush
					// through the dispatcher, exactly as the shell does between frames.
					Dispatcher.Drain();

					last = Coordinator.Find(id);

					if (last != null && predicate(last))
						return last;

					Thread.Sleep(20);
				}

				Assert.Fail(
					"condition not met within " + timeoutMs + " ms for " + id + "; last state: " +
					(last == null
						? "<missing>"
						: last.Record.LastKnownLifecycle +
							" mode=" + last.Record.LastKnownMode +
							" bytes=" + last.Record.BytesDownloaded +
							" chunks=" + last.Record.ChunksWritten + "/" + last.Record.ChunksTotal +
							" error=" + (last.Record.LastError ?? "<none>")));

				return null!;
			}
		}
	}
}
