using System;
using System.Numerics;
using Faolan.Core.Extensions;

namespace Faolan.Core.Network.Codecs.World
{
	/// <summary>
	///     <c>e_Type_GC_GameAction_StartParticleEffect</c> (0xCFF6): the action tail that plays a named particle effect at a
	///     point in the world, carried by a <c>GameActionListIIR</c> addressed to the player who is to see it.
	/// </summary>
	/// <remarks>
	///     The type's key list is <c>209;86;138;28;29;30</c> (docs/re/gameaction-keylists.tsv): <c>GameAction_String0</c>
	///     (0x4D9, the effect name), <c>GameAction_AttractorID</c> (0x461), <c>GameAction_Angle</c> (0x49A, degrees) and
	///     <c>RelXPos</c>/<c>RelYPos</c>/<c>RelZPos</c> (0x2EE-0x2F0), which the client's executor (FUN_008ad180's class,
	///     execute at 0x8ad1a0) reads as integers and scales by 0.01, so the point travels in hundredths of a unit. The
	///     tail continues <c>GameActionData</c>'s grammar from the 0x2d6 word, like <see cref="ScryScriptWithParamsCodec" />:
	///     <code>
	///     [u32 0x2d6 = 0][u32 0x2f2 = 1][u32 0x2f5][u16 len][effect name]
	///     [u32 attractor][i32 angle][i32 x*100][i32 y*100][i32 z*100][u8 ends][u32 0]
	///     </code>
	///     The last two are the ReadSubClass trailer. Retail ends an effect it started with the same action, the trailer's
	///     flag set and the name without its <c>.particleeffect</c>.
	///     Every captured element is server-constructed: it carries a live <see cref="GameActionInstanceId" /> in the list's
	///     <c>field</c> word and 0x2f5 = <see cref="GameActionDataCodec.CtorSeed0x2f5" />, attractor 0 and angle 0. The
	///     volcano of "For the King" (quest 12564) plays fourteen of them in its cutscene (a level 20-21 barbarian capture,
	///     frames 101476-102454), all fourteen round-tripping byte-exact in VolcanoCutsceneTests.
	///     <para>
	///         A sub-record codec: it builds and reads the ActionTail <see cref="GameActionListCodec" /> carries, and
	///         declares no opcode.
	///     </para>
	/// </remarks>
	public static class StartParticleEffectActionCodec
	{
		/// <summary>e_Type_GC_GameAction_StartParticleEffect.</summary>
		public const uint TypeId = 0xCFF6;

		/// <summary>
		///     The attractor of the effect retail starts on a player who discovers a resurrection point, after the
		///     discovery banner and the <c>DispatchValidResurrectionSpots</c> list. Every one of the 46 captured discovery
		///     effects names it, with angle 0 and a zero offset, so the effect sits on the player rather than at a world
		///     point; the effect's name is the point's own (<c>RespawnPoint.DiscoveryEffect</c>).
		///     [V2: Captchabarb_rogue-barbarian_create_level1-10.tshark.json frames 12087 and 17755]
		/// </summary>
		public const uint RezzpointAttractor = 35;

		private const uint Fixed0x2d6 = 0;
		private const uint Fixed0x2f2 = 1;

		/// <summary>The wire's position unit: the client multiplies each coordinate by 0.01.</summary>
		private const float PositionScale = 100f;

		/// <summary>Canonical - the only method here that writes bytes.</summary>
		public static byte[] Build(StartParticleEffectAction value)
		{
			ArgumentNullException.ThrowIfNull(value);
			using var s = new FaolanStream();
			Write(s, value);
			return s.ToArray();
		}

		public static StartParticleEffectAction Parse(in ReadOnlySpan<byte> data)
		{
			var r = new SpanReader(data, nameof(StartParticleEffectActionCodec));
			var value = Read(ref r);
			r.EnsureAtEnd();
			return value;
		}

		internal static StartParticleEffectAction Read(ref SpanReader r)
		{
			r.ExpectU32Be(Fixed0x2d6, "fixed int 0x2d6");
			r.ExpectU32Be(Fixed0x2f2, "fixed int 0x2f2");
			r.ExpectU32Be(GameActionDataCodec.CtorSeed0x2f5, "fixed int 0x2f5");
			var effect = r.ReadStringU16Length();
			var attractor = r.ReadU32Be();
			var angle = r.ReadI32Be();
			var x = r.ReadI32Be();
			var y = r.ReadI32Be();
			var z = r.ReadI32Be();
			var ends = r.ReadU8();
			if (ends > 1)
				throw new System.IO.InvalidDataException($"{nameof(StartParticleEffectActionCodec)}: the trailer's flag is {ends}, not 0 or 1.");
			foreach (var expected in GameActionListCodec.ReadSubClassTrailer[1..])
				r.ExpectU8(expected, "ReadSubClass trailer");

			return new StartParticleEffectAction(effect, new Vector3(x / PositionScale, y / PositionScale, z / PositionScale), attractor, angle) { Ends = ends == 1 };
		}

		internal static void Write(FaolanStream s, StartParticleEffectAction v)
		{
			s.WriteUInt32(Fixed0x2d6)
				.WriteUInt32(Fixed0x2f2)
				.WriteUInt32(GameActionDataCodec.CtorSeed0x2f5)
				.WriteString(v.Effect)
				.WriteUInt32(v.AttractorId)
				.WriteUInt32(unchecked((uint)v.AngleDegrees))
				.WriteUInt32(unchecked((uint)Hundredths(v.Position.X)))
				.WriteUInt32(unchecked((uint)Hundredths(v.Position.Y)))
				.WriteUInt32(unchecked((uint)Hundredths(v.Position.Z)))
				.WriteByte(v.Ends ? (byte)1 : (byte)0)
				.WriteArray(GameActionListCodec.ReadSubClassTrailer[1..]);
		}

		private static int Hundredths(float coordinate) => (int)MathF.Round(coordinate * PositionScale);
	}

	/// <summary>
	///     A particle effect started at a world point: the effect's name (as the client's effect table spells it), the
	///     point, and the attractor and angle the action also carries.
	/// </summary>
	public sealed record StartParticleEffectAction(string Effect, Vector3 Position, uint AttractorId = 0, int AngleDegrees = 0)
	{
		/// <summary>It ends the effect of this name rather than starting it.</summary>
		public bool Ends { get; init; }
	}
}
