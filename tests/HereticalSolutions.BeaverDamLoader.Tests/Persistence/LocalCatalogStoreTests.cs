using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

using HereticalSolutions.BeaverDamLoader.Models;
using HereticalSolutions.BeaverDamLoader.Persistence;

using HereticalSolutions.BeaverDamLoader.Tests.Support;

using NUnit.Framework;

namespace HereticalSolutions.BeaverDamLoader.Tests.Persistence
{
	/// <summary>
	/// Catalog store tests: atomic replacement, backup-generation recovery, corrupt-evidence
	/// preservation, blocked writes and redirected data roots (spec 4.4, 5.1).
	/// </summary>
	[TestFixture]
	[Category("Unit")]
	public sealed class LocalCatalogStoreTests
	{
		private TempDirectory scratch = null!;

		private IAppDataRoots roots = null!;

		[SetUp]
		public void SetUp()
		{
			scratch = new TempDirectory("catalog");

			roots = AppDataRoots.ForDirectory(scratch.Root);
		}

		[TearDown]
		public void TearDown()
		{
			scratch.Dispose();
		}

		[Test]
		public void Load_WhenAbsent_ReportsEmptyAndCreatesNothing()
		{
			var store = new LocalCatalogStore(roots);

			CatalogLoadResult result = store.Load();

			Assert.That(result.Outcome, Is.EqualTo(ECatalogLoadOutcome.Empty));
			Assert.That(result.Records, Is.Empty);
			Assert.That(result.BlocksWrites, Is.False);
			Assert.That(store.IsBlocked, Is.False);
			Assert.That(File.Exists(roots.CatalogPath), Is.False);
			Assert.That(File.Exists(roots.CatalogBackupPath), Is.False);
		}

		[Test]
		public void Save_ThenLoad_RoundTripsRecords()
		{
			var store = new LocalCatalogStore(roots);

			store.Load();

			DownloadRecord record = Records.FullyPopulated();

			store.Save(new[] { record });

			CatalogLoadResult reloaded = new LocalCatalogStore(roots).Load();

			Assert.That(reloaded.Outcome, Is.EqualTo(ECatalogLoadOutcome.Ok));
			Assert.That(reloaded.Records, Has.Count.EqualTo(1));

			IReadOnlyList<string> diffs = Records.Differences(record, reloaded.Records[0]);

			Assert.That(diffs, Is.Empty, string.Join(Environment.NewLine, diffs));
		}

		[Test]
		public void Save_PromotesThePreviousValidGenerationToBackup()
		{
			var store = new LocalCatalogStore(roots);

			store.Load();

			DownloadRecord first = Records.Downloading("/artifacts/first.bin");

			first.DownloadId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");

			store.Save(new[] { first });

			DownloadRecord second = Records.Downloading("/artifacts/second.bin");

			second.DownloadId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002");

			store.Save(new[] { first, second });

			Assert.That(File.Exists(roots.CatalogBackupPath), Is.True);

			// The backup must hold generation one, not the current document.
			DocumentReadResult<List<DownloadRecord>> backup =
				CatalogCodec.Deserialize(AtomicJsonFile.ReadText(roots.CatalogBackupPath));

			Assert.That(backup.IsOk, Is.True, backup.Detail);
			Assert.That(backup.Value, Has.Count.EqualTo(1));
			Assert.That(backup.Value![0].DownloadId, Is.EqualTo(first.DownloadId));

			CatalogLoadResult current = new LocalCatalogStore(roots).Load();

			Assert.That(current.Records, Has.Count.EqualTo(2));
		}

		[Test]
		public void Save_WritesUtf8WithoutBomAndLeavesNoTempFile()
		{
			var store = new LocalCatalogStore(roots);

			store.Load();

			store.Save(new[] { Records.Downloading() });

			byte[] bytes = File.ReadAllBytes(roots.CatalogPath);

			Assert.That(bytes.Length > 3, Is.True);
			Assert.That(bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, Is.False,
				"catalog must be UTF-8 without a byte-order mark");

			Assert.That(Directory.GetFiles(scratch.Root, "*.tmp"), Is.Empty);
		}

		[Test]
		public void Load_WhenMainCorruptAndBackupValid_RecoversAndPreservesCorruptEvidence()
		{
			var store = new LocalCatalogStore(roots);

			store.Load();

			DownloadRecord good = Records.Downloading("/artifacts/good.bin");

			good.DownloadId = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000009");

			store.Save(new[] { good });

			// A second save promotes generation one into downloads.json.bak.
			store.Save(new[] { good, Records.Downloading("/artifacts/two.bin") });

			// Corrupt the current generation only.
			File.WriteAllText(roots.CatalogPath, "{ this is not json");

			var recovered = new LocalCatalogStore(roots);

			CatalogLoadResult result = recovered.Load();

			Assert.That(result.Outcome, Is.EqualTo(ECatalogLoadOutcome.RecoveredFromBackup));
			Assert.That(result.Records, Has.Count.EqualTo(1));
			Assert.That(result.Records[0].DownloadId, Is.EqualTo(good.DownloadId));
			Assert.That(result.EvidencePaths, Has.Count.EqualTo(1));
			Assert.That(File.Exists(result.EvidencePaths[0]), Is.True);
			Assert.That(File.ReadAllText(result.EvidencePaths[0]), Does.Contain("this is not json"));
			Assert.That(recovered.IsBlocked, Is.False);

			// The adopted generation must be readable and re-saveable.
			DocumentReadResult<List<DownloadRecord>> main =
				CatalogCodec.Deserialize(AtomicJsonFile.ReadText(roots.CatalogPath));

			Assert.That(main.IsOk, Is.True, main.Detail);

			recovered.Save(new[] { good, Records.Downloading("/artifacts/next.bin") });

			Assert.That(new LocalCatalogStore(roots).Load().Records, Has.Count.EqualTo(2));
		}

		[Test]
		public void Load_WhenBothGenerationsCorrupt_BlocksWritesAndTouchesNothing()
		{
			File.WriteAllText(roots.CatalogPath, "{{ broken");

			File.WriteAllText(roots.CatalogBackupPath, "{{ also broken");

			string mainBefore = File.ReadAllText(roots.CatalogPath);

			string backupBefore = File.ReadAllText(roots.CatalogBackupPath);

			var store = new LocalCatalogStore(roots);

			CatalogLoadResult result = store.Load();

			Assert.That(result.Outcome, Is.EqualTo(ECatalogLoadOutcome.Unrecoverable));
			Assert.That(result.BlocksWrites, Is.True);
			Assert.That(result.Records, Is.Empty);
			Assert.That(store.IsBlocked, Is.True);
			Assert.That(result.Detail, Does.Contain("downloads.json.bak"));

			CatalogWriteBlockedException failure = Assert.Throws<CatalogWriteBlockedException>(
				() => store.Save(new[] { Records.Downloading() }))!;

			Assert.That(failure.Message, Does.Contain("acknowledged"));

			Assert.That(File.ReadAllText(roots.CatalogPath), Is.EqualTo(mainBefore));
			Assert.That(File.ReadAllText(roots.CatalogBackupPath), Is.EqualTo(backupBefore));

			// No evidence may be invented while the data is untouched.
			Assert.That(
				Directory.GetFiles(scratch.Root).Count(f => f.Contains("invalid")),
				Is.Zero);
		}

		[Test]
		public void Load_WhenMainCorruptAndBackupAbsent_BlocksWrites()
		{
			File.WriteAllText(roots.CatalogPath, "truncated");

			var store = new LocalCatalogStore(roots);

			CatalogLoadResult result = store.Load();

			Assert.That(result.Outcome, Is.EqualTo(ECatalogLoadOutcome.Unrecoverable));
			Assert.That(store.IsBlocked, Is.True);
			Assert.Throws<CatalogWriteBlockedException>(() => store.Save(new[] { Records.Downloading() }));
		}

		[Test]
		public void Load_WhenSchemaUnsupported_BlocksWritesAndLeavesTheFileUntouched()
		{
			File.WriteAllText(
				roots.CatalogPath,
				"{\"schemaVersion\":7,\"entries\":[]}");

			var store = new LocalCatalogStore(roots);

			CatalogLoadResult result = store.Load();

			Assert.That(result.Outcome, Is.EqualTo(ECatalogLoadOutcome.UnsupportedSchema));
			Assert.That(result.Detail, Does.Contain("schema version 7"));
			Assert.That(store.IsBlocked, Is.True);

			// A newer schema must never be silently migrated or overwritten.
			Assert.Throws<CatalogWriteBlockedException>(() => store.Save(new[] { Records.Downloading() }));

			Assert.That(
				File.ReadAllText(roots.CatalogPath),
				Is.EqualTo("{\"schemaVersion\":7,\"entries\":[]}"));
		}

		[Test]
		public void AcknowledgeAndStartFresh_PreservesBothGenerationsThenAllowsWrites()
		{
			File.WriteAllText(roots.CatalogPath, "{ broken main");

			File.WriteAllText(roots.CatalogBackupPath, "{ broken backup");

			var store = new LocalCatalogStore(roots);

			store.Load();

			IReadOnlyList<string> evidence = store.AcknowledgeAndStartFresh();

			Assert.That(evidence, Has.Count.EqualTo(2));

			foreach (string path in evidence)
				Assert.That(File.Exists(path), Is.True, "evidence missing: " + path);

			Assert.That(
				evidence.Any(p => File.ReadAllText(p).Contains("broken main")), Is.True);
			Assert.That(
				evidence.Any(p => File.ReadAllText(p).Contains("broken backup")), Is.True);

			Assert.That(store.IsBlocked, Is.False);

			store.Save(new[] { Records.Downloading() });

			Assert.That(new LocalCatalogStore(roots).Load().Outcome,
				Is.EqualTo(ECatalogLoadOutcome.Ok));
		}

		[Test]
		public void Save_WhenTheTemporaryWriteFails_LeavesTheOriginalIntact()
		{
			var store = new LocalCatalogStore(roots);

			store.Load();

			store.Save(new[] { Records.Downloading("/artifacts/original.bin") });

			string before = File.ReadAllText(roots.CatalogPath);

			// Block the same-directory temporary write by occupying the temp path with a
			// directory. Both Windows and POSIX refuse to open a directory as a file stream,
			// so this forces the failure path without platform-specific ACL manipulation.
			Directory.CreateDirectory(roots.CatalogPath + ".tmp");

			bool threw = false;

			try
			{
				store.Save(new[] { Records.Downloading("/artifacts/replacement.bin") });
			}
			catch (IOException)
			{
				threw = true;
			}
			catch (UnauthorizedAccessException)
			{
				threw = true;
			}

			Assert.That(threw, Is.True, "the blocked write must surface the failure");

			// The previous document must survive untouched, and no temp file may be left behind.
			Assert.That(File.ReadAllText(roots.CatalogPath), Is.EqualTo(before));
			Assert.That(Directory.GetFiles(scratch.Root, "*.tmp"), Is.Empty);

			// The backup generation must also still be intact and usable.
			Directory.Delete(roots.CatalogPath + ".tmp");

			Assert.That(new LocalCatalogStore(roots).Load().Outcome,
				Is.EqualTo(ECatalogLoadOutcome.Ok));
		}

		[Test]
		public void ConcurrentSaves_AreSerializedAndAlwaysLeaveADocument()
		{
			var store = new LocalCatalogStore(roots);

			store.Load();

			Parallel.For(0, 16, i =>
			{
				var records = new List<DownloadRecord>();

				for (int j = 0; j <= i; j++)
					records.Add(Records.Downloading("/artifacts/item-" + j + ".bin"));

				store.Save(records);
			});

			CatalogLoadResult result = new LocalCatalogStore(roots).Load();

			Assert.That(result.Outcome, Is.EqualTo(ECatalogLoadOutcome.Ok));
			Assert.That(result.Records.Count, Is.GreaterThan(0).And.LessThanOrEqualTo(16));
			Assert.That(Directory.GetFiles(scratch.Root, "*.tmp"), Is.Empty);
		}

		[Test]
		public void DataRoots_ResolveProductSegmentAndDerivedPaths()
		{
			var roots = AppDataRoots.ForDirectory("/tmp/beaver-tests/product");

			Assert.That(roots.RootDirectory, Is.EqualTo("/tmp/beaver-tests/product"));
			Assert.That(roots.CatalogPath, Does.EndWith("downloads.json"));
			Assert.That(roots.CatalogBackupPath, Does.EndWith("downloads.json.bak"));
			Assert.That(roots.SettingsPath, Does.EndWith("settings.json"));
			Assert.That(roots.LogDirectory, Does.EndWith("logs"));
			Assert.That(AppDataRoots.ProductSegment, Is.EqualTo("BeaverDamLoader"));
		}

		[Test]
		public void DataRoots_HonourTheEnvironmentOverride()
		{
			string path = Path.Combine(scratch.Root, "override-root");

			Environment.SetEnvironmentVariable(
				AppDataRoots.DataRootOverrideVariable,
				path);

			try
			{
				var roots = new AppDataRoots();

				Assert.That(roots.RootDirectory, Is.EqualTo(path));
			}
			finally
			{
				Environment.SetEnvironmentVariable(AppDataRoots.DataRootOverrideVariable, null);
			}
		}

		[Test]
		public void DataRoots_DefaultResolutionIsPerUserNotRepository()
		{
			Environment.SetEnvironmentVariable(AppDataRoots.DataRootOverrideVariable, null);

			var roots = new AppDataRoots();

			Assert.That(roots.RootDirectory, Does.Contain(AppDataRoots.ProductSegment));
			Assert.That(
				roots.RootDirectory.StartsWith(scratch.Root, StringComparison.Ordinal),
				Is.False);
			Assert.That(
				roots.RootDirectory.Contains("Repositories", StringComparison.Ordinal),
				Is.False,
				"the default data root must never live inside a developer repository checkout");
		}
	}
}
