using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Threading.Tasks;
using Faolan.Core.Crypt;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Protobuf;
using Faolan.Importer.Captures;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Importer.Cli
{
	// `--report npc-weapon-swap`: what an archer does at melee range. It rebuilds every captured weapon change of a creature
	// with our own codec, compares the weapons in the spawn record of a creature that changed weapon with what it held,
	// prints how far away the targets of an archer's blows and shots were and what a blow deals against a shot, and lists
	// the sidearms each archer type drew (the table in NpcSidearmCatalog).
	//
	// It reads one capture at a time and skips those with no weapon change or bow shot in them, since the corpus does not fit in memory.
	// A distance is counted only when the target was seen moving within the last second and the archer has a position: the
	// end of its last MoveTask, which is where an attacking creature stands. It is coarser than the live positions, so a
	// few blows read as landing from further out than they did.
	public static partial class ReportCli
	{
		private const uint PutAwayAction = 41842;
		private const uint DrawAction = 41843;
		private const uint FistsMark = 0;

		private sealed class SwapCensus
		{
			public int Rebuilt, Unlisted;
			public readonly List<string> Wrong = [];
			public readonly List<(uint Type, bool Shot, float Distance)> Attacks = [];
			// (type, main, off) of each creature seen with a sidearm out. A main of 0 is fists.
			public readonly List<(uint Type, uint Main, uint Off)> Sidearms = [];
			// Spawn records of a handle whose creature had changed its main hand: whether they state what it held.
			public readonly List<(bool Sidearm, bool Same)> Respawns = [];
			// Damage of plain (no combo) landed attacks, by creature type and target.
			public readonly Dictionary<(uint Type, uint Target), (List<uint> Blows, List<uint> Shots)> Damage = [];
		}

		private static async Task<int> NpcWeaponSwap(string capturesDir)
		{
			Dictionary<uint, Item> items;
			Dictionary<uint, string> names;
			await using (var db = OpenDb())
			{
				items = await db.Items.AsNoTracking().ToDictionaryAsync(i => i.Id);
				names = await db.NpcTemplates.AsNoTracking().ToDictionaryAsync(t => t.TemplateId, t => t.Name ?? "?");
			}

			var results = new ConcurrentBag<SwapCensus>();
			var read = 0;
			await Parallel.ForEachAsync(Directory.EnumerateFiles(capturesDir, "*.tshark.json").OrderByDescending(f => new FileInfo(f).Length),
				new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 8) }, async (file, token) =>
				{
					System.Threading.Interlocked.Increment(ref read);
					if (await HasWeaponChange(file, token))
						results.Add(SwapsOf(TsharkCaptureReader.Read(file), items));
				});

			Console.WriteLine($"=== npc weapon swaps: {read} captures, {results.Count} with a weapon change or a bow shot ===");
			var wrong = results.SelectMany(r => r.Wrong).ToList();
			Console.WriteLine($"weapon-change records rebuilt byte-exact: {results.Sum(r => r.Rebuilt)}; different: {wrong.Count}; of an item the database does not hold: {results.Sum(r => r.Unlisted)}");
			foreach (var line in wrong.Take(10))
				Console.WriteLine($"  {line}");

			Console.WriteLine("\nweapons in the next spawn record of a creature that changed its main hand:");
			foreach (var held in results.SelectMany(r => r.Respawns).GroupBy(r => r.Sidearm).OrderByDescending(g => g.Key))
				Console.WriteLine($"  held {(held.Key ? "a sidearm" : "its bow"),-10} the same: {held.Count(r => r.Same)}; other weapons (a new creature under the handle): {held.Count(r => !r.Same)}");

			var ratios = results.SelectMany(r => r.Damage).Where(d => d.Value.Blows.Count >= 3 && d.Value.Shots.Count >= 3)
				.Select(d => (d.Key.Type, Ratio: Median(d.Value.Blows.Select(x => (double)x)) / Median(d.Value.Shots.Select(x => (double)x)))).ToList();
			var byType = ratios.GroupBy(r => r.Type).Select(g => Median(g.Select(r => r.Ratio))).ToList();
			if (byType.Count > 0)
				Console.WriteLine($"\na plain blow against a plain shot, same creature type, target and capture: {ratios.Count} pairings of {byType.Count} types, median type {Median(byType):0.00}");

			var never = results.SelectMany(r => r.Attacks).GroupBy(a => a.Type).Where(g => g.All(a => a.Shot) && g.Any(a => a.Distance <= 3)).OrderByDescending(g => g.Count(a => a.Distance <= 3));
			Console.WriteLine("\nshots within 3u by creatures that never strike:");
			foreach (var type in never)
				Console.WriteLine($"  {type.Key,-9} {names.GetValueOrDefault(type.Key, "?"),-30} {type.Count(a => a.Distance <= 3)} of {type.Count()}");

			Console.WriteLine("\nhow far the target was (creatures that both shoot and strike):");
			foreach (var type in results.SelectMany(r => r.Attacks).GroupBy(a => a.Type).Where(g => g.Any(a => a.Shot) && g.Any(a => !a.Shot)).OrderByDescending(g => g.Count()).Take(40))
				Console.WriteLine($"  {type.Key,-9} {names.GetValueOrDefault(type.Key, "?"),-30} blows {Spread(type.Where(a => !a.Shot)),-34} shots {Spread(type.Where(a => a.Shot))}");

			Console.WriteLine("\nsidearms by type (main/off x creatures):");
			foreach (var type in results.SelectMany(r => r.Sidearms).GroupBy(s => s.Type).OrderBy(g => g.Key))
				Console.WriteLine($"  {type.Key,-9} {names.GetValueOrDefault(type.Key, "?"),-30} " + string.Join(", ", type.GroupBy(s => (s.Main, s.Off)).OrderByDescending(g => g.Count())
					.Select(g => (g.Key.Main == FistsMark ? "fists" : $"{g.Key.Main}/{g.Key.Off}") + $" x{g.Count()}")));

			return wrong.Count == 0 ? 0 : 1;

			static double Median(IEnumerable<double> values)
			{
				var v = values.Order().ToList();
				return (v[(v.Count - 1) / 2] + v[v.Count / 2]) / 2;
			}

			static string Spread(IEnumerable<(uint Type, bool Shot, float Distance)> attacks)
			{
				var d = attacks.Select(a => a.Distance).Order().ToList();
				return $"{d.Count,4}: {d.Count(x => x <= 3),4} within 3u, median {d[d.Count / 2]:0.0}";
			}
		}

		// Whether the dump's text holds the start of a weapon change's args or a bow shot's, without parsing it: bcc_action_id
		// 41842, 41843 or 77813 to 77817.
		private static async Task<bool> HasWeaponChange(string file, System.Threading.CancellationToken token)
		{
			var marks = new[] { "08f2c602", "08f3c602", "08F2C602", "08F3C602", "f5df04", "f6df04", "f7df04", "f8df04", "f9df04", "F5DF04", "F6DF04", "F7DF04", "F8DF04", "F9DF04" }.Select(Encoding.ASCII.GetBytes).ToArray();
			const int overlap = 7;
			var buffer = new byte[4 << 20];
			var kept = 0;
			await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan | FileOptions.Asynchronous);
			while (await stream.ReadAsync(buffer.AsMemory(kept), token) is var n and > 0)
			{
				var filled = kept + n;
				if (marks.Any(m => buffer.AsSpan(0, filled).IndexOf(m) >= 0))
					return true;

				kept = Math.Min(overlap, filled);
				buffer.AsSpan(filled - kept, kept).CopyTo(buffer);
			}

			return false;
		}

		private static SwapCensus SwapsOf(List<CapturedPacket> packets, IReadOnlyDictionary<uint, Item> items)
		{
			var census = new SwapCensus();
			var archers = new Dictionary<uint, (uint Type, bool Counted)>();
			var position = new Dictionary<uint, (Vector3 At, long Ticks)>();
			// What each archer took in hand at its last change, and when: the two hands' records share an instant.
			var hands = new Dictionary<uint, (uint Main, uint Off, bool Changed)>();
			// Everything in each creature's two hands as its spawn record and its weapon changes have it.
			var held = new Dictionary<uint, (uint Main, uint Off, bool Changed)>();

			foreach (var p in packets)
			{
				if (!p.IsIirCarrier)
					continue;

				switch (p.SubOpcode)
				{
					case SimpleCharFullUpdateCodec.Opcode when p.IsDownload && p.TryParse(SimpleCharFullUpdateCodec.Parse, out var spawn):
						position[spawn.Handle] = (spawn.Position, p.Ticks);
						if (spawn.Character is { npc_stats: not null, player_stats: null })
							Respawned(spawn);
						archers.Remove(spawn.Handle);
						hands.Remove(spawn.Handle);
						if (spawn.Character is { npc_stats: { } stats, player_stats: null } body
						    && body.InventoryEntries.Any(e => e.Pos == 6 && e.Item != null && IsRangedItem(items, e.Item.Template1)))
							archers[spawn.Handle] = (stats.TemplateId, false);
						break;

					case CharDCMoveCodec.Opcode when p.TryParse(CharDCMoveCodec.Parse, out var move):
						position[move.Handle] = (move.Position, p.Ticks);
						break;

					case MoveTaskCodec.Opcode when p.IsDownload && p.TryParse(MoveTaskCodec.Parse, out var task) && TryTaskDestination(task, out var to):
						position[task.Handle] = (to, p.Ticks);
						break;

					case BehaviorControlCenterCodec.Opcode when p.IsDownload && p.TryParse(BehaviorControlCenterCodec.Parse, out var bcc) && bcc.Seq == BehaviorAnimations.SeqBegin:
						Behaviour(p, bcc);
						break;
				}
			}

			return census;

			void Respawned(SimpleCharFullUpdateIIR spawn)
			{
				uint Worn(uint pos) => spawn.Character.InventoryEntries.FirstOrDefault(e => e.Pos == pos)?.Item?.Template1 ?? 0;
				var now = (Main: Worn(6), Off: Worn(8), Changed: false);
				if (held.TryGetValue(spawn.Handle, out var before) && before.Changed)
					census.Respawns.Add((!IsRangedItem(items, before.Main), (before.Main, before.Off) == (now.Main, now.Off)));
				held[spawn.Handle] = now;
			}

			void Behaviour(CapturedPacket p, BehaviorControlCenterIIR bcc)
			{
				if (bcc.BehaviorId is not ((uint)BehaviorId.Equip or (uint)BehaviorId.CombatMelee or (uint)BehaviorId.CombatRanged or (uint)BehaviorId.CombatUnarmed))
					return;

				var args = bcc.Args.FromProtobuf<CommandMessage>();
				if (bcc.BehaviorId == (uint)BehaviorId.Equip)
				{
					// A player's own weapon change states the client's request number too, and other flags.
					if (args.BccActionId is not (PutAwayAction or DrawAction) || args.CommandqueueClientId != 0 || bcc.Tail.Length != 88)
						return;

					Rebuild(p, bcc, args);
					var (from, to, item) = (bcc.Tail.ReadU32Be(0), bcc.Tail.ReadU32Be(4), bcc.Tail.ReadU32Be(8));
					var draws = args.BccActionId == DrawAction;
					var slot = draws ? to : from;
					if (held.TryGetValue(bcc.Actor, out var both))
						held[bcc.Actor] = slot switch
						{
							6 => (draws ? item : 0, both.Off, true),
							8 => (both.Main, draws ? item : 0, both.Changed),
							_ => both
						};

					if (!archers.ContainsKey(bcc.Actor))
						return;

					var hand = hands.GetValueOrDefault(bcc.Actor);
					if (slot == 6)
						hand = (draws ? item : FistsMark, 0, !draws || !IsRangedItem(items, item));
					else if (slot == 8 && draws && hand.Changed && items.GetValueOrDefault(item)?.SearchCategory != 30028)
						hand.Off = item;
					hands[bcc.Actor] = hand;
					return;
				}

				if (!archers.TryGetValue(bcc.Actor, out var archer))
					return;

				// The creature's sidearm is counted once, at the first blow it strikes with it.
				if (bcc.BehaviorId != (uint)BehaviorId.CombatRanged && !archer.Counted && hands.TryGetValue(bcc.Actor, out var drawn) && drawn.Changed)
				{
					census.Sidearms.Add((archer.Type, drawn.Main, drawn.Off));
					archers[bcc.Actor] = (archer.Type, true);
				}

				Damage(archer.Type, bcc, args);
				if (args.Target is { } target && position.TryGetValue(target.Instance, out var at) && p.Ticks - at.Ticks < TimeSpan.TicksPerSecond
				    && position.TryGetValue(bcc.Actor, out var stands))
				{
					var d = new Vector2(at.At.X - stands.At.X, at.At.Z - stands.At.Z).Length();
					census.Attacks.Add((archer.Type, bcc.BehaviorId == (uint)BehaviorId.CombatRanged, d));
				}
			}

			void Damage(uint type, BehaviorControlCenterIIR bcc, CommandMessage args)
			{
				if (args.Target is not { } target || args.ComboId != 0)
					return;

				AttackResultBlock block;
				try
				{
					block = AttackResultBlockCodec.Parse(bcc.Tail);
				}
				catch (CodecParseException)
				{
					return;
				}

				if (block.Results.LastOrDefault(r => r.VictimHandle == target.Instance).Damage is not (var damage and > 0))
					return;

				if (!census.Damage.TryGetValue((type, target.Instance), out var hits))
					census.Damage[(type, target.Instance)] = hits = ([], []);
				(bcc.BehaviorId == (uint)BehaviorId.CombatRanged ? hits.Shots : hits.Blows).Add(damage);
			}

			void Rebuild(CapturedPacket p, BehaviorControlCenterIIR bcc, CommandMessage args)
			{
				var tail = bcc.Tail;
				BehaviorControlCenterIIR ours;
				if (args.BccActionId == PutAwayAction)
				{
					ours = BehaviorAnimations.NpcPutAway(bcc.Actor, args.CommandqueueServerId, tail.ReadU32Be(0), tail.ReadU32Be(4));
				}
				else if (items.TryGetValue(tail.ReadU32Be(8), out var item))
				{
					ours = BehaviorAnimations.NpcDraw(bcc.Actor, args.CommandqueueServerId, tail.ReadU32Be(0), tail.ReadU32Be(4), item.Id, tail.ReadU32Be(20),
						AcgHash.ForWire(item.Id, item.Hash), item.Key);
				}
				else
				{
					census.Unlisted++;
					return;
				}

				var built = BehaviorControlCenterCodec.Build(ours);
				var captured = BehaviorControlCenterCodec.Build(bcc);
				if (built.AsSpan().SequenceEqual(captured))
					census.Rebuilt++;
				else
					census.Wrong.Add($"frame {p.Frame}: {Convert.ToHexStringLower(captured)}\n      ours: {Convert.ToHexStringLower(built)}");
			}
		}

		private static bool IsRangedItem(IReadOnlyDictionary<uint, Item> items, uint template)
		{
			return items.GetValueOrDefault(template)?.SearchCategory is 30017 or 30018 or 30019;
		}
	}
}
