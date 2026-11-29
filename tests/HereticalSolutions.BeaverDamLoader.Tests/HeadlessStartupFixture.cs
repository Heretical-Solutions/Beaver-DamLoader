using NUnit.Framework;

using HereticalSolutions.BeaverDamLoader.Tests.Support;

namespace HereticalSolutions.BeaverDamLoader.Tests
{
	/// <summary>
	/// Starts the single headless UI host before any test in the assembly runs.
	/// </summary>
	/// <remarks>
	/// Avalonia latches <c>Dispatcher.UIThread</c> to whichever thread initialises the application
	/// first. Warming <see cref="HeadlessAppHost"/> here guarantees that thread is the host's own,
	/// regardless of fixture order, so no test can observe a dispatcher owned by a NUnit worker.
	/// The pure chunk logic was also moved off the rendering control for the same reason.
	/// </remarks>
	[SetUpFixture]
	public sealed class HeadlessStartupFixture
	{
		[OneTimeSetUp]
		public void WarmHost()
		{
			// A no-op body forces EnsureStarted on the host thread.
			HeadlessAppHost.Run(() => { });
		}
	}
}
