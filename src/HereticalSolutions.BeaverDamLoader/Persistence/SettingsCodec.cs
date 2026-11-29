using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

using HereticalSolutions.BeaverDamLoader.Models;

using HereticalSolutions.Networking.FileTransfer;

namespace HereticalSolutions.BeaverDamLoader.Persistence
{
	/// <summary>
	/// The persisted settings document shape and its schema version (spec 4.3).
	/// </summary>
	public static class SettingsSchema
	{
		/// <summary>Schema version this build writes and reads.</summary>
		public const int CurrentVersion = 1;
	}

	/// <summary>
	/// Encodes and decodes <c>settings.json</c> with the same explicit-validation and
	/// unknown-field-tolerance rules as the catalog (spec 4.4).
	/// </summary>
	public static class SettingsCodec
	{
		private static readonly JsonSerializerOptions SerializerOptions = new JsonSerializerOptions
		{
			DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
			AllowTrailingCommas = false,
			ReadCommentHandling = JsonCommentHandling.Skip
		};

		/// <summary>Serializes settings into document text.</summary>
		public static string Serialize(AppSettings settings)
		{
			if (settings == null)
				throw new ArgumentNullException(nameof(settings));

			return JsonSerializer.Serialize(ToDto(settings), SerializerOptions);
		}

		/// <summary>
		/// Decodes document text. Absent text yields
		/// <see cref="EDocumentReadOutcome.Missing"/> so the caller can fall back to defaults.
		/// </summary>
		public static DocumentReadResult<AppSettings> Deserialize(string? json)
		{
			if (json == null)
				return DocumentReadResult<AppSettings>.Missing();

			SettingsDto? document;

			try
			{
				document = JsonSerializer.Deserialize<SettingsDto>(json, SerializerOptions);
			}
			catch (JsonException ex)
			{
				return DocumentReadResult<AppSettings>.Corrupt(
					"settings.json is not valid JSON: " + ex.Message);
			}

			if (document == null)
				return DocumentReadResult<AppSettings>.Corrupt(
					"settings.json did not contain a JSON object.");

			if (document.SchemaVersion == 0)
				return DocumentReadResult<AppSettings>.Corrupt(
					"settings.json is missing the required 'schemaVersion' field.");

			if (document.SchemaVersion != SettingsSchema.CurrentVersion)
			{
				return DocumentReadResult<AppSettings>.Unsupported(
					"settings.json uses schema version " +
					document.SchemaVersion.ToString(CultureInfo.InvariantCulture) +
					"; this build understands version " +
					SettingsSchema.CurrentVersion.ToString(CultureInfo.InvariantCulture) + ".");
			}

			AppSettings settings = AppSettings.CreateDefault();

			if (!string.IsNullOrWhiteSpace(document.DefaultDownloadDirectory))
				settings.DefaultDownloadDirectory = document.DefaultDownloadDirectory!;

			// An absent preference keeps its default; a present but unrecognised value is an
			// explicit error, because guessing a preference the operator can see would hide a
			// real schema mismatch.
			if (!TryResolveEnum(document.StartupResumePolicy, settings.StartupResumePolicy, "startupResumePolicy", out EStartupResumePolicy policy, out string? policyError))
				return DocumentReadResult<AppSettings>.Corrupt(policyError!);

			settings.StartupResumePolicy = policy;

			if (!TryResolveEnum(document.ThemeColor, settings.ThemeColor, "themeColor", out EThemeColor theme, out string? themeError))
				return DocumentReadResult<AppSettings>.Corrupt(themeError!);

			settings.ThemeColor = theme;

			if (!TryResolveEnum(document.SelectedFilter, settings.SelectedFilter, "selectedFilter", out ECatalogFilter filter, out string? filterError))
				return DocumentReadResult<AppSettings>.Corrupt(filterError!);

			settings.SelectedFilter = filter;

			if (!TryResolveEnum(document.SortPreference, settings.SortPreference, "sortPreference", out ECatalogSort sort, out string? sortError))
				return DocumentReadResult<AppSettings>.Corrupt(sortError!);

			settings.SortPreference = sort;

			if (document.Engine != null)
			{
				if (!FromDto(document.Engine, settings.Engine, out string? engineError))
					return DocumentReadResult<AppSettings>.Corrupt(engineError!);
			}

			IReadOnlyList<string> errors = settings.Validate();

			if (errors.Count > 0)
			{
				return DocumentReadResult<AppSettings>.Corrupt(
					"settings.json engine values failed validation: " + string.Join(" ", errors));
			}

			return DocumentReadResult<AppSettings>.Success(settings);
		}

		private static SettingsDto ToDto(AppSettings settings)
		{
			EngineSettings engine = settings.Engine;

			return new SettingsDto
			{
				SchemaVersion = SettingsSchema.CurrentVersion,
				DefaultDownloadDirectory = string.IsNullOrEmpty(settings.DefaultDownloadDirectory)
					? null
					: settings.DefaultDownloadDirectory,
				StartupResumePolicy = settings.StartupResumePolicy.ToString(),
				ThemeColor = settings.ThemeColor.ToString(),
				SelectedFilter = settings.SelectedFilter.ToString(),
				SortPreference = settings.SortPreference.ToString(),
				Engine = new EngineSettingsDto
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
					ChecksumType = engine.ChecksumType.ToString()
				}
			};
		}

		private static bool FromDto(EngineSettingsDto dto, EngineSettings target, out string? error)
		{
			error = null;

			if (!TryResolveEnum(
				dto.ChecksumType,
				target.ChecksumType,
				"engine.checksumType",
				out EChecksumType checksumType,
				out string? checksumError))
			{
				error = checksumError;

				return false;
			}

			target.ChunkSizeBytes = dto.ChunkSizeBytes;
			target.MaxChannels = dto.MaxChannels;
			target.IoBufferSize = dto.IoBufferSize;
			target.MaxChunkRetries = dto.MaxChunkRetries;
			target.MaxRetryDelayMs = dto.MaxRetryDelayMs;
			target.ConnectTimeoutMs = dto.ConnectTimeoutMs;
			target.AllowStreamFallback = dto.AllowStreamFallback;
			target.WriteCheckpoints = dto.WriteCheckpoints;
			target.CheckpointMinIntervalMs = dto.CheckpointMinIntervalMs;
			target.UserAgent = dto.UserAgent ?? string.Empty;
			target.ChecksumType = checksumType;

			return true;
		}

		private static bool TryResolveEnum<TEnum>(
			string? text,
			TEnum fallback,
			string field,
			out TEnum value,
			out string? error)
			where TEnum : struct, Enum
		{
			error = null;

			if (string.IsNullOrEmpty(text))
			{
				value = fallback;

				return true;
			}

			if (Enum.TryParse(text, ignoreCase: false, out value)
				&& Enum.IsDefined(typeof(TEnum), value))
			{
				return true;
			}

			value = fallback;

			error = "settings.json has an unknown '" + field + "': '" + text + "'.";

			return false;
		}

		// ------------------------------------------------------------------
		// Wire DTOs
		// ------------------------------------------------------------------

		private sealed class SettingsDto
		{
			[JsonPropertyName("schemaVersion")]
			public int SchemaVersion { get; set; }

			[JsonPropertyName("defaultDownloadDirectory")]
			public string? DefaultDownloadDirectory { get; set; }

			[JsonPropertyName("startupResumePolicy")]
			public string? StartupResumePolicy { get; set; }

			[JsonPropertyName("themeColor")]
			public string? ThemeColor { get; set; }

			[JsonPropertyName("selectedFilter")]
			public string? SelectedFilter { get; set; }

			[JsonPropertyName("sortPreference")]
			public string? SortPreference { get; set; }

			[JsonPropertyName("engine")]
			public EngineSettingsDto? Engine { get; set; }
		}

		private sealed class EngineSettingsDto
		{
			[JsonPropertyName("chunkSizeBytes")]
			public int ChunkSizeBytes { get; set; }

			[JsonPropertyName("maxChannels")]
			public int MaxChannels { get; set; }

			[JsonPropertyName("ioBufferSize")]
			public int IoBufferSize { get; set; }

			[JsonPropertyName("maxChunkRetries")]
			public int MaxChunkRetries { get; set; }

			[JsonPropertyName("maxRetryDelayMs")]
			public int MaxRetryDelayMs { get; set; }

			[JsonPropertyName("connectTimeoutMs")]
			public int ConnectTimeoutMs { get; set; }

			[JsonPropertyName("allowStreamFallback")]
			public bool AllowStreamFallback { get; set; }

			[JsonPropertyName("writeCheckpoints")]
			public bool WriteCheckpoints { get; set; }

			[JsonPropertyName("checkpointMinIntervalMs")]
			public int CheckpointMinIntervalMs { get; set; }

			[JsonPropertyName("userAgent")]
			public string? UserAgent { get; set; }

			[JsonPropertyName("checksumType")]
			public string? ChecksumType { get; set; }
		}
	}
}
