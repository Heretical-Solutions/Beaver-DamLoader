using System;
using System.Threading.Tasks;

namespace HereticalSolutions.BeaverDamLoader.Services.Interaction
{
	/// <summary>
	/// Severity of a confirmation, which decides the accent and the icon-free label prefix.
	/// </summary>
	public enum EConfirmationSeverity
	{
		/// <summary>Ordinary decision.</summary>
		Information,

		/// <summary>Destructive: files may be lost.</summary>
		Danger,

		/// <summary>Irreversible: catalog data is removed.</summary>
		Destructive
	}

	/// <summary>
	/// A confirmation request. <see cref="ExactPath"/> is the path the operator must reproduce
	/// when <see cref="RequireTypedPath"/> is set, which is how explicit overwrite and local
	/// artifact deletion are gated (spec 3.3, 4.6).
	/// </summary>
	public sealed class ConfirmationRequest
	{
		/// <summary>Dialog title.</summary>
		public string Title { get; init; } = string.Empty;

		/// <summary>Body text explaining the consequence.</summary>
		public string Message { get; init; } = string.Empty;

		/// <summary>The exact path at stake, shown verbatim.</summary>
		public string? ExactPath { get; init; }

		/// <summary>True when the operator must type <see cref="ExactPath"/> to proceed.</summary>
		public bool RequireTypedPath { get; init; }

		/// <summary>Label for the confirming button.</summary>
		public string ConfirmLabel { get; init; } = "Confirm";

		/// <summary>Label for the cancelling button.</summary>
		public string CancelLabel { get; init; } = "Cancel";

		/// <summary>Visual and semantic severity.</summary>
		public EConfirmationSeverity Severity { get; init; } = EConfirmationSeverity.Information;
	}

	/// <summary>
	/// Presents confirmations to the operator. Abstracted so tests can script answers without a
	/// window (spec 8).
	/// </summary>
	public interface IConfirmationService
	{
		/// <summary>
		/// Asks the operator. Returns true only when they confirmed, and when a typed path was
		/// required it must match <see cref="ConfirmationRequest.ExactPath"/> exactly.
		/// </summary>
		Task<bool> ConfirmAsync(ConfirmationRequest request);
	}

	/// <summary>
	/// Folder and file selection. Abstracted so tests never open a real dialog.
	/// </summary>
	public interface IPickerService
	{
		/// <summary>Picks an existing directory, or null when cancelled.</summary>
		Task<string?> PickFolderAsync(string? initialDirectory, string title);

		/// <summary>Picks an existing file, or null when cancelled.</summary>
		Task<string?> PickFileAsync(string? initialDirectory, string title, string filePattern);
	}

	/// <summary>
	/// Opens files and folders with the desktop environment, and reveals a file's parent.
	/// </summary>
	public interface ILauncherService
	{
		/// <summary>Opens a file with its registered association.</summary>
		Task<LaunchOutcome> OpenFileAsync(string path);

		/// <summary>Reveals a file in its containing directory.</summary>
		Task<LaunchOutcome> OpenContainingFolderAsync(string path);
	}

	/// <summary>Result of a launch attempt.</summary>
	public sealed class LaunchOutcome
	{
		private LaunchOutcome(bool succeeded, string message, string? diagnostic)
		{
			Succeeded = succeeded;
			Message = message;
			Diagnostic = diagnostic;
		}

		/// <summary>True when the desktop accepted the request.</summary>
		public bool Succeeded { get; }

		/// <summary>Concise user-facing text.</summary>
		public string Message { get; }

		/// <summary>Copyable detail, when it failed.</summary>
		public string? Diagnostic { get; }

		/// <summary>A successful launch.</summary>
		public static LaunchOutcome Ok(string message)
		{
			return new LaunchOutcome(true, message, null);
		}

		/// <summary>A failed launch with diagnostic context.</summary>
		public static LaunchOutcome Fail(string message, string? diagnostic)
		{
			return new LaunchOutcome(false, message, diagnostic);
		}
	}

	/// <summary>Clipboard access, abstracted for deterministic tests.</summary>
	public interface IClipboardService
	{
		/// <summary>Copies text, reporting whether the clipboard accepted it.</summary>
		Task<bool> TrySetTextAsync(string text);
	}
}
