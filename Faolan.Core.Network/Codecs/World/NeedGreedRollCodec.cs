using System;
using System.Collections.Generic;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Constants;
using Faolan.Core.Protobuf;

namespace Faolan.Core.Network.Codecs.World
{
	/// <summary>
	///     s2c <c>DispatchDoNeedGreedRollForItemsInLootBag</c> - the Need / Greed / Pass popup for a group's loot bag:
	///     <c>[ID32 bag][ListFrame(n)][u32 itemPos x n][u32 len][ProtoInventoryGame fallbackItems]</c>.
	/// </summary>
	/// <remarks>
	///     The client's fields are <c>i_cLootBagID, i_nItemPos, i_cFallbackLootBagItems</c>
	///     (docs/re/aoc-client-rpc-methods.json). The position list is count-framed: 50 captured popups carry 1 to 4
	///     positions (<c>0x07E2</c> ... <c>0x13B5</c>). The fallback inventory is the whole bag as it stands when the
	///     popup goes out, not only the rolled slots: bag 0x1107 in the level-80 assassin capture rolls slot 2 and lists
	///     slots 0-3, and bag 0x1112 rolls 0, 3 and 4 and lists 0-4. The client renders the popup's rows from it, so it
	///     is the same <c>ProtoInventoryGame</c> the bag's own contents carry (inventory id <c>(0x73, bag)</c>, max size
	///     10). A slot is rolled when its item's quality is at or above the group's loot threshold: 24 of 24 rolled
	///     slots across the corpus carry quality 2 or better under threshold 2, and 17 of 17 free ones quality 1.
	///     [V3: GroupLootCodecTests.NeedGreedPopup_MatchesCapture]
	/// </remarks>
	public static class NeedGreedRollCodec
	{
		public const uint Method = (uint)GameCharInterfaceMethods.DispatchDoNeedGreedRollForItemsInLootBag;

		/// <summary>Canonical build: the only method here that writes bytes.</summary>
		public static byte[] Build(DoNeedGreedRollForItemsInLootBag value)
		{
			ArgumentNullException.ThrowIfNull(value);
			using var s = new FaolanStream();
			Write(s, value);
			return s.ToArray();
		}

		public static DoNeedGreedRollForItemsInLootBag Parse(in ReadOnlySpan<byte> data)
		{
			var r = new SpanReader(data, nameof(NeedGreedRollCodec));
			var value = Read(ref r);
			r.EnsureAtEnd();
			return value;
		}

		internal static DoNeedGreedRollForItemsInLootBag Read(ref SpanReader r)
		{
			r.ExpectU32Be(EntityClass.LootBag, "loot bag class");
			var bag = r.ReadU32Be();
			var count = r.ReadListCount();
			var positions = new List<uint>(count);
			for (var i = 0; i < count; i++)
				positions.Add(r.ReadU32Be());

			return new DoNeedGreedRollForItemsInLootBag(bag, positions, r.ReadProtobufU32Length<ProtoInventoryGame>());
		}

		internal static void Write(FaolanStream s, DoNeedGreedRollForItemsInLootBag v)
		{
			s.WriteUInt32(EntityClass.LootBag).WriteUInt32(v.BagHandle).WriteUInt32(ListFrame.ForCount(v.ItemPositions.Count));
			foreach (var pos in v.ItemPositions)
				s.WriteUInt32(pos);

			s.WriteArrayUInt32Length(v.FallbackItems.ToProtobuf());
		}
	}

	/// <summary>The DispatchDoNeedGreedRollForItemsInLootBag body: which bag slots are up for a roll, and the bag's items.</summary>
	public sealed record DoNeedGreedRollForItemsInLootBag(uint BagHandle, IReadOnlyList<uint> ItemPositions, ProtoInventoryGame FallbackItems);
}
