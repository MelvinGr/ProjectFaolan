using System;
using System.Collections.Generic;
using System.Linq;
using Faolan.Core.Constants;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Protobuf;
using Faolan.Importer.Captures;
using Faolan.Importer.Extractors;

namespace Faolan.Importer.Cli
{
	// `--report unarmed-damage`: every landed player punch on its selected target, keyed by the puncher's level at that
	// moment and the victim's level. The evidence behind CombatResolver.ResolveUnarmedDamage.
	//
	// The damage a punch lands is already through the defender's shield rose, so the table reads the rose-neutral
	// value per group: the unguarded hits (outcome 0x16) over the rose's 1.2, beside the one-shield hits (outcome 0)
	// it should equal and the x0.67 / x0.34 steps below it. Outcome 0x8 (a quarter of the rose step) and 0x1 (+3) are
	// separate effects, so neither counts toward the neutral value. Picking the most common hit instead reads the
	// two-shield step on the level-80 group.
	public static partial class ReportCli
	{
		// The result outcome of a hit into an arc with no shield on it: the rose's +20%.
		private const uint UnguardedOutcome = 0x16;

		private static void UnarmedDamage(IReadOnlyList<NamedCapture> captures)
		{
			// Swings with more than one victim, punches against armed swings by the same players: a punch cleaves no
			// one (CombatService.SendUnarmedAttackResponse), and the armed count in the same captures is what makes a
			// zero there a measurement rather than an absence of crowds.
			int punches = 0, punchesWithSecondaries = 0, armedSwings = 0, armedWithSecondaries = 0;
			var rows = new List<(string Capture, uint Player, uint PLevel, uint VLevel, string Victim, uint Damage, uint Outcome, uint ResultType, int Frame)>();
			foreach (var c in captures)
			{
				var npcLevels = new Dictionary<uint, uint>();
				var npcNames = new Dictionary<uint, string>();
				foreach (var e in NpcSpawnExtractor.Extract(c.Packets))
				{
					var body = e.Data is { Length: >= 12 } ? e.Data[(12 + (int)e.Data.ReadU32Be(8))..] : null;
					if (body != null && SpawnBodyReader.TryReadCharacterMessage(body, out var read) && read.Message.Stats is { } st)
					{
						npcLevels[e.Handle] = st.Level;
						npcNames[e.Handle] = e.Name ?? "";
					}
				}

				var players = new HashSet<uint>();
				foreach (var p in c.Packets)
					if (p is { IsDownload: false, IsIirCarrier: true, SubOpcode: BehaviorControlCenterCodec.Opcode } && p.TryParse(BehaviorControlCenterCodec.Parse, out var up))
						players.Add(up.Actor);

				var level = new Dictionary<uint, uint>();
				var seen = new HashSet<string>(StringComparer.Ordinal);
				foreach (var p in c.Packets)
				{
					if (!p.IsIirCarrier)
						continue;

					if (p.SubOpcode == FullPlayerCharacterCodec.Opcode && p.Record.Length >= 12)
					{
						var lvl = SubClassStatBlock.ExtractFromSnapshot(p.Record)?.Find(kv => kv.Id == (uint)CharacterStatId.Level).Value ?? 0;
						if (lvl is > 0 and <= 80)
							level[p.Record.ReadU32Be(8)] = lvl;
						continue;
					}

					// A ding: the player's own level moves on NewLevelIIR, which no StatIIR repeats.
					if (p.SubOpcode == NewLevelCodec.Opcode && p.TryParse(NewLevelCodec.Parse, out var ding))
					{
						if (ding.NewLevel is > 0 and <= 80)
							level[ding.Instance] = ding.NewLevel;
						continue;
					}

					if (p.SubOpcode == StatCodec.Opcode && p.TryParse(StatCodec.Parse, out var stat))
					{
						if (stat.StatId == (uint)CharacterStatId.Level && stat.Value is > 0 and <= 80)
							(npcLevels.ContainsKey(stat.Handle) ? npcLevels : level)[stat.Handle] = stat.Value;
						continue;
					}

					if (p.SubOpcode == StatUpdateCodec.Opcode && p.Body.Length >= 29)
					{
						var handle = p.Body.ReadU32Be(12);
						for (var k = 0; k < p.Body[20] && 21 + k * 8 + 8 <= p.Body.Length; k++)
							if (p.Body.ReadU32Be(21 + k * 8) == (uint)CharacterStatId.Level)
							{
								var lvl = p.Body.ReadU32Be(21 + k * 8 + 4);
								if (lvl is > 0 and <= 80)
									(npcLevels.ContainsKey(handle) ? npcLevels : level)[handle] = lvl;
							}
						continue;
					}

					if (p is not { IsDownload: true, SubOpcode: BehaviorControlCenterCodec.Opcode }
					    || !p.TryParse(BehaviorControlCenterCodec.Parse, out var bcc)
					    || !players.Contains(bcc.Actor))
						continue;

					if (bcc.BehaviorId == (uint)BehaviorId.CombatMelee)
					{
						try
						{
							var armed = AttackResultBlockCodec.Parse(bcc.Tail);
							if (armed.Results.Count > 0)
							{
								armedSwings++;
								if (armed.Results.Count > 1)
									armedWithSecondaries++;
							}
						}
						catch
						{
							// an unparsed block counts toward neither total
						}

						continue;
					}

					if (bcc.BehaviorId != (uint)BehaviorId.CombatUnarmed)
						continue;

					AttackResultBlock block;
					uint selected;
					try
					{
						block = AttackResultBlockCodec.Parse(bcc.Tail);
						selected = bcc.Args.FromProtobuf<CommandMessage>().Target?.Instance ?? 0;
					}
					catch
					{
						continue;
					}

					if (block.Results.Count > 0)
					{
						punches++;
						if (block.Results.Count > 1)
							punchesWithSecondaries++;
					}

					if (block.Results.Count == 0 || block.Results[0].VictimHandle != selected || block.Results[0].Damage == 0)
						continue;

					if (!seen.Add(Convert.ToHexString(bcc.Tail) + bcc.Actor))
						continue;

					var r = block.Results[0];
					rows.Add((c.Name, bcc.Actor, level.GetValueOrDefault(bcc.Actor), npcLevels.GetValueOrDefault(r.VictimHandle),
						npcNames.GetValueOrDefault(r.VictimHandle, $"0x{r.VictimHandle:X}"), r.Damage, r.Outcome, r.ResultType, p.Frame));
				}
			}

			Console.WriteLine("player punches on the selected target, by puncher level and victim level (displayed = wire / 100)");
			Console.WriteLine("capture                        player      plvl vlvl victim                     n    min    med    max  unguarded/1.2  steps (hit / neutral)");
			foreach (var g in rows.GroupBy(r => (r.Capture, r.Player, r.PLevel, r.VLevel, r.Victim)).OrderBy(g => g.Key.Capture).ThenBy(g => g.Key.Player).ThenBy(g => g.Key.PLevel).ThenBy(g => g.Key.VLevel))
			{
				var d = g.Select(r => r.Damage / 100.0).ToList();
				var unguarded = g.Where(r => r.Outcome == UnguardedOutcome).Select(r => r.Damage / 100.0).ToList();
				var neutral = unguarded.Count == 0 ? double.NaN : Quantile(unguarded, .5) / 1.2;
				var steps = g.Where(r => r.Outcome is 0 or UnguardedOutcome).GroupBy(r => Math.Round(r.Damage / 100.0 / neutral, 2))
					.OrderByDescending(s => s.Key).Select(s => $"{s.Key:0.00}x{s.Count()}");
				Console.WriteLine($"{g.Key.Capture,-30} 0x{g.Key.Player:X8} {g.Key.PLevel,4} {g.Key.VLevel,4} {g.Key.Victim,-24} {d.Count,4} {d.Min(),6:0.00} {Quantile(d, .5),6:0.00} {d.Max(),6:0.00}  {neutral,13:0.00}  {string.Join(" ", steps)}");
			}

			Console.WriteLine();
			Console.WriteLine($"landed punches: {punches}, with a secondary victim: {punchesWithSecondaries}; the same players' armed swings: {armedSwings}, with a secondary: {armedWithSecondaries}");
			Console.WriteLine();
			Console.WriteLine("result codes on punches (Outcome, ResultType): count");
			foreach (var g in rows.GroupBy(r => (r.Outcome, r.ResultType)).OrderByDescending(g => g.Count()))
				Console.WriteLine($"  0x{g.Key.Outcome:X} 0x{g.Key.ResultType:X}: {g.Count()}");

		}
	}
}
