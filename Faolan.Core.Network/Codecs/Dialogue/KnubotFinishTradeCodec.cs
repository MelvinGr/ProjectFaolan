using System;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Constants;

namespace Faolan.Core.Network.Codecs.Dialogue
{
	/// <summary>
	///     <c>KnubotFinishTradeIIR</c> - the vendor/NPC trade-close.
	/// </summary>
	/// <remarks>
	///     <para>
	///         <c>ReadSubClass</c> (FUN_009a7c20) runs the Knubot base prefix (FUN_009a7e00, a u16 streaming version) then a
	///         target entity ref, a u32 flag and a u64 id: <c>[u16 version][u32 targetClass][u32 targetInstance][u32 flag][u64 id]</c>.
	///         Grammar from the client reader (docs/re/v1-iir-readers.md), byte-exact. The u32 carrier length belongs to the sender.
	///     </para>
	///     <para>
	///         The flag is the player's button: 1 when they pressed Keep, 0 when they handed the goods over. Retail answers
	///         all 11 captured flag-1 records with <c>DispatchAbortTrade</c>, <c>TradeWasAborted</c> and the NPC's refusal,
	///         and all 67 flag-0 records with <c>DispatchUpdateCash</c>, after which a quest hand-in's items are taken.
	///     </para>
	/// </remarks>
	public static class KnubotFinishTradeCodec
	{
		public const uint Opcode = (uint)IirTypes.KnubotFinishTradeIIR;

		// Canonical: the only method here that writes bytes.
		public static byte[] Build(KnubotFinishTradeIIR value)
		{
			ArgumentNullException.ThrowIfNull(value);
			using var s = new FaolanStream();
			Write(s, value);
			return s.ToArray();
		}

		public static KnubotFinishTradeIIR Parse(in ReadOnlySpan<byte> data)
		{
			var r = new SpanReader(data, nameof(KnubotFinishTradeCodec));
			var value = Read(ref r);
			r.EnsureAtEnd();
			return value;
		}

		internal static KnubotFinishTradeIIR Read(ref SpanReader r)
		{
			r.ExpectU32Be(Opcode, "KnubotFinishTradeIIR subop");
			r.ExpectU32Be(EntityClass.Character, "entity class");
			var handle = r.ReadU32Be();
			var env = r.ReadU8();
			var version = r.ReadU16Be();
			var targetClass = r.ReadU32Be();
			var targetInstance = r.ReadU32Be();
			var flag = r.ReadU32Be();
			return new KnubotFinishTradeIIR(handle, env, version, targetClass, targetInstance, flag, r.ReadU64Be());
		}

		internal static void Write(FaolanStream s, KnubotFinishTradeIIR v)
		{
			s
				.WriteUInt32(Opcode)
				.WriteUInt32(EntityClass.Character)
				.WriteUInt32(v.Handle)
				.WriteByte(v.Env)
				.WriteUInt16(v.Version)
				.WriteUInt32(v.TargetClass)
				.WriteUInt32(v.TargetInstance)
				.WriteUInt32(v.Flag)
				.WriteUInt64(v.Id);
		}
	}

	/// <summary>The KnubotFinishTradeIIR body.</summary>
	/// <param name="Flag">1 when the player pressed Keep, 0 when they handed the goods over.</param>
	/// <param name="Id">
	///     0 on every captured quest hand-in; 10, 7500, 50000 and 70000 on captured vendor trades, each followed by
	///     <c>DispatchUpdateCash</c>. The values read as an amount rather than an id; the meaning is not confirmed.
	/// </param>
	public sealed record KnubotFinishTradeIIR(uint Handle, byte Env, ushort Version, uint TargetClass, uint TargetInstance, uint Flag, ulong Id)
	{
		/// <summary>The player pressed Keep: nothing is handed over.</summary>
		public bool Kept => Flag != 0;
	}
}
