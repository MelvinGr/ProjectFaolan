using System;
using System.Collections.Generic;
using System.Linq;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.World;
using Faolan.Importer.Captures;
using Faolan.Importer.Extractors;

namespace Faolan.Importer.Cli
{
	// `--report npc-first-swing`: how soon a retail NPC swings once it has closed on its target. For every NPC swing
	// that opens an engagement (no swing from the same actor in the EngagementGap before it) it measures the time
	// since that actor's last s2c walk (a MoveTask of any mode but the mode-8 face bind, which retail sends with every
	// swing), grouped by the walk's mode, and prints the first engagements as timelines. It also counts swings with a MoveTask from the actor on either side within
	// MovingWindow, i.e. swings thrown while the mob was still being moved.
	public static partial class ReportCli
	{
		private const double EngagementGap = 8.0;
		private const double MovingWindow = 0.5;

		private static void NpcFirstSwing(IReadOnlyList<NamedCapture> captures)
		{
			var gaps = new List<(double Gap, byte Mode)>();
			var noMove = 0;
			var allSwings = 0;
			var whileMoving = 0;
			var intervals = new List<double>();
			var examples = 0;

			foreach (var c in captures)
			{
				var npcs = new HashSet<uint>(NpcSpawnExtractor.Extract(c.Packets).Select(e => e.Handle));
				var lastMove = new Dictionary<uint, (long Ticks, byte Mode)>();
				var lastSwing = new Dictionary<uint, long>();
				var swings = new List<(uint Actor, long Ticks)>();
				var moves = new Dictionary<uint, List<long>>();
				var timeline = new List<(uint Actor, long Ticks, string What)>();
				var start = c.Packets.Count > 0 ? c.Packets[0].Ticks : 0L;

				foreach (var p in c.Packets)
				{
					if (p is not { IsDownload: true, IsIirCarrier: true })
						continue;

					if (p.SubOpcode == MoveTaskCodec.Opcode)
					{
						if (!p.TryParse(MoveTaskCodec.Parse, out var task) || !npcs.Contains(task.Handle))
							continue;

						// The mode-8 face bind rides every swing, so the gap that measures arrival is from the last walk.
						if (task.Task.Mode != MoveTaskNodes.ModeApproachTarget)
							lastMove[task.Handle] = (p.Ticks, task.Task.Mode);
						timeline.Add((task.Handle, p.Ticks, $"MoveTask mode {task.Task.Mode}"));
						if (!moves.TryGetValue(task.Handle, out var list))
							moves[task.Handle] = list = [];
						list.Add(p.Ticks);
						continue;
					}

					if (p.SubOpcode != BehaviorControlCenterCodec.Opcode || !p.TryParse(BehaviorControlCenterCodec.Parse, out var bcc) || !npcs.Contains(bcc.Actor))
						continue;

					if (bcc.BehaviorId is not ((uint)BehaviorId.CombatMelee or (uint)BehaviorId.CombatUnarmed) || bcc.Seq != BehaviorAnimations.NpcMeleeAckSeq)
						continue;

					swings.Add((bcc.Actor, p.Ticks));
					timeline.Add((bcc.Actor, p.Ticks, $"swing {(BehaviorId)bcc.BehaviorId}"));
					var opens = !lastSwing.TryGetValue(bcc.Actor, out var previous) || Seconds(p.Ticks - previous) > EngagementGap;
					if (!opens)
						intervals.Add(Seconds(p.Ticks - previous));
					lastSwing[bcc.Actor] = p.Ticks;

					if (!opens)
						continue;

					if (examples < 12)
					{
						examples++;
						Console.WriteLine($"{c.Name} actor 0x{bcc.Actor:X8} opening swing at {Seconds(p.Ticks - start):F2}s:");
						foreach (var e in timeline.Where(e => e.Actor == bcc.Actor && e.Ticks >= p.Ticks - 12 * TimeSpan.TicksPerSecond))
							Console.WriteLine($"    {Seconds(e.Ticks - p.Ticks),7:F2}s  {e.What}");
					}

					if (lastMove.TryGetValue(bcc.Actor, out var move))
						gaps.Add((Seconds(p.Ticks - move.Ticks), move.Mode));
					else
						noMove++;
				}

				foreach (var (actor, ticks) in swings)
				{
					allSwings++;
					if (moves.TryGetValue(actor, out var list) && list.Any(m => Math.Abs(Seconds(m - ticks)) <= MovingWindow))
						whileMoving++;
				}
			}

			Console.WriteLine($"{gaps.Count + noMove} opening melee swings ({noMove} with no prior MoveTask from the actor)");
			foreach (var group in gaps.GroupBy(g => g.Mode).OrderBy(g => g.Key))
			{
				var sorted = group.Select(g => g.Gap).OrderBy(g => g).ToList();
				Console.WriteLine($"  after a mode-{group.Key} MoveTask: n={sorted.Count}  p10={Pct(sorted, 0.1):F2}s  median={Pct(sorted, 0.5):F2}s  p90={Pct(sorted, 0.9):F2}s");
				Console.WriteLine($"    buckets: {Bucket(sorted)}");
			}

			var all = gaps.Select(g => g.Gap).OrderBy(g => g).ToList();
			Console.WriteLine($"  all: median={Pct(all, 0.5):F2}s  buckets: {Bucket(all)}");
			var iv = intervals.OrderBy(i => i).ToList();
			Console.WriteLine($"swing-to-swing inside an engagement: n={iv.Count} median={Pct(iv, 0.5):F2}s p10={Pct(iv, 0.1):F2}s p90={Pct(iv, 0.9):F2}s");
			Console.WriteLine($"{whileMoving} of {allSwings} swings have a MoveTask from the actor within {MovingWindow}s");

			static double Seconds(long ticks) => ticks / (double)TimeSpan.TicksPerSecond;
			static double Pct(List<double> s, double q) => s.Count == 0 ? double.NaN : s[(int)Math.Min(s.Count - 1, q * s.Count)];

			static string Bucket(List<double> s)
			{
				double[] edges = [0.25, 0.5, 1, 1.5, 2, 3, 5, 10];
				var parts = new List<string>();
				var lo = 0.0;
				foreach (var e in edges)
				{
					parts.Add($"<{e}s:{s.Count(x => x >= lo && x < e)}");
					lo = e;
				}

				parts.Add($">={lo}s:{s.Count(x => x >= lo)}");
				return string.Join(" ", parts);
			}
		}
	}
}
