using System;
using System.IO;

namespace HereticalSolutions.BeaverDamLoader.Services
{
	/// <summary>
	/// Normalizes destination paths into the key used for duplicate detection, correlation and
	/// catalog identity.
	/// </summary>
	/// <remarks>
	/// The engine guards active destinations with a case-insensitive dictionary
	/// (<c>TransferClient.activeDestinations</c>). The product uses the same conservative
	/// comparison so it can never allow two operations the engine would collide on, which also
	/// matches Windows' case-insensitive filesystem and is merely over-strict on Linux (spec 3.2).
	/// </remarks>
	public static class DestinationNormalizer
	{
		/// <summary>Comparer shared by every destination-key dictionary.</summary>
		public static StringComparer Comparer => StringComparer.OrdinalIgnoreCase;

		/// <summary>
		/// Produces the canonical key for a destination: full path, trimmed, ordinal
		/// case-insensitive comparable. Empty input yields an empty key.
		/// </summary>
		public static string Normalize(string? path)
		{
			if (string.IsNullOrWhiteSpace(path))
				return string.Empty;

			string trimmed = path.Trim();

			try
			{
				return Path.GetFullPath(trimmed);
			}
			catch (ArgumentException)
			{
				return trimmed;
			}
			catch (NotSupportedException)
			{
				return trimmed;
			}
		}

		/// <summary>True when both paths denote the same destination.</summary>
		public static bool AreSame(string? left, string? right)
		{
			return string.Equals(Normalize(left), Normalize(right), StringComparison.OrdinalIgnoreCase);
		}

		/// <summary>True when the path is absolute on this platform.</summary>
		public static bool IsAbsolutePath(string? path)
		{
			if (string.IsNullOrWhiteSpace(path))
				return false;

			return Path.IsPathRooted(path.Trim());
		}
	}
}
