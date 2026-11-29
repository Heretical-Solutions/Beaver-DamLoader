using System;
using System.Collections.Generic;
using System.IO;

using HereticalSolutions.BeaverDamLoader.Models;

namespace HereticalSolutions.BeaverDamLoader.Persistence
{
	/// <summary>
	/// How the settings document resolved at startup.
	/// </summary>
	public enum ESettingsLoadOutcome
	{
		/// <summary>The document was valid.</summary>
		Ok,

		/// <summary>No document existed; built-in defaults are in use.</summary>
		Defaults,

		/// <summary>The document was unusable; defaults are in use and the bytes were preserved.</summary>
		CorruptRecoveredToDefaults,

		/// <summary>
		/// The document names a schema this build cannot interpret. Defaults are used for the
		/// session and the file is left untouched until the operator deliberately saves.
		/// </summary>
		UnsupportedSchema
	}

	/// <summary>
	/// The startup settings read.
	/// </summary>
	public sealed class SettingsLoadResult
	{
		/// <summary>Classification of the read.</summary>
		public ESettingsLoadOutcome Outcome { get; init; }

		/// <summary>Usable settings, never null.</summary>
		public AppSettings Settings { get; init; } = AppSettings.CreateDefault();

		/// <summary>Reason text for a degraded read.</summary>
		public string? Detail { get; init; }

		/// <summary>Paths holding preserved unusable evidence.</summary>
		public IReadOnlyList<string> EvidencePaths { get; init; } = Array.Empty<string>();
	}

	/// <summary>
	/// Persists application preferences as a versioned JSON document (spec 4.3, 4.5).
	/// </summary>
	public interface ISettingsStore
	{
		/// <summary>Absolute path of the settings document.</summary>
		string SettingsPath { get; }

		/// <summary>Reads settings, falling back to defaults when the document is unusable.</summary>
		SettingsLoadResult Load();

		/// <summary>Atomically replaces the settings document.</summary>
		void Save(AppSettings settings);
	}

	/// <summary>
	/// File-backed settings store with serialized writes.
	/// </summary>
	public sealed class LocalSettingsStore : ISettingsStore
	{
		private readonly IAppDataRoots roots;

		private readonly object sync = new object();

		private bool preserveNextSave;

		/// <summary>Creates a store over the given data roots.</summary>
		public LocalSettingsStore(IAppDataRoots roots)
		{
			this.roots = roots ?? throw new ArgumentNullException(nameof(roots));
		}

		/// <inheritdoc/>
		public string SettingsPath => roots.SettingsPath;

		/// <inheritdoc/>
		public SettingsLoadResult Load()
		{
			lock (sync)
			{
				preserveNextSave = false;

				roots.EnsureRoot();

				DocumentReadResult<AppSettings> result =
					SettingsCodec.Deserialize(AtomicJsonFile.ReadText(roots.SettingsPath));

				switch (result.Outcome)
				{
					case EDocumentReadOutcome.Missing:
						return new SettingsLoadResult
						{
							Outcome = ESettingsLoadOutcome.Defaults,
							Settings = AppSettings.CreateDefault()
						};

					case EDocumentReadOutcome.Ok:
						return new SettingsLoadResult
						{
							Outcome = ESettingsLoadOutcome.Ok,
							Settings = result.Value!
						};

					case EDocumentReadOutcome.UnsupportedSchema:
						// Never overwrite a newer schema behind the user's back.
						preserveNextSave = true;

						return new SettingsLoadResult
						{
							Outcome = ESettingsLoadOutcome.UnsupportedSchema,
							Settings = AppSettings.CreateDefault(),
							Detail = result.Detail
						};

					default:
						string evidence = AtomicJsonFile.EvidencePathFor(
							roots.SettingsPath,
							"invalid",
							DateTimeOffset.UtcNow);

						AtomicJsonFile.ArchiveToEvidence(roots.SettingsPath, evidence);

						return new SettingsLoadResult
						{
							Outcome = ESettingsLoadOutcome.CorruptRecoveredToDefaults,
							Settings = AppSettings.CreateDefault(),
							Detail = result.Detail,
							EvidencePaths = new[] { evidence }
						};
				}
			}
		}

		/// <inheritdoc/>
		public void Save(AppSettings settings)
		{
			if (settings == null)
				throw new ArgumentNullException(nameof(settings));

			lock (sync)
			{
				roots.EnsureRoot();

				// An explicit save is the operator's deliberate decision, so an unreadable
				// schema is archived as evidence rather than destroyed, then replaced.
				if (preserveNextSave && File.Exists(roots.SettingsPath))
				{
					AtomicJsonFile.ArchiveToEvidence(
						roots.SettingsPath,
						AtomicJsonFile.EvidencePathFor(
							roots.SettingsPath,
							"superseded",
							DateTimeOffset.UtcNow));

					preserveNextSave = false;
				}

				AtomicJsonFile.Write(roots.SettingsPath, SettingsCodec.Serialize(settings));
			}
		}
	}
}
