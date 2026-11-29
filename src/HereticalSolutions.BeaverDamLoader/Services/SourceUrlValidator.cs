using System;

namespace HereticalSolutions.BeaverDamLoader.Services
{
	/// <summary>
	/// Validates source URLs for the built-in engine (spec 3.1). Only absolute HTTP(S) URLs are
	/// accepted; anything else is rejected before the destination is touched.
	/// </summary>
	public static class SourceUrlValidator
	{
		/// <summary>True when the text is an absolute http or https URL.</summary>
		public static bool IsSupported(string? url)
		{
			return TryValidate(url, out _) == null;
		}

		/// <summary>
		/// Returns a user-facing reason, or null when the URL is acceptable.
		/// </summary>
		public static string? TryValidate(string? url, out Uri? normalized)
		{
			normalized = null;

			if (string.IsNullOrWhiteSpace(url))
				return "Enter a download URL.";

			string trimmed = url.Trim();

			if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? parsed))
				return "The URL must be absolute, for example https://example.com/file.zip.";

			if (!IsHttpOrHttps(parsed))
			{
				return "Only http:// and https:// URLs are supported. Got '" +
					parsed.Scheme + "://'.";
			}

			if (string.IsNullOrEmpty(parsed.Host))
				return "The URL has no host.";

			normalized = parsed;

			return null;
		}

		/// <summary>True when the URI uses the http or https scheme.</summary>
		public static bool IsHttpOrHttps(Uri uri)
		{
			return uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps;
		}
	}
}
