using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.Importer.Captures;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Importer.Cli
{
	// `--report autotrain-skill-check [all]`: does the class half of a player spawn's skill list equal the class's
	// auto-train schedule carried up to the character's level?
	//
	// The oracle is every player spawn (`SimpleCharFullUpdateIIR` whose post-IIR is the player shape) in every dump,
	// streamed one capture at a time. Each one states its own class (pre-IIR flag 2) and level (the class-progression
	// entry of the list itself, cross-checked against `CharacterStats.level` in the character message). The rule under
	// test is `PlayerSpawnScaffoldRows.WithClassAutotrain` over the shipped schedule (`GetClassAutotrainSchedules`),
	// the same call the server makes on every player spawn.
	//
	// The comparison is restricted to the class's feat lines - the base indexes the schedule touches - because the rest
	// of a skill list is the character's own (professions, race and expansion feats, bought abilities) and the server
	// passes it through from the stored rows. Those are tallied separately so a line the schedule should own but does
	// not still shows up.
	//
	// Two scores per distinct list:
	//   derived - the schedule alone at the spawn's level, against the captured class lines. This is the claim: what a
	//             character with no stored class rows is sent.
	//   kept    - the captured list fed back through the derivation as its own stored rows. A failure here means the
	//             server would add to or drop from a list that retail itself sent, which is the direction that can only
	//             be a defect (it is the exit code).
	//
	// A capture that crosses a ding holds the same character at two levels; lists are deduplicated on (handle, class,
	// level, ids), so each distinct state counts once.
	//
	// Why a report and not a test: the left side is shipped data (FeatClassEntries/FeatIdMaps from the RDB) and the
	// right side is the whole private corpus; `ClassAutotrainSkillListTests` pins the code's behaviour on retail lists.
	public static partial class ReportCli
	{
		private sealed record SkillListSighting(string Capture, int Frame, uint Handle, ConanClass Class, ushort Level, uint? StatsLevel, uint? Race, uint[] Ids)
		{
			/// <summary>Whether the capture's own character is this handle (its <c>FullPlayerCharacterIIR</c> names it), rather than a bystander.</summary>
			public bool Self { get; set; }
		}

		private static async Task<int> AutotrainSkillCheck(string capturesDir, string? arg)
		{
			var verbose = string.Equals(arg, "all", StringComparison.OrdinalIgnoreCase);

			await using var db = OpenDb();
			var repo = new DatabaseRepository(new ReportContextFactory());
			var schedules = await repo.GetClassAutotrainSchedules();
			if (schedules.Count == 0)
			{
				Console.WriteLine("autotrain-skill-check: FeatClassEntries holds no auto-train row - run `--only rdb-feats` first.");
				return 1;
			}

			var lineOf = await db.FeatIdMaps.AsNoTracking().ToDictionaryAsync(m => m.WireFeatId, m => m.BaseIndex);
			var names = await db.FeatIdMaps.AsNoTracking()
				.Join(db.Feats.AsNoTracking(), m => m.TemplateId, f => f.Id, (m, f) => new { m.WireFeatId, f.Name })
				.ToDictionaryAsync(x => x.WireFeatId, x => x.Name);
			// The trainable (non-auto) half of the client's table, to tell a bought rank from a gap in the schedule.
			var trainable = (await db.FeatClassEntries.AsNoTracking().Where(e => !e.Autotrain && e.Class != null)
					.Select(e => new { Class = e.Class!.Value, e.FeatId, e.Level }).ToListAsync())
				.GroupBy(e => e.Class).ToDictionary(g => g.Key, g => g.GroupBy(e => e.FeatId).ToDictionary(f => f.Key, f => f.Min(e => e.Level)));

			string Name(uint id)
			{
				return names.TryGetValue(id, out var n) ? n : "?";
			}

			// Arrivals before the parse, so "no player spawn" and "every parse failed" cannot print the same zero.
			int dumps = 0, arrivals = 0, parsed = 0, players = 0, noClass = 0, noLevel = 0;
			// The rank byte beside each id. The derivation writes rank 0, so a class-line entry ranked otherwise would be a
			// second thing it has to state; every other entry keeps its stored rank.
			int classLineEntries = 0, classLineRanked = 0, otherEntries = 0, otherRanked = 0;
			var autoLines = schedules.ToDictionary(kv => kv.Key, kv => kv.Value.Where(f => f.BaseIndex != null).Select(f => f.BaseIndex!.Value).ToHashSet());
			var sightings = new Dictionary<string, SkillListSighting>();
			var spawnsPerList = new Dictionary<string, int>();

			foreach (var dump in Directory.EnumerateFiles(capturesDir, "*.tshark.json").OrderBy(f => f, StringComparer.Ordinal))
			{
				dumps++;
				var capture = FixtureArchiveWriter.CaptureId(Path.GetFileName(dump));
				var own = new HashSet<uint>();
				var inThisDump = new List<SkillListSighting>();
				foreach (var p in TsharkCaptureReader.Read(dump))
				{
					// The capturing character: the one whose whole snapshot (inventory included) the server sends.
					if (p is { IsIirCarrier: true, IsDownload: true, SubOpcode: FullPlayerCharacterCodec.Opcode } && p.TryParse(FullPlayerCharacterCodec.Parse, out var snapshot))
					{
						own.Add(snapshot.Instance);
						continue;
					}

					if (p is not { IsIirCarrier: true, IsDownload: true, SubOpcode: SimpleCharFullUpdateCodec.Opcode })
						continue;

					arrivals++;
					// The codec's EnsureAtEnd() is the proof the body was consumed exactly: a short or long read throws.
					if (!p.TryParse(SimpleCharFullUpdateCodec.Parse, out var spawn))
						continue;

					parsed++;
					if (!SpawnBodyReader.IsPlayer(spawn))
						continue;

					players++;
					var @class = (ConanClass)spawn.PreIir.Flags[SpawnPreIir.ClassFlagIndex];
					if (!schedules.ContainsKey(@class))
					{
						noClass++; // the create-editor preview, which carries no class
						continue;
					}

					var ids = spawn.Post.Slot.Skills.Select(s => s.Id).OrderBy(id => id).ToArray();
					if (PlayerSpawnScaffoldRows.ClassProgressionLevelOf(ids) is not { } level)
					{
						noLevel++;
						continue;
					}

					uint? statsLevel = null, race = null;
					if (SpawnBodyReader.TryReadCharacterMessage(p.Body, out var message) && message.Message.Stats is { } stats)
					{
						statsLevel = stats.Level;
						race = stats.Race;
					}

					foreach (var skill in spawn.Post.Slot.Skills)
					{
						var onLine = lineOf.TryGetValue(skill.Id, out var line) && autoLines[@class].Contains(line);
						if (onLine)
						{
							classLineEntries++;
							classLineRanked += skill.Rank != 0 ? 1 : 0;
						}
						else
						{
							otherEntries++;
							otherRanked += skill.Rank != 0 ? 1 : 0;
						}
					}

					var key = $"{spawn.Handle}|{@class}|{level}|{string.Join(',', ids)}";
					spawnsPerList[key] = spawnsPerList.GetValueOrDefault(key) + 1;
					if (sightings.TryAdd(key, new SkillListSighting(capture, p.Frame, spawn.Handle, @class, level, statsLevel, race, ids)))
						inThisDump.Add(sightings[key]);
				}

				foreach (var s in inThisDump)
					s.Self = own.Contains(s.Handle);
			}

			Console.WriteLine($"{dumps} dumps: {arrivals} SimpleCharFullUpdateIIR arrivals, {parsed} parsed to the end of the body, {players} player spawns "
			                  + $"({noClass} with no class, {noLevel} with no progression entry), {sightings.Count} distinct (handle, class, level, list) states.");
			Console.WriteLine($"rank byte: {classLineRanked} of {classLineEntries} entries on a class line are ranked above 0 (the derivation writes 0); "
			                  + $"{otherRanked} of {otherEntries} other entries are (passed through from the stored rows).");
			var levelDisagrees = sightings.Values.Count(s => s.StatsLevel is { } l && l != s.Level);
			Console.WriteLine($"level cross-check: the progression entry agrees with CharacterStats.level on {sightings.Values.Count(s => s.StatsLevel == s.Level)}, "
			                  + $"disagrees on {levelDisagrees}, no character message on {sightings.Values.Count(s => s.StatsLevel == null)}.");
			Console.WriteLine();

			int derivedOk = 0, keptOk = 0, selfLists = 0, selfOk = 0;
			var outsideTally = new Dictionary<(ConanClass Class, uint Id), int>();

			foreach (var s in sightings.Values.OrderBy(s => s.Class.ToString(), StringComparer.Ordinal).ThenBy(s => s.Level).ThenBy(s => s.Handle))
			{
				var schedule = schedules[s.Class];
				var scheduleIds = schedule.Select(f => f.FeatId).ToHashSet();
				var classLines = schedule.Where(f => f.BaseIndex != null && !PlayerSpawnScaffoldRows.IsClassProgressionId(f.FeatId) && !PlayerSpawnScaffoldRows.IsArchetypeSkillId(f.FeatId))
					.Select(f => f.BaseIndex!.Value).ToHashSet();

				bool OnClassLine(uint id)
				{
					return !PlayerSpawnScaffoldRows.IsClassProgressionId(id) && !PlayerSpawnScaffoldRows.IsArchetypeSkillId(id)
					                                                           && (lineOf.TryGetValue(id, out var line) ? classLines.Contains(line) : scheduleIds.Contains(id));
				}

				var captured = s.Ids.Where(OnClassLine).ToHashSet();
				foreach (var id in s.Ids.Where(id => !OnClassLine(id) && !PlayerSpawnScaffoldRows.IsClassProgressionId(id) && !PlayerSpawnScaffoldRows.IsArchetypeSkillId(id)))
					outsideTally[(s.Class, id)] = outsideTally.GetValueOrDefault((s.Class, id)) + 1;

				var derived = PlayerSpawnScaffoldRows.WithClassAutotrain([], schedule, s.Level).Select(x => x.Id).ToHashSet();
				var missing = derived.Except(captured).OrderBy(id => id).ToList();
				var extra = captured.Except(derived).OrderBy(id => id).ToList();

				var stored = s.Ids.Where(id => !PlayerSpawnScaffoldRows.IsClassProgressionId(id) && !PlayerSpawnScaffoldRows.IsArchetypeSkillId(id))
					.Select(id => new ScaffoldSkill(id, 0)).ToList();
				var kept = PlayerSpawnScaffoldRows.WithClassAutotrain(stored, schedule, s.Level).Select(x => x.Id).ToHashSet();
				var keptAdded = kept.Except(stored.Select(x => x.Id)).OrderBy(id => id).ToList();
				var keptDropped = stored.Select(x => x.Id).Except(kept).OrderBy(id => id).ToList();

				var derivedMatch = missing.Count == 0 && extra.Count == 0;
				var keptMatch = keptAdded.Count == 0 && keptDropped.Count == 0;
				if (derivedMatch)
					derivedOk++;
				if (s.Self)
				{
					selfLists++;
					if (derivedMatch)
						selfOk++;
				}
				if (keptMatch)
					keptOk++;

				var head = $"{(s.Self ? "self" : "other"),-5} {s.Class,-14} L{s.Level,-2} race {s.Race?.ToString() ?? "?",-2} handle {s.Handle:X8} capture {s.Capture} frame {s.Frame,-7} x{spawnsPerList[$"{s.Handle}|{s.Class}|{s.Level}|{string.Join(',', s.Ids)}"],-3}"
				           + $" {captured.Count,3} class ids";
				if (derivedMatch && keptMatch)
				{
					if (verbose)
						Console.WriteLine($"  match     {head}");
					continue;
				}

				var detail = new List<string>();
				foreach (var id in missing)
					detail.Add($"      schedule has {id} {Name(id)} (L{schedule.Where(f => f.FeatId == id).Min(f => f.Level)}), spawn has {Describe(s, id, extra, schedule)}");
				foreach (var id in extra.Where(e => !missing.Any(m => lineOf.GetValueOrDefault(m) == lineOf.GetValueOrDefault(e))))
					detail.Add($"      spawn has {id} {Name(id)} on no line the schedule reaches by L{s.Level}: {Origin(s.Class, id, schedule)}");
				if (keptAdded.Count > 0)
					detail.Add($"      fed back as stored rows the derivation ADDS {string.Join(", ", keptAdded.Select(id => $"{id} {Name(id)}"))}");
				if (keptDropped.Count > 0)
					detail.Add($"      fed back as stored rows the derivation DROPS {string.Join(", ", keptDropped.Select(id => $"{id} {Name(id)}"))}");
				// The rest of the list, because a residual's cause is as likely to sit beside the class lines as on them.
				detail.Add($"      outside the class lines: {string.Join(", ", s.Ids.Where(id => !OnClassLine(id) && !PlayerSpawnScaffoldRows.IsClassProgressionId(id) && !PlayerSpawnScaffoldRows.IsArchetypeSkillId(id)).Select(id => $"{id} {Name(id)}"))}");

				Console.WriteLine($"  MISMATCH  {head}{(s.StatsLevel is { } sl && sl != s.Level ? $" (stats level {sl})" : "")}\n{string.Join('\n', detail)}");
			}

			string Describe(SkillListSighting s, uint expected, List<uint> extra, ClassAutotrainFeat[] schedule)
			{
				var line = lineOf.GetValueOrDefault(expected);
				var other = extra.Where(e => lineOf.GetValueOrDefault(e) == line).ToList();
				if (other.Count == 0)
					return "nothing on that line";

				return string.Join("; ", other.Select(id =>
					$"{id} {Name(id)} ({(id > expected ? "a HIGHER" : "a lower")} id on line {line}; {Origin(s.Class, id, schedule)})"));
			}

			string Origin(ConanClass @class, uint id, ClassAutotrainFeat[] schedule)
			{
				var auto = schedule.Where(f => f.FeatId == id).Select(f => f.Level).DefaultIfEmpty().Min();
				if (auto > 0)
					return $"auto-trained at L{auto}";
				if (trainable.TryGetValue(@class, out var t) && t.TryGetValue(id, out var lv))
					return $"a trainable (bought) class feat from L{lv}";
				return "in no FeatClassEntries row of this class";
			}

			Console.WriteLine();
			Console.WriteLine($"derived: the schedule alone matches the captured class lines on {derivedOk} of {sightings.Count} distinct lists "
			                  + $"({selfOk} of {selfLists} of the capturing characters' own, {derivedOk - selfOk} of {sightings.Count - selfLists} of bystanders').");
			Console.WriteLine($"         {sightings.Values.Select(s => s.Handle).Distinct().Count()} characters, {sightings.Values.Select(s => s.Class).Distinct().Count()} classes, "
			                  + $"levels {sightings.Values.Min(s => s.Level)}-{sightings.Values.Max(s => s.Level)}.");
			Console.WriteLine($"kept:    a captured list fed back as stored rows comes out unchanged on {keptOk} of {sightings.Count}.");

			Console.WriteLine();
			Console.WriteLine("ids outside the class's auto-train lines (passed through from the stored rows), by class - the most frequent per class:");
			foreach (var g in outsideTally.GroupBy(t => t.Key.Class).OrderBy(g => g.Key.ToString(), StringComparer.Ordinal))
			{
				var total = sightings.Values.Count(s => s.Class == g.Key);
				Console.WriteLine($"  {g.Key} ({total} lists): "
				                  + string.Join(", ", g.OrderByDescending(t => t.Value).ThenBy(t => t.Key.Id).Take(verbose ? int.MaxValue : 12)
					                  .Select(t => $"{t.Key.Id} {Name(t.Key.Id)} x{t.Value} [{Origin(g.Key, t.Key.Id, schedules[g.Key])}]")));
			}

			return keptOk == sightings.Count ? 0 : 1;
		}
	}
}
