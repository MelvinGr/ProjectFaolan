using System;
using System.Collections.Generic;
using System.Linq;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.Economy;
using Faolan.Importer.Captures;

namespace Faolan.Importer.Cli
{
	// `--report weapon-set`: what does a captured weapon-set swap put on the wire?
	//
	// A swap is `BehaviorId.SwapAlternateEquipmentCommand` (46), followed by `DispatchSetItemStat` records - one stat
	// on one container slot each. This report prints the whole (kind, slot, stat) alphabet of those records and, per
	// capture, the `Equipped` weapon-slot records that sit next to a swap.
	//
	// What it shows: the swap re-stamps (stat 0x17, the per-slot record id) each weapon cell that holds an item after
	// the exchange, so a lone weapon alternates 6 <-> 20 from one press to the next. Retail trades the two sets' cells
	// rather than flipping a flag: the drawn set is always the one in 6/8, so there is no per-character state to
	// recover, and `Character.ActiveWeaponSet` stays Primary. At login every equipped slot carries stat 0x17 as its
	// ordinary registration, so a snapshot marks no set either - none is needed. The server's side of the exchange is
	// `EquipmentService.PersistWeaponSetSwap`.
	public static partial class ReportCli
	{
		// The weapon slots, from `NpcWeapon` / `CharacterEquipmentSlot`: the melee pair and the ranged pair.
		private static readonly uint[] WeaponSetSlots = [6, 8, 20, 21];

		private static void WeaponSetReport(IReadOnlyList<NamedCapture> captures)
		{
			var byShape = new Dictionary<(ContainerKind Kind, uint Slot, uint Stat), List<uint>>();
			var nearSwap = new List<(string Capture, int Index, SetItemStat Stat)>();
			var swaps = 0;
			var setItemStats = 0;

			foreach (var capture in captures)
			{
				// Packet index of every swap command, so a SetItemStat can be called "near" one.
				var swapAt = new List<int>();
				for (var i = 0; i < capture.Packets.Count; i++)
				{
					var p = capture.Packets[i];
					if (p is not { IsIirCarrier: true, SubOpcode: BehaviorControlCenterCodec.Opcode })
						continue;

					if (p.TryParse(BehaviorControlCenterCodec.Parse, out var bcc) && bcc.BehaviorId == (uint)BehaviorId.SwapAlternateEquipmentCommand)
						swapAt.Add(i);
				}

				swaps += swapAt.Count;

				for (var i = 0; i < capture.Packets.Count; i++)
				{
					var p = capture.Packets[i];
					if (!p.IsDownload || p.WireOpcode != CapturedPacket.Wire(GameCharInterfaceMethods.DispatchSetItemStat))
						continue;

					SetItemStat stat;
					try
					{
						stat = SetItemStatCodec.Parse(p.Body);
					}
					catch (Core.Extensions.CodecParseException)
					{
						continue; // a body the dump cut short, or a colliding wire opcode - not a grammar failure
					}

					setItemStats++;
					var key = (stat.Container, stat.Slot, stat.StatId);
					if (!byShape.TryGetValue(key, out var values))
						byShape[key] = values = [];

					values.Add(stat.Value);

					// The load-bearing window: a SetItemStat within 20 packets of a swap command is the one the swap
					// is accompanied by.
					if (swapAt.Any(s => Math.Abs(s - i) <= 20))
						nearSwap.Add((capture.Name, i, stat));
				}
			}

			Console.WriteLine($"{setItemStats:N0} captured DispatchSetItemStat record(s) over {captures.Count} captures; "
			                  + $"{swaps} SwapAlternateEquipmentCommand record(s).");
			Console.WriteLine();

			Console.WriteLine("the whole (containerKind, slot, statId) alphabet, most-seen first:");
			foreach (var ((kind, slot, statId), values) in byShape.OrderByDescending(kv => kv.Value.Count).Take(20))
			{
				var weapon = WeaponSetSlots.Contains(slot) ? " <- a WEAPON slot" : "";
				Console.WriteLine($"  kind={kind,-5} slot={slot,-5} stat=0x{statId:X4}  x{values.Count,-5} values=[{string.Join(",", values.Distinct().Order().Take(6))}]{weapon}");
			}

			Console.WriteLine();
			Console.WriteLine("⭐ the EQUIPPED weapon cells re-stamped at a SWAP, in capture order - each is a cell holding");
			Console.WriteLine("   an item after the two sets traded cells:");
			foreach (var g in nearSwap.GroupBy(x => x.Capture).OrderBy(g => g.Key, StringComparer.Ordinal))
			{
				var seq = g.OrderBy(x => x.Index)
					.Where(x => x.Stat.Container == ContainerKind.Equipped && WeaponSetSlots.Contains(x.Stat.Slot))
					.ToList();
				if (seq.Count == 0)
					continue;

				Console.WriteLine($"  {Trim(g.Key, 58),-58} slots {string.Join("->", seq.Select(x => x.Stat.Slot))}");
			}

			Console.WriteLine();
			Console.WriteLine(byShape.Keys.Any(k => WeaponSetSlots.Contains(k.Slot))
				? "  A weapon slot DOES carry a slot stat - read the alphabet above before calling any of it the drawn flag."
				: "  ⛔ NO captured DispatchSetItemStat targets a weapon slot at all, so this message shows no swap.");
		}
	}
}
