using System;
using System.Collections.Generic;
using System.Linq;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.Economy;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.Core.Protobuf;
using Faolan.Importer.Captures;

namespace Faolan.Importer.Cli
{
	// `--report weapon-stance`: which draw/sheathe animation does retail play for which weapons?
	//
	// The player's combat stance is a `Transition` BCC (behaviour 1, form 4) on the player's own handle whose tail opens
	// with the stance pair: (4, 1) draws the weapon, (1, 4) sheathes it. Its action id is per weapon. This joins each one to
	// what the player held in the main and off hand at that moment, named by the catalog's `Items.SearchCategory`:
	// templates come from the login snapshot and every DispatchAddItem (record id, stat 23 -> template), the equipped slots
	// from the snapshot's equipped container, DispatchAddItem into it and DispatchSetItemStat(Equipped, stat 23).
	public static partial class ReportCli
	{
		private const uint ItemRecordIdStat = 23;
		private const uint MainHandSlot = 6;
		private const uint OffHandSlot = 8;

		private static void WeaponStance(IReadOnlyList<NamedCapture> captures)
		{
			using var db = OpenDb();
			var category = db.Items.Where(i => i.SearchCategory != 0).ToDictionary(i => i.Id, i => i.SearchCategory);

			var rows = new Dictionary<(string Dir, uint Action, uint? Recharge, uint? Activation, string Main, string Off), int>();
			var unknownSlots = 0;

			foreach (var c in captures)
			{
				var template = new Dictionary<uint, uint>(); // record id -> template
				var equipped = new Dictionary<(uint Owner, uint Slot), uint>(); // -> template (0 = record id not known)
				var owners = new HashSet<uint>();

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
						if (add.Container == ContainerKind.Equipped)
							equipped[(add.CharId, add.ItemPos)] = data.Template1;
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

						if (set is { Container: ContainerKind.Equipped, StatId: ItemRecordIdStat })
							equipped[(set.CharInstance, set.Slot)] = template.GetValueOrDefault(set.Value);
						continue;
					}

					if (!p.IsIirCarrier)
						continue;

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
						foreach (var container in root.Inventories)
						{
							foreach (var entry in container.Items)
							{
								if (entry.Item?.ItemData is not { } data)
									continue;

								if (entry.Item.StatLists.FirstOrDefault(s => s.Stat == ItemRecordIdStat) is { } rec)
									template[rec.Value] = data.Template1;
								if ((ContainerKind)container.InventoryId.Type == ContainerKind.Equipped)
									equipped[(owner, entry.Pos)] = data.Template1;
							}
						}

						continue;
					}

					if (p.SubOpcode != BehaviorControlCenterCodec.Opcode || !p.TryParse(BehaviorControlCenterCodec.Parse, out var bcc))
						continue;
					if (bcc.BehaviorId != (uint)BehaviorId.Transition || bcc.Seq != 4 || bcc.Tail.Length < 8 || !owners.Contains(bcc.Actor))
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
						args.ShouldSerializeActivationTime() ? args.ActivationTime : (uint?)null, main, off);
					rows[key] = rows.GetValueOrDefault(key) + 1;
				}

				string Name(uint owner, uint slot)
				{
					if (!equipped.TryGetValue((owner, slot), out var t))
						return "-";
					if (t == 0)
						return "?record";

					return category.TryGetValue(t, out var cat) ? cat.ToString() : $"?t{t}";
				}
			}

			Console.WriteLine("weapon-stance: the player's own draw (4->1) and sheathe (1->4) Transition records, by the weapons held.");
			Console.WriteLine("main/off = Items.SearchCategory of equipped slot 6/8 ('-' empty, '?record' an unresolved record id, '?tN' a template with no category).\n");
			Console.WriteLine($"{"dir",-8} {"action",7} {"rech",5} {"activ",5} {"main",8} {"off",8} {"n",5}");
			foreach (var (k, n) in rows.OrderBy(r => r.Key.Dir).ThenBy(r => r.Key.Action).ThenByDescending(r => r.Value))
				Console.WriteLine($"{k.Dir,-8} {k.Action,7} {k.Recharge?.ToString() ?? "-",5} {k.Activation?.ToString() ?? "-",5} {k.Main,8} {k.Off,8} {n,5}");
			Console.WriteLine($"\n{unknownSlots} record(s) with an unresolved hand.");
		}
	}
}
