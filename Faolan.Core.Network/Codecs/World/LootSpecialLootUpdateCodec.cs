using System;
using System.Collections.Generic;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Team;
using Faolan.Core.Network.Constants;

namespace Faolan.Core.Network.Codecs.World
{
	/// <summary>
	///     LootSpecialLootUpdateIIR - a group bag's table of reserved slots and who each now belongs to:
	///     <c>[subop][ID32 bag][u8 env][u32 count][ [u32 itemPos][ID32 owner] x count ]</c>.
	/// </summary>
	/// <remarks>
	///     The same pairs as <c>ProtoLootBagIIR.special_loot_owner</c>. An entry is a slot still under the group's rules:
	///     its owner is (0, 0) while the slot's roll is open and the winner once it is settled. A slot everyone passed
	///     leaves the table - bag 0x1112's goes from three entries to two when slot 3 is all-passed - and is then free
	///     loot. Retail sends the whole table after every settled slot. The count is a plain word (1 to 4 captured), not a
	///     list frame. [V3: GroupLootCodecTests.SpecialLootUpdate_MatchesCapture]
	/// </remarks>
	public static class LootSpecialLootUpdateCodec
	{
		public const uint Opcode = (uint)IirTypes.LootSpecialLootUpdateIIR;

		/// <summary>Canonical build: the only method here that writes bytes.</summary>
		public static byte[] Build(LootSpecialLootUpdateIIR value)
		{
			ArgumentNullException.ThrowIfNull(value);
			using var s = new FaolanStream();
			Write(s, value);
			return s.ToArray();
		}

		public static LootSpecialLootUpdateIIR Parse(in ReadOnlySpan<byte> data)
		{
			var r = new SpanReader(data, nameof(LootSpecialLootUpdateCodec));
			var value = Read(ref r);
			r.EnsureAtEnd();
			return value;
		}

		internal static LootSpecialLootUpdateIIR Read(ref SpanReader r)
		{
			r.ExpectU32Be(Opcode, "LootSpecialLootUpdateIIR subop");
			r.ExpectU32Be(EntityClass.LootBag, "loot bag class");
			var bag = r.ReadU32Be();
			var env = r.ReadU8();
			var count = r.ReadU32Be();
			var entries = new List<SpecialLootOwner>();
			for (var i = 0u; i < count; i++)
				entries.Add(new SpecialLootOwner(r.ReadU32Be(), EntityIdCodec.Read(ref r)));

			return new LootSpecialLootUpdateIIR(bag, entries, env);
		}

		internal static void Write(FaolanStream s, LootSpecialLootUpdateIIR v)
		{
			s.WriteUInt32(Opcode).WriteUInt32(EntityClass.LootBag).WriteUInt32(v.BagHandle).WriteByte(v.Env).WriteUInt32((uint)v.Owners.Count);
			foreach (var entry in v.Owners)
			{
				s.WriteUInt32(entry.ItemPos);
				EntityIdCodec.Write(s, entry.Owner);
			}
		}
	}

	/// <summary>One reserved slot: <c>Owner</c> (0, 0) while its roll is open.</summary>
	public sealed record SpecialLootOwner(uint ItemPos, EntityId Owner);

	/// <summary>The LootSpecialLootUpdateIIR body. <c>Env</c> is the carrier's env byte, 0 on every captured record.</summary>
	public sealed record LootSpecialLootUpdateIIR(uint BagHandle, IReadOnlyList<SpecialLootOwner> Owners, byte Env = 0);
}
