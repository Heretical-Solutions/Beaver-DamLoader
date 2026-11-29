using System;
using System.Collections.Generic;
using System.Linq;

using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

using HereticalSolutions.BeaverDamLoader.Services.Interaction;
using HereticalSolutions.BeaverDamLoader.ViewModels;

namespace HereticalSolutions.BeaverDamLoader.Views.Dialogs
{
	/// <summary>
	/// The new-download sheet. It edits a <see cref="NewDownloadViewModel"/> and reports whether
	/// the operator asked to start; validation and the actual start belong to the shell and the
	/// coordinator, never to this window (spec 8).
	/// </summary>
	public partial class NewDownloadDialog : Window
	{
		private readonly NewDownloadViewModel model;

		private readonly IPickerService picker;

		/// <summary>
		/// Creates an unbound sheet. Avalonia's runtime XAML loader requires a public
		/// parameterless constructor on every code-backed view; the bound constructor below is
		/// what the dialog host actually uses.
		/// </summary>
		public NewDownloadDialog()
		{
			InitializeComponent();

			model = new NewDownloadViewModel();

			picker = null!;
		}

		/// <summary>Creates the sheet.</summary>
		public NewDownloadDialog(NewDownloadViewModel model, IPickerService picker)
		{
			InitializeComponent();

			this.model = model ?? throw new ArgumentNullException(nameof(model));
			this.picker = picker ?? throw new ArgumentNullException(nameof(picker));

			DataContext = model;

			AlgorithmBox.ItemsSource = NewDownloadViewModel.Algorithms
				.Select(NewDownloadViewModel.AlgorithmLabel)
				.ToList();

			AlgorithmBox.SelectedIndex = IndexOf(model.ChecksumAlgorithm);

			SafeNameText.Text = "Suggested: " + model.SafeAlternativeName;

			UrlBox.PropertyChanged += (_, e) =>
			{
				if (e.Property == TextBox.TextProperty)
					model.SuggestFilenameFromUrl();
			};

			AlgorithmBox.SelectionChanged += (_, _) =>
				model.ChecksumAlgorithm = NewDownloadViewModel.Algorithms[Math.Max(0, AlgorithmBox.SelectedIndex)];

			BrowseButton.Click += async (_, _) =>
			{
				string? folder = await picker.PickFolderAsync(model.Directory, "Choose the download folder");

				if (!string.IsNullOrEmpty(folder))
					model.Directory = folder;
			};

			UseSafeNameButton.Click += (_, _) =>
			{
				model.AcceptSafeName();

				SafeNameText.Text = "Suggested: " + model.SafeAlternativeName;
			};

			CancelButton.Click += (_, _) => Close(false);

			StartButton.Click += (_, _) =>
			{
				if (model.IsValid)
					Close(true);
				else
					ShowErrors(model.Validate());
			};

			AddHandler(
				KeyDownEvent,
				(_, e) =>
				{
					if (e.Key == Key.Escape)
					{
						e.Handled = true;

						Close(false);
					}
				},
				RoutingStrategies.Tunnel);

			Opened += (_, _) =>
			{
				UrlBox.Focus();

				RefreshValidity();
			};

			model.PropertyChanged += (_, _) => RefreshValidity();
		}

		/// <summary>
		/// The validation messages currently shown. The list instance is stable, so callers
		/// observe updates without a change notification.
		/// </summary>
		public IReadOnlyList<string> ShownErrors => errors;

		private readonly List<string> errors = new List<string>();

		private static int IndexOf(global::HereticalSolutions.Networking.FileTransfer.EChecksumType type)
		{
			int index = Array.IndexOf(NewDownloadViewModel.Algorithms, type);

			return index < 0 ? 0 : index;
		}

		private void RefreshValidity()
		{
			errors.Clear();

			errors.AddRange(model.Validate());

			ErrorList.ItemsSource = errors;

			StartButton.IsEnabled = errors.Count == 0;

			SafeNameText.Text = "Suggested: " + model.SafeAlternativeName;
		}

		private void ShowErrors(IEnumerable<string> messages)
		{
			errors.Clear();

			errors.AddRange(messages);

			ErrorList.ItemsSource = errors;

			StartButton.IsEnabled = false;
		}
	}
}
