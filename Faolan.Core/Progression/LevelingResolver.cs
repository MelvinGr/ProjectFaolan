namespace Faolan.Core.Progression
{
	/// <summary>
	///     Per-level experience curve, anchored on real retail values harvested from the captures.
	/// </summary>
	/// <remarks>
	///     Experience is cumulative on the wire, not within-level. The three XP stats retail sends are a running total
	///     and its two boundaries:
	///     <list type="bullet">
	///         <item><c>Exp</c> (0x034) - the character's running total</item>
	///         <item><c>ExpCurrentLevelBase</c> (0x039) - the running total at which the current level began</item>
	///         <item><c>MaxExp</c> (0x15E) - the running total at which the next level begins</item>
	///     </list>
	///     so the client's XP bar fills <c>(Exp - Base) / (MaxExp - Base)</c> and the cost of a level is the
	///     difference <c>MaxExp - Base</c>. Every captured snapshot agrees, and two adjacent captures prove it
	///     outright: a level-23 character carries base=230240 max=263640, and a level-24 one carries base=263640, the
	///     same number. The level-up event says it a third time: <c>NewLevelIIR</c>'s six "deltas" are
	///     <c>[Exp, Base, MaxExp, 1, 8, 0]</c> (the L2 ding is [100|120|168, 100, 340, 1, 8, 0] across seven captures -
	///     the first varies per player, the next two never do). The anchors below are therefore stored cumulative, as
	///     measured, and the per-level cost is derived.
	///     <para />
	///     The curve is a hand-tuned server table. The client does not hold it: the 25 named <c>CoreTables</c> data
	///     tables contain no XP table, <c>GAMETWEAKS</c> (RDB 1000516) has no level-threshold entry, and the exe's
	///     only XP strings are the three UI value names it fills from these very stats. Captures are the only source,
	///     and levels between two anchors are linearly interpolated on the cumulative curve (monotone, so the derived
	///     per-level costs stay non-decreasing); the anchored levels are exact retail.
	/// </remarks>
	public static class LevelingResolver
	{
		/// <summary>The game's level cap.</summary>
		public const uint MaxLevel = 80;

		/// <summary>
		///     Level to the cumulative experience at which that level begins, read off retail: a <c>NewLevelIIR</c> ding
		///     (deltas[1] is the new level's base, deltas[2] the next level's) or a login snapshot (base plus MaxExp),
		///     so one sighting pins two levels. Every sighting of a level across the captures agrees on one value. Level
		///     81 is only ever a bar boundary, never reachable.
		///     <para />
		///     No capture shows 37-51, 54-56, 59-67, 71, 74-76 or 79; those are interpolated.
		/// </summary>
		private static readonly (uint Level, uint Cumulative)[] Anchors =
		[
			(1, 0), (2, 100), (3, 340), (4, 740), (5, 1440), (6, 3940),
			(7, 6840), (8, 10240), (9, 14140), (10, 18640), (11, 24140), (12, 30740),
			(13, 38740), (14, 48440), (15, 58940), (16, 70240), (17, 83640), (18, 99840),
			(19, 119440), (20, 143440), (21, 170340), (22, 199240), (23, 230240), (24, 263640),
			(25, 298040), (26, 334840), (27, 374440), (28, 416840), (29, 460540), (30, 507440),
			(31, 555840), (32, 605840), (33, 659140), (34, 716240), (35, 777340), (36, 842440),
			(52, 3366340), (53, 3655040), (57, 4980640), (58, 5369840), (68, 11730040), (69, 12764140),
			(70, 13904140), (72, 16547240), (73, 18075140), (77, 26045540), (78, 28631240), (80, 34771240),
			(81, 47907140)
		];

		/// <summary>
		///     Spends accumulated <paramref name="experience" /> against the curve from <paramref name="level" />:
		///     returns how many levels were gained and the leftover within-level experience. Stops at
		///     <see cref="MaxLevel" />, where the leftover is zeroed rather than carried.
		/// </summary>
		/// <param name="experience">
		///     Within-level progress, which is how the character row stores it; the cumulative form is reconstructed
		///     for the wire as <c>CumulativeXpForLevel(level) + progress</c>.
		/// </param>
		public static (uint LevelsGained, uint RemainingXp) Apply(uint level, uint experience)
		{
			uint gained = 0;
			while (level + gained < MaxLevel)
			{
				var need = XpForNextLevel(level + gained);
				if (experience < need)
					break;

				experience -= need;
				gained++;
			}

			if (level + gained >= MaxLevel)
				experience = 0; // capped: the bar sits empty at max level

			return (gained, experience);
		}

		/// <summary>
		///     The cumulative experience at which <paramref name="level" /> begins - retail's
		///     <c>ExpCurrentLevelBase</c> for a character of that level, and its <c>MaxExp</c> when asked for
		///     level + 1. Exact at a captured anchor, linearly interpolated between the surrounding two otherwise.
		///     Level 1 is 0.
		/// </summary>
		public static uint CumulativeXpForLevel(uint level)
		{
			var l = level == 0
				? 1u
				: level;

			if (l >= Anchors[^1].Level)
				return Anchors[^1].Cumulative;

			for (var i = 0; i < Anchors.Length; i++)
			{
				if (Anchors[i].Level == l)
					return Anchors[i].Cumulative;

				if (Anchors[i].Level > l)
				{
					var (la, ca) = Anchors[i - 1];
					var (lb, cb) = Anchors[i];
					return ca + (uint)((ulong)(cb - ca) * (l - la) / (lb - la));
				}
			}

			return Anchors[^1].Cumulative;
		}

		/// <summary>
		///     Experience required to advance from <paramref name="level" /> to level + 1 - the difference between two
		///     cumulative thresholds, which is what retail's own bar measures
		///     (<c>MaxExp - ExpCurrentLevelBase</c>). Exact wherever both ends are anchored.
		/// </summary>
		public static uint XpForNextLevel(uint level)
		{
			var l = level == 0
				? 1u
				: level;

			return CumulativeXpForLevel(l + 1) - CumulativeXpForLevel(l);
		}
	}
}
