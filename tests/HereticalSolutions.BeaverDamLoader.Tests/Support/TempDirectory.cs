using System;
using System.IO;

namespace HereticalSolutions.BeaverDamLoader.Tests.Support
{
	/// <summary>
	/// An isolated scratch directory under the OS temp root. Every test that touches the
	/// filesystem or a per-user data root uses one of these so no developer state is read
	/// or written (spec 5.1, 11.2).
	/// </summary>
	public sealed class TempDirectory : IDisposable
	{
		private readonly bool ownsDirectory;

		/// <summary>Creates and reserves a unique scratch directory.</summary>
		public TempDirectory(string prefix)
			: this(
				Path.Combine(
					Path.GetTempPath(),
					"BeaverDamLoader.Tests",
					prefix + "-" + Guid.NewGuid().ToString("N")),
				ownsDirectory: true)
		{
		}

		private TempDirectory(string root, bool ownsDirectory)
		{
			Root = Path.GetFullPath(root);

			this.ownsDirectory = ownsDirectory;

			Directory.CreateDirectory(Root);
		}

		/// <summary>
		/// Wraps an existing directory without taking ownership, so a second process harness can
		/// reuse a catalog root that its caller still owns.
		/// </summary>
		public static TempDirectory AtExisting(string root)
		{
			return new TempDirectory(root, ownsDirectory: false);
		}

		/// <summary>Absolute root of the scratch directory.</summary>
		public string Root { get; }

		/// <summary>Full path of a child entry inside the scratch directory.</summary>
		public string Combine(params string[] parts)
		{
			return Path.Combine(Root, Path.Combine(parts));
		}

		/// <summary>Deletes the scratch directory tree, best effort.</summary>
		public void Dispose()
		{
			if (!ownsDirectory)
				return;

			try
			{
				if (Directory.Exists(Root))
					Directory.Delete(Root, recursive: true);
			}
			catch (Exception)
			{
			}
		}
	}
}
