using System.IO;
using System.Linq;
using Faolan.Core.Cli;
using Faolan.Core.Rdb;
using Faolan.Core.Rdb.Assets;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     Each sex's standing idle, read from the client's ANIMSYS sets. Non-hermetic: runs only where the client RDB is
	///     present (<c>Content:RdbDir</c>), and skips elsewhere.
	/// </summary>
	public class AnimationCatalogPlayerIdleTests
	{
		[Theory]
		[InlineData(true, 3465239u)]
		[InlineData(false, 11859u)]
		public void PlayerIdle_ResolvesToTheStandingClip(bool female, uint rdbname)
		{
			var rdb = OpenRdb();
			Assert.SkipWhen(rdb == null, "client RDB unavailable: set Content:RdbDir");

			using (rdb)
			{
				var clips = AnimationCatalog.ListClips(rdb, AnimationCatalog.PlayerSkeleton(female));
				Assert.Equal(rdbname, clips.Single(c => c.Name == AnimationCatalog.PlayerIdle(female)).Rdbname);
			}
		}

		[Fact]
		public void ANameSetsShare_ResolvesToTheClipMostSetsMapItTo()
		{
			var rdb = OpenRdb();
			Assert.SkipWhen(rdb == null, "client RDB unavailable: set Content:RdbDir");

			using (rdb)
			{
				// The first 9612 set in the master catalog maps movement_idle to 118143, a prop clip that animates only
				// rig_bone_Box* bones; most of the others map it to the standing idle 11859.
				var clips = AnimationCatalog.ListClips(rdb, AnimationCatalog.PlayerSkeleton(false));
				Assert.Equal(11859u, clips.Single(c => c.Name == "movement_idle").Rdbname);
			}
		}

		private static RdbReader? OpenRdb()
		{
			// The configured CDN mirror rides along, as every reader's does, so a CDN-only clip set is not lost.
			var config = FaolanCommandLine.Build();
			var rdbDir = config.ContentRdbDir;
			return string.IsNullOrEmpty(rdbDir) || !File.Exists(Path.Combine(rdbDir, "le.idx"))
				? null
				: new RdbReader(rdbDir, config.CdnPublicAddress);
		}
	}
}
