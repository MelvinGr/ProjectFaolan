using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.Core.Network.Codecs.World;
using Faolan.GameServer.World;
using Faolan.Importer.Captures;
using Microsoft.Extensions.Logging.Abstractions;

namespace Faolan.Importer.Cli
{
	// `--report chase-paths`: does our chase path planner (NavGrid over the baked terrain) route where retail's chasers
	// routed, and walk straight where they walked straight?
	//
	// A retail chase segment is a MoveTask on an NPC carrying one waypoint path shorter than ChaseMaxLength that ends
	// within ChaseEndNearPlayer of a player. Its first waypoint repeats the record's from-position, so a two-point path
	// is a straight walk and anything longer bends; "bent" here means an interior corner more than BentDeviation off the
	// straight line. For every segment on a map with baked terrain the report asks the planner the same question
	// retail's server answered - from the segment's start, reach its end - and tabulates:
	//
	// - straight retail segments the planner also walks straight (the false-detour rate is the complement);
	// - bent retail segments the planner also finds blocked, and of those, whether it reaches the end, how long its
	//   route is against retail's, and how far retail's corners sit from our route;
	// - what a straight-line check and a plan cost, since both run inside the zone tick.
	//
	// The first measurement (docs/subsystems/combat.md) is that our walk surface explains only part of retail's routing:
	// retail bends round things the baked collision mesh does not hold, so the "also blocked" rate is the number to move.
	public static partial class ReportCli
	{
		private const float ChaseMaxLength = 25f;
		private const float ChaseEndNearPlayer = 8f;
		private const float BentDeviation = 1f;

		private static void ChasePaths(IReadOnlyList<NamedCapture> captures)
		{
			var terrain = new TerrainService(TerrainDir(), NullLogger.Instance);
			var nav = new NavGrid(terrain);

			int straight = 0, straightAgrees = 0, straightRouted = 0, straightPartial = 0, straightNoRoute = 0, bent = 0, bentBlocked = 0, planned = 0, reachedCount = 0, uncovered = 0;
			var lengthRatio = new List<float>();
			var cornerOffset = new List<float>();
			var checkMs = new List<double>();
			var planMs = new List<double>();
			var maps = new Dictionary<uint, (int Straight, int StraightAgree, int Bent, int BentBlocked)>();
			var falseDetours = new List<string>();

			foreach (var c in captures)
			{
				var position = new Dictionary<uint, Vector3>();
				var players = new HashSet<uint>();
				var npcs = new HashSet<uint>();
				uint map = 0;

				foreach (var p in c.Packets)
				{
					if (p is not { IsIirCarrier: true })
						continue;

					switch (p.SubOpcode)
					{
						case PlayfieldFCodec.Opcode:
						{
							if (p.TryParse(PlayfieldFCodec.Parse, out var change))
								map = change.MapId;
							continue;
						}
						case SimpleCharFullUpdateCodec.Opcode when p.IsDownload:
						{
							if (!p.TryParse(SimpleCharFullUpdateCodec.Parse, out var spawn))
								continue;

							position[spawn.Handle] = spawn.Position;
							if (spawn.Character?.player_stats != null)
								players.Add(spawn.Handle);
							else
								npcs.Add(spawn.Handle);
							continue;
						}
						case CharDCMoveCodec.Opcode:
						{
							if (p.TryParse(CharDCMoveCodec.Parse, out var move))
								position[move.Handle] = move.Position;
							continue;
						}
						case MoveTaskCodec.Opcode when p.IsDownload:
							break;
						default:
							continue;
					}

					if (!p.TryParse(MoveTaskCodec.Parse, out var task) || !npcs.Contains(task.Handle))
						continue;

					var from = new Vector3(BitConverter.UInt32BitsToSingle(task.FromX), BitConverter.UInt32BitsToSingle(task.FromY),
						BitConverter.UInt32BitsToSingle(task.FromZ));
					if (SinglePath(task.Task) is not { Count: >= 6 } words)
					{
						position[task.Handle] = from;
						continue;
					}

					var points = new List<Vector3>();
					for (var i = 0; i + 2 < words.Count; i += 3)
						points.Add(new Vector3(BitConverter.UInt32BitsToSingle(words[i]), BitConverter.UInt32BitsToSingle(words[i + 1]),
							BitConverter.UInt32BitsToSingle(words[i + 2])));
					var end = points[^1];
					position[task.Handle] = end;

					var length = PathLength(from, points);
					var nearPlayer = players.Any(h => position.TryGetValue(h, out var at) && Flat(at, end) <= ChaseEndNearPlayer);
					if (length >= ChaseMaxLength || !nearPlayer || Flat(from, end) < 3f || map == 0)
						continue;

					if (!nav.Covers(map))
					{
						uncovered++;
						continue;
					}

					var deviation = points.Skip(1).SkipLast(1).Select(q => FromSegment(q, from, end)).DefaultIfEmpty(0f).Max();
					var isStraight = points.Count == 2;
					var isBent = points.Count > 2 && deviation > BentDeviation;
					if (!isStraight && !isBent)
						continue;

					var clock = Stopwatch.StartNew();
					var walkable = nav.CanWalk(map, from, end);
					checkMs.Add(clock.Elapsed.TotalMilliseconds);

					maps.TryGetValue(map, out var m);
					if (isStraight)
					{
						straight++;
						m.Straight++;
						if (walkable)
						{
							straightAgrees++;
							m.StraightAgree++;
						}
						else
						{
							// Retail walked straight where we see a blockage. Our route round it is harmless; a route that
							// cannot reach the end is not, because the chaser then holds where retail's kept coming.
							var route = nav.Plan(map, from, end, 0.75f, out var reached);
							if (route == null)
								straightNoRoute++;
							else if (reached)
								straightRouted++;
							else
								straightPartial++;
						}

						if (!walkable && falseDetours.Count < 12)
							falseDetours.Add($"map {map}  ({from.X:0.0},{from.Y:0.0},{from.Z:0.0}) -> ({end.X:0.0},{end.Y:0.0},{end.Z:0.0})  {Flat(from, end):0.0}u");

						maps[map] = m;
						continue;
					}

					bent++;
					m.Bent++;
					if (!walkable)
					{
						bentBlocked++;
						m.BentBlocked++;
						clock.Restart();
						var route = nav.Plan(map, from, end, 0.75f, out var reached);
						planMs.Add(clock.Elapsed.TotalMilliseconds);
						if (route != null)
						{
							planned++;
							if (reached)
							{
								reachedCount++;
								lengthRatio.Add(PathLength(from, route) / length);
								var ours = new List<Vector3> { from };
								ours.AddRange(route);
								foreach (var corner in points.Skip(1).SkipLast(1))
									cornerOffset.Add(ToPolyline(corner, ours));
							}
						}
					}

					maps[map] = m;
				}
			}

			Console.WriteLine("chase-paths: our planner (NavGrid over the baked terrain) against retail's chase segments.\n");
			Console.WriteLine($"retail chase segments on maps without baked terrain (skipped): {uncovered}");
			Console.WriteLine($"straight retail segments: {straight}; the planner walks straight too: {straightAgrees} ({Pct(straightAgrees, straight)})");
			Console.WriteLine($"  of the rest, routed round and reaching the end: {straightRouted}; ending short (the chaser would hold): {straightPartial}; no route (it walks straight): {straightNoRoute}");
			Console.WriteLine($"bent retail segments (a corner > {BentDeviation:0.0}u off the line): {bent}; the planner finds the line blocked too: {bentBlocked} ({Pct(bentBlocked, bent)})");
			Console.WriteLine($"  of those, a route: {planned}; reaching the end: {reachedCount} ({Pct(reachedCount, bentBlocked)})");
			if (lengthRatio.Count > 0)
				Console.WriteLine($"  our route length / retail's: {Quantiles(lengthRatio)}");
			if (cornerOffset.Count > 0)
				Console.WriteLine($"  retail corner -> our route (u): {Quantiles(cornerOffset)}");
			if (checkMs.Count > 0)
				Console.WriteLine($"cost: straight-line check ms {Quantiles(checkMs.Select(x => (float)x).ToList())}");
			if (planMs.Count > 0)
				Console.WriteLine($"cost: plan ms {Quantiles(planMs.Select(x => (float)x).ToList())}");

			Console.WriteLine("\nper map (straight agree / straight, bent blocked / bent):");
			foreach (var (id, m) in maps.OrderByDescending(kv => kv.Value.Straight + kv.Value.Bent))
				Console.WriteLine($"  {id,6}: {m.StraightAgree,5}/{m.Straight,-5}  {m.BentBlocked,4}/{m.Bent}");

			if (falseDetours.Count > 0)
			{
				Console.WriteLine("\nstraight retail segments the planner finds blocked (first few):");
				falseDetours.ForEach(d => Console.WriteLine($"  {d}"));
			}

			return;

			static string Pct(int part, int whole)
			{
				return whole == 0
					? "-"
					: $"{100.0 * part / whole:0.0}%";
			}

			static string Quantiles(List<float> values)
			{
				var s = values.Order().ToList();
				return $"median={s[s.Count / 2]:0.00} p90={s[(int)(s.Count * 0.9)]:0.00} p99={s[Math.Min(s.Count - 1, (int)(s.Count * 0.99))]:0.00} max={s[^1]:0.00} (n={s.Count})";
			}

			static float PathLength(Vector3 from, IReadOnlyList<Vector3> points)
			{
				var total = 0f;
				var at = from;
				foreach (var q in points)
				{
					total += Flat(at, q);
					at = q;
				}

				return total;
			}

			static float ToPolyline(Vector3 q, IReadOnlyList<Vector3> line)
			{
				var best = float.MaxValue;
				for (var i = 1; i < line.Count; i++)
					best = MathF.Min(best, FromSegment(q, line[i - 1], line[i]));
				return best;
			}

			static float FromSegment(Vector3 q, Vector3 a, Vector3 b)
			{
				var ab = new Vector2(b.X - a.X, b.Z - a.Z);
				var aq = new Vector2(q.X - a.X, q.Z - a.Z);
				var l = ab.LengthSquared();
				var t = l < 1e-6f
					? 0f
					: Math.Clamp(Vector2.Dot(aq, ab) / l, 0f, 1f);
				return (aq - ab * t).Length();
			}

			// The waypoint words of the task's one explicit path, or null when it has none or several (a patrol list).
			static List<uint>? SinglePath(MoveTaskNode node)
			{
				var paths = new List<MoveTaskNode>();
				Collect(node, paths);
				return paths.Count == 1
					? paths[0].Waypoints
					: null;

				static void Collect(MoveTaskNode n, List<MoveTaskNode> into)
				{
					if (n.Mode == 1 && (n.PathFlags & 1) == 0)
						into.Add(n);
					foreach (var child in n.Children)
						Collect(child, into);
				}
			}
		}
	}
}
