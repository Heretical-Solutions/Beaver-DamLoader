using System;
using System.Globalization;
using System.IO;
using System.Linq;

using CommunityToolkit.Mvvm.ComponentModel;

using HereticalSolutions.BeaverDamLoader.Models;
using HereticalSolutions.BeaverDamLoader.Services;
using HereticalSolutions.BeaverDamLoader.Services.Interaction;

using HereticalSolutions.Networking.FileTransfer;

namespace HereticalSolutions.BeaverDamLoader.ViewModels
{
	/// <summary>
	/// The new-download dialog (design 5.3, spec 3.1–3.3). Nothing is created or touched until
	/// every field validates and the operator confirms, and an occupied destination requires an
	/// explicit exact-path confirmation rather than a silent overwrite.
	/// </summary>
	public sealed partial class NewDownloadViewModel : ObservableObject
	{
		private readonly IDownloadService? downloads;

		private readonly string? defaultDirectory;

		private bool suppressSuggestion;

		/// <summary>
		/// Creates an unbound sheet, for the runtime XAML loader and the designer. Validation and
		/// the safe-name suggestion work without a service; only the busy-destination check needs
		/// one, and it reports "not busy" when there is none to ask.
		/// </summary>
		public NewDownloadViewModel()
			: this(null, AppSettings.CreateDefault())
		{
		}

		/// <summary>Creates the dialog.</summary>
		public NewDownloadViewModel(IDownloadService? downloads, AppSettings settings)
		{
			this.downloads = downloads;

			defaultDirectory = string.IsNullOrWhiteSpace(settings.DefaultDownloadDirectory)
				? Environment.CurrentDirectory
				: settings.DefaultDownloadDirectory;

			AllowStreamFallback = settings.Engine.AllowStreamFallback;

			ChecksumAlgorithm = settings.Engine.ChecksumType;

			Directory = defaultDirectory;

			Filename = SafeFileName.Fallback;
		}

		/// <summary>Source URL.</summary>
		[ObservableProperty]
		public partial string Url { get; set; } = string.Empty;

		/// <summary>Destination folder.</summary>
		[ObservableProperty]
		public partial string Directory { get; set; }

		/// <summary>Filename within the destination folder.</summary>
		[ObservableProperty]
		public partial string Filename { get; set; }

		/// <summary>Optional expected checksum digest.</summary>
		[ObservableProperty]
		public partial string ExpectedChecksum { get; set; } = string.Empty;

		/// <summary>Checksum algorithm; SHA-256 is the default.</summary>
		[ObservableProperty]
		public partial EChecksumType ChecksumAlgorithm { get; set; } = EChecksumType.Sha256;

		/// <summary>Whether this download may fall back to the whole-body stream pipeline.</summary>
		[ObservableProperty]
		public partial bool AllowStreamFallback { get; set; } = true;

		/// <summary>The full destination path, composed from folder and filename.</summary>
		public string FullPath => string.IsNullOrEmpty(Filename)
			? Directory
			: Path.Combine(Directory, Filename);

		/// <summary>The path that would be used if the operator accepts the safe suggestion.</summary>
		public string SuggestedFullPath => DownloadPathResolver.SuggestUniquePath(Directory, Filename);

		/// <summary>True when something already occupies the exact destination.</summary>
		public bool DestinationExists => DownloadPathResolver.DestinationOccupied(FullPath);

		/// <summary>True when an active or pending operation already owns the destination.</summary>
		public bool DestinationBusy => downloads != null && downloads.Entries.Any(
			e => DestinationNormalizer.AreSame(e.Record.DestinationPath, FullPath)
				&& (e.Presentation.OccupiesDestination
					|| DownloadLifecycle.IsLiveState(e.Record.LastKnownLifecycle)));

		/// <summary>Available algorithms, ordered as the design presents them.</summary>
		public static EChecksumType[] Algorithms { get; } =
		{
			EChecksumType.Sha256,
			EChecksumType.Md5,
			EChecksumType.Sha1,
			EChecksumType.None
		};

		/// <summary>Label for an algorithm choice.</summary>
		public static string AlgorithmLabel(EChecksumType type)
		{
			return type switch
			{
				EChecksumType.Sha256 => "SHA-256",
				EChecksumType.Md5 => "MD5",
				EChecksumType.Sha1 => "SHA-1",
				_ => "None (skip verification)"
			};
		}

		/// <summary>
		/// A URL edit re-suggests the filename, so the suggestion cannot be missed by a host that
		/// sets the URL programmatically. <see cref="SuppressSuggestion"/> lets the view pre-fill
		/// a name without fighting the auto-suggestion.
		/// </summary>
		partial void OnUrlChanged(string value)
		{
			SuggestFilenameFromUrl();
		}

		/// <summary>Stops the URL handler overwriting a name the operator chose.</summary>
		public bool SuppressSuggestion
		{
			get => suppressSuggestion;
			set => suppressSuggestion = value;
		}

		partial void OnDirectoryChanged(string value) => RaiseDestinationDerived();

		partial void OnFilenameChanged(string value) => RaiseDestinationDerived();

		/// <summary>
		/// Raises everything composed from folder and filename, so the occupied-destination
		/// warning and the safe-name suggestion track edits instead of going stale.
		/// </summary>
		private void RaiseDestinationDerived()
		{
			OnPropertyChanged(nameof(FullPath));
			OnPropertyChanged(nameof(SuggestedFullPath));
			OnPropertyChanged(nameof(DestinationExists));
			OnPropertyChanged(nameof(DestinationBusy));
			OnPropertyChanged(nameof(SafeAlternativeName));
		}

		/// <summary>Derives and sanitizes a filename suggestion from the current URL.</summary>
		public void SuggestFilenameFromUrl()
		{
			if (suppressSuggestion)
				return;

			string suggested = SafeFileName.SuggestFromUrl(Url);

			suppressSuggestion = true;

			try
			{
				Filename = suggested;
			}
			finally
			{
				suppressSuggestion = false;
			}
		}

		/// <summary>Validates every field, returning one message per problem.</summary>
		public System.Collections.Generic.IReadOnlyList<string> Validate()
		{
			var errors = new System.Collections.Generic.List<string>();

			string? urlError = SourceUrlValidator.TryValidate(Url, out _);

			if (urlError != null)
				errors.Add(urlError);

			if (string.IsNullOrWhiteSpace(Directory))
				errors.Add("Choose a destination folder.");
			else if (!DestinationNormalizer.IsAbsolutePath(Directory))
				errors.Add("The destination folder must be an absolute path.");

			if (string.IsNullOrWhiteSpace(Filename))
				errors.Add("Enter a filename, or leave the suggestion.");
			else if (!string.Equals(Filename, SafeFileName.Sanitize(Filename), StringComparison.Ordinal))
				errors.Add("The filename contains characters that are not allowed.");

			// The checksum is optional (spec 3.1): an empty digest simply requests no
			// verification rather than an error. A supplied digest must match the algorithm.
			string digest = ExpectedChecksum.Trim();

			if (digest.Length > 0 && !IsHexOfLength(digest, DigestLength(ChecksumAlgorithm)))
			{
				errors.Add(
					AlgorithmLabel(ChecksumAlgorithm) + " needs " +
					DigestLength(ChecksumAlgorithm).ToString(CultureInfo.InvariantCulture) +
					" hexadecimal characters, or leave the digest empty to skip verification.");
			}

			return errors;
		}

		/// <summary>True when <see cref="Validate"/> reports nothing.</summary>
		public bool IsValid => Validate().Count == 0;

		/// <summary>Builds the request the coordinator will validate again.</summary>
		public NewDownloadRequest BuildRequest()
		{
			string digest = ExpectedChecksum.Trim();

			return new NewDownloadRequest
			{
				Url = Url.Trim(),
				DestinationPath = DestinationNormalizer.Normalize(FullPath),
				DisplayName = Filename,
				ExpectedChecksum = ChecksumAlgorithm == EChecksumType.None || digest.Length == 0
					? null
					: digest.ToLowerInvariant(),
				ChecksumType = ChecksumAlgorithm,
				AllowStreamFallback = AllowStreamFallback
			};
		}

		/// <summary>The confirmation the shell must obtain before an explicit overwrite.</summary>
		public ConfirmationRequest OverwriteConfirmation()
		{
			return new ConfirmationRequest
			{
				Title = "Destination already exists",
				Message = "Something already occupies this exact path. Downloading here replaces " +
					"it and the existing content cannot be recovered.",
				ExactPath = FullPath,
				RequireTypedPath = true,
				ConfirmLabel = "Overwrite",
				Severity = EConfirmationSeverity.Destructive
			};
		}

		/// <summary>The safe name suggestion the operator can accept instead of overwriting.</summary>
		public string SafeAlternativeName => Path.GetFileName(SuggestedFullPath);

		/// <summary>Accepts the safe suggested name.</summary>
		public void AcceptSafeName()
		{
			Filename = SafeAlternativeName;
		}

		private static int DigestLength(EChecksumType type)
		{
			return type switch
			{
				EChecksumType.Md5 => 32,
				EChecksumType.Sha1 => 40,
				EChecksumType.Sha256 => 64,
				_ => 0
			};
		}

		private static bool IsHexOfLength(string value, int expected)
		{
			if (value.Length != expected)
				return false;

			foreach (char c in value)
			{
				bool hex = (c >= '0' && c <= '9')
					|| (c >= 'a' && c <= 'f')
					|| (c >= 'A' && c <= 'F');

				if (!hex)
					return false;
			}

			return true;
		}
	}
}
