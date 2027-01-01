namespace Faolan.GameServer.Combat
{
	/// <summary>
	///     How hard a creature hits for its level: its rank (<c>NpcStatCore.NpcType</c>) and its health against the
	///     ordinary pool of its level (<see cref="CombatResolver.NpcMaxHealthForLevel" />).
	/// </summary>
	/// <remarks>
	///     Measured with <c>--report combat-hits</c> over every creature swing at a player, each victim's armour divided
	///     back out. Rank alone does not say it: a group or raid boss and a solo one share rank 3, and the health tells
	///     them apart.
	/// </remarks>
	/// <param name="SwingPercent">Its swing over an ordinary creature's of its level.</param>
	/// <param name="SpellPercent">
	///     Its spell hit over an ordinary creature's swing of its level: the median, across spells that spread widely.
	/// </param>
	/// <param name="GapAllowance">How many levels above it a target can stand before the level gap weakens its hits.</param>
	public readonly record struct NpcMight(uint SwingPercent, uint SpellPercent, uint GapAllowance)
	{
		// A pool this many times the ordinary one of the level is a raid's, or a group's.
		private const uint RaidHealthRatio = 100;
		private const uint GroupHealthRatio = 7;

		// The two ranks the client titles below a raid, and the minion.
		private const uint MinionRank = 1;
		private const uint MiniBossRank = 2;
		private const uint BossRank = 3;

		/// <summary>A creature of no rank with the pool of its level.</summary>
		public static NpcMight Ordinary { get; } = new NpcMight(100, 37, 0);

		/// <param name="maxHealth">Its full health, in display units.</param>
		public static NpcMight Of(uint? rank, uint level, uint maxHealth)
		{
			ulong ordinary = CombatResolver.NpcMaxHealthForLevel(level);
			if (maxHealth >= ordinary * RaidHealthRatio)
				return new NpcMight(1040, 300, 12);
			if (maxHealth >= ordinary * GroupHealthRatio)
				return new NpcMight(470, 204, 12);

			return rank switch
			{
				// A minion with close to a full pool of its level is a summoned fighter, not one of a crowd.
				MinionRank when maxHealth * 10ul >= ordinary * 8 => new NpcMight(220, 27, 0),
				MinionRank => new NpcMight(27, 27, 0),
				MiniBossRank => new NpcMight(115, 37, 5),
				BossRank => new NpcMight(135, 141, 5),
				_ => Ordinary
			};
		}
	}
}
