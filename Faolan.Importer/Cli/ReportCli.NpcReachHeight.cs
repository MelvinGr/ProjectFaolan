using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.Core.Network.Codecs.World;
using Faolan.Importer.Captures;

namespace Faolan.Importer.Cli
{
	// `--report npc-reach-height`: how far above or below a player can a retail mob be and still land a melee hit?
	//
	// Every physical hit a mob lands on a player (`DamageResult`, attacker a mob, target a player, a weapon school) is
	// measured at the hit: the flat distance between them and the height between them. A hit within a melee distance on
	// the flat is a melee hit; an archer's shot lands from further out. Positions are the last known - a player's spawn
	// or CharDCMove, a mob's spawn, Stop, or the end of its last MoveTask path - so they are estimates, with a mob
	// standing still in a fight the best case.
	public static partial class ReportCli
	{
		private static void NpcReachHeight(IReadOnlyList<NamedCapture> captures)
		{
			var melee = new List<(float Flat, float Height, string Npc)>();
			var ranged = 0;
			var unknown = 0;

			foreach (var c in captures)
			{
				var position = new Dictionary<uint, Vector3>();
				var names = new Dictionary<uint, string>();
				var players = new HashSet<uint>();

				foreach (var p in c.Packets)
				{
					if (p is not { IsIirCarrier: true, IsDownload: true })
						continue;

					switch (p.SubOpcode)
					{
						case SimpleCharFullUpdateCodec.Opcode:
							if (p.TryParse(SimpleCharFullUpdateCodec.Parse, out var spawn) && spawn.Character != null)
							{
								position[spawn.Handle] = spawn.Position;
								if (spawn.Character.player_stats != null)
									players.Add(spawn.Handle);
								else
									names[spawn.Handle] = spawn.Character.Name ?? "?";
							}

							break;

						case CharDCMoveCodec.Opcode:
							if (p.TryParse(CharDCMoveCodec.Parse, out var move))
								position[move.Handle] = move.Position;
							break;

						case StopCodec.Opcode:
							if (p.TryParse(StopCodec.Parse, out var stop))
								position[stop.Handle] = stop.Position;
							break;

						case MoveTaskCodec.Opcode:
							if (p.TryParse(MoveTaskCodec.Parse, out var task))
								position[task.Handle] = LastWaypoint(task.Task) ?? new Vector3(BitConverter.UInt32BitsToSingle(task.FromX),
									BitConverter.UInt32BitsToSingle(task.FromY), BitConverter.UInt32BitsToSingle(task.FromZ));
							break;

						case DamageResultCodec.Opcode:
						{
							if (!p.TryParse(DamageResultCodec.Parse, out var hit) || !names.ContainsKey(hit.Attacker) || !players.Contains(hit.Target))
								break;
							if (hit.School is not (DamageSchool.Slashing or DamageSchool.Piercing or DamageSchool.Crushing))
								break;
							if (!position.TryGetValue(hit.Attacker, out var mob) || !position.TryGetValue(hit.Target, out var player))
							{
								unknown++;
								break;
							}

							var flat = MathF.Sqrt((mob.X - player.X) * (mob.X - player.X) + (mob.Z - player.Z) * (mob.Z - player.Z));
							if (flat > 5f)
								ranged++;
							else
								melee.Add((flat, player.Y - mob.Y, names[hit.Attacker]));
							break;
						}
					}
				}
			}

			Console.WriteLine("npc-reach-height: the height between a retail mob and the player it lands a physical hit on.\n");
			Console.WriteLine($"{melee.Count} hits within 5u on the flat (melee), {ranged} from further out, {unknown} with a side never placed.\n");
			if (melee.Count == 0)
				return;

			var abs = melee.Select(m => MathF.Abs(m.Height)).Order().ToList();
			Console.WriteLine($"|player Y - mob Y| over the melee hits: median {abs[abs.Count / 2]:0.00}  p90 {abs[abs.Count * 9 / 10]:0.00}  p99 {abs[abs.Count * 99 / 100]:0.00}  p99.9 {abs[Math.Min(abs.Count - 1, abs.Count * 999 / 1000)]:0.00}  max {abs[^1]:0.00}\n");
			Console.WriteLine("player above (+) or below (-) the mob, melee hits:");
			foreach (var (lo, hi) in new[] { (-1e9f, -4f), (-4f, -3f), (-3f, -2.5f), (-2.5f, -2f), (-2f, -1f), (-1f, 1f), (1f, 2f), (2f, 2.5f), (2.5f, 3f), (3f, 4f), (4f, 1e9f) })
				Console.WriteLine($"  {(lo < -1e8 ? "    " : lo.ToString("+0.0;-0.0")),5} .. {(hi > 1e8 ? "    " : hi.ToString("+0.0;-0.0")),-5}  {melee.Count(m => m.Height >= lo && m.Height < hi),6}");

			Console.WriteLine("\nThe melee hits with the most height between them:");
			foreach (var m in melee.OrderByDescending(m => MathF.Abs(m.Height)).Take(20))
				Console.WriteLine($"  dy {m.Height,6:+0.00;-0.00}  flat {m.Flat,4:0.0}u  {m.Npc}");

			return;

			static Vector3? LastWaypoint(MoveTaskNode node)
			{
				Vector3? last = node.Waypoints.Count >= 3
					? new Vector3(BitConverter.UInt32BitsToSingle(node.Waypoints[^3]), BitConverter.UInt32BitsToSingle(node.Waypoints[^2]),
						BitConverter.UInt32BitsToSingle(node.Waypoints[^1]))
					: null;
				foreach (var child in node.Children)
					last = LastWaypoint(child) ?? last;
				return last;
			}
		}
	}
}
