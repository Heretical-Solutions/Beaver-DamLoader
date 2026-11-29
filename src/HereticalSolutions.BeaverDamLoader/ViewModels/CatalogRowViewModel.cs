using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using CommunityToolkit.Mvvm.ComponentModel;

using HereticalSolutions.BeaverDamLoader.Models;
using HereticalSolutions.BeaverDamLoader.Services;
using HereticalSolutions.BeaverDamLoader.Services.Formatting;

using HereticalSolutions.Networking.FileTransfer;

namespace HereticalSolutions.BeaverDamLoader.ViewModels
{
	/// <summary>
	/// One catalog row. The instance is stable for the life of its <see cref="DownloadId"/>:
	/// updates replace the <see cref="Entry"/> payload in place rather than rebuilding the row, so
	/// selection, scroll position and focus survive progress (spec 5.2).
	/// </summary>
	public sealed partial class CatalogRowViewModel : ObservableObject
	{
		private CatalogEntry entry;

		/// <summary>Creates a row for an entry.</summary>
		public CatalogRowViewModel(CatalogEntry entry)
		{
			this.entry = entry ?? throw new ArgumentNullException(nameof(entry));
		}

		/// <summary>The stable identity that survives retry, resume and restart.</summary>
		public Guid DownloadId => entry.DownloadId;

		/// <summary>The current immutable snapshot of this row's state.</summary>
		public CatalogEntry Entry => entry;

		/// <summary>The catalog record behind the row.</summary>
		public DownloadRecord Record => entry.Record;

		/// <summary>Derived presentation.</summary>
		public PresentationState Presentation => entry.Presentation;

		/// <summary>Which commands are legal right now.</summary>
		public CommandAvailability Commands => entry.Commands;

		/// <summary>The live engine snapshot, when this row has a runner.</summary>
		public TransferSnapshot? Snapshot => entry.Snapshot;

		/// <summary>Reconciled disk evidence, when inspection has run.</summary>
		public ArtifactInspection? Inspection => entry.Inspection;

		/// <summary>Chunk states to visualize, with provenance.</summary>
		public ChunkMapProjection Chunks => ChunkMapProjector.Project(entry);

		/// <summary>Row title.</summary>
		public string Title => string.IsNullOrWhiteSpace(Record.DisplayName)
			? System.IO.Path.GetFileName(Record.DestinationPath)
			: Record.DisplayName;

		/// <summary>The single status label.</summary>
		public string StatusLabel => StatusFormat.Label(Presentation.DisplayStatus);

		/// <summary>Severity driving the restrained accent.</summary>
		public EStatusSeverity Severity => StatusFormat.Severity(Presentation.DisplayStatus);

		/// <summary>True when a live runner backs this row.</summary>
		public bool IsLive => Presentation.HasLiveRunner;

		/// <summary>Source URL.</summary>
		public string UrlText => Record.SourceUrl;

		/// <summary>Destination path.</summary>
		public string DestinationText => Record.DestinationPath;

		/// <summary>True when progress is determinate, so a bar is meaningful (spec 3.4).</summary>
		public bool IsDeterminate => TransferFormatting.IsDeterminate(
			Record.BytesDownloaded,
			Record.TotalBytes);

		/// <summary>Determinate percentage for a progress bar, or null when indeterminate.</summary>
		public double? ProgressPercent
		{
			get
			{
				if (!TransferFormatting.IsDeterminate(Record.BytesDownloaded, Record.TotalBytes))
					return null;

				return Math.Clamp(
					Record.BytesDownloaded / (double)Record.TotalBytes * 100d,
					0d,
					100d);
			}
		}

		/// <summary>Percentage text, or the indeterminate placeholder.</summary>
		public string ProgressText => TransferFormatting.FormatPercent(
			Record.BytesDownloaded,
			Record.TotalBytes);

		/// <summary>Byte counter, always showing the committed byte count.</summary>
		public string CounterText => TransferFormatting.FormatProgressCounter(
			Record.BytesDownloaded,
			Record.TotalBytes);

		/// <summary>Exact committed byte count.</summary>
		public string ExactBytesText => TransferFormatting.FormatBytesExact(Record.BytesDownloaded);

		/// <summary>Known size text, or the unknown placeholder.</summary>
		public string SizeText => TransferFormatting.FormatBytes(Record.TotalBytes);

		/// <summary>Exact known size, when available.</summary>
		public string ExactSizeText => TransferFormatting.FormatBytesExact(Record.TotalBytes);

		/// <summary>Sliding-window throughput, only while it is meaningful.</summary>
		public string SpeedText => TransferFormatting.FormatSpeed(
			IsLive && Snapshot!.BytesPerSecond > 0
				? Snapshot.BytesPerSecond
				: (double?)null);

		/// <summary>Remaining-time estimate, only while it is meaningful.</summary>
		public string EtaText => TransferFormatting.FormatEta(RemainingEstimate());

		/// <summary>Chunk counters, e.g. <c>12 / 32</c>.</summary>
		public string ChunkText => Record.ChunksTotal > 0
			? Record.ChunksWritten.ToString(CultureInfo.InvariantCulture) + " / " +
				Record.ChunksTotal.ToString(CultureInfo.InvariantCulture)
			: TransferFormatting.Unknown;

		/// <summary>Creation time text.</summary>
		public string CreatedText => TransferFormatting.FormatTimestamp(Record.CreatedUtc);

		/// <summary>Last update, relative.</summary>
		public string UpdatedText => TransferFormatting.FormatRelativeAge(
			Record.UpdatedUtc,
			DateTimeOffset.UtcNow);

		/// <summary>Lowercased haystack for the search box (spec 5.2).</summary>
		public string SearchText => string.Join(
			"|",
			new[]
			{
				Title,
				Record.SourceUrl,
				Record.DestinationPath,
				StatusLabel,
				Presentation.ArtifactHealth.ToString(),
				Presentation.ResumeCapability.ToString()
			}).ToLowerInvariant();

		/// <summary>Replaces the row payload and notifies every derived binding.</summary>
		public void Apply(CatalogEntry updated)
		{
			if (updated.DownloadId != DownloadId)
				throw new ArgumentException(
					"A row may only be updated with the entry it represents.",
					nameof(updated));

			entry = updated;

			RaiseAll();
		}

		/// <summary>Names every derived binding, so a row update refreshes them all.</summary>
		private static readonly string[] DerivedPropertyNames =
		{
			nameof(Entry),
			nameof(Record),
			nameof(Presentation),
			nameof(Commands),
			nameof(Snapshot),
			nameof(Inspection),
			nameof(Chunks),
			nameof(Title),
			nameof(StatusLabel),
			nameof(Severity),
			nameof(IsLive),
			nameof(UrlText),
			nameof(DestinationText),
			nameof(IsDeterminate),
			nameof(ProgressPercent),
			nameof(ProgressText),
			nameof(CounterText),
			nameof(ExactBytesText),
			nameof(SizeText),
			nameof(ExactSizeText),
			nameof(SpeedText),
			nameof(EtaText),
			nameof(ChunkText),
			nameof(CreatedText),
			nameof(UpdatedText),
			nameof(SearchText)
		};

		/// <summary>Raises change notification for every derived value by name.</summary>
		public void RaiseAll()
		{
			foreach (string name in DerivedPropertyNames)
				OnPropertyChanged(name);
		}

		private TimeSpan? RemainingEstimate()
		{
			if (!IsLive)
				return null;

			long rate = Snapshot!.BytesPerSecond;

			if (rate <= 0)
				return null;

			long total = Record.TotalBytes;

			if (total <= 0)
				return null;

			long remaining = total - Record.BytesDownloaded;

			if (remaining < 0)
				remaining = 0;

			return TimeSpan.FromSeconds(remaining / (double)rate);
		}
	}

	/// <summary>One in-app notification line (design 5.7).</summary>
	public sealed class NotificationItem
	{
		/// <summary>Creates a notification.</summary>
		public NotificationItem(
			ENotificationSeverity severity,
			string message,
			string? diagnostic,
			Guid? relatedDownloadId = null)
		{
			Severity = severity;
			Message = message;
			Diagnostic = diagnostic;
			RelatedDownloadId = relatedDownloadId;
			TimestampUtc = DateTimeOffset.UtcNow;
		}

		/// <summary>The row the notification concerns, when known.</summary>
		public Guid? RelatedDownloadId { get; }

		/// <summary>Severity.</summary>
		public ENotificationSeverity Severity { get; }

		/// <summary>Concise text.</summary>
		public string Message { get; }

		/// <summary>Copyable detail.</summary>
		public string? Diagnostic { get; }

		/// <summary>When it was raised.</summary>
		public DateTimeOffset TimestampUtc { get; }

		/// <summary>Prefix carried by text as well as colour.</summary>
		public string Prefix => Severity switch
		{
			ENotificationSeverity.Success => "OK",
			ENotificationSeverity.Warning => "WARNING",
			ENotificationSeverity.Error => "ERROR",
			_ => "INFO"
		};

		/// <summary>Full single-line text.</summary>
		public string Text => Prefix + ": " + Message;

		/// <summary>Builds from a coordinator notification.</summary>
		public static NotificationItem From(CatalogNotification notification)
		{
			return new NotificationItem(
				notification.Severity,
				notification.Message,
				notification.Diagnostic,
				notification.RelatedDownloadId);
		}
	}

	/// <summary>A filter rail entry with its live count (design 5.2).</summary>
	public sealed partial class FilterItemViewModel : ObservableObject
	{
		/// <summary>Creates the rail entry.</summary>
		public FilterItemViewModel(ECatalogFilter filter, string label)
		{
			Filter = filter;
			Label = label;
		}

		/// <summary>The filter it selects.</summary>
		public ECatalogFilter Filter { get; }

		/// <summary>Rail label.</summary>
		public string Label { get; }

		/// <summary>Rows matching this filter.</summary>
		[ObservableProperty]
		public partial int Count { get; set; }

		/// <summary>Label plus count, so the count is never colour-only.</summary>
		public string DisplayText => Label + " (" + Count.ToString(CultureInfo.InvariantCulture) + ")";

		/// <summary>Raises <see cref="DisplayText"/> after a count change.</summary>
		partial void OnCountChanged(int value)
		{
			OnPropertyChanged(nameof(DisplayText));
		}
	}

	/// <summary>A sort rail entry.</summary>
	public sealed class SortItemViewModel
	{
		/// <summary>Creates the entry.</summary>
		public SortItemViewModel(ECatalogSort sort, string label)
		{
			Sort = sort;
			Label = label;
		}

		/// <summary>The sort it selects.</summary>
		public ECatalogSort Sort { get; }

		/// <summary>Rail label.</summary>
		public string Label { get; }
	}
}
