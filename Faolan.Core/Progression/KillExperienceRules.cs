using System;
using System.Collections.Generic;

namespace Faolan.Core.Progression
{
	/// <summary>
	///     What a creature kill pays into the character's ordinary experience. Pure arithmetic, measured off the wire
	///     (<c>--report kill-xp</c>): retail restates the running <c>Exp</c> total in a <c>StatIIR</c> on every grant, so
	///     each kill's amount is the delta of the push beside its death.
	/// </summary>
	/// <remarks>
	///     The amount is the killed creature's base, scaled by how far it sits from the player, then by the kill
	///     chain and the creature's tier:
	///     <c>floor(floor(floor(Base(creature) x LevelGap) x Chain) x Tier)</c>, each step truncating.
	///     Each product is a 32-bit float, which decides the ones that land on a whole number (180 x 0.90 pays 162).
	///     Over all 2,301 captured kills that are neither grey nor minions (creature levels 1-35) it reproduces 1,516 grants
	///     exactly and 234 more at exactly
	///     twice the amount. The doubling is unexplained and is not modelled: it lands at random positions in a session
	///     (no rested pool drains), with no stat push beside it. Open work tracked in #93.
	///     <para />
	///     A Fresh Kill's bonus comes on top of this, see <see cref="FreshKillRules" />.
	///     <para />
	///     A grouped kill pays less (0.55-0.8 of this) and is not modelled either: the captures that hold group
	///     join/leave events are exactly the ones whose kills miss. Open work tracked in #94; Saddur and the Ape King,
	///     and the extrapolated ranges (creature levels above 35, gaps above +5, chains above 4) in #96 and #97.
	/// </remarks>
	public static class KillExperienceRules
	{
		/// <summary>
		///     How far below the player a creature may be and still pay its scaled amount. From
		///     <c>playerLevel - 8</c> down, every kill pays <see cref="GreyKillXp" />: measured at gaps -8 to -11 across
		///     player levels 16-19. The same cutoff as <see cref="AlternateAdvancementRules.GreyLevelGap" />.
		/// </summary>
		public const uint GreyLevelGap = 8;

		/// <summary>What a grey kill pays: 1, at every grey gap captured.</summary>
		public const uint GreyKillXp = 1;

		/// <summary>
		///     The creature's base pay at levels 1-5, read off even-level kills (and the 0.95/0.90 rungs beside them).
		///     Below level 6 the base leaves the geometric curve <see cref="BaseFor" /> follows from level 6 up, so it is a
		///     table.
		/// </summary>
		/// <remarks>
		///     Level 5 is two-valued in the corpus: most level-5 creatures pay 50 (at gaps -4 to +1, four contexts), but
		///     the Tortage jungle apes and brutal pirates killed at an even level pay 62 - exactly 50 x 1.25, the same
		///     x1.25 a few other stretches of kills carry. 50 is the base; the x1.25 is unexplained.
		/// </remarks>
		private static readonly uint[] LowLevelBase = [20, 20, 30, 40, 50];

		/// <summary>
		///     The pay multiplier by <c>creatureLevel - playerLevel</c>, from -7 (the last rung above grey) to +5.
		/// </summary>
		/// <remarks>
		///     Every rung reproduces the corpus exactly under truncation, at several player levels each (-6: 36, 38, 40,
		///     42 at players 16-19; -1: 104, 110, 115, 127, 147, 154, 162). +3 is pinned
		///     by five solo amounts at players 11, 14 and 25 (225 chained, and 212, 243, 245, 420 in x1.25 stretches), and +4 by
		///     two (181 and 255, both chained). +5 is inferred: its two ordinary kills were made in a group, and 155 is the
		///     group's usual 0.80 share at 1.50. A larger gap is unobserved and pays the +5 rate.
		/// </remarks>
		private static readonly Dictionary<int, float> LevelGapFactor = new()
		{
			[-7] = 0.15f,
			[-6] = 0.30f,
			[-5] = 0.45f,
			[-4] = 0.65f,
			[-3] = 0.80f,
			[-2] = 0.90f,
			[-1] = 0.95f,
			[0] = 1.00f,
			[1] = 1.05f,
			[2] = 1.10f,
			[3] = 1.15f,
			[4] = 1.30f,
			[5] = 1.50f
		};

		/// <summary>The highest creature-above-player gap the corpus holds; a larger gap pays this one's rate.</summary>
		private const int HighestMeasuredGap = 5;

		/// <summary>
		///     The kill-chain bonus by the chain count this kill brought the chain to (the count retail announces in
		///     <c>ChainKillIIR</c>, which it sends before the experience push of the same kill). 2: x1.15, 3: x1.25,
		///     4: x1.35 - and only on a creature at or above the player's level: below it a chained kill pays the plain
		///     amount (15-19 captured chained kills at gaps -1 to -5, none bonused).
		/// </summary>
		/// <remarks>
		///     A count above 4 pays the count-4 bonus. Chains up to 20 are captured, but none on a kill that shows a bonus: they
		///     are at level 80, where no kill pays, or grouped, grey or below the player.
		/// </remarks>
		private static readonly Dictionary<uint, float> ChainBonus = new()
		{
			[2] = 1.15f,
			[3] = 1.25f,
			[4] = 1.35f
		};

		private const uint HighestMeasuredChain = 4;

		/// <summary>
		///     <c>NpcStatCore.NpcType</c> 3, the named tier, pays x1.6 of the ordinary amount: The Silverback Behemoth
		///     212, the Flesh-Eating Plant 235, Ceremonial Master 288, Tham'kur 273, Old Craggy 139, Tear-Kirahn 32 - all
		///     exact.
		/// </summary>
		private const uint NamedNpcType = 3;

		private const float NamedTierFactor = 1.6f;

		/// <summary>
		///     <c>NpcStatCore.NpcType</c> 2, the elite tier, pays x1.15 of the ordinary amount: Prota-Vogis 83, Taskmaster
		///     Olaf 155, Sakumbe 204, Hodr Frostblood 225, Arnulf Iceblade 236, Torgrim Blackfrost 276 - all exact. Two of
		///     the eight captured elite kills pay another amount, Valerius the named x1.6 among them.
		/// </summary>
		private const uint EliteNpcType = 2;

		private const float EliteTierFactor = 1.15f;

		/// <summary>
		///     <c>NpcStatCore.NpcType</c> 1, the minion tier (lesser feeders, cannibal slaves, scouts, small bat demons),
		///     pays a tenth of the PLAYER's own base whatever the creature's level: 16 to a level-16 player against
		///     creatures of 16, 17 and 18; 18 at 18 and 19; 14 at 13; 10 at 6 and 7. From five levels below the player it
		///     pays less (<see cref="MinionGapFactor" />).
		/// </summary>
		private const uint MinionNpcType = 1;

		/// <summary>
		///     What a minion far below the player pays of its tenth, by <c>creatureLevel - playerLevel</c>: 11, 13 and 14 to
		///     players of 16, 20 and 21 at -5, 8 and 9 to players of 20 and 22 at -6, and 8 to a level-35 player at -7, the
		///     one kill captured at that gap.
		/// </summary>
		private static readonly Dictionary<int, float> MinionGapFactor = new()
		{
			[-7] = 0.20f,
			[-6] = 0.45f,
			[-5] = 0.70f
		};

		/// <summary>
		///     The base curve's growth per level. The captured bases leave it between 1.050033 and 1.050056: at 1.05 even,
		///     levels 27, 28, 30, 31 and 35 come out one short.
		/// </summary>
		private const double BaseGrowth = 1.05004;

		/// <summary>
		///     The base pay of a creature of <paramref name="level" /> killed at an even level: <c>ceil(110 x 1.05004^(level - 8))</c>
		///     from level 6 up, measured at levels 6-31 and 33-35 (100 at 6, 180 at 18, 279 at 27, 323 at 30, 412 at 35),
		///     and the <see cref="LowLevelBase" /> table below that. Above 35 the curve is extrapolated.
		/// </summary>
		public static uint BaseFor(uint level)
		{
			var l = Math.Max(level, 1u);
			if (l <= LowLevelBase.Length)
				return LowLevelBase[l - 1];

			return (uint)Math.Ceiling(110.0 * Math.Pow(BaseGrowth, (int)l - 8) - 1e-9);
		}

		/// <summary>The experience one kill pays its killer.</summary>
		/// <param name="playerLevel">the killer's level.</param>
		/// <param name="creatureLevel">the killed creature's level, off the instance that died.</param>
		/// <param name="chainCount">the kill-chain count this kill brought the chain to (1 for an unchained kill).</param>
		/// <param name="npcType">the template's <c>NpcType</c>.</param>
		/// <param name="bonusPercent">the killer's <c>XpModifier</c> stat (319), a plain percentage: 50 pays x1.5.</param>
		/// <remarks>
		///     The bonus is one more truncating step after all the others, on minions too: under the +50% PvE XP buff
		///     51 captured kills pay exactly x1.5, and a level-33 player's minions 55 instead of 37.
		/// </remarks>
		public static uint KillXp(uint playerLevel, uint creatureLevel, uint chainCount, uint? npcType, int bonusPercent = 0)
		{
			var xp = UnbuffedKillXp(playerLevel, creatureLevel, chainCount, npcType);
			return bonusPercent == 0 ? xp : Truncate(xp, (100 + bonusPercent) / 100f);
		}

		private static uint UnbuffedKillXp(uint playerLevel, uint creatureLevel, uint chainCount, uint? npcType)
		{
			// Grey first: a level-7 scout pays a level-17 player 1, not the minion tenth.
			if (creatureLevel + GreyLevelGap <= playerLevel)
				return GreyKillXp;

			var gap = (int)creatureLevel - (int)playerLevel;
			if (npcType == MinionNpcType)
			{
				var tenth = BaseFor(playerLevel) / 10;
				return MinionGapFactor.TryGetValue(gap, out var share)
					? Truncate(tenth, share)
					: tenth;
			}

			var xp = Truncate(BaseFor(creatureLevel), LevelGapFactor[Math.Min(gap, HighestMeasuredGap)]);

			if (gap >= 0 && chainCount >= 2)
				xp = Truncate(xp, ChainBonus[Math.Min(chainCount, HighestMeasuredChain)]);

			if (npcType == NamedNpcType)
				xp = Truncate(xp, NamedTierFactor);
			else if (npcType == EliteNpcType)
				xp = Truncate(xp, EliteTierFactor);

			return xp;
		}

		// A 32-bit product, truncated: the captured grants whose decimal answer is a whole number follow the single
		// precision rounding, 17 more of them than a decimal truncation reproduces.
		private static uint Truncate(uint amount, float factor)
		{
			return (uint)(float)(amount * factor);
		}
	}
}
