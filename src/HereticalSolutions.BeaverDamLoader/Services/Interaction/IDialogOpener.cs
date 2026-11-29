using System.Threading.Tasks;

using HereticalSolutions.BeaverDamLoader.ViewModels;

namespace HereticalSolutions.BeaverDamLoader.Services.Interaction
{
	/// <summary>
	/// Shows the new-download and settings sheets and reports whether the operator accepted.
	/// Abstracted so headless tests can drive both dialogs without a window manager (spec 8).
	/// </summary>
	public interface IDialogOpener
	{
		/// <summary>Edits a new download. Returns true when the operator asked to start it.</summary>
		Task<bool> OpenNewDownloadAsync(NewDownloadViewModel viewModel);

		/// <summary>Edits settings. Returns true when the operator asked to apply them.</summary>
		Task<bool> OpenSettingsAsync(SettingsViewModel viewModel);
	}
}
