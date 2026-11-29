using System;

using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

using HereticalSolutions.BeaverDamLoader.Services;
using HereticalSolutions.BeaverDamLoader.Services.Interaction;

namespace HereticalSolutions.BeaverDamLoader.Views.Dialogs
{
	/// <summary>
	/// Modal confirmation. A request that requires a typed path keeps the confirming button
	/// disabled until the operator reproduces the exact path, so a careless Enter cannot
	/// destroy data (spec 3.3, 4.6).
	/// </summary>
	public partial class ConfirmDialog : Window
	{
		private readonly ConfirmationRequest request;

		/// <summary>Creates the dialog for a request.</summary>
		public ConfirmDialog()
		{
			InitializeComponent();

			request = new ConfirmationRequest();
		}

		/// <summary>Creates the dialog for a request.</summary>
		public ConfirmDialog(ConfirmationRequest request)
		{
			InitializeComponent();

			this.request = request ?? throw new ArgumentNullException(nameof(request));

			Apply(request);
		}

		private void Apply(ConfirmationRequest request)
		{
			Title = request.Title;

			Heading.Text = request.Title.ToUpperInvariant();

			Body.Text = request.Message;

			ConfirmButton.Content = request.ConfirmLabel;

			CancelButton.Content = request.CancelLabel;

			bool destructive = request.Severity != EConfirmationSeverity.Information;

			// Colour is decorative here: the heading text and the typed-path gate carry the
			// meaning, so the dialog still reads correctly with accents off.
			Heading.Classes.Set("danger", destructive);

			PathText.Classes.Set("danger", destructive);

			bool hasPath = !string.IsNullOrEmpty(request.ExactPath);

			PathPanel.IsVisible = hasPath;

			if (hasPath)
			{
				PathCaption.Text = request.Severity == EConfirmationSeverity.Information
					? "Destination"
					: "Affected path";

				PathText.Text = request.ExactPath;
			}

			TypedPanel.IsVisible = request.RequireTypedPath;

			// Focus discipline: a destructive confirmation starts on Cancel, and a typed-path
			// confirmation starts in the field so the operator types rather than presses Enter.
			if (request.RequireTypedPath)
			{
				ConfirmButton.IsEnabled = false;

				TypedPath.TextChanged += (_, _) => ConfirmButton.IsEnabled = TypedPathMatches();

				Opened += (_, _) => TypedPath.Focus();
			}
			else
			{
				ConfirmButton.IsEnabled = request.Severity == EConfirmationSeverity.Information;

				Opened += (_, _) =>
				{
					if (request.Severity == EConfirmationSeverity.Information)
						ConfirmButton.Focus();
					else
						CancelButton.Focus();
				};
			}

			ConfirmButton.Click += (_, _) => Close(true);

			CancelButton.Click += (_, _) => Close(false);

			// Escape always cancels, including from inside the typed field.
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
		}

		private bool TypedPathMatches()
		{
			string typed = TypedPath.Text ?? string.Empty;

			if (string.IsNullOrWhiteSpace(typed) || string.IsNullOrEmpty(request.ExactPath))
				return false;

			// Exact means the same file: comparison follows the destination key rules the engine
			// and catalog use, so a differing separator style is still recognised as the same
			// path while a different name is not.
			return DestinationNormalizer.AreSame(typed, request.ExactPath);
		}

		private void OnCancelKeyDown(object? sender, KeyEventArgs e)
		{
			if (e.Key == Key.Enter || e.Key == Key.Escape)
			{
				e.Handled = true;

				Close(false);
			}
		}
	}
}
