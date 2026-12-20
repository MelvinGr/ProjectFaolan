using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;
using Faolan.Core.Crypt;

namespace Faolan.Play
{
	/// <summary>
	///     A folder inside the game install that mirrors it through links and differs from it in one file, its own
	///     <c>LocalConfig.xml</c>, which names the Faolan login server.
	/// </summary>
	/// <remarks>
	///     <para>
	///         The client finds <c>LocalConfig.xml</c> through its resource search path, whose first entry is the
	///         current directory (<c>ResolveDataDirectories</c>, client <c>0xc34a20</c>), and reads the login server from
	///         its <c>UniverseAddr</c>. Every other file it reads by relative path too. So the client started from this
	///         folder, with this folder as its working directory, sees the whole install and our config, while the install
	///         itself is never edited and a Steam launch still goes to the retail servers.
	///     </para>
	///     <para>
	///         Files are hard links and directories junctions, so the mirror costs no disk space and needs no rights a
	///         player lacks. Both only work within one NTFS volume, which is why the folder sits inside the install.
	///         The mirror is refreshed at every launch: a Steam update replaces files rather than rewriting them, which
	///         leaves a stale link behind, and the next refresh relinks it. <c>LocalConfig.xml</c> is regenerated from the
	///         install's own each time, so only <c>UniverseAddr</c> ever differs from it.
	///     </para>
	///     <para>
	///         What the client writes into a linked file lands in the install and is shared with retail play. A file it
	///         creates or replaces (its log, <c>shader.cache.local</c>) lands here instead, and is kept while it is newer
	///         than the install's copy.
	///     </para>
	///     <para>
	///         With a login key, the client exe being launched is the one file that is a copy rather than a link: the copy
	///         carries the server's DH public key (<see cref="ClientLoginKeySlot" />), so the server can decrypt the login
	///         block and check the password, while the install's exe keeps retail's key. The copy is remade when the
	///         install's exe is newer (a Steam update), and is replaced by a link again once there is no key. The other
	///         exe stays a link.
	///     </para>
	/// </remarks>
	[SupportedOSPlatform("windows")]
	internal sealed class ShadowInstall(string gameDir, Action<string> log)
	{
		/// <summary>The folder's name inside the install. Every entry of the install with this prefix is ours, not mirrored.</summary>
		public const string FolderName = "PlayFaolan";

		public const string ConfigName = "LocalConfig.xml";

		/// <summary>The client exes: a launched one may be a patched copy, so neither follows the keep-newer rule.</summary>
		private static readonly string[] ClientExeNames = ["AgeOfConan.exe", "AgeOfConanDX10.exe"];

		private static readonly Regex UniverseAddrTag = new("(<UniverseAddr>)(.*?)(</UniverseAddr>)", RegexOptions.Singleline);

		/// <summary>
		///     The client's three CDN keys and the mirror's path tag for each: the mirror routes a request by the tag
		///     ahead of the path, so a key becomes <c>&lt;mirror&gt;/&lt;tag&gt;/upm</c>.
		/// </summary>
		private static readonly (string Key, string Tag)[] CdnKeys =
			[("HttpPatchAddr", "update"), ("ClientHttpPatchAddr", "gameupdate"), ("ControlHttpPatchAddr", "control")];

		public string Folder { get; } = Path.Combine(gameDir, FolderName);

		/// <summary>
		///     Brings the mirror up to date with the install and writes its <c>LocalConfig.xml</c> pointing at
		///     <paramref name="universeAddr" />.
		/// </summary>
		/// <param name="clientExe">The exe about to be launched.</param>
		/// <param name="loginKey">The server's DH public key to patch into that exe's copy, or null for none.</param>
		/// <param name="cdn">The server's CDN mirror to point the client's CDN keys at, or null to keep retail's.</param>
		public void Refresh(string universeAddr, string clientExe, string? loginKey, string? cdn = null)
		{
			Directory.CreateDirectory(Folder);

			var mirrored = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (var entry in new DirectoryInfo(gameDir).EnumerateFileSystemInfos())
			{
				if (entry.Name.StartsWith(FolderName, StringComparison.OrdinalIgnoreCase) ||
				    entry.Name.Equals(ConfigName, StringComparison.OrdinalIgnoreCase))
					continue;

				mirrored.Add(entry.Name);
				var link = Path.Combine(Folder, entry.Name);
				var isClientExe = ClientExeNames.Contains(entry.Name, StringComparer.OrdinalIgnoreCase);
				if (entry is DirectoryInfo)
					MirrorDirectory(link, entry.FullName);
				else if (loginKey != null && entry.Name.Equals(clientExe, StringComparison.OrdinalIgnoreCase))
					PatchedCopy(link, entry.FullName, loginKey);
				else
					MirrorFile(link, entry.FullName, !isClientExe);
			}

			// A junction whose directory left the install would dangle; files of our own are left alone, since the client
			// writes new files here.
			foreach (var stale in new DirectoryInfo(Folder).EnumerateDirectories()
				         .Where(d => d.LinkTarget != null && !mirrored.Contains(d.Name)))
			{
				log($"removing stale link {stale.Name}");
				stale.Delete();
			}

			WriteConfig(universeAddr, cdn);
		}

		/// <summary>
		///     The install's <c>LocalConfig.xml</c> with <c>UniverseAddr</c> replaced and, given a mirror, each CDN key the
		///     install has pointed at it; every other key is kept as the install has it.
		/// </summary>
		public static string RedirectConfig(string config, string universeAddr, string? cdn = null)
		{
			if (!UniverseAddrTag.IsMatch(config))
				throw new PlayException($"The game's {ConfigName} has no <UniverseAddr> entry. Verify the game files in Steam and try again.");

			config = UniverseAddrTag.Replace(config, m => m.Groups[1].Value + universeAddr + m.Groups[3].Value, 1);
			if (cdn == null)
				return config;

			foreach (var (key, tag) in CdnKeys)
				config = new Regex($"(<{key}>)(.*?)(</{key}>)", RegexOptions.Singleline)
					.Replace(config, m => m.Groups[1].Value + $"{cdn}/{tag}/upm" + m.Groups[3].Value, 1);
			return config;
		}

		private void MirrorDirectory(string link, string target)
		{
			var existing = new DirectoryInfo(link);
			if (existing.Exists)
			{
				if (existing.LinkTarget == null)
				{
					// A real directory here was made by the client, not by us: keep its contents and do without the link.
					log($"{existing.Name} is a real folder here, not a link; left as it is");
					return;
				}

				if (string.Equals(Path.TrimEndingDirectorySeparator(existing.LinkTarget).Replace(@"\??\", ""),
					    Path.TrimEndingDirectorySeparator(target), StringComparison.OrdinalIgnoreCase))
					return;

				existing.Delete();
			}
			else if (File.Exists(link))
				File.Delete(link);

			NativeLinks.CreateJunction(link, target);
		}

		private void MirrorFile(string link, string target, bool keepNewer)
		{
			if (Directory.Exists(link))
			{
				log($"{Path.GetFileName(link)} is a folder here but a file in the game; left as it is");
				return;
			}

			if (File.Exists(link))
			{
				if (NativeLinks.IsSameFile(link, target))
					return;

				// The client replaces some files rather than rewriting them (its log, shader.cache.local), so its newer
				// copy here is its own state, not a stale link: keep it. A Steam update leaves the install's copy newer.
				if (keepNewer && File.GetLastWriteTimeUtc(link) > File.GetLastWriteTimeUtc(target))
					return;

				try
				{
					File.Delete(link);
				}
				catch (IOException e)
				{
					log($"{Path.GetFileName(link)} is in use and could not be relinked: {e.Message}");
					return;
				}
				catch (UnauthorizedAccessException e)
				{
					log($"{Path.GetFileName(link)} could not be relinked: {e.Message}");
					return;
				}
			}

			NativeLinks.CreateHardLink(link, target);
		}

		/// <summary>
		///     Makes <paramref name="copy" /> the install's exe with <paramref name="loginKey" /> in its key slot.
		/// </summary>
		/// <remarks>
		///     The copy keeps the install's timestamp until the key is written, so a copy older than the install's exe
		///     predates a Steam update and is remade. The client is not running at this point (Program checks), so the
		///     file can be replaced.
		/// </remarks>
		private void PatchedCopy(string copy, string exe, string loginKey)
		{
			if (File.Exists(copy) && (NativeLinks.IsSameFile(copy, exe) || File.GetLastWriteTimeUtc(exe) > File.GetLastWriteTimeUtc(copy)))
				File.Delete(copy);

			if (!File.Exists(copy))
			{
				log($"copying {Path.GetFileName(exe)} to patch the login key");
				File.Copy(exe, copy);
			}

			var bytes = File.ReadAllBytes(copy);
			switch (ClientLoginKeySlot.Write(bytes, Encoding.ASCII.GetBytes(loginKey)))
			{
				case ClientLoginKeySlot.WriteResult.NoSlot:
				{
					File.Delete(copy);
					throw new PlayException($"This version of {Path.GetFileName(exe)} has no login key to replace, so it cannot log in to this server with a password.");
				}

				case ClientLoginKeySlot.WriteResult.Written:
				{
					File.WriteAllBytes(copy, bytes);
					log("login key patched");
					break;
				}
			}
		}

		private void WriteConfig(string universeAddr, string? cdn)
		{
			var source = Path.Combine(gameDir, ConfigName);
			if (!File.Exists(source))
				throw new PlayException($"The game's {ConfigName} is missing. Verify the game files in Steam and try again.");

			var redirected = RedirectConfig(File.ReadAllText(source), universeAddr, cdn);
			var target = Path.Combine(Folder, ConfigName);

			// Writing through a hard link to the install's own file would redirect retail play too.
			if (File.Exists(target) && NativeLinks.IsSameFile(target, source))
				File.Delete(target);

			if (!File.Exists(target) || File.ReadAllText(target) != redirected)
				File.WriteAllText(target, redirected);
		}
	}
}
