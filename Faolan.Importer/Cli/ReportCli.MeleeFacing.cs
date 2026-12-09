using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Protobuf;
using Faolan.Importer.Captures;

namespace Faolan.Importer.Cli
{
	// `--report melee-facing`: does a retail player's melee swing land on a target the player is not facing?
	//
	// Request-centric. For every swing the capture's own player sends (an upload Combat:Melee / :Unarmed BCC naming a
	// target) it reads the player's facing off its latest uploaded CharDCMove (the yaw-only quaternion,
	// CombatTargeting.Facing's convention) and the bearing to the target's last known position (spawn, CharDCMove or
	// MoveTask destination), then follows the request's `commandqueue_client_id` to the server's replies: whether the
	// server acked it at all, with what `execution_status`, and whether the selected target took damage. It also reads
	// the player's facing on its next uploaded move, to see whether the client turned the player toward the target.
	//
	// The main angle tables score targets 1u-5u away: beyond 5u the target's tracked position is usually a stale
	// MoveTask destination rather than where it stood. The angle at ack time is binned at 5 degrees, fine enough to
	// place the arc's edge. Targets inside 1u get their own angle tables (CONTACT), and the CONTACT-EDGE table bins
	// the swings more than 50 degrees off facing by distance (0.25u bins, 0-2u), which is where the contact exemption
	// ends. The REACH table takes every swing at a target within 45 degrees of facing, at any distance, and bins it by
	// the distance when the swing was sent. Every figure CombatTargeting and the docs cite is printed here, so none
	// needs a source edit to reproduce.
	public static partial class ReportCli
	{
		private static void MeleeFacing(IReadOnlyList<NamedCapture> captures)
		{
			const int binDegrees = 15, ackBinDegrees = 5;
			const float minDistance = 1f, maxDistance = 5f;
			// The contact-edge table: swings this far off facing, out to this distance.
			const double wideAngle = 50;
			const float edgeMaxDistance = 2f, edgeBin = 0.25f;
			var bins = new SortedDictionary<int, (int Sent, int Replied, int Damaged, int NoReply, int TurnedToward)>();
			var statuses = new SortedDictionary<int, Dictionary<string, int>>();
			// Swings at a target that issued no MoveTask in the 3s before, so its tracked position is where it stands.
			var still = new SortedDictionary<int, (int Sent, int Damaged, int Empty, int ListedZero)>();
			// What a reply that did not damage the target listed instead.
			var misses = new SortedDictionary<int, (int Empty, int ListedZero, int OtherOnly)>();
			var wideLanded = new List<string>();
			// The same angle read when the server's ack arrives, which is when it resolved the swing.
			var atReply = new SortedDictionary<int, (int Acks, int Damaged)>();
			// Reach: swings at a target within 45deg of facing, by the distance to it when the swing was sent (0.5u bins).
			var reach = new SortedDictionary<float, (int Sent, int Damaged, int StillSent, int StillDamaged)>();
			var farLanded = new List<string>();
			var victimDistances = new List<float>();
			// CONTACT: targets under minDistance, by angle when sent and when the ack arrived.
			var contactSent = new SortedDictionary<int, (int Acks, int Damaged)>();
			var contactAck = new SortedDictionary<int, (int Acks, int Damaged)>();
			// CONTACT-EDGE: swings more than wideAngle off facing, by distance, when sent and when the ack arrived.
			var edgeSent = new SortedDictionary<float, (int Acks, int Damaged, int StillAcks, int StillDamaged)>();
			var edgeAck = new SortedDictionary<float, (int Acks, int Damaged, int StillAcks, int StillDamaged)>();
			// Melee acks whose result block does not parse: counted, never folded silently into "no victims".
			var parseFailures = 0;

			foreach (var c in captures)
			{
				var position = new Dictionary<uint, Vector3>();
				var rotation = new Dictionary<uint, Quaternion>();
				var players = new HashSet<uint>();
				foreach (var p in c.Packets)
					if (p is { IsDownload: false, IsIirCarrier: true, SubOpcode: BehaviorControlCenterCodec.Opcode } && p.TryParse(BehaviorControlCenterCodec.Parse, out var up))
						players.Add(up.Actor);

				// Open requests by (actor, client id): their angle bin and the facing that needs to be compared after.
				var open = new Dictionary<(uint, uint), Pending>();
				var awaitingTurn = new List<Pending>();
				var lastMoveTask = new Dictionary<uint, long>();

				foreach (var p in c.Packets)
				{
					if (!p.IsIirCarrier)
						continue;

					switch (p.SubOpcode)
					{
						case SimpleCharFullUpdateCodec.Opcode when p.IsDownload:
						{
							if (p.TryParse(SimpleCharFullUpdateCodec.Parse, out var spawn))
							{
								position[spawn.Handle] = spawn.Position;
								rotation.TryAdd(spawn.Handle, spawn.Rotation);
							}

							continue;
						}

						case CharDCMoveCodec.Opcode:
						{
							if (!p.TryParse(CharDCMoveCodec.Parse, out var move))
								continue;

							position[move.Handle] = move.Position;
							// The player's own facing comes from what its client uploads; a download echo can lag it.
							if (!p.IsDownload || !players.Contains(move.Handle))
								rotation[move.Handle] = move.Rotation;

							if (!p.IsDownload && players.Contains(move.Handle))
							{
								foreach (var w in awaitingTurn.Where(w => w.Actor == move.Handle && p.Ticks - w.Ticks < TimeSpan.TicksPerSecond).ToList())
								{
									if (Relative(move.Rotation, w.From, w.At) < 45)
									{
										var b = bins[w.Bin];
										bins[w.Bin] = b with { TurnedToward = b.TurnedToward + 1 };
									}
								}

								awaitingTurn.RemoveAll(w => w.Actor == move.Handle);
							}

							continue;
						}

						case MoveTaskCodec.Opcode when p.IsDownload:
						{
							if (!p.TryParse(MoveTaskCodec.Parse, out var task))
								continue;

							lastMoveTask[task.Handle] = p.Ticks;
							position[task.Handle] = TaskDestination(task.Task) ?? new Vector3(BitConverter.UInt32BitsToSingle(task.FromX),
									BitConverter.UInt32BitsToSingle(task.FromY), BitConverter.UInt32BitsToSingle(task.FromZ));
							continue;
						}

						case BehaviorControlCenterCodec.Opcode:
							break;

						default:
							continue;
					}

					if (!p.TryParse(BehaviorControlCenterCodec.Parse, out var bcc) || !players.Contains(bcc.Actor))
						continue;

					CommandMessage command;
					try
					{
						command = bcc.Args.FromProtobuf<CommandMessage>();
					}
					catch
					{
						continue;
					}

					var key = (bcc.Actor, command.CommandqueueClientId);
					if (p.IsDownload)
					{
						if (!open.TryGetValue(key, out var req) || req.Answered)
							continue;

						req.Answered = true;
						var isMelee = bcc.BehaviorId is (uint)BehaviorId.CombatMelee or (uint)BehaviorId.CombatUnarmed;
						IReadOnlyList<BehaviorAcks.HitResult>? results = null;
						if (isMelee)
						{
							try
							{
								results = AttackResultBlockCodec.Parse(bcc.Tail).Results;
							}
							catch
							{
								parseFailures++;
							}
						}

						var damaged = results?.Any(r => r.VictimHandle == req.Target && r.Damage > 0) ?? false;
						if (isMelee && req.Angle <= 45)
						{
							var reachBin = (int)(req.Distance * 2) / 2f;
							var rb = reach.GetValueOrDefault(reachBin);
							reach[reachBin] = (rb.Sent + 1, rb.Damaged + (damaged ? 1 : 0), rb.StillSent + (req.TargetStill ? 1 : 0),
								rb.StillDamaged + (req.TargetStill && damaged ? 1 : 0));
							if (damaged && req.TargetStill && req.Distance > 4f && farLanded.Count < 30)
								farLanded.Add($"  {c.Name} fr{req.Frame}->fr{p.Frame}: {req.Distance:0.00}u at {req.Angle:0}deg");

							// Every damaged victim's distance from the attacker when the ack arrived: the swing's real reach,
							// cleave secondaries included.
							if (results != null && position.TryGetValue(req.Actor, out var attackerNow))
								foreach (var v in results.Where(v => v.Damage > 0 && position.ContainsKey(v.VictimHandle)))
								{
									var vAt = position[v.VictimHandle];
									var victimStill = !lastMoveTask.TryGetValue(v.VictimHandle, out var vt) || p.Ticks - vt > 3 * TimeSpan.TicksPerSecond;
									if (victimStill)
										victimDistances.Add(MathF.Sqrt((vAt.X - attackerNow.X) * (vAt.X - attackerNow.X) + (vAt.Z - attackerNow.Z) * (vAt.Z - attackerNow.Z)));
								}
						}

						if (isMelee)
						{
							if (req.Distance < minDistance)
							{
								var cb = Math.Min((int)req.Angle / binDegrees, 180 / binDegrees - 1) * binDegrees;
								var cs = contactSent.GetValueOrDefault(cb);
								contactSent[cb] = (cs.Acks + 1, cs.Damaged + (damaged ? 1 : 0));
							}

							if (req.Angle > wideAngle && req.Distance < edgeMaxDistance)
								Tally(edgeSent, req.Distance, damaged, req.TargetStill);

							// The same geometry read when the ack arrives, which is when the server resolved the swing.
							if (position.TryGetValue(req.Actor, out var nowFrom) && position.TryGetValue(req.Target, out var nowAt) && rotation.TryGetValue(req.Actor, out var nowRot))
							{
								var nowDistance = MathF.Sqrt((nowAt.X - nowFrom.X) * (nowAt.X - nowFrom.X) + (nowAt.Z - nowFrom.Z) * (nowAt.Z - nowFrom.Z));
								var nowAngle = Relative(nowRot, nowFrom, nowAt);
								if (nowDistance is >= minDistance and <= maxDistance)
								{
									var nowBin = Math.Min((int)nowAngle / ackBinDegrees, 180 / ackBinDegrees - 1) * ackBinDegrees;
									var r = atReply.GetValueOrDefault(nowBin);
									atReply[nowBin] = (r.Acks + 1, r.Damaged + (damaged ? 1 : 0));
								}
								else if (nowDistance < minDistance)
								{
									var nowBin = Math.Min((int)nowAngle / binDegrees, 180 / binDegrees - 1) * binDegrees;
									var r = contactAck.GetValueOrDefault(nowBin);
									contactAck[nowBin] = (r.Acks + 1, r.Damaged + (damaged ? 1 : 0));
								}

								if (nowAngle > wideAngle && nowDistance < edgeMaxDistance)
									Tally(edgeAck, nowDistance, damaged, req.TargetStill);
							}
						}

						if (req.Bin < 0)
							continue;

						var b = bins[req.Bin];
						var label = $"{(BehaviorId)bcc.BehaviorId} status={command.ExecutionStatus}";
						var perBin = statuses.TryGetValue(req.Bin, out var s) ? s : statuses[req.Bin] = new Dictionary<string, int>();
						perBin[label] = perBin.GetValueOrDefault(label) + 1;

						if (results != null)
						{
							var empty = results.Count == 0;
							var listedZero = !damaged && results.Any(r => r.VictimHandle == req.Target);
							if (!damaged)
							{
								var m = misses.GetValueOrDefault(req.Bin);
								misses[req.Bin] = (m.Empty + (empty ? 1 : 0), m.ListedZero + (listedZero ? 1 : 0), m.OtherOnly + (!empty && !listedZero ? 1 : 0));
							}

							if (req.TargetStill)
							{
								var f = still[req.Bin];
								still[req.Bin] = f with { Damaged = f.Damaged + (damaged ? 1 : 0), Empty = f.Empty + (empty ? 1 : 0), ListedZero = f.ListedZero + (listedZero ? 1 : 0) };
							}
						}

						bins[req.Bin] = b with { Replied = b.Replied + 1, Damaged = b.Damaged + (damaged ? 1 : 0) };
						if (damaged && req.Angle > 60 && wideLanded.Count < 30)
							wideLanded.Add($"  {c.Name} fr{req.Frame}->fr{p.Frame}: {req.Angle:0}deg, {req.Distance:0.0}u");
						continue;
					}

					if (bcc.BehaviorId is not ((uint)BehaviorId.CombatMelee or (uint)BehaviorId.CombatUnarmed))
						continue;

					var target = command.Target?.Instance ?? 0;
					if (target == 0 || !position.TryGetValue(bcc.Actor, out var from) || !position.TryGetValue(target, out var at)
					    || !rotation.TryGetValue(bcc.Actor, out var rot))
						continue;

					var distance = MathF.Sqrt((at.X - from.X) * (at.X - from.X) + (at.Z - from.Z) * (at.Z - from.Z));
					var angle = Relative(rot, from, at);
					if (distance is < minDistance or > maxDistance)
					{
						// Outside the main angle sample, but a contact sample when close and a reach sample when in front.
						if (distance < minDistance || angle <= 45)
							open[key] = new Pending(bcc.Actor, target, -1, angle, distance, from, at, p.Ticks, p.Frame)
								{ TargetStill = !lastMoveTask.TryGetValue(target, out var lt) || p.Ticks - lt > 3 * TimeSpan.TicksPerSecond };
						continue;
					}

					var bin = Math.Min((int)angle / binDegrees, 180 / binDegrees - 1) * binDegrees;
					var cur = bins.GetValueOrDefault(bin);
					bins[bin] = cur with { Sent = cur.Sent + 1 };
					var targetStill = !lastMoveTask.TryGetValue(target, out var lastTask) || p.Ticks - lastTask > 3 * TimeSpan.TicksPerSecond;
					var pending = new Pending(bcc.Actor, target, bin, angle, distance, from, at, p.Ticks, p.Frame) { TargetStill = targetStill };
					if (targetStill)
					{
						var f = still.GetValueOrDefault(bin);
						still[bin] = f with { Sent = f.Sent + 1 };
					}
					open[key] = pending;
					if (angle > 45)
						awaitingTurn.Add(pending);
				}

				foreach (var req in open.Values.Where(r => !r.Answered && r.Bin >= 0))
				{
					var b = bins[req.Bin];
					bins[req.Bin] = b with { NoReply = b.NoReply + 1 };
				}
			}

			Console.WriteLine($"melee-facing: angle between a player's facing and the bearing to its swing's target ({minDistance:0}-{maxDistance:0}u away; 0 = dead ahead, 180 = behind)\n");
			Console.WriteLine("  angle     sent   replied   target damaged   no reply   next move faces target (sent >45deg only)");
			foreach (var (bin, b) in bins)
				Console.WriteLine($"  {bin,3}-{bin + binDegrees,-3} {b.Sent,6} {b.Replied,9} {b.Damaged,16} {b.NoReply,10}   {(bin >= 45 ? b.TurnedToward.ToString() : "")}");

			Console.WriteLine("\nreplies that did not damage the target - what the ack listed instead:");
			Console.WriteLine("  angle     no victims   target listed at 0   only other victims");
			foreach (var (bin, m) in misses)
				Console.WriteLine($"  {bin,3}-{bin + binDegrees,-3} {m.Empty,12} {m.ListedZero,20} {m.OtherOnly,20}");

			Console.WriteLine("\ntarget standing still (no MoveTask in the 3s before the swing), so its tracked position is exact:");
			Console.WriteLine("  angle     sent   target damaged   no victims   target listed at 0");
			foreach (var (bin, f) in still)
				Console.WriteLine($"  {bin,3}-{bin + binDegrees,-3} {f.Sent,6} {f.Damaged,16} {f.Empty,12} {f.ListedZero,20}");

			Console.WriteLine($"\nangle read when the ack arrives (when the server resolved the swing; {minDistance:0}-{maxDistance:0}u, {ackBinDegrees}deg bins):");
			Console.WriteLine("  angle     acks   target damaged");
			foreach (var (bin, r) in atReply)
				Console.WriteLine($"  {bin,3}-{bin + ackBinDegrees,-3} {r.Acks,6} {r.Damaged,16}   {Pct(r.Damaged, r.Acks)}");

			Console.WriteLine($"\nCONTACT: targets under {minDistance:0}u, by angle when sent and when the ack arrived:");
			Console.WriteLine("  angle     sent: acks  damaged          ack: acks  damaged");
			foreach (var bin in contactSent.Keys.Union(contactAck.Keys).Order())
			{
				var a = contactSent.GetValueOrDefault(bin);
				var r = contactAck.GetValueOrDefault(bin);
				Console.WriteLine($"  {bin,3}-{bin + binDegrees,-3} {a.Acks,10} {a.Damaged,8} {Pct(a.Damaged, a.Acks)}   {r.Acks,10} {r.Damaged,8} {Pct(r.Damaged, r.Acks)}");
			}

			Console.WriteLine($"\nCONTACT-EDGE: swings more than {wideAngle:0}deg off facing, by horizontal distance ({edgeBin:0.00}u bins; still = target issued no MoveTask in 3s):");
			Console.WriteLine("  distance     sent: acks  damaged       still  damaged  |   ack: acks  damaged       still  damaged");
			foreach (var d in edgeSent.Keys.Union(edgeAck.Keys).Order())
			{
				var a = edgeSent.GetValueOrDefault(d);
				var r = edgeAck.GetValueOrDefault(d);
				Console.WriteLine($"  {d,4:0.00}-{d + edgeBin,-4:0.00} {a.Acks,10} {a.Damaged,8} {Pct(a.Damaged, a.Acks)} {a.StillAcks,6} {a.StillDamaged,8} {Pct(a.StillDamaged, a.StillAcks)}  |"
				                  + $" {r.Acks,10} {r.Damaged,8} {Pct(r.Damaged, r.Acks)} {r.StillAcks,6} {r.StillDamaged,8} {Pct(r.StillDamaged, r.StillAcks)}");
			}

			foreach (var (label, table) in new[] { ("sent", edgeSent), ("ack", edgeAck) })
			{
				var inside = table.Where(x => x.Key < minDistance).Select(x => x.Value).ToList();
				var outside = table.Where(x => x.Key >= minDistance).Select(x => x.Value).ToList();
				Console.WriteLine($"  at {label}: under {minDistance:0}u {inside.Sum(x => x.Damaged)}/{inside.Sum(x => x.Acks)} {Pct(inside.Sum(x => x.Damaged), inside.Sum(x => x.Acks))},"
				                  + $" {minDistance:0}-{edgeMaxDistance:0}u {outside.Sum(x => x.Damaged)}/{outside.Sum(x => x.Acks)} {Pct(outside.Sum(x => x.Damaged), outside.Sum(x => x.Acks))}");
			}

			Console.WriteLine("\nREACH: swings at a target within 45deg of facing, by horizontal distance when sent (still = target issued no MoveTask in 3s):");
			Console.WriteLine("  distance   acks   damaged        still acks   still damaged");
			foreach (var (d, r) in reach)
				Console.WriteLine($"  {d,4:0.0}-{d + 0.5f,-4:0.0} {r.Sent,6} {r.Damaged,8} {Pct(r.Damaged, r.Sent)}   {r.StillSent,8} {r.StillDamaged,8} {Pct(r.StillDamaged, r.StillSent)}");

			Console.WriteLine($"\nmelee acks whose result block did not parse (counted as not damaging the target): {parseFailures}");

			Console.WriteLine($"\nstill targets damaged beyond 4u (first {farLanded.Count}):");
			farLanded.ForEach(Console.WriteLine);
			if (victimDistances.Count > 0)
			{
				var v = victimDistances.Order().ToList();
				Console.WriteLine($"\ndistance from attacker to every damaged still victim when the ack arrived ({v.Count}, cleave included):");
				Console.WriteLine($"  median {v[v.Count / 2]:0.00}  p90 {v[(int)(v.Count * 0.9)]:0.00}  p99 {v[(int)(v.Count * 0.99)]:0.00}  p99.9 {v[Math.Min(v.Count - 1, (int)(v.Count * 0.999))]:0.00}  max {v[^1]:0.00}");
			}

			Console.WriteLine("\nreplies by bin (behavior and execution_status):");
			foreach (var (bin, s) in statuses)
				Console.WriteLine($"  {bin,3}-{bin + binDegrees,-3} " + string.Join(", ", s.OrderByDescending(x => x.Value).Select(x => $"{x.Key} x{x.Value}")));

			Console.WriteLine($"\nswings beyond 60deg that damaged the target (first {wideLanded.Count}):");
			wideLanded.ForEach(Console.WriteLine);

			static string Pct(int part, int whole) => whole > 0 ? $"{100.0 * part / whole,5:0}%" : "     -";

			static void Tally(SortedDictionary<float, (int Acks, int Damaged, int StillAcks, int StillDamaged)> table, float distance, bool damaged, bool still)
			{
				var bin = (int)(distance / edgeBin) * edgeBin;
				var t = table.GetValueOrDefault(bin);
				table[bin] = (t.Acks + 1, t.Damaged + (damaged ? 1 : 0), t.StillAcks + (still ? 1 : 0), t.StillDamaged + (still && damaged ? 1 : 0));
			}

			static double Relative(Quaternion rotation, Vector3 from, Vector3 at)
			{
				var facing = 2.0 * Math.Atan2(rotation.Y, rotation.W);
				var bearing = Math.Atan2(at.X - from.X, at.Z - from.Z);
				return Math.Abs(double.RadiansToDegrees(Math.Atan2(Math.Sin(bearing - facing), Math.Cos(bearing - facing))));
			}

			static Vector3? TaskDestination(MoveTaskNode node)
			{
				foreach (var child in node.Children)
					if (TaskDestination(child) is { } found)
						return found;

				var w = node.Waypoints;
				return w.Count >= 3
					? new Vector3(BitConverter.UInt32BitsToSingle(w[^3]), BitConverter.UInt32BitsToSingle(w[^2]), BitConverter.UInt32BitsToSingle(w[^1]))
					: null;
			}
		}

		private sealed record Pending(uint Actor, uint Target, int Bin, double Angle, float Distance, Vector3 From, Vector3 At, long Ticks, int Frame)
		{
			public bool Answered { get; set; }
			public bool TargetStill { get; init; }
		}
	}
}
