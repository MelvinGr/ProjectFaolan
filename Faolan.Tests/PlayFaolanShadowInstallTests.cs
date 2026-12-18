extern alias play;
using System;
using System.IO;
using play::Faolan.Play;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     PlayFaolan.exe's mirror of the game install: the client run from it reads our login server, and the install
	///     itself stays untouched.
	/// </summary>
	public sealed class PlayFaolanShadowInstallTests : IDisposable
	{
		private const string RetailConfig = """
			<Config>
			  <Universe>
			    <Client>
			      <HttpPatchAddr>http://patch.example/upm</HttpPatchAddr>
			      <UniverseAddr>retail.example:7010</UniverseAddr>
			    </Client>
			  </Universe>
			</Config>
			""";

		private readonly string _game = Path.Combine(Path.GetTempPath(), "faolan-play-" + Guid.NewGuid().ToString("N"));

		public PlayFaolanShadowInstallTests()
		{
			Directory.CreateDirectory(Path.Combine(_game, "Data", "Gui"));
			File.WriteAllText(Path.Combine(_game, "Data", "Gui", "font.txt"), "font");
			File.WriteAllText(Path.Combine(_game, "AgeOfConan.exe"), "exe");
			File.WriteAllText(Path.Combine(_game, "LocalConfig.xml"), RetailConfig);
			File.WriteAllText(Path.Combine(_game, "PlayFaolan.json"), "{}");
		}

		public void Dispose()
		{
			// Junctions first, so the recursive delete never walks into the install through one.
			var shadow = Path.Combine(_game, ShadowInstall.FolderName);
			if (Directory.Exists(shadow))
			{
				foreach (var d in new DirectoryInfo(shadow).EnumerateDirectories())
				{
					if (d.LinkTarget != null)
						d.Delete();
				}
			}

			Directory.Delete(_game, true);
		}

		[Fact]
		public void RedirectConfigReplacesOnlyTheLoginServer()
		{
			var redirected = ShadowInstall.RedirectConfig(RetailConfig, "play.example:7010");

			Assert.Equal(RetailConfig.Replace("retail.example:7010", "play.example:7010"), redirected);
		}

		[Fact]
		public void RedirectConfigRefusesAConfigWithoutALoginServer()
		{
			Assert.Throws<PlayException>(() => ShadowInstall.RedirectConfig("<Config></Config>", "play.example:7010"));
		}

		[Fact]
		public void RefreshMirrorsTheInstallAndLeavesItUntouched()
		{
			Assert.SkipUnless(OperatingSystem.IsWindows(), "hard links and junctions are the Windows launcher's");

			var shadow = Refresh();

			Assert.Equal("exe", File.ReadAllText(Path.Combine(shadow.Folder, "AgeOfConan.exe")));
			Assert.Equal("font", File.ReadAllText(Path.Combine(shadow.Folder, "Data", "Gui", "font.txt")));
			Assert.NotNull(new DirectoryInfo(Path.Combine(shadow.Folder, "Data")).LinkTarget);
			Assert.Contains("<UniverseAddr>play.example:7010</UniverseAddr>", File.ReadAllText(Path.Combine(shadow.Folder, "LocalConfig.xml")));

			// Our own files are not mirrored, and the install's config still names retail.
			Assert.False(File.Exists(Path.Combine(shadow.Folder, "PlayFaolan.json")));
			Assert.False(Directory.Exists(Path.Combine(shadow.Folder, ShadowInstall.FolderName)));
			Assert.Equal(RetailConfig, File.ReadAllText(Path.Combine(_game, "LocalConfig.xml")));
		}

		[Fact]
		public void RefreshRelinksAFileTheGameReplaced()
		{
			Assert.SkipUnless(OperatingSystem.IsWindows(), "hard links and junctions are the Windows launcher's");

			Refresh();

			// A Steam update writes a new file in place of the old one, which leaves the mirror's link on the old one.
			File.Delete(Path.Combine(_game, "AgeOfConan.exe"));
			File.WriteAllText(Path.Combine(_game, "AgeOfConan.exe"), "patched exe");
			var shadow = Refresh();

			Assert.Equal("patched exe", File.ReadAllText(Path.Combine(shadow.Folder, "AgeOfConan.exe")));
		}

		[Fact]
		public void RefreshKeepsAFileTheClientReplacedInTheMirror()
		{
			Assert.SkipUnless(OperatingSystem.IsWindows(), "hard links and junctions are the Windows launcher's");

			File.WriteAllText(Path.Combine(_game, "shader.cache.local"), "install cache");
			File.SetLastWriteTimeUtc(Path.Combine(_game, "shader.cache.local"), DateTime.UtcNow.AddHours(-1));
			var shadow = Refresh();

			// The client writes a new file in place of the linked one.
			var cache = Path.Combine(shadow.Folder, "shader.cache.local");
			File.Delete(cache);
			File.WriteAllText(cache, "client cache");
			Refresh();

			Assert.Equal("client cache", File.ReadAllText(cache));
			Assert.Equal("install cache", File.ReadAllText(Path.Combine(_game, "shader.cache.local")));
		}

		[Fact]
		public void RefreshDropsTheLinkOfAFolderTheGameRemoved()
		{
			Assert.SkipUnless(OperatingSystem.IsWindows(), "hard links and junctions are the Windows launcher's");

			Directory.CreateDirectory(Path.Combine(_game, "Old"));
			Refresh();
			Directory.Delete(Path.Combine(_game, "Old"));
			var shadow = Refresh();

			Assert.False(Directory.Exists(Path.Combine(shadow.Folder, "Old")));
		}

		[Fact]
		public void RefreshPicksUpAChangedServerAndConfig()
		{
			Assert.SkipUnless(OperatingSystem.IsWindows(), "hard links and junctions are the Windows launcher's");

			Refresh();
			File.WriteAllText(Path.Combine(_game, "LocalConfig.xml"), RetailConfig.Replace("patch.example", "patch2.example"));
			var shadow = Refresh("other.example:7510");

			var config = File.ReadAllText(Path.Combine(shadow.Folder, "LocalConfig.xml"));
			Assert.Contains("<UniverseAddr>other.example:7510</UniverseAddr>", config);
			Assert.Contains("patch2.example", config);
		}

		private ShadowInstall Refresh(string server = "play.example:7010")
		{
			var shadow = new ShadowInstall(_game, _ => { });
			shadow.Refresh(server);
			return shadow;
		}
	}
}
