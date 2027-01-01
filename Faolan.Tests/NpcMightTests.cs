using Faolan.GameServer.Combat;
using Xunit;

namespace Faolan.Tests
{
	// How hard a creature hits for its level, by rank and health. Each band is retail's median swing at a player over an
	// ordinary creature's of the same level, the victim's armour divided back out (`--report combat-hits`).
	public class NpcMightTests
	{
		private static double Strength(uint? rank, uint level, double healthRatio)
		{
			var might = NpcMight.Of(rank, level, (uint)(CombatResolver.NpcMaxHealthForLevel(level) * healthRatio));
			return CombatResolver.NpcAttackDamageWire(level, level, might) / (double)CombatResolver.NpcAttackDamageWire(level, level);
		}

		[Theory]
		[InlineData(4u, 1.0, 0.9, 1.1)]
		[InlineData(1u, 0.5, 0.2, 0.35)] // one of a crowd
		[InlineData(1u, 1.0, 1.9, 2.5)] // a minion with a whole pool
		[InlineData(2u, 2.0, 1.05, 1.3)]
		[InlineData(3u, 2.0, 1.2, 1.5)]
		[InlineData(3u, 20.0, 4.0, 5.5)] // a group's boss
		[InlineData(3u, 300.0, 9.0, 12.0)] // a raid's
		public void RankAndHealth_SayHowHardItHits(uint rank, double healthRatio, double low, double high)
		{
			Assert.InRange(Strength(rank, 80, healthRatio), low, high);
			Assert.InRange(Strength(rank, 20, healthRatio), low, high);
		}

		[Fact]
		public void ACreatureWithNoRank_IsOrdinary()
		{
			Assert.Equal(NpcMight.Ordinary, NpcMight.Of(null, 10, 318));
			Assert.Equal(CombatResolver.ResolveNpcAttackDamage(10, 10), CombatResolver.ResolveNpcAttackDamage(10, 10, NpcMight.Ordinary));
		}

		// The level gap weakens an ordinary creature from one level up; a boss holds its strength further.
		[Theory]
		[InlineData(4u, 1.0, 5u, 43u)]
		[InlineData(3u, 2.0, 5u, 100u)]
		[InlineData(3u, 2.0, 12u, 6u)]
		[InlineData(3u, 20.0, 12u, 100u)]
		[InlineData(3u, 20.0, 30u, 6u)]
		public void ABoss_FeelsTheLevelGapLater(uint rank, double healthRatio, uint gap, uint percent)
		{
			var might = NpcMight.Of(rank, 40, (uint)(CombatResolver.NpcMaxHealthForLevel(40) * healthRatio));
			Assert.Equal(percent, CombatResolver.LevelGapPercent(40, 40 + gap, might.GapAllowance));
		}

		// Seven kinds of necromancer pet land 0.31 to 0.34 of an ordinary creature's swing at levels 15 to 80.
		[Theory]
		[InlineData(20u)]
		[InlineData(50u)]
		[InlineData(80u)]
		public void APet_HitsForAThirdOfACreature(uint level)
		{
			Assert.InRange(CombatResolver.ResolvePetAttackDamage(level, level) / (double)CombatResolver.ResolveNpcAttackDamage(level, level), 0.30, 0.36);
		}

		// The spell of an ordinary creature lands for less than its swing, a named one's for more.
		[Fact]
		public void ASpell_HasItsOwnStrength()
		{
			var swing = CombatResolver.ResolveNpcAttackDamage(80, 80);
			Assert.InRange(CombatResolver.ResolveNpcSpellDamage(80, 80) / (double)swing, 0.3, 0.45);
			Assert.True(CombatResolver.ResolveNpcSpellDamage(80, 80, NpcMight.Of(3, 80, 4336 * 2)) > swing);
		}
	}
}
