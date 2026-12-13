using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.Core.Progression;
using Faolan.Importer.Captures;

namespace Faolan.Importer.Cli
{
	// `--report skill-point-awards`: how experience earns skill points, scored against SkillPointAward over every dump.
	//
	// The pool (`SkillPoints` 0x0F3) reaches the client two ways, and the report checks both:
	// - The ding restatement: a StatIIR on the player's own handle within a few frames of each NewLevelIIR. Its increment
	//   is the first pool restated after the NewLevelIIR less the last pool the client was told before it (a snapshot, a
	//   ding's or a spend's restatement). The table is keyed on the ding, not on the pool push, and prints the dings with
	//   no pool on one side beside the ones it could measure.
	// - The snapshot (login or zone change): SkillPointAward.Earned at the sheet's own level and progress, less what the
	//   character has spent. Earned - pool is the running total spent, so it must never be negative and never fall.
	// Progress points are never restated on their own, so a snapshot is the only record of them.
	public static partial class ReportCli
	{
		private const uint PoolStat = (uint)CharacterStatId.SkillPoints;

		// How far after a NewLevelIIR its pool restatement may sit. Retail sends it in the ding's own burst (a handful of
		// records); the window is wide enough to show a late one and still stops short of the next ding's.
		private const int SkillPointDingWindow = 200;

		private sealed record PoolEvent(int Index, int Frame, string Kind, uint Handle, uint Value, uint Level);

		private static int SkillPointAwards(string capturesDir)
		{
			Console.WriteLine("=== what a level-up adds to the skill-point pool (stat 0x0F3) ===\n");

			// The class each character was played as, read off its own player spawn (DetectPlayedClass). That names one
			// class per dump, so it is only taken from a dump with a single snapshotted character; a character never seen
			// alone (a second client's) prints '?'.
			var classOf = new Dictionary<uint, ConanClass>();

			var rows = new List<(string Capture, uint Handle, uint Level, int Frame, uint Before, string BeforeKind, int BeforeFrame, uint After, int AfterFrame, int Spends)>();
			var unmeasured = new List<(string Capture, uint Handle, uint Level, int Frame, string Why)>();
			var other = new List<(string Capture, uint Handle, uint Level, int Frame, uint From, uint To)>();
			var timeline = new List<(uint Handle, long Ticks, string Capture, string Kind, uint Level, uint Value, uint Earned, uint Played)>();
			int files = 0, snapshots = 0, sheetless = 0, dingRecords = 0, dingParsed = 0, poolPushes = 0, spendRecords = 0, spendParsed = 0;

			foreach (var path in Directory.EnumerateFiles(capturesDir, "*.tshark.json").Order(StringComparer.Ordinal))
			{
				files++;
				var name = Path.GetFileName(path)[..^".tshark.json".Length];
				var packets = TsharkCaptureReader.Read(path);

				var played = CaptureCharacterImporter.DetectPlayedClass(packets);
				var players = new HashSet<uint>();
				var snapshotted = new HashSet<uint>();
				var level = new Dictionary<uint, uint>();
				var events = new List<PoolEvent>();
				for (var i = 0; i < packets.Count; i++)
				{
					var p = packets[i];
					if (p is not { IsIirCarrier: true })
						continue;

					if (p is { IsDownload: true, SubOpcode: FullPlayerCharacterCodec.Opcode } && p.Record.Length >= 12)
					{
						snapshots++;
						var handle = p.Record.ReadU32Be(8);
						players.Add(handle);
						snapshotted.Add(handle);
						var sheet = SubClassStatBlock.ExtractFromSnapshot(p.Record);
						if (sheet == null)
						{
							sheetless++;
							continue;
						}

						var lvl = sheet.Find(kv => kv.Id == (uint)CharacterStatId.Level).Value;
						level[handle] = lvl;
						var pool = sheet.FindIndex(kv => kv.Id == PoolStat) is var at and >= 0 ? sheet[at].Value : (uint?)null;
						if (pool is { } v)
						{
							events.Add(new PoolEvent(i, p.Frame, "login", handle, v, lvl));
							// The sheet states its own level's bounds, so progress needs no XP curve of ours.
							var exp = sheet.Find(kv => kv.Id == (uint)CharacterStatId.Exp).Value;
							var levelBase = sheet.Find(kv => kv.Id == (uint)CharacterStatId.ExpCurrentLevelBase).Value;
							var levelEnd = sheet.Find(kv => kv.Id == (uint)CharacterStatId.MaxExp).Value;
							var earned = SkillPointAward.Earned(lvl, exp >= levelBase ? exp - levelBase : 0, levelEnd > levelBase ? levelEnd - levelBase : 0);
							timeline.Add((handle, p.Ticks, name, "login", lvl, v, earned, sheet.Find(kv => kv.Id == (uint)CharacterStatId.Played).Value));
						}
					}
					else if (p is { IsDownload: true, SubOpcode: NewLevelCodec.Opcode })
					{
						dingRecords++;
						if (!p.TryParse(NewLevelCodec.Parse, out var ding))
							continue;

						dingParsed++;
						// A ding's own handle counts as a player's even with no snapshot in the dump (a capture started in
						// the world, or a second client's character), so its pool restatement is still read.
						players.Add(ding.Instance);
						level[ding.Instance] = ding.NewLevel;
						events.Add(new PoolEvent(i, p.Frame, "ding", ding.Instance, 0, ding.NewLevel));
					}
					else if (p is { IsDownload: true, SubOpcode: StatCodec.Opcode } && p.TryParse(StatCodec.Parse, out var stat) && players.Contains(stat.Handle))
					{
						if (stat.StatId == (uint)CharacterStatId.Level && stat.Value is > 0 and <= 80)
							level[stat.Handle] = stat.Value;
						else if (stat.StatId == PoolStat)
						{
							poolPushes++;
							events.Add(new PoolEvent(i, p.Frame, "push", stat.Handle, stat.Value, level.GetValueOrDefault(stat.Handle)));
							timeline.Add((stat.Handle, p.Ticks, name, "push", level.GetValueOrDefault(stat.Handle), stat.Value, 0, 0));
						}
					}
					else if (p is { IsDownload: false, SubOpcode: SkillCodec.Opcode })
					{
						spendRecords++;
						if (!p.TryParse(SkillCodec.Parse, out var spend))
							continue;

						spendParsed++;
						var spent = -spend.Adjustments.Where(a => a.StatId == PoolStat).Sum(a => a.Delta);
						events.Add(new PoolEvent(i, p.Frame, "spend", spend.Handle, (uint)Math.Max(0, spent), level.GetValueOrDefault(spend.Handle)));
					}
				}

				if (played is { } cls && snapshotted.Count == 1)
					classOf[snapshotted.First()] = cls;

				foreach (var byHandle in events.GroupBy(e => e.Handle))
				{
					var seq = byHandle.ToList();
					uint? last = null;
					var lastKind = "";
					var lastFrame = 0;
					var spends = 0;
					for (var k = 0; k < seq.Count; k++)
					{
						var e = seq[k];
						switch (e.Kind)
						{
							case "spend":
								spends++;
								break;
							case "login":
								last = e.Value;
								lastKind = "login";
								lastFrame = e.Frame;
								spends = 0;
								break;
							case "push":
								// A push no ding claimed: a spend's restatement (one spend restates the pool once per skill it
								// credits, so every decrease after a spend in the same stretch is the spend's) or something else.
								// Only the latter is printed.
								if (last is { } prev && e.Value != prev && !(spends > 0 && e.Value < prev))
									other.Add((name, e.Handle, e.Level, e.Frame, prev, e.Value));
								last = e.Value;
								lastKind = "push";
								lastFrame = e.Frame;
								break;
							case "ding":
								var next = seq.Skip(k + 1).TakeWhile(n => n.Kind != "ding" && n.Index - e.Index <= SkillPointDingWindow).FirstOrDefault(n => n.Kind == "push");
								if (next == null)
									unmeasured.Add((name, e.Handle, e.Level, e.Frame, snapshotted.Contains(e.Handle)
										? "no pool restated after the ding"
										: "no pool restated after the ding, and no snapshot of this handle in the dump (another player's ding: the pool is private)"));
								else if (last is not { } before)
									unmeasured.Add((name, e.Handle, e.Level, e.Frame, $"no pool known before the ding (after = {next.Value})"));
								else
								{
									rows.Add((name, e.Handle, e.Level, e.Frame, before, lastKind, lastFrame, next.Value, next.Frame, spends));
									last = next.Value;
									lastKind = "push";
									lastFrame = next.Frame;
									spends = 0;
									k = seq.IndexOf(next);
								}

								break;
						}
					}
				}
			}

			Console.WriteLine($"  {files} dump(s): {snapshots} login snapshot(s) ({sheetless} with no readable stat sheet), {dingRecords} NewLevelIIR ({dingParsed} parsed),");
			Console.WriteLine($"  {poolPushes} pool push(es) on a player handle, {spendRecords} c2s SkillIIR ({spendParsed} parsed).\n");

			string Who(uint handle) => classOf.TryGetValue(handle, out var c) ? c.ToString() : "?";

			Console.WriteLine("  per ding (award = first pool after the NewLevelIIR - last pool before it):");
			Console.WriteLine($"  {"character",-10} {"class",-14} {"lvl",3} {"frame",7} {"before",6} {"from",-5} {"after",6} {"award",6} {"model",6} {"spends",6}  capture");
			var matched = 0;
			foreach (var r in rows.OrderBy(r => r.Level).ThenBy(r => r.Handle))
			{
				var award = (long)r.After - r.Before;
				var model = (long)SkillPointAward.PerLevel;
				if (award == model)
					matched++;
				Console.WriteLine($"  {r.Handle,-10:X8} {Who(r.Handle),-14} {r.Level,3} {r.Frame,7} {r.Before,6} {r.BeforeKind,-5} {r.After,6} {award,6:+#;-#;0} {(award == model ? "=" : $"{model}"),6} {r.Spends,6}  {r.Capture}");
			}

			Console.WriteLine($"\n  {matched} of {rows.Count} measured ding(s) restate exactly SkillPointAward.PerLevel ({SkillPointAward.PerLevel}) over the pool before them;");
			Console.WriteLine($"  {rows.Select(r => r.Handle).Distinct().Count()} character(s), {rows.Select(r => Who(r.Handle)).Distinct().Count()} class label(s), levels {(rows.Count == 0 ? "-" : $"{rows.Min(r => r.Level)}-{rows.Max(r => r.Level)}")}.");

			Console.WriteLine($"\n  dings with no measurable award ({unmeasured.Count}):");
			foreach (var u in unmeasured.OrderBy(u => u.Level))
				Console.WriteLine($"  {u.Handle,-10:X8} {Who(u.Handle),-14} {u.Level,3} {u.Frame,7}  {u.Why}  {u.Capture}");

			Console.WriteLine($"\n  pool changes no ding or spend explains ({other.Count}):");
			foreach (var o in other)
				Console.WriteLine($"  {o.Handle,-10:X8} {Who(o.Handle),-14} {o.Level,3} {o.Frame,7}  {o.From} -> {o.To}  {o.Capture}");

			// The snapshot model: a snapshot's pool is SkillPointAward.Earned at its own level and progress, less what the
			// character has spent. So earned - pool is the running total spent: constant between spends, rising only across
			// one, and never negative. A snapshot that reads more than Earned is a model miss.
			var logins = timeline.Where(t => t.Kind == "login").ToList();
			var over = logins.Where(t => t.Value > t.Earned).ToList();
			var neverSpent = logins.GroupBy(t => t.Handle).Where(g => g.All(t => t.Value == t.Earned)).ToList();
			var falls = new List<string>();
			foreach (var g in logins.GroupBy(t => t.Handle))
			{
				var spentSoFar = 0L;
				foreach (var t in g.OrderBy(t => t.Ticks))
				{
					var spent = (long)t.Earned - t.Value;
					if (spent < spentSoFar)
						falls.Add($"{g.Key:X8} {Who(g.Key)} lvl {t.Level}: spent {spentSoFar} -> {spent}  {t.Capture}");
					spentSoFar = Math.Max(spentSoFar, spent);
				}
			}

			Console.WriteLine($"\n  snapshot pools against SkillPointAward.Earned less spent ({logins.Count} snapshot(s), {logins.Select(t => t.Handle).Distinct().Count()} character(s)):");
			var exact = logins.Where(t => t.Value == t.Earned && t.Earned > 0).ToList();
			Console.WriteLine($"  {logins.Count(t => t.Value == t.Earned)} snapshot(s) equal Earned exactly, {exact.Count} of them with Earned > 0 ({exact.Select(t => t.Handle).Distinct().Count()} character(s),");
			Console.WriteLine($"  levels {string.Join(" ", exact.Select(t => t.Level).Distinct().Order())}); {neverSpent.Count} character(s) equal it on every snapshot (never spent).");
			Console.WriteLine($"  {over.Count} snapshot(s) read MORE than Earned (a model miss):");
			foreach (var t in over)
				Console.WriteLine($"    {t.Handle:X8} {Who(t.Handle)} lvl {t.Level} pool {t.Value} earned {t.Earned}  {t.Capture}");
			Console.WriteLine($"  {falls.Count} time(s) the implied spent total FELL between snapshots (a model miss, or a refund):");
			foreach (var f in falls)
				Console.WriteLine($"    {f}");

			Console.WriteLine("\n  each character's pool in time order (characters with two or more readings; spent = Earned - pool at a snapshot):");
			foreach (var g in timeline.GroupBy(t => t.Handle).Where(g => g.Count() > 1).OrderBy(g => g.Key))
			{
				Console.WriteLine($"  {g.Key:X8} {Who(g.Key)}");
				foreach (var t in g.OrderBy(t => t.Ticks))
					Console.WriteLine($"    {new DateTime(t.Ticks, DateTimeKind.Utc):yyyy-MM-dd HH:mm:ss} {t.Kind,-5} lvl {t.Level,2} pool {t.Value,5}" +
					                  (t.Kind == "login" ? $"  earned {t.Earned,5} spent {(long)t.Earned - t.Value,5} played {t.Played,8}" : "") + $"  {t.Capture}");
			}

			return 0;
		}
	}
}
