using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace HereticalSolutions.BeaverDamLoader.Services.Interaction
{
	/// <summary>
	/// Launches desktop associations using per-OS helper commands with an argument list, never a
	/// concatenated shell string, so a path containing quotes, spaces or metacharacters cannot be
	/// reinterpreted as a command (spec 8).
	/// </summary>
	public sealed class ProcessLauncherService : ILauncherService
	{
		/// <inheritdoc/>
		public Task<LaunchOutcome> OpenFileAsync(string path)
		{
			if (!File.Exists(path))
				return Task.FromResult(LaunchOutcome.Fail(
					"The file is no longer present.",
					"Path does not exist: " + path));

			return LaunchAsync(path, reveal: false, path);
		}

		/// <inheritdoc/>
		public Task<LaunchOutcome> OpenContainingFolderAsync(string path)
		{
			string? directory = Path.GetDirectoryName(path);

			if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
			{
				return Task.FromResult(LaunchOutcome.Fail(
					"The containing folder no longer exists.",
					"Directory does not exist: " + (directory ?? "<none>")));
			}

			// Windows reveals the selected item; POSIX file managers open the folder, so the
			// target path is passed for reveal and the directory for plain opening.
			return LaunchAsync(directory, reveal: true, path);
		}

		private static async Task<LaunchOutcome> LaunchAsync(
			string target,
			bool reveal,
			string originalPath)
		{
			ProcessStartInfo? startInfo = BuildStartInfo(target, reveal, originalPath);

			if (startInfo == null)
			{
				return LaunchOutcome.Fail(
					"Opening files is not supported on this platform.",
					"No desktop opener is defined for " + RuntimeInformation.OSDescription + ".");
			}

			try
			{
				using Process? process = Process.Start(startInfo);

				if (process == null)
				{
					return LaunchOutcome.Fail(
						"The desktop did not open the target.",
						"Process.Start returned no process for '" + target + "'.");
				}

				// The helper exits immediately; do not block the UI on a child that may stay
				// alive as the file manager itself.
				await Task.Run(() => WaitForExitOrTimeout(process, TimeSpan.FromMilliseconds(1_500)));

				if (process.HasExited && process.ExitCode != 0)
				{
					return LaunchOutcome.Fail(
						"The desktop reported a problem opening the target.",
						"Exit code " + process.ExitCode + " for '" + target + "'.");
				}

				return LaunchOutcome.Ok(reveal
					? "Opened the containing folder."
					: "Opened the file.");
			}
			catch (Exception ex)
			{
				return LaunchOutcome.Fail(
					"The desktop could not open the target.",
					ex.GetType().Name + ": " + ex.Message);
			}
		}

		private static ProcessStartInfo? BuildStartInfo(string target, bool reveal, string originalPath)
		{
			if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
			{
				// Explorer's /select is the only documented reveal switch; UseShellExecute lets
				// Windows resolve the file association itself.
				return new ProcessStartInfo
				{
					FileName = reveal ? "explorer.exe" : target,
					UseShellExecute = reveal ? false : true,
					RedirectStandardOutput = false,
					RedirectStandardError = false
				};
			}

			string? helper = DetectPosixOpener();

			if (helper == null)
				return null;

			var startInfo = new ProcessStartInfo
			{
				FileName = helper,
				UseShellExecute = false,
				RedirectStandardOutput = false,
				RedirectStandardError = false
			};

			// ArgumentList, not a formatted string: the path is always a single argument.
			if (reveal && RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
			{
				startInfo.ArgumentList.Add("-R");

				startInfo.ArgumentList.Add(originalPath);
			}
			else
			{
				startInfo.ArgumentList.Add(target);
			}

			return startInfo;
		}

		private static string? DetectPosixOpener()
		{
			if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
				return "open";

			// Linux and other POSIX desktops: prefer the XDG standard, then a Wayland portal.
			if (ExecutableExists("xdg-open"))
				return "xdg-open";

			if (ExecutableExists("gio"))
				return "gio";

			return null;
		}

		private static bool ExecutableExists(string command)
		{
			string? pathVariable = Environment.GetEnvironmentVariable("PATH");

			if (string.IsNullOrEmpty(pathVariable))
				return false;

			foreach (string directory in pathVariable.Split(Path.PathSeparator))
			{
				if (string.IsNullOrWhiteSpace(directory))
					continue;

				try
				{
					if (File.Exists(Path.Combine(directory, command)))
						return true;
				}
				catch (Exception)
				{
				}
			}

			return false;
		}

		private static void WaitForExitOrTimeout(Process process, TimeSpan wait)
		{
			try
			{
				process.WaitForExit(wait);
			}
			catch (Exception)
			{
			}
		}
	}
}
