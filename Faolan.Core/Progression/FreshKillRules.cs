using System;

namespace Faolan.Core.Progression
{
	/// <summary>
	///     Fresh Kills: the daily pool of bonus-experience kills the client draws at the end of the XP bar
	///     (<c>PowerSessionRemaining</c>, stat 0x06A). Pure arithmetic, measured over the whole capture corpus.
	/// </summary>
	/// <remarks>
	///     Retail spends one on every solo kill that qualifies and pushes the new count just ahead of that kill's
	///     experience. Of the captured kills that did not qualify none spent one: 146 below level 5, 34 minions and
	///     1,297 creatures below the player's level, all with a pool to spend.
	///     <para />
	///     The bonus is on ordinary experience alone. At the level cap the pool still drains, but the alternate
	///     advancement pay is the same with a Fresh Kill, without one and on an empty pool (Hell Walker Bloodletter
	///     168, Bribed Guard 513, Hell Walker Scourge 672).
	/// </remarks>
	public static class FreshKillRules
	{
		/// <summary>What the pool holds after a refill, and on a new character.</summary>
		public const uint DailyPool = 20;

		/// <summary>The lowest level that spends Fresh Kills. Kills at levels 1-4 leave the pool at 20.</summary>
		public const uint MinimumLevel = 5;

		/// <summary><c>NpcStatCore.NpcType</c> 1, the minion tier, which the client's tooltip excludes by name.</summary>
		private const uint MinionNpcType = 1;

		/// <summary>Whether a kill spends a Fresh Kill, given that one is left.</summary>
		public static bool Qualifies(uint playerLevel, uint creatureLevel, uint? npcType)
		{
			return playerLevel >= MinimumLevel && creatureLevel >= playerLevel && npcType != MinionNpcType;
		}

		/// <summary>A kill's experience with the Fresh Kill bonus: a quarter more, truncated.</summary>
		public static uint WithBonus(uint xp)
		{
			return xp + xp / 4;
		}

		/// <summary>
		///     The count a stored pool stands at now: full once its refill instant has passed, or when none was ever
		///     stamped (a pool nothing has been spent from here).
		/// </summary>
		/// <param name="stored">the stored <c>PowerSessionRemaining</c>.</param>
		/// <param name="nextReset">the stored <c>NextPowersessionReset</c>, in unix seconds; 0 when there is none.</param>
		/// <param name="now">the current time.</param>
		public static uint Remaining(uint stored, uint nextReset, DateTimeOffset now)
		{
			return now.ToUnixTimeSeconds() >= nextReset ? DailyPool : stored;
		}

		/// <summary>
		///     The next refill, midnight UTC: the captures that play across it get the full pool pushed at 00:00:16 to
		///     00:00:20.
		/// </summary>
		public static DateTimeOffset NextReset(DateTimeOffset now)
		{
			return new DateTimeOffset(now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero);
		}
	}
}
