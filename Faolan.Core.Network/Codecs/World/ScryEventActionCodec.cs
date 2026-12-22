using System;
using Faolan.Core.Extensions;

namespace Faolan.Core.Network.Codecs.World
{
	/// <summary>
	///     <c>SendScryEvent</c> (GameAction 53241): the action tail that raises a named event in the playfield's scry
	///     scripts, carried by a <c>GameActionListIIR</c> framed on the NPC whose dialogue line fires it.
	/// </summary>
	/// <remarks>
	///     The type's key list is <c>[209 EventString, 39, 5, 6]</c> (<c>Faolan.Core.Rdb.GameActionTypes</c>), so the tail
	///     after the fixed words is the event string (u16 length), key 39, then keys 5 and 6, which retail fills with the
	///     player's id32 (<c>0xC350</c>, the player). The action is server-constructed: it carries a live
	///     <see cref="GameActionInstanceId" /> and the constructor's 0x2f5 seed (<see cref="GameActionDataCodec.CtorSeed0x2f5" />).
	///     Raboz's "I will." in Kira's Crypt is the worked example: <c>CutHand</c>, key 39 at 262, on the player
	///     (a level 21-22 barbarian capture, frame 63750). [V1: one capture of the record; key 39's meaning is not
	///     decoded, 262 is that capture's value.]
	///     <para>A sub-record codec: it builds and reads the ActionTail <see cref="GameActionListCodec" /> carries.</para>
	/// </remarks>
	public static class ScryEventActionCodec
	{
		/// <summary>e_Type_GC_GameAction_SendScryEvent.</summary>
		public const uint TypeId = 53241;

		/// <summary>Key 39 as Raboz's <c>CutHand</c> carries it. Undecoded.</summary>
		public const uint CapturedKey39 = 262;

		private const uint Fixed0x2d6 = 0;
		private const uint Fixed0x2f2 = 1;

		/// <summary>Canonical - the only method here that writes bytes.</summary>
		public static byte[] Build(ScryEventAction value)
		{
			ArgumentNullException.ThrowIfNull(value);
			using var s = new FaolanStream();
			Write(s, value);
			return s.ToArray();
		}

		public static ScryEventAction Parse(in ReadOnlySpan<byte> data)
		{
			var r = new SpanReader(data, nameof(ScryEventActionCodec));
			var value = Read(ref r);
			r.EnsureAtEnd();
			return value;
		}

		internal static ScryEventAction Read(ref SpanReader r)
		{
			r.ExpectU32Be(Fixed0x2d6, "fixed int 0x2d6");
			r.ExpectU32Be(Fixed0x2f2, "fixed int 0x2f2");
			r.ExpectU32Be(GameActionDataCodec.CtorSeed0x2f5, "fixed int 0x2f5");
			var eventString = r.ReadStringU16Length();
			var key39 = r.ReadU32Be();
			var targetClass = r.ReadU32Be();
			var target = r.ReadU32Be();
			foreach (var expected in GameActionListCodec.ReadSubClassTrailer)
				r.ExpectU8(expected, "ReadSubClass trailer");
			return new ScryEventAction(eventString, key39, targetClass, target);
		}

		internal static void Write(FaolanStream s, ScryEventAction v)
		{
			s.WriteUInt32(Fixed0x2d6)
				.WriteUInt32(Fixed0x2f2)
				.WriteUInt32(GameActionDataCodec.CtorSeed0x2f5)
				.WriteString(v.EventString)
				.WriteUInt32(v.Key39)
				.WriteUInt32(v.TargetClass)
				.WriteUInt32(v.Target)
				.WriteArray(GameActionListCodec.ReadSubClassTrailer);
		}
	}

	/// <summary>A scry event: its name, key 39, and the id32 it names (keys 5 and 6).</summary>
	public sealed record ScryEventAction(string EventString, uint Key39, uint TargetClass, uint Target);
}
