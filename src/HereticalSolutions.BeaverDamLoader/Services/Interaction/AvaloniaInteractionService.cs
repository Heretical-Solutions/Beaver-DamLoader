using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;

using Pipboy.Avalonia;

using HereticalSolutions.BeaverDamLoader.Models;
using HereticalSolutions.BeaverDamLoader.Views.Dialogs;

namespace HereticalSolutions.BeaverDamLoader.Services.Interaction
{
	/// <summary>
	/// Host-side interaction services backed by the real Avalonia window: storage pickers, the
	/// clipboard, and modal confirmations. Every entry point marshals onto the UI thread, so a
	/// command continuation on a pool thread cannot touch window state.
	/// </summary>
	public sealed class AvaloniaInteractionService : IPickerService, IConfirmationService, IClipboardService
	{
		/// <inheritdoc/>
		public Task<string?> PickFolderAsync(string? initialDirectory, string title)
		{
			return OnUiAsync(async () =>
			{
				IStorageProvider? storage = Owner()?.StorageProvider;

				if (storage == null)
					return null;

				var options = new FolderPickerOpenOptions
				{
					Title = title,

					AllowMultiple = false,

					SuggestedStartLocation = await StartFolderAsync(storage, initialDirectory)
				};

				var picked = await storage.OpenFolderPickerAsync(options);

				return picked.Count > 0 ? LocalPathOf(picked[0].Path) : null;
			});
		}

		/// <inheritdoc/>
		public Task<string?> PickFileAsync(string? initialDirectory, string title, string filePattern)
		{
			return OnUiAsync(async () =>
			{
				IStorageProvider? storage = Owner()?.StorageProvider;

				if (storage == null)
					return null;

				var options = new FilePickerOpenOptions
				{
					Title = title,

					AllowMultiple = false,

					FileTypeFilter = new FilePickerFileType[]
					{
						new("Supported") { Patterns = new[] { filePattern } },
						new("Any file") { Patterns = new[] { "*" } }
					},

					SuggestedStartLocation = await StartFolderAsync(storage, initialDirectory)
				};

				var picked = await storage.OpenFilePickerAsync(options);

				return picked.Count > 0 ? LocalPathOf(picked[0].Path) : null;
			});
		}

		/// <inheritdoc/>
		public Task<bool> ConfirmAsync(ConfirmationRequest request)
		{
			if (request == null)
				throw new ArgumentNullException(nameof(request));

			return OnUiAsync(async () =>
			{
				Window? owner = Owner();

				if (owner == null)
					return false;

				var dialog = new ConfirmDialog(request);

				return await dialog.ShowDialog<bool>(owner);
			});
		}

		/// <inheritdoc/>
		public Task<bool> TrySetTextAsync(string text)
		{
			return OnUiAsync(async () =>
			{
				IClipboard? clipboard = Owner()?.Clipboard;

				if (clipboard == null)
					return false;

				try
				{
					await clipboard.SetTextAsync(text);

					return true;
				}
				catch (Exception)
				{
					return false;
				}
			});
		}

		private static Window? Owner()
		{
			Application? app = Application.Current;

			if (app?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
				return desktop.MainWindow;

			return null;
		}

		/// <summary>
		/// Resolves a suggested start folder. A file path contributes its directory, because a
		/// storage picker only accepts a folder as its start location.
		/// </summary>
		private static async Task<IStorageFolder?> StartFolderAsync(
			IStorageProvider storage,
			string? path)
		{
			if (string.IsNullOrWhiteSpace(path))
				return null;

			string directory;

			if (Directory.Exists(path))
			{
				directory = path;
			}
			else if (File.Exists(path))
			{
				string? parent = Path.GetDirectoryName(path);

				if (string.IsNullOrEmpty(parent))
					return null;

				directory = parent;
			}
			else
			{
				return null;
			}

			try
			{
				return await storage.TryGetFolderFromPathAsync(directory);
			}
			catch (Exception)
			{
				return null;
			}
		}

		private static string? LocalPathOf(Uri? uri)
		{
			if (uri == null)
				return null;

			return uri.IsFile ? uri.LocalPath : uri.ToString();
		}

		private static Task<T> OnUiAsync<T>(Func<Task<T>> body)
		{
			if (Dispatcher.UIThread.CheckAccess())
				return body();

			return Dispatcher.UIThread.InvokeAsync(body);
		}
	}

	/// <summary>
	/// Applies the Pip-Boy primary colour. The theme stays the sole base theme; only its accent
	/// changes, so no control style is replaced.
	/// </summary>
	public interface IThemeService
	{
		/// <summary>Applies a primary colour.</summary>
		void Apply(EThemeColor color);
	}

	/// <summary>Pip-Boy backed theme service.</summary>
	public sealed class PipboyThemeService : IThemeService
	{
		/// <summary>Documented Pip-Boy phosphor accent.</summary>
		public static readonly Color PhosphorColor = Color.FromUInt32(0xFF15FF52);

		/// <summary>Documented Pip-Boy amber accent.</summary>
		public static readonly Color AmberColor = Color.FromUInt32(0xFFFFB000);

		/// <inheritdoc/>
		public void Apply(EThemeColor color)
		{
			PipboyThemeManager.Instance.SetPrimaryColor(Resolve(color));
		}

		/// <summary>
		/// Reads the accent from the live theme when the token exists, falling back to the
		/// documented literal so a theme that renames the token cannot break the switch.
		/// </summary>
		public static Color Resolve(EThemeColor color)
		{
			string key = color == EThemeColor.Amber ? "PipboyAmberColor" : "PipboyPhosphorColor";

			Color fallback = color == EThemeColor.Amber ? AmberColor : PhosphorColor;

			Application? app = Application.Current;

			if (app == null)
				return fallback;

			foreach (object item in app.Styles)
			{
				if (item is not Styles styles
					|| styles.GetType().FullName?.StartsWith("Pipboy.Avalonia", StringComparison.Ordinal) != true)
				{
					continue;
				}

				if (styles.Resources == null)
					continue;

				if (styles.Resources.TryGetValue(key, out object? value) && value is Color themed)
					return themed;
			}

			return fallback;
		}
	}
}
