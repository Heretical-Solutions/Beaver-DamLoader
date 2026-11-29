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
	/// The persisted catalog document shape and its schema version (spec 4.3).
	/// </summary>
	public static class CatalogSchema
	{
		/// <summary>Schema version this build writes and reads.</summary>
		public const int CurrentVersion = 1;
	}

	/// <summary>
	/// Encodes and decodes <c>downloads.json</c>. Enum values are carried as strings and
	/// validated explicitly so an unknown value produces a precise diagnostic instead of a
	/// serializer exception. Unknown JSON fields are ignored, which is the forward-compatibility
	/// tolerance the spec requires (spec 4.4).
	/// </summary>
	public static class CatalogCodec
	{
		private static readonly JsonSerializerOptions SerializerOptions = new JsonSerializerOptions
		{
			DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
			AllowTrailingCommas = false,
			ReadCommentHandling = JsonCommentHandling.Skip
		};

		/// <summary>Serializes the catalog records into document text.</summary>
		public static string Serialize(IReadOnlyList<DownloadRecord> records)
		{
			var document = new CatalogDto
			{
				SchemaVersion = CatalogSchema.CurrentVersion,
				Entries = new List<DownloadEntryDto>(records.Count)
			};

			foreach (DownloadRecord record in records)
				document.Entries.Add(ToDto(record));

			return JsonSerializer.Serialize(document, SerializerOptions);
		}

		/// <summary>
		/// Decodes document text. Returns <c>null</c> text as
		/// <see cref="EDocumentReadOutcome.Missing"/>.
		/// </summary>
		public static DocumentReadResult<List<DownloadRecord>> Deserialize(string? json)
		{
			if (json == null)
				return DocumentReadResult<List<DownloadRecord>>.Missing();

			CatalogDto? document;

			try
			{
				document = JsonSerializer.Deserialize<CatalogDto>(json, SerializerOptions);
			}
			catch (JsonException ex)
			{
				return DocumentReadResult<List<DownloadRecord>>.Corrupt(
					"downloads.json is not valid JSON: " + ex.Message);
			}

			if (document == null)
				return DocumentReadResult<List<DownloadRecord>>.Corrupt(
					"downloads.json did not contain a JSON object.");

			if (document.SchemaVersion == 0)
				return DocumentReadResult<List<DownloadRecord>>.Corrupt(
					"downloads.json is missing the required 'schemaVersion' field.");

			if (document.SchemaVersion != CatalogSchema.CurrentVersion)
			{
				return DocumentReadResult<List<DownloadRecord>>.Unsupported(
					"downloads.json uses schema version " +
					document.SchemaVersion.ToString(CultureInfo.InvariantCulture) +
					"; this build understands version " +
					CatalogSchema.CurrentVersion.ToString(CultureInfo.InvariantCulture) +
					" and will not guess how to read it.");
			}

			if (document.Entries == null)
				return DocumentReadResult<List<DownloadRecord>>.Corrupt(
					"downloads.json is missing the required 'entries' array.");

			var records = new List<DownloadRecord>(document.Entries.Count);

			for (int i = 0; i < document.Entries.Count; i++)
			{
				string? error = TryFromDto(document.Entries[i], out DownloadRecord? record, i);

				if (error != null)
					return DocumentReadResult<List<DownloadRecord>>.Corrupt(error);

				records.Add(record!);
			}

			return DocumentReadResult<List<DownloadRecord>>.Success(records);
		}

		private static DownloadEntryDto ToDto(DownloadRecord record)
		{
			return new DownloadEntryDto
			{
				DownloadId = record.DownloadId.ToString("D"),
				SourceUrl = record.SourceUrl,
				DestinationPath = record.DestinationPath,
				DisplayName = record.DisplayName,
				CreatedUtc = FormatTimestamp(record.CreatedUtc),
				UpdatedUtc = FormatTimestamp(record.UpdatedUtc),
				CompletedUtc = record.CompletedUtc.HasValue
					? FormatTimestamp(record.CompletedUtc.Value)
					: null,
				LastKnownLifecycle = record.LastKnownLifecycle.ToString(),
				LastKnownMode = record.LastKnownMode?.ToString(),
				TotalBytes = record.TotalBytes,
				BytesDownloaded = record.BytesDownloaded,
				ChunksTotal = record.ChunksTotal,
				ChunksWritten = record.ChunksWritten,
				Resumable = record.Resumable,
				ExpectedChecksum = record.ExpectedChecksum,
				ChecksumType = record.ChecksumType.ToString(),
				AllowStreamFallback = record.AllowStreamFallback,
				LastError = record.LastError,
				LastErrorDetail = record.LastErrorDetail,
				AttemptCount = record.AttemptCount,
				ArtifactDisposition = record.ArtifactDisposition.ToString()
			};
		}

		private static string? TryFromDto(
			DownloadEntryDto dto,
			out DownloadRecord? record,
			int index)
		{
			record = null;

			string where = "entry " + index.ToString(CultureInfo.InvariantCulture);

			if (!Guid.TryParse(dto.DownloadId, out Guid downloadId))
				return where + " has a missing or invalid 'downloadId'.";

			if (string.IsNullOrWhiteSpace(dto.SourceUrl))
				return where + " has a missing or empty 'sourceUrl'.";

			if (string.IsNullOrWhiteSpace(dto.DestinationPath))
				return where + " has a missing or empty 'destinationPath'.";

			if (string.IsNullOrWhiteSpace(dto.DisplayName))
				return where + " has a missing or empty 'displayName'.";

			if (!TryReadTimestamp(dto.CreatedUtc, out DateTimeOffset createdUtc))
				return where + " has a missing or invalid 'createdUtc'.";

			if (!TryReadTimestamp(dto.UpdatedUtc, out DateTimeOffset updatedUtc))
				return where + " has a missing or invalid 'updatedUtc'.";

			DateTimeOffset? completedUtc = null;

			if (!string.IsNullOrEmpty(dto.CompletedUtc))
			{
				if (!TryReadTimestamp(dto.CompletedUtc, out DateTimeOffset completed))
					return where + " has an invalid 'completedUtc'.";

				completedUtc = completed;
			}

			if (!Enum.TryParse(dto.LastKnownLifecycle, ignoreCase: false, out EDownloadLifecycle lifecycle)
				|| !Enum.IsDefined(typeof(EDownloadLifecycle), lifecycle))
			{
				return where + " has an unknown 'lastKnownLifecycle': " + Quote(dto.LastKnownLifecycle) + ".";
			}

			EAcquisitionMode? mode = null;

			if (!string.IsNullOrEmpty(dto.LastKnownMode))
			{
				if (!Enum.TryParse(dto.LastKnownMode, ignoreCase: false, out EAcquisitionMode parsedMode)
					|| !Enum.IsDefined(typeof(EAcquisitionMode), parsedMode))
				{
					return where + " has an unknown 'lastKnownMode': " + Quote(dto.LastKnownMode) + ".";
				}

				mode = parsedMode;
			}

			if (!Enum.TryParse(dto.ChecksumType, ignoreCase: false, out EChecksumType checksumType)
				|| !Enum.IsDefined(typeof(EChecksumType), checksumType))
			{
				return where + " has an unknown 'checksumType': " + Quote(dto.ChecksumType) + ".";
			}

			if (!Enum.TryParse(dto.ArtifactDisposition, ignoreCase: false, out EArtifactDisposition disposition)
				|| !Enum.IsDefined(typeof(EArtifactDisposition), disposition))
			{
				return where + " has an unknown 'artifactDisposition': " + Quote(dto.ArtifactDisposition) + ".";
			}

			if (dto.TotalBytes < -1)
				return where + " has a 'totalBytes' below -1.";

			if (dto.BytesDownloaded < 0)
				return where + " has a negative 'bytesDownloaded'.";

			if (dto.ChunksTotal < 0)
				return where + " has a negative 'chunksTotal'.";

			if (dto.ChunksWritten < 0)
				return where + " has a negative 'chunksWritten'.";

			if (dto.ChunksWritten > dto.ChunksTotal)
				return where + " has more 'chunksWritten' than 'chunksTotal'.";

			if (dto.AttemptCount < 0)
				return where + " has a negative 'attemptCount'.";

			record = new DownloadRecord
			{
				DownloadId = downloadId,
				SourceUrl = dto.SourceUrl,
				DestinationPath = dto.DestinationPath,
				DisplayName = dto.DisplayName,
				CreatedUtc = createdUtc,
				UpdatedUtc = updatedUtc,
				CompletedUtc = completedUtc,
				LastKnownLifecycle = lifecycle,
				LastKnownMode = mode,
				TotalBytes = dto.TotalBytes,
				BytesDownloaded = dto.BytesDownloaded,
				ChunksTotal = dto.ChunksTotal,
				ChunksWritten = dto.ChunksWritten,
				Resumable = dto.Resumable,
				ExpectedChecksum = dto.ExpectedChecksum,
				ChecksumType = checksumType,
				AllowStreamFallback = dto.AllowStreamFallback,
				LastError = dto.LastError,
				LastErrorDetail = dto.LastErrorDetail,
				AttemptCount = dto.AttemptCount,
				ArtifactDisposition = disposition
			};

			return null;
		}

		private static bool TryReadTimestamp(string? text, out DateTimeOffset value)
		{
			value = default;

			if (string.IsNullOrEmpty(text))
				return false;

			if (!DateTimeOffset.TryParse(
				text,
				CultureInfo.InvariantCulture,
				DateTimeStyles.RoundtripKind,
				out value))
			{
				return false;
			}

			value = value.ToUniversalTime();

			return true;
		}

		private static string FormatTimestamp(DateTimeOffset value)
		{
			return value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
		}

		private static string Quote(string? value)
		{
			return value == null ? "<null>" : "'" + value + "'";
		}

		// ------------------------------------------------------------------
		// Wire DTOs: fixed, explicitly validated, unknown fields ignored.
		// ------------------------------------------------------------------

		private sealed class CatalogDto
		{
			[JsonPropertyName("schemaVersion")]
			public int SchemaVersion { get; set; }

			[JsonPropertyName("entries")]
			public List<DownloadEntryDto>? Entries { get; set; }
		}

		private sealed class DownloadEntryDto
		{
			[JsonPropertyName("downloadId")]
			public string? DownloadId { get; set; }

			[JsonPropertyName("sourceUrl")]
			public string? SourceUrl { get; set; }

			[JsonPropertyName("destinationPath")]
			public string? DestinationPath { get; set; }

			[JsonPropertyName("displayName")]
			public string? DisplayName { get; set; }

			[JsonPropertyName("createdUtc")]
			public string? CreatedUtc { get; set; }

			[JsonPropertyName("updatedUtc")]
			public string? UpdatedUtc { get; set; }

			[JsonPropertyName("completedUtc")]
			public string? CompletedUtc { get; set; }

			[JsonPropertyName("lastKnownLifecycle")]
			public string? LastKnownLifecycle { get; set; }

			[JsonPropertyName("lastKnownMode")]
			public string? LastKnownMode { get; set; }

			[JsonPropertyName("totalBytes")]
			public long TotalBytes { get; set; }

			[JsonPropertyName("bytesDownloaded")]
			public long BytesDownloaded { get; set; }

			[JsonPropertyName("chunksTotal")]
			public int ChunksTotal { get; set; }

			[JsonPropertyName("chunksWritten")]
			public int ChunksWritten { get; set; }

			[JsonPropertyName("resumable")]
			public bool Resumable { get; set; }

			[JsonPropertyName("expectedChecksum")]
			public string? ExpectedChecksum { get; set; }

			[JsonPropertyName("checksumType")]
			public string? ChecksumType { get; set; }

			[JsonPropertyName("allowStreamFallback")]
			public bool AllowStreamFallback { get; set; }

			[JsonPropertyName("lastError")]
			public string? LastError { get; set; }

			[JsonPropertyName("lastErrorDetail")]
			public string? LastErrorDetail { get; set; }

			[JsonPropertyName("attemptCount")]
			public int AttemptCount { get; set; }

			[JsonPropertyName("artifactDisposition")]
			public string? ArtifactDisposition { get; set; }
		}
	}
}
