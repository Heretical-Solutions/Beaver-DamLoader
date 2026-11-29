using System;
using System.Globalization;
using System.IO;
using System.Text;

using HereticalSolutions.BeaverDamLoader.Desktop;
using HereticalSolutions.BeaverDamLoader.Persistence;
using HereticalSolutions.BeaverDamLoader.Services;

using HereticalSolutions.BeaverDamLoader.Tests.Support;

using NUnit.Framework;

namespace HereticalSolutions.BeaverDamLoader.Tests.Services
{
	/// <summary>
	/// Catalog lock tests (spec 5): exactly one process may own the catalog, a second instance is
	/// refused with a message that names the owner, a lock whose owner is gone is reclaimable, and
	/// release makes the catalog available again.
	/// </summary>
	[TestFixture]
	[Category("Unit")]
	public sealed class CatalogLockTests
	{
		private TempDirectory scratch = null!;

		private string root = null!;

		[SetUp]
		public void SetUp()
		{
			scratch = new TempDirectory("lock");

			root = scratch.Root;
		}

		[TearDown]
		public void TearDown()
		{
			scratch.Dispose();
		}

		[Test]
		public void FirstAcquire_SucceedsAndRecordsThisProcess()
		{
			using var lock1 = FileCatalogLock.ForRoot(root);

			CatalogLockResult result = lock1.TryAcquire();

			Assert.That(result.Outcome, Is.EqualTo(ECatalogLockOutcome.Acquired));
			Assert.That(result.IsOwner, Is.True);
			Assert.That(result.OwningProcessId, Is.EqualTo(Environment.ProcessId));
			Assert.That(lock1.IsHeld, Is.True);

			Assert.That(File.Exists(lock1.LockPath), Is.True);
			Assert.That(File.Exists(lock1.OwnerPath), Is.True);

			// The shared identity file names the real owner so a competitor can report it.
			string[] lines = File.ReadAllLines(lock1.OwnerPath, Encoding.UTF8);

			Assert.That(lines[0], Is.EqualTo(Environment.ProcessId.ToString(CultureInfo.InvariantCulture)));
			Assert.That(
				DateTimeOffset.TryParse(lines[1], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _),
				Is.True);
		}

		[Test]
		public void LockLivesInsideTheDataRoot()
		{
			using var lock1 = FileCatalogLock.ForRoot(root);

			Assert.That(lock1.LockPath, Is.EqualTo(Path.Combine(root, FileCatalogLock.LockFileName)));
			Assert.That(lock1.OwnerPath, Is.EqualTo(Path.Combine(root, FileCatalogLock.OwnerFileName)));
			Assert.That(FileCatalogLock.LockFileName, Is.EqualTo("damloader.lock"));
		}

		[Test]
		public void SecondAcquire_OverTheSameRoot_IsRefused()
		{
			using var held = FileCatalogLock.ForRoot(root);

			Assert.That(held.TryAcquire().IsOwner, Is.True);

			using var contender = FileCatalogLock.ForRoot(root);

			CatalogLockResult result = contender.TryAcquire();

			Assert.That(result.Outcome, Is.EqualTo(ECatalogLockOutcome.HeldByOtherInstance));
			Assert.That(result.IsOwner, Is.False);
			Assert.That(contender.IsHeld, Is.False);

			// The refusal names the owner, so the operator can resolve it without guessing.
			Assert.That(result.OwningProcessId, Is.EqualTo(Environment.ProcessId));
			Assert.That(result.Detail, Is.Not.Null.And.Not.Empty);
			Assert.That(result.Detail, Does.Contain("already open in another instance"));
			Assert.That(result.Detail, Does.Contain(Environment.ProcessId.ToString(CultureInfo.InvariantCulture)));
		}

		[Test]
		public void Acquire_IsIdempotentForTheOwner()
		{
			using var lock1 = FileCatalogLock.ForRoot(root);

			Assert.That(lock1.TryAcquire().Outcome, Is.EqualTo(ECatalogLockOutcome.Acquired));
			Assert.That(lock1.TryAcquire().Outcome, Is.EqualTo(ECatalogLockOutcome.Acquired));
			Assert.That(lock1.IsHeld, Is.True);
		}

		[Test]
		public void Release_MakesTheCatalogAvailableAgain()
		{
			var held = FileCatalogLock.ForRoot(root);

			Assert.That(held.TryAcquire().IsOwner, Is.True);

			held.Dispose();

			Assert.That(held.IsHeld, Is.False);
			Assert.That(File.Exists(held.LockPath), Is.False, "release removes the lock file");
			Assert.That(File.Exists(held.OwnerPath), Is.False, "release removes the identity file");

			using var next = FileCatalogLock.ForRoot(root);

			Assert.That(next.TryAcquire().IsOwner, Is.True);
		}

		[Test]
		public void Dispose_WhenNeverAcquired_IsHarmless()
		{
			var unused = FileCatalogLock.ForRoot(root);

			Assert.DoesNotThrow(() => unused.Dispose());
			Assert.DoesNotThrow(() => unused.Dispose());
			Assert.That(unused.IsHeld, Is.False);
		}

		[Test]
		public void StaleIdentityWithoutAHolder_IsReclaimed()
		{
			// A previous process wrote its identity and then died without cleaning up: no process
			// holds the exclusive handle, so the lock must be claimable rather than lost.
			string lockPath = Path.Combine(root, FileCatalogLock.LockFileName);

			string ownerPath = Path.Combine(root, FileCatalogLock.OwnerFileName);

			Directory.CreateDirectory(root);

			File.WriteAllText(lockPath, "999999\n2020-01-01T00:00:00.0000000+00:00\n", Encoding.UTF8);
			File.WriteAllText(ownerPath, "999999\n2020-01-01T00:00:00.0000000+00:00\n", Encoding.UTF8);

			using var lock1 = new FileCatalogLock(lockPath, ownerPath);

			CatalogLockResult result = lock1.TryAcquire();

			Assert.That(result.IsOwner, Is.True, result.Detail);
			Assert.That(result.Outcome, Is.EqualTo(ECatalogLockOutcome.ReclaimedStaleLock));
			Assert.That(result.OwningProcessId, Is.EqualTo(Environment.ProcessId));
			Assert.That(result.Detail, Does.Contain("999999"));
			Assert.That(lock1.IsHeld, Is.True);

			// The reclaimed lock now describes the live owner.
			Assert.That(
				File.ReadAllLines(lock1.OwnerPath, Encoding.UTF8)[0],
				Is.EqualTo(Environment.ProcessId.ToString(CultureInfo.InvariantCulture)));
		}

		[Test]
		public void UnreadableIdentityStillExcludesACompetitor()
		{
			// Corrupt identity must not weaken the exclusion, only the diagnosis.
			string lockPath = Path.Combine(root, FileCatalogLock.LockFileName);

			string ownerPath = Path.Combine(root, FileCatalogLock.OwnerFileName);

			Directory.CreateDirectory(root);

			File.WriteAllText(ownerPath, "not-a-pid\n", Encoding.UTF8);

			using var held = new FileCatalogLock(lockPath, ownerPath);

			Assert.That(held.TryAcquire().IsOwner, Is.True);

			using var contender = new FileCatalogLock(lockPath, ownerPath);

			CatalogLockResult result = contender.TryAcquire();

			Assert.That(result.IsOwner, Is.False);
			Assert.That(result.Outcome, Is.EqualTo(ECatalogLockOutcome.HeldByOtherInstance));
			Assert.That(result.Detail, Does.Contain("already open in another instance"));
		}

		[Test]
		public void RootIsCreatedWhenMissing()
		{
			string nested = Path.Combine(root, "not", "yet", "created");

			using var lock1 = FileCatalogLock.ForRoot(nested);

			Assert.That(lock1.TryAcquire().IsOwner, Is.True);
			Assert.That(Directory.Exists(nested), Is.True);
		}

		[TestCase(null)]
		[TestCase("")]
		[TestCase("   ")]
		public void MissingPaths_AreRejected(string? path)
		{
			Assert.Throws<ArgumentException>(() => new FileCatalogLock(path!, "x.owner"));
			Assert.Throws<ArgumentException>(() => new FileCatalogLock("x.lock", path!));
		}

		// ------------------------------------------------------------------
		// Host wiring
		// ------------------------------------------------------------------

		[Test]
		public void Composition_RefusesToOpenTheCatalogWhenAnotherInstanceHoldsTheLock()
		{
			using var held = FileCatalogLock.ForRoot(root);

			Assert.That(held.TryAcquire().IsOwner, Is.True);

			var roots = AppDataRoots.ForDirectory(root);

			// The second instance builds with a fresh lock over the same root, which must fail.
			using var composition = new DesktopComposition(roots, FileCatalogLock.ForRoot(root));

			Assert.That(composition.MayOpenCatalog, Is.False);
			Assert.That(composition.Lock.Outcome, Is.EqualTo(ECatalogLockOutcome.HeldByOtherInstance));

			string message = composition.SecondInstanceMessage;

			Assert.That(message, Does.Contain("already running"));
			Assert.That(message, Does.Contain(Environment.ProcessId.ToString(CultureInfo.InvariantCulture)));
			Assert.That(message, Does.Contain(roots.CatalogPath), "the message names the catalog");
			Assert.That(message, Does.Contain("opened nothing"),
				"the operator must know the second instance changed no state");

			// The second instance never wrote the catalog.
			Assert.That(File.Exists(roots.CatalogPath), Is.False);
		}

		[Test]
		public void Composition_AcquiresALockForAFreeRootAndReleasesOnDispose()
		{
			var roots = AppDataRoots.ForDirectory(root);

			var composition = new DesktopComposition(roots);

			try
			{
				Assert.That(composition.MayOpenCatalog, Is.True);
				Assert.That(File.Exists(Path.Combine(root, FileCatalogLock.LockFileName)), Is.True);
			}
			finally
			{
				composition.Dispose();
			}

			// Disposal released the lock, so the next instance can take it.
			Assert.That(File.Exists(Path.Combine(root, FileCatalogLock.LockFileName)), Is.False);

			using var next = FileCatalogLock.ForRoot(root);

			Assert.That(next.TryAcquire().IsOwner, Is.True);
		}
	}
}
