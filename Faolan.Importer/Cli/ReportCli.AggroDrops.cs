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
	// `--report aggro-drops`: how does a retail fight end? Does a mob ever let go of a living player it is fighting,
	// and if so, how far from them and from its spawn, and how long after their last hit?
	//
	// Retail never takes a mob off the hate list (no count-0 `HateListUpdate` in the corpus), so a fight's end is read off
	// the mob's combat mode instead: a StatUpdate of `CharacterStatId.CombatMode` on the mob, 4 (Fighting) when it draws and
	// anything else when it sheathes. A fight is a mob's draw to its sheathe, against the player who last put it on their
	// hate list. A sheathe within AggroDropDeathWindow of the mob's death record (BehaviorControlCenter 0x1F at phase 4) is
	// a kill; one within it of the player's is the player dying. What is left is a mob letting a living player go,
	// measured at the sheathe: the player's distance from the mob, the mob's from where it spawned, the height between
	// them, and the time since each side last hit the other.
	//
	// Positions are the last known: a spawn, a CharDCMove, a Stop, or a MoveTask's start point. A mob that walked
	// without one of those since is wherever it was last seen, so a distance is a floor-quality estimate, not exact.
	public static partial class ReportCli
	{
		private const double AggroDropDeathWindow = 3.0;

		/// <summary>The combat-mode value of a mob with its weapon drawn (<c>NpcBroadcaster.BroadcastNpcCombatMode</c>).</summary>
		private const uint CombatModeFighting = 4;

		private static void AggroDrops(IReadOnlyList<NamedCapture> captures)
		{
			var fights = 0;
			var kills = 0;
			var playerDeaths = 0;
			var unreleased = 0;
			var alive = new List<(string Capture, string Npc, float Distance, float FromSpawn, float Height, double SincePlayerHit, double SinceMobHit, double Length)>();
			var again = new List<(string Npc, double After, bool Same, bool Provoked, float Distance, float FromSpawn, float DistanceAtRelease)>();
			var notAgain = 0;

			foreach (var c in captures)
			{
				var position = new Dictionary<uint, Vector3>();
				var spawnAt = new Dictionary<uint, Vector3>();
				var names = new Dictionary<uint, string>();
				var players = new HashSet<uint>();
				var deaths = new Dictionary<uint, List<double>>();
				var lastPlayerHit = new Dictionary<(uint Player, uint Npc), double>();
				var lastMobHit = new Dictionary<(uint Player, uint Npc), double>();
				var engagedAt = new Dictionary<(uint Player, uint Npc), double>();
				var hatedBy = new Dictionary<uint, uint>();
				var fightingSince = new Dictionary<uint, double>();
				var releases = new List<((uint Player, uint Npc) Pair, double At, Vector3? PlayerAt, Vector3? NpcAt)>();
				// For the re-aggro measure: every draw, with where the mob and each player stood at it, every hate-list join,
				// and every player hit on a mob.
				var draws = new Dictionary<uint, List<(double At, Vector3? NpcAt, Dictionary<uint, Vector3> Players)>>();
				var joins = new Dictionary<uint, List<(double At, uint Player)>>();
				var playerHits = new Dictionary<(uint Player, uint Npc), List<double>>();

				var first = c.Packets.Count > 0 ? c.Packets[0].Ticks : 0;
				foreach (var p in c.Packets)
				{
					if (p is not { IsIirCarrier: true, IsDownload: true })
						continue;

					var at = (p.Ticks - first) / (double)TimeSpan.TicksPerSecond;
					switch (p.SubOpcode)
					{
						case SimpleCharFullUpdateCodec.Opcode:
						{
							if (!p.TryParse(SimpleCharFullUpdateCodec.Parse, out var spawn) || spawn.Character == null)
								continue;

							position[spawn.Handle] = spawn.Position;
							if (spawn.Character.player_stats != null)
								players.Add(spawn.Handle);
							else
							{
								names[spawn.Handle] = spawn.Character.Name ?? "?";
								spawnAt[spawn.Handle] = spawn.Position;
							}

							continue;
						}

						case CharDCMoveCodec.Opcode:
						{
							if (p.TryParse(CharDCMoveCodec.Parse, out var move))
								position[move.Handle] = move.Position;
							continue;
						}

						case StopCodec.Opcode:
						{
							if (p.TryParse(StopCodec.Parse, out var stop))
								position[stop.Handle] = stop.Position;
							continue;
						}

						case MoveTaskCodec.Opcode:
						{
							if (p.TryParse(MoveTaskCodec.Parse, out var task))
								position[task.Handle] = new Vector3(BitConverter.UInt32BitsToSingle(task.FromX), BitConverter.UInt32BitsToSingle(task.FromY),
									BitConverter.UInt32BitsToSingle(task.FromZ));
							continue;
						}

						case DamageResultCodec.Opcode:
						{
							if (!p.TryParse(DamageResultCodec.Parse, out var hit))
								continue;

							if (players.Contains(hit.Attacker) && names.ContainsKey(hit.Target))
							{
								lastPlayerHit[(hit.Attacker, hit.Target)] = at;
								if (!playerHits.TryGetValue((hit.Attacker, hit.Target), out var hits))
									playerHits[(hit.Attacker, hit.Target)] = hits = [];
								hits.Add(at);
							}
							else if (players.Contains(hit.Target) && names.ContainsKey(hit.Attacker))
								lastMobHit[(hit.Target, hit.Attacker)] = at;
							continue;
						}

						case BehaviorControlCenterCodec.Opcode:
						{
							if (p.TryParse(BehaviorControlCenterCodec.Parse, out var bcc) && bcc.Seq == DeathSeq && bcc.BehaviorId == DeathBehaviorId)
							{
								if (!deaths.TryGetValue(bcc.Actor, out var list))
									deaths[bcc.Actor] = list = [];
								list.Add(at);
							}

							continue;
						}

						case HateListUpdateCodec.Opcode:
						{
							if (!p.TryParse(HateListUpdateCodec.Parse, out var hate) || !names.ContainsKey(hate.Target))
								continue;

							if (hate.Count > 0)
							{
								hatedBy[hate.Target] = hate.Handle;
								if (!joins.TryGetValue(hate.Target, out var list))
									joins[hate.Target] = list = [];
								list.Add((at, hate.Handle));
							}
							continue;
						}

						case StatUpdateCodec.Opcode:
						{
							if (!p.TryParse(StatUpdateCodec.Parse, out var update) || !names.ContainsKey(update.EntityHandle))
								continue;
							if (!update.Stats.Records.Any(r => r.StatId == CharacterStatId.CombatMode))
								continue;

							var npc = update.EntityHandle;
							if (update.Stats[CharacterStatId.CombatMode] == CombatModeFighting)
							{
								if (fightingSince.TryAdd(npc, at))
								{
									if (!draws.TryGetValue(npc, out var list))
										draws[npc] = list = [];
									list.Add((at, position.TryGetValue(npc, out var drawnAt) ? drawnAt : null,
										players.Where(position.ContainsKey).ToDictionary(h => h, h => position[h])));
								}

								continue;
							}

							if (!fightingSince.Remove(npc, out var since) || !hatedBy.TryGetValue(npc, out var player))
								continue;

							var pair = (player, npc);
							engagedAt[pair] = since;
							releases.Add((pair, at, position.TryGetValue(player, out var pp) ? pp : null,
								position.TryGetValue(npc, out var np) ? np : null));
							continue;
						}
					}
				}

				foreach (var (pair, at, playerAt, npcAt) in releases)
				{
					var start = engagedAt[pair];

					fights++;
					if (Near(pair.Item2, at))
					{
						kills++;
						continue;
					}

					if (Near(pair.Item1, at))
					{
						playerDeaths++;
						continue;
					}

					// Does it fight again, and whom? The next draw after the release, against the player whose hate list it
					// joins first from just before that draw on; provoked when that player hit it between the two.
					var next = draws.TryGetValue(pair.Item2, out var npcDraws) ? npcDraws.FirstOrDefault(d => d.At > at) : default;
					if (next.Players == null)
						notAgain++;
					else
					{
						var foe = joins.TryGetValue(pair.Item2, out var npcJoins) ? npcJoins.FirstOrDefault(j => j.At >= next.At - 2).Player : 0u;
						var provoked = playerHits.TryGetValue((foe, pair.Item2), out var foeHits) && foeHits.Any(h => h > at && h <= next.At + 0.5);
						again.Add((names[pair.Item2], next.At - at, foe == pair.Item1, provoked,
							next.NpcAt is { } na && next.Players.TryGetValue(foe, out var fp) ? Flat(na, fp) : float.NaN,
							next.NpcAt is { } nb && spawnAt.TryGetValue(pair.Item2, out var home2) ? Flat(nb, home2) : float.NaN,
							playerAt is { } ra && npcAt is { } rb ? Flat(ra, rb) : float.NaN));
					}

					alive.Add((c.Name, names[pair.Item2],
						playerAt is { } a && npcAt is { } b ? Flat(a, b) : float.NaN,
						npcAt is { } n && spawnAt.TryGetValue(pair.Item2, out var home) ? Flat(n, home) : float.NaN,
						playerAt is { } a2 && npcAt is { } b2 ? MathF.Abs(a2.Y - b2.Y) : float.NaN,
						lastPlayerHit.TryGetValue(pair, out var ph) && ph <= at ? at - ph : double.NaN,
						lastMobHit.TryGetValue(pair, out var mh) && mh <= at ? at - mh : double.NaN,
						at - start));
				}

				unreleased += fightingSince.Count;
				continue;

				bool Near(uint handle, double at)
				{
					return deaths.TryGetValue(handle, out var list) && list.Any(d => Math.Abs(d - at) <= AggroDropDeathWindow);
				}
			}

			Console.WriteLine("aggro-drops: how retail fights end (a fight = a mob's combat-mode draw to its sheathe, against the player whose hate list it last joined).\n");
			Console.WriteLine($"{fights} released fights: the mob died {kills}, the player died {playerDeaths}, a living player let go {alive.Count}; {unreleased} still drawn at the end of the capture.\n");
			if (alive.Count == 0)
				return;

			Console.WriteLine("Living-player releases, measured at the release:");
			Line("player <-> mob distance (u)", alive.Select(a => (double)a.Distance));
			Line("mob <-> its spawn (u)", alive.Select(a => (double)a.FromSpawn));
			Line("height between them (u)", alive.Select(a => (double)a.Height));
			Line("since the player's last hit on it (s)", alive.Select(a => a.SincePlayerHit));
			Line("since its last hit on the player (s)", alive.Select(a => a.SinceMobHit));
			Line("fight length (s)", alive.Select(a => a.Length));

			Console.WriteLine();
			Console.WriteLine("player <-> mob distance at a living release:");
			foreach (var (lo, hi) in new[] { (0f, 5f), (5f, 10f), (10f, 20f), (20f, 30f), (30f, 45f), (45f, 1e9f) })
				Console.WriteLine($"  {lo,3:0}-{(hi > 1e8 ? "  " : hi.ToString("0")),-3}u  {alive.Count(a => a.Distance >= lo && a.Distance < hi),5}");
			Console.WriteLine($"  unknown  {alive.Count(a => float.IsNaN(a.Distance)),5}");

			Console.WriteLine();
			Console.WriteLine("mob <-> its spawn at a living release (retail's chase radius, AIDefaults_MaximumChaseRadius, is 45u):");
			foreach (var (lo, hi) in new[] { (0f, 15f), (15f, 30f), (30f, 40f), (40f, 50f), (50f, 1e9f) })
				Console.WriteLine($"  {lo,3:0}-{(hi > 1e8 ? "  " : hi.ToString("0")),-3}u  {alive.Count(a => a.FromSpawn >= lo && a.FromSpawn < hi),5}");

			Console.WriteLine();
			Console.WriteLine("The closest living releases (the ones a fight-keeping rule must explain):");
			foreach (var a in alive.Where(a => !float.IsNaN(a.Distance)).OrderBy(a => a.Distance).Take(30))
				Console.WriteLine($"  {a.Distance,5:0.0}u  from spawn {a.FromSpawn,5:0.0}u  dy {a.Height,4:0.0}  player hit {a.SincePlayerHit,5:0.0}s ago  mob hit {a.SinceMobHit,5:0.0}s ago  fight {a.Length,5:0.0}s  {a.Npc}  [{a.Capture}]");

			Console.WriteLine();
			Console.WriteLine($"After a living release: the mob fights again in the capture {again.Count}, never {notAgain}.");
			Console.WriteLine($"  against the same player {again.Count(a => a.Same)}: provoked (that player hit it first) {again.Count(a => a.Same && a.Provoked)}, picked up unprovoked {again.Count(a => a.Same && !a.Provoked)}");
			Console.WriteLine($"  against another player {again.Count(a => !a.Same)}");
			Line("same player, unprovoked: release -> draw (s)", again.Where(a => a.Same && !a.Provoked).Select(a => a.After));
			Line("same player, unprovoked: distance at draw (u)", again.Where(a => a.Same && !a.Provoked).Select(a => (double)a.Distance));
			Line("same player, provoked: release -> draw (s)", again.Where(a => a.Same && a.Provoked).Select(a => a.After));
			Console.WriteLine("Same player, unprovoked, soonest first:");
			foreach (var a in again.Where(a => a.Same && !a.Provoked).OrderBy(a => a.After).Take(25))
				Console.WriteLine($"  {a.After,6:0.0}s after  {a.Distance,5:0.0}u apart at the draw ({a.DistanceAtRelease,5:0.0}u at the release)  mob {a.FromSpawn,5:0.0}u from spawn  {a.Npc}");

			Console.WriteLine();
			Console.WriteLine("Living releases under 15u from the mob's spawn (not a chase-radius leash):");
			foreach (var a in alive.Where(a => a.FromSpawn < 15f).OrderBy(a => a.FromSpawn))
				Console.WriteLine($"  from spawn {a.FromSpawn,5:0.0}u  {a.Distance,6:0.0}u from player  dy {a.Height,5:0.0}  player hit {a.SincePlayerHit,5:0.0}s ago  mob hit {a.SinceMobHit,5:0.0}s ago  fight {a.Length,5:0.0}s  {a.Npc}");

			return;

			static void Line(string label, IEnumerable<double> values)
			{
				var v = values.Where(x => !double.IsNaN(x)).Order().ToList();
				Console.WriteLine(v.Count == 0
					? $"  {label,-40} -"
					: $"  {label,-40} n={v.Count,4}  p10={v[v.Count / 10],6:0.0}  median={v[v.Count / 2],6:0.0}  p90={v[v.Count * 9 / 10],6:0.0}  max={v[^1],6:0.0}");
			}

			static float Flat(Vector3 a, Vector3 b)
			{
				return MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z));
			}
		}
	}
}
