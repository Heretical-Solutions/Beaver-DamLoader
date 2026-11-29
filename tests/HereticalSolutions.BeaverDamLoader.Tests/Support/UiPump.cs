using System;

using Avalonia;
using System.Threading;
using System.Threading.Tasks;

namespace HereticalSolutions.BeaverDamLoader.Tests.Support
{
	/// <summary>
	/// A <see cref="SynchronizationContext"/> backed by <see cref="ManualUiDispatcher"/>, so a
	/// test that awaits a genuinely asynchronous engine call resumes the coordinator's
	/// continuations on the UI thread exactly as Avalonia does in the running application.
	/// </summary>
	/// <remarks>
	/// Without this, a real <c>TransferClient</c> publishes snapshots on thread-pool threads and
	/// the coordinator's post-await state mutation would block waiting for a UI thread that is
	/// itself blocked inside <c>GetResult()</c>. Pair it with <see cref="UiPump.Run"/> so the
	/// queued callbacks are drained while the call is in flight.
	/// </remarks>
	public sealed class DispatcherSynchronizationContext : SynchronizationContext
	{
		private readonly ManualUiDispatcher dispatcher;

		/// <summary>Wraps a dispatcher.</summary>
		public DispatcherSynchronizationContext(ManualUiDispatcher dispatcher)
		{
			this.dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
		}

		/// <summary>Queues work for the UI thread without waiting.</summary>
		public override void Post(SendOrPostCallback callback, object? state)
		{
			dispatcher.Post(() => callback(state));
		}

		/// <summary>Queues work for the UI thread and waits for it to run.</summary>
		public override void Send(SendOrPostCallback callback, object? state)
		{
			dispatcher.Invoke(() => callback(state));
		}

		/// <summary>Returns a copy bound to the same dispatcher.</summary>
		public override SynchronizationContext CreateCopy()
		{
			return new DispatcherSynchronizationContext(dispatcher);
		}
	}

	/// <summary>
	/// Runs an awaited call while pumping a dispatcher, so UI-marshalled continuations make
	/// progress on a test thread that is otherwise blocked.
	/// </summary>
	/// <remarks>
	/// The harness queue (<see cref="ManualUiDispatcher"/>) is always safe to drain because it is
	/// bound to the calling thread. Avalonia's own dispatcher is only safe to drain from the
	/// thread that owns it, which after any headless test is <see cref="HeadlessAppHost"/>'s
	/// thread rather than a NUnit worker, so every real-dispatcher drain is guarded by
	/// <c>CheckAccess</c>.
	/// </remarks>
	public static class UiPump
	{
		/// <summary>
		/// Installs the dispatcher context, blocks until <paramref name="task"/> completes while
		/// draining queued UI callbacks, then restores the previous context.
		/// </summary>
		public static T Run<T>(Task<T> task, ManualUiDispatcher dispatcher, int timeoutMs = 90_000)
		{
			SynchronizationContext? previous = SynchronizationContext.Current;

			SynchronizationContext.SetSynchronizationContext(
				new DispatcherSynchronizationContext(dispatcher));

			try
			{
				PumpToCompletion(task, dispatcher, timeoutMs);

				return task.GetAwaiter().GetResult();
			}
			finally
			{
				SynchronizationContext.SetSynchronizationContext(previous);
			}
		}

		/// <summary>
		/// Blocks until <paramref name="task"/> settles, draining both the harness queue and the
		/// real Avalonia job queue so UI-marshalled continuations make progress on a thread that
		/// is otherwise blocked.
		/// </summary>
		private static void PumpToCompletion(Task task, ManualUiDispatcher dispatcher, int timeoutMs)
		{
			DateTimeOffset deadline = DateTimeOffset.UtcNow.AddMilliseconds(timeoutMs);

			while (!task.IsCompleted)
			{
				dispatcher.Drain();

				RunAvaloniaJobsIfOwned();

				if (DateTimeOffset.UtcNow > deadline)
				{
					throw new TimeoutException(
						"The pumped call did not finish within " + timeoutMs + " ms. " +
						"Queued UI callbacks: " + dispatcher.PendingCount + ", " +
						"executed: " + dispatcher.ExecutedCount + ", " +
						"bound thread id: " + dispatcher.OwnerThreadId + ", " +
						"pumping thread id: " + Environment.CurrentManagedThreadId + ".");
				}

				Thread.Sleep(5);
			}

			dispatcher.Drain();

			RunAvaloniaJobsIfOwned();
		}

		/// <summary>
		/// Drains Avalonia's dispatcher only when the calling thread is the one it latched to.
		/// </summary>
		private static void RunAvaloniaJobsIfOwned()
		{
			if (Application.Current == null)
				return;

			if (!Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
				return;

			Avalonia.Threading.Dispatcher.UIThread.RunJobs();
		}

		/// <summary>Awaits a non-generic task while pumping.</summary>
		public static void RunNonGeneric(Task task, ManualUiDispatcher dispatcher, int timeoutMs = 90_000)
		{
			SynchronizationContext? previous = SynchronizationContext.Current;

			SynchronizationContext.SetSynchronizationContext(
				new DispatcherSynchronizationContext(dispatcher));

			try
			{
				PumpToCompletion(task, dispatcher, timeoutMs);

				task.GetAwaiter().GetResult();
			}
			finally
			{
				SynchronizationContext.SetSynchronizationContext(previous);
			}
		}
	}
}
