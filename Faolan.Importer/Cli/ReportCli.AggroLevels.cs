using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.Core.Network.Codecs.World;
using Faolan.Importer.Captures;

namespace Faolan.Importer.Cli
{
	// `--report aggro-levels`: does a retail mob start a fight with a player far above its level?
	//
	// Two halves, both by gap = mob level - player level at the moment it counts.
	//
	// ENGAGEMENTS: every first `HateListUpdate` naming a (player, mob) pair. It is sight aggro (unprovoked) when the
	// player was idle around it (no hit of theirs on anything, no other mob engaging them), had not damaged the mob,
	// and the mob's first hit on the player, if any, came before the player's first hit on it. Everything else is a
	// fight the player started, including a packmate joining one (call for help).
	//
	// APPROACHES: every (player, mob) pair where the player came inside the mob's sight range and vertical band
	// before any fight between them, restricted to mob NAMES that start an unprovoked fight somewhere in the corpus
	// (an aggressive kind). A pass that drew no unprovoked engagement is a mob that saw the player and let it go.
	// Civilians never fight and would otherwise swamp this half with passes that mean nothing.
	public static partial class ReportCli
	{
		private static void AggroLevels(IReadOnlyList<NamedCapture> captures)
		{
			var engagements = new List<(string Capture, string Npc, int Gap, bool Unprovoked, float Distance, uint Handle, double At)>();
			var approaches = new List<(string Capture, string Npc, int Gap, bool Engaged)>();

			foreach (var c in captures)
			{
				var position = new Dictionary<uint, Vector3>();
				var level = new Dictionary<uint, int>();
				var sight = new Dictionary<uint, float>();
				var npcNames = new Dictionary<uint, string>();
				var players = new HashSet<uint>();
				var pending = new List<((uint, uint) Pair, string Name, int Gap, float Distance, bool HitBefore, double At)>();
				// (player, npc) -> the first hit each way, the first hate list, and the gap at the first close approach.
				var playerHit = new HashSet<(uint, uint)>();
				var npcHitFirst = new HashSet<(uint, uint)>();
				var hated = new HashSet<(uint, uint)>();
				var approached = new Dictionary<(uint Player, uint Npc), int>();
				var approachEngaged = new HashSet<(uint, uint)>();

				var first = c.Packets.Count > 0 ? c.Packets[0].Ticks : 0;
				var activity = new List<(uint Player, double At, bool Hate)>();
				var spawnedAt = new Dictionary<uint, double>();
				foreach (var p in c.Packets)
				{
					if (p is not { IsIirCarrier: true, IsDownload: true })
						continue;

					switch (p.SubOpcode)
					{
						case SimpleCharFullUpdateCodec.Opcode:
						{
							if (!p.TryParse(SimpleCharFullUpdateCodec.Parse, out var spawn) || spawn.Character == null)
								continue;

							position[spawn.Handle] = spawn.Position;
							if (spawn.Character.Stats?.Level is > 0 and var lvl)
								level[spawn.Handle] = (int)lvl;
							if (spawn.Character.player_stats != null)
							{
								players.Add(spawn.Handle);
							}
							else
							{
								npcNames[spawn.Handle] = spawn.Character.Name ?? "?";
								spawnedAt[spawn.Handle] = Seconds(p);
								sight[spawn.Handle] = spawn.Character.npc_stats is { } n && n.ShouldSerializeSightSkill() && n.SightSkill > 0
									? n.SightSkill
									: 15f;
							}

							Check(spawn.Handle);
							continue;
						}

						case NewLevelCodec.Opcode:
						{
							if (p.TryParse(NewLevelCodec.Parse, out var up))
								level[up.Instance] = (int)up.NewLevel;
							continue;
						}

						case CharDCMoveCodec.Opcode:
						{
							if (!p.TryParse(CharDCMoveCodec.Parse, out var move))
								continue;

							position[move.Handle] = move.Position;
							Check(move.Handle);
							continue;
						}

						case StopCodec.Opcode:
						{
							if (!p.TryParse(StopCodec.Parse, out var stop))
								continue;

							position[stop.Handle] = stop.Position;
							Check(stop.Handle);
							continue;
						}

						// The player's own attack starts (melee, ranged, a spell): an attack whose damage never shows as a
						// DamageResult - a spell that lands as a damage-over-time buff - is still the player starting a fight.
						case BehaviorControlCenterCodec.Opcode:
						{
							if (p.TryParse(BehaviorControlCenterCodec.Parse, out var bcc) && players.Contains(bcc.Actor)
							    && (BehaviorId)bcc.BehaviorId is BehaviorId.MagicAttack or BehaviorId.CombatMelee or BehaviorId.CombatRanged
								    or BehaviorId.CombatUnarmed or BehaviorId.CombatShieldTaunt)
								activity.Add((bcc.Actor, Seconds(p), false));
							continue;
						}

						case MagicBuffCodec.Opcode:
						{
							if (p.TryParse(MagicBuffCodec.Parse, out var buff) && buff.ApplyFrom is { } from && players.Contains(from)
							    && npcNames.ContainsKey(buff.ApplyTo))
							{
								playerHit.Add((from, buff.ApplyTo));
								activity.Add((from, Seconds(p), false));
							}

							continue;
						}

						case DamageResultCodec.Opcode:
						{
							if (!p.TryParse(DamageResultCodec.Parse, out var hit))
								continue;

							if (players.Contains(hit.Attacker))
								activity.Add((hit.Attacker, Seconds(p), false));
							if (players.Contains(hit.Attacker) && npcNames.ContainsKey(hit.Target))
								playerHit.Add((hit.Attacker, hit.Target));
							else if (players.Contains(hit.Target) && npcNames.ContainsKey(hit.Attacker) && !playerHit.Contains((hit.Target, hit.Attacker)))
								npcHitFirst.Add((hit.Target, hit.Attacker));
							continue;
						}

						case HateListUpdateCodec.Opcode:
						{
							if (!p.TryParse(HateListUpdateCodec.Parse, out var hate))
								continue;

							var pair = (hate.Handle, hate.Target);
							if (!npcNames.TryGetValue(hate.Target, out var name) || !hated.Add(pair))
								continue;
							if (!level.TryGetValue(hate.Handle, out var pl) || !level.TryGetValue(hate.Target, out var nl))
								continue;

							var distance = position.TryGetValue(hate.Handle, out var a) && position.TryGetValue(hate.Target, out var b)
								? Horizontal(a, b)
								: float.NaN;
							pending.Add((pair, name, nl - pl, distance, playerHit.Contains(pair), Seconds(p)));
							activity.Add((hate.Handle, Seconds(p), true));
							continue;
						}
					}
				}

				// Classified once the whole capture is read: retail sends the hate list at the player's swing start,
				// before that swing's damage, so "who hit first" is only known afterwards. Provoked = the player hit it
				// before the hate list, or the player's first hit came before the mob's.
				foreach (var (pair, name, gap, distance, hitBefore, at) in pending)
				{
					// The player has to have been idle as well: no hit of theirs on anything from 5 s before to 1.5 s after,
					// and no other mob engaging them in the 5 s before. Otherwise the mob joined a fight the player started
					// (retail's call for help, which reaches a mob of any level), and that is not sight aggro.
					var idle = !activity.Any(x => x.Player == pair.Item1 && x.At >= at - 5 && (x.Hate ? x.At < at : x.At <= at + 1.5));
					// A mob streamed in under 2 s before it hates the player is a scripted encounter spawn (it arrives already
					// engaged), not one that saw the player walk by.
					var scripted = spawnedAt.TryGetValue(pair.Item2, out var born) && at - born < 2;
					var unprovoked = idle && !scripted && !hitBefore && !(playerHit.Contains(pair) && !npcHitFirst.Contains(pair));
					engagements.Add((c.Name, name, gap, unprovoked, distance, pair.Item2, at));
					if (unprovoked && approached.ContainsKey(pair))
						approachEngaged.Add(pair);
				}

				foreach (var ((player, npc), gap) in approached)
					approaches.Add((c.Name, npcNames[npc], gap, approachEngaged.Contains((player, npc))));

				continue;

				double Seconds(CapturedPacket p)
				{
					return (p.Ticks - first) / (double)TimeSpan.TicksPerSecond;
				}

				void Check(uint moved)
				{
					if (players.Contains(moved))
					{
						foreach (var npc in npcNames.Keys)
							Pair(moved, npc);
					}
					else if (npcNames.ContainsKey(moved))
					{
						foreach (var player in players)
							Pair(player, moved);
					}
				}

				void Pair(uint player, uint npc)
				{
					var key = (player, npc);
					if (approached.ContainsKey(key) || hated.Contains(key) || playerHit.Contains(key))
						return;
					if (!position.TryGetValue(player, out var a) || !position.TryGetValue(npc, out var b))
						return;
					if (!level.TryGetValue(player, out var pl) || !level.TryGetValue(npc, out var nl))
						return;
					if (Horizontal(a, b) > sight[npc] || MathF.Abs(a.Y - b.Y) > 6f)
						return;

					approached[key] = nl - pl;
				}
			}

			var aggressive = engagements.Where(e => e.Unprovoked).Select(e => e.Npc).ToHashSet();

			Console.WriteLine("aggro-levels: does a retail mob start a fight with a player above its level? gap = mob level - player level.\n");
			Console.WriteLine($"{engagements.Count} first engagements across {engagements.Select(e => e.Capture).Distinct().Count()} capture(s); {aggressive.Count} mob name(s) start one unprovoked.\n");

			Console.WriteLine("ENGAGEMENTS by gap (unprovoked = the player had not hit the mob first):");
			Console.WriteLine("   gap   unprovoked   provoked   median distance (unprovoked)");
			foreach (var g in engagements.GroupBy(e => Math.Clamp(e.Gap, -12, 6)).OrderBy(g => g.Key))
			{
				var un = g.Where(e => e.Unprovoked).ToList();
				var dists = un.Select(e => e.Distance).Where(d => !float.IsNaN(d)).Order().ToList();
				var label = g.Key == -12 ? "<=-12" : g.Key == 6 ? ">=6" : g.Key.ToString();
				Console.WriteLine($"  {label,5}   {un.Count,10}   {g.Count() - un.Count,8}   {(dists.Count > 0 ? dists[dists.Count / 2].ToString("0.0") + "u" : "-")}");
			}

			Console.WriteLine();
			Console.WriteLine("APPROACHES of aggressive kinds (player inside the mob's sight range before any fight between them):");
			Console.WriteLine("   gap   approaches   then engaged unprovoked   rate");
			var kept = approaches.Where(a => aggressive.Contains(a.Npc)).ToList();
			foreach (var g in kept.GroupBy(a => Math.Clamp(a.Gap, -12, 6)).OrderBy(g => g.Key))
			{
				var engaged = g.Count(a => a.Engaged);
				var label = g.Key == -12 ? "<=-12" : g.Key == 6 ? ">=6" : g.Key.ToString();
				Console.WriteLine($"  {label,5}   {g.Count(),10}   {engaged,23}   {100.0 * engaged / g.Count(),4:0}%");
			}

			Console.WriteLine();
			Console.WriteLine("Unprovoked engagements at gap <= -5 (the candidates against a grey rule):");
			foreach (var e in engagements.Where(e => e.Unprovoked && e.Gap <= -5).OrderBy(e => e.Gap).Take(40))
				Console.WriteLine($"  gap {e.Gap,4}  {e.Distance,5:0.0}u  {e.Npc} 0x{e.Handle:x} at {e.At:0.0}s  [{e.Capture}]");

			return;

			static float Horizontal(Vector3 a, Vector3 b)
			{
				return MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z));
			}
		}
	}
}
