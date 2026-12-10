using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.Core.Protobuf;
using Faolan.GameServer.Combat;
using Faolan.Importer.Captures;
using Microsoft.Extensions.Logging.Abstractions;

namespace Faolan.Importer.Cli
{
	// `--report combo-rose`: whether the victim's shield rose scales a combo's damage the way it scales a plain swing.
	// Every landed armed player swing on its selected target is split into a plain swing (no combo id), a combo's
	// earlier step and a combo's finisher (its last key, `Combo.Actions`), and each is scored two ways against the
	// victim's last CombatShieldIIR, through CombatShieldRose.ArcOf for the direction the result states:
	//
	//   - the outcome word: 0x16 marks a hit into an arc with no shield on it (the rose's +20%), so on a rose-scaled
	//     hit it agrees with the struck arc's shield count;
	//   - the damage step: within one (player, level, combo, step) group a rose-scaled hit lands x1.2 / x1.0 / x0.67 /
	//     x0.34 of the one-shield hit for 0 / 1 / 2 / 3 shields.
	//
	// The evidence for CombatShieldRose applying to a finisher's whole damage (ComboFinisher.Deliver).
	//
	// Its last table is the finisher's magnitude: each one-shield finisher over the same player's one-shield plain
	// swing at the same level, per combo, against this server's model of it - the swing plus the combo spell's stated
	// hit (CombatService.StatedHit at a mid roll, or ResolveSpellDamage's placeholder where the spell states none),
	// folded into the one number the finisher's ack and DamageResult carry (CombatService.SendNormalAttackResponse).
	public static partial class ReportCli
	{
		private static async Task ComboRose(IReadOnlyList<NamedCapture> captures)
		{
			Dictionary<uint, int> stepCounts;
			Dictionary<uint, (string Name, uint SpellId)> combos;
			using (var db = OpenDb())
			{
				var all = db.Combos.Select(c => new { c.Id, c.Actions, c.Name, c.GameActionId }).ToList();
				stepCounts = all.ToDictionary(c => c.Id, c => ComboActionParser.TryParse(c.Actions, out var seq) ? seq.Count : 0);
				combos = all.ToDictionary(c => c.Id, c => (c.Name ?? "", c.GameActionId));
			}

			var rows = new List<ComboRoseHit>();
			var noRose = 0;
			foreach (var c in captures)
			{
				var players = new HashSet<uint>();
				foreach (var p in c.Packets)
					if (p is { IsDownload: false, IsIirCarrier: true, SubOpcode: BehaviorControlCenterCodec.Opcode } && p.TryParse(BehaviorControlCenterCodec.Parse, out var up))
						players.Add(up.Actor);

				var level = new Dictionary<uint, uint>();
				var rose = new Dictionary<uint, uint>();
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
					    || !players.Contains(bcc.Actor)
					    || bcc.BehaviorId != (uint)BehaviorId.CombatMelee)
						continue;

					AttackResultBlock block;
					CommandMessage args;
					try
					{
						block = AttackResultBlockCodec.Parse(bcc.Tail);
						args = bcc.Args.FromProtobuf<CommandMessage>();
					}
					catch
					{
						continue;
					}

					if (block.Results.Count == 0 || block.Results[0] is not { Damage: > 0 } r || r.VictimHandle != (args.Target?.Instance ?? 0))
						continue;

					if (!seen.Add(Convert.ToHexString(bcc.Tail) + bcc.Actor))
						continue;

					if (r.ResultType is < 0xC9 or > 0xCD)
						continue;

					if (!rose.TryGetValue(r.VictimHandle, out var victimRose) || victimRose == 0)
					{
						noRose++;
						continue;
					}

					var arc = CombatShieldRose.ArcOf((SwingDirection)(r.ResultType - 0xC9));
					var shields = (int)CombatShieldDistribution.Count(victimRose, arc);
					var kind = args.ComboId == 0 ? ComboRoseKind.Plain
						: stepCounts.GetValueOrDefault(args.ComboId) is var n and > 0 && args.ComboAttackNum == n - 1 ? ComboRoseKind.Finisher
						: stepCounts.GetValueOrDefault(args.ComboId) > 0 ? ComboRoseKind.Step
						: ComboRoseKind.Undirected;
					rows.Add(new ComboRoseHit(c.Name, bcc.Actor, level.GetValueOrDefault(bcc.Actor), args.ComboId, args.ComboAttackNum, kind, r.Damage, r.Outcome, shields, r.K1, r.K2, block.Middle[2]));
				}
			}

			Console.WriteLine($"landed player swings on the selected target with a known victim rose: {rows.Count} (no rose yet: {noRose})");
			Console.WriteLine();
			Console.WriteLine("outcome 0x16 (unguarded) against the struck arc's shield count:");
			Console.WriteLine("  kind          n   0-shield hits  with 0x16   guarded hits  with 0x16");
			foreach (var g in rows.GroupBy(r => r.Kind).OrderBy(g => g.Key))
			{
				var bare = g.Where(r => r.Shields == 0).ToList();
				var guarded = g.Where(r => r.Shields > 0).ToList();
				Console.WriteLine($"  {g.Key,-11} {g.Count(),4}   {bare.Count,13}  {bare.Count(r => r.Outcome == UnguardedOutcome),9}   {guarded.Count,12}  {guarded.Count(r => r.Outcome == UnguardedOutcome),9}");
			}

			// The damage step: in each (player, level, combo, step) group, each hit over the group's one-shield median.
			// Outcomes other than 0 and 0x16 are separate effects (0x8 a glancing quarter, 0x1 +3), so they stay out.
			Console.WriteLine();
			Console.WriteLine("damage over the same group's one-shield median, by the struck arc's shields (rose: 1.20 / 1.00 / 0.67 / 0.34):");
			Console.WriteLine("  kind         shields    n  median  p25    p75");
			foreach (var kind in rows.Select(r => r.Kind).Distinct().Order())
			{
				var ratios = new Dictionary<int, List<double>>();
				foreach (var g in rows.Where(r => r.Kind == kind && (kind == ComboRoseKind.Finisher || r.Outcome is 0 or UnguardedOutcome))
					         .GroupBy(r => (r.Capture, r.Player, r.Level, r.ComboId, r.Step)))
				{
					var one = g.Where(r => r.Shields == 1).Select(r => (double)r.Damage).ToList();
					if (one.Count == 0)
						continue;

					var neutral = Quantile(one, .5);
					foreach (var r in g)
						(ratios.TryGetValue(r.Shields, out var list) ? list : ratios[r.Shields] = []).Add(r.Damage / neutral);
				}

				foreach (var (s, list) in ratios.OrderBy(x => x.Key))
					Console.WriteLine($"  {kind,-11} {s,7} {list.Count,5}  {Quantile(list, .5),5:0.00}  {Quantile(list, .25),5:0.00}  {Quantile(list, .75),5:0.00}");
			}

			Console.WriteLine();
			Console.WriteLine("outcome words by kind and the struck arc's shields:");
			foreach (var g in rows.GroupBy(r => (r.Kind, r.Shields)).OrderBy(g => g.Key))
				Console.WriteLine($"  {g.Key.Kind,-11} {g.Key.Shields}: " + string.Join("  ", g.GroupBy(r => r.Outcome).OrderBy(o => o.Key).Select(o => $"0x{o.Key:X2} x{o.Count()}")));

			await FinisherMagnitudes(rows, combos);

			// The words around the damage and middle word 2 (bit 5 = 0x20), by kind: what a finisher's record says that a
			// plain swing's does not.
			Console.WriteLine();
			Console.WriteLine("result words (outcome, K1, K2) and middle word 2, by kind:");
			foreach (var g in rows.GroupBy(r => r.Kind).OrderBy(g => g.Key))
			{
				Console.WriteLine($"  {g.Key,-11} (outcome,K1,K2): " + string.Join("  ", g.GroupBy(r => (r.Outcome, r.K1, r.K2)).OrderByDescending(o => o.Count()).Take(12)
					.Select(o => $"({o.Key.Outcome},{o.Key.K1},{o.Key.K2}) x{o.Count()}")));
				Console.WriteLine($"  {g.Key,-11} K1 by struck-arc shields: " + string.Join("  ", g.GroupBy(r => (r.Shields, r.K1)).OrderBy(o => o.Key).Select(o => $"s{o.Key.Shields}/k{o.Key.K1} x{o.Count()}")));
				Console.WriteLine($"  {g.Key,-11} K1: " + string.Join("  ", g.GroupBy(r => r.K1).OrderBy(o => o.Key).Select(o => $"{o.Key} x{o.Count()}"))
				                  + "   word2: " + string.Join("  ", g.GroupBy(r => r.Flags).OrderBy(o => o.Key).Select(o => $"0x{o.Key:X2} x{o.Count()}")));
			}

			Console.WriteLine();
			Console.WriteLine("finisher hits, one row each (capture, player level, combo, shields, outcome, damage x100):");
			foreach (var r in rows.Where(r => r.Kind == ComboRoseKind.Finisher).OrderBy(r => r.ComboId).ThenBy(r => r.Shields).Take(60))
				Console.WriteLine($"  {Trunc(r.Capture, 26),-26} L{r.Level,-3} combo {r.ComboId,8}  {r.Shields} shield(s)  outcome 0x{r.Outcome:X2}  {r.Damage,7}");
		}

		// One-shield hits only, so the rose moves neither side; the plain swing is outcome 0 as well (no glancing or bonus
		// outcome), while a finisher states its own outcome words (0x03-0x08), so it is not filtered on them.
		private static async Task FinisherMagnitudes(List<ComboRoseHit> rows, Dictionary<uint, (string Name, uint SpellId)> combos)
		{
			var pool = new SpellPoolEffects(new DatabaseRepository(new ReportContextFactory()), NullLogger.Instance);
			var plain = rows.Where(r => r is { Kind: ComboRoseKind.Plain, Shields: 1, Outcome: 0 })
				.GroupBy(r => (r.Capture, r.Player, r.Level))
				.ToDictionary(g => g.Key, g => Quantile([.. g.Select(r => (double)r.Damage)], .5));

			Console.WriteLine();
			Console.WriteLine("finisher magnitude: one-shield finishers over the same player's one-shield plain swing (same capture, level),");
			Console.WriteLine("against this server's swing + combo-spell hit (display units; hit = the spell's stated hit at a mid roll, '*' = placeholder):");
			Console.WriteLine("  combo                                                     n  lvl   plain  finisher  retail x  model hit  model x");
			var all = new List<(double Retail, double Model)>();
			foreach (var g in rows.Where(r => r is { Kind: ComboRoseKind.Finisher, Shields: 1 } && plain.ContainsKey((r.Capture, r.Player, r.Level)))
				         .GroupBy(r => r.ComboId).OrderBy(g => combos.GetValueOrDefault(g.Key).Name, StringComparer.Ordinal))
			{
				var (name, spellId) = combos.GetValueOrDefault(g.Key);
				var level = (uint)Quantile([.. g.Select(r => (double)r.Level)], .5);
				var swing = Quantile([.. g.Select(r => plain[(r.Capture, r.Player, r.Level)])], .5) / 100;
				var finisher = Quantile([.. g.Select(r => (double)r.Damage)], .5) / 100;
				var stated = CombatService.StatedHit(await pool.ForSpellBase(spellId, level), level, 50);
				var hit = CombatResolver.ResolveSpellDamage(spellId, (ushort)level, spellHit: stated);
				var model = (swing + hit) / swing;
				all.Add((finisher / swing, model));
				Console.WriteLine($"  {Trunc(name, 56),-56} {g.Count(),3}  {level,3}  {swing,6:0.0}  {finisher,8:0.0}  {finisher / swing,8:0.00}  {hit,8}{(stated > 0 ? " " : "*")}  {model,7:0.00}");
			}

			if (all.Count > 0)
				Console.WriteLine($"  median over combos: retail x{Quantile([.. all.Select(a => a.Retail)], .5):0.00}, model x{Quantile([.. all.Select(a => a.Model)], .5):0.00}");
		}

		private enum ComboRoseKind
		{
			Plain,
			Step,
			Finisher,
			Undirected
		}

		private sealed record ComboRoseHit(string Capture, uint Player, uint Level, uint ComboId, uint Step, ComboRoseKind Kind, uint Damage, uint Outcome, int Shields, uint K1, uint K2, uint Flags);
	}
}
