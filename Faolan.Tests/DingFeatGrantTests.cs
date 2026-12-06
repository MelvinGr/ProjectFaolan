using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.GameServer.Progression;
using Xunit;

namespace Faolan.Tests
{
	// The CharacterActionIIR grants a ding carries. Retail sends one per feat the class's feat-class schedule
	// auto-trains at the new level, ordered by base index then id. Among them is the class-progression entry the client
	// reads its attributes and class health from; without it a ranger dinged from 1 to 5 drew 237 health from level-1
	// attributes while the server held 309. The expected sets below are the barbarian 1-10 and 10-13 captures' ding
	// bursts, in capture order.
	public class DingFeatGrantTests
	{
		private const uint Handle = 0x0131B54F;

		[Theory]
		[InlineData(2, new uint[] { 13601, 13700, 124401, 328701 })]
		[InlineData(3, new uint[] { 13602, 124402, 328702 })]
		[InlineData(4, new uint[] { 13603, 124403, 328703 })]
		[InlineData(5, new uint[] { 8306, 8307, 305000, 305001, 305002, 305003, 305004, 305100, 305101, 14100, 14400, 14900, 16700, 124404, 330400 })]
		[InlineData(6, new uint[] { 124405 })]
		[InlineData(7, new uint[] { 16701, 124406 })]
		[InlineData(8, new uint[] { 124407 })]
		[InlineData(9, new uint[] { 16702, 124408 })]
		[InlineData(10, new uint[] { 6001, 6101, 6201, 6301, 6601, 6801, 6901, 7101, 8101, 8401, 13701, 14101, 14401, 14500, 14601, 14901, 124409, 318401, 318801, 328901, 329300 })]
		[InlineData(11, new uint[] { 16703, 124410 })]
		[InlineData(12, new uint[] { 124411 })]
		[InlineData(13, new uint[] { 16704, 124412 })]
		public async Task ABarbarianDing_GrantsExactlyTheCapturedFeats_InCaptureOrder(ushort level, uint[] captured)
		{
			var repo = new DatabaseRepository(new TestDb.ContextFactory(TestDb.ReadOnly(TestDb.GameDatabase)));

			var autotrain = await repo.GetClassAutotrainFeatsAt(ConanClass.Barbarian, level);
			var grants = LevelUpService.DingFeatGrants(Handle, ConanClass.Barbarian, level, autotrain).Select(b => CharacterActionCodec.Parse(b)).ToList();

			Assert.Equal(captured, grants.Select(g => g.ActionId));
			Assert.All(grants, g =>
			{
				Assert.Equal(Handle, g.Handle);
				Assert.Equal(CharacterActionCodec.GrantKind, g.Kind);
			});
		}

		[Theory]
		[InlineData(ConanClass.Barbarian, 2, 124401u)]
		[InlineData(ConanClass.Barbarian, 6, 124405u)]
		[InlineData(ConanClass.PriestOfMitra, 5, 198004u)]
		[InlineData(ConanClass.BearShaman, 10, 244309u)]
		[InlineData(ConanClass.Ranger, 5, 175004u)]
		public void ADing_GrantsTheNewLevelsClassFeatRank_EvenWithoutTheSchedule(ConanClass @class, ushort level, uint feat)
		{
			var grant = Assert.Single(LevelUpService.DingFeatGrants(Handle, @class, level, []));

			Assert.Equal(feat, CharacterActionCodec.Parse(grant).ActionId);
		}
	}
}
