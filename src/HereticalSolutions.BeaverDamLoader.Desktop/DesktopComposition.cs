using System;
using System.IO;

using HereticalSolutions.BeaverDamLoader.Models;
using HereticalSolutions.BeaverDamLoader.Persistence;
using HereticalSolutions.BeaverDamLoader.Services;
using HereticalSolutions.BeaverDamLoader.Services.Interaction;
using HereticalSolutions.BeaverDamLoader.ViewModels;

using HereticalSolutions.Networking.FileTransfer;

namespace HereticalSolutions.BeaverDamLoader.Desktop
{
	/// <summary>
	/// The composition root: the single place that knows every concrete service. Constructor
	/// injection only, with no container (BD-17). Everything it builds is disposable through the
	/// coordinator's shutdown path.
	/// </summary>
	public sealed class DesktopComposition : IDisposable
	{
		private readonly IAppDataRoots roots;

		private readonly ICatalogLock catalogLock;

		private readonly LocalCatalogStore catalogStore;

		private readonly LocalSettingsStore settingsStore;

		private readonly DownloadCoordinator coordinator;

		private bool disposed;

		/// <summary>Builds the production object graph over the real per-user data root.</summary>
		public DesktopComposition()
			: this(new AppDataRoots())
		{
		}

		/// <summary>Builds the object graph over an explicit root, for scripted isolation.</summary>
		public DesktopComposition(IAppDataRoots roots)
			: this(roots, FileCatalogLock.ForRoot(roots.RootDirectory))
		{
		}

		/// <summary>Builds the object graph with an explicit lock, for tests.</summary>
		public DesktopComposition(IAppDataRoots roots, ICatalogLock catalogLock)
		{
			this.roots = roots ?? throw new ArgumentNullException(nameof(roots));
			this.catalogLock = catalogLock ?? throw new ArgumentNullException(nameof(catalogLock));

			roots.EnsureRoot();

			// The lock is taken before anything reads or writes the catalog: two instances over
			// one data root would each hold their own view of downloads.json and the last writer
			// would silently discard the other's records.
			Lock = catalogLock.TryAcquire();

			catalogStore = new LocalCatalogStore(roots);

			settingsStore = new LocalSettingsStore(roots);

			// The client is constructed with the persisted engine settings so a restart honours
			// what the operator chose, and it exists before any subscription is registered.
			AppSettings initialSettings = settingsStore.Load().Settings;

			var client = new TransferClient(initialSettings.Engine.ToFileTransferSettings());

			coordinator = new DownloadCoordinator(
				client,
				settings => new TransferClient(settings),
				catalogStore,
				new CheckpointInspector(),
				new AvaloniaUiDispatcher(),
				SystemClock.Instance,
				new DownloadCoordinatorOptions
				{
					StartupResumePolicy = initialSettings.StartupResumePolicy
				});

			var interaction = new AvaloniaInteractionService();

			Dialogs = new AvaloniaDialogOpener(interaction);

			Shell = new MainShellViewModel(
				coordinator,
				settingsStore,
				interaction,
				interaction,
				new ProcessLauncherService(),
				interaction,
				new PipboyThemeService(),
				Dialogs);
		}

		/// <summary>The result of taking the single-instance catalog lock.</summary>
		public CatalogLockResult Lock { get; }

		/// <summary>True when this process may open the catalog.</summary>
		public bool MayOpenCatalog => Lock.IsOwner;

		/// <summary>The shell the application window binds to.</summary>
		public MainShellViewModel Shell { get; }

		/// <summary>The dialog host.</summary>
		public IDialogOpener Dialogs { get; }

		/// <summary>The transfer service, for shutdown ordering.</summary>
		public IDownloadService Downloads => coordinator;

		/// <summary>Absolute per-user data root in use.</summary>
		public string DataRoot => roots.RootDirectory;

		/// <summary>
		/// The controlled second-instance message (spec 5). It names the competing process and the
		/// data root so the operator can resolve the situation, and it never implies the second
		/// instance did something useful.
		/// </summary>
		public string SecondInstanceMessage
		{
			get
			{
				string detail = Lock.Detail ?? "Another instance already owns the catalog.";

				return "Beaver DamLoader is already running.\n\n" + detail +
					"\n\nCatalog: " + roots.CatalogPath +
					"\n\nThe second instance has opened nothing, so no download was started and " +
					"no catalog entry was changed.";
			}
		}

		/// <summary>Releases the engine and the catalog lock.</summary>
		public void Dispose()
		{
			if (disposed)
				return;

			disposed = true;

			coordinator.Dispose();

			catalogLock.Dispose();
		}
	}
}
