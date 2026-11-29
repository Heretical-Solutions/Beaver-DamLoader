using System;
using System.IO;
using System.Text;
using System.Text.Json;

namespace HereticalSolutions.BeaverDamLoader.Persistence
{
	/// <summary>
	/// Result of reading a versioned JSON document, distinguishing the failure modes the
	/// recovery policy treats differently (spec 4.4).
	/// </summary>
	public enum EDocumentReadOutcome
	{
		/// <summary>The document was absent.</summary>
		Missing,

		/// <summary>The document parsed and validated.</summary>
		Ok,

		/// <summary>The bytes were not readable JSON, or required fields failed validation.</summary>
		Corrupt,

		/// <summary>The document names a schema version this build cannot interpret.</summary>
		UnsupportedSchema
	}

	/// <summary>
	/// Outcome plus decoded value.
	/// </summary>
	public sealed class DocumentReadResult<T>
	{
		private DocumentReadResult(EDocumentReadOutcome outcome, T? value, string? detail)
		{
			Outcome = outcome;
			Value = value;
			Detail = detail;
		}

		/// <summary>Classification of the read.</summary>
		public EDocumentReadOutcome Outcome { get; }

		/// <summary>Decoded document, when the read succeeded.</summary>
		public T? Value { get; }

		/// <summary>Human-readable reason, when it did not.</summary>
		public string? Detail { get; }

		/// <summary>True only for <see cref="EDocumentReadOutcome.Ok"/>.</summary>
		public bool IsOk => Outcome == EDocumentReadOutcome.Ok;

		/// <summary>True when the document exists but cannot be used.</summary>
		public bool IsFailure =>
			Outcome == EDocumentReadOutcome.Corrupt ||
			Outcome == EDocumentReadOutcome.UnsupportedSchema;

		/// <summary>Wraps a successful decode.</summary>
		public static DocumentReadResult<T> Success(T value)
		{
			return new DocumentReadResult<T>(EDocumentReadOutcome.Ok, value, null);
		}

		/// <summary>Wraps an absent document.</summary>
		public static DocumentReadResult<T> Missing()
		{
			return new DocumentReadResult<T>(EDocumentReadOutcome.Missing, default, null);
		}

		/// <summary>Wraps unreadable or invalid content.</summary>
		public static DocumentReadResult<T> Corrupt(string detail)
		{
			return new DocumentReadResult<T>(EDocumentReadOutcome.Corrupt, default, detail);
		}

		/// <summary>Wraps a schema this build cannot interpret.</summary>
		public static DocumentReadResult<T> Unsupported(string detail)
		{
			return new DocumentReadResult<T>(EDocumentReadOutcome.UnsupportedSchema, default, detail);
		}
	}

	/// <summary>
	/// Reads and writes versioned JSON documents atomically: a same-directory temporary
	/// write, flushed to disk, then a single replacement (spec 4.4). Text is UTF-8 without a
	/// byte-order mark so the files stay portable.
	/// </summary>
	/// <remarks>
	/// Backup rotation is deliberately NOT handled here: only a caller that has just proved a
	/// document valid may promote it to the backup generation, so a corrupt main file can
	/// never silently destroy the last known-good backup.
	/// </remarks>
	public static class AtomicJsonFile
	{
		/// <summary>Writer settings: indented, no BOM, unsafe-loose typing disabled.</summary>
		public static readonly JsonSerializerOptions WriteOptions = new JsonSerializerOptions
		{
			WriteIndented = true,
			AllowTrailingCommas = false,
			ReadCommentHandling = JsonCommentHandling.Skip,
			PropertyNameCaseInsensitive = false
		};

		/// <summary>Writes <paramref name="json"/> to <paramref name="path"/> atomically.</summary>
		public static void Write(string path, string json)
		{
			string directory = Path.GetDirectoryName(path)
				?? throw new ArgumentException("A document path must live in a directory.", nameof(path));

			Directory.CreateDirectory(directory);

			string tempPath = path + ".tmp";

			var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

			try
			{
				using FileStream stream = new FileStream(
					tempPath,
					FileMode.Create,
					FileAccess.Write,
					FileShare.None);

				// leaveOpen so the writer flushes the encoder into the stream without closing
				// it, then the stream itself is forced to the device before the rename.
				using (var writer = new StreamWriter(
					stream,
					encoding,
					bufferSize: 16384,
					leaveOpen: true))
				{
					writer.Write(json);
					writer.Flush();
				}

				stream.Flush(flushToDisk: true);

				File.Move(tempPath, path, overwrite: true);
			}
			catch
			{
				TryDelete(tempPath);

				throw;
			}
		}

		/// <summary>Reads the raw text of an existing document, or null when absent.</summary>
		public static string? ReadText(string path)
		{
			if (!File.Exists(path))
				return null;

			return File.ReadAllText(path, Encoding.UTF8);
		}

		/// <summary>Copies an existing file to <paramref name="destination"/>, replacing it.</summary>
		public static void CopyExisting(string source, string destination)
		{
			if (!File.Exists(source))
				return;

			File.Copy(source, destination, overwrite: true);
		}

		/// <summary>Renames an existing file to an evidence path, leaving the original absent.</summary>
		public static bool ArchiveToEvidence(string source, string evidencePath)
		{
			if (!File.Exists(source))
				return false;

			File.Move(source, evidencePath, overwrite: true);

			return true;
		}

		/// <summary>Deletes a file when it exists, swallowing IO noise during cleanup.</summary>
		public static void TryDelete(string path)
		{
			try
			{
				if (File.Exists(path))
					File.Delete(path);
			}
			catch (IOException)
			{
			}
			catch (UnauthorizedAccessException)
			{
			}
		}

		/// <summary>
		/// Builds a timestamped evidence path beside <paramref name="path"/>, keeping the
		/// original filename intact so the extension of the archived document stays obvious.
		/// </summary>
		public static string EvidencePathFor(string path, string tag, DateTimeOffset timestampUtc)
		{
			string directory = Path.GetDirectoryName(path) ?? ".";

			string name = Path.GetFileName(path);

			return Path.Combine(
				directory,
				string.Format(
					System.Globalization.CultureInfo.InvariantCulture,
					"{0}.{1}-{2:yyyyMMdd'T'HHmmss'Z'}",
					name,
					tag,
					timestampUtc.ToUniversalTime()));
		}
	}
}
