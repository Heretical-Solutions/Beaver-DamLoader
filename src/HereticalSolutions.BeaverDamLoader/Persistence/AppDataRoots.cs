using System;
using System.IO;

namespace HereticalSolutions.BeaverDamLoader.Persistence
{
	/// <summary>
	/// Resolves the per-user directory that holds the catalog and settings.
	/// </summary>
	/// <remarks>
	/// Real roots are per-user OS application-data directories with <c>BeaverDamLoader</c> as
	/// the product segment; nothing is ever written under the repository. The environment
	/// variable <c>BEAVER_DAMLOADER_DATA_ROOT</c> overrides the location for manual isolation,
	/// and <see cref="AppDataRoots.ForDirectory"/> redirects it outright in tests so no
	/// developer state is read or written (spec 5.1, 11.2).
	/// </remarks>
	public interface IAppDataRoots
	{
		/// <summary>Absolute per-user product root.</summary>
		string RootDirectory { get; }

		/// <summary>Absolute path of <c>downloads.json</c>.</summary>
		string CatalogPath { get; }

		/// <summary>Absolute path of the previous-valid catalog generation.</summary>
		string CatalogBackupPath { get; }

		/// <summary>Absolute path of <c>settings.json</c>.</summary>
		string SettingsPath { get; }

		/// <summary>Absolute directory for local, size-bounded log files.</summary>
		string LogDirectory { get; }

		/// <summary>Creates the root directory when it does not exist.</summary>
		void EnsureRoot();
	}

	/// <summary>
	/// The production per-user data root.
	/// </summary>
	public sealed class AppDataRoots : IAppDataRoots
	{
		/// <summary>Product segment used in every OS application-data path.</summary>
		public const string ProductSegment = "BeaverDamLoader";

		/// <summary>Environment variable that overrides the resolved root.</summary>
		public const string DataRootOverrideVariable = "BEAVER_DAMLOADER_DATA_ROOT";

		/// <summary>Resolves the real per-user root, honouring the override variable.</summary>
		public AppDataRoots()
			: this(Resolve(overrideDirectory: null))
		{
		}

		/// <summary>Uses an explicit root, for tests and scripted isolation.</summary>
		public AppDataRoots(string rootDirectory)
		{
			if (string.IsNullOrWhiteSpace(rootDirectory))
				throw new ArgumentException("A data root directory is required.", nameof(rootDirectory));

			RootDirectory = Path.GetFullPath(rootDirectory);
		}

		/// <inheritdoc/>
		public string RootDirectory { get; }

		/// <inheritdoc/>
		public string CatalogPath => Path.Combine(RootDirectory, "downloads.json");

		/// <inheritdoc/>
		public string CatalogBackupPath => CatalogPath + ".bak";

		/// <inheritdoc/>
		public string SettingsPath => Path.Combine(RootDirectory, "settings.json");

		/// <inheritdoc/>
		public string LogDirectory => Path.Combine(RootDirectory, "logs");

		/// <inheritdoc/>
		public void EnsureRoot()
		{
			Directory.CreateDirectory(RootDirectory);
		}

		/// <summary>Creates roots pointed at a single directory, bypassing OS resolution.</summary>
		public static AppDataRoots ForDirectory(string rootDirectory)
		{
			return new AppDataRoots(rootDirectory);
		}

		private static string Resolve(string? overrideDirectory)
		{
			string? fromEnvironment = Environment.GetEnvironmentVariable(DataRootOverrideVariable);

			if (!string.IsNullOrWhiteSpace(fromEnvironment))
				return Path.GetFullPath(fromEnvironment);

			if (!string.IsNullOrWhiteSpace(overrideDirectory))
				return Path.GetFullPath(overrideDirectory);

			// LocalApplicationData is the per-user data location: %LOCALAPPDATA% on Windows
			// and ~/.local/share on Linux. ApplicationData (~/.config on Linux) is the
			// fallback when the platform does not provide the former.
			string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

			if (string.IsNullOrWhiteSpace(root))
				root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

			if (string.IsNullOrWhiteSpace(root))
			{
				throw new DirectoryNotFoundException(
					"No per-user application-data directory is available and " +
					DataRootOverrideVariable + " is not set.");
			}

			return Path.Combine(Path.GetFullPath(root), ProductSegment);
		}
	}
}
