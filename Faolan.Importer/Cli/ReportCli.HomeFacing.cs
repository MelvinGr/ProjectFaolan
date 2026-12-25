using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.Core.Network.Codecs.World;
using Faolan.Importer.Captures;

namespace Faolan.Importer.Cli
{
	// `--report home-facing`: when a retail mob walks home after a fight, which way does it end up facing?
	//
	// A homecoming is a MoveTask for an NPC that has been in a fight (its combat mode went to 4) whose path ends on the
	// spot the NPC was first streamed in at. What closes the task says how it stands afterwards: a turn (mode 2) carries
	// the facing outright, compared here with the spawn record's; a task that ends on the path leaves it facing the way it
	// walked. An NPC first seen away from its spawn has the wrong home here, so its homecomings are missed, not miscounted.
	public static partial class ReportCli
	{
		private const float HomeFacingAtSpawn = 0.05f;

		private static void HomeFacing(IReadOnlyList<NamedCapture> captures)
		{
			var turns = new List<(string Npc, double OffSpawn, double OffWalk)>();
			var shapes = new Dictionary<string, int>();
			var unturned = new List<string>();
			var straight = 0;
			var rebuilt = 0;

			foreach (var c in captures)
			{
				var spawns = new Dictionary<uint, (Vector3 Position, Quaternion Rotation, string Name)>();
				var fought = new HashSet<uint>();
				foreach (var p in c.Packets)
				{
					if (p is not { IsIirCarrier: true, IsDownload: true })
						continue;

					switch (p.SubOpcode)
					{
						case SimpleCharFullUpdateCodec.Opcode:
							if (p.TryParse(SimpleCharFullUpdateCodec.Parse, out var spawn) && spawn.Character is { player_stats: null })
								spawns.TryAdd(spawn.Handle, (spawn.Position, spawn.Rotation, spawn.Character.Name ?? "?"));
							break;

						case StatUpdateCodec.Opcode:
							if (p.TryParse(StatUpdateCodec.Parse, out var update) && update.Stats.Records.Any(r => r.StatId == CharacterStatId.CombatMode)
							    && update.Stats[CharacterStatId.CombatMode] == CombatModeFighting)
								fought.Add(update.EntityHandle);
							break;

						case MoveTaskCodec.Opcode:
						{
							if (!p.TryParse(MoveTaskCodec.Parse, out var move) || !fought.Contains(move.Handle) || !spawns.TryGetValue(move.Handle, out var home))
								continue;

							var steps = move.Task.Mode == MoveTaskNodes.ModeList ? move.Task.Children : [move.Task];
							if (steps.Count == 0 || steps[0].Mode != MoveTaskNodes.ModePath || steps[0].Waypoints.Count < 6)
								continue;

							var points = steps[0].Waypoints;
							var end = PointAt(points, points.Count - 3);
							if (Vector3.Distance(end, home.Position) > HomeFacingAtSpawn)
								continue;

							var shape = $"[{string.Join(", ", steps.Select(s => $"mode {s.Mode}"))}] path header {steps[0].HeaderFlags:X2}, anchored at its {(PointAt(steps[0].TrailerWords, 4) == end ? "end" : PointAt(steps[0].TrailerWords, 4) == PointAt(points, 0) ? "start" : "?")}";
							shapes[shape] = shapes.GetValueOrDefault(shape) + 1;

							if (steps.FirstOrDefault(s => s.Mode == MoveTaskNodes.ModeRotate) is not { } turn)
							{
								unturned.Add($"{home.Name}: {shape}");
								continue;
							}

							var q = turn.Vec7;
							var facing = new Quaternion(Real(q[3]), Real(q[4]), Real(q[5]), Real(q[6]));

							// The factory the server walks a mob home with, against the captured record. The path's scalar is retail's
							// own (close to the length, not equal to it), so it is carried over.
							if (points.Count == 6)
							{
								var ours = MoveTaskNodes.WalkHome(PointAt(points, 0), end, facing);
								ours.Children[0].TrailerWords[0] = steps[0].TrailerWords[0];
								straight++;
								if (MoveTaskCodec.Build(move with { Task = ours }).AsSpan().SequenceEqual(MoveTaskCodec.Build(move)))
									rebuilt++;
							}

							var last = end - PointAt(points, points.Count - 6);
							turns.Add((home.Name, Apart(Yaw(facing), Yaw(home.Rotation)), Apart(Yaw(facing), Math.Atan2(last.X, last.Z) * 180 / Math.PI)));
							break;
						}
					}
				}
			}

			Console.WriteLine($"home-facing: {turns.Count + unturned.Count} walks home after a fight, {turns.Count} closed by a turn.\n");
			foreach (var (shape, count) in shapes.OrderByDescending(s => s.Value))
				Console.WriteLine($"  {count,5}  {shape}");
			Console.WriteLine($"\nMoveTaskNodes.WalkHome rebuilds {rebuilt} of the {straight} two-point walks byte for byte (path scalar aside).");
			Console.WriteLine($"\nThe turn's facing is within 1 degree of the spawn's in {turns.Count(t => t.OffSpawn <= 1)}, and of the way it walked in {turns.Count(t => t.OffWalk <= 1)}.");
			foreach (var t in turns.Where(t => t.OffSpawn > 1))
				Console.WriteLine($"  {t.OffSpawn,5:0.0} degrees off its spawn's, {t.OffWalk,5:0.0} off its walk: {t.Npc}");
			Console.WriteLine($"\nWalks home with no turn: {unturned.Count}");
			foreach (var g in unturned.GroupBy(u => u).OrderByDescending(g => g.Count()).Take(25))
				Console.WriteLine($"  {g.Count(),5}  {g.Key}");
			return;

			static float Real(uint bits)
			{
				return BitConverter.UInt32BitsToSingle(bits);
			}

			static Vector3 PointAt(IReadOnlyList<uint> words, int at)
			{
				return new Vector3(Real(words[at]), Real(words[at + 1]), Real(words[at + 2]));
			}

			static double Yaw(Quaternion q)
			{
				return 2 * Math.Atan2(q.Y, q.W) * 180 / Math.PI;
			}

			static double Apart(double a, double b)
			{
				return Math.Abs(Math.IEEERemainder(a - b, 360));
			}
		}
	}
}
