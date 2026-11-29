using System;
using System.Collections.Generic;
using System.Globalization;

using CommunityToolkit.Mvvm.ComponentModel;

using HereticalSolutions.BeaverDamLoader.Models;
using HereticalSolutions.Networking.FileTransfer;

namespace HereticalSolutions.BeaverDamLoader.ViewModels
{
	/// <summary>
	/// The settings sheet (design 5.6, spec 4.5). Engine values are validated here and projected
	/// into the packaged settings object; they reach a live client only through the coordinator's
	/// idle gate, so applying settings can never dispose an active or paused runner.
	/// </summary>
	public sealed partial class SettingsViewModel : ObservableObject
	{
		private readonly AppSettings working;

		/// <summary>Creates the sheet over a copy of the current settings.</summary>
		public SettingsViewModel(AppSettings current)
		{
			working = current.Clone();

			DefaultDownloadDirectory = working.DefaultDownloadDirectory;
			StartupResumePolicy = working.StartupResumePolicy;
			ThemeColor = working.ThemeColor;
			SelectedFilter = working.SelectedFilter;
			SortPreference = working.SortPreference;

			EngineSettings engine = working.Engine;

			ChunkSizeBytes = engine.ChunkSizeBytes;
			MaxChannels = engine.MaxChannels;
			IoBufferSize = engine.IoBufferSize;
			MaxChunkRetries = engine.MaxChunkRetries;
			MaxRetryDelayMs = engine.MaxRetryDelayMs;
			ConnectTimeoutMs = engine.ConnectTimeoutMs;
			AllowStreamFallback = engine.AllowStreamFallback;
			WriteCheckpoints = engine.WriteCheckpoints;
			CheckpointMinIntervalMs = engine.CheckpointMinIntervalMs;
			UserAgent = engine.UserAgent;
			ChecksumAlgorithm = engine.ChecksumType;
		}

		/// <summary>Default destination folder for new downloads.</summary>
		[ObservableProperty]
		public partial string DefaultDownloadDirectory { get; set; }

		/// <summary>Startup resume behaviour.</summary>
		[ObservableProperty]
		public partial EStartupResumePolicy StartupResumePolicy { get; set; }

		/// <summary>Accent colour.</summary>
		[ObservableProperty]
		public partial EThemeColor ThemeColor { get; set; }

		/// <summary>Filter remembered for the next start.</summary>
		[ObservableProperty]
		public partial ECatalogFilter SelectedFilter { get; set; }

		/// <summary>Sort remembered for the next start.</summary>
		[ObservableProperty]
		public partial ECatalogSort SortPreference { get; set; }

		/// <summary>Chunk size in bytes.</summary>
		[ObservableProperty]
		public partial int ChunkSizeBytes { get; set; }

		/// <summary>Concurrent range channels per job.</summary>
		[ObservableProperty]
		public partial int MaxChannels { get; set; }

		/// <summary>Per-channel I/O buffer size.</summary>
		[ObservableProperty]
		public partial int IoBufferSize { get; set; }

		/// <summary>Transport attempts per chunk.</summary>
		[ObservableProperty]
		public partial int MaxChunkRetries { get; set; }

		/// <summary>Retry backoff ceiling in milliseconds.</summary>
		[ObservableProperty]
		public partial int MaxRetryDelayMs { get; set; }

		/// <summary>Connect timeout in milliseconds.</summary>
		[ObservableProperty]
		public partial int ConnectTimeoutMs { get; set; }

		/// <summary>Whether a job may fall back to the stream pipeline.</summary>
		[ObservableProperty]
		public partial bool AllowStreamFallback { get; set; }

		/// <summary>Whether the engine writes checkpoints at all.</summary>
		[ObservableProperty]
		public partial bool WriteCheckpoints { get; set; }

		/// <summary>Minimum interval between throttled checkpoint writes.</summary>
		[ObservableProperty]
		public partial int CheckpointMinIntervalMs { get; set; }

		/// <summary>User-Agent sent on every request.</summary>
		[ObservableProperty]
		public partial string UserAgent { get; set; }

		/// <summary>Checksum algorithm preselected for new downloads.</summary>
		[ObservableProperty]
		public partial EChecksumType ChecksumAlgorithm { get; set; }

		/// <summary>
		/// The restart-resume warning that disabling checkpoints creates. It is text, not an
		/// icon, so the consequence survives a colour-blind or high-contrast display.
		/// </summary>
		public string CheckpointWarning => WriteCheckpoints
			? string.Empty
			: "Checkpoints off: an interrupted download cannot be resumed. Pause, cancel or a " +
				"crash means starting the whole file again. Known-size and range-discovery " +
				"transfers stop writing .ftxmeta files entirely.";

		/// <summary>True when the checkpoint warning must be shown.</summary>
		public bool ShowCheckpointWarning => !WriteCheckpoints;

		/// <summary>True when the engine values can be projected into a client.</summary>
		public bool IsValid => Validate().Count == 0;

		/// <summary>Validates every engine field, returning one message per problem.</summary>
		public IReadOnlyList<string> Validate()
		{
			return Engine().Validate();
		}

		/// <summary>Projects the edited values into the engine settings object.</summary>
		public FileTransferSettings ToFileTransferSettings()
		{
			return Engine().ToFileTransferSettings();
		}

		/// <summary>Builds the working engine settings from the edited fields.</summary>
		public EngineSettings Engine()
		{
			return new EngineSettings
			{
				ChunkSizeBytes = ChunkSizeBytes,
				MaxChannels = MaxChannels,
				IoBufferSize = IoBufferSize,
				MaxChunkRetries = MaxChunkRetries,
				MaxRetryDelayMs = MaxRetryDelayMs,
				ConnectTimeoutMs = ConnectTimeoutMs,
				AllowStreamFallback = AllowStreamFallback,
				WriteCheckpoints = WriteCheckpoints,
				CheckpointMinIntervalMs = CheckpointMinIntervalMs,
				UserAgent = UserAgent ?? string.Empty,
				ChecksumType = ChecksumAlgorithm
			};
		}

		/// <summary>Materialises the edited settings as a full <see cref="AppSettings"/>.</summary>
		public AppSettings Commit()
		{
			working.DefaultDownloadDirectory = DefaultDownloadDirectory.Trim();
			working.StartupResumePolicy = StartupResumePolicy;
			working.ThemeColor = ThemeColor;
			working.SelectedFilter = SelectedFilter;
			working.SortPreference = SortPreference;
			working.Engine = Engine();

			return working.Clone();
		}

		/// <summary>Replaces the engine block with the packaged engine's own defaults.</summary>
		public void ResetEngineToDefaults()
		{
			EngineSettings defaults = EngineSettings.FromEngineDefaults();

			ChunkSizeBytes = defaults.ChunkSizeBytes;
			MaxChannels = defaults.MaxChannels;
			IoBufferSize = defaults.IoBufferSize;
			MaxChunkRetries = defaults.MaxChunkRetries;
			MaxRetryDelayMs = defaults.MaxRetryDelayMs;
			ConnectTimeoutMs = defaults.ConnectTimeoutMs;
			AllowStreamFallback = defaults.AllowStreamFallback;
			WriteCheckpoints = defaults.WriteCheckpoints;
			CheckpointMinIntervalMs = defaults.CheckpointMinIntervalMs;
			UserAgent = defaults.UserAgent;
			ChecksumAlgorithm = defaults.ChecksumType;
		}

		/// <summary>Label for a startup policy choice.</summary>
		public static string StartupPolicyLabel(EStartupResumePolicy policy)
		{
			return policy switch
			{
				EStartupResumePolicy.AutomaticResumable =>
					"Automatically resume valid interrupted ranged downloads",
				_ => "Manual: I start every download myself"
			};
		}

		/// <summary>Human-readable byte size for the chunk and buffer fields.</summary>
		public static string DescribeBytes(int bytes)
		{
			return Services.Formatting.TransferFormatting.FormatBytes(bytes);
		}

		/// <summary>Human-readable milliseconds.</summary>
		public static string DescribeMilliseconds(int milliseconds)
		{
			return milliseconds.ToString(CultureInfo.InvariantCulture) + " ms";
		}

		partial void OnWriteCheckpointsChanged(bool value)
		{
			OnPropertyChanged(nameof(CheckpointWarning));
			OnPropertyChanged(nameof(ShowCheckpointWarning));
		}
	}
}
