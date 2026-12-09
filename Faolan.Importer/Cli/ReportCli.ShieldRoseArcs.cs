using System;
using System.Collections.Generic;
using System.Linq;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.Core.Protobuf;
using Faolan.Importer.Captures;

namespace Faolan.Importer.Cli
{
	// `--report shield-rose-arcs`: which digit of the victim's shield rose a swing direction meets. Every landed player
	// punch names its direction (the result type, 0xC9..0xCD) and lands one rose step of the puncher's rose-neutral
	// value (x1.2 / x1.0 / x0.67 / x0.34 for 0 / 1 / 2 / 3 shields), and the victim's rose is the last CombatShieldIIR
	// sent for it. So each punch states how many shields covered the arc it struck, and each candidate mapping of
	// direction onto the rose's three digits either predicts that count or does not. The evidence behind
	// CombatShieldRose.ArcOf.
	public static partial class ReportCli
	{
		private static void ShieldRoseArcs(IReadOnlyList<NamedCapture> captures)
		{
			// (direction code, rose value, measured shields)
			var hits = new List<(bool NpcActor, uint Direction, uint Rose, int Shields)>();
			foreach (var c in captures)
			{
				var players = new HashSet<uint>();
				foreach (var p in c.Packets)
					if (p is { IsDownload: false, IsIirCarrier: true, SubOpcode: BehaviorControlCenterCodec.Opcode } && p.TryParse(BehaviorControlCenterCodec.Parse, out var up))
						players.Add(up.Actor);

				var level = new Dictionary<uint, uint>();
				var rose = new Dictionary<uint, uint>();
				var punches = new List<(uint Player, uint Level, uint Behavior, uint Damage, uint Outcome, uint Direction, uint Rose)>();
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

					if (p.SubOpcode == NewLevelCodec.Opcode && p.TryParse(NewLevelCodec.Parse, out var ding))
					{
						level[ding.Instance] = ding.NewLevel;
						continue;
					}

					if (p is { SubOpcode: CombatShieldCodec.Opcode } && p.TryParse(CombatShieldCodec.Parse, out var shield))
					{
						rose[shield.Handle] = shield.Value;
						continue;
					}

					if (p is not { IsDownload: true, SubOpcode: BehaviorControlCenterCodec.Opcode }
					    || !p.TryParse(BehaviorControlCenterCodec.Parse, out var bcc)
					    || bcc.BehaviorId is not ((uint)BehaviorId.CombatUnarmed or (uint)BehaviorId.CombatMelee))
						continue;

					AttackResultBlock block;
					try
					{
						block = AttackResultBlockCodec.Parse(bcc.Tail);
					}
					catch
					{
						continue;
					}

					if (block.Results.Count == 0 || block.Results[0].Damage == 0 || !seen.Add(Convert.ToHexString(bcc.Tail) + bcc.Actor))
						continue;

					var r = block.Results[0];
					if (rose.TryGetValue(r.VictimHandle, out var victimRose))
						punches.Add((bcc.Actor, level.GetValueOrDefault(bcc.Actor), bcc.BehaviorId, r.Damage, r.Outcome, r.ResultType, victimRose));
				}

				// The rose-neutral value per puncher level: the unguarded hits over the rose's 1.2.
				foreach (var g in punches.GroupBy(x => (x.Player, x.Level, x.Behavior)))
				{
					var unguarded = g.Where(x => x.Outcome == UnguardedOutcome).Select(x => (double)x.Damage).ToList();
					if (unguarded.Count == 0)
						continue;

					var neutral = Quantile(unguarded, .5) / 1.2;
					foreach (var x in g.Where(x => x.Outcome is 0 or UnguardedOutcome))
					{
						var ratio = x.Damage / neutral;
						int? shields = ratio switch
						{
							> 1.15 and < 1.25 => 0,
							> 0.95 and < 1.05 => 1,
							> 0.62 and < 0.72 => 2,
							> 0.30 and < 0.38 => 3,
							_ => null
						};
						if (shields is { } s)
							hits.Add((!players.Contains(x.Player), x.Direction, x.Rose, s));
					}
				}
			}

			foreach (var npcActor in new[] { false, true })
			{
				var set = hits.Where(h => h.NpcActor == npcActor).ToList();
				Console.WriteLine($"{(npcActor ? "NPC" : "player")} swings with a known victim rose and a clean rose step: {set.Count}");
				var directions = set.Select(h => h.Direction).Distinct().Order().ToList();
				var scores = new List<(string Mapping, int Hits)>();
				foreach (var assignment in Assignments(directions.Count))
				{
					var map = directions.Zip(assignment).ToDictionary(z => z.First, z => z.Second);
					scores.Add((string.Join(" ", directions.Select(d => $"0x{d:X2}->{map[d]}")), set.Count(h => Digit(h.Rose, map[h.Direction]) == h.Shields)));
				}

				Console.WriteLine("  direction -> rose digit (0 = hundreds, 1 = tens, 2 = units): swings predicted");
				foreach (var (mapping, predicted) in scores.OrderByDescending(x => x.Hits).Take(4))
					Console.WriteLine($"    {mapping}   {predicted}/{set.Count}");
				Console.WriteLine();
			}
		}

		private static int Digit(uint rose, int position)
		{
			return position switch
			{
				0 => (int)(rose / 100 % 10),
				1 => (int)(rose / 10 % 10),
				_ => (int)(rose % 10)
			};
		}

		private static IEnumerable<int[]> Assignments(int count)
		{
			if (count == 0)
			{
				yield return [];
				yield break;
			}

			foreach (var rest in Assignments(count - 1))
				for (var digit = 0; digit < 3; digit++)
					yield return [.. rest, digit];
		}
	}
}
