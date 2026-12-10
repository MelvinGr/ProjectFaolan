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
	///     Over the solo levelling captures (player levels 1-19, 435 kills) it reproduces 332 grants exactly and 49
	///     more at exactly twice the amount. The doubling is unexplained and is not modelled: it lands on about one kill
	///     in twelve, at random positions in a session (no rested pool drains), with no stat push beside it. Open work
	///     tracked in #93.
	///     <para />
	///     A grouped kill pays less (0.55-0.8 of this) and is not modelled either: the captures that hold group
	///     join/leave events are exactly the ones whose kills miss. Open work tracked in #94; the x1.25 stretches,
	///     the NpcType 2 elites and the extrapolated ranges (levels above 19, gaps above +2, chains above 4) in #95,
	///     #96 and #97.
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
		///     The pay multiplier by <c>creatureLevel - playerLevel</c>, from -7 (the last rung above grey) to +2.
		/// </summary>
		/// <remarks>
		///     Every rung reproduces the corpus exactly under truncation, at several player levels each (-6: 36, 38, 40,
		///     42 at players 16-19; -1: 104, 110, 115, 127, 147, 154, 162). A gap above +2 is unobserved, so it pays the
		///     +2 rate rather than an invented one.
		/// </remarks>
		private static readonly Dictionary<int, double> LevelGapFactor = new()
		{
			[-7] = 0.15,
			[-6] = 0.30,
			[-5] = 0.45,
			[-4] = 0.65,
			[-3] = 0.80,
			[-2] = 0.90,
			[-1] = 0.95,
			[0] = 1.00,
			[1] = 1.05,
			[2] = 1.10
		};

		/// <summary>The highest creature-above-player gap the corpus holds; a larger gap pays this one's rate.</summary>
		private const int HighestMeasuredGap = 2;

		/// <summary>
		///     The kill-chain bonus by the chain count this kill brought the chain to (the count retail announces in
		///     <c>ChainKillIIR</c>, which it sends before the experience push of the same kill). 2: x1.15, 3: x1.25,
		///     4: x1.35 - and only on a creature at or above the player's level: below it a chained kill pays the plain
		///     amount (15-19 captured chained kills at gaps -1 to -5, none bonused).
		/// </summary>
		/// <remarks>A count above 4 is unobserved on a solo kill, so it pays the count-4 bonus.</remarks>
		private static readonly Dictionary<uint, double> ChainBonus = new()
		{
			[2] = 1.15,
			[3] = 1.25,
			[4] = 1.35
		};

		private const uint HighestMeasuredChain = 4;

		/// <summary>
		///     <c>NpcStatCore.NpcType</c> 3, the named tier, pays x1.6 of the ordinary amount: The Silverback Behemoth
		///     212, the Flesh-Eating Plant 235, Ceremonial Master 288, Tham'kur 273, Old Craggy 139, Tear-Kirahn 32 - all
		///     exact.
		/// </summary>
		private const uint NamedNpcType = 3;

		private const double NamedTierFactor = 1.6;

		/// <summary>
		///     <c>NpcStatCore.NpcType</c> 1, the minion tier (lesser feeders, cannibal slaves, scouts, small bat demons),
		///     pays a tenth of the PLAYER's own base whatever the creature's level: 16 to a level-16 player against
		///     creatures of 16, 17 and 18; 18 at 18 and 19; 14 at 13; 10 at 6 and 7.
		/// </summary>
		private const uint MinionNpcType = 1;

		/// <summary>
		///     The base pay of a creature of <paramref name="level" /> killed at an even level: <c>ceil(110 x 1.05^(level - 8))</c>
		///     from level 6 up, exact at every captured level 6-19 (100, 105, 110, 116, 122, 128, 134, 141, 148, 155,
		///     163, 171, 180, 189), and the <see cref="LowLevelBase" /> table below that. Above 19 the curve is
		///     extrapolated: no capture holds a kill there.
		/// </summary>
		public static uint BaseFor(uint level)
		{
			var l = Math.Max(level, 1u);
			if (l <= LowLevelBase.Length)
				return LowLevelBase[l - 1];

			return (uint)Math.Ceiling(110.0 * Math.Pow(1.05, (int)l - 8) - 1e-9);
		}

		/// <summary>The experience one kill pays its killer.</summary>
		/// <param name="playerLevel">the killer's level.</param>
		/// <param name="creatureLevel">the killed creature's level, off the instance that died.</param>
		/// <param name="chainCount">the kill-chain count this kill brought the chain to (1 for an unchained kill).</param>
		/// <param name="npcType">the template's <c>NpcType</c>.</param>
		public static uint KillXp(uint playerLevel, uint creatureLevel, uint chainCount, uint? npcType)
		{
			// Grey first: a level-7 scout pays a level-17 player 1, not the minion tenth.
			if (creatureLevel + GreyLevelGap <= playerLevel)
				return GreyKillXp;

			if (npcType == MinionNpcType)
				return BaseFor(playerLevel) / 10;

			var gap = (int)creatureLevel - (int)playerLevel;
			var xp = Truncate(BaseFor(creatureLevel) * LevelGapFactor[Math.Min(gap, HighestMeasuredGap)]);

			if (gap >= 0 && chainCount >= 2)
				xp = Truncate(xp * ChainBonus[Math.Min(chainCount, HighestMeasuredChain)]);

			if (npcType == NamedNpcType)
				xp = Truncate(xp * NamedTierFactor);

			return xp;
		}

		// The products are exact decimals (171 x 1.15 = 196.65) that binary floating point can land a hair under an
		// integer (180 x 0.90 = 161.99999...), so the epsilon keeps truncation on the decimal answer.
		private static uint Truncate(double value)
		{
			return (uint)Math.Floor(value + 1e-6);
		}
	}
}
