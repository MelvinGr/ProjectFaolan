using System;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Constants;

namespace Faolan.Core.Network.Codecs.World
{
	/// <summary>
	///     c2s <c>PassNeedGreedForItem(const ID32&amp; i_cLootBagID, int i_nItemPos)</c> - the Pass button on the roll
	///     popup: <c>[ID32 bag][u32 itemPos]</c>, 12 bytes. [V3: GroupLootCodecTests.Pass_MatchesCapture]
	/// </summary>
	public static class PassNeedGreedCodec
	{
		public const uint Method = (uint)GameCharAgentMethods.PassNeedGreedForItem;

		/// <summary>Canonical build: the only method here that writes bytes.</summary>
		public static byte[] Build(PassNeedGreedForItem value)
		{
			ArgumentNullException.ThrowIfNull(value);
			using var s = new FaolanStream();
			Write(s, value);
			return s.ToArray();
		}

		public static PassNeedGreedForItem Parse(in ReadOnlySpan<byte> data)
		{
			var r = new SpanReader(data, nameof(PassNeedGreedCodec));
			var value = Read(ref r);
			r.EnsureAtEnd();
			return value;
		}

		internal static PassNeedGreedForItem Read(ref SpanReader r)
		{
			r.ExpectU32Be(EntityClass.LootBag, "loot bag class");
			return new PassNeedGreedForItem(r.ReadU32Be(), r.ReadU32Be());
		}

		internal static void Write(FaolanStream s, PassNeedGreedForItem v)
		{
			s.WriteUInt32(EntityClass.LootBag).WriteUInt32(v.BagHandle).WriteUInt32(v.ItemPos);
		}
	}

	/// <summary>The PassNeedGreedForItem body.</summary>
	public sealed record PassNeedGreedForItem(uint BagHandle, uint ItemPos);
}
