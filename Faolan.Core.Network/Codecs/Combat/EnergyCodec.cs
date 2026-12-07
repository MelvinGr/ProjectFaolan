using System;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Constants;

namespace Faolan.Core.Network.Codecs.Combat
{
	/// <summary>
	///     EnergyIIR - the actor's energy pool, the yellow sprint bar's value:
	///     <c>[subop][class][actor][u8 env=0x01][u32 energy]</c>, 17 bytes.
	/// </summary>
	/// <remarks>
	///     <para>
	///         The value is the energy pool (<see cref="CharacterStatId.Energy" />'s space), never stamina: every one of
	///         the 8,520 EnergyIIRs across the six barbarian, bear shaman and priest captures carries a value in 0..14000
	///         (9000 tops for the priest). They are sent with <c>DispatchSetIsSprinting</c>, with
	///         <c>DispatchSyncRegenDelayed</c> and once a second while the pool moves, never as part of a hit. The
	///         client loads the value into its own copy of the pool, so a stamina value here empties the sprint bar.
	///     </para>
	///     <para>
	///         The env byte is 0x01 here rather than the 0x00 most world IIRs carry, on every captured record.
	///     </para>
	/// </remarks>
	public static class EnergyCodec
	{
		public const uint Opcode = (uint)IirTypes.EnergyIIR;

		/// <summary>The env byte every captured EnergyIIR carries.</summary>
		public const byte EnergyEnv = 0x01;

		/// <summary>Canonical build: the only method here that writes bytes.</summary>
		public static byte[] Build(EnergyIIR value)
		{
			ArgumentNullException.ThrowIfNull(value);
			using var s = new FaolanStream();
			Write(s, value);
			return s.ToArray();
		}

		public static byte[] Build(uint actor, uint energy)
		{
			return Build(new EnergyIIR(actor, EnergyEnv, energy));
		}

		public static EnergyIIR Parse(in ReadOnlySpan<byte> data)
		{
			var r = new SpanReader(data, nameof(EnergyCodec));
			var value = Read(ref r);
			r.EnsureAtEnd();
			return value;
		}

		internal static EnergyIIR Read(ref SpanReader r)
		{
			r.ExpectU32Be(Opcode, "EnergyIIR subop");
			r.ExpectU32Be(EntityClass.Character, "entity class");
			var actor = r.ReadU32Be();
			var env = r.ReadU8();
			return new EnergyIIR(actor, env, r.ReadU32Be());
		}

		internal static void Write(FaolanStream s, EnergyIIR v)
		{
			s.WriteUInt32(Opcode).WriteUInt32(EntityClass.Character).WriteUInt32(v.Actor).WriteByte(v.Env).WriteUInt32(v.Energy);
		}
	}

	/// <summary>The EnergyIIR body.</summary>
	public sealed record EnergyIIR(uint Actor, byte Env, uint Energy);
}
