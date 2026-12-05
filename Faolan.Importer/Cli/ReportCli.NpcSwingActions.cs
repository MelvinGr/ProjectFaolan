using System;
using System.Collections.Generic;
using System.Linq;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Protobuf;
using Faolan.Importer.Captures;
using Faolan.Importer.Extractors;

namespace Faolan.Importer.Cli
{
	// `--report npc-swing-actions`: per NPC name, the attack behaviour and bcc_action_id (the animation) of every
	// captured s2c swing, and the death animation of every captured death record. This is the scan NpcSwing's
	// per-body families are read from: the client plays only an action id from a family the creature's skeleton has,
	// so a crocodile sent the ape's family stands still. `--report-arg <substring>` limits it to matching names.
	public static partial class ReportCli
	{
		private static void NpcSwingActions(IReadOnlyList<NamedCapture> captures, string? nameFilter)
		{
			var swings = new SortedDictionary<string, Dictionary<(uint Behavior, uint Action), int>>(StringComparer.Ordinal);
			var deaths = new SortedDictionary<string, Dictionary<uint, int>>(StringComparer.Ordinal);
			var directions = new SortedDictionary<string, int>(StringComparer.Ordinal);

			foreach (var c in captures)
			{
				// A handle is only unique within one session, so resolve actors against this capture's own spawns.
				var actors = new Dictionary<uint, string>();
				foreach (var e in NpcSpawnExtractor.Extract(c.Packets))
					actors[e.Handle] = e.Name;

				foreach (var p in c.Packets)
				{
					if (p is not { IsDownload: true, IsIirCarrier: true, SubOpcode: BehaviorControlCenterCodec.Opcode })
						continue;

					if (!p.TryParse(BehaviorControlCenterCodec.Parse, out var bcc) || !actors.TryGetValue(bcc.Actor, out var name))
						continue;

					if (nameFilter != null && !name.Contains(nameFilter, StringComparison.OrdinalIgnoreCase))
						continue;

					CommandMessage args;
					try
					{
						args = bcc.Args.FromProtobuf<CommandMessage>();
					}
					catch (Exception)
					{
						continue;
					}

					if (bcc.BehaviorId is (uint)BehaviorId.CombatMelee or (uint)BehaviorId.CombatRanged or (uint)BehaviorId.CombatUnarmed)
					{
						if (!swings.TryGetValue(name, out var byAction))
							swings[name] = byAction = [];
						byAction[(bcc.BehaviorId, args.BccActionId)] = byAction.GetValueOrDefault((bcc.BehaviorId, args.BccActionId)) + 1;

						// The swing's direction is the low byte of the last result's type word (BehaviorAcks.HitResultBlock:
						// class, handle, 0, 0x06, then the type word), read only off a melee/unarmed tail, which has no
						// ranged trailing byte. It pairs each action id with its zone.
						if (bcc.BehaviorId != (uint)BehaviorId.CombatRanged && bcc.Tail.Length >= 41 && bcc.Tail[^25] is >= 0xC9 and <= 0xCD)
						{
							var key = $"{(BehaviorId)bcc.BehaviorId} {args.BccActionId} -> 0x{bcc.Tail[^25]:X2}";
							directions[key] = directions.GetValueOrDefault(key) + 1;
						}
					}
					else if (bcc is { BehaviorId: 0x1F, Seq: 0x0004 })
					{
						if (!deaths.TryGetValue(name, out var byDeath))
							deaths[name] = byDeath = [];
						byDeath[args.BccActionId] = byDeath.GetValueOrDefault(args.BccActionId) + 1;
					}
				}
			}

			foreach (var name in swings.Keys.Union(deaths.Keys).Distinct().OrderBy(n => n, StringComparer.Ordinal))
			{
				Console.WriteLine(name);
				if (swings.TryGetValue(name, out var byAction))
					foreach (var group in byAction.GroupBy(kv => kv.Key.Behavior))
						Console.WriteLine($"  swing {(BehaviorId)group.Key}: {string.Join(", ", group.OrderBy(kv => kv.Key.Action).Select(kv => $"{kv.Key.Action} x{kv.Value}"))}");
				if (deaths.TryGetValue(name, out var byDeath))
					Console.WriteLine($"  death: {string.Join(", ", byDeath.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key} x{kv.Value}"))}");
			}

			Console.WriteLine();
			Console.WriteLine("action id -> direction code (0xC9 UL, 0xCA UR, 0xCB overhead, 0xCC LL, 0xCD LR):");
			foreach (var (key, count) in directions)
				Console.WriteLine($"  {key} x{count}");
		}
	}
}
