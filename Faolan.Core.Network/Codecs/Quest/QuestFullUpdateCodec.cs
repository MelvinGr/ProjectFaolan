using System;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Constants;

namespace Faolan.Core.Network.Codecs.Quest
{
	/// <summary>
	///     QuestFullUpdateIIR - one quest's full journal entry, sent live on grant and on every re-display. The body is
	///     <c>[subop][class][playerHandle][u32 0][u8 0x01]</c>, one QuestcRecord, then the
	///     <see cref="QuestFullUpdateIIR.Announce" /> byte.
	/// </summary>
	/// <remarks>
	///     The payload is a Quest_c journal record: the same 12 scalars, 5 text slots, 4 object lists and interleaved @609
	///     objective region the snapshot tails carry (see <see cref="QuestcRecordCodec" />), which is why the snapshot
	///     tails' per-quest block equals this body from the record onward, minus the trailing flag byte. Proven by the
	///     byte-exact Casilda golden, and the flag set by the object-started grant golden.
	///     <para>The u32 length prefix belongs to the framing sender, not to this body.</para>
	/// </remarks>
	public static class QuestFullUpdateCodec
	{
		public const uint Opcode = (uint)IirTypes.QuestFullUpdateIIR;

		/// <summary>
		///     The per-quest level fallback, for a quest with no captured full-update (Level == 0). It is Casilda 13479's
		///     level, a sane Tortage default; harvested levels live in QuestDefinition.Level.
		/// </summary>
		/// <remarks>
		///     The field is the quest's level and is constant per quest across its whole lifecycle - every captured 13479
		///     full-update carries 3, on grant and on every re-display (frames 687, 8876, 9947, 10129) - and the harvest
		///     across the database tracks a level rather than a state: Tortage starters 1/3/4/5, open world 23/24, endgame
		///     80, with two quests in the same zone able to be 23 and 80. Passing the QuestIIR state here instead makes the
		///     client silently drop the full-update and leave the journal empty.
		/// </remarks>
		public const uint DefaultQuestLevel = 3;

		/// <summary>Canonical build: the only method here that writes bytes.</summary>
		public static byte[] Build(QuestFullUpdateIIR value)
		{
			ArgumentNullException.ThrowIfNull(value);
			using var s = new FaolanStream();
			Write(s, value);
			return s.ToArray();
		}

		public static QuestFullUpdateIIR Parse(in ReadOnlySpan<byte> data)
		{
			var r = new SpanReader(data, nameof(QuestFullUpdateCodec));
			var value = Read(ref r);
			r.EnsureAtEnd();
			return value;
		}

		internal static QuestFullUpdateIIR Read(ref SpanReader r)
		{
			r.ExpectU32Be(Opcode, "QuestFullUpdateIIR subop");
			r.ExpectU32Be(EntityClass.Character, "entity class");
			var handle = r.ReadU32Be();
			r.ExpectU32Be(0, "reserved word before the marker");
			r.ExpectU8(0x01, "record marker");

			var record = QuestcRecordCodec.Read(ref r);
			var at = r.Position;
			var announce = r.ReadU8();
			if (announce > 1)
				throw CodecParseException.Unexpected(nameof(QuestFullUpdateCodec), at, "announce flag 0 or 1", announce.ToString());

			return new QuestFullUpdateIIR(handle, record, announce != 0);
		}

		internal static void Write(FaolanStream s, QuestFullUpdateIIR v)
		{
			s.WriteUInt32(Opcode).WriteUInt32(EntityClass.Character).WriteUInt32(v.PlayerHandle).WriteUInt32(0u).WriteByte((byte)0x01);
			QuestcRecordCodec.Write(s, v.Record);
			s.WriteByte(v.Announce ? (byte)1 : (byte)0);
		}
	}

	/// <summary>The QuestFullUpdateIIR body: a player handle, the quest's journal record and the announce flag.</summary>
	/// <param name="PlayerHandle">The receiving character.</param>
	/// <param name="Record">The quest's Quest_c journal record.</param>
	/// <param name="Announce">
	///     The trailing byte, the client's QuestFullUpdateIIR +0x30. ReadSubClass (FUN_00917e20) reads it as a bool after
	///     the record, and Activate (FUN_00918080) passes it to CoreQuestHolder::AddQuest (FUN_0080f430) as its second
	///     argument: when it is set, and the character's own +0x378 flag is, AddQuest also emits the holder's +0x28 signal
	///     (FUN_008115b0, every callback kind 0..2) beside the ordinary AddQuest signal (+0x08, kinds 0..1). It is set on 3
	///     of the 641 captured full-updates, and each of the three is the grant of a quest the player started by using a
	///     world object rather than by talking to an NPC: 12409 "The Bloodied Spear" follows a UseDynel/ObjectInteraction
	///     on frame 69845 of Captchabarb_rogue-barbarian_login_level29, and 13787 and 14635 follow the same
	///     BehaviorControlCenter exchange. What the +0x28 listeners draw is not decoded, and the server always sends 0.
	///     Open work tracked in #133.
	/// </param>
	public sealed record QuestFullUpdateIIR(uint PlayerHandle, QuestcRecord Record, bool Announce = false);
}
