using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.Importer.Captures;
using Faolan.Importer.Extractors;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Importer.Cli
{
	// `--report kill-xp`: what a kill pays into the character's ordinary experience, measured off the wire.
	//
	// Retail restates the running total `Exp` (0x034) in a `StatIIR` on every gain, so each push's delta against the
	// previous one is the amount granted. A kill's push sits beside the dying creature's LimboDeath behaviour; a push
	// with no death near it is a quest turn-in, an exploration grant or a ding restatement and stays out of the table.
	// The mob's level is read off its own spawn record on the wire, never off NpcSpawns (see --report aa-xp).
	public static partial class ReportCli
	{
		private const uint ExpStat = (uint)CharacterStatId.Exp;

		// How near a push has to be to a death to be called its kill's. Kills in these captures are seconds (hundreds
		// of packets) apart, a kill's own burst is a few dozen.
		private const int KillXpWindow = 30;

		private static async Task KillXp(IReadOnlyList<NamedCapture> captures)
		{
			Console.WriteLine("=== what a kill pays into ordinary experience ===\n");

			Dictionary<string, (uint? Type, uint? Flags)> byName;
			await using (var db = OpenDb())
			{
				byName = (await db.NpcTemplates.AsNoTracking()
						.Join(db.NpcStatCores.AsNoTracking(), t => t.TemplateId, c => c.NpcTemplateId, (t, c) => new { t.Name, c.NpcType, c.NpcFlags })
						.ToListAsync())
					.GroupBy(x => x.Name)
					.ToDictionary(g => g.Key, g => (g.First().NpcType, g.First().NpcFlags));
			}

			var kills = new List<(string Capture, uint PlayerLevel, uint MobLevel, string Mob, long Amount, int Distance, bool ByPlayer)>();
			var unpaired = new List<(string Capture, uint PlayerLevel, long Amount)>();
			var unreadable = 0;
			var csv = new List<string> { "capture	index	player	mob	amount	chain	name	type	flags	byPlayer	nearStats" };

			foreach (var capture in captures)
			{
				var playerHandles = new HashSet<uint>();
				var playerLevel = 0u;
				var mobLevel = new Dictionary<uint, uint>();
				var mobName = new Dictionary<uint, string>();
				foreach (var e in NpcSpawnExtractor.Extract(capture.Packets))
				{
					var spawnBody = e.Data is { Length: >= 12 } ? e.Data[(12 + (int)e.Data.ReadU32Be(8))..] : null;
					if (spawnBody != null && SpawnBodyReader.TryReadCharacterMessage(spawnBody, out var read) && read.Message.Stats is { } st)
						mobLevel[e.Handle] = st.Level;
					if (!string.IsNullOrEmpty(e.Name))
						mobName[e.Handle] = e.Name;
				}

				var deaths = new List<(int Index, uint Actor)>();
				var pushes = new List<(int Index, uint PlayerLevel, long Delta, uint Chain)>();
				var damagedByPlayer = new HashSet<uint>();
				var lastExp = (uint?)null;
				var chain = 0u;
				var statPushes = new List<(int Index, uint Stat, uint Value)>();

				for (var i = 0; i < capture.Packets.Count; i++)
				{
					var p = capture.Packets[i];
					if (p is not { IsIirCarrier: true })
						continue;

					if (p.SubOpcode == FullPlayerCharacterCodec.Opcode && p.Record.Length >= 12)
					{
						playerHandles.Add(p.Record.ReadU32Be(8));
						var sheet = SubClassStatBlock.ExtractFromSnapshot(p.Record);
						var lvl = sheet?.Find(kv => kv.Id == (uint)CharacterStatId.Level).Value ?? 0;
						if (lvl is > 0 and <= 80)
							playerLevel = lvl;
						var exp = sheet?.Find(kv => kv.Id == ExpStat).Value;
						if (exp is > 0)
							lastExp = exp;
					}
					else if (p.SubOpcode == NewLevelCodec.Opcode && p.TryParse(NewLevelCodec.Parse, out var ding) && ding.NewLevel is > 0 and <= 80)
						playerLevel = ding.NewLevel;
					else if (p.SubOpcode == ChainKillCodec.Opcode && p.TryParse(ChainKillCodec.Parse, out var ck) && playerHandles.Contains(ck.Handle))
						chain = ck.Count;
					else if (p.SubOpcode == StatCodec.Opcode && p.TryParse(StatCodec.Parse, out var stat) && playerHandles.Contains(stat.Handle))
					{
						statPushes.Add((i, stat.StatId, stat.Value));
						if (stat.StatId == (uint)CharacterStatId.Level && stat.Value is > 0 and <= 80)
							playerLevel = stat.Value;
						else if (stat.StatId == ExpStat)
						{
							if (lastExp is { } prev && stat.Value > prev)
								pushes.Add((i, playerLevel, stat.Value - prev, chain));
							lastExp = stat.Value;
						}
					}
					else if (p.SubOpcode == BehaviorControlCenterCodec.Opcode && p.TryParse(BehaviorControlCenterCodec.Parse, out var bcc)
					         && bcc is { Seq: AaDeathSeq, BehaviorId: AaDeathBehaviorId })
					{
						if (!deaths.Any(d => d.Actor == bcc.Actor && i - d.Index < 50))
							deaths.Add((i, bcc.Actor));
					}
					else if (p is { IsDownload: true } && p.SubOpcode == DamageResultCodec.Opcode && p.Body.Length > 4)
					{
						try
						{
							var swing = DamageResultCodec.Parse(p.Body.AsSpan(4));
							if (playerHandles.Contains(swing.Attacker))
								damagedByPlayer.Add(swing.Target);
						}
						catch (CodecParseException)
						{
							unreadable++;
						}
					}
					else if (p is { IsDownload: true } && p.SubOpcode == StatDamageCodec.Opcode && p.Body.Length > 4)
					{
						try
						{
							var hit = StatDamageCodec.Parse(p.Body.AsSpan(4));
							if (playerHandles.Contains(hit.Caster))
								damagedByPlayer.Add(hit.Handle);
						}
						catch (CodecParseException)
						{
							unreadable++;
						}
					}
				}

				var claimed = new HashSet<int>();
				foreach (var push in pushes)
				{
					var death = deaths.Where(d => Math.Abs(d.Index - push.Index) <= KillXpWindow && !claimed.Contains(d.Index))
						.OrderBy(d => Math.Abs(d.Index - push.Index)).FirstOrDefault();
					if (death.Actor == 0 || !mobLevel.ContainsKey(death.Actor))
					{
						unpaired.Add((capture.Name, push.PlayerLevel, push.Delta));
						continue;
					}

					claimed.Add(death.Index);
					var near = statPushes.Where(s => Math.Abs(s.Index - push.Index) <= 3 && s.Stat is not ExpStat and not 19 and not 27)
						.Select(s => $"{s.Stat}={s.Value}");
					csv.Add($"{capture.Name}	{push.Index}	{push.PlayerLevel}	{mobLevel[death.Actor]}	{push.Delta}	{push.Chain}	"
					        + $"{mobName.GetValueOrDefault(death.Actor)}	{byName.GetValueOrDefault(mobName.GetValueOrDefault(death.Actor, "")).Type}	"
					        + $"{byName.GetValueOrDefault(mobName.GetValueOrDefault(death.Actor, "")).Flags}	{damagedByPlayer.Contains(death.Actor)}	{string.Join(" ", near)}");
					kills.Add((capture.Name, push.PlayerLevel, mobLevel[death.Actor], mobName.GetValueOrDefault(death.Actor, $"handle {death.Actor:X8}"),
						push.Delta, push.Index - death.Index, damagedByPlayer.Contains(death.Actor)));
				}
			}

			var csvPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "kill-xp.tsv");
			System.IO.File.WriteAllLines(csvPath, csv);
			Console.WriteLine($"  per-kill rows: {csvPath}");
			Console.WriteLine($"  {kills.Count} kill grant(s), {unpaired.Count} push(es) with no death within +/-{KillXpWindow} packets.");
			// A damage record that fails to parse drops out of the damaged-by-player column; the count shows whether any did.
			Console.WriteLine($"  {unreadable} damage record(s) the codecs could not read.\n");
			if (kills.Count == 0)
				return;

			Console.WriteLine("--- by player level, mob level and template words (amounts seen, count) ---");
			Console.WriteLine($"  {"pLvl",4} {"mLvl",4} {"gap",4} {"type",5} {"flags",10}  amounts");
			foreach (var g in kills.GroupBy(k =>
					 {
						 var t = byName.GetValueOrDefault(k.Mob);
						 return (k.PlayerLevel, k.MobLevel, t.Type, Flags: t.Flags ?? 0);
					 })
					 .OrderBy(g => g.Key.PlayerLevel).ThenBy(g => g.Key.MobLevel).ThenBy(g => g.Key.Type))
			{
				var amounts = g.GroupBy(k => k.Amount).OrderBy(a => a.Key).Select(a => $"{a.Key}x{a.Count()}");
				Console.WriteLine($"  {g.Key.PlayerLevel,4} {g.Key.MobLevel,4} {(int)g.Key.MobLevel - (int)g.Key.PlayerLevel,4} {(g.Key.Type?.ToString() ?? "-"),5} "
				                  + $"{$"0x{g.Key.Flags:X}",10}  {string.Join(" ", amounts)}   [{string.Join(", ", g.Select(k => k.Mob).Distinct().Take(3))}]");
			}

			Console.WriteLine();
			Console.WriteLine("--- push-to-death distance (positive = the push follows the death) ---");
			Console.WriteLine($"  {Percentiles(kills.Select(k => k.Distance).ToList())}");
			Console.WriteLine($"  kills the player damaged: {kills.Count(k => k.ByPlayer)} of {kills.Count}");

			Console.WriteLine();
			Console.WriteLine("--- unpaired pushes (quests, exploration, ...) by amount ---");
			foreach (var g in unpaired.GroupBy(u => u.Amount).OrderByDescending(g => g.Count()).Take(25))
				Console.WriteLine($"  {g.Key,8}  x{g.Count(),3}  at player level(s) {string.Join(",", g.Select(u => u.PlayerLevel).Distinct().OrderBy(l => l))}");
		}
	}
}
