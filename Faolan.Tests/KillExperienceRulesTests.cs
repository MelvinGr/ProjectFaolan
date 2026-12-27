using Faolan.Core.Progression;
using Xunit;

namespace Faolan.Tests
{
	// What a kill pays into ordinary experience, against the grants retail pushed. Every expectation is a captured
	// `Exp` (0x034) StatIIR delta beside its creature's death, as `--report kill-xp` pairs them; these are its rows,
	// pinned.
	public class KillExperienceRulesTests
	{
		private const uint Ordinary = 4;

		// Each rung of the level gap, at more than one player level where the corpus has it.
		[Theory]
		[InlineData(18u, 18u, 180u)] // Map Thief
		[InlineData(17u, 17u, 171u)] // Black One
		[InlineData(13u, 13u, 141u)] // Red Hand Sentry
		[InlineData(10u, 10u, 122u)] // Pict Fighter
		[InlineData(8u, 8u, 110u)] // Slave of Acheron
		[InlineData(18u, 17u, 162u)] // Thief
		[InlineData(13u, 12u, 127u)] // Red Hand Garrison
		[InlineData(9u, 8u, 104u)] // Mercenary of Acheron
		[InlineData(18u, 16u, 146u)] // Red Hand Guard
		[InlineData(13u, 11u, 115u)] // Prison Guard
		[InlineData(18u, 15u, 124u)] // Prison Guard
		[InlineData(13u, 10u, 97u)] // Prison Guard
		[InlineData(15u, 11u, 83u)] // Wedge Snake
		[InlineData(19u, 15u, 100u)] // Pict Stormstriker
		[InlineData(10u, 6u, 65u)] // Panther
		[InlineData(18u, 13u, 63u)] // Red Hand Sentry
		[InlineData(16u, 11u, 57u)] // Warrior Cadaver
		[InlineData(16u, 10u, 36u)] // Jungle Tiger
		[InlineData(19u, 13u, 42u)] // Pict Fighter
		[InlineData(16u, 9u, 17u)] // Young Pict Panther
		[InlineData(19u, 12u, 20u)] // Bat Pict Hunter
		[InlineData(13u, 14u, 155u)] // Red Hand Garrison
		[InlineData(16u, 17u, 179u)] // Thrall Warrior
		[InlineData(16u, 18u, 198u)] // Panther Pict Mauler (396 doubled)
		public void AnUnchainedKill_PaysWhatRetailPushed(uint player, uint creature, uint expected)
		{
			Assert.Equal(expected, KillExperienceRules.KillXp(player, creature, 1, Ordinary));
		}

		// Creatures above level 19. At 27, 28, 30, 31 and 35 a growth of 1.05 even would pay one less.
		[Theory]
		[InlineData(27u, 27u, 279u)]
		[InlineData(28u, 28u, 293u)]
		[InlineData(30u, 30u, 323u)]
		[InlineData(31u, 31u, 339u)]
		[InlineData(35u, 35u, 412u)]
		public void AHighLevelKill_FollowsTheSameCurve(uint player, uint creature, uint expected)
		{
			Assert.Equal(expected, KillExperienceRules.KillXp(player, creature, 1, Ordinary));
		}

		// Creatures three and four levels above the player, each the second kill of its chain.
		[Theory]
		[InlineData(14u, 17u, 225u)] // Thief
		[InlineData(6u, 10u, 181u)] // Flesheater
		[InlineData(13u, 17u, 255u)] // Red Hand Protector
		public void AKillFarAboveThePlayer_PaysItsOwnRung(uint player, uint creature, uint expected)
		{
			Assert.Equal(expected, KillExperienceRules.KillXp(player, creature, 2, Ordinary));
		}

		// NpcType 2, the elite tier, pays x1.15.
		[Theory]
		[InlineData(21u, 16u, 83u)] // Prota-Vogis
		[InlineData(22u, 20u, 204u)] // Sakumbe
		[InlineData(24u, 22u, 225u)] // Hodr Frostblood
		[InlineData(25u, 21u, 155u)] // Taskmaster Olaf
		[InlineData(25u, 23u, 236u)] // Arnulf Iceblade
		[InlineData(26u, 25u, 276u)] // Torgrim Blackfrost
		public void AnEliteKill_PaysOnePointOneFiveTimes(uint player, uint creature, uint expected)
		{
			Assert.Equal(expected, KillExperienceRules.KillXp(player, creature, 1, 2));
		}

		// A minion five or more levels below the player pays only a share of the tenth.
		[Theory]
		[InlineData(22u, 18u, 21u)] // four below: still the whole tenth
		[InlineData(16u, 11u, 11u)]
		[InlineData(20u, 15u, 13u)]
		[InlineData(21u, 16u, 14u)]
		[InlineData(20u, 14u, 8u)]
		[InlineData(22u, 16u, 9u)]
		[InlineData(35u, 28u, 8u)]
		public void AMinionFarBelowThePlayer_PaysAShareOfTheTenth(uint player, uint creature, uint expected)
		{
			Assert.Equal(expected, KillExperienceRules.KillXp(player, creature, 1, 1));
		}

		// Below level 6 the base is a table, read off the Tortage levelling captures.
		[Theory]
		[InlineData(1u, 1u, 20u)] // Scavenger Tuut
		[InlineData(2u, 1u, 19u)]
		[InlineData(3u, 1u, 18u)]
		[InlineData(3u, 3u, 30u)]
		[InlineData(4u, 3u, 28u)]
		[InlineData(5u, 4u, 38u)]
		[InlineData(4u, 5u, 52u)] // Jungle Ape
		[InlineData(6u, 5u, 47u)] // Slave of Acheron
		[InlineData(8u, 5u, 40u)]
		public void ALowLevelKill_PaysTheTabledBase(uint player, uint creature, uint expected)
		{
			Assert.Equal(expected, KillExperienceRules.KillXp(player, creature, 1, Ordinary));
		}

		// From eight levels below the player, every kill pays 1.
		[Theory]
		[InlineData(16u, 8u)]
		[InlineData(17u, 7u)]
		[InlineData(19u, 10u)]
		[InlineData(52u, 20u)]
		public void AGreyKill_PaysOne(uint player, uint creature)
		{
			Assert.Equal(1u, KillExperienceRules.KillXp(player, creature, 1, Ordinary));
		}

		// The chain bonus is this kill's own count, and only on a creature at or above the player's level.
		[Theory]
		[InlineData(17u, 17u, 2u, 196u)] // Black One, alternating with 171 in one session
		[InlineData(13u, 13u, 2u, 162u)] // Red Hand Sentry
		[InlineData(16u, 17u, 2u, 205u)] // Panther Pict Mauler
		[InlineData(13u, 14u, 3u, 193u)] // Red Hand Garrison
		[InlineData(16u, 17u, 3u, 223u)] // Panther Pict Mauler (446 doubled)
		[InlineData(12u, 12u, 3u, 167u)] // Red Hand Garrison
		[InlineData(2u, 2u, 4u, 27u)] // a level-2 ranger's fourth chained kill
		[InlineData(17u, 16u, 2u, 154u)] // below the player: no bonus
		[InlineData(15u, 11u, 2u, 83u)] // Wedge Snake: no bonus
		public void AChainedKill_PaysTheChainBonusOnlyAtOrAboveThePlayer(uint player, uint creature, uint chain, uint expected)
		{
			Assert.Equal(expected, KillExperienceRules.KillXp(player, creature, chain, Ordinary));
		}

		// NpcType 3, the named tier, pays x1.6.
		[Theory]
		[InlineData(16u, 14u, 212u)] // The Silverback Behemoth
		[InlineData(16u, 15u, 235u)] // Flesh-Eating Plant
		[InlineData(18u, 18u, 288u)] // Ceremonial Master
		[InlineData(19u, 18u, 273u)] // Tham'kur
		[InlineData(16u, 12u, 139u)] // Old Craggy
		[InlineData(19u, 12u, 32u)] // Tear-Kirahn
		public void ANamedKill_PaysOnePointSixTimes(uint player, uint creature, uint expected)
		{
			Assert.Equal(expected, KillExperienceRules.KillXp(player, creature, 1, 3));
		}

		// Kills made under the +50% PvE XP buff: the bonus is one more truncating step after gap, chain and tier.
		[Theory]
		[InlineData(31u, 31u, 1u, 4u, 508u)]
		[InlineData(31u, 31u, 1u, 3u, 813u)] // named
		[InlineData(31u, 31u, 2u, 4u, 583u)]
		[InlineData(31u, 31u, 3u, 4u, 634u)]
		[InlineData(33u, 35u, 1u, 4u, 679u)]
		[InlineData(33u, 35u, 2u, 4u, 780u)]
		[InlineData(33u, 35u, 3u, 4u, 849u)]
		[InlineData(33u, 35u, 1u, 1u, 55u)] // minion
		public void AnXpBuff_ScalesTheFinishedAmount(uint player, uint creature, uint chain, uint npcType, uint expected)
		{
			Assert.Equal(expected, KillExperienceRules.KillXp(player, creature, chain, npcType, 50));
		}

		// NpcType 1, the minion tier, pays a tenth of the player's own base whatever the creature's level.
		[Theory]
		[InlineData(16u, 16u, 16u)] // Lesser Feeder
		[InlineData(16u, 18u, 16u)] // Panther Pict Scout
		[InlineData(18u, 17u, 18u)] // Cannibal Slave of Acheron
		[InlineData(19u, 16u, 18u)] // Small Bat Demon
		[InlineData(13u, 17u, 14u)] // Cannibal Slave of Acheron
		[InlineData(7u, 11u, 10u)] // Lesser Feeder
		public void AMinionKill_PaysATenthOfThePlayersBase(uint player, uint creature, uint expected)
		{
			Assert.Equal(expected, KillExperienceRules.KillXp(player, creature, 1, 1));
		}
	}
}
