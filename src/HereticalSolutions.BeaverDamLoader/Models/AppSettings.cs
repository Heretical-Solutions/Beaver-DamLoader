using System;
using System.Collections.Generic;
using System.Globalization;

using HereticalSolutions.Networking.FileTransfer;

namespace HereticalSolutions.BeaverDamLoader.Models
{
	/// <summary>How the application treats resumable interruptions at startup (BD-08).</summary>
	public enum EStartupResumePolicy
	{
		/// <summary>Reconcile and present items; the operator starts every transfer.</summary>
		Manual,

		/// <summary>Automatically resume valid interrupted ranged downloads once.</summary>
		AutomaticResumable
	}

	/// <summary>Selectable Pip-Boy primary colour (design 12).</summary>
	public enum EThemeColor
	{
		/// <summary>Phosphor green, the default.</summary>
		Phosphor,

		/// <summary>Amber option.</summary>
		Amber
	}

	/// <summary>Catalog filter rail selection (spec 5.2).</summary>
	public enum ECatalogFilter
	{
		/// <summary>Every retained entry.</summary>
		All,

		/// <summary>Queued, probing, downloading, finalizing or verifying.</summary>
		Active,

		/// <summary>Paused in this process; still occupies its destination.</summary>
		Paused,

		/// <summary>Completed with the destination present.</summary>
		Completed,

		/// <summary>Failed.</summary>
		Failed,

		/// <summary>Expected artifacts are missing.</summary>
		Missing
	}

	/// <summary>Catalog sort order (spec 5.2).</summary>
	public enum ECatalogSort
	{
		/// <summary>Most recently updated first.</summary>
		RecentUpdate,

		/// <summary>Display name, ordinal case-insensitive, stable by identity.</summary>
		Name,

		/// <summary>Highest determinate progress first; indeterminate last.</summary>
		Progress,

		/// <summary>Largest known size first; unknown last.</summary>
		Size,

		/// <summary>Newest creation first.</summary>
		CreationDate
	}

	/// <summary>
	/// The product's mirror of the engine knobs the design exposes (spec 4.5, 11). Values are
	/// validated here so the UI can report a precise reason, then projected into a
	/// <see cref="FileTransferSettings"/> for a newly constructed client.
	/// </summary>
	public sealed class EngineSettings
	{
		/// <summary>Inclusive minimum chunk size.</summary>
		public const int MinChunkSizeBytes = 4 * 1024;

		/// <summary>Inclusive maximum chunk size.</summary>
		public const int MaxChunkSizeBytes = 1024 * 1024 * 1024;

		/// <summary>Inclusive minimum channels per job.</summary>
		public const int MinMaxChannels = 1;

		/// <summary>Inclusive maximum channels per job.</summary>
		public const int MaxMaxChannels = 64;

		/// <summary>Inclusive minimum I/O buffer size.</summary>
		public const int MinIoBufferSize = 4 * 1024;

		/// <summary>Inclusive maximum I/O buffer size.</summary>
		public const int MaxIoBufferSize = 64 * 1024 * 1024;

		/// <summary>Inclusive maximum per-chunk attempts.</summary>
		public const int MaxMaxChunkRetries = 100;

		/// <summary>Inclusive maximum retry-delay cap in milliseconds.</summary>
		public const int MaxMaxRetryDelayMs = 600_000;

		/// <summary>Inclusive minimum connect timeout in milliseconds.</summary>
		public const int MinConnectTimeoutMs = 1_000;

		/// <summary>Inclusive maximum connect timeout in milliseconds.</summary>
		public const int MaxConnectTimeoutMs = 600_000;

		/// <summary>Inclusive maximum checkpoint write interval in milliseconds.</summary>
		public const int MaxCheckpointMinIntervalMs = 600_000;

		/// <summary>Maximum User-Agent length.</summary>
		public const int MaxUserAgentLength = 512;

		/// <summary>Chunk size in bytes.</summary>
		public int ChunkSizeBytes { get; set; }

		/// <summary>Simultaneous range channels per job.</summary>
		public int MaxChannels { get; set; }

		/// <summary>Per-channel I/O buffer size.</summary>
		public int IoBufferSize { get; set; }

		/// <summary>Transport attempts per chunk before the chunk fails.</summary>
		public int MaxChunkRetries { get; set; }

		/// <summary>Ceiling on exponential retry backoff.</summary>
		public int MaxRetryDelayMs { get; set; }

		/// <summary>TCP+TLS connect timeout.</summary>
		public int ConnectTimeoutMs { get; set; }

		/// <summary>Whether a job may fall back to the whole-body stream pipeline.</summary>
		public bool AllowStreamFallback { get; set; }

		/// <summary>Whether the engine writes <c>.ftxmeta</c> checkpoints at all.</summary>
		public bool WriteCheckpoints { get; set; }

		/// <summary>Minimum interval between throttled checkpoint writes.</summary>
		public int CheckpointMinIntervalMs { get; set; }

		/// <summary>Sent on every request; empty omits the header.</summary>
		public string UserAgent { get; set; } = string.Empty;

		/// <summary>Checksum algorithm preselected for new downloads.</summary>
		public EChecksumType ChecksumType { get; set; } = EChecksumType.Sha256;

		/// <summary>
		/// Produces the defaults straight from the engine's own <see cref="FileTransferSettings"/>,
		/// so product defaults cannot drift from the packaged core (spec 11).
		/// </summary>
		public static EngineSettings FromEngineDefaults()
		{
			var engine = new FileTransferSettings();

			return new EngineSettings
			{
				ChunkSizeBytes = engine.ChunkSizeBytes,
				MaxChannels = engine.MaxChannels,
				IoBufferSize = engine.IoBufferSize,
				MaxChunkRetries = engine.MaxChunkRetries,
				MaxRetryDelayMs = engine.MaxRetryDelayMs,
				ConnectTimeoutMs = engine.ConnectTimeoutMs,
				AllowStreamFallback = engine.AllowStreamFallback,
				WriteCheckpoints = engine.WriteCheckpoints,
				CheckpointMinIntervalMs = engine.CheckpointMinIntervalMs,
				UserAgent = engine.UserAgent,
				ChecksumType = engine.ChecksumType
			};
		}

		/// <summary>Creates an independent copy set to the engine defaults.</summary>
		public EngineSettings Clone()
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
				UserAgent = UserAgent,
				ChecksumType = ChecksumType
			};
		}

		/// <summary>
		/// Validates every field. Returns one message per offending field, empty when the set
		/// is usable.
		/// </summary>
		public IReadOnlyList<string> Validate()
		{
			var errors = new List<string>();

			AddRange(errors, nameof(ChunkSizeBytes), ChunkSizeBytes, MinChunkSizeBytes, MaxChunkSizeBytes);
			AddRange(errors, nameof(MaxChannels), MaxChannels, MinMaxChannels, MaxMaxChannels);
			AddRange(errors, nameof(IoBufferSize), IoBufferSize, MinIoBufferSize, MaxIoBufferSize);
			AddRange(errors, nameof(MaxChunkRetries), MaxChunkRetries, 0, MaxMaxChunkRetries);
			AddRange(errors, nameof(MaxRetryDelayMs), MaxRetryDelayMs, 0, MaxMaxRetryDelayMs);
			AddRange(errors, nameof(ConnectTimeoutMs), ConnectTimeoutMs, MinConnectTimeoutMs, MaxConnectTimeoutMs);
			AddRange(errors, nameof(CheckpointMinIntervalMs), CheckpointMinIntervalMs, 0, MaxCheckpointMinIntervalMs);

			if (UserAgent == null)
			{
				errors.Add("UserAgent must not be null.");
			}
			else
			{
				if (UserAgent.Length > MaxUserAgentLength)
				{
					errors.Add(string.Format(
						CultureInfo.InvariantCulture,
						"UserAgent is longer than {0} characters.",
						MaxUserAgentLength));
				}

				foreach (char c in UserAgent)
				{
					// Header values must be printable ASCII; control characters would make an
					// HTTP header injection possible.
					if (c < ' ' || c > '~')
					{
						errors.Add("UserAgent must contain only printable ASCII characters.");
						break;
					}
				}
			}

			if (!Enum.IsDefined(typeof(EChecksumType), ChecksumType))
				errors.Add("ChecksumType is not a known algorithm.");

			return errors;
		}

		/// <summary>True when <see cref="Validate"/> reports no problems.</summary>
		public bool IsValid => Validate().Count == 0;

		/// <summary>
		/// Projects the validated values into the engine settings object consumed by
		/// <see cref="TransferClient"/>.
		/// </summary>
		public FileTransferSettings ToFileTransferSettings()
		{
			IReadOnlyList<string> errors = Validate();

			if (errors.Count > 0)
			{
				throw new InvalidOperationException(
					"Engine settings are invalid: " + string.Join(" ", errors));
			}

			return new FileTransferSettings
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
				UserAgent = UserAgent,
				ChecksumType = ChecksumType
			};
		}

		private static void AddRange(
			List<string> errors,
			string field,
			int value,
			int minimum,
			int maximum)
		{
			if (value < minimum || value > maximum)
			{
				errors.Add(string.Format(
					CultureInfo.InvariantCulture,
					"{0} must be between {1} and {2} (was {3}).",
					field,
					minimum,
					maximum,
					value));
			}
		}
	}

	/// <summary>
	/// Persisted application preferences (spec 4.5). Engine values are nested and validated as
	/// a group.
	/// </summary>
	public sealed class AppSettings
	{
		/// <summary>Default destination folder for new downloads.</summary>
		public string DefaultDownloadDirectory { get; set; } = string.Empty;

		/// <summary>Startup resume behaviour.</summary>
		public EStartupResumePolicy StartupResumePolicy { get; set; } = EStartupResumePolicy.Manual;

		/// <summary>Pip-Boy primary colour.</summary>
		public EThemeColor ThemeColor { get; set; } = EThemeColor.Phosphor;

		/// <summary>Last catalog filter selection.</summary>
		public ECatalogFilter SelectedFilter { get; set; } = ECatalogFilter.All;

		/// <summary>Last catalog sort preference.</summary>
		public ECatalogSort SortPreference { get; set; } = ECatalogSort.RecentUpdate;

		/// <summary>Engine knobs applied to newly constructed clients.</summary>
		public EngineSettings Engine { get; set; } = EngineSettings.FromEngineDefaults();

		/// <summary>Creates settings whose engine block matches the packaged defaults.</summary>
		public static AppSettings CreateDefault()
		{
			return new AppSettings();
		}

		/// <summary>Creates an independent copy.</summary>
		public AppSettings Clone()
		{
			return new AppSettings
			{
				DefaultDownloadDirectory = DefaultDownloadDirectory,
				StartupResumePolicy = StartupResumePolicy,
				ThemeColor = ThemeColor,
				SelectedFilter = SelectedFilter,
				SortPreference = SortPreference,
				Engine = Engine.Clone()
			};
		}

		/// <summary>Validates the engine block; product-only fields need no range checks.</summary>
		public IReadOnlyList<string> Validate()
		{
			return Engine.Validate();
		}
	}
}
