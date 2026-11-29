using System;
using System.Threading;

using HereticalSolutions.BeaverDamLoader.Services;

namespace HereticalSolutions.BeaverDamLoader.Tests.Support
{
	/// <summary>
	/// A clock the test advances explicitly, so coalescing windows and five-second catalog write
	/// throttles are exercised without sleeping (spec 10).
	/// </summary>
	public sealed class FakeClock : IClock
	{
		private long ticksUtc;

		/// <summary>Creates a clock at a fixed instant.</summary>
		public FakeClock(DateTimeOffset startUtc)
		{
			ticksUtc = startUtc.UtcTicks;
		}

		/// <inheritdoc/>
		public DateTimeOffset UtcNow => new DateTimeOffset(Interlocked.Read(ref ticksUtc), TimeSpan.Zero);

		/// <summary>Moves the clock forward.</summary>
		public void Advance(TimeSpan by)
		{
			Interlocked.Add(ref ticksUtc, by.Ticks);
		}

		/// <summary>Moves the clock forward by milliseconds.</summary>
		public void AdvanceMs(int milliseconds)
		{
			Advance(TimeSpan.FromMilliseconds(milliseconds));
		}
	}
}
