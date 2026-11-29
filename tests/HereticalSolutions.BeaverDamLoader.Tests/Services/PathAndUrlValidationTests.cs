using System;
using System.IO;

using HereticalSolutions.BeaverDamLoader.Services;

using HereticalSolutions.BeaverDamLoader.Tests.Support;

using NUnit.Framework;

namespace HereticalSolutions.BeaverDamLoader.Tests.Services
{
	/// <summary>
	/// Destination, filename and URL validation tests: normalization, collision naming,
	/// duplicate-prevention keys and the overwrite policy surface (spec 3.1, 3.2, 3.3).
	/// </summary>
	[TestFixture]
	[Category("Unit")]
	public sealed class PathAndUrlValidationTests
	{
		private TempDirectory scratch = null!;

		[SetUp]
		public void SetUp()
		{
			scratch = new TempDirectory("paths");
		}

		[TearDown]
		public void TearDown()
		{
			scratch.Dispose();
		}

		// ------------------------------------------------------------
		// DestinationNormalizer
		// ------------------------------------------------------------

		[Test]
		public void Normalize_ProducesFullPath()
		{
			string normalized = DestinationNormalizer.Normalize("payload.bin");

			Assert.That(Path.IsPathRooted(normalized), Is.True);
		}

		[Test]
		public void Normalize_TrimsSurroundingWhitespace()
		{
			Assert.That(
				DestinationNormalizer.Normalize("  /artifacts/payload.bin  "),
				Is.EqualTo("/artifacts/payload.bin"));
		}

		[Test]
		public void Normalize_EmptyInput_YieldsEmptyKey()
		{
			Assert.That(DestinationNormalizer.Normalize(null), Is.Empty);
			Assert.That(DestinationNormalizer.Normalize("   "), Is.Empty);
		}

		[TestCase("/Artifacts/Payload.BIN", "/artifacts/payload.bin")]
		[TestCase("/artifacts/payload.bin", "/ARTIFACTS/PAYLOAD.BIN")]
		public void Comparison_IsCaseInsensitiveToMatchTheEngine(string left, string right)
		{
			// The engine guards active destinations with an ordinal case-insensitive
			// dictionary, so the product must treat the same names as one destination even
			// on a case-sensitive filesystem.
			Assert.That(DestinationNormalizer.AreSame(left, right), Is.True);

			Assert.That(
				DestinationNormalizer.Comparer.Equals(left, right),
				Is.True);
		}

		[TestCase("/artifacts/a.bin", "/artifacts/b.bin")]
		[TestCase("/artifacts/a.bin", "/artifacts/sub/a.bin")]
		public void DifferentDestinations_AreNotSame(string left, string right)
		{
			Assert.That(DestinationNormalizer.AreSame(left, right), Is.False);
		}

		[Test]
		public void DictionaryKey_CollapsesCaseVariants()
		{
			var keys = new System.Collections.Generic.HashSet<string>(DestinationNormalizer.Comparer);

			Assert.That(keys.Add(DestinationNormalizer.Normalize("/artifacts/payload.bin")), Is.True);
			Assert.That(keys.Add(DestinationNormalizer.Normalize("/ARTIFACTS/PAYLOAD.BIN")), Is.False);
		}

		[TestCase("/artifacts/payload.bin", true)]
		[TestCase("payload.bin", false)]
		[TestCase("", false)]
		[TestCase("   ", false)]
		[TestCase("https://example.test/a", false)]
		public void IsAbsolutePath_OnlyAcceptsRootedPaths(string path, bool expected)
		{
			Assert.That(DestinationNormalizer.IsAbsolutePath(path), Is.EqualTo(expected));
		}

		// ------------------------------------------------------------
		// SourceUrlValidator
		// ------------------------------------------------------------

		[TestCase("https://example.test/file.zip")]
		[TestCase("http://example.test/file.zip")]
		[TestCase("HTTPS://example.test/file.zip")]
		[TestCase("https://example.test/a/b/c.bin?query=1&other=2#fragment")]
		[TestCase("https://example.test:8443/file.zip")]
		[TestCase("  https://example.test/file.zip  ")]
		public void SupportedUrls_AreAccepted(string url)
		{
			string? error = SourceUrlValidator.TryValidate(url, out Uri? normalized);

			Assert.That(error, Is.Null);
			Assert.That(normalized, Is.Not.Null);
			Assert.That(SourceUrlValidator.IsSupported(url), Is.True);
		}

		[TestCase("file:///etc/passwd")]
		[TestCase("ftp://example.test/file.zip")]
		[TestCase("sftp://example.test/file.zip")]
		[TestCase("jar:https://example.test!/a")]
		[TestCase("gopher://example.test/1")]
		[TestCase("data:text/plain,hello")]
		public void UnsupportedSchemes_AreRejected(string url)
		{
			string? error = SourceUrlValidator.TryValidate(url, out Uri? normalized);

			Assert.That(error, Is.Not.Null, "expected rejection for " + url);
			Assert.That(error, Does.Contain("http:// and https://"));
			Assert.That(normalized, Is.Null);
		}

		[TestCase("")]
		[TestCase("   ")]
		[TestCase(null)]
		public void EmptyUrls_AreRejected(string? url)
		{
			Assert.That(SourceUrlValidator.TryValidate(url, out _), Is.Not.Null);
			Assert.That(SourceUrlValidator.IsSupported(url), Is.False);
		}

		[TestCase("/relative/path.bin")]
		[TestCase("example.test/file.zip")]
		[TestCase("not a url")]
		public void NonAbsoluteUrls_AreRejected(string url)
		{
			string? error = SourceUrlValidator.TryValidate(url, out _);

			Assert.That(error, Is.Not.Null);
		}

		// ------------------------------------------------------------
		// SafeFileName
		// ------------------------------------------------------------

		[TestCase("https://example.test/files/report.pdf", "report.pdf")]
		[TestCase("https://example.test/a/b/c/installer.exe", "installer.exe")]
		[TestCase("https://example.test/archive.tar.gz", "archive.tar.gz")]
		[TestCase("https://example.test/file.zip?token=abc#section", "file.zip")]
		[TestCase("https://example.test/big%20file.zip", "big file.zip")]
		[TestCase("https://example.test/a%20b.bin", "a b.bin")]
		[TestCase("https://example.test/100%.bin", "100%.bin")]
		[TestCase("https://example.test/r%C3%A9sum%C3%A9.bin", "résumé.bin")]
		public void SuggestedNames_ComeFromTheLastPathSegment(string url, string expected)
		{
			Assert.That(SafeFileName.SuggestFromUrl(url), Is.EqualTo(expected));
		}

		[TestCase("https://example.test/")]
		[TestCase("https://example.test")]
		[TestCase("https://example.test/dir/")]
		[TestCase("not a url")]
		[TestCase("")]
		[TestCase(null)]
		public void UnusableUrls_FallBackToDownloadBin(string? url)
		{
			Assert.That(SafeFileName.SuggestFromUrl(url), Is.EqualTo(SafeFileName.Fallback));
			Assert.That(SafeFileName.Fallback, Is.EqualTo("download.bin"));
		}

		[TestCase("a<b>c:d\"e|f?.txt", "a_b_c_d_e_f_.txt")]
		[TestCase("trail...dots...", "trail...dots")]
		[TestCase("  spaced  ", "spaced")]
		[TestCase("ok-name_1.2.bin", "ok-name_1.2.bin")]
		public void Sanitize_ReplacesOrTrimsUnsafeCharacters(string proposed, string expected)
		{
			Assert.That(SafeFileName.Sanitize(proposed), Is.EqualTo(expected));
		}

		[TestCase("..")]
		[TestCase(".")]
		[TestCase("...")]
		public void Sanitize_StripsTraversalAndControlOnlyNames(string proposed)
		{
			Assert.That(SafeFileName.Sanitize(proposed), Is.Empty);
			Assert.That(SafeFileName.EnsureUsable(proposed), Is.EqualTo(SafeFileName.Fallback));
		}

		[TestCase("a\u0001b", "a_b")]
		[TestCase("\u0001\u0002", "__")]
		[TestCase("del\u007fchar", "del_char")]
		public void ControlCharacters_BecomeUnderscores(string proposed, string expected)
		{
			Assert.That(SafeFileName.Sanitize(proposed), Is.EqualTo(expected));
		}

		[TestCase("CON")]
		[TestCase("con.txt")]
		[TestCase("LPT9")]
		[TestCase("AUX.log")]
		[TestCase("nul")]
		public void ReservedWindowsDeviceNames_AreDefused(string proposed)
		{
			string sanitized = SafeFileName.Sanitize(proposed);

			Assert.That(sanitized, Does.StartWith("_"));
			Assert.That(
				Path.GetFileNameWithoutExtension(sanitized).TrimStart('_'),
				Is.EqualTo(Path.GetFileNameWithoutExtension(proposed)));
		}

		[TestCase("COM1")]
		[TestCase("C:\\windows\\system32\\drivers\\etc\\hosts")]
		[TestCase("../../etc/passwd")]
		public void DirectoryComponentsAndDevices_DoNotSurviveSanitization(string proposed)
		{
			string sanitized = SafeFileName.Sanitize(proposed);

			Assert.That(sanitized, Does.Not.Contain('/'));
			Assert.That(sanitized, Does.Not.Contain('\\'));
			Assert.That(sanitized.Length, Is.LessThanOrEqualTo(SafeFileName.MaxLength));
		}

		[Test]
		public void OverlongNames_TruncateWhileKeepingTheExtension()
		{
			string proposed = new string('n', 400) + ".zip";

			string sanitized = SafeFileName.Sanitize(proposed);

			Assert.That(sanitized.Length, Is.EqualTo(SafeFileName.MaxLength));
			Assert.That(sanitized, Does.EndWith(".zip"));
		}

		// ------------------------------------------------------------
		// DownloadPathResolver
		// ------------------------------------------------------------

		[Test]
		public void FreeDestination_IsReturnedUnchanged()
		{
			string directory = scratch.Root;

			string suggested = DownloadPathResolver.SuggestUniquePath(directory, "payload.bin");

			Assert.That(suggested, Is.EqualTo(Path.Combine(directory, "payload.bin")));
			Assert.That(File.Exists(suggested), Is.False, "resolution must not create files");
		}

		[Test]
		public void OccupiedDestination_PrefersTheNumberedSuffix()
		{
			string directory = scratch.Root;

			string first = Path.Combine(directory, "payload.bin");

			File.WriteAllBytes(first, new byte[] { 1 });

			string suggested = DownloadPathResolver.SuggestUniquePath(directory, "payload.bin");

			Assert.That(Path.GetFileName(suggested), Is.EqualTo("payload (1).bin"));
			Assert.That(File.Exists(suggested), Is.False);
		}

		[Test]
		public void SeveralOccupiedVariants_SkipToTheFirstFreeSuffix()
		{
			string directory = scratch.Root;

			File.WriteAllBytes(Path.Combine(directory, "data.bin"), Array.Empty<byte>());
			File.WriteAllBytes(Path.Combine(directory, "data (1).bin"), Array.Empty<byte>());
			File.WriteAllBytes(Path.Combine(directory, "data (2).bin"), Array.Empty<byte>());

			string suggested = DownloadPathResolver.SuggestUniquePath(directory, "data.bin");

			Assert.That(Path.GetFileName(suggested), Is.EqualTo("data (3).bin"));
		}

		[Test]
		public void ExtensionlessNames_StillGetANumberedSuffix()
		{
			string directory = scratch.Root;

			File.WriteAllBytes(Path.Combine(directory, "Makefile"), Array.Empty<byte>());

			string suggested = DownloadPathResolver.SuggestUniquePath(directory, "Makefile");

			Assert.That(Path.GetFileName(suggested), Is.EqualTo("Makefile (1)"));
		}

		[Test]
		public void MultiDotExtensions_KeepTheirFullSuffix()
		{
			string directory = scratch.Root;

			File.WriteAllBytes(Path.Combine(directory, "archive.tar.gz"), Array.Empty<byte>());

			string suggested = DownloadPathResolver.SuggestUniquePath(directory, "archive.tar.gz");

			Assert.That(Path.GetFileName(suggested), Is.EqualTo("archive.tar (1).gz"));
		}

		[Test]
		public void Resolution_NeverTouchesTheDestination()
		{
			string directory = scratch.Root;

			string target = Path.Combine(directory, "untouched.bin");

			DownloadPathResolver.SuggestUniquePath(directory, "untouched.bin");

			Assert.That(File.Exists(target), Is.False);
			Assert.That(DownloadPathResolver.DestinationOccupied(target), Is.False);

			File.WriteAllBytes(target, new byte[] { 9 });

			Assert.That(DownloadPathResolver.DestinationOccupied(target), Is.True);
		}
	}
}
