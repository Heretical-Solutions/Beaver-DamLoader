using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using HereticalSolutions.Networking.FileTransfer;

namespace HereticalSolutions.BeaverDamLoader.Tests.Support
{
	/// <summary>
	/// Scriptable <see cref="ITransferClient"/> used to test coordinator policy without a socket:
	/// job-id allocation, snapshot publication timing, and control acknowledgements are all
	/// under the test's control (spec 10).
	/// </summary>
	public sealed class FakeTransferClient : ITransferClient
	{
		private readonly object sync = new object();

		private readonly List<TransferRequest> beginRequests = new List<TransferRequest>();

		private readonly List<PersistedTransferDescriptor> persistedRequests =
			new List<PersistedTransferDescriptor>();

		private readonly Dictionary<string, string> jobDestinations =
			new Dictionary<string, string>(StringComparer.Ordinal);

		private int jobCounter;

		/// <summary>Creates a client whose job ids start at <c>job-1</c>.</summary>
		public FakeTransferClient()
		{
		}

		/// <inheritdoc/>
		public event Action<TransferSnapshot>? SnapshotChanged;

		/// <summary>Requests handed to <see cref="BeginAsync"/>.</summary>
		public IReadOnlyList<TransferRequest> BeginRequests
		{
			get
			{
				lock (sync)
					return beginRequests.ToList();
			}
		}

		/// <summary>Descriptors handed to <see cref="ResumePersistedAsync"/>.</summary>
		public IReadOnlyList<PersistedTransferDescriptor> PersistedRequests
		{
			get
			{
				lock (sync)
					return persistedRequests.ToList();
			}
		}

		/// <summary>Job ids passed to <see cref="PauseAsync"/>.</summary>
		public List<string> PausedJobs { get; } = new List<string>();

		/// <summary>Job ids passed to <see cref="ResumeAsync"/>.</summary>
		public List<string> ResumedJobs { get; } = new List<string>();

		/// <summary>Job ids passed to <see cref="CancelAsync"/> with their delete flag.</summary>
		public List<KeyValuePair<string, bool>> CancelledJobs { get; } =
			new List<KeyValuePair<string, bool>>();

		/// <summary>Directories passed to <see cref="DiscoverPersisted"/>.</summary>
		public List<string> DiscoveryDirectories { get; } = new List<string>();

		/// <summary>Number of times the client was disposed.</summary>
		public int DisposeCount { get; private set; }

		/// <summary>Overrides the job id returned by the start methods.</summary>
		public Func<string>? JobIdFactory { get; set; }

		/// <summary>
		/// Runs inside <see cref="BeginAsync"/> after the job id is allocated but before it
		/// reaches the caller, reproducing the engine's real ordering: the runner is wired and
		/// dispatched, so snapshots can publish before the id is known (spec 6.2).
		/// </summary>
		public Action<FakeTransferClient, TransferRequest, string>? OnBegin { get; set; }

		/// <summary>Runs inside <see cref="ResumePersistedAsync"/> after the id is allocated.</summary>
		public Action<FakeTransferClient, PersistedTransferDescriptor, string>? OnResumePersisted { get; set; }

		/// <summary>Makes <see cref="BeginAsync"/> throw.</summary>
		public Exception? BeginFailure { get; set; }

		/// <summary>Makes <see cref="ResumePersistedAsync"/> throw.</summary>
		public Exception? ResumePersistedFailure { get; set; }

		/// <summary>Acknowledgement returned by <see cref="PauseAsync"/>.</summary>
		public bool PauseAcknowledgement { get; set; } = true;

		/// <summary>Acknowledgement returned by <see cref="ResumeAsync"/>.</summary>
		public bool ResumeAcknowledgement { get; set; } = true;

		/// <summary>Acknowledgement returned by <see cref="CancelAsync"/>.</summary>
		public bool CancelAcknowledgement { get; set; } = true;

		/// <summary>Snapshots returned by <see cref="GetSnapshots"/>.</summary>
		public List<TransferSnapshot> PublishedSnapshots { get; } = new List<TransferSnapshot>();

		/// <summary>Checkpoints returned by <see cref="DiscoverPersisted"/>.</summary>
		public List<PersistedTransferDescriptor> Discovered { get; } = new List<PersistedTransferDescriptor>();

		/// <summary>Allocates the next deterministic job id.</summary>
		public string NextJobId()
		{
			if (JobIdFactory != null)
				return JobIdFactory();

			int n = Interlocked.Increment(ref jobCounter);

			// The real engine assigns a fresh Guid per runner, so ids differ across processes
			// even when the allocation order repeats. Matching that keeps restart tests honest.
			return string.Format(
				CultureInfo.InvariantCulture,
				"job-{0}-{1}",
				n,
				Guid.NewGuid().ToString("N").Substring(0, 8));
		}

		/// <summary>Publishes a snapshot exactly as the engine would from a worker thread.</summary>
		public void Publish(TransferSnapshot snapshot)
		{
			Action<TransferSnapshot>? handler = SnapshotChanged;

			handler?.Invoke(snapshot);
		}

		/// <summary>Publishes a snapshot from a thread-pool thread, like the real engine.</summary>
		public Task PublishOnWorkerThreadAsync(TransferSnapshot snapshot)
		{
			return Task.Run(() =>
			{
				Publish(snapshot);
			});
		}

		/// <summary>Builds a snapshot for a job this client allocated.</summary>
		public TransferSnapshot Snapshot(
			string jobId,
			string destination,
			ETransferStatus status,
			EAcquisitionMode mode = EAcquisitionMode.KnownSize,
			long totalBytes = 4 * 1024 * 1024,
			long bytesDownloaded = 0,
			int chunksTotal = 4,
			int chunksWritten = 0,
			string? error = null,
			bool resumable = true,
			string url = "https://example.test/payload.bin",
			EChunkState[]? chunkMap = null)
		{
			return new TransferSnapshot(
				jobId,
				url,
				destination,
				status,
				mode,
				totalBytes,
				bytesDownloaded,
				totalBytes > 0 ? (float)((double)bytesDownloaded / totalBytes) : -1f,
				0,
				chunksTotal,
				chunksWritten,
				chunkMap ?? Array.Empty<EChunkState>(),
				resumable,
				error);
		}

		/// <inheritdoc/>
		public Task<string> BeginAsync(TransferRequest request, CancellationToken ct = default)
		{
			lock (sync)
				beginRequests.Add(request);

			string jobId = NextJobId();

			lock (sync)
				jobDestinations[jobId] = request.DestinationPath;

			// TransferClient.CreateRunner publishes Queued before dispatching the runner, so a
			// freshly started job is never seen without a snapshot.
			Publish(Snapshot(
				jobId,
				request.DestinationPath,
				ETransferStatus.Queued,
				totalBytes: -1,
				bytesDownloaded: 0,
				chunksTotal: 0,
				chunksWritten: 0,
				resumable: false));

			// The runner is then dispatched, and it may publish before the id reaches the caller.
			OnBegin?.Invoke(this, request, jobId);

			// A probe may still fail after dispatch, which is the case the pending-registration
			// cleanup has to survive.
			if (BeginFailure != null)
				return Task.FromException<string>(BeginFailure);

			return Task.FromResult(jobId);
		}

		/// <inheritdoc/>
		public Task<bool> PauseAsync(string jobId)
		{
			lock (sync)
				PausedJobs.Add(jobId);

			if (!PauseAcknowledgement)
				return Task.FromResult(false);

			string? destination;

			lock (sync)
				destination = jobDestinations.TryGetValue(jobId, out string? known) ? known : null;

			if (destination != null)
				Publish(Snapshot(jobId, destination, ETransferStatus.Paused));

			return Task.FromResult(true);
		}

		/// <inheritdoc/>
		public Task<bool> ResumeAsync(string jobId, CancellationToken ct = default)
		{
			lock (sync)
				ResumedJobs.Add(jobId);

			return Task.FromResult(ResumeAcknowledgement);
		}

		/// <inheritdoc/>
		public Task<bool> CancelAsync(string jobId, bool deletePartialFile = true)
		{
			lock (sync)
				CancelledJobs.Add(new KeyValuePair<string, bool>(jobId, deletePartialFile));

			if (!CancelAcknowledgement)
				return Task.FromResult(false);

			// The real runner publishes its terminal status once the abort lands.
			string? destination;

			lock (sync)
				destination = jobDestinations.TryGetValue(jobId, out string? known) ? known : null;

			if (destination != null)
				Publish(Snapshot(jobId, destination, ETransferStatus.Cancelled));

			return Task.FromResult(true);
		}

		/// <inheritdoc/>
		public TransferSnapshot? GetSnapshot(string jobId)
		{
			lock (sync)
				return PublishedSnapshots.FirstOrDefault(s => s.JobId == jobId);
		}

		/// <inheritdoc/>
		public IReadOnlyList<TransferSnapshot> GetSnapshots()
		{
			lock (sync)
				return PublishedSnapshots.ToList();
		}

		/// <inheritdoc/>
		public IReadOnlyList<PersistedTransferDescriptor> DiscoverPersisted(string directory)
		{
			lock (sync)
				DiscoveryDirectories.Add(directory);

			return Discovered.ToList();
		}

		/// <inheritdoc/>
		public Task<string> ResumePersistedAsync(
			PersistedTransferDescriptor descriptor,
			CancellationToken ct = default)
		{
			lock (sync)
				persistedRequests.Add(descriptor);

			string jobId = NextJobId();

			lock (sync)
				jobDestinations[jobId] = descriptor.DestinationPath;

			Publish(Snapshot(
				jobId,
				descriptor.DestinationPath,
				ETransferStatus.Queued,
				mode: descriptor.Mode,
				totalBytes: descriptor.TotalBytes,
				bytesDownloaded: descriptor.BytesWritten,
				resumable: true));

			OnResumePersisted?.Invoke(this, descriptor, jobId);

			if (ResumePersistedFailure != null)
				return Task.FromException<string>(ResumePersistedFailure);

			return Task.FromResult(jobId);
		}

		/// <inheritdoc/>
		public void Dispose()
		{
			DisposeCount++;

			SnapshotChanged = null;
		}
	}
}
