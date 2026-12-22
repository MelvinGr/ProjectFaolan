using System;
using System.Linq;
using Faolan.Core.Cli;
using Faolan.GameServer.Gm;
using Faolan.GameServer.World;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     The world bosses' calendar: each month's window from its first Wednesday (the third in December), and a run that
	///     summons in its window, keeps its boss until it is killed and summons again 30-60 minutes after.
	/// </summary>
	public sealed class WorldBossCalendarTests
	{
		private static readonly WorldBossCalendar Week = new(7, 0);

		private static DateTime Utc(int year, int month, int day, int hour = 0)
		{
			return new DateTime(year, month, day, hour, 0, 0, DateTimeKind.Utc);
		}

		[Theory]
		[InlineData(2027, 1, 6)]
		[InlineData(2027, 2, 3)]
		[InlineData(2027, 3, 3)]
		[InlineData(2027, 4, 7)]
		[InlineData(2027, 9, 1)] // the 1st is itself a Wednesday
		[InlineData(2026, 8, 5)]
		[InlineData(2026, 12, 16)] // December: the third Wednesday
		[InlineData(2027, 12, 15)]
		public void AWindow_OpensOnItsWednesday_ForAWeek(int year, int month, int day)
		{
			var (start, end) = Week.Window(year, month);

			Assert.Equal(Utc(year, month, day), start);
			Assert.Equal(DayOfWeek.Wednesday, start.DayOfWeek);
			Assert.Equal(start.AddDays(7), end);
		}

		[Fact]
		public void TheStartHour_And_TheLength_AreSettings()
		{
			var (start, end) = new WorldBossCalendar(30, 18).Window(2027, 1);

			Assert.Equal(Utc(2027, 1, 6, 18), start);
			Assert.Equal(Utc(2027, 2, 5, 18), end);
		}

		[Fact]
		public void TheBlackDragon_IsOpenInItsDecemberWeek_AndNotOutsideIt()
		{
			var dragon = WorldBossEvents.BlackDragon;

			Assert.Null(Week.OpenWindow(dragon, Utc(2026, 12, 15, 23)));
			Assert.Equal((Utc(2026, 12, 16), Utc(2026, 12, 23)), Week.OpenWindow(dragon, Utc(2026, 12, 20)));
			Assert.Null(Week.OpenWindow(dragon, Utc(2026, 12, 23)));
			Assert.Equal(Utc(2027, 12, 15), Week.NextWindow(dragon, Utc(2026, 12, 20)).Start);
		}

		[Fact]
		public void AWindowRunningPastNewYear_IsStillOpenInJanuary()
		{
			var month = new WorldBossCalendar(31, 0);

			Assert.NotNull(month.OpenWindow(WorldBossEvents.BlackDragon, Utc(2027, 1, 10)));
		}

		[Fact]
		public void EveryEvent_HasAMonth()
		{
			Assert.All(WorldBossEvents.All, e => Assert.InRange(e.Month, 1, 12));
		}

		[Fact]
		public void InItsWindow_ARunSummons_KeepsItsBoss_ThenSummonsAgainAfterTheRespawnWait()
		{
			var now = Utc(2026, 12, 16, 1);
			var run = new WorldBossRun(WorldBossEvents.BlackDragon, Week, () => 0.5);

			// A run that finds its window open waits a random part of the hour: half of 3600 s here.
			run.Advance(1, bossGone: true, now);
			Assert.Equal(1800, run.SecondsToSummoning);
			Assert.Equal(new WorldBossStep.SpawnHeralds(), Summon(run, ref now));

			// The boss stays as long as it lives, a whole day here.
			for (var i = 0; i < 24; i++)
			{
				now = now.AddHours(1);
				run.Advance(3600, bossGone: false, now);
				Assert.True(run.UnderWay);
				// Only the defender pulse while it is up.
				Assert.Equal([new WorldBossStep.DefenderPulse()], run.Steps);
				run.Steps.Clear();
			}

			// Killed and faded: the next summoning comes 1800 s plus half of 1800 s later.
			run.Advance(0.1, bossGone: true, now);
			Assert.Equal([new WorldBossStep.Slain()], run.Steps);
			run.Steps.Clear();
			Assert.False(run.UnderWay);
			Assert.Equal(2700, run.SecondsToSummoning);
			Assert.Equal(new WorldBossStep.SpawnHeralds(), Summon(run, ref now));
		}

		[Fact]
		public void OutsideItsWindow_ARunStaysIdle()
		{
			var run = new WorldBossRun(WorldBossEvents.BlackDragon, Week, () => 0);

			run.Advance(100_000, bossGone: true, Utc(2026, 11, 20));
			Assert.Null(run.SecondsToSummoning);
			Assert.Empty(run.Steps);
		}

		[Fact]
		public void AWaitStillRunningWhenTheWindowCloses_IsDropped()
		{
			var run = new WorldBossRun(WorldBossEvents.BlackDragon, Week, () => 0.99);

			run.Advance(1, bossGone: true, Utc(2026, 12, 22, 23));
			Assert.NotNull(run.SecondsToSummoning);
			run.Advance(1, bossGone: true, Utc(2026, 12, 23));
			Assert.Null(run.SecondsToSummoning);
			run.Advance(10_000, bossGone: true, Utc(2026, 12, 23, 3));
			Assert.Empty(run.Steps);
		}

		[Fact]
		public void ABossStillOutWhenTheWindowCloses_StaysUntilKilled_AndNoneFollows()
		{
			var now = Utc(2026, 12, 22, 23);
			var run = new WorldBossRun(WorldBossEvents.BlackDragon, Week, () => 0);
			run.Advance(1, bossGone: true, now);
			Summon(run, ref now);

			now = Utc(2026, 12, 25);
			run.Advance(3600, bossGone: false, now);
			Assert.True(run.UnderWay);

			run.Advance(1, bossGone: true, now);
			Assert.False(run.UnderWay);
			Assert.Null(run.SecondsToSummoning);
		}

		[Fact]
		public void StartNow_SummonsOutsideTheWindow_AndTheWindowDoesNotCancelIt()
		{
			var run = new WorldBossRun(WorldBossEvents.BlackDragon, Week, () => 0);

			Assert.True(run.StartNow());
			run.Advance(0.1, bossGone: true, Utc(2026, 6, 1));
			Assert.Equal(new WorldBossStep.SpawnHeralds(), Assert.Single(run.Steps));
		}

		[Fact]
		public void TheSettings_DefaultToAWeekFromMidnight_On()
		{
			var config = new ConfigurationBuilder().AddInMemoryCollection(FaolanSettings.Defaults).Build();

			Assert.True(config.WorldBossesEnabled);
			Assert.Equal(7u, config.WorldBossesWindowDays);
			Assert.Equal(0u, config.WorldBossesStartHourUtc);
		}

		[Fact]
		public void TheCalendarCommand_ListsEachBossesWindow()
		{
			Assert.Equal("Black One Executioner (map 10800, Aug): next window 2027-08-04 00:00 UTC.\n" +
			             "Black Dragon (map 2010, Dec): window open until 2026-12-23 00:00 UTC.",
				GmCommandService.WorldBossCalendarText(Week, Utc(2026, 12, 20)));
			Assert.Equal("Black One Executioner (map 10800, Aug): window open until 2026-08-12 00:00 UTC.\n" +
			             "Black Dragon (map 2010, Dec): next window 2026-12-16 00:00 UTC.",
				GmCommandService.WorldBossCalendarText(Week, Utc(2026, 8, 8)));
			Assert.Contains("WorldBosses:Enabled is off", GmCommandService.WorldBossCalendarText(null, Utc(2026, 12, 20)));
		}

		// Plays the armed summoning through until its boss is out, moving the clock with it; returns its first step.
		private static WorldBossStep Summon(WorldBossRun run, ref DateTime now)
		{
			var wait = run.SecondsToSummoning!.Value;
			now = now.AddSeconds(wait);
			run.Advance(wait, bossGone: false, now);
			var step = run.Steps.Dequeue();
			for (var i = 0; i < 400; i++)
			{
				now = now.AddSeconds(1);
				run.Advance(1, bossGone: false, now);
			}

			run.Steps.Clear();
			Assert.True(run.UnderWay);
			return step;
		}
	}
}
