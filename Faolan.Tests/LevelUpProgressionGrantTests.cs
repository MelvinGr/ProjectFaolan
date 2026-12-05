using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.GameServer.Progression;
using Xunit;

namespace Faolan.Tests
{
	// A ding moves the client's class-progression entry, which it reads its attributes and class health from. Retail
	// sends the new rank right after every NewLevelIIR (barbarian 1-10, priest of Mitra 1-5, bear shaman 5-10); without
	// it a ranger dinged from 1 to 5 drew 237 health from level-1 attributes while the server held 309.
	public class LevelUpProgressionGrantTests
	{
		[Theory]
		[InlineData(ConanClass.Barbarian, 2, 124401u)]
		[InlineData(ConanClass.Barbarian, 6, 124405u)]
		[InlineData(ConanClass.PriestOfMitra, 5, 198004u)]
		[InlineData(ConanClass.BearShaman, 10, 244309u)]
		[InlineData(ConanClass.Ranger, 5, 175004u)]
		public void ADing_GrantsTheNewLevelsClassFeatRank(ConanClass @class, ushort level, uint feat)
		{
			var bytes = LevelUpService.ClassProgressionGrant(0x0131B54F, @class, level);

			var grant = CharacterActionCodec.Parse(bytes!);
			Assert.Equal(0x0131B54Fu, grant.Handle);
			Assert.Equal(feat, grant.ActionId);
			Assert.Equal(CharacterActionCodec.GrantKind, grant.Kind);
		}
	}
}
