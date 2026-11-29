using System;
using System.Threading.Tasks;

using Avalonia.Threading;

namespace HereticalSolutions.BeaverDamLoader.Services
{
	/// <summary>
	/// Injectable time source so persistence and presentation tests are deterministic.
	/// </summary>
	public interface IClock
	{
		/// <summary>Current UTC time.</summary>
		DateTimeOffset UtcNow { get; }
	}

	/// <summary>Real system clock.</summary>
	public sealed class SystemClock : IClock
	{
		/// <summary>Shared instance.</summary>
		public static readonly SystemClock Instance = new SystemClock();

		/// <inheritdoc/>
		public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
	}

	/// <summary>
	/// Marshals work onto the UI thread. Engine events arrive on thread-pool threads and must
	/// never touch observable UI state directly (spec 6.3).
	/// </summary>
	public interface IUiDispatcher
	{
		/// <summary>True when the caller is already on the UI thread.</summary>
		bool CheckAccess();

		/// <summary>Queues work for the UI thread without waiting.</summary>
		void Post(Action callback);

		/// <summary>
		/// Runs <paramref name="callback"/> on the UI thread, waiting when necessary. When the
		/// caller is already on the UI thread it runs inline, so command paths stay cheap.
		/// </summary>
		void Invoke(Action callback);
	}

	/// <summary>
	/// The production dispatcher, backed by Avalonia's UI thread.
	/// </summary>
	public sealed class AvaloniaUiDispatcher : IUiDispatcher
	{
		/// <inheritdoc/>
		public bool CheckAccess()
		{
			return Dispatcher.UIThread.CheckAccess();
		}

		/// <inheritdoc/>
		public void Post(Action callback)
		{
			if (callback == null)
				throw new ArgumentNullException(nameof(callback));

			Dispatcher.UIThread.Post(callback);
		}

		/// <inheritdoc/>
		public void Invoke(Action callback)
		{
			if (callback == null)
				throw new ArgumentNullException(nameof(callback));

			if (Dispatcher.UIThread.CheckAccess())
			{
				callback();

				return;
			}

			Dispatcher.UIThread.Invoke(callback);
		}
	}
}
