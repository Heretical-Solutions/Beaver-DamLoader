using System;
using System.Collections.Generic;
using System.Linq;

using HereticalSolutions.BeaverDamLoader.Models;
using HereticalSolutions.BeaverDamLoader.Persistence;

using HereticalSolutions.BeaverDamLoader.Tests.Support;

using NUnit.Framework;

namespace HereticalSolutions.BeaverDamLoader.Tests.Persistence
{
	/// <summary>
	/// Catalog codec tests: round-trips, schema gating, unknown-field tolerance and explicit
	/// DTO validation (spec 4.3, 4.4).
	/// </summary>
	[TestFixture]
	[Category("Unit")]
	public sealed class CatalogCodecTests
	{
		[Test]
		public void RoundTrip_PreservesEveryField()
		{
			DownloadRecord original = Records.FullyPopulated();

			string json = CatalogCodec.Serialize(new[] { original });

			DocumentReadResult<List<DownloadRecord>> decoded = CatalogCodec.Deserialize(json);

			Assert.That(decoded.Outcome, Is.EqualTo(EDocumentReadOutcome.Ok));

			DownloadRecord restored = decoded.Value![0];

			IReadOnlyList<string> diffs = Records.Differences(original, restored);

			Assert.That(diffs, Is.Empty, string.Join(Environment.NewLine, diffs));
		}

		[Test]
		public void RoundTrip_PreservesOrderAndCount()
		{
			var records = new List<DownloadRecord>();

			for (int i = 0; i < 25; i++)
			{
				DownloadRecord record = Records.Downloading("/artifacts/item-" + i + ".bin");

				record.DownloadId = Guid.NewGuid();

				records.Add(record);
			}

			DocumentReadResult<List<DownloadRecord>> decoded =
				CatalogCodec.Deserialize(CatalogCodec.Serialize(records));

			Assert.That(decoded.Value, Has.Count.EqualTo(25));

			for (int i = 0; i < 25; i++)
				Assert.That(decoded.Value![i].DownloadId, Is.EqualTo(records[i].DownloadId));
		}

		[Test]
		public void RoundTrip_EmptyCatalog_IsValid()
		{
			DocumentReadResult<List<DownloadRecord>> decoded =
				CatalogCodec.Deserialize(CatalogCodec.Serialize(Array.Empty<DownloadRecord>()));

			Assert.That(decoded.IsOk, Is.True);
			Assert.That(decoded.Value, Is.Empty);
		}

		[Test]
		public void RoundTrip_TimestampsStayUtc()
		{
			DownloadRecord record = Records.Downloading();

			record.CreatedUtc = new DateTimeOffset(2026, 7, 14, 8, 5, 3, TimeSpan.FromHours(5.5));

			DocumentReadResult<List<DownloadRecord>> decoded =
				CatalogCodec.Deserialize(CatalogCodec.Serialize(new[] { record }));

			DownloadRecord restored = decoded.Value![0];

			Assert.That(restored.CreatedUtc, Is.EqualTo(record.CreatedUtc.ToUniversalTime()));
			Assert.That(restored.CreatedUtc.Offset, Is.EqualTo(TimeSpan.Zero));
		}

		[Test]
		public void RoundTrip_NullOptionals_StaysNullNotDefault()
		{
			DownloadRecord record = Records.Downloading();

			record.ExpectedChecksum = null;
			record.LastError = null;
			record.LastErrorDetail = null;
			record.CompletedUtc = null;
			record.LastKnownMode = null;

			DocumentReadResult<List<DownloadRecord>> decoded =
				CatalogCodec.Deserialize(CatalogCodec.Serialize(new[] { record }));

			DownloadRecord restored = decoded.Value![0];

			Assert.That(restored.ExpectedChecksum, Is.Null);
			Assert.That(restored.LastError, Is.Null);
			Assert.That(restored.LastErrorDetail, Is.Null);
			Assert.That(restored.CompletedUtc, Is.Null);
			Assert.That(restored.LastKnownMode, Is.Null);
		}

		[Test]
		public void NullText_YieldsMissingNotCorrupt()
		{
			DocumentReadResult<List<DownloadRecord>> decoded = CatalogCodec.Deserialize(null);

			Assert.That(decoded.Outcome, Is.EqualTo(EDocumentReadOutcome.Missing));
		}

		[TestCase("{")]
		[TestCase("")]
		[TestCase("not json at all")]
		[TestCase("{\"schemaVersion\":1,\"entries\":")]
		[TestCase("[1,2,3]")]
		public void MalformedJson_IsCorrupt(string json)
		{
			DocumentReadResult<List<DownloadRecord>> decoded = CatalogCodec.Deserialize(json);

			Assert.That(decoded.Outcome, Is.EqualTo(EDocumentReadOutcome.Corrupt));
			Assert.That(decoded.Detail, Is.Not.Null.And.Not.Empty);
		}

		[Test]
		public void UnknownFields_AreTolerated()
		{
			string json = CatalogCodec.Serialize(new[] { Records.Downloading() });

			// Inject a future field at both levels: a later schema must not break this build.
			string extended = json
				.Replace("\"entries\":", "\"productFlag\":true,\"futureSetting\":{\"depth\":3},\"entries\":")
				.Replace("\"downloadId\":", "\"futureEntryField\":\"xyz\",\"downloadId\":");

			DocumentReadResult<List<DownloadRecord>> decoded = CatalogCodec.Deserialize(extended);

			Assert.That(decoded.IsOk, Is.True, decoded.Detail);
			Assert.That(decoded.Value, Has.Count.EqualTo(1));
		}

		[Test]
		public void MissingSchemaVersion_IsCorrupt()
		{
			DocumentReadResult<List<DownloadRecord>> decoded =
				CatalogCodec.Deserialize("{\"entries\":[]}");

			Assert.That(decoded.Outcome, Is.EqualTo(EDocumentReadOutcome.Corrupt));
			Assert.That(decoded.Detail, Does.Contain("schemaVersion"));
		}

		[TestCase(2)]
		[TestCase(99)]
		[TestCase(-1)]
		public void NonCurrentSchema_IsUnsupported(int version)
		{
			DocumentReadResult<List<DownloadRecord>> decoded =
				CatalogCodec.Deserialize("{\"schemaVersion\":" + version + ",\"entries\":[]}");

			Assert.That(decoded.Outcome, Is.EqualTo(EDocumentReadOutcome.UnsupportedSchema));
			Assert.That(decoded.Detail, Does.Contain("schema version"));
		}

		[Test]
		public void CurrentSchemaVersion_IsOneAndMatchesTheDocument()
		{
			Assert.That(CatalogSchema.CurrentVersion, Is.EqualTo(1));

			string json = CatalogCodec.Serialize(Array.Empty<DownloadRecord>());

			Assert.That(json, Does.Contain("\"schemaVersion\":1"));
		}

		[Test]
		public void MissingEntriesArray_IsCorrupt()
		{
			DocumentReadResult<List<DownloadRecord>> decoded =
				CatalogCodec.Deserialize("{\"schemaVersion\":1}");

			Assert.That(decoded.Outcome, Is.EqualTo(EDocumentReadOutcome.Corrupt));
			Assert.That(decoded.Detail, Does.Contain("entries"));
		}

		[TestCase("\"not-a-guid\"")]
		[TestCase("null")]
		[TestCase("\"\"")]
		public void InvalidDownloadId_IsCorruptWithIndex(string id)
		{
			DocumentReadResult<List<DownloadRecord>> decoded =
				CatalogCodec.Deserialize(EntryDocument(id, "\"https://example.test/a\""));

			Assert.That(decoded.Outcome, Is.EqualTo(EDocumentReadOutcome.Corrupt));
			Assert.That(decoded.Detail, Does.Contain("downloadId"));
		}

		[TestCase("sourceUrl")]
		[TestCase("destinationPath")]
		[TestCase("displayName")]
		public void MissingRequiredString_IsCorrupt(string field)
		{
			string json = "{\"schemaVersion\":1,\"entries\":[{" +
				"\"downloadId\":\"11111111-1111-1111-1111-111111111111\"," +
				"\"sourceUrl\":\"https://example.test/a\"," +
				"\"destinationPath\":\"/tmp/a\"," +
				"\"displayName\":\"a\"," +
				"\"createdUtc\":\"2026-01-01T00:00:00.0000000+00:00\"," +
				"\"updatedUtc\":\"2026-01-01T00:00:00.0000000+00:00\"," +
				"\"lastKnownLifecycle\":\"Queued\"," +
				"\"checksumType\":\"Sha256\"," +
				"\"artifactDisposition\":\"None\"," +
				"\"" + field + "\":null}]}";

			DocumentReadResult<List<DownloadRecord>> decoded = CatalogCodec.Deserialize(json);

			Assert.That(decoded.Outcome, Is.EqualTo(EDocumentReadOutcome.Corrupt));
			Assert.That(decoded.Detail, Does.Contain(field));
		}

		[TestCase("\"lastKnownLifecycle\":\"Running\"")]
		[TestCase("\"lastKnownMode\":\"Ftp\"")]
		[TestCase("\"checksumType\":\"Crc32\"")]
		[TestCase("\"artifactDisposition\":\"Purged\"")]
		public void UnknownEnumValue_IsCorruptAndNamesTheField(string fragment)
		{
			DownloadRecord record = Records.Downloading();

			string json = CatalogCodec.Serialize(new[] { record });

			// Replace the corresponding valid value with the unknown one.
			string field = fragment.Split(':')[0].Trim('"');

			string broken = System.Text.RegularExpressions.Regex.Replace(
				json,
				"\"" + field + "\":\\s*\"[^\"]*\"",
				fragment.Replace("\\\"", "\""));

			DocumentReadResult<List<DownloadRecord>> decoded = CatalogCodec.Deserialize(broken);

			Assert.That(decoded.Outcome, Is.EqualTo(EDocumentReadOutcome.Corrupt), decoded.Detail);
			Assert.That(decoded.Detail, Does.Contain(field));
		}

		[TestCase("totalBytes", -2)]
		[TestCase("bytesDownloaded", -1)]
		[TestCase("chunksTotal", -1)]
		[TestCase("chunksWritten", -1)]
		[TestCase("attemptCount", -1)]
		public void OutOfRangeNumbers_AreCorrupt(string field, long value)
		{
			DownloadRecord record = Records.Downloading();

			string json = CatalogCodec.Serialize(new[] { record });

			string broken = System.Text.RegularExpressions.Regex.Replace(
				json,
				"\"" + field + "\":\\s*-?[0-9]+",
				"\"" + field + "\":" + value);

			DocumentReadResult<List<DownloadRecord>> decoded = CatalogCodec.Deserialize(broken);

			Assert.That(decoded.Outcome, Is.EqualTo(EDocumentReadOutcome.Corrupt), decoded.Detail);
			Assert.That(decoded.Detail, Does.Contain(field));
		}

		[Test]
		public void MoreChunksWrittenThanTotal_IsCorrupt()
		{
			DownloadRecord record = Records.Downloading();

			record.ChunksTotal = 4;
			record.ChunksWritten = 5;

			string json = CatalogCodec.Serialize(new [] { record });

			DocumentReadResult<List<DownloadRecord>> decoded = CatalogCodec.Deserialize(json);

			Assert.That(decoded.Outcome, Is.EqualTo(EDocumentReadOutcome.Corrupt));
			Assert.That(decoded.Detail, Does.Contain("chunksWritten"));
		}

		[Test]
		public void InvalidTimestamp_IsCorrupt()
		{
			DownloadRecord record = Records.Downloading();

			string json = System.Text.RegularExpressions.Regex.Replace(
				CatalogCodec.Serialize(new[] { record }),
				"\"createdUtc\":\\s*\"[^\"]*\"",
				"\"createdUtc\":\"not-a-date\"");

			DocumentReadResult<List<DownloadRecord>> decoded = CatalogCodec.Deserialize(json);

			Assert.That(decoded.Outcome, Is.EqualTo(EDocumentReadOutcome.Corrupt));
			Assert.That(decoded.Detail, Does.Contain("createdUtc"));
		}

		[Test]
		public void SecondEntryFailure_ReportsItsIndex()
		{
			DownloadRecord good = Records.Downloading("/artifacts/good.bin");

			DownloadRecord bad = Records.Downloading("/artifacts/bad.bin");

			bad.DisplayName = string.Empty;

			string json = CatalogCodec.Serialize(new[] { good, bad });

			DocumentReadResult<List<DownloadRecord>> decoded = CatalogCodec.Deserialize(json);

			Assert.That(decoded.Outcome, Is.EqualTo(EDocumentReadOutcome.Corrupt));
			Assert.That(decoded.Detail, Does.Contain("entry 1"), decoded.Detail);
		}

		[Test]
		public void SerializedDocument_UsesCamelCaseSchemaFieldNames()
		{
			string json = CatalogCodec.Serialize(new[] { Records.Downloading() });

			string[] required =
			{
				"schemaVersion", "entries", "downloadId", "sourceUrl", "destinationPath",
				"displayName", "createdUtc", "updatedUtc", "lastKnownLifecycle", "lastKnownMode",
				"totalBytes", "bytesDownloaded", "chunksTotal", "chunksWritten", "resumable",
				"checksumType", "allowStreamFallback", "attemptCount", "artifactDisposition"
			};

			IEnumerable<string> missing = required.Where(key => !json.Contains('"' + key + '"'));

			Assert.That(missing, Is.Empty, "missing: " + string.Join(", ", missing));
		}

		private static string EntryDocument(string idJson, string urlJson)
		{
			return "{\"schemaVersion\":1,\"entries\":[{" +
				"\"downloadId\":" + idJson + "," +
				"\"sourceUrl\":" + urlJson + "," +
				"\"destinationPath\":\"/tmp/a\"," +
				"\"displayName\":\"a\"," +
				"\"createdUtc\":\"2026-01-01T00:00:00.0000000+00:00\"," +
				"\"updatedUtc\":\"2026-01-01T00:00:00.0000000+00:00\"," +
				"\"lastKnownLifecycle\":\"Queued\"," +
				"\"checksumType\":\"Sha256\"," +
				"\"artifactDisposition\":\"None\"}]}";
		}
	}
}
