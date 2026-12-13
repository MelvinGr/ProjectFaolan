using System;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Protobuf;

namespace Faolan.Core.Network.Codecs.Economy
{
	/// <summary>
	///     An item put on the trade table: <c>[u32 entryLen][ProtoInventoryGameEntry][u32 windowSlot]</c> - the same item
	///     shape the snapshot, shop, AH grid and live add carry, then the trade-window slot the item sits in.
	/// </summary>
	/// <remarks>
	///     <para>
	///         One body, two methods: <c>DispatchTradeAddedItem</c> goes to the adder and
	///         <c>DispatchTradePartnerAddedItem</c> to the other party, so only the method says whose side of the table
	///         the item is on, which is why this declares <c>HandledMethods</c> rather than naming one of the two.
	///         Byte-gated by <c>TeamTradeFriendCodecTests</c>.
	///     </para>
	///     <para>
	///         The trailing word is the <c>destPos</c> of the <c>AddTradeItem</c> it answers, not a quantity: retail
	///         answers a destPos-0 add of a 5-stack with a trailing 0, the count riding inside the entry as stat 26
	///         [V2: Bshamcap_priest-bearshaman_login_level5-10_a.tshark.json fr69628 -> fr69631]. The client draws the
	///         item at that slot, so a count written there piles every single item into slot 1.
	///     </para>
	/// </remarks>
	public static class TradeAddedItemCodec
	{
		public static readonly GameCharInterfaceMethods[] HandledMethods =
			[GameCharInterfaceMethods.DispatchTradeAddedItem, GameCharInterfaceMethods.DispatchTradePartnerAddedItem];

		// Canonical: the only method here that writes bytes.
		public static byte[] Build(TradeAddedItem value)
		{
			ArgumentNullException.ThrowIfNull(value);
			using var s = new FaolanStream();
			Write(s, value);

			return s.ToArray();
		}

		public static TradeAddedItem Parse(in ReadOnlySpan<byte> data)
		{
			var r = new SpanReader(data, nameof(TradeAddedItemCodec));
			var value = Read(ref r);
			r.EnsureAtEnd();

			return value;
		}

		internal static TradeAddedItem Read(ref SpanReader r)
		{
			return new TradeAddedItem(r.ReadProtobufU32Length<ProtoInventoryGameEntry>(), r.ReadU32Be());
		}

		internal static void Write(FaolanStream s, TradeAddedItem v)
		{
			s.WriteArrayUInt32Length(v.Entry.ToProtobuf()).WriteUInt32(v.WindowSlot);
		}
	}

	/// <summary>The DispatchTradeAddedItem / DispatchTradePartnerAddedItem body.</summary>
	public sealed record TradeAddedItem(ProtoInventoryGameEntry Entry, uint WindowSlot);
}
