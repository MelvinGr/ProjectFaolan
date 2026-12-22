using System;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Constants;

namespace Faolan.Core.Network.Codecs.World
{
	/// <summary>
	///     c2s <c>DoNeedGreedRollForItem(const ID32&amp; i_cLootBagID, int i_nItemPos, bool i_bNeed)</c> - the Need or Greed
	///     button on the roll popup: <c>[ID32 bag][u32 itemPos][u8 need]</c>, 13 bytes.
	/// </summary>
	/// <remarks>
	///     Both values of the flag are on tape across 57 captured presses: <c>...0000000001</c> is Need,
	///     <c>...0000000000</c> Greed. [V3: GroupLootCodecTests.NeedGreedChoice_MatchesCapture]
	/// </remarks>
	public static class NeedGreedChoiceCodec
	{
		public const uint Method = (uint)GameCharAgentMethods.DoNeedGreedRollForItem;

		/// <summary>Canonical build: the only method here that writes bytes.</summary>
		public static byte[] Build(DoNeedGreedRollForItem value)
		{
			ArgumentNullException.ThrowIfNull(value);
			using var s = new FaolanStream();
			Write(s, value);
			return s.ToArray();
		}

		public static DoNeedGreedRollForItem Parse(in ReadOnlySpan<byte> data)
		{
			var r = new SpanReader(data, nameof(NeedGreedChoiceCodec));
			var value = Read(ref r);
			r.EnsureAtEnd();
			return value;
		}

		internal static DoNeedGreedRollForItem Read(ref SpanReader r)
		{
			r.ExpectU32Be(EntityClass.LootBag, "loot bag class");
			return new DoNeedGreedRollForItem(r.ReadU32Be(), r.ReadU32Be(), r.ReadU8() != 0);
		}

		internal static void Write(FaolanStream s, DoNeedGreedRollForItem v)
		{
			s.WriteUInt32(EntityClass.LootBag).WriteUInt32(v.BagHandle).WriteUInt32(v.ItemPos).WriteByte(v.Need);
		}
	}

	/// <summary>The DoNeedGreedRollForItem body. <c>Need</c> false is Greed.</summary>
	public sealed record DoNeedGreedRollForItem(uint BagHandle, uint ItemPos, bool Need);
}
