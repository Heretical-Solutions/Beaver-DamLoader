using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using HereticalSolutions.BeaverDamLoader.Tests.Support;

using HereticalSolutions.Networking.FileTransfer;

using NUnit.Framework;

namespace HereticalSolutions.BeaverDamLoader.Tests.Spike
{
	/// <summary>
	/// Phase-0 dependency spike for the transfer engine (handoff section 9): prove the
	/// approved <c>HereticalSolutions.Networking.FileTransfer</c> package restores, that
	/// <see cref="TransferClient"/> constructs and disposes, and that one real loopback
	/// download completes byte-identically through the packaged assembly.
	/// </summary>
	[TestFixture]
	[Category("Integration")]
	public sealed class TransferEngineSpikeTests
	{
		private const int PayloadBytes = 256 * 1024;

		[Test]
		public void TransferClient_ConstructsAndDisposes_Repeatedly()
		{
			var client = new TransferClient(new FileTransferSettings());

			Assert.That(client.GetSnapshots(), Is.Empty);
			Assert.That(client.DiscoverPersisted(Path.GetTempPath()), Is.Not.Null);

			client.Dispose();

			// Dispose is idempotent (spec 6.1: clean shutdown may run twice).
			client.Dispose();
		}

		[Test]
		public async Task BeginAsync_CompletesRealLoopbackDownload_ByteIdentical()
		{
			using var scratch = new TempDirectory("engine-spike");

			using var server = LoopbackHttpServer.Start(
				LoopbackHttpServer.EBehavior.KnownSize,
				PayloadBytes);

			string destination = scratch.Combine("payload.bin");

			var settings = new FileTransferSettings
			{
				ChunkSizeBytes = 32 * 1024,
				MaxChannels = 2,
				IoBufferSize = 16 * 1024
			};

			var client = new TransferClient(settings);

			var terminal = new TaskCompletionSource<TransferSnapshot>(
				TaskCreationOptions.RunContinuationsAsynchronously);

			var snapshotsByDestination = new Dictionary<string, TransferSnapshot>(
				StringComparer.OrdinalIgnoreCase);

			void OnSnapshot(TransferSnapshot snapshot)
			{
				lock (snapshotsByDestination)
				{
					snapshotsByDestination[snapshot.DestinationPath] = snapshot;
				}

				if (IsTerminal(snapshot.Status))
					terminal.TrySetResult(snapshot);
			}

			// Subscription is registered BEFORE the start call: the engine can publish
			// queued/probing snapshots before BeginAsync returns a job id (spec 6.2).
			client.SnapshotChanged += OnSnapshot;

			try
			{
				string jobId = await client.BeginAsync(
					new TransferRequest
					{
						Url = server.Url,
						DestinationPath = destination
					},
					CancellationToken.None);

				Assert.That(jobId, Is.Not.Null.And.Not.Empty);

				TransferSnapshot final = await AwaitTerminal(terminal, snapshotsByDestination, destination);

				Assert.That(final.Status, Is.EqualTo(ETransferStatus.Completed));
				Assert.That(final.Mode, Is.EqualTo(EAcquisitionMode.KnownSize));
				Assert.That(final.Resumable, Is.True);
				Assert.That(final.TotalBytes, Is.EqualTo(PayloadBytes));
				Assert.That(final.BytesDownloaded, Is.EqualTo(PayloadBytes));
				Assert.That(final.ChunksWritten, Is.EqualTo(final.ChunksTotal));
				Assert.That(final.Error, Is.Null);

				Assert.That(File.Exists(destination), Is.True);

				byte[] downloaded = File.ReadAllBytes(destination);

				Assert.That(downloaded, Is.EqualTo(server.Payload));

				// Completed jobs retire their checkpoint (spec 1: engine fact).
				Assert.That(
					File.Exists(CheckpointStore.GetCheckpointPath(destination)),
					Is.False);
			}
			finally
			{
				client.SnapshotChanged -= OnSnapshot;

				client.Dispose();
			}
		}

		private static async Task<TransferSnapshot> AwaitTerminal(
			TaskCompletionSource<TransferSnapshot> terminal,
			IDictionary<string, TransferSnapshot> snapshotsByDestination,
			string destination)
		{
			Task completed = await Task.WhenAny(terminal.Task, Task.Delay(TimeSpan.FromSeconds(90)));

			Assert.That(completed, Is.SameAs(terminal.Task), "Loopback transfer did not reach a terminal state.");

			TransferSnapshot snapshot = await terminal.Task;

			lock (snapshotsByDestination)
			{
				Assert.That(snapshotsByDestination.ContainsKey(destination), Is.True);
			}

			return snapshot;
		}

		private static bool IsTerminal(ETransferStatus status)
		{
			return status == ETransferStatus.Completed
				|| status == ETransferStatus.Failed
				|| status == ETransferStatus.Cancelled;
		}
	}
}
