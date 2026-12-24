using System;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Team;
using Faolan.Core.Network.Constants;

namespace Faolan.Core.Network.Codecs.World
{
	/// <summary>
	///     LootCharNeedGreedUpdateIIR - one line of a group's need/greed round, sent to every member taking part:
	///     <c>[subop][ID32 bag][u8 env][ID32 character][u32 itemPos][u32 roll][u8 need][u8 canNeed][u32 kind]</c>, 35 bytes.
	/// </summary>
	/// <remarks>
	///     The client's reader (LootCharNeedGreedUpdateIIR_c, FUN_007A6040) takes the character pair, the item position,
	///     the roll, two bools and an operation word, and FUN_007A6120 switches on the operation:
	///     <list type="bullet">
	///         <item><see cref="NeedGreedUpdateKind.Roll" /> (2) - FUN_00729D10: the second bool clear prints
	///         "CharacterCouldNotRollNeedForItem", else the first bool clear "CharacterRolledGreedForItem", else
	///         "CharacterRolledNeedForItem". So the first is Need and the second whether the roller could have needed.
	///         Of the 61 captured roll lines 9 are <c>01 01</c>, 31 <c>00 01</c> and 21 <c>00 00</c>, never <c>01 00</c>;
	///         a Need press can come back <c>00 00</c>, a Need refused and rolled as Greed. [V2:
	///         Captchabarb_rogue-barbarian_login_level29.tshark.json frame 35058, the line for the Need press at frame
	///         35057]</item>
	///         <item><see cref="NeedGreedUpdateKind.Pass" /> (1) - "CharacterPassedForItem", roll and bools zero.</item>
	///         <item><see cref="NeedGreedUpdateKind.Winner" /> (0) - FUN_007294D0: "CharacterWonItem" naming the character,
	///         or "AllPassedNeedGreed" when the character is (0, 0). It follows the vote that settles the slot.</item>
	///     </list>
	///     Rolls run 1 to 100 (captured 4 to 97). [V3: GroupLootCodecTests.NeedGreedUpdate_MatchesCapture]
	/// </remarks>
	public static class LootCharNeedGreedUpdateCodec
	{
		public const uint Opcode = (uint)IirTypes.LootCharNeedGreedUpdateIIR;

		/// <summary>Canonical build: the only method here that writes bytes.</summary>
		public static byte[] Build(LootCharNeedGreedUpdateIIR value)
		{
			ArgumentNullException.ThrowIfNull(value);
			using var s = new FaolanStream();
			Write(s, value);
			return s.ToArray();
		}

		public static LootCharNeedGreedUpdateIIR Parse(in ReadOnlySpan<byte> data)
		{
			var r = new SpanReader(data, nameof(LootCharNeedGreedUpdateCodec));
			var value = Read(ref r);
			r.EnsureAtEnd();
			return value;
		}

		internal static LootCharNeedGreedUpdateIIR Read(ref SpanReader r)
		{
			r.ExpectU32Be(Opcode, "LootCharNeedGreedUpdateIIR subop");
			r.ExpectU32Be(EntityClass.LootBag, "loot bag class");
			var bag = r.ReadU32Be();
			var env = r.ReadU8();
			var character = EntityIdCodec.Read(ref r);
			var pos = r.ReadU32Be();
			var roll = r.ReadU32Be();
			var need = r.ReadU8() != 0;
			var canNeed = r.ReadU8() != 0;
			return new LootCharNeedGreedUpdateIIR(bag, character, pos, roll, need, canNeed, (NeedGreedUpdateKind)r.ReadU32Be(), env);
		}

		internal static void Write(FaolanStream s, LootCharNeedGreedUpdateIIR v)
		{
			s.WriteUInt32(Opcode).WriteUInt32(EntityClass.LootBag).WriteUInt32(v.BagHandle).WriteByte(v.Env);
			EntityIdCodec.Write(s, v.Character);
			s.WriteUInt32(v.ItemPos).WriteUInt32(v.Roll).WriteByte(v.Need).WriteByte(v.CanNeed).WriteUInt32((uint)v.Kind);
		}
	}

	/// <summary>What a <see cref="LootCharNeedGreedUpdateIIR" /> reports, the client's operation word.</summary>
	public enum NeedGreedUpdateKind : uint
	{
		Winner = 0,
		Pass = 1,
		Roll = 2
	}

	/// <summary>The LootCharNeedGreedUpdateIIR body. <c>Env</c> is the carrier's env byte, 0 on every captured record.</summary>
	public sealed record LootCharNeedGreedUpdateIIR(uint BagHandle, EntityId Character, uint ItemPos, uint Roll, bool Need, bool CanNeed, NeedGreedUpdateKind Kind, byte Env = 0);

	/// <summary>The three forms a round sends, as value factories.</summary>
	public static class NeedGreedUpdates
	{
		/// <summary>A Need or Greed press and its roll.</summary>
		public static LootCharNeedGreedUpdateIIR Rolled(uint bagHandle, uint characterId, uint itemPos, uint roll, bool need, bool canNeed)
		{
			return new LootCharNeedGreedUpdateIIR(bagHandle, EntityIds.Character(characterId), itemPos, roll, need, canNeed, NeedGreedUpdateKind.Roll);
		}

		public static LootCharNeedGreedUpdateIIR Passed(uint bagHandle, uint characterId, uint itemPos)
		{
			return new LootCharNeedGreedUpdateIIR(bagHandle, EntityIds.Character(characterId), itemPos, 0, false, false, NeedGreedUpdateKind.Pass);
		}

		/// <summary>The slot's outcome: <paramref name="winnerId" /> 0 is "everybody passed".</summary>
		public static LootCharNeedGreedUpdateIIR Won(uint bagHandle, uint winnerId, uint itemPos)
		{
			return new LootCharNeedGreedUpdateIIR(bagHandle, winnerId == 0
				? new EntityId(0, 0)
				: EntityIds.Character(winnerId), itemPos, 0, false, false, NeedGreedUpdateKind.Winner);
		}
	}
}
