using System;
using Faolan.Core.Extensions;

namespace Faolan.Core.Network.Codecs.World
{
	/// <summary>
	///     <c>StartServerSideScryScriptWithParams</c> (0xD00D) with its parameters left as they stand: the server tells the
	///     player's client that it ran a script on them. The action tail a <see cref="GameActionListCodec" /> body carries.
	/// </summary>
	/// <remarks>
	///     <see cref="TravelActionCodec" /> is built on it: it reads the parameters of the one script behind every wagoner's
	///     trip, and refuses any other. The voyage to the Uncharted Island runs its own: a level 40 barbarian's capture, frame
	///     110079.
	///     <para>A sub-record codec: it builds and reads the ActionTail, and declares no opcode.</para>
	/// </remarks>
	public static class ServerScriptActionCodec
	{
		public const uint TypeId = TravelActionCodec.TypeId;

		private const uint Fixed0x2d6 = 0;
		private const uint Fixed0x2f2 = 1;

		/// <summary>Canonical - the only method here that writes bytes.</summary>
		public static byte[] Build(ServerScriptAction value)
		{
			ArgumentNullException.ThrowIfNull(value);
			using var s = new FaolanStream();
			Write(s, value);
			return s.ToArray();
		}

		public static ServerScriptAction Parse(in ReadOnlySpan<byte> data)
		{
			var r = new SpanReader(data, nameof(ServerScriptActionCodec));
			var value = Read(ref r);
			r.EnsureAtEnd();
			return value;
		}

		internal static ServerScriptAction Read(ref SpanReader r)
		{
			r.ExpectU32Be(Fixed0x2d6, "fixed int 0x2d6");
			r.ExpectU32Be(Fixed0x2f2, "fixed int 0x2f2");
			r.ExpectU32Be(GameActionDataCodec.CtorSeed0x2f5, "fixed int 0x2f5");
			var scriptId = r.ReadU32Be();
			var parameters = r.ReadStringU16Length();
			foreach (var expected in GameActionListCodec.ReadSubClassTrailer)
				r.ExpectU8(expected, "ReadSubClass trailer");
			return new ServerScriptAction(scriptId, parameters);
		}

		internal static void Write(FaolanStream s, ServerScriptAction v)
		{
			s.WriteUInt32(Fixed0x2d6)
				.WriteUInt32(Fixed0x2f2)
				.WriteUInt32(GameActionDataCodec.CtorSeed0x2f5)
				.WriteUInt32(v.ScriptId)
				.WriteString(v.Parameters)
				.WriteArray(GameActionListCodec.ReadSubClassTrailer);
		}
	}

	/// <summary>A server-side script and the parameters it ran with.</summary>
	public sealed record ServerScriptAction(uint ScriptId, string Parameters);
}
