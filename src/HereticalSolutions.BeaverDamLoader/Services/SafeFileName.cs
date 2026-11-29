using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace HereticalSolutions.BeaverDamLoader.Services
{
	/// <summary>
	/// Derives and cleans filenames for new downloads (spec 3.1). Suggestions are always safe:
	/// invalid characters are replaced, traversal components are stripped, reserved Windows
	/// device names are defused, and an unusable result falls back to <c>download.bin</c>.
	/// </summary>
	public static class SafeFileName
	{
		/// <summary>Fallback name when nothing usable can be derived.</summary>
		public const string Fallback = "download.bin";

		/// <summary>Longest accepted filename.</summary>
		public const int MaxLength = 200;

		private static readonly string[] ReservedStems =
		{
			"CON", "PRN", "AUX", "NUL",
			"COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
			"LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
		};

		/// <summary>
		/// Suggests a usable filename from a URL. Uses the last non-empty path segment, with the
		/// query and fragment excluded, and never returns the fallback marker empty.
		/// </summary>
		public static string SuggestFromUrl(string? url)
		{
			if (string.IsNullOrWhiteSpace(url)
				|| !Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? parsed))
			{
				return Fallback;
			}

			string path = parsed.AbsolutePath;

			int slash = path.LastIndexOf('/');

			string segment = slash >= 0 ? path.Substring(slash + 1) : path;

			if (string.IsNullOrEmpty(segment))
				return Fallback;

			string unescaped;

			try
			{
				unescaped = Uri.UnescapeDataString(segment);
			}
			catch (Exception)
			{
				unescaped = segment;
			}

			return EnsureUsable(unescaped);
		}

		/// <summary>
		/// Characters rejected on <em>any</em> supported operating system. Using the union
		/// rather than the host's <c>Path.GetInvalidFileNameChars()</c> keeps one name
		/// behaving identically on Windows, Linux and macOS, so a download made on one system
		/// can still be moved to another.
		/// </summary>
		private const string InvalidCharacters = "<>:\"/\\|?*";

		/// <summary>
		/// Cleans a proposed name. Returns an empty string when nothing usable remains, so
		/// callers can distinguish "sanitized to nothing" from a real name.
		/// </summary>
		public static string Sanitize(string? proposed)
		{
			if (string.IsNullOrEmpty(proposed))
				return string.Empty;

			char[] hostInvalid = Path.GetInvalidFileNameChars();

			var builder = new StringBuilder(proposed.Length);

			foreach (char c in proposed)
			{
				// Control characters, DEL, the cross-platform reserved set, and anything the
				// host itself refuses all collapse to an underscore.
				if (c < ' ' || c == 0x7f
					|| InvalidCharacters.IndexOf(c) >= 0
					|| Array.IndexOf(hostInvalid, c) >= 0)
				{
					builder.Append('_');
				}
				else
				{
					builder.Append(c);
				}
			}

			string cleaned = builder.ToString()
				.Trim()
				.TrimStart('.')
				.TrimEnd('.', ' ');

			// Strip any residual directory component so a name can never escape its folder.
			int separator = cleaned.LastIndexOfAny(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar });

			if (separator >= 0)
				cleaned = cleaned.Substring(separator + 1);

			if (cleaned.Length > MaxLength)
				cleaned = TruncateKeepingExtension(cleaned, MaxLength);

			if (IsReservedDeviceName(cleaned))
				cleaned = "_" + cleaned;

			if (cleaned == "." || cleaned == "..")
				return string.Empty;

			return cleaned;
		}

		/// <summary>
		/// Cleans a proposed name and substitutes <see cref="Fallback"/> when unusable.
		/// </summary>
		public static string EnsureUsable(string? proposed)
		{
			string sanitized = Sanitize(proposed);

			return sanitized.Length == 0 ? Fallback : sanitized;
		}

		private static string TruncateKeepingExtension(string name, int maxLength)
		{
			string extension = Path.GetExtension(name);

			// Keep the extension unless it is itself unreasonable; a long extension is truncated
			// with the stem rather than dropped, so the name stays recognisable to the user.
			if (extension.Length > 0 && extension.Length <= 24)
			{
				int stemBudget = maxLength - extension.Length;

				string stem = name.Substring(0, name.Length - extension.Length);

				if (stem.Length > stemBudget)
					stem = stem.Substring(0, stemBudget);

				return stem + extension;
			}

			return name.Substring(0, maxLength);
		}

		private static bool IsReservedDeviceName(string name)
		{
			if (name.Length == 0)
				return false;

			string stem = Path.GetFileNameWithoutExtension(name);

			for (int i = 0; i < ReservedStems.Length; i++)
			{
				if (string.Equals(stem, ReservedStems[i], StringComparison.OrdinalIgnoreCase))
					return true;
			}

			return false;
		}
	}

	/// <summary>
	/// Chooses destination paths for new downloads without touching the filesystem for anything
	/// but existence inspection (spec 3.2, 3.3).
	/// </summary>
	public static class DownloadPathResolver
	{
		/// <summary>Highest collision suffix probed before giving up.</summary>
		public const int MaxCollisionProbes = 1000;

		/// <summary>Combines a directory and filename into a full path.</summary>
		public static string Combine(string directory, string fileName)
		{
			return Path.Combine(directory, fileName);
		}

		/// <summary>
		/// Returns <paramref name="fileName"/> when free, otherwise the first
		/// <c>name (n).ext</c> whose path does not exist on disk. Never creates anything.
		/// </summary>
		public static string SuggestUniquePath(string directory, string fileName)
		{
			string candidate = Combine(directory, fileName);

			if (!File.Exists(candidate))
				return candidate;

			string extension = Path.GetExtension(fileName);

			string stem = extension.Length > 0
				? fileName.Substring(0, fileName.Length - extension.Length)
				: fileName;

			for (int n = 1; n <= MaxCollisionProbes; n++)
			{
				string suffixed = string.Format(
					CultureInfo.InvariantCulture,
					"{0} ({1}){2}",
					stem,
					n,
					extension);

				candidate = Combine(directory, suffixed);

				if (!File.Exists(candidate))
					return candidate;
			}

			// Exhausted the numeric range; make the name unique by identity instead.
			return Combine(directory, stem + "-" + Guid.NewGuid().ToString("N") + extension);
		}

		/// <summary>True when something already occupies the exact destination path.</summary>
		public static bool DestinationOccupied(string destinationPath)
		{
			return File.Exists(destinationPath) || Directory.Exists(destinationPath);
		}
	}
}
