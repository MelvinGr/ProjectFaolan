using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.Core.Protobuf;
using Faolan.GameServer.Combat;
using Faolan.Importer.Captures;
using Faolan.Importer.Extractors;

namespace Faolan.Importer.Cli
{
	// `--report fatality-rate`: how often a retail killing blow is a fatality, split by what the blow was.
	//
	// The chance is only meaningful per opportunity, and the opportunity is not every kill: a melee fatality is named
	// in the killing combo finisher's ack (BehaviorAcks.FatalityMark), so a plain swing that kills can never be one.
	// So every NPC death the capturing player dealt the last blow to is classified by that blow - a combo finisher,
	// an earlier combo step, a plain swing (melee, ranged or unarmed), or a spell (StatDamage with the player as
	// caster) - and each fatality burst (FatalityService.FatalityBuffA on the player) is paired with the death nearest
	// it. Deaths whose last seen blow is someone else's (a pet, a guard, another player) are counted apart.
	//
	// Its last table runs this server's roll over the same kills - FatalityService.MeleeChancePercent on a finisher kill,
	// SpellChancePercent on a spell kill, nothing on any other - and sets the expected count
	// beside the observed one.
	//
	// The captures are streamed one at a time; the corpus does not fit in memory as a whole.
	public static partial class ReportCli
	{
		private enum KillBlow
		{
			Finisher,
			ComboStep,
			Plain,
			Ranged,
			Unarmed,
			Spell,
			Other
		}

		private sealed record FatalityKill(string Capture, uint KillerLevel, int VictimLevel, KillBlow Blow, bool Fatal, bool Executed, uint Spell);

		private static Task<int> FatalityRate(string capturesDir)
		{
			Dictionary<uint, int> stepCounts;
			using (var db = OpenDb())
				stepCounts = db.Combos.Select(c => new { c.Id, c.Actions }).ToList()
					.ToDictionary(c => c.Id, c => ComboActionParser.TryParse(c.Actions, out var seq) ? seq.Count : 0);

			var kills = new List<FatalityKill>();
			int unpairedFatalities = 0, totalFatalities = 0, executionsWithoutFinisher = 0;
			var files = Directory.EnumerateFiles(capturesDir, "*.tshark.json").Order().ToList();
			foreach (var file in files)
			{
				var name = Path.GetFileName(file)[..^".tshark.json".Length];
				List<CapturedPacket> packets;
				try
				{
					packets = TsharkCaptureReader.Read(file);
				}
				catch (Exception e)
				{
					Console.Error.WriteLine($"  skipped {name}: {e.Message}");
					continue;
				}

				FatalityStatsOf(name, packets);
				var (captureKills, fatalities, unpaired, odd) = FatalityKillsOf(name, packets, stepCounts);
				kills.AddRange(captureKills);
				totalFatalities += fatalities;
				unpairedFatalities += unpaired;
				executionsWithoutFinisher += odd;
			}

			Console.WriteLine($"=== fatality rate over {files.Count} capture(s) ===");
			Console.WriteLine($"  fatality bursts on the capturing player: {totalFatalities}, paired with a death: {totalFatalities - unpairedFatalities}, unpaired: {unpairedFatalities}");
			Console.WriteLine($"  melee executions whose killing ack is not a combo finisher: {executionsWithoutFinisher}");
			Console.WriteLine();

			Console.WriteLine("by the killing blow (every NPC death the player landed the last seen blow on; Other = someone else's blow):");
			Console.WriteLine($"  {"blow",-10} {"kills",6} {"fatal",6} {"rate",7}   95% CI");
			foreach (var g in kills.GroupBy(k => k.Blow).OrderBy(g => g.Key))
				Console.WriteLine($"  {g.Key,-10} {g.Count(),6} {g.Count(k => k.Fatal),6} {FatalPct(g.Count(k => k.Fatal), g.Count()),7}   {Wilson(g.Count(k => k.Fatal), g.Count())}");
			Console.WriteLine();

			foreach (var (title, blows) in new[]
			         {
				         ("combo-finisher kills (the only melee kill retail executes)", new[] { KillBlow.Finisher }),
				         ("spell kills", new[] { KillBlow.Spell }),
				         ("finisher + spell kills (every kill our server rolls on)", new[] { KillBlow.Finisher, KillBlow.Spell })
			         })
			{
				var set = kills.Where(k => blows.Contains(k.Blow)).ToList();
				Console.WriteLine($"{title}, by killer level and level gap (killer minus victim; ? = victim level unknown):");
				Console.WriteLine($"  {"killer",-8} {"gap<=0",14} {"gap 1-3",14} {"gap 4-6",14} {"gap 7+",14} {"gap ?",14} {"all",14}");
				foreach (var band in LevelBands)
				{
					var inBand = set.Where(k => k.KillerLevel >= band.Lo && k.KillerLevel <= band.Hi).ToList();
					if (inBand.Count == 0)
						continue;
					Console.WriteLine($"  {band.Name,-8} {Cell(inBand, k => k.VictimLevel >= 0 && k.KillerLevel - k.VictimLevel <= 0),14} "
					                  + $"{Cell(inBand, k => k.VictimLevel >= 0 && k.KillerLevel - k.VictimLevel is >= 1 and <= 3),14} "
					                  + $"{Cell(inBand, k => k.VictimLevel >= 0 && k.KillerLevel - k.VictimLevel is >= 4 and <= 6),14} "
					                  + $"{Cell(inBand, k => k.VictimLevel >= 0 && k.KillerLevel - k.VictimLevel >= 7),14} "
					                  + $"{Cell(inBand, k => k.VictimLevel < 0),14} {Cell(inBand, _ => true),14}");
				}
				Console.WriteLine();
			}

			Console.WriteLine("per capture (finisher kills / fatal, spell kills / fatal, plain-swing kills / fatal, other / fatal; killer levels):");
			foreach (var g in kills.GroupBy(k => k.Capture))
			{
				string Of(KillBlow b) => $"{g.Count(k => k.Blow == b)}/{g.Count(k => k.Blow == b && k.Fatal)}";
				var plain = g.Where(k => k.Blow is KillBlow.Plain or KillBlow.ComboStep or KillBlow.Ranged or KillBlow.Unarmed).ToList();
				Console.WriteLine($"  {(g.Key.Length > 56 ? g.Key[..56] : g.Key),-56} fin {Of(KillBlow.Finisher),-7} spl {Of(KillBlow.Spell),-7} "
				                  + $"pln {plain.Count}/{plain.Count(k => k.Fatal),-4} oth {Of(KillBlow.Other),-7} lvl {g.Min(k => k.KillerLevel)}-{g.Max(k => k.KillerLevel)}");
			}
			Console.WriteLine();

			Console.WriteLine("level gap over every killer level (killer minus victim):");
			Console.WriteLine($"  {"blow",-10} {"gap<=0",14} {"gap 1-3",14} {"gap 4-6",14} {"gap 7+",14}");
			foreach (var blow in new[] { KillBlow.Finisher, KillBlow.Spell })
			{
				var set = kills.Where(k => k.Blow == blow && k.VictimLevel >= 0 && k.KillerLevel > 0).ToList();
				Console.WriteLine($"  {blow,-10} {Cell(set, k => k.KillerLevel - k.VictimLevel <= 0),14} {Cell(set, k => k.KillerLevel - k.VictimLevel is >= 1 and <= 3),14} "
				                  + $"{Cell(set, k => k.KillerLevel - k.VictimLevel is >= 4 and <= 6),14} {Cell(set, k => k.KillerLevel - k.VictimLevel >= 7),14}");
			}
			Console.WriteLine();

			Console.WriteLine("spell kills by the killing spell (5+ kills):");
			foreach (var g in kills.Where(k => k.Blow == KillBlow.Spell).GroupBy(k => k.Spell).Where(g => g.Count() >= 5).OrderByDescending(g => g.Count()))
				Console.WriteLine($"  {g.Key,9} {g.Count(k => k.Fatal),4}/{g.Count(),-4} {FatalPct(g.Count(k => k.Fatal), g.Count()),6}   {Wilson(g.Count(k => k.Fatal), g.Count())}");
			Console.WriteLine();

			// This server's roll, over the same kills.
			Console.WriteLine("this server's roll (FatalityService.MeleeChancePercent / SpellChancePercent) over the same kills - expected vs observed:");
			Console.WriteLine($"  {"set",-34} {"kills",6} {"observed",9} {"expected",9} {"z",6}");
			foreach (var (title, filter) in new (string, Func<FatalityKill, bool>)[]
			         {
				         ("finisher kills", k => k.Blow == KillBlow.Finisher),
				         ("spell kills", k => k.Blow == KillBlow.Spell),
				         ("finisher kills, killer 1-29", k => k.Blow == KillBlow.Finisher && k.KillerLevel < 30),
				         ("spell kills, killer 1-29", k => k.Blow == KillBlow.Spell && k.KillerLevel < 30),
				         ("finisher+spell, killer 80", k => k.Blow is KillBlow.Finisher or KillBlow.Spell && k.KillerLevel >= 80),
				         ("all kills (plain, pet = 0%)", _ => true)
			         })
			{
				var set = kills.Where(filter).ToList();
				var probs = set.Select(k => k.Blow switch
				{
					KillBlow.Finisher => FatalityService.MeleeChancePercent / 100.0,
					KillBlow.Spell => FatalityService.SpellChancePercent / 100.0,
					_ => 0.0
				}).ToList();
				var expected = probs.Sum();
				var variance = probs.Sum(p => p * (1 - p));
				var observed = set.Count(k => k.Fatal);
				var z = variance > 0 ? (observed - expected) / Math.Sqrt(variance) : 0;
				Console.WriteLine($"  {title,-34} {set.Count,6} {observed,9} {expected,9:0.0} {z,6:0.0}");
			}

			return Task.FromResult(0);
		}

		// The client's own fatality-chance stats as retail states them to the player: the snapshot's sheet and any later
		// push. 0x177 FatalityChance renders raw, 0x17C SpellFatalityChance is a x100 percent, 0x1DB is the rating.
		private static readonly uint[] FatalityStatIds = [(uint)CharacterStatId.FatalityChance, (uint)CharacterStatId.SpellFatalityChance, (uint)CharacterStatId.FatalityRating];

		private static void FatalityStatsOf(string name, List<CapturedPacket> packets)
		{
			var seen = new SortedSet<string>(StringComparer.Ordinal);
			foreach (var p in packets)
			{
				if (!p.IsIirCarrier)
					continue;
				if (p.SubOpcode == FullPlayerCharacterCodec.Opcode && p.Record.Length >= 12)
				{
					var sheet = SubClassStatBlock.ExtractFromSnapshot(p.Record);
					if (sheet == null)
						continue;
					var lvl = sheet.Find(kv => kv.Id == (uint)CharacterStatId.Level).Value;
					foreach (var (id, value) in sheet.Where(kv => FatalityStatIds.Contains(kv.Id)))
						seen.Add($"snap L{lvl} 0x{id:X}={value}");
				}
				else if (p.SubOpcode == StatCodec.Opcode && p.TryParse(StatCodec.Parse, out var stat) && FatalityStatIds.Contains(stat.StatId))
				{
					seen.Add($"push 0x{stat.StatId:X}={stat.Value}");
				}
			}

			if (seen.Count > 0)
				Console.WriteLine($"  [stats] {name}: {string.Join(", ", seen)}");
		}

		private static readonly (string Name, uint Lo, uint Hi)[] LevelBands =
		[
			("1-4", 1, 4), ("5-9", 5, 9), ("10-19", 10, 19), ("20-29", 20, 29), ("30-39", 30, 39), ("40-79", 40, 79), ("80", 80, 80)
		];

		private static string Cell(List<FatalityKill> set, Func<FatalityKill, bool> filter)
		{
			var s = set.Where(filter).ToList();
			return s.Count == 0 ? "-" : $"{s.Count(k => k.Fatal)}/{s.Count} {FatalPct(s.Count(k => k.Fatal), s.Count)}";
		}

		private static string FatalPct(int n, int d)
		{
			return d == 0 ? "-" : $"{100.0 * n / d:0.#}%";
		}

		// Wilson score interval, 95%.
		private static string Wilson(int n, int d)
		{
			if (d == 0)
				return "-";
			const double z = 1.96;
			var p = (double)n / d;
			var denom = 1 + z * z / d;
			var centre = (p + z * z / (2 * d)) / denom;
			var half = z * Math.Sqrt(p * (1 - p) / d + z * z / (4.0 * d * d)) / denom;
			return $"{100 * (centre - half):0.0}-{100 * (centre + half):0.0}%";
		}

		private static (List<FatalityKill> Kills, int Fatalities, int Unpaired, int ExecutionsWithoutFinisher) FatalityKillsOf(
			string name, List<CapturedPacket> packets, Dictionary<uint, int> stepCounts)
		{
			// The capturing player: the actor of every c2s behaviour request, plus the full snapshot's handle.
			var players = new HashSet<uint>();
			foreach (var p in packets)
			{
				if (p is { IsDownload: false, IsIirCarrier: true, SubOpcode: BehaviorControlCenterCodec.Opcode } && p.TryParse(BehaviorControlCenterCodec.Parse, out var up))
					players.Add(up.Actor);
				else if (p is { IsIirCarrier: true, SubOpcode: FullPlayerCharacterCodec.Opcode } && p.Record.Length >= 12)
					players.Add(p.Record.ReadU32Be(8));
			}

			var npcLevel = new Dictionary<uint, uint>();
			foreach (var e in NpcSpawnExtractor.Extract(packets))
			{
				var spawnBody = e.Data is { Length: >= 12 } ? e.Data[(12 + (int)e.Data.ReadU32Be(8))..] : null;
				if (spawnBody != null && SpawnBodyReader.TryReadCharacterMessage(spawnBody, out var read) && read.Message.Stats is { } st)
					npcLevel[e.Handle] = st.Level;
			}

			var level = 0u;
			var deaths = new List<(int Index, uint Victim, uint KillerLevel)>();
			// Per victim, every blow on it in order: (index, attacker is the player, kind, spell, executed).
			var blows = new Dictionary<uint, List<(int Index, bool ByPlayer, KillBlow Kind, uint Spell, bool Executed)>>();
			var fatalities = new List<int>();
			var recentAcks = new Dictionary<string, int>(StringComparer.Ordinal);

			void Blow(uint victim, int index, bool byPlayer, KillBlow kind, uint spell = 0, bool executed = false)
			{
				(blows.TryGetValue(victim, out var l) ? l : blows[victim] = []).Add((index, byPlayer, kind, spell, executed));
			}

			for (var i = 0; i < packets.Count; i++)
			{
				var p = packets[i];
				if (!p.IsIirCarrier)
					continue;

				if (p.SubOpcode == FullPlayerCharacterCodec.Opcode && p.Record.Length >= 12)
				{
					var lvl = SubClassStatBlock.ExtractFromSnapshot(p.Record)?.Find(kv => kv.Id == (uint)CharacterStatId.Level).Value ?? 0;
					if (lvl is > 0 and <= 80)
						level = lvl;
				}
				else if (p.SubOpcode == NewLevelCodec.Opcode && p.TryParse(NewLevelCodec.Parse, out var ding) && players.Contains(ding.Instance) && ding.NewLevel is > 0 and <= 80)
				{
					level = ding.NewLevel;
				}
				else if (p.SubOpcode == StatCodec.Opcode && p.TryParse(StatCodec.Parse, out var stat))
				{
					if (stat.StatId == (uint)CharacterStatId.Level && players.Contains(stat.Handle) && stat.Value is > 0 and <= 80)
						level = stat.Value;
				}
				else if (p.SubOpcode == BehaviorControlCenterCodec.Opcode && p.TryParse(BehaviorControlCenterCodec.Parse, out var bcc))
				{
					if (bcc is { Seq: DailyDeathSeq, BehaviorId: DailyDeathBehaviorId } && !players.Contains(bcc.Actor))
					{
						if (!deaths.Any(d => d.Victim == bcc.Actor && i - d.Index < 50))
							deaths.Add((i, bcc.Actor, level));
						continue;
					}

					if (!p.IsDownload || !players.Contains(bcc.Actor)
					                  || bcc.BehaviorId is not ((uint)BehaviorId.CombatMelee or (uint)BehaviorId.CombatRanged or (uint)BehaviorId.CombatUnarmed))
						continue;

					AttackResultBlock block;
					CommandMessage args;
					try
					{
						block = AttackResultBlockCodec.Parse(bcc.Tail);
						args = bcc.Args.FromProtobuf<CommandMessage>();
					}
					catch
					{
						continue;
					}

					// One ack can be carried twice; count it once.
					var key = Convert.ToHexString(bcc.Tail) + bcc.Actor;
					if (recentAcks.TryGetValue(key, out var seenAt) && i - seenAt < 20)
						continue;
					recentAcks[key] = i;

					var kind = bcc.BehaviorId == (uint)BehaviorId.CombatRanged ? KillBlow.Ranged
						: bcc.BehaviorId == (uint)BehaviorId.CombatUnarmed ? KillBlow.Unarmed
						: args.ComboId == 0 ? KillBlow.Plain
						: stepCounts.GetValueOrDefault(args.ComboId) is var n and > 0 && args.ComboAttackNum == n - 1 ? KillBlow.Finisher
						: stepCounts.GetValueOrDefault(args.ComboId) > 0 ? KillBlow.ComboStep
						: KillBlow.Finisher; // a combo with no key sequence is a one-key combo: its only swing is its finisher
					// A ranged combo's finisher is still a combo finisher for the roll.
					if (kind == KillBlow.Ranged && args.ComboId != 0
					                            && (stepCounts.GetValueOrDefault(args.ComboId) is not (var rn and > 0) || args.ComboAttackNum == rn - 1))
						kind = KillBlow.Finisher;
					var executed = block.Middle.Count > 6 && block.Middle[6] != 0;
					for (var r = 0; r < block.Results.Count; r++)
						if (block.Results[r].Damage > 0 || (executed && r == 0))
							Blow(block.Results[r].VictimHandle, i, true, kind, 0, executed && r == 0);
				}
				else if (p.SubOpcode == MagicBuffCodec.Opcode && p.TryParse(MagicBuffCodec.Parse, out var buff)
				         && buff.Form == MagicBuffIds.FormApply && buff.SpellBaseId == FatalityService.FatalityBuffA && players.Contains(buff.ApplyTo))
				{
					fatalities.Add(i);
				}
				else if (p is { IsDownload: true } && p.SubOpcode == StatDamageCodec.Opcode && p.Body.Length > 4)
				{
					try
					{
						var cast = StatDamageCodec.Parse(p.Body.AsSpan(4));
						if (cast.Caster != 0 && cast.Handle != cast.Caster && !players.Contains(cast.Handle))
							Blow(cast.Handle, i, players.Contains(cast.Caster), players.Contains(cast.Caster) ? KillBlow.Spell : KillBlow.Other, cast.SpellBaseId);
					}
					catch
					{
						// truncated
					}
				}
				else if (p is { IsDownload: true } && p.SubOpcode == DamageResultCodec.Opcode && p.Body.Length > 4)
				{
					try
					{
						var hit = DamageResultCodec.Parse(p.Body.AsSpan(4));
						// A player's own melee hit is already its ack; a DamageResult names only someone else's blow here.
						if (!players.Contains(hit.Attacker) && !players.Contains(hit.Target))
							Blow(hit.Target, i, false, KillBlow.Other);
					}
					catch
					{
						// truncated
					}
				}
			}

			// Pair each fatality burst with the nearest unpaired death: the burst lands within a few dozen packets of
			// the victim's death behaviour (before it on a spell kill, after the LimboDeath on an execution).
			var fatalDeath = new HashSet<int>();
			var unpaired = 0;
			foreach (var f in fatalities)
			{
				var pick = deaths.Where(d => !fatalDeath.Contains(d.Index) && Math.Abs(d.Index - f) <= 60)
					.OrderBy(d => Math.Abs(d.Index - f)).Select(d => (int?)d.Index).FirstOrDefault();
				if (pick is { } chosen)
					fatalDeath.Add(chosen);
				else
					unpaired++;
			}

			var kills = new List<FatalityKill>();
			var odd = 0;
			foreach (var (index, victim, killerLevel) in deaths)
			{
				var fight = (blows.GetValueOrDefault(victim) ?? []).Where(b => b.Index <= index + 5).ToList();
				if (fight.Count == 0)
					continue;

				// An execution's ack is the killing blow, even when a dot or a pet ticks in before the death lands.
				var exec = fight.LastOrDefault(b => b.Executed);
				var last = exec.Executed && index - exec.Index < 400 ? exec : fight[^1];
				var kind = last.ByPlayer ? last.Kind : KillBlow.Other;
				if (last.Executed && kind != KillBlow.Finisher)
					odd++;
				kills.Add(new FatalityKill(name, killerLevel, npcLevel.TryGetValue(victim, out var vl) ? (int)vl : -1, kind,
					fatalDeath.Contains(index), last.Executed, last.Spell));
			}

			return (kills, fatalities.Count, unpaired, odd);
		}
	}
}
