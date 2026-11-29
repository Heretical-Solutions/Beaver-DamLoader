using System;
using System.Collections.Generic;
using System.Linq;

using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;

using HereticalSolutions.BeaverDamLoader.Models;
using HereticalSolutions.BeaverDamLoader.Services;
using HereticalSolutions.BeaverDamLoader.Services.Interaction;
using HereticalSolutions.BeaverDamLoader.ViewModels;

using HereticalSolutions.Networking.FileTransfer;

namespace HereticalSolutions.BeaverDamLoader.Views.Dialogs
{
	/// <summary>
	/// The settings sheet. It edits a <see cref="SettingsViewModel"/> and reports whether the
	/// operator asked to apply; persistence and the engine idle gate belong to the shell and the
	/// coordinator (spec 8).
	/// </summary>
	public partial class SettingsDialog : Window
	{
		private readonly SettingsViewModel model;

		private readonly IPickerService picker;

		private readonly List<string> errors = new List<string>();

		private bool seeding;

		/// <summary>
		/// Creates an unbound sheet. Avalonia's runtime XAML loader requires a public
		/// parameterless constructor on every code-backed view; the bound constructor below is
		/// what the dialog host actually uses.
		/// </summary>
		public SettingsDialog()
		{
			InitializeComponent();

			model = new SettingsViewModel(AppSettings.CreateDefault());

			picker = null!;
		}

		/// <summary>Creates the sheet.</summary>
		public SettingsDialog(SettingsViewModel model, IPickerService picker)
		{
			InitializeComponent();

			this.model = model ?? throw new ArgumentNullException(nameof(model));
			this.picker = picker ?? throw new ArgumentNullException(nameof(picker));

			DataContext = model;

			BuildStartupPolicy();

			BuildTheme();

			BuildEngineControls();

			BrowseButton.Click += async (_, _) =>
			{
				string? folder = await picker.PickFolderAsync(
					model.DefaultDownloadDirectory,
					"Choose the default download folder");

				if (!string.IsNullOrEmpty(folder))
					model.DefaultDownloadDirectory = folder;
			};

			ResetButton.Click += (_, _) =>
			{
				model.ResetEngineToDefaults();

				PushModelToControls();

				RefreshValidity();
			};

			CancelButton.Click += (_, _) => Close(false);

			ApplyButton.Click += (_, _) =>
			{
				if (model.IsValid)
					Close(true);
				else
					RefreshValidity();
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
				PushModelToControls();

				RefreshValidity();

				DirectoryBox.Focus();
			};
		}

		/// <summary>
		/// The validation messages currently shown. The list instance is stable, so callers
		/// observe updates without a change notification.
		/// </summary>
		public IReadOnlyList<string> ShownErrors => errors;

		private static int Value(NumericUpDown box)
		{
			return (int)(box.Value ?? decimal.Zero);
		}

		private static void Clamp(NumericUpDown box, int minimum, int maximum, int step)
		{
			box.Minimum = minimum;
			box.Maximum = maximum;
			box.Increment = step;
			box.AllowSpin = true;
		}

		private void BuildStartupPolicy()
		{
			StartupPolicyPanel.Children.Clear();

			foreach (EStartupResumePolicy policy in Enum.GetValues<EStartupResumePolicy>())
			{
				var radio = new RadioButton
				{
					Content = SettingsViewModel.StartupPolicyLabel(policy),
					GroupName = "startup-policy",
					Tag = policy,
					IsChecked = policy == model.StartupResumePolicy,
					FontFamily = FontFamily
				};

				radio.IsCheckedChanged += (_, _) =>
				{
					if (radio.IsChecked == true && radio.Tag is EStartupResumePolicy chosen)
						model.StartupResumePolicy = chosen;
				};

				StartupPolicyPanel.Children.Add(radio);
			}
		}

		private void BuildTheme()
		{
			ThemePanel.Children.Clear();

			foreach (EThemeColor color in Enum.GetValues<EThemeColor>())
			{
				var radio = new RadioButton
				{
					Content = color == EThemeColor.Amber ? "Amber" : "Phosphor green",
					GroupName = "theme-color",
					Tag = color,
					IsChecked = color == model.ThemeColor,
					FontFamily = FontFamily
				};

				radio.IsCheckedChanged += (_, _) =>
				{
					if (radio.IsChecked == true && radio.Tag is EThemeColor chosen)
						model.ThemeColor = chosen;
				};

				ThemePanel.Children.Add(radio);
			}
		}

		private void BuildEngineControls()
		{
			Clamp(ChunkSizeBox, EngineSettings.MinChunkSizeBytes, EngineSettings.MaxChunkSizeBytes, 1024 * 1024);
			Clamp(ChannelsBox, EngineSettings.MinMaxChannels, EngineSettings.MaxMaxChannels, 1);
			Clamp(IoBufferBox, EngineSettings.MinIoBufferSize, EngineSettings.MaxIoBufferSize, 1024 * 1024);
			Clamp(RetriesBox, 0, EngineSettings.MaxMaxChunkRetries, 1);
			Clamp(RetryDelayBox, 0, EngineSettings.MaxMaxRetryDelayMs, 1000);
			Clamp(ConnectTimeoutBox, EngineSettings.MinConnectTimeoutMs, EngineSettings.MaxConnectTimeoutMs, 500);
			Clamp(CheckpointIntervalBox, 0, EngineSettings.MaxCheckpointMinIntervalMs, 50);

			ChecksumBox.ItemsSource = new[]
			{
				Versions.Label(EChecksumType.Sha256),
				Versions.Label(EChecksumType.Md5),
				Versions.Label(EChecksumType.Sha1),
				Versions.Label(EChecksumType.None)
			};

			UserAgentBox.TextChanged += (_, _) =>
			{
				if (!seeding)
					model.UserAgent = UserAgentBox.Text ?? string.Empty;
			};

			StreamFallbackBox.IsCheckedChanged += (_, _) =>
			{
				if (!seeding)
					model.AllowStreamFallback = StreamFallbackBox.IsChecked == true;
			};

			CheckpointsBox.IsCheckedChanged += (_, _) =>
			{
				if (seeding)
					return;

				model.WriteCheckpoints = CheckpointsBox.IsChecked == true;

				RefreshWarning();
			};

			foreach (NumericUpDown box in new[]
			{
				ChunkSizeBox, ChannelsBox, IoBufferBox, RetriesBox,
				RetryDelayBox, ConnectTimeoutBox, CheckpointIntervalBox
			})
			{
				box.ValueChanged += (_, _) => PullEngineValues();
			}

			ChecksumBox.SelectionChanged += (_, _) =>
			{
				model.ChecksumAlgorithm = AlgorithmAt(ChecksumBox.SelectedIndex);

				RefreshValidity();
			};
		}

		private void PullEngineValues()
		{
			// While the dialog seeds itself from the model the boxes still hold their previous
			// values, so pulling would overwrite the model with defaults and disable Apply.
			if (seeding)
				return;

			model.ChunkSizeBytes = Value(ChunkSizeBox);
			model.MaxChannels = Value(ChannelsBox);
			model.IoBufferSize = Value(IoBufferBox);
			model.MaxChunkRetries = Value(RetriesBox);
			model.MaxRetryDelayMs = Value(RetryDelayBox);
			model.ConnectTimeoutMs = Value(ConnectTimeoutBox);
			model.CheckpointMinIntervalMs = Value(CheckpointIntervalBox);

			RefreshValidity();
		}

		private void PushModelToControls()
		{
			seeding = true;

			ChunkSizeBox.Value = model.ChunkSizeBytes;
			ChannelsBox.Value = model.MaxChannels;
			IoBufferBox.Value = model.IoBufferSize;
			RetriesBox.Value = model.MaxChunkRetries;
			RetryDelayBox.Value = model.MaxRetryDelayMs;
			ConnectTimeoutBox.Value = model.ConnectTimeoutMs;
			CheckpointIntervalBox.Value = model.CheckpointMinIntervalMs;
			UserAgentBox.Text = model.UserAgent;
			StreamFallbackBox.IsChecked = model.AllowStreamFallback;
			CheckpointsBox.IsChecked = model.WriteCheckpoints;
			ChecksumBox.SelectedIndex = IndexOfAlgorithm(model.ChecksumAlgorithm);
			DirectoryBox.Text = model.DefaultDownloadDirectory;

			seeding = false;

			RefreshWarning();
		}

		private void RefreshWarning()
		{
			WarningPanel.IsVisible = model.ShowCheckpointWarning;

			WarningText.Text = model.CheckpointWarning;
		}

		private void RefreshValidity()
		{
			errors.Clear();

			errors.AddRange(model.Validate());

			ErrorList.ItemsSource = errors;

			ApplyButton.IsEnabled = errors.Count == 0;

			RefreshWarning();
		}

		private static EChecksumType AlgorithmAt(int index)
		{
			return index switch
			{
				1 => EChecksumType.Md5,
				2 => EChecksumType.Sha1,
				3 => EChecksumType.None,
				_ => EChecksumType.Sha256
			};
		}

		private static int IndexOfAlgorithm(EChecksumType type)
		{
			return type switch
			{
				EChecksumType.Md5 => 1,
				EChecksumType.Sha1 => 2,
				EChecksumType.None => 3,
				_ => 0
			};
		}

		private static class Versions
		{
			public static string Label(EChecksumType type)
			{
				return type switch
				{
					EChecksumType.Sha256 => "SHA-256",
					EChecksumType.Md5 => "MD5",
					EChecksumType.Sha1 => "SHA-1",
					_ => "None (skip verification)"
				};
			}
		}
	}
}
