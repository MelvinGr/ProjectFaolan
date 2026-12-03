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
	///         The five trailing words are not decoded and are carried verbatim. Every confirm in both captures carries
	///         (0,0,0,2,0) whatever was picked - 8 confirms answering picks of 0, 1 and 2 - so t3 is a constant, not an echo
	///         of the index. An offer carries (t0,0,0,1,1) with t0 1 or 2, and neither list's count predicts which. [V0]
	///     </para>
	/// </remarks>
	public static class QuestRewardNotifyCodec
	{
		public const uint Opcode = (uint)IirTypes.QuestRewardNotifyIIR;

		/// <summary>The five undecoded trailing words an offer carries (t0 is 1 on most captured offers).</summary>
		public static readonly uint[] OfferTrailing = [1, 0, 0, 1, 1];

		/// <summary>The five undecoded trailing words every captured confirm carries, whichever option was picked.</summary>
		public static readonly uint[] ConfirmTrailing = [0, 0, 0, 2, 0];

		/// <summary>Canonical build: the only method here that writes bytes.</summary>
		public static byte[] Build(QuestRewardNotifyIIR value)
		{
			ArgumentNullException.ThrowIfNull(value);
			using var s = new FaolanStream();
			Write(s, value);
			return s.ToArray();
		}

		/// <summary>The offer: what the quest grants and what the player picks from.</summary>
		public static byte[] Build(uint clientInstance, uint questId, IReadOnlyList<QuestRewardEntry> granted, IReadOnlyList<QuestRewardEntry> options)
		{
			return Build(new QuestRewardNotifyIIR(clientInstance, 0x01, questId, granted, options, OfferTrailing));
		}

		/// <summary>The confirm that closes the window, with both lists empty.</summary>
		public static byte[] Build(uint clientInstance, uint questId)
		{
			return Build(new QuestRewardNotifyIIR(clientInstance, 0x01, questId, [], [], ConfirmTrailing));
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
