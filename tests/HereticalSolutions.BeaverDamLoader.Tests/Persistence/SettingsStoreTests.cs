using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using HereticalSolutions.BeaverDamLoader.Models;
using HereticalSolutions.BeaverDamLoader.Persistence;

using HereticalSolutions.BeaverDamLoader.Tests.Support;

using NUnit.Framework;

namespace HereticalSolutions.BeaverDamLoader.Tests.Persistence
{
	/// <summary>
	/// Settings store tests: defaults, round-trips, unknown-field tolerance, corrupt recovery
	/// with preserved evidence, and unsupported-schema preservation (spec 4.4, 4.5).
	/// </summary>
	[TestFixture]
	[Category("Unit")]
	public sealed class SettingsStoreTests
	{
		private TempDirectory scratch = null!;

		private IAppDataRoots roots = null!;

		[SetUp]
		public void SetUp()
		{
			scratch = new TempDirectory("settings");

			roots = AppDataRoots.ForDirectory(scratch.Root);
		}

		[TearDown]
		public void TearDown()
		{
			scratch.Dispose();
		}

		[Test]
		public void Load_WhenAbsent_ReportsDefaultsAndWritesNothing()
		{
			var store = new LocalSettingsStore(roots);

			SettingsLoadResult result = store.Load();

			Assert.That(result.Outcome, Is.EqualTo(ESettingsLoadOutcome.Defaults));
			Assert.That(result.Settings.StartupResumePolicy, Is.EqualTo(EStartupResumePolicy.Manual));
			Assert.That(result.Settings.ThemeColor, Is.EqualTo(EThemeColor.Phosphor));
			Assert.That(result.Settings.SelectedFilter, Is.EqualTo(ECatalogFilter.All));
			Assert.That(result.Settings.SortPreference, Is.EqualTo(ECatalogSort.RecentUpdate));
			Assert.That(File.Exists(roots.SettingsPath), Is.False);
		}

		[Test]
		public void Save_ThenLoad_RoundTripsEveryField()
		{
			var store = new LocalSettingsStore(roots);

			store.Load();

			AppSettings settings = AppSettings.CreateDefault();

			settings.DefaultDownloadDirectory = scratch.Combine("downloads");
			settings.StartupResumePolicy = EStartupResumePolicy.AutomaticResumable;
			settings.ThemeColor = EThemeColor.Amber;
			settings.SelectedFilter = ECatalogFilter.Paused;
			settings.SortPreference = ECatalogSort.Size;

			settings.Engine.ChunkSizeBytes = 8 * 1024 * 1024;
			settings.Engine.MaxChannels = 7;
			settings.Engine.IoBufferSize = 256 * 1024;
			settings.Engine.MaxChunkRetries = 9;
			settings.Engine.MaxRetryDelayMs = 45_000;
			settings.Engine.ConnectTimeoutMs = 20_000;
			settings.Engine.AllowStreamFallback = false;
			settings.Engine.WriteCheckpoints = false;
			settings.Engine.CheckpointMinIntervalMs = 750;
			settings.Engine.UserAgent = "BeaverDamLoader/0.1";
			settings.Engine.ChecksumType = HereticalSolutions.Networking.FileTransfer.EChecksumType.Md5;

			store.Save(settings);

			SettingsLoadResult reloaded = new LocalSettingsStore(roots).Load();

			Assert.That(reloaded.Outcome, Is.EqualTo(ESettingsLoadOutcome.Ok));

			AppSettings restored = reloaded.Settings;

			Assert.That(restored.DefaultDownloadDirectory, Is.EqualTo(settings.DefaultDownloadDirectory));
			Assert.That(restored.StartupResumePolicy, Is.EqualTo(EStartupResumePolicy.AutomaticResumable));
			Assert.That(restored.ThemeColor, Is.EqualTo(EThemeColor.Amber));
			Assert.That(restored.SelectedFilter, Is.EqualTo(ECatalogFilter.Paused));
			Assert.That(restored.SortPreference, Is.EqualTo(ECatalogSort.Size));

			Assert.That(restored.Engine.ChunkSizeBytes, Is.EqualTo(8 * 1024 * 1024));
			Assert.That(restored.Engine.MaxChannels, Is.EqualTo(7));
			Assert.That(restored.Engine.IoBufferSize, Is.EqualTo(256 * 1024));
			Assert.That(restored.Engine.MaxChunkRetries, Is.EqualTo(9));
			Assert.That(restored.Engine.MaxRetryDelayMs, Is.EqualTo(45_000));
			Assert.That(restored.Engine.ConnectTimeoutMs, Is.EqualTo(20_000));
			Assert.That(restored.Engine.AllowStreamFallback, Is.False);
			Assert.That(restored.Engine.WriteCheckpoints, Is.False);
			Assert.That(restored.Engine.CheckpointMinIntervalMs, Is.EqualTo(750));
			Assert.That(restored.Engine.UserAgent, Is.EqualTo("BeaverDamLoader/0.1"));
			Assert.That(
				restored.Engine.ChecksumType,
				Is.EqualTo(HereticalSolutions.Networking.FileTransfer.EChecksumType.Md5));
		}

		[Test]
		public void UnknownFields_AreTolerated()
		{
			var store = new LocalSettingsStore(roots);

			store.Load();

			store.Save(AppSettings.CreateDefault());

			string json = File.ReadAllText(roots.SettingsPath);

			string extended = json.Replace(
				"{\"schemaVersion\":1,",
				"{\"schemaVersion\":1,\"futureFeature\":{\"enabled\":true},\"legacyFlag\":false,");

			File.WriteAllText(roots.SettingsPath, extended);

			SettingsLoadResult result = new LocalSettingsStore(roots).Load();

			Assert.That(result.Outcome, Is.EqualTo(ESettingsLoadOutcome.Ok), result.Detail);
		}

		[Test]
		public void MissingSchemaVersion_IsCorruptAndFallsBackToDefaults()
		{
			File.WriteAllText(roots.SettingsPath, "{\"themeColor\":\"Amber\"}");

			SettingsLoadResult result = new LocalSettingsStore(roots).Load();

			Assert.That(result.Outcome, Is.EqualTo(ESettingsLoadOutcome.CorruptRecoveredToDefaults));
			Assert.That(result.Detail, Does.Contain("schemaVersion"));
			Assert.That(result.Settings.ThemeColor, Is.EqualTo(EThemeColor.Phosphor));
			Assert.That(result.EvidencePaths, Has.Count.EqualTo(1));
			Assert.That(File.Exists(result.EvidencePaths[0]), Is.True);
			Assert.That(File.ReadAllText(result.EvidencePaths[0]), Does.Contain("Amber"));
		}

		[Test]
		public void MalformedJson_IsPreservedAsEvidenceAndDefaultsAreUsed()
		{
			File.WriteAllText(roots.SettingsPath, "{ nope");

			SettingsLoadResult result = new LocalSettingsStore(roots).Load();

			Assert.That(result.Outcome, Is.EqualTo(ESettingsLoadOutcome.CorruptRecoveredToDefaults));
			Assert.That(File.ReadAllText(result.EvidencePaths[0]), Is.EqualTo("{ nope"));
		}

		[Test]
		public void UnknownEnumValue_IsCorrupt()
		{
			File.WriteAllText(
				roots.SettingsPath,
				"{\"schemaVersion\":1,\"themeColor\":\"Violet\"}");

			SettingsLoadResult result = new LocalSettingsStore(roots).Load();

			Assert.That(result.Outcome, Is.EqualTo(ESettingsLoadOutcome.CorruptRecoveredToDefaults));
			Assert.That(result.Detail, Does.Contain("themeColor"));
		}

		[Test]
		public void OutOfRangeEngineValue_IsCorruptAndNamesTheField()
		{
			var store = new LocalSettingsStore(roots);

			store.Load();

			AppSettings settings = AppSettings.CreateDefault();

			settings.Engine.MaxChannels = 9999;

			store.Save(settings);

			SettingsLoadResult result = new LocalSettingsStore(roots).Load();

			Assert.That(result.Outcome, Is.EqualTo(ESettingsLoadOutcome.CorruptRecoveredToDefaults));
			Assert.That(result.Detail, Does.Contain("MaxChannels"));
		}

		[Test]
		public void UnsupportedSchema_UsesDefaultsButNeverOverwritesTheFile()
		{
			string future = "{\"schemaVersion\":9,\"themeColor\":\"Neon\"}";

			File.WriteAllText(roots.SettingsPath, future);

			var store = new LocalSettingsStore(roots);

			SettingsLoadResult result = store.Load();

			Assert.That(result.Outcome, Is.EqualTo(ESettingsLoadOutcome.UnsupportedSchema));
			Assert.That(result.Detail, Does.Contain("schema version 9"));
			Assert.That(result.Settings.ThemeColor, Is.EqualTo(EThemeColor.Phosphor));

			Assert.That(File.ReadAllText(roots.SettingsPath), Is.EqualTo(future));

			// A deliberate save supersedes it, but only after preserving the unreadable bytes.
			store.Save(AppSettings.CreateDefault());

			Assert.That(File.ReadAllText(roots.SettingsPath), Does.Contain("\"schemaVersion\":1"));
			Assert.That(
				Directory.GetFiles(scratch.Root).Any(p => p.Contains("superseded", StringComparison.Ordinal)),
				Is.True,
				"the unreadable schema must be preserved as evidence before being replaced");
		}

		[Test]
		public void Save_WritesUtf8WithoutBom()
		{
			var store = new LocalSettingsStore(roots);

			store.Load();

			store.Save(AppSettings.CreateDefault());

			byte[] bytes = File.ReadAllBytes(roots.SettingsPath);

			Assert.That(bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, Is.False);
		}

		[Test]
		public void EngineBlock_IsAlwaysPresentInTheDocument()
		{
			var store = new LocalSettingsStore(roots);

			store.Load();

			store.Save(AppSettings.CreateDefault());

			string json = File.ReadAllText(roots.SettingsPath);

			string[] required =
			{
				"chunkSizeBytes", "maxChannels", "ioBufferSize", "maxChunkRetries",
				"maxRetryDelayMs", "connectTimeoutMs", "allowStreamFallback",
				"writeCheckpoints", "checkpointMinIntervalMs", "userAgent", "checksumType"
			};

			foreach (string field in required)
				Assert.That(json, Does.Contain('"' + field + '"'), "missing: " + field);
		}
	}
}
