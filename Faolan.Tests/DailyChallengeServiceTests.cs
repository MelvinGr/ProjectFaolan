using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Enums;
using Faolan.GameServer.Progression;
using Faolan.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	// Daily challenges. The model is the client's - twelve stats, five category caps, three meta caps - and
	// the two behaviours gated here are the two the corpus states:
	//
	//   * a cap is a threshold, not a clamp (a captured character sits at DailyQuestsCompleted 7 against a cap of 3),
	//     so the challenge completes on the step that crosses it and not again afterwards;
	//   * a completion moves four counters together in one push - the three metas and the lifetime tally.
	//
	// Plus the reset, which is the part with no wire evidence at all and therefore the part most worth pinning
	// against its own rules rather than against a capture.
	public class DailyChallengeServiceTests : IDisposable
	{
		private const uint Character = 0x01000001;

		private readonly List<string> _databases = [];

		public void Dispose()
		{
			foreach (var path in _databases)
				TestDb.Delete(path);
		}

		[Fact]
		public void TheModelIsTheClients_CapsAndCountersAgree()
		{
			// The five categories and their shipped caps (RDB 1000516), and the three meta tiers whose caps are the
			// client's own milestone strings "Completed 3 / 15 / 60 Daily Challenges".
			Assert.Equal(5, DailyChallengeService.Categories.Count);
			Assert.Equal(3, DailyChallengeService.Metas.Count);

			Assert.Equal([3, 15, 60], DailyChallengeService.Metas.Select(m => m.Cap));
			Assert.Equal(3, DailyChallengeService.Categories.First(c => c.Counter == CharacterStatId.DailyQuestsCompleted).Cap);
			Assert.Equal(20, DailyChallengeService.Categories.First(c => c.Counter == CharacterStatId.DailyPvPKills).Cap);

			// Every counter is a distinct stat - a duplicate would make one category silently shadow another.
			var all = DailyChallengeService.Categories.Select(c => c.Counter).Concat(DailyChallengeService.Metas.Select(m => m.Counter)).ToArray();
			Assert.Equal(all.Length, all.Distinct().Count());
		}

		[Fact]
		public async Task AQuestLineCompletion_TicksTheQuestCounter_AndNothingElseYet()
		{
			var h = await Harness();
			var now = new DateTimeOffset(2026, 8, 20, 12, 0, 0, TimeSpan.Zero);

			await h.Service.RecordQuestLineCompleted(h.Client, Character, now);
			var changed = await ReadSheet(h.Database);

			// One line ended: the category counter is at 1, well under its cap of 3, so no challenge completed and
			// the meta counters have not moved.
			Assert.Equal(1u, changed[CharacterStatId.DailyQuestsCompleted]);
			Assert.False(changed.ContainsKey(CharacterStatId.DailyDailyCounter));
			Assert.False(changed.ContainsKey(CharacterStatId.CounterDailyChallenges));
		}

		[Fact]
		public async Task PvpKills_CountPastTheirCap_AsTheWhiteSandsKillsShow()
		{
			// Both captured PvP kills push the killer's DailyPvPKills at 21, one past the cap of 20, so the counter keeps
			// counting and the challenge completes once, on the twentieth kill.
			var h = await Harness();
			var now = new DateTimeOffset(2026, 8, 20, 12, 0, 0, TimeSpan.Zero);

			IReadOnlyDictionary<CharacterStatId, uint> last = null!;
			for (var i = 0; i < 21; i++)
				last = await h.Service.RecordCategoryProgress(h.Client, Character, CharacterStatId.DailyPvPKills, now);

			var sheet = await ReadSheet(h.Database);
			Assert.Equal(21u, last[CharacterStatId.DailyPvPKills]);
			Assert.Equal(21u, sheet[CharacterStatId.DailyPvPKills]);
			Assert.Equal(1u, sheet[CharacterStatId.CounterDailyChallenges]);
		}

		[Fact]
		public async Task TheChallengeCompletesOnTheStepThatCROSSESTheCap_AndTheFourCountersMoveTogether()
		{
			var h = await Harness();
			var now = new DateTimeOffset(2026, 8, 20, 12, 0, 0, TimeSpan.Zero);

			// Three line completions = the DailyQuestsCompletedCap of 3.
			for (var i = 0; i < 3; i++)
				await h.Service.RecordQuestLineCompleted(h.Client, Character, now);

			var sheet = await ReadSheet(h.Database);
			Assert.Equal(3u, sheet[CharacterStatId.DailyQuestsCompleted]);

			// The lockstep the capture shows: all four at once, all at 1.
			Assert.Equal(1u, sheet[CharacterStatId.DailyDailyCounter]);
			Assert.Equal(1u, sheet[CharacterStatId.DailyWeeklyCounter]);
			Assert.Equal(1u, sheet[CharacterStatId.DailyMonthlyCounter]);
			Assert.Equal(1u, sheet[CharacterStatId.CounterDailyChallenges]);

			// A fourth completion must not complete the challenge again - the counter runs past its cap (retail's
			// own characters do), so a `>=` test would re-award on every further quest for the rest of the day.
			await h.Service.RecordQuestLineCompleted(h.Client, Character, now);

			sheet = await ReadSheet(h.Database);
			Assert.Equal(4u, sheet[CharacterStatId.DailyQuestsCompleted]);
			Assert.Equal(1u, sheet[CharacterStatId.DailyDailyCounter]);
			Assert.Equal(1u, sheet[CharacterStatId.CounterDailyChallenges]);
		}

		[Fact]
		public async Task TheDailyRollover_ClearsTheCategoriesAndTheDailyMeta_ButNotTheWeeklyOrTheLifetimeTally()
		{
			var h = await Harness();
			var day1 = new DateTimeOffset(2026, 8, 20, 12, 0, 0, TimeSpan.Zero);

			for (var i = 0; i < 3; i++)
				await h.Service.RecordQuestLineCompleted(h.Client, Character, day1);

			// The next day: the daily bucket rolls, the weekly one does not.
			await h.Service.RecordQuestLineCompleted(h.Client, Character, day1.AddDays(1).AddMinutes(1));

			var sheet = await ReadSheet(h.Database);

			// Cleared and then stepped by this completion, so 1 rather than 4.
			Assert.Equal(1u, sheet[CharacterStatId.DailyQuestsCompleted]);
			Assert.Equal(0u, sheet[CharacterStatId.DailyDailyCounter]);

			// The weekly/monthly tallies count challenges, not activity, so a daily rollover leaves them alone - and
			// the lifetime counter is never cleared by anything (the achievement ladder counts it to 500).
			Assert.Equal(1u, sheet[CharacterStatId.DailyWeeklyCounter]);
			Assert.Equal(1u, sheet[CharacterStatId.DailyMonthlyCounter]);
			Assert.Equal(1u, sheet[CharacterStatId.CounterDailyChallenges]);
		}

		[Fact]
		public async Task AFirstEverCompletion_StampsTheResetInstantsWithoutClearingAnything()
		{
			// The guard that matters on a fresh character: with no stamp stored, "last reset was at 0" would look like
			// an overdue rollover and clear the counters the snapshot had just restored.
			var h = await Harness();
			var now = new DateTimeOffset(2026, 8, 20, 12, 0, 0, TimeSpan.Zero);

			await h.Service.RecordQuestLineCompleted(h.Client, Character, now);

			var sheet = await ReadSheet(h.Database);
			Assert.Equal(1u, sheet[CharacterStatId.DailyQuestsCompleted]);
			foreach (var (_, _, stamp, _) in DailyChallengeService.Metas)
				Assert.Equal((uint)now.ToUnixTimeSeconds(), sheet[stamp]);
		}

		// The captured record, with the character id replaced by this test's.
		private const string FirstKill = "00000015f98e10b30000c3500100000101000f428600000001";

		private static string Sent(Harnessed h)
		{
			return h.Client.SentHex();
		}

		private static int Count(string haystack, string needle)
		{
			return haystack.Split(needle).Length - 1;
		}

		[Fact]
		public async Task AMonsterKill_SendsTheCounterAlone_AsRetailDoes()
		{
			// Level 13-15 barbarian, frame 4735: the day's first kill is one StatIIR and no StatUpdateIIR.
			var h = await Harness();
			await h.Service.RecordMonsterKill(h.Client, Character, DateTimeOffset.UtcNow);

			Assert.Single(h.Client.Sent);
			Assert.Contains(FirstKill, Sent(h));
		}

		[Fact]
		public async Task MonsterKills_StopAtTheCap_AndCompleteTheChallengeThere()
		{
			// The same capture, frames 18716-18721: the twentieth kill sends the counter, the four challenge tallies one
			// by one, then a StatUpdateIIR with those four alone. Kills after it tick nothing.
			var h = await Harness();
			for (var i = 0; i < 19; i++)
				await h.Service.RecordMonsterKill(h.Client, Character, DateTimeOffset.UtcNow);

			h.Client.Sent.Clear();
			Assert.NotNull(await h.Service.RecordMonsterKill(h.Client, Character, DateTimeOffset.UtcNow));

			Assert.Equal(6, h.Client.Sent.Count);
			var update = Convert.ToHexStringLower(h.Client.Sent[5]);
			Assert.Contains("96b8dc59", update);
			Assert.Contains("000f428a00000001000f428b00000001000f428c00000001000f428d00000001", update);
			Assert.DoesNotContain("000f4286", update);

			h.Client.Sent.Clear();
			Assert.Null(await h.Service.RecordMonsterKill(h.Client, Character, DateTimeOffset.UtcNow));
			Assert.Empty(h.Client.Sent);
			Assert.Equal(20u, (await ReadSheet(h.Database))[CharacterStatId.DailyPvPKills]);
		}

		[Fact]
		public async Task AFatality_SendsItsCounterTwice_AndTheFifthCompletesTheChallenge()
		{
			// The same capture, frame 14403: the counter twice and no StatUpdateIIR. Frames 31820-31821: at five the four
			// tallies go out between the two.
			var h = await Harness();
			await h.Service.RecordFatality(h.Client, Character, DateTimeOffset.UtcNow);
			Assert.Equal(2, h.Client.Sent.Count);
			Assert.Equal(h.Client.Sent[0], h.Client.Sent[1]);

			for (var i = 0; i < 5; i++)
				await h.Service.RecordFatality(h.Client, Character, DateTimeOffset.UtcNow);

			var sheet = await ReadSheet(h.Database);
			Assert.Equal(6u, sheet[CharacterStatId.DailyPvEKills]); // past its cap of 5, as retail's runs
			Assert.Equal(1u, sheet[CharacterStatId.CounterDailyChallenges]);
		}

		[Fact]
		public async Task TheResetStamps_NeverReachTheClient()
		{
			// No capture carries one, and the first tick of a fresh character stores all three.
			var h = await Harness();
			await h.Service.RecordQuestLineCompleted(h.Client, Character, DateTimeOffset.UtcNow);

			foreach (var (_, _, stamp, _) in DailyChallengeService.Metas)
				Assert.Equal(0, Count(Sent(h), $"{(uint)stamp:x8}"));
		}

		// A StatIIR about this test's character, without its frame.
		private static string StatRecord(uint stat, uint value)
		{
			return $"f98e10b30000c3500100000101{stat:x8}{value:x8}";
		}

		[Theory]
		[InlineData(1, new uint[] { 0xF4285, 0xF4286, 0xF4287, 0xF4288, 0xF4289, 0xF428A })]
		[InlineData(7, new uint[] { 0xF4285, 0xF4286, 0xF4287, 0xF4288, 0xF4289, 0xF428A, 0xF428B })]
		[InlineData(28, new uint[] { 0xF4285, 0xF4286, 0xF4287, 0xF4288, 0xF4289, 0xF428A, 0xF428B, 0xF428C })]
		public async Task TheFirstKillAfterAReset_SendsTheZerosAsTheirOwnBurst_ThenTheCounter(int days, uint[] cleared)
		{
			// Retail clears the counters in this order, one StatIIR each, and never in a StatUpdateIIR.
			// [V2: AssassinL23_rogue-assassin_login_combos.tshark.json fr84]
			var h = await Harness();
			var stamped = new DateTimeOffset(2026, 8, 20, 12, 0, 0, TimeSpan.Zero);
			for (var i = 0; i < 20; i++)
				await h.Service.RecordMonsterKill(h.Client, Character, stamped);

			h.Client.Sent.Clear();
			await h.Service.RecordMonsterKill(h.Client, Character, stamped.AddDays(days).AddMinutes(1));

			var expected = cleared.Select(stat => StatRecord(stat, 0)).Append(StatRecord(0xF4286, 1)).ToArray();
			Assert.Equal(expected.Length, h.Client.Sent.Count);
			for (var i = 0; i < expected.Length; i++)
				Assert.Contains(expected[i], Convert.ToHexStringLower(h.Client.Sent[i]));

			Assert.Equal(1u, (await ReadSheet(h.Database))[CharacterStatId.DailyPvPKills]);
		}

		[Fact]
		public async Task AQuestLineAfterAReset_KeepsTheZerosOutOfItsStatUpdate()
		{
			var h = await Harness();
			var stamped = new DateTimeOffset(2026, 8, 20, 12, 0, 0, TimeSpan.Zero);
			await h.Service.RecordQuestLineCompleted(h.Client, Character, stamped);

			h.Client.Sent.Clear();
			await h.Service.RecordQuestLineCompleted(h.Client, Character, stamped.AddDays(1).AddMinutes(1));

			var updates = h.Client.Sent.Select(Convert.ToHexStringLower).Where(s => s.Contains("96b8dc59")).ToArray();
			var update = Assert.Single(updates);
			Assert.Contains("000f428800000001", update);
			foreach (var stat in new uint[] { 0xF4285, 0xF4286, 0xF4287, 0xF4289, 0xF428A })
				Assert.DoesNotContain($"{stat:x8}", update);
		}

		[Fact]
		public async Task ANonCategoryStat_IsRefused()
		{
			var h = await Harness();

			await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
				h.Service.RecordCategoryProgress(h.Client, Character, CharacterStatId.DailyDailyCounter, DateTimeOffset.UnixEpoch));
		}

		private static async Task<Dictionary<CharacterStatId, uint>> ReadSheet(ICharacterStatRepository database)
		{
			return (await database.GetCharacterStats(Character)).GroupBy(s => s.StatId).ToDictionary(g => g.Key, g => g.First().Value);
		}

		private sealed record Harnessed(DailyChallengeService Service, ICharacterStatRepository Database, RecordingNetworkClient Client);

		private async Task<Harnessed> Harness()
		{
			var (options, path) = TestDb.NewSeededDatabase(Character);
			_databases.Add(path);

			var database = new DatabaseRepository(new TestDb.ContextFactory(options));
			await Task.CompletedTask;

			return new Harnessed(new DailyChallengeService(database, NullLogger.Instance), database, new RecordingNetworkClient(Character));
		}
	}
}
