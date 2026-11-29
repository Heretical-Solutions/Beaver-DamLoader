using System;
using System.Threading.Tasks;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;

using HereticalSolutions.BeaverDamLoader.ViewModels;
using HereticalSolutions.BeaverDamLoader.Views.Dialogs;

namespace HereticalSolutions.BeaverDamLoader.Services.Interaction
{
	/// <summary>
	/// Shows the product dialogs as modal children of the main window and returns whether the
	/// operator accepted. The dialogs edit their view models; only the shell acts on the result.
	/// </summary>
	public sealed class AvaloniaDialogOpener : IDialogOpener
	{
		private readonly IPickerService picker;

		/// <summary>Creates the opener.</summary>
		public AvaloniaDialogOpener(IPickerService picker)
		{
			this.picker = picker ?? throw new ArgumentNullException(nameof(picker));
		}

		/// <inheritdoc/>
		public Task<bool> OpenNewDownloadAsync(NewDownloadViewModel viewModel)
		{
			if (viewModel == null)
				throw new ArgumentNullException(nameof(viewModel));

			return ShowAsync(() => new NewDownloadDialog(viewModel, picker));
		}

		/// <inheritdoc/>
		public Task<bool> OpenSettingsAsync(SettingsViewModel viewModel)
		{
			if (viewModel == null)
				throw new ArgumentNullException(nameof(viewModel));

			return ShowAsync(() => new SettingsDialog(viewModel, picker));
		}

		private static Task<bool> ShowAsync(Func<Window> build)
		{
			if (!Dispatcher.UIThread.CheckAccess())
				return Dispatcher.UIThread.InvokeAsync(() => ShowOwned(build));

			return ShowOwned(build);
		}

		private static Task<bool> ShowOwned(Func<Window> build)
		{
			Window? owner = Owner();

			if (owner == null)
				return Task.FromResult(false);

			Window dialog = build();

			return dialog.ShowDialog<bool>(owner);
		}

		private static Window? Owner()
		{
			Application? app = Application.Current;

			if (app?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
				return desktop.MainWindow;

			return null;
		}
	}
}
