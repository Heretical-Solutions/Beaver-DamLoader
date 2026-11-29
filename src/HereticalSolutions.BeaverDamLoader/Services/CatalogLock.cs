using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace HereticalSolutions.BeaverDamLoader.Services
{
	/// <summary>Outcome of trying to become the single instance that owns the catalog.</summary>
	public enum ECatalogLockOutcome
	{
		/// <summary>This process owns the lock and may open the catalog.</summary>
		Acquired,

		/// <summary>Another live process already owns the catalog.</summary>
		HeldByOtherInstance,

		/// <summary>The lock file existed with a dead owner's identity, so it was reclaimed.</summary>
		ReclaimedStaleLock
	}

	/// <summary>
	/// Result of a lock attempt, carrying the diagnostic an operator needs to resolve a
	/// second-instance situation without guessing.
	/// </summary>
	public sealed class CatalogLockResult
	{
		/// <summary>Creates the result.</summary>
		public CatalogLockResult(
			ECatalogLockOutcome outcome,
			int? owningProcessId,
			DateTimeOffset? ownerStartedUtc,
			string? detail)
		{
			Outcome = outcome;
			OwningProcessId = owningProcessId;
			OwnerStartedUtc = ownerStartedUtc;
			Detail = detail;
		}

		/// <summary>Classification of the attempt.</summary>
		public ECatalogLockOutcome Outcome { get; }

		/// <summary>Pid recorded as holding the catalog, when identifiable.</summary>
		public int? OwningProcessId { get; }

		/// <summary>When that process started, so a recycled pid is not mistaken for itself.</summary>
		public DateTimeOffset? OwnerStartedUtc { get; }

		/// <summary>Human-readable reason.</summary>
		public string? Detail { get; }

		/// <summary>True when this process may proceed with the catalog.</summary>
		public bool IsOwner => Outcome != ECatalogLockOutcome.HeldByOtherInstance;
	}

	/// <summary>
	/// Acquires the per-user single-instance catalog lock (spec 5). Two processes must never load
	/// the same catalog concurrently: each would hold its own view of <c>downloads.json</c> and the
	/// last writer would silently discard the other's records.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Mutual exclusion comes from holding an exclusive file handle for the life of the process,
	/// not from testing whether a file exists. The operating system releases the handle when the
	/// owning process exits for any reason, so a crash cannot leave a permanently poisoned lock,
	/// and a live owner is detected even if it never got the chance to clean up.
	/// </para>
	/// <para>
	/// Two files are used deliberately. The exclusive handle cannot also be readable while held —
	/// both Windows and POSIX refuse every open of a file locked with <c>FileShare.None</c> — so
	/// the owner identity lives in a separate file opened with a shared mode, which is what lets a
	/// second instance name the process it is competing with instead of reporting a bare failure.
	/// </para>
	/// <para>
	/// URL-forwarding IPC is out of scope for this release, so a second instance reports and exits
	/// rather than handing its arguments to the first.
	/// </para>
	/// </remarks>
	public interface ICatalogLock : IDisposable
	{
		/// <summary>Absolute path of the exclusive lock file.</summary>
		string LockPath { get; }

		/// <summary>True when this process currently owns the lock.</summary>
		bool IsHeld { get; }

		/// <summary>Attempts to acquire the lock, claiming it if no other process holds it.</summary>
		CatalogLockResult TryAcquire();
	}

	/// <summary>File-backed catalog lock.</summary>
	public sealed class FileCatalogLock : ICatalogLock
	{
		/// <summary>Exclusive lock file name inside the product data root.</summary>
		public const string LockFileName = "damloader.lock";

		/// <summary>Shared owner-identity file name inside the product data root.</summary>
		public const string OwnerFileName = "damloader.owner";

		private static readonly UTF8Encoding NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

		private readonly object sync = new object();

		private FileStream? handle;

		/// <summary>Creates a lock over explicit lock and identity paths.</summary>
		public FileCatalogLock(string lockPath, string ownerPath)
		{
			if (string.IsNullOrWhiteSpace(lockPath))
				throw new ArgumentException("A lock path is required.", nameof(lockPath));

			if (string.IsNullOrWhiteSpace(ownerPath))
				throw new ArgumentException("An owner path is required.", nameof(ownerPath));

			LockPath = Path.GetFullPath(lockPath);

			OwnerPath = Path.GetFullPath(ownerPath);
		}

		/// <summary>Creates a lock inside the given data root.</summary>
		public static FileCatalogLock ForRoot(string rootDirectory)
		{
			return new FileCatalogLock(
				Path.Combine(rootDirectory, LockFileName),
				Path.Combine(rootDirectory, OwnerFileName));
		}

		/// <inheritdoc/>
		public string LockPath { get; }

		/// <summary>Absolute path of the shared owner-identity file.</summary>
		public string OwnerPath { get; }

		/// <inheritdoc/>
		public bool IsHeld
		{
			get
			{
				lock (sync)
					return handle != null;
			}
		}

		/// <inheritdoc/>
		public CatalogLockResult TryAcquire()
		{
			lock (sync)
			{
				if (handle != null)
					return Owned(null);

				Directory.CreateDirectory(Path.GetDirectoryName(LockPath) ?? ".");

				// Read the previous identity before deciding, so a stale lock is explained.
				OwnerIdentity? previous = ReadOwner();

				FileStream stream;

				try
				{
					stream = new FileStream(
						LockPath,
						FileMode.OpenOrCreate,
						FileAccess.ReadWrite,
						// FileShare.None is the mutual exclusion: a second opener fails for any
						// access while the first still holds this handle.
						FileShare.None,
						bufferSize: 1,
						FileOptions.None);
				}
				catch (IOException ex)
				{
					return Contended(previous, ex);
				}
				catch (UnauthorizedAccessException ex)
				{
					return Contended(previous, ex);
				}

				// The handle is kept for the process lifetime: releasing it would hand the lock to
				// a competitor, so the identity is written through this same stream and the stream
				// is never closed here.
				try
				{
					WriteOwnerIdentity(stream);

					WriteOwnerFile(previous);
				}
				catch (Exception)
				{
					stream.Dispose();

					throw;
				}

				handle = stream;

				bool stale = previous != null && previous.Value.ProcessId != Environment.ProcessId;

				return Owned(stale ? previous : null);
			}
		}

		/// <inheritdoc/>
		public void Dispose()
		{
			lock (sync)
			{
				if (handle == null)
					return;

				handle.Dispose();

				handle = null;

				// Remove both files so a later inspection does not show a dead owner. Cleanup is
				// best effort: a replacement instance may already have taken the path, and
				// shutdown must never fail over bookkeeping.
				TryDelete(LockPath);

				TryDelete(OwnerPath);
			}
		}

		private CatalogLockResult Owned(OwnerIdentity? reclaimedFrom)
		{
			if (reclaimedFrom == null)
			{
				return new CatalogLockResult(
					ECatalogLockOutcome.Acquired,
					Environment.ProcessId,
					null,
					null);
			}

			return new CatalogLockResult(
				ECatalogLockOutcome.ReclaimedStaleLock,
				Environment.ProcessId,
				reclaimedFrom.Value.StartedUtc,
				"Reclaimed the catalog lock left by process " + OwnerText(reclaimedFrom.Value) + ".");
		}

		private CatalogLockResult Contended(OwnerIdentity? previous, Exception ex)
		{
			if (previous == null)
			{
				return new CatalogLockResult(
					ECatalogLockOutcome.HeldByOtherInstance,
					null,
					null,
					"The catalog is already open in another instance, but its owner could not be " +
						"identified: " + ex.Message);
			}

			if (!IsProcessAlive(previous.Value.ProcessId, previous.Value.StartedUtc))
			{
				return new CatalogLockResult(
					ECatalogLockOutcome.HeldByOtherInstance,
					previous.Value.ProcessId,
					previous.Value.StartedUtc,
					"The catalog lock is held by process " + OwnerText(previous.Value) +
						", which no longer appears to be running. Exit and start again to reclaim " +
						"the catalog.");
			}

			return new CatalogLockResult(
				ECatalogLockOutcome.HeldByOtherInstance,
				previous.Value.ProcessId,
				previous.Value.StartedUtc,
				"The catalog is already open in another instance (process " +
					OwnerText(previous.Value) + ").");
		}

		private void WriteOwnerIdentity(FileStream stream)
		{
			stream.SetLength(0);

			string text = Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + "\n" +
				ProcessStartTimeUtc().ToString("O", CultureInfo.InvariantCulture) + "\n";

			byte[] bytes = NoBom.GetBytes(text);

			stream.Write(bytes, 0, bytes.Length);

			stream.Flush(flushToDisk: true);
		}

		private void WriteOwnerFile(OwnerIdentity? previous)
		{
			// The shared identity file is what a competitor can read. It is written with a shared
			// mode so it stays readable while this process holds the exclusive handle elsewhere.
			try
			{
				using FileStream stream = new FileStream(
					OwnerPath,
					FileMode.Create,
					FileAccess.Write,
					FileShare.ReadWrite | FileShare.Delete,
					bufferSize: 1,
					FileOptions.None);

				string text = Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + "\n" +
					ProcessStartTimeUtc().ToString("O", CultureInfo.InvariantCulture) + "\n";

				byte[] bytes = NoBom.GetBytes(text);

				stream.Write(bytes, 0, bytes.Length);
				stream.Flush(flushToDisk: true);
			}
			catch (IOException)
			{
				// Diagnostics only: the lock itself is already held, so a failure to describe the
				// owner must not abort startup.
			}
			catch (UnauthorizedAccessException)
			{
			}

			_ = previous;
		}

		private OwnerIdentity? ReadOwner()
		{
			// Prefer the shared identity file, then fall back to the lock file itself, which a
			// previous owner also wrote before the two-file split.
			OwnerIdentity? fromShared = ReadIdentityFile(OwnerPath);

			return fromShared ?? ReadIdentityFile(LockPath);
		}

		private OwnerIdentity? ReadIdentityFile(string path)
		{
			try
			{
				if (!File.Exists(path))
					return null;

				using FileStream stream = new FileStream(
					path,
					FileMode.Open,
					FileAccess.Read,
					FileShare.ReadWrite | FileShare.Delete,
					bufferSize: 64,
					FileOptions.None);

				using StreamReader reader = new StreamReader(stream, NoBom);

				string? pidLine = reader.ReadLine();

				string? startLine = reader.ReadLine();

				if (!int.TryParse(
					pidLine,
					NumberStyles.Integer,
					CultureInfo.InvariantCulture,
					out int pid) || pid <= 0)
				{
					return null;
				}

				DateTimeOffset started = DateTimeOffset.MinValue;

				if (!string.IsNullOrWhiteSpace(startLine))
				{
					DateTimeOffset.TryParse(
						startLine,
						CultureInfo.InvariantCulture,
						DateTimeStyles.RoundtripKind,
						out started);
				}

				return new OwnerIdentity(pid, started);
			}
			catch (IOException)
			{
				return null;
			}
			catch (UnauthorizedAccessException)
			{
				return null;
			}
		}

		private static string OwnerText(OwnerIdentity owner)
		{
			return owner.ProcessId.ToString(CultureInfo.InvariantCulture) + " started " +
				owner.StartedUtc.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture);
		}

		/// <summary>
		/// True when a process with this pid is running <em>and</em> started at the recorded time.
		/// The start-time check matters because pids are recycled: a reused pid belonging to an
		/// unrelated process must not be reported as the catalog owner.
		/// </summary>
		private static bool IsProcessAlive(int pid, DateTimeOffset recordedStartUtc)
		{
			try
			{
				using Process process = Process.GetProcessById(pid);

				DateTimeOffset actualStart = new DateTimeOffset(
					process.StartTime.ToUniversalTime(),
					TimeSpan.Zero);

				// A minute of tolerance absorbs clock granularity and start-time rounding.
				return Math.Abs((actualStart - recordedStartUtc).TotalMinutes) < 1d
					|| recordedStartUtc == DateTimeOffset.MinValue;
			}
			catch (ArgumentException)
			{
				return false;
			}
			catch (InvalidOperationException)
			{
				return false;
			}
			catch (Exception)
			{
				// An unreadable start time on a live process: treat the pid as alive rather than
				// claiming the catalog is free underneath a real competitor.
				return true;
			}
		}

		private static DateTimeOffset ProcessStartTimeUtc()
		{
			try
			{
				using Process current = Process.GetCurrentProcess();

				return new DateTimeOffset(current.StartTime.ToUniversalTime(), TimeSpan.Zero);
			}
			catch (Exception)
			{
				return DateTimeOffset.UtcNow;
			}
		}

		private static void TryDelete(string path)
		{
			try
			{
				if (File.Exists(path))
					File.Delete(path);
			}
			catch (IOException)
			{
			}
			catch (UnauthorizedAccessException)
			{
			}
		}

		private readonly struct OwnerIdentity
		{
			public OwnerIdentity(int processId, DateTimeOffset startedUtc)
			{
				ProcessId = processId;
				StartedUtc = startedUtc;
			}

			public int ProcessId { get; }

			public DateTimeOffset StartedUtc { get; }
		}
	}
}
