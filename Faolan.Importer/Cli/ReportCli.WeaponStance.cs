using System;
using System.Collections.Generic;
using System.Linq;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.Economy;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.Core.Protobuf;
using Faolan.Importer.Captures;

namespace Faolan.Importer.Cli
{
	// `--report weapon-stance`: which draw/sheathe animation does retail play for which weapons?
	//
	// The player's combat stance is a `Transition` BCC (behaviour 1, form 4) on the player's own handle whose tail opens
	// with the stance pair: (4, 1) draws the weapon, (1, 4) sheathes it. This joins each one to the templates in the main and
	// off hand at that moment, printed as `<Items.SearchCategory>:<template>`, so a row shows which loadout plays which
	// action. The timing words split by the character's sex, not by weapon (CombatStances); a row that pairs one template
	// with two timings is two characters. The sex column is the character's own spawn's `CharacterStats.sex`.
	//
	// The hands are followed through the whole session, not only at login: the snapshot's equipped and bag containers,
	// every DispatchAddItem into them, the server's `Equip` BCC (behaviour 9) that moves an item between an equip slot and
	// a bag cell (EquippedToInventory 42010 / EquippedToBag 41842 tail [slot][cell], InventoryToEquipped 42011 /
	// BagToEquipped 41843 tail [cell][slot]), DispatchRemoveItem, and DispatchSetItemStat(stat 23), which hands the moved
	// item a new record id. An item keeps its template across a move, so an unknown record id never blanks a slot the
	// report already knows.
	public static partial class ReportCli
	{
		private const uint ItemRecordIdStat = 23;
		private const uint MainHandSlot = 6;
		private const uint OffHandSlot = 8;

		private static void WeaponStance(IReadOnlyList<NamedCapture> captures)
		{
			using var db = OpenDb();
			var category = db.Items.Where(i => i.SearchCategory != 0).ToDictionary(i => i.Id, i => i.SearchCategory);

			var rows = new Dictionary<(string Dir, uint Action, uint? Recharge, uint? Activation, string Sex, string Main, string Off), int>();
			var unknownSlots = 0;

			foreach (var c in captures)
			{
				var template = new Dictionary<uint, uint>(); // record id -> template
				// (owner, container, slot) -> template; 0 = occupied by an item whose template is not known
				var held = new Dictionary<(uint Owner, ContainerKind Container, uint Slot), uint>();
				var owners = new HashSet<uint>();
				var sex = new Dictionary<uint, Sex>(); // character handle -> its spawn's sex

				foreach (var p in c.Packets)
				{
					if (!p.IsDownload)
						continue;

					if (p.WireOpcode == CapturedPacket.Wire(GameCharInterfaceMethods.DispatchAddItem))
					{
						AddItem? add = null;
						try
						{
							add = AddItemCodec.Parse(p.Body);
						}
						catch (Exception)
						{
							// another method sharing this index on a different interface
						}

						if (add?.Entry?.ItemData is not { } data)
							continue;

						if (add.Entry.StatLists.FirstOrDefault(s => s.Stat == ItemRecordIdStat) is { } rec)
							template[rec.Value] = data.Template1;
						held[(add.CharId, add.Container, add.ItemPos)] = data.Template1;
						continue;
					}

					if (p.WireOpcode == CapturedPacket.Wire(GameCharInterfaceMethods.DispatchRemoveItem))
					{
						RemoveItem? remove = null;
						try
						{
							remove = RemoveItemCodec.Parse(p.Body);
						}
						catch (Exception)
						{
							// another method sharing this index
						}

						if (remove is { AmountToRemove: 0 })
							held.Remove((remove.CharId, remove.Container, remove.ItemPos));
						continue;
					}

					if (p.WireOpcode == CapturedPacket.Wire(GameCharInterfaceMethods.DispatchSetItemStat))
					{
						SetItemStat? set = null;
						try
						{
							set = SetItemStatCodec.Parse(p.Body);
						}
						catch (Exception)
						{
							// another method sharing this index
						}

						if (set is not { StatId: ItemRecordIdStat })
							continue;

						var slotKey = (set.CharInstance, set.Container, set.Slot);
						if (template.TryGetValue(set.Value, out var known))
							held[slotKey] = known;
						else if (held.TryGetValue(slotKey, out var current) && current != 0)
							template[set.Value] = current; // the item moved here keeps its template under its new record id
						else
							held[slotKey] = 0;
						continue;
					}

					if (!p.IsIirCarrier)
						continue;

					if (p.SubOpcode == SimpleCharFullUpdateCodec.Opcode)
					{
						var body = p.Body.ToArray();
						if (SpawnBodyReader.TryParse(body, out var spawn) && SpawnBodyReader.IsPlayer(spawn) && SpawnBodyReader.TryReadCharacterMessage(body, out var read)
						    && read.Message?.Stats?.Sex is 2 or 3)
							sex[spawn.Handle] = (Sex)read.Message.Stats.Sex;
						continue;
					}

					if (p.SubOpcode == FullPlayerCharacterCodec.Opcode)
					{
						ProtoFullCharacterIIR root;
						try
						{
							root = SnapshotRoot.Of(p.Record);
						}
						catch (Exception)
						{
							continue; // truncated
						}

						var owner = p.Body.ReadU32Be(12);
						owners.Add(owner);
						foreach (var stale in held.Keys.Where(k => k.Owner == owner).ToList())
							held.Remove(stale);

						foreach (var container in root.Inventories)
						{
							foreach (var entry in container.Items)
							{
								if (entry.Item?.ItemData is not { } data)
									continue;

								if (entry.Item.StatLists.FirstOrDefault(s => s.Stat == ItemRecordIdStat) is { } rec)
									template[rec.Value] = data.Template1;
								held[(owner, (ContainerKind)container.InventoryId.Type, entry.Pos)] = data.Template1;
							}
						}

						continue;
					}

					if (p.SubOpcode != BehaviorControlCenterCodec.Opcode || !p.TryParse(BehaviorControlCenterCodec.Parse, out var bcc))
						continue;
					if (!owners.Contains(bcc.Actor) || bcc.Seq != 4 || bcc.Tail.Length < 8)
						continue;

					if (bcc.BehaviorId == (uint)BehaviorId.Equip)
					{
						var move = ((ReadOnlySpan<byte>)bcc.Args).FromProtobuf<CommandMessage>().BccActionId;
						var a = bcc.Tail.ReadU32Be(0);
						var b = bcc.Tail.ReadU32Be(4);
						switch ((MoveItemInInventoryDirection)move)
						{
							case MoveItemInInventoryDirection.EquippedToInventory or MoveItemInInventoryDirection.EquippedToBag:
								Swap(bcc.Actor, (ContainerKind.Equipped, a), (ContainerKind.Bag, b));
								break;
							case MoveItemInInventoryDirection.InventoryToEquipped or MoveItemInInventoryDirection.BagToEquipped:
								Swap(bcc.Actor, (ContainerKind.Bag, a), (ContainerKind.Equipped, b));
								break;
						}

						continue;
					}

					if (bcc.BehaviorId != (uint)BehaviorId.Transition)
						continue;

					var from = bcc.Tail.ReadU32Be(0);
					var to = bcc.Tail.ReadU32Be(4);
					var dir = (from, to) switch
					{
						(4, 1) => "draw",
						(1, 4) => "sheathe",
						_      => null
					};
					if (dir == null)
						continue;

					var args = ((ReadOnlySpan<byte>)bcc.Args).FromProtobuf<CommandMessage>();
					var main = Name(bcc.Actor, MainHandSlot);
					var off = Name(bcc.Actor, OffHandSlot);
					if (main.StartsWith('?') || off.StartsWith('?'))
						unknownSlots++;

					var key = (dir, args.BccActionId, args.ShouldSerializeRechargeTime() ? args.RechargeTime : (uint?)null,
						args.ShouldSerializeActivationTime() ? args.ActivationTime : (uint?)null, sex.TryGetValue(bcc.Actor, out var sx) ? sx.ToString() : "?", main, off);
					rows[key] = rows.GetValueOrDefault(key) + 1;
				}

				// An equip into an occupied slot sends the old item to the cell the new one left.
				void Swap(uint owner, (ContainerKind Container, uint Slot) source, (ContainerKind Container, uint Slot) target)
				{
					var s = (owner, source.Container, source.Slot);
					var t = (owner, target.Container, target.Slot);
					var moving = held.TryGetValue(s, out var m) ? m : (uint?)null;
					var displaced = held.TryGetValue(t, out var d) ? d : (uint?)null;
					held.Remove(s);
					held.Remove(t);
					if (moving is { } mv)
						held[t] = mv;
					if (displaced is { } dv)
						held[s] = dv;
				}

				string Name(uint owner, uint slot)
				{
					if (!held.TryGetValue((owner, ContainerKind.Equipped, slot), out var t))
						return "-";
					if (t == 0)
						return "?record";

					return category.TryGetValue(t, out var cat) ? $"{cat}:{t}" : $"?t{t}";
				}
			}

			Console.WriteLine("weapon-stance: the player's own draw (4->1) and sheathe (1->4) Transition records, by the weapons held.");
			Console.WriteLine("main/off = SearchCategory:template of equipped slot 6/8 ('-' empty, '?record' an item whose template is unknown, '?tN' a template with no category).\n");
			Console.WriteLine($"{"dir",-8} {"action",7} {"rech",5} {"activ",5} {"sex",6} {"main",16} {"off",16} {"n",5}");
			foreach (var (k, n) in rows.OrderBy(r => r.Key.Dir).ThenBy(r => r.Key.Action).ThenBy(r => r.Key.Sex).ThenByDescending(r => r.Value))
				Console.WriteLine($"{k.Dir,-8} {k.Action,7} {k.Recharge?.ToString() ?? "-",5} {k.Activation?.ToString() ?? "-",5} {k.Sex,6} {k.Main,16} {k.Off,16} {n,5}");
			Console.WriteLine($"\n{unknownSlots} record(s) with an unresolved hand.");
		}
	}
}
