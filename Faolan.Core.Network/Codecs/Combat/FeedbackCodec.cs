using System;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Constants;

namespace Faolan.Core.Network.Codecs.Combat
{
	/// <summary>
	///     FeedbackIIR - one client string shown as feedback, named by its LDB (category, id), distinct from the
	///     FormatFeedback FIFO banner, which carries a whole remoteformat. The client reader (FUN_0079f8e0) reads three
	///     u32 then keys off the env byte: <c>[u32 a=0][u32 LDB category][u32 LDB string id][u8 flag]</c>. Grammar from
	///     that reader (docs/re/v1-iir-readers.md); the (category, id) reading from the refused loot-all, whose
	///     (100, 113319468) is "Your inventory is full!" (<see cref="Feedbacks.InventoryFull" />).
	/// </summary>
	/// <remarks>The u32 carrier length belongs to the framing sender, not to this body.</remarks>
	public static class FeedbackCodec
	{
		public const uint Opcode = (uint)IirTypes.FeedbackIIR;

		/// <summary>Canonical build: the only method here that writes bytes.</summary>
		public static byte[] Build(FeedbackIIR value)
		{
			ArgumentNullException.ThrowIfNull(value);
			using var s = new FaolanStream();
			Write(s, value);
			return s.ToArray();
		}

		public static FeedbackIIR Parse(in ReadOnlySpan<byte> data)
		{
			var r = new SpanReader(data, nameof(FeedbackCodec));
			var value = Read(ref r);
			r.EnsureAtEnd();
			return value;
		}

		internal static FeedbackIIR Read(ref SpanReader r)
		{
			r.ExpectU32Be(Opcode, "FeedbackIIR subop");
			r.ExpectU32Be(EntityClass.Character, "entity class");
			var handle = r.ReadU32Be();
			var env = r.ReadU8();
			var fieldA = r.ReadU32Be();
			var category = r.ReadU32Be();
			var stringId = r.ReadU32Be();
			return new FeedbackIIR(handle, env, fieldA, category, stringId, r.ReadU8());
		}

		internal static void Write(FaolanStream s, FeedbackIIR v)
		{
			s
				.WriteUInt32(Opcode)
				.WriteUInt32(EntityClass.Character)
				.WriteUInt32(v.Handle)
				.WriteByte(v.Env)
				.WriteUInt32(v.FieldA)
				.WriteUInt32(v.Category)
				.WriteUInt32(v.StringId)
				.WriteByte(v.Flag);
		}
	}

	/// <summary>The FeedbackIIR body: the client string <paramref name="StringId" /> of LDB <paramref name="Category" />.</summary>
	/// <param name="Handle">The character the feedback is for.</param>
	/// <param name="Flag">1 on the world-entry feedback, 2 on the inventory-full refusal; its meaning is not decoded.</param>
	public sealed record FeedbackIIR(uint Handle, byte Env, uint FieldA, uint Category, uint StringId, byte Flag);
}
