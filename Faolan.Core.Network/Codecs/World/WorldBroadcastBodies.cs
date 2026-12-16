using System;
using System.Collections.Generic;
using Faolan.Core.Crypt;
using Faolan.Core.Database.Tables;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.Core.Protobuf;

namespace Faolan.Core.Network.Codecs.World
{
	/// <summary>
	///     Pure wire-body transforms over captured or DB inputs, carrying no world state: the broadcaster keeps the
	///     interest and send orchestration, and forwards the byte construction here.
	/// </summary>
	public static class WorldBroadcastBodies
	{
		/// <summary>
		///     Injects one drop's live contents (cash plus rolled items) into a loot-bag record built from scratch:
		///     <see cref="WorldObjectCodec" /> and LootContainerTemplate build the identity, kd-tree and a scaffold
		///     ProtoLootBagIIR, and this keeps that envelope while swapping the trailing [u32 len][ProtoLootBagIIR] for
		///     the live contents via LootBagContentsCodec.
		/// </summary>
		/// <remarks>
		///     Nothing captured is replayed; the two-step split exists because the envelope builder is the generic
		///     dynel/bag one, so the loot-specific cash and items are injected here at drop time. Per-item ids are
		///     synthetic and for display only.
		/// </remarks>
		/// <returns>The body unchanged when the contents blob cannot be located.</returns>
		public static byte[] WithLootContents(byte[] record, uint handle, uint cash, IReadOnlyList<(uint Pos, Item Item)> entries)
		{
			if (!WorldObjectColumns.TryLocateContents(record, out var contents, out var contentsStart))
				return record;

			contents.Cash = cash;
			contents.Inventory.Items.Clear();
			uint maxPos = 0;
			foreach (var (pos, item) in entries)
			{
				var guid = ((ulong)handle << 16) | pos; // synthetic per-instance id (display only)
				contents.Inventory.Items.Add(SnapshotItems.ListEntry(pos, guid, guid, 1, item, AcgHash.ForWire(item.Id, item.Hash)));
				maxPos = Math.Max(maxPos, pos);
			}

			contents.Inventory.MaxSize = entries.Count > 0
				? Math.Max(10u, maxPos + 1)
				: 10u;

			return WithContents(record, contentsStart, contents);
		}

		/// <summary>
		///     Names a loot bag's owner in its record (<c>ProtoLootBagIIR.owner_id</c>): the team for a bag the group
		///     shares. The client only lets a member open a group bag whose record names their team; with no owner the
		///     team-named allowed looter alone keeps every member out until the hold ends.
		/// </summary>
		/// <remarks>
		///     Retail fills the field on nearly every bag: across the corpus 1,983 bag records name a character, 286 a team
		///     (0xDEA9) and 611 none. [V2: xxx_rogue-assassin_login_level80_20260808-1612_a.tshark.json frame 38985, bag
		///     0x1112 owned by team 0x005202F5]
		/// </remarks>
		/// <exception cref="InvalidOperationException">The record carries no loot contents to stamp.</exception>
		public static byte[] WithLootOwner(byte[] record, uint ownerClass, uint ownerInstance)
		{
			// The record is always one WithLootContents built, so a missing blob is a bug upstream. Shipping the record
			// unchanged would lock every member out of the bag until the hold ends, so it throws instead.
			if (!WorldObjectColumns.TryLocateContents(record, out var contents, out var contentsStart))
				throw new InvalidOperationException("Loot bag record carries no contents blob to name an owner in.");

			contents.OwnerId = new ProtoID32 { Type = ownerClass, Instance = ownerInstance };
			return WithContents(record, contentsStart, contents);
		}

		private static byte[] WithContents(byte[] record, int contentsStart, ProtoLootBagIIR contents)
		{
			var iir = WorldObjectCodec.Parse(record);
			return WorldObjectCodec.Build(iir with { Tail = [.. iir.Tail.AsSpan(0, contentsStart), .. LootBagContentsCodec.Build(contents)] });
		}
	}
}
