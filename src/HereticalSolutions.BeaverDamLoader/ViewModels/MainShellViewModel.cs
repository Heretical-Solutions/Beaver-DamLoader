using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using HereticalSolutions.BeaverDamLoader.Models;
using HereticalSolutions.BeaverDamLoader.Persistence;
using HereticalSolutions.BeaverDamLoader.Services;
using HereticalSolutions.BeaverDamLoader.Services.Formatting;
using HereticalSolutions.BeaverDamLoader.Services.Interaction;

using HereticalSolutions.Networking.FileTransfer;

namespace HereticalSolutions.BeaverDamLoader.ViewModels
{
	/// <summary>
	/// The right-hand pane for the selected row: a compact overview, the chunk inspector, the
	/// copyable log, and the identity/technical detail sheet (design 5.5).
	/// </summary>
	public sealed partial class DetailsViewModel : ObservableObject
	{
		private CatalogRowViewModel? row;

		/// <summary>Creates an empty pane.</summary>
		public DetailsViewModel()
		{
		}

		/// <summary>The row being described, or null when nothing is selected.</summary>
		public CatalogRowViewModel? Row => row;

		/// <summary>True when something is selected.</summary>
		public bool HasSelection => row != null;

		/// <summary>Pane title.</summary>
		public string Title => row == null ? "No download selected" : row.Title;

		/// <summary>Status label.</summary>
		public string StatusLabel => row == null ? TransferFormatting.Unknown : row.StatusLabel;

		/// <summary>Progress percentage.</summary>
		public string ProgressText => row == null ? TransferFormatting.Unknown : row.ProgressText;

		/// <summary>Byte counter.</summary>
		public string CounterText => row == null ? TransferFormatting.Unknown : row.CounterText;

		/// <summary>Throughput.</summary>
		public string SpeedText => row == null ? TransferFormatting.Unknown : row.SpeedText;

		/// <summary>Estimated remaining time.</summary>
		public string EtaText => row == null ? TransferFormatting.Unknown : row.EtaText;

		/// <summary>Known size.</summary>
		public string SizeText => row == null ? TransferFormatting.Unknown : row.SizeText;

		/// <summary>Chunk counters.</summary>
		public string ChunkText => row == null ? TransferFormatting.Unknown : row.ChunkText;

		/// <summary>Acquisition-mode description for the overview (spec 3.4).</summary>
		public string ModeText
		{
			get
			{
				if (row == null)
					return TransferFormatting.Unknown;

				EAcquisitionMode? mode = row.Record.LastKnownMode;

				if (mode == null)
					return "Mode not determined yet";

				return mode.Value switch
				{
					EAcquisitionMode.KnownSize => "Known size: the server advertised the length, so progress is determinate.",
					EAcquisitionMode.RangeDiscovery => "Range discovery: the length is being found while ranged chunks are fetched.",
					_ => "Stream: one sequential whole-body request, not resumable."
				};
			}
		}

		/// <summary>Source URL.</summary>
		public string UrlText => row?.UrlText ?? string.Empty;

		/// <summary>Destination path.</summary>
		public string DestinationText => row?.Record.DestinationPath ?? string.Empty;

		/// <summary>Checkpoint path.</summary>
		public string CheckpointPathText => row == null
			? string.Empty
			: CheckpointStore.GetCheckpointPath(row.Record.DestinationPath);

		/// <summary>Checkpoint existence and readability, stated plainly.</summary>
		public string CheckpointText
		{
			get
			{
				if (row == null)
					return TransferFormatting.Unknown;

				ArtifactInspection? inspection = row.Inspection;

				if (inspection == null)
					return "Not inspected yet.";

				// The engine deletes the checkpoint when a job completes, so a completed record
				// always reports retirement rather than a missing artifact.
				if (row.Record.LastKnownLifecycle == EDownloadLifecycle.Completed
					|| row.Record.ArtifactDisposition == EArtifactDisposition.CheckpointRetiredOnCompletion)
				{
					return "Retired on completion. The catalog is the only completed history.";
				}

				if (!inspection.CheckpointExists)
					return "Absent.";

				return inspection.Checkpoint switch
				{
					null => "Present but unusable: " + (inspection.CheckpointDetail ?? "unreadable."),
					_ => "Present, version " + inspection.Checkpoint.Version.ToString(CultureInfo.InvariantCulture) +
						", " + inspection.Checkpoint.Chunks.Count.ToString(CultureInfo.InvariantCulture) +
						" chunk entries."
				};
			}
		}

		/// <summary>Resolved URL from the checkpoint, when one is available.</summary>
		public string ResolvedUrlText
		{
			get
			{
				TransferCheckpoint? checkpoint = row?.Inspection?.Checkpoint;

				if (checkpoint == null)
					return TransferFormatting.Unknown;

				return string.IsNullOrEmpty(checkpoint.ResolvedUrl)
					? checkpoint.Url
					: checkpoint.ResolvedUrl;
			}
		}

		/// <summary>Runtime job id, explicitly labelled as process-local.</summary>
		public string JobIdText
		{
			get
			{
				if (row == null)
					return TransferFormatting.Unknown;

				return row.Presentation.HasLiveRunner
					? row.Snapshot!.JobId + "  (this process only)"
					: "none (offline)";
			}
		}

		/// <summary>Resume capability with its reason.</summary>
		public string ResumeText
		{
			get
			{
				if (row == null)
					return TransferFormatting.Unknown;

				PresentationState presentation = row.Presentation;

				string capability = presentation.ResumeCapability switch
				{
					EResumeCapability.LiveResume => "Live resume: the runner is paused in this process.",
					EResumeCapability.PersistedResume => "Persisted resume: a valid checkpoint can continue.",
					EResumeCapability.FreshRestartOnly => "Fresh restart only: partial progress cannot be reused.",
					_ => "Resume does not apply."
				};

				return string.IsNullOrEmpty(presentation.ResumeBlockReason)
					? capability
					: capability + Environment.NewLine + presentation.ResumeBlockReason;
			}
		}

		/// <summary>Artifact health, stated in words.</summary>
		public string ArtifactText
		{
			get
			{
				if (row == null)
					return TransferFormatting.Unknown;

				EArtifactHealth health = row.Presentation.ArtifactHealth;

				string size = row.Inspection != null && row.Inspection.DestinationExists
					? " (" + TransferFormatting.FormatBytesExact(row.Inspection.DestinationLength) + ")"
					: string.Empty;

				return health switch
				{
					EArtifactHealth.Present => "Destination present" + size + ", consistent with the checkpoint.",
					EArtifactHealth.Missing => "Destination missing" + size + " — unexpected file loss.",
					EArtifactHealth.DeletedByUser => "Deleted deliberately with 'Delete local artifacts'.",
					EArtifactHealth.DeletedByCancel => "Deleted deliberately by cancel with delete partial.",
					EArtifactHealth.CheckpointUnreadable => "Checkpoint unreadable or unsupported.",
					EArtifactHealth.Inconsistent => "Checkpoint and destination disagree.",
					_ => "Not inspected yet."
				};
			}
		}

		/// <summary>Latest error summary.</summary>
		public string ErrorSummary => row?.Record.LastError ?? "No error recorded.";

		/// <summary>Full copyable error detail, never truncated.</summary>
		public string ErrorDetail => row?.Record.LastErrorDetail ?? string.Empty;

		/// <summary>True when there is anything to copy from the log.</summary>
		public bool HasError => !string.IsNullOrEmpty(ErrorDetail) || row?.Record.LastError != null;

		/// <summary>Attempt count.</summary>
		public string AttemptText => row == null
			? TransferFormatting.Unknown
			: row.Record.AttemptCount.ToString(CultureInfo.InvariantCulture);

		/// <summary>Creation timestamp.</summary>
		public string CreatedText => row == null
			? TransferFormatting.Unknown
			: TransferFormatting.FormatTimestamp(row.Record.CreatedUtc);

		/// <summary>Update timestamp.</summary>
		public string UpdatedText => row == null
			? TransferFormatting.Unknown
			: TransferFormatting.FormatTimestamp(row.Record.UpdatedUtc);

		/// <summary>Completion timestamp.</summary>
		public string CompletedText => row == null
			? TransferFormatting.Unknown
			: TransferFormatting.FormatTimestamp(row.Record.CompletedUtc);

		/// <summary>Stable identity.</summary>
		public string DownloadIdText => row?.DownloadId.ToString("D") ?? TransferFormatting.Unknown;

		/// <summary>Chunk size and channel count from the engine settings in force.</summary>
		public string EngineText => row == null
			? TransferFormatting.Unknown
			: "Chunks " + TransferFormatting.FormatBytes(row.Record.ChunksTotal > 0 && row.Record.TotalBytes > 0
					? (long)Math.Ceiling(row.Record.TotalBytes / (double)row.Record.ChunksTotal)
					: -1);

		/// <summary>Stream-mode explanation replaces the chunk map (design 7.3).</summary>
		public bool IsSequential => row != null && row.Chunks.IsSequential;

		/// <summary>Explicit text for the empty chunk cases.</summary>
		public string ChunkExplanation => row == null
			? "Select a download to inspect its chunks."
			: row.Chunks.Explanation;

		/// <summary>The chunk projection the inspector draws.</summary>
		public ChunkMapProjection ChunkProjection => row != null
			? row.Chunks
			: new ChunkMapProjection { Source = EChunkMapSource.None, Explanation = "Select a download to inspect its chunks." };

		/// <summary>True when the map has cubes to draw.</summary>
		public bool HasChunkMap => ChunkProjection.States.Count > 0;

		/// <summary>True when the inspector must explain an empty map instead of drawing one.</summary>
		public bool HasChunkExplanation => !string.IsNullOrEmpty(ChunkExplanation);

		/// <summary>True for a live snapshot map, where all five states are meaningful.</summary>
		public bool IsLiveChunkMap => ChunkProjection.IsLive;

		/// <summary>True for an offline checkpoint map, where only written and pending exist.</summary>
		public bool IsOfflineChunkMap => ChunkProjection.Source == EChunkMapSource.OfflineCheckpoint;

		/// <summary>Aggregation note for the inspector header.</summary>
		public string AggregationText => row == null
			? "No download selected."
			: row.Chunks.IsEmpty
				? ChunkExplanation
				: Controls.ChunkCubeLayout.BuildBuckets(row.Chunks) is { } buckets
					? DescribeAggregation(buckets, row.Chunks)
					: "No chunks.";

		/// <summary>Exact per-state counts across the whole map.</summary>
		public string ChunkCountsText
		{
			get
			{
				ChunkMapProjection projection = ChunkProjection;

				return projection.States.Count == 0
					? "no chunks"
					: Controls.ChunkBucket.StateCountsText(
						ChunkMapProjector.Count(projection.States));
			}
		}

		/// <summary>State filter for the exact list; null shows every chunk.</summary>
		[ObservableProperty]
		public partial EChunkState? ChunkStateFilter { get; set; }

		/// <summary>Exact chunk rows, honouring the state filter.</summary>
		public System.Collections.Generic.IReadOnlyList<ChunkDetail>? filteredExactChunks;

		/// <summary>The virtualized exact chunk list.</summary>
		public System.Collections.Generic.IReadOnlyList<ChunkDetail> ExactChunks
		{
			get
			{
				if (filteredExactChunks == null)
					RebuildExactChunks();

				return filteredExactChunks!;
			}
		}

		/// <summary>Recalculates the exact list after the row or filter changes.</summary>
		public void RebuildExactChunks()
		{
			System.Collections.Generic.IReadOnlyList<ChunkDetail> all =
				ChunkDetailProjector.Project(ChunkProjection);

			filteredExactChunks = ChunkStateFilter == null
				? all
				: all.Where(c => c.State == ChunkStateFilter).ToList();

			OnPropertyChanged(nameof(ExactChunks));
		}

		partial void OnChunkStateFilterChanged(EChunkState? value)
		{
			RebuildExactChunks();
		}

		private static string DescribeAggregation(
			System.Collections.Generic.IReadOnlyList<Controls.ChunkBucket> buckets,
			ChunkMapProjection projection)
		{
			int chunks = projection.States.Count;

			if (buckets.Count == chunks)
				return chunks.ToString(CultureInfo.InvariantCulture) +
					" chunks, one cube each.";

			return chunks.ToString(CultureInfo.InvariantCulture) + " chunks shown as " +
				buckets.Count.ToString(CultureInfo.InvariantCulture) +
				" cubes: consecutive chunks are aggregated, and each cube reports its own " +
				"range and per-state counts.";
		}

		/// <summary>Names every derived value the details pane exposes.</summary>
		private static readonly string[] DerivedNames =
		{
			nameof(Row), nameof(HasSelection), nameof(Title), nameof(StatusLabel),
			nameof(ProgressText), nameof(CounterText), nameof(SpeedText), nameof(EtaText),
			nameof(SizeText), nameof(ChunkText), nameof(ModeText), nameof(UrlText),
			nameof(DestinationText), nameof(CheckpointPathText), nameof(CheckpointText),
			nameof(ResolvedUrlText), nameof(JobIdText), nameof(ResumeText), nameof(ArtifactText),
			nameof(ErrorSummary), nameof(ErrorDetail), nameof(HasError), nameof(AttemptText),
			nameof(CreatedText), nameof(UpdatedText), nameof(CompletedText),
			nameof(DownloadIdText), nameof(EngineText), nameof(IsSequential),
			nameof(ChunkExplanation), nameof(ChunkProjection), nameof(HasChunkMap),
			nameof(HasChunkExplanation), nameof(IsLiveChunkMap), nameof(IsOfflineChunkMap),
			nameof(AggregationText), nameof(ChunkCountsText), nameof(ExactChunks),
			nameof(CanPause), nameof(CanResume), nameof(CanRetry), nameof(CanCancel),
			nameof(CanRemoveFromHistory), nameof(CanDeleteArtifacts), nameof(CanOpenFile),
			nameof(CanOpenContainingFolder), nameof(CanCopyUrl)
		};

		/// <summary>Command availability for the selected row, exposed for the toolbar.</summary>
		public bool CanPause => row?.Commands.CanPause == true;

		/// <summary>See <see cref="CatalogRowViewModel.Commands"/>.</summary>
		public bool CanResume => row?.Commands.CanResume == true;

		/// <summary>See <see cref="CatalogRowViewModel.Commands"/>.</summary>
		public bool CanRetry => row?.Commands.CanRetry == true;

		/// <summary>See <see cref="CatalogRowViewModel.Commands"/>.</summary>
		public bool CanCancel => row?.Commands.CanCancel == true;

		/// <summary>See <see cref="CatalogRowViewModel.Commands"/>.</summary>
		public bool CanRemoveFromHistory => row?.Commands.CanRemoveFromHistory == true;

		/// <summary>See <see cref="CatalogRowViewModel.Commands"/>.</summary>
		public bool CanDeleteArtifacts => row?.Commands.CanDeleteArtifacts == true;

		/// <summary>See <see cref="CatalogRowViewModel.Commands"/>.</summary>
		public bool CanOpenFile => row?.Commands.CanOpenFile == true;

		/// <summary>See <see cref="CatalogRowViewModel.Commands"/>.</summary>
		public bool CanOpenContainingFolder => row?.Commands.CanOpenContainingFolder == true;

		/// <summary>See <see cref="CatalogRowViewModel.Commands"/>.</summary>
		public bool CanCopyUrl => row?.Commands.CanCopyUrl == true;

		/// <summary>Replaces the described row.</summary>
		public void Select(CatalogRowViewModel? selected)
		{
			row = selected;

			filteredExactChunks = null;

			RaiseDerived();
		}

		/// <summary>Refreshes derived values after the row changed.</summary>
		public void RefreshRow()
		{
			filteredExactChunks = null;

			RaiseDerived();
		}

		private void RaiseDerived()
		{
			foreach (string name in DerivedNames)
				OnPropertyChanged(name);
		}
	}

	/// <summary>
	/// The application shell: the persistent catalog with search, filter and sort, the selection
	/// and its details, every operator command with its confirmation, in-app notifications, and
	/// the settings and theme surface (design 5).
	/// </summary>
	public sealed partial class MainShellViewModel : ObservableObject
	{
		private readonly IDownloadService downloads;

		private readonly ISettingsStore settingsStore;

		private readonly IConfirmationService confirmation;

		private readonly IPickerService picker;

		private readonly ILauncherService launcher;

		private readonly IClipboardService clipboard;

		private readonly IThemeService theme;

		private readonly IDialogOpener dialogs;

		private readonly Dictionary<Guid, CatalogRowViewModel> rowsById =
			new Dictionary<Guid, CatalogRowViewModel>();

		private AppSettings settings;

		/// <summary>Creates the shell.</summary>
		public MainShellViewModel(
			IDownloadService downloads,
			ISettingsStore settingsStore,
			IConfirmationService confirmation,
			IPickerService picker,
			ILauncherService launcher,
			IClipboardService clipboard,
			IThemeService theme,
			IDialogOpener dialogs)
		{
			this.downloads = downloads ?? throw new ArgumentNullException(nameof(downloads));
			this.settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
			this.confirmation = confirmation ?? throw new ArgumentNullException(nameof(confirmation));
			this.picker = picker ?? throw new ArgumentNullException(nameof(picker));
			this.launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
			this.clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
			this.theme = theme ?? throw new ArgumentNullException(nameof(theme));
			this.dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));

			Rows = new ObservableCollection<CatalogRowViewModel>();

			VisibleRows = new ObservableCollection<CatalogRowViewModel>();

			Notifications = new ObservableCollection<NotificationItem>();

			Details = new DetailsViewModel();

			var filters = new List<FilterItemViewModel>(StatusFormat.FilterOrder.Length);

			foreach (ECatalogFilter filter in StatusFormat.FilterOrder)
				filters.Add(new FilterItemViewModel(filter, StatusFormat.FilterLabel(filter)));

			Filters = filters;

			Sorts = new List<SortItemViewModel>
			{
				new(ECatalogSort.RecentUpdate, StatusFormat.SortLabel(ECatalogSort.RecentUpdate)),
				new(ECatalogSort.Name, StatusFormat.SortLabel(ECatalogSort.Name)),
				new(ECatalogSort.Progress, StatusFormat.SortLabel(ECatalogSort.Progress)),
				new(ECatalogSort.Size, StatusFormat.SortLabel(ECatalogSort.Size)),
				new(ECatalogSort.CreationDate, StatusFormat.SortLabel(ECatalogSort.CreationDate))
			};

			settings = AppSettings.CreateDefault();

			ActiveFilter = settings.SelectedFilter;

			ActiveSort = settings.SortPreference;

			ThemeColor = settings.ThemeColor;

			downloads.EntriesChanged += OnEntriesChanged;

			downloads.Notified += OnNotified;
		}

		/// <summary>Every retained row, in catalog order.</summary>
		public ObservableCollection<CatalogRowViewModel> Rows { get; }

		/// <summary>Rows matching the current search, filter and sort.</summary>
		public ObservableCollection<CatalogRowViewModel> VisibleRows { get; }

		/// <summary>Filter rail entries with counts.</summary>
		public IReadOnlyList<FilterItemViewModel> Filters { get; }

		/// <summary>Sort rail entries.</summary>
		public IReadOnlyList<SortItemViewModel> Sorts { get; }

		/// <summary>In-app notification history, newest first.</summary>
		public ObservableCollection<NotificationItem> Notifications { get; }

		/// <summary>The details pane.</summary>
		public DetailsViewModel Details { get; }

		/// <summary>Search text across name, URL, destination and status.</summary>
		[ObservableProperty]
		public partial string SearchText { get; set; } = string.Empty;

		/// <summary>The active filter.</summary>
		[ObservableProperty]
		public partial ECatalogFilter ActiveFilter { get; set; }

		/// <summary>The active sort.</summary>
		[ObservableProperty]
		public partial ECatalogSort ActiveSort { get; set; }

		/// <summary>The selected row.</summary>
		[ObservableProperty]
		public partial CatalogRowViewModel? SelectedRow { get; set; }

		/// <summary>Active theme accent.</summary>
		[ObservableProperty]
		public partial EThemeColor ThemeColor { get; set; }

		/// <summary>True while the shell is saving state on close.</summary>
		[ObservableProperty]
		public partial bool IsSaving { get; set; }

		/// <summary>True while startup or a long operation is busy.</summary>
		[ObservableProperty]
		public partial bool IsBusy { get; set; }

		/// <summary>Status line for the footer.</summary>
		[ObservableProperty]
		public partial string StatusLine { get; set; } = "Ready";

		/// <summary>True when the catalog is unreadable and writes are paused.</summary>
		[ObservableProperty]
		public partial bool IsCatalogBlocked { get; set; }

		/// <summary>Detail text for the blocked-catalog banner.</summary>
		[ObservableProperty]
		public partial string CatalogBlockDetail { get; set; } = string.Empty;

		/// <summary>The live settings mirror.</summary>
		public AppSettings Settings => settings;

		/// <summary>Text shown for the newest notification, empty when there is none.</summary>
		public string LatestNotificationText => Notifications.Count > 0 ? Notifications[0].Text : string.Empty;

		partial void OnSearchTextChanged(string value) => ReapplyView();

		partial void OnSelectedRowChanged(CatalogRowViewModel? value)
		{
			Details.Select(value);
		}

		partial void OnThemeColorChanged(EThemeColor value)
		{
			theme.Apply(value);

			settings.ThemeColor = value;
		}

		/// <summary>Loads settings and starts the transfer service.</summary>
		public async Task<StartupOutcome> StartupAsync(CancellationToken ct = default)
		{
			IsBusy = true;

			try
			{
				SettingsLoadResult loadedSettings = settingsStore.Load();

				settings = loadedSettings.Settings;

				ThemeColor = settings.ThemeColor;

				ActiveFilter = settings.SelectedFilter;

				ActiveSort = settings.SortPreference;

				ApplyTheme();

				// The persisted policy reaches the coordinator before it reconciles, so a change
				// the operator made takes effect on this startup rather than the next one.
				downloads.StartupResumePolicy = settings.StartupResumePolicy;

				if (loadedSettings.Outcome == ESettingsLoadOutcome.UnsupportedSchema)
				{
					Notify(new NotificationItem(
						ENotificationSeverity.Warning,
						"Settings used a schema this version cannot read, so defaults are in use.",
						loadedSettings.Detail));
				}
				else if (loadedSettings.Outcome == ESettingsLoadOutcome.CorruptRecoveredToDefaults)
				{
					Notify(new NotificationItem(
						ENotificationSeverity.Warning,
						"Settings were unreadable, so defaults are in use and the damaged file was kept.",
						loadedSettings.Detail));
				}

				StartupOutcome outcome = await downloads.StartupAsync(ct);

				IsCatalogBlocked = downloads.IsBlocked;

				if (outcome.LoadOutcome == ECatalogLoadOutcome.Unrecoverable
					|| outcome.LoadOutcome == ECatalogLoadOutcome.UnsupportedSchema)
				{
					CatalogBlockDetail = outcome.Detail ?? "The catalog could not be read.";

					Notify(new NotificationItem(
						ENotificationSeverity.Error,
						"The download catalog could not be read. Nothing has been overwritten.",
						CatalogBlockDetail));
				}
				else if (outcome.LoadOutcome == ECatalogLoadOutcome.RecoveredFromBackup)
				{
					Notify(new NotificationItem(
						ENotificationSeverity.Warning,
						"The catalog was damaged, so the previous valid generation was restored.",
						outcome.Detail));
				}

				RebuildRows();

				ReapplyView();

				StatusLine = outcome.EntryCount + " downloads loaded" +
					(outcome.MarkedInterrupted > 0
						? "; " + outcome.MarkedInterrupted + " interrupted"
						: string.Empty) +
					(outcome.AutoResumed > 0
						? "; " + outcome.AutoResumed + " auto-resumed"
						: string.Empty);

				return outcome;
			}
			finally
			{
				IsBusy = false;
			}
		}

		/// <summary>Coordinates shutdown: save state, then release the engine.</summary>
		public Task ShutdownAsync(CancellationToken ct = default)
		{
			IsSaving = true;

			StatusLine = "Saving state…";

			SaveSettings();

			return downloads.ShutdownAsync(ct);
		}

		/// <summary>Writes the current settings document.</summary>
		public void SaveSettings()
		{
			try
			{
				settingsStore.Save(settings);
			}
			catch (Exception ex)
			{
				Notify(new NotificationItem(
					ENotificationSeverity.Error,
					"Settings could not be saved.",
					ex.Message));
			}
		}

		/// <summary>Applies the selected accent to the theme.</summary>
		public void ApplyTheme()
		{
			theme.Apply(ThemeColor);
		}

		// ------------------------------------------------------------------
		// Operator commands
		// ------------------------------------------------------------------

		/// <summary>Index of the active filter in the rail, for the ListBox binding.</summary>
		public int ActiveFilterIndex
		{
			get
			{
				int index = IndexOfFilter(ActiveFilter);

				return index < 0 ? 0 : index;
			}
			set
			{
				if (value >= 0 && value < Filters.Count)
					ActiveFilter = Filters[value].Filter;
			}
		}

		/// <summary>Index of the active sort in the rail, for the ComboBox binding.</summary>
		public int ActiveSortIndex
		{
			get
			{
				int index = IndexOfSort(ActiveSort);

				return index < 0 ? 0 : index;
			}
			set
			{
				if (value >= 0 && value < Sorts.Count)
					ActiveSort = Sorts[value].Sort;
			}
		}

		/// <summary>How many entries the catalog retains, in words.</summary>
		public string RetainedText => Rows.Count.ToString(CultureInfo.InvariantCulture) +
			(Rows.Count == 1 ? " entry retained" : " entries retained");

		/// <summary>How many entries the current view shows, in words.</summary>
		public string ShownText => VisibleRows.Count.ToString(CultureInfo.InvariantCulture) +
			(VisibleRows.Count == 1 ? " shown" : " shown");

		partial void OnActiveFilterChanged(ECatalogFilter value)
		{
			settings.SelectedFilter = value;

			OnPropertyChanged(nameof(ActiveFilterIndex));

			ReapplyView();
		}

		partial void OnActiveSortChanged(ECatalogSort value)
		{
			settings.SortPreference = value;

			OnPropertyChanged(nameof(ActiveSortIndex));

			ReapplyView();
		}

		/// <summary>Builds the new-download sheet and starts the download if it is accepted.</summary>
		[RelayCommand]
		public async Task NewDownloadAsync()
		{
			var draft = new NewDownloadViewModel(downloads, settings);

			if (!await dialogs.OpenNewDownloadAsync(draft))
				return;

			// An occupied destination needs an explicit exact-path confirmation; the safe
			// suggestion is offered first so the default action never destroys a file.
			if (draft.DestinationExists)
			{
				bool overwrite = await confirmation.ConfirmAsync(draft.OverwriteConfirmation());

				if (!overwrite)
				{
					Notify(new NotificationItem(
						ENotificationSeverity.Information,
						"Overwrite declined. Nothing was started.",
						"Use the suggested name '" + draft.SafeAlternativeName + "' to keep both files."));

					return;
				}
			}

			NewDownloadRequest request = draft.BuildRequest();

			await RunCommandAsync("Started", () => downloads.StartAsync(request));
		}

		/// <summary>Builds the settings sheet and applies it if accepted.</summary>
		[RelayCommand]
		public async Task OpenSettingsAsync()
		{
			var sheet = new SettingsViewModel(settings);

			if (!await dialogs.OpenSettingsAsync(sheet))
				return;

			if (!sheet.IsValid)
			{
				Notify(new NotificationItem(
					ENotificationSeverity.Error,
					"Settings were not applied because some values are out of range.",
					string.Join(Environment.NewLine, sheet.Validate())));

				return;
			}

			// Deleting a download directory or turning checkpoints off has consequences the
			// operator must see before the values are committed.
			if (sheet.ShowCheckpointWarning)
			{
				bool accepted = await confirmation.ConfirmAsync(new ConfirmationRequest
				{
					Title = "Disable checkpoints",
					Message = sheet.CheckpointWarning,
					ConfirmLabel = "Disable checkpoints",
					Severity = EConfirmationSeverity.Danger
				});

				if (!accepted)
					return;
			}

			AppSettings committed = sheet.Commit();

			CommitSettings(committed);

			ApplyEngineSettings(committed.Engine.ToFileTransferSettings());
		}

		private int IndexOfFilter(ECatalogFilter filter)
		{
			for (int i = 0; i < Filters.Count; i++)
			{
				if (Filters[i].Filter == filter)
					return i;
			}

			return -1;
		}

		private int IndexOfSort(ECatalogSort sort)
		{
			for (int i = 0; i < Sorts.Count; i++)
			{
				if (Sorts[i].Sort == sort)
					return i;
			}

			return -1;
		}

		/// <summary>Pauses the selected live job.</summary>
		[RelayCommand]
		public async Task PauseSelectedAsync()
		{
			if (SelectedRow == null)
				return;

			await RunCommandAsync(
				"Paused",
				() => downloads.PauseAsync(SelectedRow.DownloadId));
		}

		/// <summary>Resumes the selected job or persisted item.</summary>
		[RelayCommand]
		public async Task ResumeSelectedAsync()
		{
			if (SelectedRow == null)
				return;

			await RunCommandAsync(
				"Resumed",
				() => downloads.ResumeAsync(SelectedRow.DownloadId));
		}

		/// <summary>Restarts the selected offline item.</summary>
		[RelayCommand]
		public async Task RetrySelectedAsync()
		{
			if (SelectedRow == null)
				return;

			await RunCommandAsync(
				"Restarted",
				() => downloads.RetryAsync(SelectedRow.DownloadId));
		}

		/// <summary>Cancels keeping the partial download.</summary>
		[RelayCommand]
		public Task CancelKeepingPartialAsync()
		{
			return CancelAsync(deletePartial: false);
		}

		/// <summary>Cancels and deletes the partial download.</summary>
		[RelayCommand]
		public Task CancelDeletingPartialAsync()
		{
			return CancelAsync(deletePartial: true);
		}

		/// <summary>Removes an inactive entry from history, preserving files.</summary>
		[RelayCommand]
		public async Task RemoveFromHistoryAsync()
		{
			if (SelectedRow == null)
				return;

			CatalogRowViewModel row = SelectedRow;

			if (!row.Commands.CanRemoveFromHistory)
				return;

			bool confirmed = await confirmation.ConfirmAsync(new ConfirmationRequest
			{
				Title = "Remove from history",
				Message = "This removes '" + row.Title + "' from the catalog only. " +
					"The downloaded file and any checkpoint are left untouched.",
				ExactPath = row.DestinationText,
				ConfirmLabel = "Remove from history",
				Severity = EConfirmationSeverity.Information
			});

			if (!confirmed)
				return;

			CommandResult result = downloads.RemoveFromHistory(row.DownloadId);

			Report(result, "Removed from history");
		}

		/// <summary>Clears every inactive entry after confirmation.</summary>
		[RelayCommand]
		public async Task ClearHistoryAsync()
		{
			int inactive = Rows.Count(r => r.Commands.CanRemoveFromHistory);

			if (inactive == 0)
			{
				Notify(new NotificationItem(
					ENotificationSeverity.Information,
					"There is no inactive history to clear.",
					null));

				return;
			}

			bool confirmed = await confirmation.ConfirmAsync(new ConfirmationRequest
			{
				Title = "Clear history",
				Message = "This removes " + inactive + " inactive " +
					(inactive == 1 ? "entry" : "entries") +
					" from the catalog. Active and paused downloads are kept, and no file is deleted.",
				ConfirmLabel = "Clear " + inactive + " " + (inactive == 1 ? "entry" : "entries"),
				Severity = EConfirmationSeverity.Destructive
			});

			if (!confirmed)
				return;

			Report(downloads.ClearHistory(), "History cleared");
		}

		/// <summary>Deletes an inactive item's own artifacts after exact-path confirmation.</summary>
		[RelayCommand]
		public async Task DeleteArtifactsAsync()
		{
			if (SelectedRow == null)
				return;

			CatalogRowViewModel row = SelectedRow;

			if (!row.Commands.CanDeleteArtifacts)
				return;

			bool confirmed = await confirmation.ConfirmAsync(new ConfirmationRequest
			{
				Title = "Delete local artifacts",
				Message = "This permanently deletes the downloaded file and its checkpoint for '" +
					row.Title + "'. Only this download's own files are removed; no folder is " +
					"searched or deleted. The catalog entry stays so the record survives.",
				ExactPath = row.DestinationText,
				RequireTypedPath = true,
				ConfirmLabel = "Delete artifacts",
				Severity = EConfirmationSeverity.Destructive
			});

			if (!confirmed)
				return;

			Report(downloads.DeleteArtifacts(row.DownloadId, row.DestinationText), "Artifacts deleted");
		}

		/// <summary>Opens the completed file with the desktop association.</summary>
		[RelayCommand]
		public async Task OpenFileAsync()
		{
			if (SelectedRow == null || !SelectedRow.Commands.CanOpenFile)
				return;

			LaunchOutcome outcome = await launcher.OpenFileAsync(SelectedRow.DestinationText);

			Report(outcome);
		}

		/// <summary>Reveals the file in its containing folder.</summary>
		[RelayCommand]
		public async Task OpenContainingFolderAsync()
		{
			if (SelectedRow == null || !SelectedRow.Commands.CanOpenContainingFolder)
				return;

			LaunchOutcome outcome = await launcher.OpenContainingFolderAsync(SelectedRow.DestinationText);

			Report(outcome);
		}

		/// <summary>Copies the source URL.</summary>
		[RelayCommand]
		public async Task CopyUrlAsync()
		{
			if (SelectedRow == null || !SelectedRow.Commands.CanCopyUrl)
				return;

			bool copied = await clipboard.TrySetTextAsync(SelectedRow.UrlText);

			Notify(new NotificationItem(
				copied ? ENotificationSeverity.Success : ENotificationSeverity.Warning,
				copied ? "Source URL copied." : "The clipboard rejected the URL.",
				null,
				SelectedRow.DownloadId));
		}

		/// <summary>
		/// Acknowledges an unreadable catalog after confirmation, preserving every existing byte
		/// as evidence before a fresh catalog begins (spec 4.4).
		/// </summary>
		[RelayCommand]
		public async Task AcknowledgeCatalogAsync()
		{
			bool confirmed = await confirmation.ConfirmAsync(new ConfirmationRequest
			{
				Title = "Catalog unreadable",
				Message = "The catalog and its backup could not be read. Acknowledging archives " +
					"both files unchanged and starts a fresh, empty catalog. No downloaded file " +
					"or checkpoint is deleted.",
				ConfirmLabel = "Archive and start fresh",
				Severity = EConfirmationSeverity.Destructive
			});

			if (!confirmed)
				return;

			Report(downloads.AcknowledgeUnreadableCatalog(), "Catalog acknowledged");

			IsCatalogBlocked = downloads.IsBlocked;

			CatalogBlockDetail = string.Empty;
		}

		/// <summary>Reconciles every row against the disk.</summary>
		[RelayCommand]
		public void Refresh()
		{
			Report(downloads.Refresh(), "Reconciled");
		}

		/// <summary>Imports checkpoints from an explicitly chosen folder.</summary>
		[RelayCommand]
		public async Task ImportCheckpointsAsync()
		{
			string? directory = await picker.PickFolderAsync(
				DEFAULT_IMPORT_SEED(settings),
				"Choose the folder containing .ftxmeta checkpoints");

			if (string.IsNullOrEmpty(directory))
				return;

			ImportSummary summary = await downloads.ImportAsync(directory);

			Notify(new NotificationItem(
				summary.Imported + summary.Merged > 0
					? ENotificationSeverity.Success
					: ENotificationSeverity.Information,
				"Import from '" + directory + "': " + summary.Imported + " added, " +
					summary.Merged + " merged, " +
					(summary.SkippedCorrupt + summary.SkippedUnsupportedVersion +
						summary.SkippedStreamArtifacts) + " skipped.",
				summary.Notes.Count > 0 ? string.Join(Environment.NewLine, summary.Notes) : null));
		}

		/// <summary>Browses to a destination folder for the new-download dialog.</summary>
		[RelayCommand]
		public Task<string?> BrowseForFolderAsync(string? initial)
		{
			return picker.PickFolderAsync(initial, "Choose the download folder");
		}

		/// <summary>Starts a validated new download.</summary>
		public Task<CommandResult> StartNewDownloadAsync(NewDownloadRequest request)
		{
			return downloads.StartAsync(request);
		}

		/// <summary>Applies engine settings, honouring the idle gate.</summary>
		public void ApplyEngineSettings(FileTransferSettings engineSettings)
		{
			Report(downloads.ApplyEngineSettingsWhenIdle(engineSettings), "Engine settings");
		}

		/// <summary>Replaces the settings mirror and persists it.</summary>
		public void CommitSettings(AppSettings updated)
		{
			settings = updated ?? throw new ArgumentNullException(nameof(updated));

			ThemeColor = settings.ThemeColor;

			ActiveFilter = settings.SelectedFilter;

			ActiveSort = settings.SortPreference;

			SaveSettings();
		}

		// ------------------------------------------------------------------
		// View maintenance
		// ------------------------------------------------------------------

		private void OnEntriesChanged(object? sender, IReadOnlyList<CatalogEntry> changed)
		{
			// Removal is signalled by absence: a history clear or a remove leaves the row list
			// shorter, so rows that no longer exist in the catalog must go from the view too.
			HashSet<Guid> retained = new HashSet<Guid>(
				downloads.Entries.Select(e => e.DownloadId));

			for (int i = Rows.Count - 1; i >= 0; i--)
			{
				if (retained.Contains(Rows[i].DownloadId))
					continue;

				Guid gone = Rows[i].DownloadId;

				if (SelectedRow != null && SelectedRow.DownloadId == gone)
					SelectedRow = null;

				rowsById.Remove(gone);

				Rows.RemoveAt(i);
			}

			foreach (CatalogEntry entry in changed)
			{
				if (rowsById.TryGetValue(entry.DownloadId, out CatalogRowViewModel? row))
				{
					row.Apply(entry);

					continue;
				}

				var created = new CatalogRowViewModel(entry);

				rowsById[entry.DownloadId] = created;

				Rows.Add(created);
			}

			ReapplyView();

			Details.RefreshRow();

			if (LatestNotificationText != null)
				OnPropertyChanged(nameof(LatestNotificationText));
		}

		private void OnNotified(object? sender, CatalogNotification notification)
		{
			Notify(NotificationItem.From(notification));
		}

		private void Notify(NotificationItem item)
		{
			Notifications.Insert(0, item);

			while (Notifications.Count > 50)
				Notifications.RemoveAt(Notifications.Count - 1);

			StatusLine = item.Text;

			OnPropertyChanged(nameof(LatestNotificationText));
		}

		private void RebuildRows()
		{
			rowsById.Clear();

			Rows.Clear();

			VisibleRows.Clear();

			SelectedRow = null;

			foreach (CatalogEntry entry in downloads.Entries)
			{
				var row = new CatalogRowViewModel(entry);

				rowsById[entry.DownloadId] = row;

				Rows.Add(row);
			}
		}

		private void ReapplyView()
		{
			string needle = SearchText.Trim().ToLowerInvariant();

			IEnumerable<CatalogRowViewModel> view = Rows;

			if (needle.Length > 0)
				view = view.Where(r => r.SearchText.Contains(needle, StringComparison.Ordinal));

			view = view.Where(r => StatusFormat.MatchesFilter(
				r.Presentation.DisplayStatus,
				r.Record.LastKnownLifecycle,
				ActiveFilter));

			IEnumerable<CatalogRowViewModel> sorted = ActiveSort switch
			{
				ECatalogSort.Name => view
					.OrderBy(r => r.Title, StringComparer.OrdinalIgnoreCase)
					.ThenBy(r => r.DownloadId),

				ECatalogSort.Progress => view
					.OrderByDescending(r => r.ProgressPercent ?? -1d)
					.ThenBy(r => r.DownloadId),

				ECatalogSort.Size => view
					.OrderByDescending(r => r.Record.TotalBytes < 0 ? -1L : r.Record.TotalBytes)
					.ThenBy(r => r.DownloadId),

				ECatalogSort.CreationDate => view
					.OrderByDescending(r => r.Record.CreatedUtc)
					.ThenBy(r => r.DownloadId),

				_ => view
					.OrderByDescending(r => r.Record.UpdatedUtc)
					.ThenBy(r => r.DownloadId)
			};

			List<CatalogRowViewModel> wanted = sorted.ToList();

			// Preserve row identity: only add, remove or move what actually changed, so focus
			// and selection survive a progress tick (spec 5.2).
			if (!VisibleRows.SequenceEqual(wanted, ReferenceComparer.Instance))
			{
				var keep = new HashSet<CatalogRowViewModel>(wanted);

				for (int i = VisibleRows.Count - 1; i >= 0; i--)
				{
					if (!keep.Contains(VisibleRows[i]))
						VisibleRows.RemoveAt(i);
				}

				for (int i = 0; i < wanted.Count; i++)
				{
					if (i < VisibleRows.Count && ReferenceEquals(VisibleRows[i], wanted[i]))
						continue;

					VisibleRows.Insert(i, wanted[i]);
				}

				for (int i = VisibleRows.Count - 1; i >= wanted.Count; i--)
					VisibleRows.RemoveAt(i);
			}

			UpdateFilterCounts();

			OnPropertyChanged(nameof(RetainedText));
			OnPropertyChanged(nameof(ShownText));
		}

		private void UpdateFilterCounts()
		{
			string needle = SearchText.Trim().ToLowerInvariant();

			IEnumerable<CatalogRowViewModel> searched = needle.Length == 0
				? Rows
				: Rows.Where(r => r.SearchText.Contains(needle, StringComparison.Ordinal));

			List<CatalogRowViewModel> baseRows = searched.ToList();

			foreach (FilterItemViewModel filter in Filters)
			{
				filter.Count = filter.Filter == ECatalogFilter.All
					? baseRows.Count
					: baseRows.Count(r => StatusFormat.MatchesFilter(
						r.Presentation.DisplayStatus,
						r.Record.LastKnownLifecycle,
						filter.Filter));
			}
		}

		private async Task CancelAsync(bool deletePartial)
		{
			if (SelectedRow == null)
				return;

			CatalogRowViewModel row = SelectedRow;

			if (!row.Commands.CanCancel)
				return;

			var request = new ConfirmationRequest
			{
				Title = deletePartial ? "Cancel and delete partial" : "Cancel and keep partial",
				Message = deletePartial
					? "This stops '" + row.Title + "' and deletes the partial file and its " +
						"checkpoint. Progress cannot be recovered afterwards."
					: "This stops '" + row.Title + "' and keeps the partial file and its " +
						"checkpoint, so the download can be resumed later.",
				ExactPath = row.DestinationText,
				RequireTypedPath = deletePartial,
				ConfirmLabel = deletePartial ? "Cancel and delete" : "Cancel and keep",
				Severity = deletePartial
					? EConfirmationSeverity.Destructive
					: EConfirmationSeverity.Information
			};

			if (!await confirmation.ConfirmAsync(request))
				return;

			await RunCommandAsync(
				deletePartial ? "Cancelled, partial deleted" : "Cancelled, partial kept",
				() => downloads.CancelAsync(row.DownloadId, deletePartial));
		}

		private async Task RunCommandAsync(string successLabel, Func<Task<CommandResult>> command)
		{
			IsBusy = true;

			try
			{
				Report(await command(), successLabel);
			}
			finally
			{
				IsBusy = false;
			}
		}

		/// <summary>
		/// Reports an exception that escaped a window-level handler. Genuine UI event handlers
		/// cannot return a Task, so this is the single place that turns one into a visible,
		/// copyable notification instead of an unobserved failure.
		/// </summary>
		public void ReportUnexpected(Exception ex)
		{
			Notify(new NotificationItem(
				ENotificationSeverity.Error,
				"An operation did not complete.",
				ex.GetType().Name + ": " + ex.Message));
		}

		private void Report(CommandResult result, string successLabel)
		{
			Notify(new NotificationItem(
				result.Succeeded ? ENotificationSeverity.Success : ENotificationSeverity.Error,
				result.Succeeded ? successLabel + ": " + result.Message : result.Message,
				result.Diagnostic));
		}

		private void Report(LaunchOutcome outcome)
		{
			Notify(new NotificationItem(
				outcome.Succeeded ? ENotificationSeverity.Success : ENotificationSeverity.Warning,
				outcome.Message,
				outcome.Diagnostic));
		}

		private static string? DEFAULT_IMPORT_SEED(AppSettings settings)
		{
			return string.IsNullOrWhiteSpace(settings.DefaultDownloadDirectory)
				? null
				: settings.DefaultDownloadDirectory;
		}

		private sealed class ReferenceComparer : IEqualityComparer<CatalogRowViewModel>
		{
			public static readonly ReferenceComparer Instance = new ReferenceComparer();

			public bool Equals(CatalogRowViewModel? x, CatalogRowViewModel? y) => ReferenceEquals(x, y);

			public int GetHashCode(CatalogRowViewModel obj) => obj.GetHashCode();
		}
	}
}
