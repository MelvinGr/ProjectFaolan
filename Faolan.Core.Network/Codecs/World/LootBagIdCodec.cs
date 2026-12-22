using System;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Constants;

namespace Faolan.Core.Network.Codecs.World
{
	/// <summary>
	///     The loot-bag messages whose whole body is the bag's ID32, <c>[u32 0xC87A][u32 bag]</c>: the window open and
	///     close, and the end of a group's need/greed round.
	/// </summary>
	/// <remarks>
	///     <c>DispatchCancelNeedGreedRollForItemsInLootBag</c> carries only <c>i_cLootBagID</c>; its nine captured bodies
	///     are all 8 bytes. Retail sends it, with a <c>NewAllowedLooterIIR</c> clearing the bag's allowed looter, exactly
	///     90 s after the bag dropped (bags 0x10eb, 0x1112, 0x1115, 0x112c and 0x1136: 90.0 s each), which is when a
	///     group bag's rolls close and what is left in it goes to whoever takes it.
	///     [V3: GroupLootCodecTests.CancelRoll_MatchesCapture] [V2: xxx_rogue-assassin_login_level80_20260808-1612_a.tshark.json fr48559, 90.0 s after the bag's drop]
	/// </remarks>
	public static class LootBagIdCodec
	{
		public static readonly GameCharInterfaceMethods[] HandledMethods =
		[
			GameCharInterfaceMethods.DispatchOpenLootBag, GameCharInterfaceMethods.DispatchCloseLootBag,
			GameCharInterfaceMethods.DispatchCancelNeedGreedRollForItemsInLootBag
		];

		/// <summary>Canonical build: the only method here that writes bytes.</summary>
		public static byte[] Build(LootBagId value)
		{
			ArgumentNullException.ThrowIfNull(value);
			using var s = new FaolanStream();
			Write(s, value);
			return s.ToArray();
		}

		public static byte[] Build(uint bagHandle)
		{
			return Build(new LootBagId(bagHandle));
		}

		public static LootBagId Parse(in ReadOnlySpan<byte> data)
		{
			var r = new SpanReader(data, nameof(LootBagIdCodec));
			var value = Read(ref r);
			r.EnsureAtEnd();
			return value;
		}

		internal static LootBagId Read(ref SpanReader r)
		{
			r.ExpectU32Be(EntityClass.LootBag, "loot bag class");
			return new LootBagId(r.ReadU32Be());
		}

		internal static void Write(FaolanStream s, LootBagId v)
		{
			s.WriteUInt32(EntityClass.LootBag).WriteUInt32(v.BagHandle);
		}
	}

	/// <summary>A loot bag named by its handle (the ID32's class is always <c>EntityClass.LootBag</c>).</summary>
	public sealed record LootBagId(uint BagHandle);
}
