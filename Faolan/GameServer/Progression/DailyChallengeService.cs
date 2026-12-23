using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Enums;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.Core.Network.Codecs.World;
using Faolan.GameServer.World;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.Progression
{
	// Daily challenges. Retail's whole model for this rides twelve ordinary character stats, and every part of it
	// below is read off the client or measured on the wire.
	//
	// The client names the system end to end: its stat-name table carries a contiguous block
	// (docs/re/aoc-client-stat-names.tsv, ids 1000066..1000077):
	//
	//   DailyResetTimestamp / WeeklyResetTimestamp / MonthlyResetTimestamp
	//   DailyPvEKills / DailyPvPKills / DailyMinigameWins / DailyQuestsCompleted / DailyUnchainedDungeonsCompleted
	//   DailyDailyCounter / DailyWeeklyCounter / DailyMonthlyCounter
	//   CounterDailyChallenges
	//
	// and its tuning sheet (RDB 1000516) carries a cap for every one of them. The two agree name-for-name, which is
	// what makes this a model rather than a list of counters.
	//
	// The LDB corroborates the three meta tiers independently: `DailyMetaCap` 3 / `WeeklyMetaCap` 15 /
	// `MonthlyMetaCap` 60 are exactly the client's own milestone strings *"Completed 3 Daily Challenges"* /
	// *"Completed 15..."* / *"Completed 60..."* (category 100), and the three reward chests escalate to match -
	// Contender's Cache *"basic items"*, Exemplar's Cache *"valuable rewards"*, Paragon's Cache *"rewards of high
	// value"* (items 5063646/47/48, consecutive). Three independent sources, one model.
	//
	// A cap is a threshold, not a clamp. The corpus runs `DailyQuestsCompleted` to 7 and `DailyPvEKills` to 13 against
	// caps of 3 and 5, so the counter keeps counting past its cap; what the cap decides is when that category's daily
	// challenge is complete. Two further arguments need no corpus at all:
	//
	//   * Two of the caps are 1 - `DailyMinigameWinsCap` and `DailyUnchainedDungeonsCompletedCap`. As a clamp that
	//     would mean a player can never win a second minigame or finish a second dungeon in a day; as a threshold it
	//     is the shape a one-shot daily has.
	//   * The client's own declaration order groups them with the meta. All five per-category caps sit in one
	//     contiguous run of the tweak-declaration table (`FUN_010cb540`, strings at `0x0203c9dc..0x0203ca34`) and the
	//     run continues straight into `DailyMetaCap` / `WeeklyMetaCap` / `MonthlyMetaCap` at `0x0203ca58`. A
	//     per-category clamp has no reason to be filed next to the meta's own caps; a per-category contribution does.
	//
	// `TweakGlobals` reports "no registration stub found" for `DailyPvEKillsCap`, which says nothing about the tweak:
	// the client declares tweakables through two mechanisms - the 5-instruction stub table that script pattern-matches,
	// and this bulk declaration function - and this one goes only through the second.
	//
	// What is measured on the wire, and therefore what this reproduces:
	//
	//   * `DailyQuestsCompleted` ticks when a quest line ends, not per quest step. 5 of 5 across two captures: a
	//     completion followed by the next step of the same line does not tick (10238->12369 line 241, 10287->10915
	//     line 241, 10928->10830 line 386), while a completion that ends its line and raises `MainQuestUpdateIIR`
	//     does (12407, 10915). So the hook is the chain-end completion, which is exactly `CompleteFinal`.
	//     [V2: xxx_mage-demo_login_play_beach-to-enter-tortage_city.tshark.json t=637.6 / t=819.5]
	//     [V2: xxx_mage-necromancer_login_play3.tshark.json t=101.7 / t=213.5 / t=329.0]
	//   * When a challenge completes, all four of `DailyDailyCounter`, `DailyWeeklyCounter`, `DailyMonthlyCounter` and
	//     `CounterDailyChallenges` increment by one, together, in one `StatUpdateIIR`. Three captures show the
	//     lockstep and none shows them moving apart.
	//     [V2: xxx_mage-demo_login_play_beach-to-enter-tortage_city.tshark.json t=436.4 / t=530.0]
	//
	// What moves the two kill counters, over every capture (`--report daily-kills`). Both client names mislead:
	//
	//   * `DailyPvPKills` counts every kill. A creature's death ticks it for the player it pays experience, grey ones
	//     included, and stops at the cap of 20: some 1,300 later kills that paid experience ticked nothing. A player's
	//     death ticks it too and does not stop there (209 and 274 are captured) - see PvpKillService.
	//   * `DailyPvEKills` counts fatalities. All 556 captured ticks follow the Fatality buff 791221 on the player, and it
	//     runs past its cap of 5.
	//
	// Reaching the cap completes the challenge, 25 of 25 at 20 kills and 23 of 23 at 5 fatalities.
	//
	// What is deliberately not modelled: `DailyMinigameWins` and `DailyUnchainedDungeonsCompleted` are declared here
	// because the client declares them and the reset must clear them, but no capture moves either, so nothing increments
	// them. The completion's cash and item, and the three tier caches, are not granted either.
	public sealed class DailyChallengeService
	{
		// The five per-category counters and the cap at which each one's daily challenge completes. The values are the
		// shipped tuning sheet's, not the exe's fallbacks: every one of the eight differs between the two, so the
		// binary's defaults would be wrong every time.
		// `--report rdb-tweaks --report-arg Daily`.
		public static readonly IReadOnlyList<(CharacterStatId Counter, int Cap, string CapTweak)> Categories =
		[
			(CharacterStatId.DailyPvEKills, 5, "DailyPvEKillsCap"),
			(CharacterStatId.DailyPvPKills, 20, "DailyPvPKillsCap"),
			(CharacterStatId.DailyMinigameWins, 1, "DailyMinigameWinsCap"),
			(CharacterStatId.DailyQuestsCompleted, 3, "DailyQuestsCompletedCap"),
			(CharacterStatId.DailyUnchainedDungeonsCompleted, 1, "DailyUnchainedDungeonsCompletedCap")
		];

		// The three meta counters, their caps, and the reset instant each is cleared against. `MonthlyMetaCap` 60 is
		// the client's own "Completed 60 Daily Challenges" milestone, which is what makes the triple a ladder.
		public static readonly IReadOnlyList<(CharacterStatId Counter, int Cap, CharacterStatId ResetStamp, TimeSpan Period)> Metas =
		[
			(CharacterStatId.DailyDailyCounter, 3, CharacterStatId.DailyResetTimestamp, TimeSpan.FromDays(1)),
			(CharacterStatId.DailyWeeklyCounter, 15, CharacterStatId.WeeklyResetTimestamp, TimeSpan.FromDays(7)),
			(CharacterStatId.DailyMonthlyCounter, 60, CharacterStatId.MonthlyResetTimestamp, TimeSpan.FromDays(28))
		];

		// The lifetime tally - the one counter in the block that no reset clears; the achievement ladder counts it:
		// "Complete 10/25/50/100/250/500 daily challenges", LDB 55700).
		private const CharacterStatId Lifetime = CharacterStatId.CounterDailyChallenges;

		private readonly ICharacterStatRepository _database;
		private readonly ILogger _logger;

		public DailyChallengeService(ICharacterStatRepository database, ILogger logger)
		{
			_database = database;
			_logger = logger;
		}

		// A quest line ended (QuestProgressionService.CompleteFinal, the chain-end completion retail ticks on).
		public Task RecordQuestLineCompleted(INetworkClient client, uint characterId, DateTimeOffset now)
		{
			return RecordCategoryProgress(client, characterId, CharacterStatId.DailyQuestsCompleted, now);
		}

		/// <summary>
		///     A creature's death paid this player experience. Counted up to the cap, where retail stops ticking; null when it
		///     is already there and nothing moved.
		/// </summary>
		public async Task<IReadOnlyDictionary<CharacterStatId, uint>?> RecordMonsterKill(INetworkClient client, uint characterId, DateTimeOffset now)
		{
			var changed = await Advance(client, characterId, CharacterStatId.DailyPvPKills, now, stopAtCap: true);
			return changed.Count == 0
				? null
				: changed;
		}

		/// <summary>A player's death was credited to this player. Counted past the cap, unlike a creature's.</summary>
		public Task<IReadOnlyDictionary<CharacterStatId, uint>> RecordPvpKill(INetworkClient client, uint characterId, DateTimeOffset now)
		{
			return RecordCategoryProgress(client, characterId, CharacterStatId.DailyPvPKills, now);
		}

		/// <summary>This player's kill was a fatality.</summary>
		public Task<IReadOnlyDictionary<CharacterStatId, uint>> RecordFatality(INetworkClient client, uint characterId, DateTimeOffset now)
		{
			return RecordCategoryProgress(client, characterId, CharacterStatId.DailyPvEKills, now);
		}

		// Advance one category counter by one, applying any due reset first, and complete that category's challenge if
		// the step crosses its cap. Returns the stats the step moved, already persisted and pushed.
		public Task<IReadOnlyDictionary<CharacterStatId, uint>> RecordCategoryProgress(INetworkClient client, uint characterId, CharacterStatId category, DateTimeOffset now)
		{
			return Advance(client, characterId, category, now, stopAtCap: false);
		}

		private async Task<IReadOnlyDictionary<CharacterStatId, uint>> Advance(INetworkClient client, uint characterId, CharacterStatId category, DateTimeOffset now, bool stopAtCap)
		{
			if (Categories.All(c => c.Counter != category))
				throw new ArgumentOutOfRangeException(nameof(category), category, "not a daily-challenge category counter");

			var sheet = (await _database.GetCharacterStats(characterId)).GroupBy(s => s.StatId).ToDictionary(g => g.Key, g => g.First().Value);
			var resets = ApplyDueResets(sheet, now);
			var changed = new Dictionary<CharacterStatId, uint>();

			var cap = Categories.First(c => c.Counter == category).Cap;
			var before = sheet.GetValueOrDefault(category);
			if (stopAtCap && before >= cap)
				return new Dictionary<CharacterStatId, uint>();

			var after = before + 1;
			sheet[category] = after;
			changed[category] = after;

			// Crosses, not "is at or above": the counter runs past its cap (a captured character sits at 7 against a
			// cap of 3), so testing `>=` would complete the same challenge again on every further step.
			if (before < cap && after >= cap)
			{
				_logger.LogInformation("Character {CharacterId}: daily challenge {Category} complete ({After}/{Cap}).", characterId, category, after, cap);
				CompleteChallenge(sheet, changed);
			}

			await Persist(client, characterId, resets, changed, category);
			return changed;
		}

		// The four counters retail moves together when a challenge completes. Kept separate from the category step so
		// the lockstep is stated once, in the shape the capture shows it.
		private static void CompleteChallenge(Dictionary<CharacterStatId, uint> sheet, Dictionary<CharacterStatId, uint> changed)
		{
			foreach (var stat in Metas.Select(m => m.Counter).Append(Lifetime))
			{
				var value = sheet.GetValueOrDefault(stat) + 1;
				sheet[stat] = value;
				changed[stat] = value;
			}
		}

		// Zero whatever is due, by comparing each meta's own reset instant against now. A character who has never had
		// one stamped gets it stamped without a reset - otherwise every first login would look like a rollover and
		// clear counters the snapshot had just restored.
		//
		// The three timestamps are the one part of this block the corpus never shows (0 occurrences of stat
		// 1000066/67/68 across all 134 captures, where the nine counters occur in 46-72 each), so the unit and epoch
		// are a local choice: unix seconds of the last boundary applied. Nothing observable depends on it - the client
		// is never shown these. [V0: the reset timestamps' wire form]
		//
		// Returns the writes in retail's send order: the five categories, then the daily, weekly and monthly tallies.
		private static List<KeyValuePair<CharacterStatId, uint>> ApplyDueResets(Dictionary<CharacterStatId, uint> sheet, DateTimeOffset now)
		{
			var changed = new List<KeyValuePair<CharacterStatId, uint>>();
			var stamp = (uint)now.ToUnixTimeSeconds();

			foreach (var (counter, _, resetStamp, period) in Metas)
			{
				var last = sheet.GetValueOrDefault(resetStamp);
				if (last != 0 && now.ToUnixTimeSeconds() - last < (long)period.TotalSeconds)
					continue;

				if (last != 0)
				{
					// The daily rollover is also what clears the five category counters - they are what "daily" means
					// in every one of their names, and the weekly and monthly metas are tallies of completed
					// challenges rather than of activity, so nothing else clears them.
					if (period == TimeSpan.FromDays(1))
					{
						foreach (var (category, _, _) in Categories)
						{
							Set(category, 0);
						}
					}

					Set(counter, 0);
				}

				Set(resetStamp, stamp);
			}

			return changed;

			void Set(CharacterStatId stat, uint value)
			{
				sheet[stat] = value;
				changed.Add(new(stat, value));
			}
		}

		// Persist to the stat sheet, which is what the login snapshot is authored from, so this survives a relog, and
		// push what moved the way retail does:
		//
		//   * a due reset first, as a burst of its own: a StatIIR of 0 per cleared counter. No captured StatUpdateIIR
		//     carries one of these counters at 0;
		//   * a StatIIR per stat, the counter first and then a completed challenge's four;
		//   * one StatUpdateIIR with the same stats, except the two kill counters. A PvP kill sends that counter's own
		//     (PvpKillService), and a creature kill or a fatality has none;
		//   * the fatality counter's StatIIR once more, at the end.
		//
		// [V2: Captchabarb_rogue-barbarian_login_level13-15.tshark.json fr18716-18721, fr14403, fr31820-31821]
		// The reset stamps stay off the wire: no capture carries one.
		private async Task Persist(INetworkClient client, uint characterId, List<KeyValuePair<CharacterStatId, uint>> resets,
			Dictionary<CharacterStatId, uint> changed, CharacterStatId category)
		{
			var stored = new Dictionary<CharacterStatId, uint>(resets);
			foreach (var (stat, value) in changed)
				stored[stat] = value;
			await _database.UpsertCharacterStats(characterId, stored);

			foreach (var (stat, value) in resets.Where(r => Metas.All(m => m.ResetStamp != r.Key)))
				await SendStat(client, characterId, stat, value);

			foreach (var (stat, value) in changed)
				await SendStat(client, characterId, stat, value);

			var killCounter = category is CharacterStatId.DailyPvPKills or CharacterStatId.DailyPvEKills;
			var updated = changed.Where(c => !killCounter || c.Key != category).ToArray();
			if (updated.Length > 0)
			{
				var block = new CharacterStatBlock();
				foreach (var (stat, value) in updated)
					block.SetRaw(stat, value);

				await WorldIir.Send(client, StatUpdateCodec.Build(characterId, block));
			}

			if (category == CharacterStatId.DailyPvEKills)
				await SendStat(client, characterId, category, changed[category]);
		}

		private static Task SendStat(INetworkClient client, uint characterId, CharacterStatId stat, uint value)
		{
			return WorldIir.Send(client, StatCodec.Build(StatIirs.ForCharacter(characterId, (uint)stat, value)));
		}
	}
}
