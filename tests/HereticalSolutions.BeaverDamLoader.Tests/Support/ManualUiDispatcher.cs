using System;
using System.Collections.Generic;
using System.Threading;

using HereticalSolutions.BeaverDamLoader.Services;

namespace HereticalSolutions.BeaverDamLoader.Tests.Support
{
	/// <summary>
	/// A controllable UI dispatcher for tests. Work posted from a worker thread is queued instead
	/// of executed, so a test can prove that engine events never touch UI state until the UI
	/// thread drains the queue (spec 6.3).
	/// </summary>
	public sealed class ManualUiDispatcher : IUiDispatcher
	{
		private readonly object sync = new object();

		private readonly Queue<Action> queue = new Queue<Action>();

		private int uiThreadId;

		private int executedCount;

		/// <summary>Creates a dispatcher whose UI thread is the constructing thread.</summary>
		public ManualUiDispatcher()
		{
			uiThreadId = Environment.CurrentManagedThreadId;
		}

		/// <summary>Number of queued callbacks awaiting a drain.</summary>
		public int PendingCount
		{
			get
			{
				lock (sync)
					return queue.Count;
			}
		}

		/// <summary>Total callbacks executed so far.</summary>
		public int ExecutedCount => Volatile.Read(ref executedCount);

		/// <summary>The thread that currently owns the queue.</summary>
		public int OwnerThreadId => Volatile.Read(ref uiThreadId);

		/// <summary>
		/// Re-points the owner to the calling thread. NUnit's pooled isolation can run a test body
		/// on a different worker thread than its <c>[SetUp]</c>, so the harness re-binds before
		/// every body-driven operation; otherwise the coordinator's <see cref="Invoke"/> blocks
		/// waiting for a thread that is no longer pumping the queue.
		/// </summary>
		public void BindCurrentThread()
		{
			uiThreadId = Environment.CurrentManagedThreadId;
		}

		/// <inheritdoc/>
		public bool CheckAccess()
		{
			return Environment.CurrentManagedThreadId == uiThreadId;
		}

		/// <inheritdoc/>
		public void Post(Action callback)
		{
			if (callback == null)
				throw new ArgumentNullException(nameof(callback));

			if (CheckAccess())
			{
				Run(callback);

				return;
			}

			lock (sync)
				queue.Enqueue(callback);
		}

		/// <inheritdoc/>
		/// <remarks>
		/// Off-thread callers block until the UI thread drains, mirroring a real dispatcher. A
		/// test that blocks here has forgotten to call <see cref="Drain"/> from the UI thread.
		/// </remarks>
		public void Invoke(Action callback)
		{
			if (callback == null)
				throw new ArgumentNullException(nameof(callback));

			if (CheckAccess())
			{
				Run(callback);

				return;
			}

			ManualResetEventSlim completed = new ManualResetEventSlim(false);

			Exception? failure = null;

			lock (sync)
			{
				queue.Enqueue(() =>
				{
					try
					{
						callback();
					}
					catch (Exception ex)
					{
						failure = ex;
					}
					finally
					{
						completed.Set();
					}
				});
			}

			if (!completed.Wait(TimeSpan.FromSeconds(30)))
			{
				// Name the threads so a stranded marshal is diagnosable from the log alone.
				throw new TimeoutException(
					"Invoke did not reach the UI thread within 30 s. " +
					"Owner thread id: " + OwnerThreadId + ", calling thread id: " +
					Environment.CurrentManagedThreadId + ", queued: " + PendingCount +
					", executed: " + ExecutedCount + ".");
			}

			if (failure != null)
				throw failure;
		}

		/// <summary>Runs every queued callback on the calling thread.</summary>
		public int Drain()
		{
			int ran = 0;

			while (true)
			{
				Action? next = null;

				lock (sync)
				{
					if (queue.Count > 0)
						next = queue.Dequeue();
				}

				if (next == null)
					return ran;

				Run(next);

				ran++;
			}
		}

		private void Run(Action callback)
		{
			Interlocked.Increment(ref executedCount);

			callback();
		}
	}
}
