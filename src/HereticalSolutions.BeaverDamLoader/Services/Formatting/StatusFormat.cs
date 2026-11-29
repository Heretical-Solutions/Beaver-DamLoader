using System;

using HereticalSolutions.BeaverDamLoader.Models;

namespace HereticalSolutions.BeaverDamLoader.Services.Formatting
{
	/// <summary>
	/// Visual severity behind a status label. The accent is decorative only: every status also
	/// carries its text label (design 7.1, 11 accessibility).
	/// </summary>
	public enum EStatusSeverity
	{
		/// <summary>Neutral, offline or deliberately ended.</summary>
		Neutral,

		/// <summary>A live runner is working.</summary>
		Active,

		/// <summary>Needs attention but has not failed.</summary>
		Warning,

		/// <summary>Terminal failure.</summary>
		Error,

		/// <summary>Finished successfully.</summary>
		Success
	}

	/// <summary>
	/// Turns derived presentation into the exact labels the design specifies (design 7.1) and
	/// maps them onto the filter rail (design 5.2).
	/// </summary>
	public static class StatusFormat
	{
		/// <summary>The compact status label shown in the master list.</summary>
		public static string Label(EDisplayStatus status)
		{
			switch (status)
			{
				case EDisplayStatus.Queued:
					return "Queued";
				case EDisplayStatus.Probing:
					return "Probing";
				case EDisplayStatus.Downloading:
					return "Downloading";
				case EDisplayStatus.PausedPartiallyDownloaded:
					return "Paused — partially downloaded";
				case EDisplayStatus.Finalizing:
					return "Finalizing";
				case EDisplayStatus.Verifying:
					return "Verifying";
				case EDisplayStatus.Completed:
					return "Completed";
				case EDisplayStatus.CompletedFileMissing:
					return "Completed record — file missing";
				case EDisplayStatus.CompletedDataDeleted:
					return "Completed record — local data deleted";
				case EDisplayStatus.Failed:
					return "Failed";
				case EDisplayStatus.Cancelled:
					return "Cancelled";
				case EDisplayStatus.CancelledPartialKept:
					return "Cancelled — partial data kept";
				case EDisplayStatus.CancelledDataDeleted:
					return "Cancelled — local data deleted";
				case EDisplayStatus.Resumable:
					return "Partially downloaded — resumable";
				case EDisplayStatus.Interrupted:
					return "Interrupted";
				case EDisplayStatus.FileMissing:
					return "File missing";
				case EDisplayStatus.PartialNotResumable:
					return "Partial file — not resumable";
				case EDisplayStatus.CheckpointUnreadable:
					return "Checkpoint unreadable";
				case EDisplayStatus.ResumeBlocked:
					return "Resume blocked — files differ";
				case EDisplayStatus.StreamNotResumable:
					return "Not resumable — stream transfer";
				default:
					return status.ToString();
			}
		}

		/// <summary>The severity that drives the restrained row accent.</summary>
		public static EStatusSeverity Severity(EDisplayStatus status)
		{
			switch (status)
			{
				case EDisplayStatus.Completed:
					return EStatusSeverity.Success;

				case EDisplayStatus.Failed:
					return EStatusSeverity.Error;

				case EDisplayStatus.Queued:
				case EDisplayStatus.Probing:
				case EDisplayStatus.Downloading:
				case EDisplayStatus.Finalizing:
				case EDisplayStatus.Verifying:
				case EDisplayStatus.PausedPartiallyDownloaded:
					return EStatusSeverity.Active;

				case EDisplayStatus.CompletedFileMissing:
				case EDisplayStatus.CompletedDataDeleted:
				case EDisplayStatus.FileMissing:
				case EDisplayStatus.PartialNotResumable:
				case EDisplayStatus.CheckpointUnreadable:
				case EDisplayStatus.ResumeBlocked:
				case EDisplayStatus.StreamNotResumable:
				case EDisplayStatus.Interrupted:
					return EStatusSeverity.Warning;

				default:
					return EStatusSeverity.Neutral;
			}
		}

		/// <summary>True when a live runner backs the status.</summary>
		public static bool IsLive(EDisplayStatus status)
		{
			switch (status)
			{
				case EDisplayStatus.Queued:
				case EDisplayStatus.Probing:
				case EDisplayStatus.Downloading:
				case EDisplayStatus.PausedPartiallyDownloaded:
				case EDisplayStatus.Finalizing:
				case EDisplayStatus.Verifying:
					return true;
				default:
					return false;
			}
		}

		/// <summary>
		/// True when the status implies the entry occupies its destination, so inactive-only
		/// actions must refuse it. Paused counts as active (spec 4.6).
		/// </summary>
		public static bool OccupiesDestination(EDisplayStatus status)
		{
			return IsLive(status);
		}

		/// <summary>
		/// Applies the filter rail membership rules (design 5.2). The Failed rail means
		/// "failures", so it follows the record lifecycle: a reconciled failure may carry a more
		/// specific label, but it is still a failure the operator needs to find.
		/// </summary>
		public static bool MatchesFilter(
			EDisplayStatus status,
			EDownloadLifecycle lifecycle,
			ECatalogFilter filter)
		{
			if (filter == ECatalogFilter.Failed)
				return lifecycle == EDownloadLifecycle.Failed;

			return MatchesFilter(status, filter);
		}

		/// <summary>Applies the filter rail membership rules by label alone (design 5.2).</summary>
		public static bool MatchesFilter(EDisplayStatus status, ECatalogFilter filter)
		{
			switch (filter)
			{
				case ECatalogFilter.All:
					return true;

				case ECatalogFilter.Active:
					switch (status)
					{
						case EDisplayStatus.Queued:
						case EDisplayStatus.Probing:
						case EDisplayStatus.Downloading:
						case EDisplayStatus.Finalizing:
						case EDisplayStatus.Verifying:
							return true;
						default:
							return false;
					}

				case ECatalogFilter.Paused:
					return status == EDisplayStatus.PausedPartiallyDownloaded;

				case ECatalogFilter.Completed:
					return status == EDisplayStatus.Completed;

				case ECatalogFilter.Failed:
					return status == EDisplayStatus.Failed;

				case ECatalogFilter.Missing:
					switch (status)
					{
						case EDisplayStatus.FileMissing:
						case EDisplayStatus.CompletedFileMissing:
							return true;
						default:
							return false;
					}

				default:
					return true;
			}
		}

		/// <summary>Counts shown beside each filter label.</summary>
		public static ECatalogFilter[] FilterOrder { get; } =
		{
			ECatalogFilter.All,
			ECatalogFilter.Active,
			ECatalogFilter.Paused,
			ECatalogFilter.Completed,
			ECatalogFilter.Failed,
			ECatalogFilter.Missing
		};

		/// <summary>The filter rail label.</summary>
		public static string FilterLabel(ECatalogFilter filter)
		{
			switch (filter)
			{
				case ECatalogFilter.All:
					return "All";
				case ECatalogFilter.Active:
					return "Active";
				case ECatalogFilter.Paused:
					return "Paused";
				case ECatalogFilter.Completed:
					return "Completed";
				case ECatalogFilter.Failed:
					return "Failed";
				case ECatalogFilter.Missing:
					return "Missing";
				default:
					return filter.ToString();
			}
		}

		/// <summary>The sort rail label.</summary>
		public static string SortLabel(ECatalogSort sort)
		{
			switch (sort)
			{
				case ECatalogSort.RecentUpdate:
					return "Recent update";
				case ECatalogSort.Name:
					return "Name";
				case ECatalogSort.Progress:
					return "Progress";
				case ECatalogSort.Size:
					return "Size";
				case ECatalogSort.CreationDate:
					return "Creation date";
				default:
					return sort.ToString();
			}
		}
	}
}
