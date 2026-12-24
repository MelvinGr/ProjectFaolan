using System;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     When each world boss is summoned: its month's window, from the first Wednesday of the month (the third in
	///     December) for <see cref="WindowDays" /> days.
	/// </summary>
	/// <param name="WindowDays">How many days a window stays open.</param>
	/// <param name="StartHourUtc">The hour, UTC, a window opens on its Wednesday.</param>
	/// <remarks>
	///     The weekly window and its Wednesday start are the community's record of retail (the Funcom forum guide "World
	///     Bosses: collated data 2.0"); the captures of the August boss, from inside its week, cannot tell a week from the
	///     month, so the length is a setting. Retail's start hour is unknown. While a window is open each copy of the boss's
	///     map summons it, and once its boss has left the world the next summoning comes <see cref="RespawnSeconds" /> plus
	///     up to <see cref="RespawnRandomSeconds" /> later: the client's tweak table (RDB 1000516) ships
	///     `WorldBoss_SpawnTimer` 1800 and `WorldBoss_SpawnTimerRandom` 1800.
	/// </remarks>
	public sealed record WorldBossCalendar(int WindowDays, int StartHourUtc)
	{
		/// <summary>The fixed part of the wait for the next summoning: `WorldBoss_SpawnTimer`.</summary>
		public const double RespawnSeconds = 1800;

		/// <summary>The random part of the wait for the next summoning: `WorldBoss_SpawnTimerRandom`.</summary>
		public const double RespawnRandomSeconds = 1800;

		/// <summary>The wait before the next summoning, for <paramref name="unit" /> drawn from [0, 1).</summary>
		public static double RespawnWait(double unit)
		{
			return RespawnSeconds + unit * RespawnRandomSeconds;
		}

		/// <summary>The month's window: from its first Wednesday (third in December) at the start hour, for the window's days.</summary>
		public (DateTime Start, DateTime End) Window(int year, int month)
		{
			var first = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Utc);
			var wednesday = first.AddDays(((int)DayOfWeek.Wednesday - (int)first.DayOfWeek + 7) % 7);
			if (month == 12)
				wednesday = wednesday.AddDays(14);
			var start = wednesday.AddHours(StartHourUtc);
			return (start, start.AddDays(WindowDays));
		}

		/// <summary>The event's window open at <paramref name="utc" />, or null.</summary>
		public (DateTime Start, DateTime End)? OpenWindow(WorldBossEvent worldBoss, DateTime utc)
		{
			// A long window can run on past the year's end, so last year's is checked too.
			foreach (var year in new[] { utc.Year, utc.Year - 1 })
			{
				var window = Window(year, worldBoss.Month);
				if (window.Start <= utc && utc < window.End)
					return window;
			}

			return null;
		}

		/// <summary>The event's next window to open after <paramref name="utc" />.</summary>
		public (DateTime Start, DateTime End) NextWindow(WorldBossEvent worldBoss, DateTime utc)
		{
			var window = Window(utc.Year, worldBoss.Month);
			return window.Start > utc ? window : Window(utc.Year + 1, worldBoss.Month);
		}
	}
}
