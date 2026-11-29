using System;
using System.Collections.Generic;
using System.Threading.Tasks;

using HereticalSolutions.BeaverDamLoader.Models;
using HereticalSolutions.BeaverDamLoader.Services.Interaction;
using HereticalSolutions.BeaverDamLoader.ViewModels;

namespace HereticalSolutions.BeaverDamLoader.Tests.Support
{
	/// <summary>
	/// Scripted confirmation host. Records every request so a test can assert the exact wording
	/// and gating of destructive actions, and answers from a queue or a fixed default (spec 8,
	/// 10).
	/// </summary>
	public sealed class FakeConfirmationService : IConfirmationService
	{
		private readonly List<ConfirmationRequest> requests = new List<ConfirmationRequest>();

		private readonly Queue<bool> scripted = new Queue<bool>();

		/// <summary>Creates a host that approves everything by default.</summary>
		public FakeConfirmationService(bool defaultAnswer = true)
		{
			DefaultAnswer = defaultAnswer;
		}

		/// <summary>Answer used when no scripted answer remains.</summary>
		public bool DefaultAnswer { get; set; }

		/// <summary>Every request shown, in order.</summary>
		public IReadOnlyList<ConfirmationRequest> Requests => requests;

		/// <summary>The most recent request.</summary>
		public ConfirmationRequest Latest => requests.Count == 0
			? throw new InvalidOperationException("no confirmation was requested")
			: requests[requests.Count - 1];

		/// <summary>Queues an answer for the next request.</summary>
		public void Script(params bool[] answers)
		{
			foreach (bool answer in answers)
				scripted.Enqueue(answer);
		}

		/// <inheritdoc/>
		public Task<bool> ConfirmAsync(ConfirmationRequest request)
		{
			requests.Add(request ?? throw new ArgumentNullException(nameof(request)));

			// A typed-path confirmation is only meaningful if the request actually carries the
			// path the operator must reproduce.
			if (request.RequireTypedPath)
				AssertionHelper.IsNotEmpty(request.ExactPath, request.Title);

			return Task.FromResult(scripted.Count > 0 ? scripted.Dequeue() : DefaultAnswer);
		}
	}

	/// <summary>Pickers that return scripted paths without opening a dialog.</summary>
	public sealed class FakePickerService : IPickerService
	{
		/// <summary>Folders returned, in order. An empty slot means "cancelled".</summary>
		public List<string?> FolderAnswers { get; } = new List<string?>();

		/// <summary>Files returned, in order.</summary>
		public List<string?> FileAnswers { get; } = new List<string?>();

		/// <summary>Folders requested, in order.</summary>
		public List<string> FolderTitles { get; } = new List<string>();

		/// <summary>Initial directories offered to each folder request.</summary>
		public List<string?> InitialFolders { get; } = new List<string?>();

		/// <inheritdoc/>
		public Task<string?> PickFolderAsync(string? initialDirectory, string title)
		{
			FolderTitles.Add(title);

			InitialFolders.Add(initialDirectory);

			string? answer = FolderAnswers.Count > 0 ? FolderAnswers[0] : null;

			if (FolderAnswers.Count > 0)
				FolderAnswers.RemoveAt(0);

			return Task.FromResult(answer);
		}

		/// <inheritdoc/>
		public Task<string?> PickFileAsync(string? initialDirectory, string title, string filePattern)
		{
			string? answer = FileAnswers.Count > 0 ? FileAnswers[0] : null;

			if (FileAnswers.Count > 0)
				FileAnswers.RemoveAt(0);

			return Task.FromResult(answer);
		}
	}

	/// <summary>Records launch requests and returns scripted outcomes.</summary>
	public sealed class FakeLauncherService : ILauncherService
	{
		/// <summary>Files opened, in order.</summary>
		public List<string> OpenedFiles { get; } = new List<string>();

		/// <summary>Folders revealed, in order.</summary>
		public List<string> OpenedFolders { get; } = new List<string>();

		/// <summary>Outcome for every file open.</summary>
		public bool FileSucceeds { get; set; } = true;

		/// <summary>Outcome for every folder reveal.</summary>
		public bool FolderSucceeds { get; set; } = true;

		/// <inheritdoc/>
		public Task<LaunchOutcome> OpenFileAsync(string path)
		{
			OpenedFiles.Add(path);

			return Task.FromResult(FileSucceeds
				? LaunchOutcome.Ok("Opened the file.")
				: LaunchOutcome.Fail("The desktop could not open the target.", "no handler"));
		}

		/// <inheritdoc/>
		public Task<LaunchOutcome> OpenContainingFolderAsync(string path)
		{
			OpenedFolders.Add(path);

			return Task.FromResult(FolderSucceeds
				? LaunchOutcome.Ok("Opened the containing folder.")
				: LaunchOutcome.Fail("The desktop could not open the folder.", "no file manager"));
		}
	}

	/// <summary>Clipboard that records what it was asked to copy.</summary>
	public sealed class FakeClipboardService : IClipboardService
	{
		/// <summary>Every copied value, in order.</summary>
		public List<string> Copied { get; } = new List<string>();

		/// <summary>Latest copied value.</summary>
		public string? Last => Copied.Count > 0 ? Copied[Copied.Count - 1] : null;

		/// <summary>When false the clipboard refuses, and the UI must say so.</summary>
		public bool Accepts { get; set; } = true;

		/// <inheritdoc/>
		public Task<bool> TrySetTextAsync(string text)
		{
			if (!Accepts)
				return Task.FromResult(false);

			Copied.Add(text);

			return Task.FromResult(true);
		}
	}

	/// <summary>Theme service that records the accent requests instead of touching Pip-Boy.</summary>
	public sealed class FakeThemeService : IThemeService
	{
		/// <summary>Accents applied, in order.</summary>
		public List<EThemeColor> Applied { get; } = new List<EThemeColor>();

		/// <summary>Latest accent applied.</summary>
		public EThemeColor? Last => Applied.Count > 0 ? Applied[Applied.Count - 1] : (EThemeColor?)null;

		/// <inheritdoc/>
		public void Apply(EThemeColor color)
		{
			Applied.Add(color);
		}
	}

	/// <summary>
	/// Dialog host that fills in the sheet the way an operator would and reports accept or cancel,
	/// so shell behaviour is testable without a window manager.
	/// </summary>
	public sealed class FakeDialogOpener : IDialogOpener
	{
		private readonly Queue<bool> newDownloadAnswers = new Queue<bool>();

		private readonly Queue<bool> settingsAnswers = new Queue<bool>();

		/// <summary>Every new-download sheet handed to the host.</summary>
		public List<NewDownloadViewModel> NewDownloadSheets { get; } = new List<NewDownloadViewModel>();

		/// <summary>Every settings sheet handed to the host.</summary>
		public List<SettingsViewModel> SettingsSheets { get; } = new List<SettingsViewModel>();

		/// <summary>Scripted fill-in for the next new-download sheet.</summary>
		public Action<NewDownloadViewModel>? PopulateNewDownload { get; set; }

		/// <summary>Scripted fill-in for the next settings sheet.</summary>
		public Action<SettingsViewModel>? PopulateSettings { get; set; }

		/// <summary>Queues accept (true) or cancel (false) answers for new-download sheets.</summary>
		public void ScriptNewDownload(params bool[] answers)
		{
			foreach (bool answer in answers)
				newDownloadAnswers.Enqueue(answer);
		}

		/// <summary>Queues accept or cancel answers for settings sheets.</summary>
		public void ScriptSettings(params bool[] answers)
		{
			foreach (bool answer in answers)
				settingsAnswers.Enqueue(answer);
		}

		/// <inheritdoc/>
		public Task<bool> OpenNewDownloadAsync(NewDownloadViewModel viewModel)
		{
			NewDownloadSheets.Add(viewModel);

			PopulateNewDownload?.Invoke(viewModel);

			return Task.FromResult(newDownloadAnswers.Count > 0 ? newDownloadAnswers.Dequeue() : true);
		}

		/// <inheritdoc/>
		public Task<bool> OpenSettingsAsync(SettingsViewModel viewModel)
		{
			SettingsSheets.Add(viewModel);

			PopulateSettings?.Invoke(viewModel);

			return Task.FromResult(settingsAnswers.Count > 0 ? settingsAnswers.Dequeue() : true);
		}
	}

	/// <summary>Small assertion helper that keeps the fakes free of a test-framework dependency.</summary>
	public static class AssertionHelper
	{
		/// <summary>Throws when the value is null or blank, naming the context.</summary>
		public static void IsNotEmpty(string? value, string context)
		{
			if (string.IsNullOrWhiteSpace(value))
			{
				throw new InvalidOperationException(
					"'" + context + "' requires a non-empty path for a typed confirmation.");
			}
		}
	}
}
