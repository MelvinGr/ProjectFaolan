using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Faolan.Core.Extensions;

namespace Faolan.Core.Network.Codecs.World
{
	/// <summary>
	///     <c>e_Type_GC_GameAction_StartClientSideScryScriptWithParams</c> (0xD00C) with free-form params: the action tail
	///     that starts a client-side scry script and hands it named values, carried by a <c>GameActionListIIR</c>
	///     addressed to the player.
	/// </summary>
	/// <remarks>
	///     The tail is the vista's (<see cref="VistaScryActionCodec" />), and the key list is the same
	///     <c>ScriptID;ScriptParams</c>: the fixed 0x2d6/0x2f2 words, the template-loaded seed, the script id, the params
	///     as one u16-length string, then the ReadSubClass trailer. What differs is only what the params name, which is
	///     per script: a vista states a camera path, a quest cutscene the live handles of its actors,
	///     <c>Guard=50000:308890;Arias=50000:308849</c> (<c>&lt;entity class&gt;:&lt;instance&gt;</c>, decimal), a
	///     volcano its particle list. So this codec keeps the params as ordered pairs and composes them back in that order,
	///     which is what makes the round trip byte-exact. A level 1-10 barbarian capture, frame 68480.
	///     <para>
	///         A sub-record codec: it builds and reads the ActionTail <see cref="GameActionListCodec" /> carries, and
	///         declares no opcode.
	///     </para>
	/// </remarks>
	public static class ScryScriptWithParamsCodec
	{
		/// <summary>e_Type_GC_GameAction_StartClientSideScryScriptWithParams.</summary>
		public const uint StartTypeId = VistaScryActionCodec.StartTypeId;

		private const uint Fixed0x2d6 = 0;
		private const uint Fixed0x2f2 = 1;

		/// <summary>Canonical - the only method here that writes bytes.</summary>
		public static byte[] Build(ScryScriptWithParams value)
		{
			ArgumentNullException.ThrowIfNull(value);
			using var s = new FaolanStream();
			Write(s, value);
			return s.ToArray();
		}

		public static ScryScriptWithParams Parse(in ReadOnlySpan<byte> data)
		{
			var r = new SpanReader(data, nameof(ScryScriptWithParamsCodec));
			var value = Read(ref r);
			r.EnsureAtEnd();
			return value;
		}

		internal static ScryScriptWithParams Read(ref SpanReader r)
		{
			r.ExpectU32Be(Fixed0x2d6, "fixed int 0x2d6");
			r.ExpectU32Be(Fixed0x2f2, "fixed int 0x2f2");
			r.ExpectU32Be(GameActionDataCodec.CapturedSeed0x2f5, "fixed int 0x2f5");
			var scriptId = r.ReadU32Be();
			var spec = r.ReadStringU16Length();
			foreach (var expected in GameActionListCodec.ReadSubClassTrailer)
				r.ExpectU8(expected, "ReadSubClass trailer");

			var pairs = new List<ScryScriptParam>();
			foreach (var pair in spec.Split(';', StringSplitOptions.RemoveEmptyEntries))
			{
				var split = pair.IndexOf('=');
				if (split <= 0)
					throw CodecParseException.Unexpected(nameof(ScryScriptWithParamsCodec), 0, "a key=value pair", pair);
				pairs.Add(new ScryScriptParam(pair[..split], pair[(split + 1)..]));
			}

			return new ScryScriptWithParams(scriptId, pairs);
		}

		// The params as the wire spells them: `key=value` pairs joined by `;`, in the order given.
		internal static string Compose(IEnumerable<ScryScriptParam> parameters)
		{
			return string.Join(';', parameters.Select(p => $"{p.Key}={p.Value}"));
		}

		internal static void Write(FaolanStream s, ScryScriptWithParams v)
		{
			s.WriteUInt32(Fixed0x2d6)
				.WriteUInt32(Fixed0x2f2)
				.WriteUInt32(GameActionDataCodec.CapturedSeed0x2f5)
				.WriteUInt32(v.ScriptId)
				.WriteString(Compose(v.Params))
				.WriteArray(GameActionListCodec.ReadSubClassTrailer);
		}
	}

	/// <summary>A client-side scry script start and the params it is handed, in order.</summary>
	public sealed record ScryScriptWithParams(uint ScriptId, IReadOnlyList<ScryScriptParam> Params);

	/// <summary>One <c>key=value</c> param.</summary>
	public sealed record ScryScriptParam(string Key, string Value)
	{
		/// <summary>A param naming a live entity: <c>&lt;entity class&gt;:&lt;instance&gt;</c>, both decimal.</summary>
		public static ScryScriptParam Entity(string key, uint entityClass, uint handle) =>
			new(key, string.Create(CultureInfo.InvariantCulture, $"{entityClass}:{handle}"));
	}
}
