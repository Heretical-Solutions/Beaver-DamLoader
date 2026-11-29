using System;
using System.Threading.Tasks;

using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

using HereticalSolutions.BeaverDamLoader.ViewModels;

namespace HereticalSolutions.BeaverDamLoader
{
	/// <summary>
	/// Application object. Loads the Pip-Boy theme as the sole base theme and, for a desktop
	/// lifetime, opens either the shell built by the host's composition root or, when another
	/// instance owns the catalog, the controlled second-instance notice.
	/// </summary>
	/// <remarks>
	/// The shell factory and the notice are injected rather than resolved here so the application
	/// assembly stays free of a DI container and headless tests can build the same application over
	/// a test composition (spec 2, 8).
	/// </remarks>
	public partial class App : Application
	{
		private readonly Func<MainShellViewModel>? shellFactory;

		private readonly string? secondInstanceNotice;

		/// <summary>Creates the application without a shell, for the designer and the spike.</summary>
		public App()
			: this(null, null)
		{
		}

		/// <summary>Creates the application over a composition root.</summary>
		public App(Func<MainShellViewModel>? shellFactory)
			: this(shellFactory, null)
		{
		}

		private App(Func<MainShellViewModel>? shellFactory, string? secondInstanceNotice)
		{
			this.shellFactory = shellFactory;

			this.secondInstanceNotice = secondInstanceNotice;
		}

		/// <summary>Creates the application that only reports a second instance.</summary>
		public static App ForSecondInstance(string notice)
		{
			if (string.IsNullOrWhiteSpace(notice))
				throw new ArgumentException("A notice is required.", nameof(notice));

			return new App(null, notice);
		}

		/// <inheritdoc/>
		public override void Initialize()
		{
			AvaloniaXamlLoader.Load(this);
		}

		/// <inheritdoc/>
		public override void OnFrameworkInitializationCompleted()
		{
			if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
			{
				if (secondInstanceNotice != null)
				{
					// The host supplies the exit code: Avalonia's desktop lifetime does not let an
					// application set one, and the notice window's dismissal is what ends the run.
					desktop.MainWindow = new SecondInstanceWindow(secondInstanceNotice);
				}
				else
				{
					MainShellViewModel? shell = shellFactory?.Invoke();

					desktop.MainWindow = shell == null ? new MainWindow() : new MainWindow(shell);

					if (shell != null)
						_ = RunStartupAsync(shell);
				}
			}

			base.OnFrameworkInitializationCompleted();
		}

		private static async Task RunStartupAsync(MainShellViewModel shell)
		{
			try
			{
				await shell.StartupAsync();
			}
			catch (Exception ex)
			{
				// Startup failure must not take the window down: the operator still needs the
				// catalog view and the acknowledged-catalog path.
				shell.ReportUnexpected(ex);
			}
		}
	}
}
