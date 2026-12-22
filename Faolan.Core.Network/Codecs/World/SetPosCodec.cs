using System;
using System.Numerics;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Constants;

namespace Faolan.Core.Network.Codecs.World
{
	// SetPosIIR_c (0x04B80B24) - the teleport/snap record: position(3) + rotation(4) floats + a trailing bool
	// (FUN_00a33770; the client finite-checks the pos & rot).
	//
	// The u32 length prefix belongs to the sender - WorldIir.Send writes it.
	//
	// The entity is a character, except in a c2s form that names none (class and handle both 0). One level-80 capture
	// carries 358 of them over five minutes, all at y = 0 and 351 at one spot, after 226 bodies with the same tail under
	// a zero IIR type. Retail does not move the player on them (its own s2c SetPos keeps placing the player elsewhere),
	// so the server leaves them unrouted (the listener's unhandled-subopcode log).
	public static class SetPosCodec
	{
		public const uint Opcode = (uint)IirTypes.SetPosIIR;

		/// <summary>The entity class and handle of the c2s form, which names no entity.</summary>
		public const uint NoEntity = 0;

		// Canonical - the only method here that writes bytes.
		public static byte[] Build(SetPosIIR value)
		{
			ArgumentNullException.ThrowIfNull(value);
			using var s = new FaolanStream();
			Write(s, value);
			return s.ToArray();
		}

		public static byte[] Build(uint handle, Vector3 position, Quaternion rotation, byte flag = 0x00, byte env = 0x00)
		{
			return Build(new SetPosIIR(handle, env, position, rotation, flag));
		}

		public static SetPosIIR Parse(in ReadOnlySpan<byte> data)
		{
			var r = new SpanReader(data, nameof(SetPosCodec));
			var value = Read(ref r);
			r.EnsureAtEnd();
			return value;
		}

		internal static SetPosIIR Read(ref SpanReader r)
		{
			r.ExpectU32Be(Opcode, "SetPosIIR subop");
			var entityClass = r.PeekU32Be() == NoEntity ? r.ExpectU32Be(NoEntity, "entity class") : r.ExpectU32Be(EntityClass.Character, "entity class");
			var handle = entityClass == NoEntity ? r.ExpectU32Be(NoEntity, "entity handle") : r.ReadU32Be();
			var env = r.ReadU8();
			var position = r.ReadVector3Be();
			var rotation = r.ReadQuaternionBe();
			return new SetPosIIR(handle, env, position, rotation, r.ReadU8(), entityClass);
		}

		internal static void Write(FaolanStream s, SetPosIIR v)
		{
			s.WriteUInt32(Opcode).WriteUInt32(v.EntityClass).WriteUInt32(v.Handle).WriteByte(v.Env).WriteVector3(v.Position).WriteQuaternion(v.Rotation).WriteByte(v.Flag);
		}
	}

	/// <param name="EntityClass">The entity's class: the character class, or <see cref="SetPosCodec.NoEntity" /> in the c2s form.</param>
	public sealed record SetPosIIR(uint Handle, byte Env, Vector3 Position, Quaternion Rotation, byte Flag, uint EntityClass = EntityClass.Character);
}
