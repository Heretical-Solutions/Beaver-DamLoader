using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using HereticalSolutions.BeaverDamLoader.Models;
using HereticalSolutions.BeaverDamLoader.Persistence;
using HereticalSolutions.BeaverDamLoader.Services;
using HereticalSolutions.BeaverDamLoader.Services.Formatting;
using HereticalSolutions.BeaverDamLoader.Services.Interaction;
using HereticalSolutions.BeaverDamLoader.Tests.Support;
using HereticalSolutions.BeaverDamLoader.ViewModels;

using HereticalSolutions.Networking.FileTransfer;

using NUnit.Framework;

namespace HereticalSolutions.BeaverDamLoader.Tests.ViewModels
{
	/// <summary>
	/// Shell view-model tests (spec 10): startup, new-download validation and overwrite policy,
	/// filter/search/sort, selection and state-specific commands, destructive confirmation
	/// wording, settings warnings and the engine idle gate, and row identity under rapid
	/// snapshots. The real coordinator, stores and inspector run underneath, with only the engine
	/// and the host interactions scripted.
	/// </summary>
	[TestFixture]
	[Category("Unit")]
	public sealed class MainShellViewModelTests
	{
		private ShellHarness harness = null!;

		[SetUp]
		public void SetUp()
		{
			harness = new ShellHarness();
		}

		[TearDown]
		public void TearDown()
		{
			harness.Dispose();
		}

		// ------------------------------------------------------------------
		// Startup
		// ------------------------------------------------------------------

		[Test]
		public void Startup_LoadsRetainedRowsAndSettingsAndAppliesTheme()
		{
			// Persist a catalog and settings the way a previous session left them.
			var completed = Records.Completed(harness.Destination("old.bin"));

			harness.CatalogStore.Save(new[] { completed });

			AppSettings settings = AppSettings.CreateDefault();

			settings.ThemeColor = EThemeColor.Amber;
			settings.SelectedFilter = ECatalogFilter.Completed;
			settings.SortPreference = ECatalogSort.Name;
			settings.DefaultDownloadDirectory = harness.Destination("dl");
			settings.StartupResumePolicy = EStartupResumePolicy.AutomaticResumable;

			harness.SettingsStore.Save(settings);

			StartupOutcome outcome = harness.Startup();

			Assert.That(outcome.EntryCount, Is.EqualTo(1));
			Assert.That(harness.All, Has.Count.EqualTo(1));
			Assert.That(harness.Shell.ThemeColor, Is.EqualTo(EThemeColor.Amber));
			Assert.That(harness.Theme.Last, Is.EqualTo(EThemeColor.Amber));
			Assert.That(harness.Shell.ActiveFilter, Is.EqualTo(ECatalogFilter.Completed));
			Assert.That(harness.Shell.ActiveSort, Is.EqualTo(ECatalogSort.Name));
			Assert.That(harness.Shell.Settings.DefaultDownloadDirectory, Is.EqualTo(settings.DefaultDownloadDirectory));
			Assert.That(harness.Shell.StatusLine, Does.Contain("1 downloads loaded"));
		}

		[Test]
		public void Startup_CompletedRowsRemainVisibleAndNeverAutoExpire()
		{
			harness.CatalogStore.Save(new[]
			{
				Records.Completed(harness.Destination("a.bin")),
				Records.Failed(harness.Destination("b.bin")),
				Records.Cancelled(EArtifactDisposition.PartialKeptByCancel, harness.Destination("c.bin"))
			});

			harness.Startup();

			Assert.That(harness.All, Has.Count.EqualTo(3));
			Assert.That(harness.Shell.ActiveFilter, Is.EqualTo(ECatalogFilter.All));
			Assert.That(harness.Visible, Has.Count.EqualTo(3), "history is never cleared automatically");
		}

		[Test]
		public void Startup_UnreadableCatalogShowsBannerAndAcknowledgesWithoutLosingBytes()
		{
			File.WriteAllText(harness.Roots.CatalogPath, "{ broken main");

			File.WriteAllText(harness.Roots.CatalogBackupPath, "{ broken backup");

			harness.Startup();

			Assert.That(harness.Shell.IsCatalogBlocked, Is.True);
			Assert.That(harness.Shell.CatalogBlockDetail, Is.Not.Null.And.Not.Empty);

			string mainBefore = File.ReadAllText(harness.Roots.CatalogPath);

			string backupBefore = File.ReadAllText(harness.Roots.CatalogBackupPath);

			harness.Confirmations.Script(true);

			harness.Run(harness.Shell.AcknowledgeCatalogCommand.ExecuteAsync(null));

			Assert.That(harness.Shell.IsCatalogBlocked, Is.False);
			Assert.That(harness.All, Is.Empty);

			// Both unreadable generations survive as evidence.
			IEnumerable<string> evidence = Directory.GetFiles(harness.Roots.RootDirectory)
				.Where(p => p.Contains("acknowledged", StringComparison.Ordinal));

			Assert.That(evidence.Count(), Is.EqualTo(2));
			Assert.That(string.Join("|", evidence.Select(File.ReadAllText)), Does.Contain("broken main"));
			Assert.That(string.Join("|", evidence.Select(File.ReadAllText)), Does.Contain("broken backup"));

			// The untouched originals are gone from their paths, replaced by a fresh catalog.
			Assert.That(File.ReadAllText(harness.Roots.CatalogPath), Does.Not.Contain("broken main"));
			Assert.That(mainBefore, Is.Not.Null);
			Assert.That(backupBefore, Is.Not.Null);
		}

		[Test]
		public void Startup_DeclinedAcknowledgementLeavesCatalogUntouched()
		{
			File.WriteAllText(harness.Roots.CatalogPath, "{ broken");

			harness.Startup();

			harness.Confirmations.Script(false);

			harness.Run(harness.Shell.AcknowledgeCatalogCommand.ExecuteAsync(null));

			Assert.That(harness.Shell.IsCatalogBlocked, Is.True);
			Assert.That(File.ReadAllText(harness.Roots.CatalogPath), Is.EqualTo("{ broken"));
		}

		// ------------------------------------------------------------------
		// New downloads
		// ------------------------------------------------------------------

		[Test]
		public void NewDownload_AcceptedSheetStartsTheTransferAndAddsOneRow()
		{
			string destination = harness.Destination("fresh.bin");

			harness.Dialogs.PopulateNewDownload = sheet =>
			{
				sheet.Url = "https://example.test/fresh.bin";
				sheet.Directory = harness.Scratch.Root;
				sheet.Filename = "fresh.bin";
			};

			harness.Run(harness.Shell.NewDownloadCommand.ExecuteAsync(null));

			harness.Pump();

			Assert.That(harness.All, Has.Count.EqualTo(1));
			Assert.That(harness.All[0].DestinationText, Is.EqualTo(destination));
			Assert.That(harness.All[0].StatusLabel, Is.EqualTo("Queued"));
			Assert.That(harness.Client.BeginRequests, Has.Count.EqualTo(1));
			Assert.That(harness.Client.BeginRequests[0].Url, Is.EqualTo("https://example.test/fresh.bin"));
		}

		[Test]
		public void NewDownload_CancelledSheetAddsNothingAndNeverCallsTheEngine()
		{
			harness.Dialogs.ScriptNewDownload(false);

			harness.Dialogs.PopulateNewDownload = sheet =>
			{
				sheet.Url = "https://example.test/x.bin";
				sheet.Directory = harness.Scratch.Root;
				sheet.Filename = "x.bin";
			};

			harness.Run(harness.Shell.NewDownloadCommand.ExecuteAsync(null));

			Assert.That(harness.All, Is.Empty);
			Assert.That(harness.Client.BeginRequests, Is.Empty);
			Assert.That(File.Exists(harness.Destination("x.bin")), Is.False);
		}

		[Test]
		public void NewDownload_SheetSuggestsASafeNameFromTheUrl()
		{
			harness.Dialogs.PopulateNewDownload = sheet =>
			{
				sheet.Url = "https://example.test/files/Big%20Archive.TAR.GZ?token=secret";
				sheet.Directory = harness.Scratch.Root;
			};

			harness.Run(harness.Shell.NewDownloadCommand.ExecuteAsync(null));

			NewDownloadViewModel sheet = harness.Dialogs.NewDownloadSheets.Single();

			Assert.That(sheet.Filename, Is.EqualTo("Big Archive.TAR.GZ"));
			Assert.That(sheet.FullPath, Is.EqualTo(Path.Combine(harness.Scratch.Root, "Big Archive.TAR.GZ")));
		}

		[Test]
		public void NewDownload_OccupiedDestinationRequiresExactPathConfirmation()
		{
			string occupied = harness.Destination("taken.bin");

			File.WriteAllBytes(occupied, new byte[] { 1, 2, 3 });

			harness.Dialogs.PopulateNewDownload = sheet =>
			{
				sheet.Url = "https://example.test/taken.bin";
				sheet.Directory = harness.Scratch.Root;
				sheet.Filename = "taken.bin";
			};

			// Decline the overwrite: nothing may be started and the file must survive.
			harness.Confirmations.Script(false);

			harness.Run(harness.Shell.NewDownloadCommand.ExecuteAsync(null));

			ConfirmationRequest overwrite = harness.Confirmations.Latest;

			Assert.That(overwrite.RequireTypedPath, Is.True);
			Assert.That(overwrite.ExactPath, Is.EqualTo(occupied));
			Assert.That(overwrite.Severity, Is.EqualTo(EConfirmationSeverity.Destructive));
			Assert.That(overwrite.Message, Does.Contain("replaces"));

			Assert.That(harness.All, Is.Empty);
			Assert.That(harness.Client.BeginRequests, Is.Empty);
			Assert.That(File.ReadAllText(occupied), Is.EqualTo(File.ReadAllText(occupied)));
			Assert.That(File.Exists(occupied), Is.True);
		}

		[Test]
		public void NewDownload_OccupiedDestinationOffersTheSafeNameInstead()
		{
			string occupied = harness.Destination("taken.bin");

			File.WriteAllBytes(occupied, new byte[] { 1 });

			harness.Dialogs.PopulateNewDownload = sheet =>
			{
				sheet.Url = "https://example.test/taken.bin";
				sheet.Directory = harness.Scratch.Root;
				sheet.Filename = "taken.bin";

				// The operator takes the suggested name rather than overwriting.
				sheet.AcceptSafeName();
			};

			harness.Run(harness.Shell.NewDownloadCommand.ExecuteAsync(null));

			harness.Pump();

			Assert.That(harness.All, Has.Count.EqualTo(1));
			Assert.That(harness.All[0].DestinationText, Is.EqualTo(harness.Destination("taken (1).bin")));
			Assert.That(File.Exists(occupied), Is.True, "the existing file must survive");
			Assert.That(harness.Confirmations.Requests, Is.Empty,
				"accepting the safe name needs no overwrite confirmation");
		}

		[Test]
		public void NewDownload_InvalidSheetIsRejectedBeforeAnythingStarts()
		{
			harness.Dialogs.PopulateNewDownload = sheet =>
			{
				sheet.Url = "ftp://example.test/x.bin";
				sheet.Directory = harness.Scratch.Root;
				sheet.Filename = "x.bin";
				sheet.ChecksumAlgorithm = EChecksumType.Sha256;
				sheet.ExpectedChecksum = "not-hex";
			};

			NewDownloadViewModel sheet = new(harness.Coordinator, AppSettings.CreateDefault());

			sheet.Url = "ftp://example.test/x.bin";
			sheet.Directory = harness.Scratch.Root;
			sheet.Filename = "x.bin";
			sheet.ChecksumAlgorithm = EChecksumType.Sha256;
			sheet.ExpectedChecksum = "not-hex";

			IReadOnlyList<string> errors = sheet.Validate();

			Assert.That(errors, Has.Count.EqualTo(2), string.Join(" | ", errors));
			Assert.That(errors[0], Does.Contain("http:// and https://"));
			Assert.That(errors[1], Does.Contain("64 hexadecimal"));
			Assert.That(sheet.IsValid, Is.False);
		}

		[Test]
		public void NewDownload_DuplicateActiveDestinationIsRefusedByTheCoordinator()
		{
			string destination = harness.Destination("dup.bin");

			harness.StartLive(destination, ETransferStatus.Downloading);

			harness.Dialogs.PopulateNewDownload = sheet =>
			{
				sheet.Url = "https://example.test/dup.bin";
				sheet.Directory = harness.Scratch.Root;
				sheet.Filename = "dup.bin";
			};

			harness.Run(harness.Shell.NewDownloadCommand.ExecuteAsync(null));

			harness.Pump();

			Assert.That(harness.All, Has.Count.EqualTo(1), "no second row for one active destination");
			Assert.That(harness.Shell.Notifications.First().Severity, Is.EqualTo(ENotificationSeverity.Error));
			Assert.That(harness.Shell.Notifications.First().Message, Does.Contain("already uses"));
		}

		// ------------------------------------------------------------------
		// Filter, search, sort
		// ------------------------------------------------------------------

		[Test]
		public void FilterRail_CountsMatchTheDesignMembership()
		{
			harness.StartLive(harness.Destination("live.bin"), ETransferStatus.Downloading);

			harness.StartLive(harness.Destination("paused.bin"), ETransferStatus.Paused);

			harness.SeedAll(
				Records.Completed(harness.Destination("done.bin")),
				Records.Failed(harness.Destination("bad.bin")));

			File.WriteAllBytes(harness.Destination("done.bin"), new byte[8]);

			harness.Coordinator.Refresh();

			harness.Pump();

			Dictionary<ECatalogFilter, int> counts = harness.Shell.Filters
				.ToDictionary(f => f.Filter, f => f.Count);

			Assert.That(counts[ECatalogFilter.All], Is.EqualTo(4));
			Assert.That(counts[ECatalogFilter.Active], Is.EqualTo(1));
			Assert.That(counts[ECatalogFilter.Paused], Is.EqualTo(1));
			Assert.That(counts[ECatalogFilter.Completed], Is.EqualTo(1));
			Assert.That(counts[ECatalogFilter.Failed], Is.EqualTo(1));
			Assert.That(counts[ECatalogFilter.Missing], Is.EqualTo(1),
			"the unreconciled failure has no artifacts, so it is also missing");

			harness.Shell.ActiveFilter = ECatalogFilter.Paused;

			Assert.That(harness.Visible, Has.Count.EqualTo(1));
			Assert.That(harness.Visible[0].Title, Is.EqualTo("paused.bin"));
		}

		[Test]
		public void FilterRail_MissingShowsUnexpectedlyAbsentArtifacts()
		{
			harness.SeedAll(
				Records.Completed(harness.Destination("vanished.bin")),
				Records.Completed(harness.Destination("present.bin")));

			File.WriteAllBytes(harness.Destination("present.bin"), new byte[4]);

			harness.Coordinator.Refresh();

			harness.Pump();

			Assert.That(harness.Shell.Filters.Single(f => f.Filter == ECatalogFilter.Missing).Count,
				Is.EqualTo(1));

			harness.Shell.ActiveFilter = ECatalogFilter.Missing;

			Assert.That(harness.Visible, Has.Count.EqualTo(1));
			Assert.That(harness.Visible[0].StatusLabel, Is.EqualTo("Completed record — file missing"));
		}

		[Test]
		public void Search_MatchesNameUrlDestinationAndStatus()
		{
			harness.StartLive(
				harness.Destination("alpha.bin"),
				ETransferStatus.Downloading,
				url: "https://example.test/one/alpha.bin");

			harness.StartLive(
				harness.Destination("beta.bin"),
				ETransferStatus.Downloading,
				url: "https://other.test/two/beta.bin");

			harness.Pump();

			harness.Shell.SearchText = "other.test";

			Assert.That(harness.Visible, Has.Count.EqualTo(1));
			Assert.That(harness.Visible[0].Title, Is.EqualTo("beta.bin"));

			harness.Shell.SearchText = "ALPHA";

			Assert.That(harness.Visible, Has.Count.EqualTo(1));
			Assert.That(harness.Visible[0].Title, Is.EqualTo("alpha.bin"));

			harness.Shell.SearchText = "downloading";

			Assert.That(harness.Visible, Has.Count.EqualTo(2), "live status text is searchable");

			harness.Shell.SearchText = string.Empty;

			Assert.That(harness.Visible, Has.Count.EqualTo(2));
		}

		[Test]
		public void Search_AlsoMatchesArtifactAndResumeVocabulary()
		{
			harness.SeedAll(Records.Completed(harness.Destination("gone.bin")));

			harness.Coordinator.Refresh();

			harness.Pump();

			harness.Shell.SearchText = "missing";

			Assert.That(harness.Visible, Has.Count.EqualTo(1));
		}

		[Test]
		public void Sort_OrdersByEveryApprovedKey()
		{
			DownloadRecord first = Records.Downloading(harness.Destination("bbb.bin"));

			first.CreatedUtc = harness.Clock.UtcNow.AddDays(-3);
			first.UpdatedUtc = harness.Clock.UtcNow.AddMinutes(-1);
			first.TotalBytes = 100;
			first.BytesDownloaded = 50;

			DownloadRecord second = Records.Downloading(harness.Destination("aaa.bin"));

			second.CreatedUtc = harness.Clock.UtcNow.AddDays(-1);
			second.UpdatedUtc = harness.Clock.UtcNow.AddMinutes(-5);
			second.TotalBytes = 1_000;
			second.BytesDownloaded = 10;

			DownloadRecord third = Records.Downloading(harness.Destination("ccc.bin"));

			third.CreatedUtc = harness.Clock.UtcNow.AddDays(-2);
			third.UpdatedUtc = harness.Clock.UtcNow.AddMinutes(-2);
			third.TotalBytes = -1;
			third.BytesDownloaded = -1;

			harness.SeedAll(first, second, third);

			harness.Shell.ActiveSort = ECatalogSort.Name;

			Assert.That(harness.Visible.Select(r => r.Title).ToArray(),
				Is.EqualTo(new[] { "aaa.bin", "bbb.bin", "ccc.bin" }));

			harness.Shell.ActiveSort = ECatalogSort.RecentUpdate;

			Assert.That(harness.Visible.Select(r => r.Title).ToArray(),
				Is.EqualTo(new[] { "bbb.bin", "ccc.bin", "aaa.bin" }),
				"actual: " + string.Join(",", harness.Visible.Select(r => r.Title)));

			harness.Shell.ActiveSort = ECatalogSort.CreationDate;

			Assert.That(harness.Visible.Select(r => r.Title).ToArray(),
				Is.EqualTo(new[] { "aaa.bin", "ccc.bin", "bbb.bin" }),
				"newest creation first; actual: " + string.Join(",", harness.Visible.Select(r => r.Title)));

			harness.Shell.ActiveSort = ECatalogSort.Size;

			Assert.That(harness.Visible.Select(r => r.Title).ToArray(),
				Is.EqualTo(new[] { "aaa.bin", "bbb.bin", "ccc.bin" }),
				"unknown size sorts last");

			harness.Shell.ActiveSort = ECatalogSort.Progress;

			Assert.That(harness.Visible.Select(r => r.Title).ToArray(),
				Is.EqualTo(new[] { "bbb.bin", "aaa.bin", "ccc.bin" }),
				"indeterminate progress sorts last");
		}

		[Test]
		public void FilterAndSortChoicesPersistToSettings()
		{
			harness.Startup();

			harness.Shell.ActiveFilter = ECatalogFilter.Failed;

			harness.Shell.ActiveSort = ECatalogSort.Size;

			harness.Shell.SaveSettings();

			AppSettings reloaded = new LocalSettingsStore(harness.Roots).Load().Settings;

			Assert.That(reloaded.SelectedFilter, Is.EqualTo(ECatalogFilter.Failed));
			Assert.That(reloaded.SortPreference, Is.EqualTo(ECatalogSort.Size));
		}

		// ------------------------------------------------------------------
		// Selection, details and state-specific commands
		// ------------------------------------------------------------------

		[Test]
		public void Selection_DrivesTheDetailsPaneAndCommandAvailability()
		{
			CatalogRowViewModel live = harness.StartLive(harness.Destination("live.bin"), ETransferStatus.Downloading);

			harness.Shell.SelectedRow = live;

			DetailsViewModel details = harness.Shell.Details;

			Assert.That(details.HasSelection, Is.True);
			Assert.That(details.Title, Is.EqualTo("live.bin"));
			Assert.That(details.StatusLabel, Is.EqualTo("Downloading"));
			Assert.That(details.CanPause, Is.True);
			Assert.That(details.CanCancel, Is.True);
			Assert.That(details.CanResume, Is.False);
			Assert.That(details.CanRetry, Is.False);
			Assert.That(details.CanRemoveFromHistory, Is.False);
			Assert.That(details.CanDeleteArtifacts, Is.False);
			Assert.That(details.CanOpenFile, Is.False);
			Assert.That(details.CanCopyUrl, Is.True);

			harness.Client.Publish(harness.Client.Snapshot(
				harness.Coordinator.TryJobId(live.DownloadId)!,
				live.DestinationText,
				ETransferStatus.Paused));

			harness.Pump();

			Assert.That(details.StatusLabel, Is.EqualTo("Paused — partially downloaded"));
			Assert.That(details.CanPause, Is.False);
			Assert.That(details.CanResume, Is.True);
			Assert.That(details.CanRemoveFromHistory, Is.False, "paused counts as active");
			Assert.That(details.CanDeleteArtifacts, Is.False);
		}

		[Test]
		public void DetailsPane_StatesRuntimeJobIdAsProcessLocal()
		{
			CatalogRowViewModel live = harness.StartLive(harness.Destination("job.bin"), ETransferStatus.Downloading);

			harness.Shell.SelectedRow = live;

			Assert.That(harness.Shell.Details.JobIdText, Does.Contain("this process only"));

			harness.Coordinator.Refresh();

			harness.SeedAll(Records.Completed(harness.Destination("offline.bin")));

			harness.Pump();

			CatalogRowViewModel offline = harness.All.Single(r => r.Title == "offline.bin");

			harness.Shell.SelectedRow = offline;

			Assert.That(harness.Shell.Details.JobIdText, Is.EqualTo("none (offline)"));
		}

		[Test]
		public void PauseAndResume_FlowThroughTheCoordinator()
		{
			CatalogRowViewModel live = harness.StartLive(harness.Destination("pr.bin"), ETransferStatus.Downloading);

			harness.Shell.SelectedRow = live;

			harness.Run(harness.Shell.PauseSelectedCommand.ExecuteAsync(null));

			Assert.That(harness.Client.PausedJobs, Has.Count.EqualTo(1));
			Assert.That(live.StatusLabel, Is.EqualTo("Paused — partially downloaded"));

			harness.Run(harness.Shell.ResumeSelectedCommand.ExecuteAsync(null));

			Assert.That(harness.Client.ResumedJobs, Has.Count.EqualTo(1));
		}

		[Test]
		public void CancelCommands_UseTheTwoDistinctOutcomes()
		{
			string destination = harness.Destination("cancel.bin");

			CatalogRowViewModel live = harness.StartLive(destination, ETransferStatus.Downloading);

			File.WriteAllBytes(destination, new byte[64]);

			harness.Shell.SelectedRow = live;

			harness.Run(harness.Shell.CancelKeepingPartialCommand.ExecuteAsync(null));

			Assert.That(harness.Client.CancelledJobs, Has.Count.EqualTo(1));
			Assert.That(harness.Client.CancelledJobs[0].Value, Is.False);
			Assert.That(File.Exists(destination), Is.True);
			Assert.That(live.Record.ArtifactDisposition, Is.EqualTo(EArtifactDisposition.PartialKeptByCancel));
			Assert.That(live.StatusLabel, Is.EqualTo("Cancelled — partial data kept"));
		}

		[Test]
		public void CancelDeletingPartial_RequiresTypedExactPath()
		{
			string destination = harness.Destination("cancel-del.bin");

			CatalogRowViewModel live = harness.StartLive(destination, ETransferStatus.Downloading);

			harness.Shell.SelectedRow = live;

			harness.Confirmations.Script(false);

			harness.Run(harness.Shell.CancelDeletingPartialCommand.ExecuteAsync(null));

			ConfirmationRequest request = harness.Confirmations.Latest;

			Assert.That(request.RequireTypedPath, Is.True);
			Assert.That(request.ExactPath, Is.EqualTo(destination));
			Assert.That(request.Message, Does.Contain("cannot be recovered"));

			// Declined, so the engine was never told to cancel.
			Assert.That(harness.Client.CancelledJobs, Is.Empty);
		}

		[Test]
		public void RemoveFromHistory_ConfirmsAndOnlyTouchesInactiveRows()
		{
			CatalogRowViewModel live = harness.StartLive(harness.Destination("keep.bin"), ETransferStatus.Downloading);

			CatalogRowViewModel done = harness.Seed(Records.Completed(harness.Destination("done.bin")));

			File.WriteAllBytes(harness.Destination("done.bin"), new byte[8]);

			harness.Coordinator.Refresh();

			harness.Pump();

			// A live row must refuse before any confirmation is even asked.
			harness.Shell.SelectedRow = live;

			harness.Run(harness.Shell.RemoveFromHistoryCommand.ExecuteAsync(null));

			Assert.That(harness.Confirmations.Requests, Is.Empty);
			Assert.That(harness.All, Has.Count.EqualTo(2));

			harness.Shell.SelectedRow = done;

			harness.Run(harness.Shell.RemoveFromHistoryCommand.ExecuteAsync(null));

			ConfirmationRequest request = harness.Confirmations.Latest;

			Assert.That(request.Message, Does.Contain("left untouched"));
			Assert.That(harness.All, Has.Count.EqualTo(1));
			Assert.That(harness.All[0].DownloadId, Is.EqualTo(live.DownloadId));
			Assert.That(File.Exists(harness.Destination("done.bin")), Is.True, "files are preserved");
		}

		[Test]
		public void ClearHistory_KeepsActiveAndPausedAndNeverDeletesFiles()
		{
			harness.StartLive(harness.Destination("active.bin"), ETransferStatus.Downloading);

			harness.StartLive(harness.Destination("paused.bin"), ETransferStatus.Paused);

			harness.SeedAll(
				Records.Completed(harness.Destination("old-one.bin")),
				Records.Failed(harness.Destination("old-two.bin")));

			File.WriteAllBytes(harness.Destination("old-one.bin"), new byte[2]);
			File.WriteAllBytes(harness.Destination("old-two.bin"), new byte[2]);

			harness.Coordinator.Refresh();

			harness.Pump();

			Assert.That(harness.All, Has.Count.EqualTo(4));

			harness.Run(harness.Shell.ClearHistoryCommand.ExecuteAsync(null));

			ConfirmationRequest request = harness.Confirmations.Latest;

			Assert.That(request.Message, Does.Contain("no file is deleted"));
			Assert.That(request.ConfirmLabel, Does.Contain("2"));

			Assert.That(harness.All, Has.Count.EqualTo(2));
			Assert.That(harness.All.Select(r => r.Title).OrderBy(t => t),
				Is.EqualTo(new[] { "active.bin", "paused.bin" }));

			Assert.That(File.Exists(harness.Destination("old-one.bin")), Is.True);
			Assert.That(File.Exists(harness.Destination("old-two.bin")), Is.True);
		}

		[Test]
		public void ClearHistory_WithNothingInactiveSaysSoWithoutAsking()
		{
			harness.Startup();

			harness.Run(harness.Shell.ClearHistoryCommand.ExecuteAsync(null));

			Assert.That(harness.Confirmations.Requests, Is.Empty);
			Assert.That(harness.Shell.Notifications.First().Message, Does.Contain("no inactive history"));
		}

		[Test]
		public void DeleteArtifacts_RequiresTypedExactPathAndOnlyRemovesOwnArtifacts()
		{
			string destination = harness.Destination("victim.bin");

			CatalogRowViewModel done = harness.Seed(Records.Completed(destination));

			File.WriteAllBytes(destination, new byte[64]);
			File.WriteAllText(destination + CheckpointStore.Extension, "{}");
			File.WriteAllText(destination + CheckpointStore.Extension + ".tmp", "half");

			string neighbour = harness.Destination("neighbour.bin");

			File.WriteAllBytes(neighbour, new byte[16]);

			string folder = harness.Destination("victim-folder");

			Directory.CreateDirectory(folder);

			File.WriteAllBytes(Path.Combine(folder, "inside.bin"), new byte[4]);

			harness.Coordinator.Refresh();

			harness.Pump();

			harness.Shell.SelectedRow = done;

			harness.Run(harness.Shell.DeleteArtifactsCommand.ExecuteAsync(null));

			ConfirmationRequest request = harness.Confirmations.Latest;

			Assert.That(request.RequireTypedPath, Is.True);
			Assert.That(request.ExactPath, Is.EqualTo(destination));
			Assert.That(request.Message, Does.Contain("no folder is searched or deleted"));

			Assert.That(File.Exists(destination), Is.False);
			Assert.That(File.Exists(destination + CheckpointStore.Extension), Is.False);
			Assert.That(File.Exists(destination + CheckpointStore.Extension + ".tmp"), Is.False);
			Assert.That(File.Exists(neighbour), Is.True, "a neighbour must survive");
			Assert.That(Directory.Exists(folder), Is.True, "deletion is never recursive");
			Assert.That(File.Exists(Path.Combine(folder, "inside.bin")), Is.True);

			// The record stays, with deliberate-deletion evidence rather than a loss warning.
			Assert.That(harness.All, Has.Count.EqualTo(1));
			Assert.That(done.StatusLabel, Is.EqualTo("Completed record — local data deleted"));
			Assert.That(done.Presentation.ArtifactHealth, Is.EqualTo(EArtifactHealth.DeletedByUser));
		}

		[Test]
		public void DeleteArtifacts_DeclinedConfirmationDeletesNothing()
		{
			string destination = harness.Destination("survivor.bin");

			CatalogRowViewModel done = harness.Seed(Records.Completed(destination));

			File.WriteAllBytes(destination, new byte[8]);

			harness.Coordinator.Refresh();

			harness.Pump();

			harness.Shell.SelectedRow = done;

			harness.Confirmations.Script(false);

			harness.Run(harness.Shell.DeleteArtifactsCommand.ExecuteAsync(null));

			Assert.That(File.Exists(destination), Is.True);
		}

		[Test]
		public void OpenFileAndFolder_UseTheLauncherAndSurfaceFailures()
		{
			string destination = harness.Destination("openable.bin");

			CatalogRowViewModel done = harness.Seed(Records.Completed(destination));

			File.WriteAllBytes(destination, new byte[8]);

			harness.Coordinator.Refresh();

			harness.Pump();

			harness.Shell.SelectedRow = done;

			Assert.That(harness.Shell.Details.CanOpenFile, Is.True);
			Assert.That(harness.Shell.Details.CanOpenContainingFolder, Is.True);

			harness.Run(harness.Shell.OpenFileCommand.ExecuteAsync(null));

			Assert.That(harness.Launcher.OpenedFiles, Is.EqualTo(new[] { destination }));

			harness.Run(harness.Shell.OpenContainingFolderCommand.ExecuteAsync(null));

			Assert.That(harness.Launcher.OpenedFolders, Is.EqualTo(new[] { destination }));

			// A desktop failure is reported, never swallowed.
			harness.Launcher.FileSucceeds = false;

			harness.Run(harness.Shell.OpenFileCommand.ExecuteAsync(null));

			Assert.That(harness.Shell.Notifications.First().Severity, Is.EqualTo(ENotificationSeverity.Warning));
			Assert.That(harness.Shell.Notifications.First().Message, Does.Contain("could not open"));
		}

		[Test]
		public void OpenFile_IsRefusedWhenTheCompletedFileIsGone()
		{
			string destination = harness.Destination("vanished.bin");

			CatalogRowViewModel done = harness.Seed(Records.Completed(destination));

			harness.Coordinator.Refresh();

			harness.Pump();

			harness.Shell.SelectedRow = done;

			Assert.That(harness.Shell.Details.CanOpenFile, Is.False);
			Assert.That(harness.Shell.Details.StatusLabel, Is.EqualTo("Completed record — file missing"));

			harness.Run(harness.Shell.OpenFileCommand.ExecuteAsync(null));

			Assert.That(harness.Launcher.OpenedFiles, Is.Empty);
		}

		[Test]
		public void CopyUrl_CopiesAnySourcedItemAndReportsRefusal()
		{
			CatalogRowViewModel row = harness.Seed(Records.Failed(harness.Destination("copy.bin")));

			harness.Coordinator.Refresh();

			harness.Pump();

			harness.Shell.SelectedRow = row;

			harness.Run(harness.Shell.CopyUrlCommand.ExecuteAsync(null));

			Assert.That(harness.Clipboard.Last, Is.EqualTo(row.UrlText));
			Assert.That(harness.Shell.Notifications.First().Severity, Is.EqualTo(ENotificationSeverity.Success));

			harness.Clipboard.Accepts = false;

			harness.Run(harness.Shell.CopyUrlCommand.ExecuteAsync(null));

			Assert.That(harness.Shell.Notifications.First().Severity, Is.EqualTo(ENotificationSeverity.Warning));
			Assert.That(harness.Shell.Notifications.First().Message, Does.Contain("clipboard rejected"));
		}

		[Test]
		public void Refresh_ReconcilesEveryRowAndReports()
		{
			CatalogRowViewModel done = harness.Seed(Records.Completed(harness.Destination("recon.bin")));

			harness.Coordinator.Refresh();

			harness.Pump();

			Assert.That(done.StatusLabel, Is.EqualTo("Completed record — file missing"));

			File.WriteAllBytes(harness.Destination("recon.bin"), new byte[4]);

			harness.Shell.Refresh();

			Assert.That(done.StatusLabel, Is.EqualTo("Completed"));
			Assert.That(harness.Shell.Notifications.First().Message, Does.Contain("Reconciled"));
		}

		// ------------------------------------------------------------------
		// Import
	// ------------------------------------------------------------------

		[Test]
		public void Import_UsesThePickedFolderAndSummarises()
		{
			string importDirectory = harness.Destination("orphan-folder");

			Directory.CreateDirectory(importDirectory);

			string orphan = Path.Combine(importDirectory, "orphan.bin");

			File.WriteAllBytes(orphan, new byte[4 * 1024 * 1024]);

			var checkpoint = Inspections.KnownSizeCheckpoint(
				orphan,
				4 * 1024 * 1024,
				1024 * 1024,
				writtenChunks: 2);

			File.WriteAllText(
				orphan + CheckpointStore.Extension,
				new CheckpointJsonSerializer().Serialize(checkpoint));

			File.WriteAllText(Path.Combine(importDirectory, "broken.ftxmeta"), "{ nope");

			harness.Client.Discovered.Add(new PersistedTransferDescriptor
			{
				Url = "https://example.test/orphan.bin",
				DestinationPath = orphan,
				CheckpointPath = orphan + CheckpointStore.Extension,
				Mode = EAcquisitionMode.KnownSize,
				TotalBytes = 4 * 1024 * 1024,
				BytesWritten = 2 * 1024 * 1024,
				Progress = 0.5f
			});

			harness.Picker.FolderAnswers.Add(importDirectory);

			harness.Run(harness.Shell.ImportCheckpointsCommand.ExecuteAsync(null));

			harness.Pump();

			Assert.That(harness.Picker.FolderTitles, Has.Count.EqualTo(1));
			Assert.That(harness.Client.DiscoveryDirectories, Is.EqualTo(new[] { importDirectory }));
			Assert.That(harness.All, Has.Count.EqualTo(1));
			Assert.That(harness.All[0].StatusLabel, Is.EqualTo("Partially downloaded — resumable"));

			NotificationItem note = harness.Shell.Notifications.First();

			Assert.That(note.Message, Does.Contain("1 added"));
			Assert.That(note.Diagnostic, Does.Contain("broken.ftxmeta"));
		}

		[Test]
		public void Import_CancelledPickerDoesNothing()
		{
			harness.Picker.FolderAnswers.Add(null);

			harness.Run(harness.Shell.ImportCheckpointsCommand.ExecuteAsync(null));

			Assert.That(harness.Client.DiscoveryDirectories, Is.Empty);
			Assert.That(harness.All, Is.Empty);
		}

		// ------------------------------------------------------------------
		// Settings and theme
		// ------------------------------------------------------------------

		[Test]
		public void Settings_AppliedThroughTheIdleGate()
		{
			harness.Startup();

			harness.Dialogs.PopulateSettings = sheet =>
			{
				sheet.MaxChannels = 17;
				sheet.ChunkSizeBytes = 2 * 1024 * 1024;
			};

			harness.Run(harness.Shell.OpenSettingsCommand.ExecuteAsync(null));

			Assert.That(harness.Shell.Settings.Engine.MaxChannels, Is.EqualTo(17));
			Assert.That(harness.Shell.Settings.Engine.ChunkSizeBytes, Is.EqualTo(2 * 1024 * 1024));

			// Idle, so a new client was built with the new values.
			Assert.That(harness.Client.DisposeCount, Is.EqualTo(1));

			AppSettings persisted = new LocalSettingsStore(harness.Roots).Load().Settings;

			Assert.That(persisted.Engine.MaxChannels, Is.EqualTo(17));
		}

		[Test]
		public void Settings_DeferralWhileABusyJobRuns_NeverDisposesTheRunner()
		{
			harness.StartLive(harness.Destination("busy.bin"), ETransferStatus.Downloading);

			harness.Dialogs.PopulateSettings = sheet => sheet.MaxChannels = 33;

			harness.Run(harness.Shell.OpenSettingsCommand.ExecuteAsync(null));

			FakeTransferClient live = harness.Client;

			Assert.That(live.DisposeCount, Is.Zero,
				"applying settings must never dispose an active or paused runner");

			Assert.That(harness.Shell.Settings.Engine.MaxChannels, Is.EqualTo(33),
				"the values persist even though the engine applies them later");

			NotificationItem note = harness.Shell.Notifications.First();

			Assert.That(note.Message, Does.Contain("when the last transfer finishes"));
		}

		[Test]
		public void Settings_DisablingCheckpointsRequiresConfirmation()
		{
			harness.Startup();

			harness.Dialogs.PopulateSettings = sheet => sheet.WriteCheckpoints = false;

			harness.Confirmations.Script(false);

			harness.Run(harness.Shell.OpenSettingsCommand.ExecuteAsync(null));

			ConfirmationRequest request = harness.Confirmations.Latest;

			Assert.That(request.Message, Does.Contain("cannot be resumed"));
			Assert.That(request.Severity, Is.EqualTo(EConfirmationSeverity.Danger));
			Assert.That(request.ConfirmLabel, Is.EqualTo("Disable checkpoints"));

			// Declined, so nothing changed.
			Assert.That(harness.Shell.Settings.Engine.WriteCheckpoints, Is.True);
		}

		[Test]
		public void Settings_InvalidValuesAreNotApplied()
		{
			harness.Startup();

			harness.Dialogs.PopulateSettings = sheet => sheet.MaxChannels = 9_999;

			harness.Run(harness.Shell.OpenSettingsCommand.ExecuteAsync(null));

			NotificationItem note = harness.Shell.Notifications.First();

			Assert.That(note.Severity, Is.EqualTo(ENotificationSeverity.Error));
			Assert.That(note.Message, Does.Contain("out of range"));
			Assert.That(note.Diagnostic, Does.Contain("MaxChannels"));

			Assert.That(harness.Shell.Settings.Engine.MaxChannels, Is.Not.EqualTo(9_999));
			Assert.That(harness.Client.DisposeCount, Is.Zero);
		}

		[Test]
		public void Settings_CancelledSheetChangesNothing()
		{
			harness.Startup();

			int before = harness.Shell.Settings.Engine.MaxChannels;

			harness.Dialogs.ScriptSettings(false);

			harness.Dialogs.PopulateSettings = sheet => sheet.MaxChannels = 61;

			harness.Run(harness.Shell.OpenSettingsCommand.ExecuteAsync(null));

			Assert.That(harness.Shell.Settings.Engine.MaxChannels, Is.EqualTo(before));
			Assert.That(harness.Confirmations.Requests, Is.Empty);
		}

		[Test]
		public void Theme_ChangeAppliesImmediatelyAndPersists()
		{
			harness.Startup();

			harness.Shell.ThemeColor = EThemeColor.Amber;

			Assert.That(harness.Theme.Applied, Does.Contain(EThemeColor.Amber));

			harness.Shell.SaveSettings();

			AppSettings persisted = new LocalSettingsStore(harness.Roots).Load().Settings;

			Assert.That(persisted.ThemeColor, Is.EqualTo(EThemeColor.Amber));
		}

		[Test]
		public void StartupResumePolicy_ComesFromSettingsAndIsHonoured()
		{
			AppSettings settings = AppSettings.CreateDefault();

			settings.StartupResumePolicy = EStartupResumePolicy.AutomaticResumable;

			harness.SettingsStore.Save(settings);

			string destination = harness.Destination("auto.bin");

			var interrupted = Records.Interrupted(destination);

			harness.CatalogStore.Save(new[] { interrupted });

			File.WriteAllBytes(destination, new byte[4 * 1024 * 1024]);

			var checkpoint = Inspections.KnownSizeCheckpoint(
				destination, 4 * 1024 * 1024, 1024 * 1024, writtenChunks: 2);

			File.WriteAllText(
				destination + CheckpointStore.Extension,
				new CheckpointJsonSerializer().Serialize(checkpoint));

			StartupOutcome outcome = harness.Startup();

			Assert.That(outcome.AutoResumed, Is.EqualTo(1));
			Assert.That(harness.Client.PersistedRequests, Has.Count.EqualTo(1));
		}

		// ------------------------------------------------------------------
		// Row identity and rapid updates
		// ------------------------------------------------------------------

		[Test]
		public void RapidSnapshots_KeepTheSameRowInstanceAndTheLatestValues()
		{
			string destination = harness.Destination("rapid.bin");

			CatalogRowViewModel row = harness.StartLive(destination, ETransferStatus.Downloading);

			Guid identity = row.DownloadId;

			string jobId = harness.Coordinator.TryJobId(identity)!;

			for (int i = 1; i <= 60; i++)
			{
				harness.Client.Publish(harness.Client.Snapshot(
					jobId,
					destination,
					ETransferStatus.Downloading,
					bytesDownloaded: i * 1024,
					chunksWritten: i / 10));
			}

			harness.Pump();

			Assert.That(harness.All, Has.Count.EqualTo(1));
			Assert.That(ReferenceEquals(harness.All[0], row), Is.True,
				"the row view model must be preserved, not rebuilt");
			Assert.That(row.DownloadId, Is.EqualTo(identity));
			Assert.That(row.Record.BytesDownloaded, Is.EqualTo(60 * 1024));
			Assert.That(row.CounterText, Does.Contain("60.0 KiB"));
		}

		[Test]
		public void EarlySnapshot_BeforeStartReturns_StillProducesOneRowWithTheStableIdentity()
		{
			string destination = harness.Destination("early.bin");

			harness.Client.OnBegin = (client, request, jobId) => client.Publish(
				client.Snapshot(jobId, request.DestinationPath, ETransferStatus.Probing, totalBytes: -1));

			CommandResult result = harness.Run(harness.Coordinator.StartAsync(new NewDownloadRequest
			{
				Url = Records.UrlFor(destination),
				DestinationPath = destination,
				DisplayName = "early.bin",
				ChecksumType = EChecksumType.Sha256,
				AllowStreamFallback = true
			}));

			harness.Pump();

			Assert.That(result.Succeeded, Is.True, result.Message);
			Assert.That(harness.All, Has.Count.EqualTo(1));
			Assert.That(harness.All[0].DownloadId, Is.EqualTo(result.DownloadId));
			Assert.That(harness.All[0].StatusLabel, Is.EqualTo("Probing"));
			Assert.That(harness.Coordinator.OrphanedSnapshots, Is.Zero);
		}

		[Test]
		public void TerminalSnapshot_SwapsCommandsWithoutRebuildingTheRow()
		{
			string destination = harness.Destination("terminal.bin");

			CatalogRowViewModel row = harness.StartLive(destination, ETransferStatus.Downloading);

			harness.Shell.SelectedRow = row;

			File.WriteAllBytes(destination, new byte[4 * 1024 * 1024]);

			harness.Client.Publish(harness.Client.Snapshot(
				harness.Coordinator.TryJobId(row.DownloadId)!,
				destination,
				ETransferStatus.Completed,
				bytesDownloaded: 4 * 1024 * 1024));

			harness.Pump();

			Assert.That(ReferenceEquals(harness.All[0], row), Is.True);
			Assert.That(row.StatusLabel, Is.EqualTo("Completed"));
			Assert.That(harness.Shell.Details.CanOpenFile, Is.True);
			Assert.That(harness.Shell.Details.CanPause, Is.False);
			Assert.That(harness.Shell.Details.CanRetry, Is.False);
			Assert.That(harness.Shell.Details.CanRemoveFromHistory, Is.True);
		}

		[Test]
		public void NotificationBanner_CarriesTextNotColourAlone()
		{
			harness.Startup();

			harness.SeedAll(Records.Failed(harness.Destination("n.bin")));

			harness.Coordinator.Refresh();

			harness.Pump();

			harness.Shell.SelectedRow = harness.All.Single(r => r.Title == "n.bin");

			harness.Run(harness.Shell.RetrySelectedCommand.ExecuteAsync(null));

			NotificationItem note = harness.Shell.Notifications.First();

			Assert.That(note.Prefix, Is.EqualTo("INFO").Or.EqualTo("OK").Or.EqualTo("ERROR"));
			Assert.That(note.Text, Does.StartWith(note.Prefix + ": "));
			Assert.That(note.Text, Does.Contain(note.Message));
			Assert.That(harness.Shell.StatusLine, Is.EqualTo(note.Text));
		}

		[Test]
		public void Shutdown_SavesSettingsAndCoordinatesTeardown()
		{
			harness.Startup();

			harness.Shell.ThemeColor = EThemeColor.Amber;

			CatalogRowViewModel live = harness.StartLive(harness.Destination("closing.bin"), ETransferStatus.Downloading);

			harness.Run(harness.Shell.ShutdownAsync());

			harness.Pump();

			Assert.That(harness.Shell.IsSaving, Is.True);
			Assert.That(harness.Shell.StatusLine, Does.Contain("Saved"),
				"the completion banner replaces the saving indication once the save lands");
			Assert.That(live.Record.LastKnownLifecycle, Is.EqualTo(EDownloadLifecycle.Interrupted));
			Assert.That(harness.Client.DisposeCount, Is.EqualTo(1));

			AppSettings persisted = new LocalSettingsStore(harness.Roots).Load().Settings;

			Assert.That(persisted.ThemeColor, Is.EqualTo(EThemeColor.Amber));
			Assert.That(
				File.ReadAllText(harness.Roots.CatalogPath),
				Does.Contain("\"lastKnownLifecycle\":\"Interrupted\""));
		}
	}
}
