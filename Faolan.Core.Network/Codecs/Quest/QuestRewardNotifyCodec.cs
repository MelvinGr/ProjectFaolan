using System;
using System.Collections.Generic;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Constants;

namespace Faolan.Core.Network.Codecs.Quest
{
	/// <summary>
	///     QuestRewardNotifyIIR_c - the server half of the quest reward exchange: the reward window a completing quest
	///     opens, and the confirm that closes it.
	/// </summary>
	/// <remarks>
	///     The offer and the confirm are one grammar. An offer carries two counted lists - the items the quest grants
	///     outright, then the ones the player chooses between - and the confirm carries both empty.
	///     <code>
	///     [u32 sub][u32 class][u32 clientInstance][u8 env]
	///     [u32 quest]
	///     [u32 grantedCount][grantedCount x QuestRewardEntry]
	///     [u32 optionCount][optionCount x QuestRewardEntry]
	///     [u32 t0][u32 t1][u32 t2][u32 t3][u32 t4]
	///     </code>
	///     <para>
	///         The two lists are what every offer in the 1-10 barbarian capture reads as, 7 offers and 7 confirms all
	///         consumed exactly: quest 11317 grants "Basic Arrow Quiver" and offers three more, 14023 grants two quivers and
	///         offers nothing, 14022 grants nothing and offers three. Both lists are the shape of the journal record's
	///         obj1/obj2 (<see cref="QuestRewardLists" />). The single offer the necromancer capture holds (quest 10928,
	///         xxx_mage-necromancer_login_play3 f2864) grants nothing, which is why its leading zero once read as a constant.
	///         [V1: Faolan.Tests/QuestRewardCodecTests.cs]
	///     </para>
	///     <para>
	///         The window opens for a granted-only quest too, and the client answers it with index 0 (14030, 14023, 10360).
	///         Retail hands over the granted items and the chosen option together, after that pick and before the confirm,
	///         not at completion.
	///     </para>
	///     <para>
	///         The five trailing words are carried verbatim; their four captured shapes are named in
	///         <see cref="QuestRewardNotifies" />. t3 reads as the exchange's state: 1 on an offer the bag has room for,
	///         3 on an offer made while the bag is full, 2 on the confirm that granted the reward, and 0 on the confirm
	///         that refused a pick because the bag was still full and kept the reward for later. A granted confirm is
	///         (0,0,0,2,0) whatever was picked - picks of 0, 1 and 2 - so t3 is not an echo of the index. t0 and t4 are 1
	///         while the reward is still owed (every offer, the held confirm) and 0 once it is paid; t0 is 2 on the one
	///         offer that both grants and offers (quest 10925), so it is not only a flag. A level 10-13 barbarian
	///         capture: quest 13012 offered with t3 3 (frame 37899), four picks held (38030-38111), re-offered with t3 1
	///         after a freed slot (38447) and granted (38475); quest 12944 the same (64356, 64450, 64687, 64704).
	///         [V1: Faolan.Tests/QuestRewardCodecTests.cs]
	///     </para>
	/// </remarks>
	public static class QuestRewardNotifyCodec
	{
		public const uint Opcode = (uint)IirTypes.QuestRewardNotifyIIR;

		/// <summary>Canonical build: the only method here that writes bytes.</summary>
		public static byte[] Build(QuestRewardNotifyIIR value)
		{
			ArgumentNullException.ThrowIfNull(value);
			using var s = new FaolanStream();
			Write(s, value);
			return s.ToArray();
		}

		public static QuestRewardNotifyIIR Parse(in ReadOnlySpan<byte> data)
		{
			var r = new SpanReader(data, nameof(QuestRewardNotifyCodec));
			var value = Read(ref r);
			r.EnsureAtEnd();
			return value;
		}

		internal static QuestRewardNotifyIIR Read(ref SpanReader r)
		{
			r.ExpectU32Be(Opcode, "QuestRewardNotifyIIR subop");
			r.ExpectU32Be(EntityClass.Character, "entity class");
			var clientInstance = r.ReadU32Be();
			var env = r.ReadU8();
			var questId = r.ReadU32Be();
			var granted = ReadList(ref r);
			var options = ReadList(ref r);

			var trailing = new uint[QuestRewardNotifyIIR.TrailingWords];
			for (var i = 0; i < trailing.Length; i++)
				trailing[i] = r.ReadU32Be();

			return new QuestRewardNotifyIIR(clientInstance, env, questId, granted, options, trailing);
		}

		internal static void Write(FaolanStream s, QuestRewardNotifyIIR v)
		{
			s.WriteUInt32(Opcode)
				.WriteUInt32(EntityClass.Character)
				.WriteUInt32(v.ClientInstance)
				.WriteByte(v.Env)
				.WriteUInt32(v.QuestId);

			WriteList(s, v.Granted);
			WriteList(s, v.Options);

			foreach (var word in v.Trailing)
				s.WriteUInt32(word);
		}

		private static List<QuestRewardEntry> ReadList(ref SpanReader r)
		{
			var count = r.ReadU32Be();
			var entries = new List<QuestRewardEntry>((int)Math.Min(count, 64u));
			for (var i = 0u; i < count; i++)
				entries.Add(ReadEntry(ref r));
			return entries;
		}

		private static void WriteList(FaolanStream s, IReadOnlyList<QuestRewardEntry> entries)
		{
			s.WriteUInt32((uint)entries.Count);
			foreach (var entry in entries)
				WriteEntry(s, entry);
		}

		private static QuestRewardEntry ReadEntry(ref SpanReader r)
		{
			var template = r.ReadU32Be();
			r.ExpectU32Be(template, "the mirrored item-template id");
			var level = r.ReadU64Be();
			var code = r.ReadBytes(QuestRewardEntry.CodeLength).ToArray();
			var key = r.ReadBytes(QuestRewardEntry.KeyLength).ToArray();
			r.ReadBytes(QuestRewardEntry.KeyLength); // key (dup)
			var guid = r.ReadBytes(QuestRewardEntry.BatchGuidLength).ToArray();
			r.ReadBytes(QuestRewardEntry.BatchGuidLength); // guid (dup)
			return new QuestRewardEntry(template, level, code, key, guid, r.ReadU32Be());
		}

		private static void WriteEntry(FaolanStream s, QuestRewardEntry entry)
		{
			s.WriteUInt32(entry.ItemTemplateId)
				.WriteUInt32(entry.ItemTemplateId)
				.WriteUInt64(entry.Level)
				.WriteArray(entry.Code)
				.WriteArray(entry.DecryptionKey)
				.WriteArray(entry.DecryptionKey)
				.WriteArray(entry.BatchGuid)
				.WriteArray(entry.BatchGuid)
				.WriteUInt32(entry.Quantity);
		}
	}

	/// <summary>
	///     The QuestRewardNotifyIIR body: an offer when either list is non-empty, the confirm when both are. Trailing is the
	///     five-word block the codec carries verbatim; see <see cref="QuestRewardNotifyCodec" />.
	/// </summary>
	public sealed record QuestRewardNotifyIIR(
		uint ClientInstance,
		byte Env,
		uint QuestId,
		IReadOnlyList<QuestRewardEntry> Granted,
		IReadOnlyList<QuestRewardEntry> Options,
		IReadOnlyList<uint> Trailing)
	{
		public const int TrailingWords = 5;
	}
}
