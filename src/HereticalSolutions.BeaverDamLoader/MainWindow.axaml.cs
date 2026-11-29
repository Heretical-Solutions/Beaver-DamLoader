using System;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

using HereticalSolutions.BeaverDamLoader.ViewModels;

namespace HereticalSolutions.BeaverDamLoader
{
	/// <summary>
	/// The application shell. It owns window-level concerns only: keyboard accelerators, focus,
	/// and close coordination that guarantees teardown cannot bypass the catalog save or client
	/// disposal. It performs no catalog I/O and no transfer orchestration (spec 8).
	/// </summary>
	public partial class MainWindow : Window
	{
		private readonly MainShellViewModel? shell;

		private bool shutdownHandled;

		/// <summary>Creates an unbound shell, for the designer and the dependency spike.</summary>
		public MainWindow()
		{
			InitializeComponent();
		}

		/// <summary>Creates the shell over a view model.</summary>
		public MainWindow(MainShellViewModel shell)
		{
			this.shell = shell ?? throw new ArgumentNullException(nameof(shell));

			InitializeComponent();

			DataContext = shell;



			AcknowledgeCatalogButton.Click += async (_, _) =>
			{
				try
				{
					await shell.AcknowledgeCatalogAsync();
				}
				catch (Exception ex)
				{
					shell.ReportUnexpected(ex);
				}
			};

			AddHandler(
				KeyDownEvent,
				(_, e) =>
				{
					if (TryAccelerator(e))
						e.Handled = true;
				},
				RoutingStrategies.Tunnel);
		}

		/// <summary>True once close has already been coordinated.</summary>
		public bool ShutdownHandled => shutdownHandled;

		/// <summary>The keyboard accelerators, exposed so tests can assert them without a host.</summary>
		public static bool IsAccelerator(KeyEventArgs e)
		{
			return e.Key switch
			{
				Key.F5 => true,
				Key.F7 => true,
				Key.N when HasCtrl(e) => true,
				Key.OemMinus when HasCtrl(e) => true,
				Key.L when HasCtrl(e) => true,
				_ => false
			};
		}

		/// <inheritdoc/>
		protected override void OnClosing(WindowClosingEventArgs e)
		{
			if (!shutdownHandled && shell != null)
			{
				// Cancel this close, save state without blocking the UI thread, then re-issue the
				// close. A crash during teardown still cannot skip the save, because the save is
				// what the second close waits on.
				shutdownHandled = true;

				e.Cancel = true;

				CoordinateShutdown();

				return;
			}

			base.OnClosing(e);
		}

		/// <summary>True when the Delete key was pressed while the catalog list held focus.</summary>
		private bool FocusIsInCatalogList(KeyEventArgs e)
		{
			if (e.Source is not Visual source)
				return false;

			return ReferenceEquals(source.FindAncestorOfType<ListBox>(includeSelf: true), CatalogList);
		}

		private static bool HasCtrl(KeyEventArgs e)
		{
			return (e.KeyModifiers & KeyModifiers.Control) != 0;
		}

		private bool TryAccelerator(KeyEventArgs e)
		{
			if (shell == null)
				return false;

			switch (e.Key)
			{
				case Key.F5:
					shell.RefreshCommand.Execute(null);
					return true;

				case Key.F7:
					SearchBox.Focus();
					return true;

				case Key.N when HasCtrl(e):
					shell.NewDownloadCommand.Execute(null);
					return true;

				case Key.OemMinus when HasCtrl(e):
					shell.OpenSettingsCommand.Execute(null);
					return true;

				case Key.L when HasCtrl(e):
					shell.CopyUrlCommand.Execute(null);
					return true;

				case Key.Delete when FocusIsInCatalogList(e):
					shell.RemoveFromHistoryCommand.Execute(null);
					return true;

				default:
					return false;
			}
		}

		private async void CoordinateShutdown()
		{
			MainShellViewModel target = shell!;

			try
			{
				await target.ShutdownAsync();
			}
			catch (Exception ex)
			{
				target.ReportUnexpected(ex);
			}
			finally
			{
				Close();
			}
		}
	}
}
