using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using HereticalSolutions.BeaverDamLoader.Models;
using HereticalSolutions.BeaverDamLoader.Persistence;
using HereticalSolutions.BeaverDamLoader.Services;
using HereticalSolutions.BeaverDamLoader.Services.Interaction;
using HereticalSolutions.BeaverDamLoader.ViewModels;

using HereticalSolutions.Networking.FileTransfer;

namespace HereticalSolutions.BeaverDamLoader.Tests.Support
{
	/// <summary>
	/// Wires the real shell view model to the real coordinator, the real catalog and settings
	/// stores, and the real checkpoint inspector over a redirected data root, with the engine and
	/// every host interaction scripted. This is the harness the headless UI tests run against, so
	/// they exercise the same object graph the desktop host builds.
	/// </summary>
	public sealed class ShellHarness : IDisposable
	{
		/// <summary>Isolated scratch directory for catalog, settings and downloads.</summary>
		public readonly TempDirectory Scratch;

		/// <summary>Redirected per-user data root.</summary>
		public readonly IAppDataRoots Roots;

		/// <summary>Real file-backed catalog store.</summary>
		public readonly LocalCatalogStore CatalogStore;

		/// <summary>Real file-backed settings store.</summary>
		public readonly LocalSettingsStore SettingsStore;

		/// <summary>Real inspector over real checkpoint primitives.</summary>
		public readonly CheckpointInspector Inspector;

		/// <summary>Controllable UI dispatcher.</summary>
		public readonly ManualUiDispatcher Dispatcher;

		/// <summary>Fake clock.</summary>
		public readonly FakeClock Clock;

		/// <summary>Coordinator options.</summary>
		public readonly DownloadCoordinatorOptions Options;

		/// <summary>Scripted engine client.</summary>
		public readonly FakeTransferClient Client;

		/// <summary>Real coordinator over the scripted client.</summary>
		public readonly DownloadCoordinator Coordinator;

		/// <summary>Scripted confirmations.</summary>
		public readonly FakeConfirmationService Confirmations;

		/// <summary>Scripted pickers.</summary>
		public readonly FakePickerService Picker;

		/// <summary>Recording launcher.</summary>
		public readonly FakeLauncherService Launcher;

		/// <summary>Recording clipboard.</summary>
		public readonly FakeClipboardService Clipboard;

		/// <summary>Recording theme service.</summary>
		public readonly FakeThemeService Theme;

		/// <summary>Scripted dialog host.</summary>
		public readonly FakeDialogOpener Dialogs;

		/// <summary>The shell under test.</summary>
		public readonly MainShellViewModel Shell;

		/// <summary>Builds a harness with an empty catalog and default settings.</summary>
		public ShellHarness(bool startShell = false)
		{
			Scratch = new TempDirectory("shell");

			Roots = AppDataRoots.ForDirectory(Scratch.Root);

			CatalogStore = new LocalCatalogStore(Roots);

			SettingsStore = new LocalSettingsStore(Roots);

			Inspector = new CheckpointInspector();

			Dispatcher = new ManualUiDispatcher();

			Clock = new FakeClock(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero));

			Options = new DownloadCoordinatorOptions
			{
				UiCoalesceIntervalMs = 0,
				CatalogProgressThrottleMs = 5_000
			};

			Client = new FakeTransferClient();

			Coordinator = new DownloadCoordinator(
				Client,
				_ => Client,
				CatalogStore,
				Inspector,
				Dispatcher,
				Clock,
				Options);

			Confirmations = new FakeConfirmationService();

			Picker = new FakePickerService();

			Launcher = new FakeLauncherService();

			Clipboard = new FakeClipboardService();

			Theme = new FakeThemeService();

			Dialogs = new FakeDialogOpener();

			Shell = new MainShellViewModel(
				Coordinator,
				SettingsStore,
				Confirmations,
				Picker,
				Launcher,
				Clipboard,
				Theme,
				Dialogs);

			Dispatcher.BindCurrentThread();

			if (startShell)
				Startup();
		}

		/// <summary>
		/// Declares the calling thread as the harness UI thread. Called by every body-driven entry
		/// point so a NUnit worker switch cannot strand the dispatcher.
		/// </summary>
		private void Bind() => Dispatcher.BindCurrentThread();

		/// <summary>Every visible row.</summary>
		public IReadOnlyList<CatalogRowViewModel> Visible => Shell.VisibleRows.ToList();

		/// <summary>Every retained row.</summary>
		public IReadOnlyList<CatalogRowViewModel> All => Shell.Rows.ToList();

		/// <summary>Runs shell startup, draining the dispatcher afterwards.</summary>
		public StartupOutcome Startup()
		{
			Bind();

			StartupOutcome outcome = Shell.StartupAsync().GetAwaiter().GetResult();

			Dispatcher.Drain();

			return outcome;
		}

		/// <summary>Runs a shell task to completion, draining queued UI work as it goes.</summary>
		public T Run<T>(System.Threading.Tasks.Task<T> task)
		{
			Bind();

			return UiPump.Run(task, Dispatcher);
		}

		/// <summary>Runs a shell task that returns no value.</summary>
		public void Run(System.Threading.Tasks.Task task)
		{
			Bind();

			UiPump.RunNonGeneric(task, Dispatcher);
		}

		/// <summary>Drains queued dispatcher work.</summary>
		public void Pump()
		{
			Bind();

			Dispatcher.Drain();
		}

		/// <summary>A destination inside the scratch tree.</summary>
		public string Destination(string name)
		{
			return Scratch.Combine(name);
		}

		/// <summary>Seeds a row through the production adoption seam.</summary>
		public CatalogRowViewModel Seed(DownloadRecord record)
		{
			Bind();

			Coordinator.AdoptRecord(record, null);

			Pump();

			return Shell.Rows.Single(r => r.DownloadId == record.DownloadId);
		}

		/// <summary>Seeds several rows, then reconciles them against the disk.</summary>
		public void SeedAll(params DownloadRecord[] records)
		{
			Bind();

			foreach (DownloadRecord record in records)
				Coordinator.AdoptRecord(record, null);

			Pump();

			Coordinator.Refresh();
		}

		/// <summary>Starts a download through the coordinator and lands its snapshot.</summary>
		public CatalogRowViewModel StartLive(
			string destination,
			ETransferStatus status,
			long bytes = 1024,
			string? url = null)
		{
			Bind();

			CommandResult result = Run(Coordinator.StartAsync(new NewDownloadRequest
			{
				Url = url ?? Records.UrlFor(destination),
				DestinationPath = destination,
				DisplayName = System.IO.Path.GetFileName(destination),
				ChecksumType = EChecksumType.Sha256,
				AllowStreamFallback = true
			}));

			if (!result.Succeeded)
				throw new InvalidOperationException(result.Message + " " + result.Diagnostic);

			Pump();

			CatalogRowViewModel row = Shell.Rows.Single(r => r.DownloadId == result.DownloadId);

			if (status != ETransferStatus.Queued)
			{
				Client.Publish(Client.Snapshot(
					Coordinator.TryJobId(row.DownloadId)!,
					destination,
					status,
					bytesDownloaded: bytes,
					chunkMap: MapFor(status, bytes)));

				Pump();
			}

			return row;
		}

		/// <summary>
		/// Builds the chunk map the engine would publish for a known-size job: four 1 MiB chunks,
		/// committed up to <paramref name="bytes"/>, with the current chunk in flight.
		/// </summary>
		public static EChunkState[] MapFor(ETransferStatus status, long bytes)
		{
			const int chunk = 1024 * 1024;

			var states = new EChunkState[4];

			int committed = (int)Math.Min(4, bytes / chunk);

			for (int i = 0; i < 4; i++)
			{
				if (i < committed)
				{
					states[i] = status == ETransferStatus.Cancelled
						? EChunkState.Cancelled
						: EChunkState.Written;
				}
				else if (i == committed && (status == ETransferStatus.Downloading || status == ETransferStatus.Probing))
				{
					states[i] = EChunkState.InFlight;
				}
				else if (status == ETransferStatus.Failed)
				{
					states[i] = EChunkState.Failed;
				}
				else if (status == ETransferStatus.Cancelled)
				{
					states[i] = EChunkState.Cancelled;
				}
				else
				{
					states[i] = EChunkState.Pending;
				}
			}

			return states;
		}

		/// <summary>Writes a genuine engine checkpoint for a destination.</summary>
		public void WriteCheckpoint(
			string destination,
			long totalBytes = 4 * 1024 * 1024,
			int chunkBytes = 1024 * 1024,
			int writtenChunks = 2)
		{
			TransferCheckpoint checkpoint = Inspections.KnownSizeCheckpoint(
				destination, totalBytes, chunkBytes, writtenChunks);

			checkpoint.Url = Records.UrlFor(destination);
			checkpoint.ResolvedUrl = Records.UrlFor(destination);

			File.WriteAllText(
				destination + CheckpointStore.Extension,
				new CheckpointJsonSerializer().Serialize(checkpoint));
		}

		/// <summary>Disposes the shell's coordinator and the scratch tree.</summary>
		public void Dispose()
		{
			Bind();

			Coordinator.Dispose();

			Scratch.Dispose();
		}
	}
}
