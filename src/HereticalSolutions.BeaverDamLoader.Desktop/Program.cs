using System;

using Avalonia;

using HereticalSolutions.BeaverDamLoader.ViewModels;

namespace HereticalSolutions.BeaverDamLoader.Desktop
{
	/// <summary>
	/// Minimal executable host: the composition root that starts the Avalonia desktop lifetime
	/// for <see cref="App"/>.
	/// </summary>
	internal static class Program
	{
		/// <summary>Entry point.</summary>
		[STAThread]
		public static int Main(string[] args)
		{
			// Built before the UI thread starts: the catalog lock and the engine client must exist
			// so the first frame already shows retained downloads.
			DesktopComposition composition = new DesktopComposition();

			if (!composition.MayOpenCatalog)
			{
				// Another instance owns the catalog. Report it and leave without touching the
				// catalog, so the second process cannot corrupt the first one's records.
				return ReportSecondInstance(composition.SecondInstanceMessage);
			}

			try
			{
				return BuildAvaloniaApp(() => composition.Shell)
					.StartWithClassicDesktopLifetime(args);
			}
			finally
			{
				// Safety net for a host that exits without coordinating shutdown: releasing the
				// lock here keeps the catalog openable next time. The normal path already saved
				// state during MainWindow close.
				composition.Dispose();
			}
		}

		/// <summary>
		/// Builds the application with platform detection. Public so headless tests can reuse the
		/// exact host configuration.
		/// </summary>
		public static AppBuilder BuildAvaloniaApp(Func<MainShellViewModel>? shellFactory = null)
		{
			return AppBuilder.Configure(() => new App(shellFactory))
				.UsePlatformDetect()
				.LogToTrace();
		}

		/// <summary>
		/// Shows the second-instance notice. Falls back to stderr when no desktop session is
		/// available, so a launch from SSH or a container still reports the situation instead of
		/// failing with a windowing exception.
		/// </summary>
		private static int ReportSecondInstance(string message)
		{
			try
			{
				AppBuilder.Configure(() => App.ForSecondInstance(message))
					.UsePlatformDetect()
					.LogToTrace()
					.StartWithClassicDesktopLifetime(Array.Empty<string>());

				return SecondInstanceWindow.SecondInstanceExitCode;
			}
			catch (Exception)
			{
				Console.Error.WriteLine(message);

				return SecondInstanceWindow.SecondInstanceExitCode;
			}
		}
	}
}
