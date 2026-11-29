using System;
using System.Collections.Generic;

using HereticalSolutions.BeaverDamLoader.Models;
using HereticalSolutions.BeaverDamLoader.Persistence;

using HereticalSolutions.Networking.FileTransfer;

namespace HereticalSolutions.BeaverDamLoader.Services
{
	/// <summary>
	/// One catalog row as the coordinator sees it: the stable record, the live immutable
	/// snapshot when present, the reconciled artifact evidence, and everything derived from
	/// them. Entries are replaced wholesale on change; identity is the stable
	/// <see cref="Record"/>'s <c>DownloadId</c>, so row view models can be preserved across
	/// updates without ever aliasing mutable state (spec 5.2, 6.3).
	/// </summary>
	public sealed class CatalogEntry
	{
		/// <summary>Creates an entry.</summary>
		public CatalogEntry(
			DownloadRecord record,
			TransferSnapshot? snapshot,
			ArtifactInspection? inspection)
		{
			Record = record;
			Snapshot = snapshot;
			Inspection = inspection;
			Presentation = PresentationStateDeriver.Derive(record, inspection, snapshot);
			Commands = CommandAvailability.Derive(record, Presentation, inspection);
		}

		/// <summary>The stable catalog record.</summary>
		public DownloadRecord Record { get; }

		/// <summary>The live immutable engine snapshot, or null when offline.</summary>
		public TransferSnapshot? Snapshot { get; }

		/// <summary>Reconciled disk evidence, or null before reconciliation.</summary>
		public ArtifactInspection? Inspection { get; }

		/// <summary>Derived presentation state.</summary>
		public PresentationState Presentation { get; }

		/// <summary>Which commands are legal right now.</summary>
		public CommandAvailability Commands { get; }

		/// <summary>Stable identity used to preserve row view models.</summary>
		public Guid DownloadId => Record.DownloadId;

		/// <summary>Produces the same entry shape with a new snapshot.</summary>
		public CatalogEntry WithSnapshot(TransferSnapshot? snapshot)
		{
			return new CatalogEntry(Record, snapshot, Inspection);
		}

		/// <summary>Produces the same entry shape with new reconciled evidence.</summary>
		public CatalogEntry WithInspection(ArtifactInspection? inspection)
		{
			return new CatalogEntry(Record, Snapshot, inspection);
		}
	}

	/// <summary>
	/// The outcome of one operator command. Commands never report success unless the engine
	/// acknowledged it (spec 4.3, 6.3).
	/// </summary>
	public sealed class CommandResult
	{
		private CommandResult(
			bool succeeded,
			Guid? downloadId,
			string message,
			string? diagnostic)
		{
			Succeeded = succeeded;
			DownloadId = downloadId;
			Message = message;
			Diagnostic = diagnostic;
		}

		/// <summary>True only when the operation actually took effect.</summary>
		public bool Succeeded { get; }

		/// <summary>The affected catalog entry, when one is known.</summary>
		public Guid? DownloadId { get; }

		/// <summary>Concise user-facing text.</summary>
		public string Message { get; }

		/// <summary>Copyable diagnostic context, when there is a failure to explain.</summary>
		public string? Diagnostic { get; }

		/// <summary>Creates a success.</summary>
		public static CommandResult Ok(Guid? downloadId, string message)
		{
			return new CommandResult(true, downloadId, message, null);
		}

		/// <summary>Creates a failure with concise text and copyable detail.</summary>
		public static CommandResult Fail(Guid? downloadId, string message, string? diagnostic = null)
		{
			return new CommandResult(false, downloadId, message, diagnostic);
		}
	}

	/// <summary>Severity of an in-app notification (design 5.7).</summary>
	public enum ENotificationSeverity
	{
		/// <summary>Neutral information.</summary>
		Information,

		/// <summary>Something succeeded.</summary>
		Success,

		/// <summary>Something needs attention.</summary>
		Warning,

		/// <summary>Something failed.</summary>
		Error
	}

	/// <summary>
	/// An in-app notification. Nothing leaves the machine: there is no crash upload and no
	/// native notification in this release.
	/// </summary>
	public sealed class CatalogNotification
	{
		/// <summary>Creates a notification.</summary>
		public CatalogNotification(
			ENotificationSeverity severity,
			string message,
			string? diagnostic = null,
			Guid? relatedDownloadId = null)
		{
			Severity = severity;
			Message = message;
			Diagnostic = diagnostic;
			RelatedDownloadId = relatedDownloadId;
		}

		/// <summary>Visual and semantic severity.</summary>
		public ENotificationSeverity Severity { get; }

		/// <summary>Concise user-facing text.</summary>
		public string Message { get; }

		/// <summary>Copyable diagnostic context.</summary>
		public string? Diagnostic { get; }

		/// <summary>The entry the notification concerns, when known.</summary>
		public Guid? RelatedDownloadId { get; }
	}

	/// <summary>The values a new download is requested with (spec 3.1).</summary>
	public sealed class NewDownloadRequest
	{
		/// <summary>Absolute HTTP(S) source URL.</summary>
		public string Url { get; set; } = string.Empty;

		/// <summary>Absolute destination file path.</summary>
		public string DestinationPath { get; set; } = string.Empty;

		/// <summary>Display name shown in the catalog.</summary>
		public string DisplayName { get; set; } = string.Empty;

		/// <summary>Expected checksum digest, when supplied.</summary>
		public string? ExpectedChecksum { get; set; }

		/// <summary>Checksum algorithm.</summary>
		public EChecksumType ChecksumType { get; set; } = EChecksumType.Sha256;

		/// <summary>Whether this download may fall back to the whole-body stream pipeline.</summary>
		public bool AllowStreamFallback { get; set; } = true;
	}

	/// <summary>
	/// What an explicit, non-recursive checkpoint import found (spec 6.4).
	/// </summary>
	public sealed class ImportSummary
	{
		/// <summary>Directory the import scanned.</summary>
		public string Directory { get; set; } = string.Empty;

		/// <summary>Resumable checkpoints the engine discovered.</summary>
		public int Discovered { get; set; }

		/// <summary>New catalog entries created.</summary>
		public int Imported { get; set; }

		/// <summary>Discoveries merged into an existing identity instead of duplicating it.</summary>
		public int Merged { get; set; }

		/// <summary>Checkpoint files that could not be read.</summary>
		public int SkippedCorrupt { get; set; }

		/// <summary>Checkpoint files using an unsupported version.</summary>
		public int SkippedUnsupportedVersion { get; set; }

		/// <summary>Stream-mode artifacts, which are never resumable.</summary>
		public int SkippedStreamArtifacts { get; set; }

		/// <summary>Temporary checkpoint fragments ignored.</summary>
		public int SkippedTemporaryFiles { get; set; }

		/// <summary>Human-readable notes, one per noteworthy discovery.</summary>
		public List<string> Notes { get; } = new List<string>();

		/// <summary>Total files examined in the directory.</summary>
		public int Examined { get; set; }
	}

	/// <summary>
	/// What startup did (spec 6.5).
	/// </summary>
	public sealed class StartupOutcome
	{
		/// <summary>Creates the outcome.</summary>
		public StartupOutcome(
			ECatalogLoadOutcome loadOutcome,
			int entryCount,
			int markedInterrupted,
			int autoResumed,
			string? detail,
			IReadOnlyList<string> evidencePaths)
		{
			LoadOutcome = loadOutcome;
			EntryCount = entryCount;
			MarkedInterrupted = markedInterrupted;
			AutoResumed = autoResumed;
			Detail = detail;
			EvidencePaths = evidencePaths;
		}

		/// <summary>How the catalog document resolved.</summary>
		public ECatalogLoadOutcome LoadOutcome { get; }

		/// <summary>Rows present after loading.</summary>
		public int EntryCount { get; }

		/// <summary>Rows a previous process left live, now marked interrupted.</summary>
		public int MarkedInterrupted { get; }

		/// <summary>Rows automatically resumed under the opt-in policy.</summary>
		public int AutoResumed { get; }

		/// <summary>Reason text for a degraded load.</summary>
		public string? Detail { get; }

		/// <summary>Evidence files preserved during recovery.</summary>
		public IReadOnlyList<string> EvidencePaths { get; }
	}

	/// <summary>
	/// Tunables for the coordinator's coalescing and persistence policy (spec 6.3).
	/// </summary>
	public sealed class DownloadCoordinatorOptions
	{
		/// <summary>Interval for flushing coalesced progress to the UI.</summary>
		public int UiCoalesceIntervalMs { get; set; } = 100;

		/// <summary>Minimum interval between progress-only catalog writes.</summary>
		public int CatalogProgressThrottleMs { get; set; } = 5_000;

		/// <summary>Whether startup may automatically resume valid interrupted ranged items.</summary>
		public EStartupResumePolicy StartupResumePolicy { get; set; } = EStartupResumePolicy.Manual;
	}
}
