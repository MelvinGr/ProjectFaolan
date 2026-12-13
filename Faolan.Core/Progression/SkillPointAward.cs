namespace Faolan.Core.Progression
{
	/// <summary>
	///     How a character earns skill points (<see cref="Enums.CharacterStatId.SkillPoints" />, stat <c>0x0F3</c>): 2 at
	///     every tenth of a level's experience and 20 at the ding, so 38 a level.
	/// </summary>
	/// <remarks>
	///     <para>
	///         The pool a snapshot carries is <see cref="Earned" /> less what the character has spent: a pure function of
	///         level and progress through it. A level-1 ranger reads 4, 6, 6, 8 and 10 at 24, 36, 37, 49 and 50 of the 100
	///         experience level 1 takes, and a necromancer that never spends reads 158, 162 and 170 at 30%, 50% and 91% of
	///         level 5, 190 at the ding to 6 and 232 at 21% of level 7. Two characters of different classes both carry 38
	///         on reaching level 2, and a level-52 character 1940 (38 x 51 + 2). <c>--report skill-point-awards</c> scores
	///         the function against every captured snapshot.
	///     </para>
	///     <para>
	///         The ding restates the pool in a <c>StatIIR</c> within a few frames of each <c>NewLevelIIR</c>, at exactly
	///         <see cref="PerLevel" /> over the last pool restated before it, on all 78 captured dings with a pool on both
	///         sides (levels 2-27, eleven classes). The progress points are never restated on their own: a snapshot (a login
	///         or a zone change) is the first record to carry them.
	///     </para>
	/// </remarks>
	public static class SkillPointAward
	{
		/// <summary>What the ding itself adds: the increment of the pool restated after each <c>NewLevelIIR</c>.</summary>
		public const uint PerLevel = 20;

		/// <summary>What each tenth of a level's experience adds, short of the ding.</summary>
		public const uint PerProgressStep = 2;

		/// <summary>The steps a level is cut into; the last one is the ding.</summary>
		public const uint StepsPerLevel = 10;

		/// <summary>Everything one whole level earns: its nine progress steps and the ding that ends it.</summary>
		public const uint PerWholeLevel = (StepsPerLevel - 1) * PerProgressStep + PerLevel;

		/// <summary>
		///     The points a character at <paramref name="level" />, <paramref name="progress" /> experience into a level that
		///     takes <paramref name="levelSpan" />, has earned in all: what its pool holds if it never spent.
		/// </summary>
		public static uint Earned(uint level, uint progress, uint levelSpan)
		{
			return (level <= 1 ? 0 : (level - 1) * PerWholeLevel) + ProgressSteps(progress, levelSpan) * PerProgressStep;
		}

		/// <summary>
		///     The progress steps <paramref name="progress" /> of <paramref name="levelSpan" /> has reached, at most nine (the
		///     tenth is the ding).
		/// </summary>
		public static uint ProgressSteps(uint progress, uint levelSpan)
		{
			if (levelSpan == 0)
				return 0;

			var steps = (uint)((ulong)progress * StepsPerLevel / levelSpan);
			return steps < StepsPerLevel ? steps : StepsPerLevel - 1;
		}
	}
}
