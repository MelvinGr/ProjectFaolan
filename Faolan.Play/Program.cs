using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Faolan.Core.Crypt;

namespace Faolan.Play
{
	/// <summary>
	///     PlayFaolan.exe: placed in a player's Age of Conan folder, it starts that game against a Faolan server and
	///     leaves the install untouched, so launching from Steam still plays retail.
	/// </summary>
	/// <remarks>
	///     It refreshes the <see cref="ShadowInstall" /> and starts the client from it. The client runs only when
	///     started with the two flags ConanPatcher.exe passes it, <c>-clienthash</c> (the MD5 of the exe) and
	///     <c>-key</c> (a fresh <see cref="ClientLaunchToken" />), and bounces to the patcher otherwise;
	///     docs/tooling/client-launcher.md describes both. Arguments given to PlayFaolan.exe are passed on to the client.
	/// </remarks>
	[SupportedOSPlatform("windows")]
	internal static partial class Program
	{
		private const string Title = "Play Faolan";

		private static int Main(string[] args)
		{
			var log = new StringBuilder();
			string? logPath = null;
			try
			{
				var gameDir = Path.GetDirectoryName(Environment.ProcessPath)
				              ?? throw new PlayException("Could not tell which folder PlayFaolan.exe is in.");
				var settings = PlaySettings.Load(gameDir);
				var exeName = settings.DirectX10 ? "AgeOfConanDX10.exe" : "AgeOfConan.exe";

				if (!File.Exists(Path.Combine(gameDir, exeName)))
					throw new PlayException($"""
						PlayFaolan.exe has to be in your Age of Conan folder, next to {exeName}.

						In Steam: right-click Age of Conan > Manage > Browse local files, and move PlayFaolan.exe there.
						""");

				var shadow = new ShadowInstall(gameDir, line => log.AppendLine(line));
				logPath = Path.Combine(shadow.Folder, "PlayFaolan.log");
				log.AppendLine($"{DateTime.Now:u} server {settings.Server}, client {exeName}, {(settings.LoginKey == null ? "no login key" : "login key patched")}, CDN {settings.Cdn ?? "retail"}");

				if (IsRunningFrom(shadow.Folder))
					throw new PlayException("Age of Conan is already running on Faolan. Close it before starting another.");

				try
				{
					shadow.Refresh(settings.Server, exeName, settings.LoginKey, settings.Cdn);
				}
				catch (Win32Exception e)
				{
					throw new PlayException($"""
						Could not prepare the Faolan folder inside your game folder:
						{e.Message}

						The game has to be on an NTFS drive (most Windows drives are), and you need permission to write to its folder.
						""");
				}

				var exe = Path.Combine(shadow.Folder, exeName);
				var psi = new ProcessStartInfo(exe)
				{
					WorkingDirectory = shadow.Folder,
					UseShellExecute = false
				};

				foreach (var a in LaunchArguments(exe))
					psi.ArgumentList.Add(a);
				foreach (var a in args)
					psi.ArgumentList.Add(a);

				using var client = Process.Start(psi) ?? throw new PlayException($"Could not start {exeName}.");
				log.AppendLine($"started {exeName} (pid {client.Id})");
				return 0;
			}
			catch (Exception e)
			{
				log.AppendLine(e.ToString());
				MessageBoxW(IntPtr.Zero, e is PlayException ? e.Message : $"Something went wrong:\n{e.Message}", Title, 0x10);
				return 1;
			}
			finally
			{
				if (logPath != null && Directory.Exists(Path.GetDirectoryName(logPath)))
				{
					try
					{
						File.WriteAllText(logPath, log.ToString());
					}
					catch (IOException)
					{
					}
				}
			}
		}

		/// <summary>The gate flags the client needs to run without bouncing to ConanPatcher.exe.</summary>
		private static IEnumerable<string> LaunchArguments(string exe)
		{
			using var stream = File.OpenRead(exe);
			yield return "-noconsole";
			yield return "-clienthash";
			yield return Convert.ToHexStringLower(MD5.HashData(stream));
			yield return "-key";
			yield return ClientLaunchToken.Now();
		}

		/// <summary>Whether a client started from <paramref name="folder" /> is still running.</summary>
		private static bool IsRunningFrom(string folder)
		{
			foreach (var name in new[] { "AgeOfConan", "AgeOfConanDX10" })
			{
				foreach (var process in Process.GetProcessesByName(name))
				{
					using (process)
					{
						try
						{
							if (process.MainModule?.FileName is { } path &&
							    path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
								return true;
						}
						catch (Exception e) when (e is Win32Exception or InvalidOperationException)
						{
							// A process that exited meanwhile, or one we may not inspect: not ours.
						}
					}
				}
			}

			return false;
		}

		[LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
		private static partial int MessageBoxW(IntPtr owner, string text, string caption, uint type);
	}
}
