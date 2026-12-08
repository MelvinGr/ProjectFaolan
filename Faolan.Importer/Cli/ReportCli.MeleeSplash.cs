using System;
using System.Collections.Generic;
using System.Linq;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Protobuf;
using Faolan.Importer.Captures;
using Faolan.GameServer.Combat;

namespace Faolan.Importer.Cli
{
	// `--report melee-splash`: what a swing's secondary victims take against its selected target. Every captured attack
	// ack lists its victims, the selected target's result first (AttackResultBlockCodec), so each secondary's damage
	// reads directly against the primary's in the same swing. Prints the ratio by secondary count beside
	// CombatResolver.SplashDamageFactor, by swing direction, and whether the primary itself takes less on a swing that
	// also hits others. The evidence behind CombatResolver.SplashDamageFactor.
	public static partial class ReportCli
	{
		private static void MeleeSplash(IReadOnlyList<NamedCapture> captures)
		{
			var byCount = new SortedDictionary<int, List<double>>();
			var byDirection = new SortedDictionary<uint, List<double>>();
			// Per capture and attacker, the primary's damage on single-victim against multi-victim swings.
			var primaries = new Dictionary<(string Capture, uint Attacker), (List<uint> Single, List<uint> Multi)>();
			// Why a block failed to parse, so a gap in the decode is visible rather than silently dropped.
			var failures = new Dictionary<string, int>(StringComparer.Ordinal);
			int acks = 0, unparsed = 0, multi = 0, primaryNotFirst = 0;

			foreach (var c in captures)
			{
				// One swing can reach a dump twice (a resent frame); count each ack once.
				var seen = new HashSet<string>(StringComparer.Ordinal);
				foreach (var p in c.Packets)
				{
					if (p is not { IsDownload: true, IsIirCarrier: true, SubOpcode: BehaviorControlCenterCodec.Opcode })
						continue;

					if (!p.TryParse(BehaviorControlCenterCodec.Parse, out var bcc)
					    || bcc.BehaviorId is not ((uint)BehaviorId.CombatMelee or (uint)BehaviorId.CombatRanged or (uint)BehaviorId.CombatUnarmed))
						continue;

					acks++;
					AttackResultBlock block;
					uint selected;
					try
					{
						block = AttackResultBlockCodec.Parse(bcc.Tail);
						selected = bcc.Args.FromProtobuf<CommandMessage>().Target?.Instance ?? 0;
					}
					catch (Exception e)
					{
						unparsed++;
						var reason = $"{(BehaviorId)bcc.BehaviorId}: {e.GetType().Name}: {e.Message}";
						failures[reason] = failures.GetValueOrDefault(reason) + 1;
						continue;
					}

					if (block.Results.Count == 0 || selected == 0)
						continue;

					if (block.Results[0].VictimHandle != selected)
					{
						primaryNotFirst++;
						continue;
					}

					if (!seen.Add(Convert.ToHexString(bcc.Tail) + bcc.Actor))
						continue;

					var primary = block.Results[0];
					var key = (c.Name, bcc.Actor);
					if (!primaries.TryGetValue(key, out var lists))
						primaries[key] = lists = ([], []);
					(block.Results.Count == 1 ? lists.Single : lists.Multi).Add(primary.Damage);

					if (block.Results.Count < 2 || primary.Damage == 0)
						continue;

					multi++;
					var secondaries = block.Results.Count - 1;
					foreach (var r in block.Results.Skip(1))
					{
						var ratio = (double)r.Damage / primary.Damage;
						(byCount.TryGetValue(secondaries, out var l) ? l : byCount[secondaries] = []).Add(ratio);
						(byDirection.TryGetValue(primary.ResultType, out var d) ? d : byDirection[primary.ResultType] = []).Add(ratio);
					}
				}
			}

			Console.WriteLine($"attack acks: {acks}; unparsed result blocks: {unparsed}; selected target not the first result: {primaryNotFirst}");
			foreach (var (reason, count) in failures.OrderByDescending(f => f.Value).Take(10))
				Console.WriteLine($"  {count,6}x  {reason}");

			Console.WriteLine($"swings with secondaries: {multi}");
			Console.WriteLine();
			Console.WriteLine("secondary damage / the selected target's, by how many secondaries the swing hit");
			Console.WriteLine("secondaries   swings    p25   median    p75   SplashDamageFactor");
			foreach (var (count, ratios) in byCount)
				Console.WriteLine($"{count,11} {ratios.Count / count,8} {Quantile(ratios, .25),6:0.00} {Quantile(ratios, .5),8:0.00} {Quantile(ratios, .75),6:0.00} {CombatResolver.SplashDamageFactor(count),12:0.00}");

			Console.WriteLine();
			Console.WriteLine("by the swing's direction code");
			foreach (var (direction, ratios) in byDirection)
				Console.WriteLine($"  0x{direction:X2}  n={ratios.Count,-6} median {Quantile(ratios, .5):0.00}");

			// Whether the primary itself takes less when others share the swing: the median of each attacker's
			// multi-victim primaries over its single-victim ones, for attackers with enough of both.
			var shifts = primaries.Values.Where(l => l.Single.Count >= 20 && l.Multi.Count >= 20)
				.Select(l => (double)Quantile(l.Multi.Select(x => (double)x).ToList(), .5) / Quantile(l.Single.Select(x => (double)x).ToList(), .5))
				.ToList();
			Console.WriteLine();
			Console.WriteLine(shifts.Count == 0
				? "primary on multi- vs single-victim swings: no attacker with 20 of each"
				: $"primary on multi- vs single-victim swings (median ratio per attacker): {string.Join(", ", shifts.Select(s => s.ToString("0.00")))}");
		}

		private static double Quantile(List<double> values, double q)
		{
			if (values.Count == 0)
				return double.NaN;

			var sorted = values.Order().ToList();
			return sorted[(int)(q * (sorted.Count - 1))];
		}
	}
}
