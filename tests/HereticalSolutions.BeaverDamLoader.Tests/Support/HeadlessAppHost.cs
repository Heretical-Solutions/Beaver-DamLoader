using System;
using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using System.Threading;

using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;

namespace HereticalSolutions.BeaverDamLoader.Tests.Support
{
	/// <summary>
	/// Owns a single, long-lived thread that hosts one headless Avalonia application, and runs UI
	/// work on it.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Avalonia enforces thread affinity on every UI object, and its headless NUnit integration
	/// builds a fresh isolated application per test inside <c>EnsureIsolatedApplication</c>. That
	/// construction touches the shared <c>Dispatcher.UIThread</c>, which is latched to whichever
	/// thread initialised it first. When NUnit hands a later test to a different worker thread the
	/// affinity check throws, which is not deterministic: it reproduced as roughly two failures
	/// per twenty-five runs of the Ui category, on a different test each time, and it survived
	/// assembly-level <c>NonParallelizable</c> plus <c>LevelOfParallelism(1)</c>.
	/// </para>
	/// <para>
	/// Holding one application on one thread I control removes the race outright: the dispatcher
	/// thread never changes for the life of the process, so no test can observe a thread it does
	/// not own. Assertions raised inside the body propagate to the calling test thread.
	/// </para>
	/// </remarks>
	public static class HeadlessAppHost
	{
		private static readonly BlockingCollection<Action> Queue = new BlockingCollection<Action>();

		private static readonly object Gate = new object();

		private static Thread? uiThread;

		private static Exception? startupFailure;

		private static bool ready;

		/// <summary>The thread that owns every UI object, once started.</summary>
		public static Thread UiThread => uiThread ?? throw new InvalidOperationException("the host has not started");

		/// <summary>True when the caller is already running on the UI thread.</summary>
		public static bool IsOnUiThread => uiThread != null && Thread.CurrentThread == uiThread;

		/// <summary>Runs <paramref name="work"/> on the UI thread and waits for it to finish.</summary>
		public static void Run(Action work)
		{
			if (work == null)
				throw new ArgumentNullException(nameof(work));

			EnsureStarted();

			if (IsOnUiThread)
			{
				work();

				Drain();

				return;
			}

			using ManualResetEventSlim completed = new ManualResetEventSlim(false);

			Exception? failure = null;

			Queue.Add(() =>
			{
				try
				{
					work();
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

			// A hung UI loop must fail the test rather than wedge the whole run.
			if (!completed.Wait(TimeSpan.FromMinutes(4)))
			{
				throw new TimeoutException(
					"The headless UI thread did not finish the work within four minutes.");
			}

			if (failure != null)
				ExceptionDispatchInfo.Capture(failure).Throw();
		}

		/// <summary>Processes queued dispatcher work on the UI thread.</summary>
		public static void Drain()
		{
			if (!IsOnUiThread)
			{
				Run(Drain);

				return;
			}

			Dispatcher.UIThread.RunJobs();
		}

		private static void EnsureStarted()
		{
			if (ready)
				return;

			lock (Gate)
			{
				if (ready)
					return;

				startupFailure = null;

				Thread thread = new Thread(new ThreadStart(RunLoop))
				{
					IsBackground = true,

					Name = "DamLoader.HeadlessUi"
				};

				uiThread = thread;

				thread.Start();

				DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(60);

				while (!ready && startupFailure == null)
				{
					if (DateTimeOffset.UtcNow > deadline)
					{
						throw new TimeoutException(
							"The headless application did not start within sixty seconds.");
					}

					Thread.Sleep(5);
				}

				if (startupFailure != null)
				{
					Exception failure = startupFailure;

					startupFailure = null;

					throw new InvalidOperationException(
						"The headless application failed to start: " + failure.Message, failure);
				}
			}
		}

		private static void RunLoop()
		{
			try
			{
				// Build the application on this thread so the dispatcher latches to it, and keep
				// it for the rest of the process.
				AppBuilder.Configure<App>()
					.UseHeadless(new AvaloniaHeadlessPlatformOptions())
					.SetupWithoutStarting();
			}
			catch (Exception ex)
			{
				startupFailure = ex;

				ready = true;

				return;
			}

			ready = true;

			try
			{
				foreach (Action work in Queue.GetConsumingEnumerable())
				{
					work();

					Dispatcher.UIThread.RunJobs();
				}
			}
			catch (Exception)
			{
				// The loop thread must not take the process down; Run() already reported the
				// failure to the test that queued the work.
			}
		}
	}
}
