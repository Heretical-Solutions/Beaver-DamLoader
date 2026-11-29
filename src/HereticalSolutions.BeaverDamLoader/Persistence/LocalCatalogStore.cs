using System;
using System.Collections.Generic;
using System.IO;

using HereticalSolutions.BeaverDamLoader.Models;

namespace HereticalSolutions.BeaverDamLoader.Persistence
{
	/// <summary>
	/// How the catalog file resolved at startup (spec 4.4).
	/// </summary>
	public enum ECatalogLoadOutcome
	{
		/// <summary>The main catalog was valid.</summary>
		Ok,

		/// <summary>The main catalog was unusable; the previous-valid backup generation was adopted.</summary>
		RecoveredFromBackup,

		/// <summary>No catalog existed yet; the catalog starts empty.</summary>
		Empty,

		/// <summary>Neither the main nor the backup catalog can be interpreted; writes are blocked.</summary>
		Unrecoverable,

		/// <summary>The main catalog names a schema this build cannot interpret; writes are blocked.</summary>
		UnsupportedSchema
	}

	/// <summary>
	/// The startup catalog read, including any evidence files preserved during recovery.
	/// </summary>
	public sealed class CatalogLoadResult
	{
		/// <summary>Classification of the read.</summary>
		public ECatalogLoadOutcome Outcome { get; init; }

		/// <summary>Records to load, empty for the failure outcomes.</summary>
		public IReadOnlyList<DownloadRecord> Records { get; init; } = Array.Empty<DownloadRecord>();

		/// <summary>Reason text for a degraded read.</summary>
		public string? Detail { get; init; }

		/// <summary>Paths holding preserved corrupt or unsupported evidence.</summary>
		public IReadOnlyList<string> EvidencePaths { get; init; } = Array.Empty<string>();

		/// <summary>True when the store refuses writes until the operator acknowledges the state.</summary>
		public bool BlocksWrites =>
			Outcome == ECatalogLoadOutcome.Unrecoverable ||
			Outcome == ECatalogLoadOutcome.UnsupportedSchema;
	}

	/// <summary>
	/// Persists the download catalog as a versioned JSON document with a previous-valid backup
	/// generation and atomic replacement (spec 4.3, 4.4).
	/// </summary>
	public interface ILocalCatalogStore
	{
		/// <summary>Absolute path of the catalog document.</summary>
		string CatalogPath { get; }

		/// <summary>Absolute path of the previous-valid catalog generation.</summary>
		string CatalogBackupPath { get; }

		/// <summary>True when startup found the catalog unusable and writes are blocked.</summary>
		bool IsBlocked { get; }

		/// <summary>Reads and, when possible, recovers the catalog.</summary>
		CatalogLoadResult Load();

		/// <summary>Atomically replaces the catalog, promoting the current valid generation to backup.</summary>
		void Save(IReadOnlyList<DownloadRecord> records);

		/// <summary>
		/// Acknowledges an unrecoverable or unsupported catalog: preserves every existing byte
		/// of both generations as evidence, then clears the block so a fresh catalog can be
		/// written. Never deletes catalog content silently.
		/// </summary>
		IReadOnlyList<string> AcknowledgeAndStartFresh();
	}

	/// <summary>
	/// Thrown when a catalog write is attempted while the store is blocked on unusable data.
	/// </summary>
	public sealed class CatalogWriteBlockedException : Exception
	{
		/// <summary>Creates the failure.</summary>
		public CatalogWriteBlockedException(string message)
			: base(message)
		{
		}
	}

	/// <summary>
	/// File-backed catalog store. Writes are serialized behind a lock, so a progress flush can
	/// never interleave with a lifecycle write.
	/// </summary>
	public sealed class LocalCatalogStore : ILocalCatalogStore
	{
		private readonly IAppDataRoots roots;

		private readonly object sync = new object();

		private bool blocked;

		private string? blockDetail;

		/// <summary>Creates a store over the given data roots.</summary>
		public LocalCatalogStore(IAppDataRoots roots)
		{
			this.roots = roots ?? throw new ArgumentNullException(nameof(roots));
		}

		/// <inheritdoc/>
		public string CatalogPath => roots.CatalogPath;

		/// <inheritdoc/>
		public string CatalogBackupPath => roots.CatalogBackupPath;

		/// <inheritdoc/>
		public bool IsBlocked
		{
			get
			{
				lock (sync)
					return blocked;
			}
		}

		/// <inheritdoc/>
		public CatalogLoadResult Load()
		{
			lock (sync)
			{
				blocked = false;

				blockDetail = null;

				roots.EnsureRoot();

				DocumentReadResult<List<DownloadRecord>> main =
					CatalogCodec.Deserialize(AtomicJsonFile.ReadText(roots.CatalogPath));

				switch (main.Outcome)
				{
					case EDocumentReadOutcome.Missing:
						return new CatalogLoadResult
						{
							Outcome = ECatalogLoadOutcome.Empty
						};

					case EDocumentReadOutcome.Ok:
						return new CatalogLoadResult
						{
							Outcome = ECatalogLoadOutcome.Ok,
							Records = main.Value!
						};

					case EDocumentReadOutcome.UnsupportedSchema:
						blocked = true;

						blockDetail = main.Detail;

						return new CatalogLoadResult
						{
							Outcome = ECatalogLoadOutcome.UnsupportedSchema,
							Detail = main.Detail
						};

					default:
						return RecoverFromBackup(main.Detail);
				}
			}
		}

		/// <inheritdoc/>
		public void Save(IReadOnlyList<DownloadRecord> records)
		{
			if (records == null)
				throw new ArgumentNullException(nameof(records));

			lock (sync)
			{
				if (blocked)
				{
					throw new CatalogWriteBlockedException(
						"The catalog is unusable and has not been acknowledged, so it will not be " +
						"overwritten. " + (blockDetail ?? string.Empty));
				}

				roots.EnsureRoot();

				// The file on disk is only promoted to the backup generation when this store
				// considers it trustworthy: Load returned Ok/Recovered/Empty, or a previous
				// Save wrote it. A corrupt main can therefore never destroy the last good
				// backup, because recovery already archived it and replaced it with valid data.
				if (File.Exists(roots.CatalogPath))
					AtomicJsonFile.CopyExisting(roots.CatalogPath, roots.CatalogBackupPath);

				AtomicJsonFile.Write(roots.CatalogPath, CatalogCodec.Serialize(records));
			}
		}

		/// <inheritdoc/>
		public IReadOnlyList<string> AcknowledgeAndStartFresh()
		{
			lock (sync)
			{
				var evidence = new List<string>();

				DateTimeOffset stamp = DateTimeOffset.UtcNow;

				if (AtomicJsonFile.ArchiveToEvidence(
					roots.CatalogPath,
					AtomicJsonFile.EvidencePathFor(roots.CatalogPath, "acknowledged", stamp)))
				{
					evidence.Add(AtomicJsonFile.EvidencePathFor(roots.CatalogPath, "acknowledged", stamp));
				}

				if (AtomicJsonFile.ArchiveToEvidence(
					roots.CatalogBackupPath,
					AtomicJsonFile.EvidencePathFor(roots.CatalogBackupPath, "acknowledged", stamp)))
				{
					evidence.Add(
						AtomicJsonFile.EvidencePathFor(roots.CatalogBackupPath, "acknowledged", stamp));
				}

				blocked = false;

				blockDetail = null;

				return evidence;
			}
		}

		private CatalogLoadResult RecoverFromBackup(string? mainDetail)
		{
			DocumentReadResult<List<DownloadRecord>> backup =
				CatalogCodec.Deserialize(AtomicJsonFile.ReadText(roots.CatalogBackupPath));

			if (!backup.IsOk)
			{
				blocked = true;

				blockDetail =
					"downloads.json is unusable (" + (mainDetail ?? "unreadable") + ") and " +
					"downloads.json.bak is unusable too (" +
					(backup.Detail ?? backup.Outcome.ToString()) + ").";

				return new CatalogLoadResult
				{
					Outcome = ECatalogLoadOutcome.Unrecoverable,
					Detail = blockDetail
				};
			}

			// Preserve the corrupt generation as evidence before replacing it, so the operator
			// can still inspect exactly what failed.
			string evidencePath = AtomicJsonFile.EvidencePathFor(
				roots.CatalogPath,
				"invalid",
				DateTimeOffset.UtcNow);

			AtomicJsonFile.ArchiveToEvidence(roots.CatalogPath, evidencePath);

			AtomicJsonFile.Write(roots.CatalogPath, CatalogCodec.Serialize(backup.Value!));

			return new CatalogLoadResult
			{
				Outcome = ECatalogLoadOutcome.RecoveredFromBackup,
				Records = backup.Value!,
				Detail = mainDetail,
				EvidencePaths = new[] { evidencePath }
			};
		}
	}
}
