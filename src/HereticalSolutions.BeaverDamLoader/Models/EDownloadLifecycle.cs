using HereticalSolutions.Networking.FileTransfer;

namespace HereticalSolutions.BeaverDamLoader.Models
{
	/// <summary>
	/// The product-owned lifecycle of a catalog entry. It mirrors the engine's
	/// <see cref="ETransferStatus"/> for in-process states and adds <see cref="Interrupted"/>,
	/// which the engine has no equivalent for: a job that was live when the previous process
	/// ended (spec 4.2, 6.5).
	/// </summary>
	public enum EDownloadLifecycle
	{
		/// <summary>Accepted, validated, not yet handed to a runner.</summary>
		Queued,

		/// <summary>Probing the resource and deciding the acquisition mode.</summary>
		Probing,

		/// <summary>Actively transferring.</summary>
		Downloading,

		/// <summary>Deliberately paused in this process, runner still alive.</summary>
		Paused,

		/// <summary>Assembling and flushing written data.</summary>
		Finalizing,

		/// <summary>Verifying the assembled payload against the expected checksum.</summary>
		Verifying,

		/// <summary>Transfer verified and finished.</summary>
		Completed,

		/// <summary>Terminal failure.</summary>
		Failed,

		/// <summary>Deliberately cancelled by the user.</summary>
		Cancelled,

		/// <summary>Was live when the previous process ended; needs reconciliation.</summary>
		Interrupted
	}

	/// <summary>
	/// Maps between the engine's transfer status and the product lifecycle.
	/// </summary>
	public static class DownloadLifecycle
	{
		/// <summary>Projects an engine status onto the product lifecycle.</summary>
		public static EDownloadLifecycle FromEngineStatus(ETransferStatus status)
		{
			switch (status)
			{
				case ETransferStatus.Queued:
					return EDownloadLifecycle.Queued;
				case ETransferStatus.Probing:
					return EDownloadLifecycle.Probing;
				case ETransferStatus.Downloading:
					return EDownloadLifecycle.Downloading;
				case ETransferStatus.Paused:
					return EDownloadLifecycle.Paused;
				case ETransferStatus.Finalizing:
					return EDownloadLifecycle.Finalizing;
				case ETransferStatus.Verifying:
					return EDownloadLifecycle.Verifying;
				case ETransferStatus.Completed:
					return EDownloadLifecycle.Completed;
				case ETransferStatus.Failed:
					return EDownloadLifecycle.Failed;
				case ETransferStatus.Cancelled:
					return EDownloadLifecycle.Cancelled;
				default:
					return EDownloadLifecycle.Failed;
			}
		}

		/// <summary>True for states a live runner can occupy.</summary>
		public static bool IsLiveState(EDownloadLifecycle lifecycle)
		{
			switch (lifecycle)
			{
				case EDownloadLifecycle.Queued:
				case EDownloadLifecycle.Probing:
				case EDownloadLifecycle.Downloading:
				case EDownloadLifecycle.Paused:
				case EDownloadLifecycle.Finalizing:
				case EDownloadLifecycle.Verifying:
					return true;
				default:
					return false;
			}
		}

		/// <summary>True when the entry has finished and holds no runner.</summary>
		public static bool IsTerminal(EDownloadLifecycle lifecycle)
		{
			switch (lifecycle)
			{
				case EDownloadLifecycle.Completed:
				case EDownloadLifecycle.Failed:
				case EDownloadLifecycle.Cancelled:
					return true;
				default:
					return false;
			}
		}

		/// <summary>
		/// True when the entry occupies its destination, so inactive-only actions must refuse
		/// it. Paused counts as active (spec 4.6).
		/// </summary>
		public static bool OccupiesDestination(EDownloadLifecycle lifecycle)
		{
			return IsLiveState(lifecycle);
		}
	}
}
