using System;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;

namespace Faolan.Core.Network.Codecs.Combat
{
	/// <summary>
	///     GameCharInterface.DispatchReplyWaveRespawnTimerUpdate - the answer to the client's
	///     <c>RequestWaveRespawnTimerUpdate</c> while its resurrect window counts down to the next respawn wave.
	/// </summary>
	/// <remarks>
	///     The body is <c>[f32 BE secondsLeft][u32 BE factionCounter]</c>, the client's own parameter names
	///     (<c>DispatchReplyWaveRespawnTimerUpdate(timeLeft, factionCounter)</c>). Both retail replies, in the Bear
	///     Shaman's White Sands PvP death, carry 12.25 s and 7.55 s that land on the same wave, and a counter of 2.
	///     [V1: WaveRespawnTimerTests.CapturedReplies_RoundTripByteExact]
	/// </remarks>
	public static class WaveRespawnTimerCodec
	{
		public const uint Method = (uint)GameCharInterfaceMethods.DispatchReplyWaveRespawnTimerUpdate;

		/// <summary>Canonical build: the only method here that writes bytes.</summary>
		public static byte[] Build(WaveRespawnTimer value)
		{
			ArgumentNullException.ThrowIfNull(value);
			using var s = new FaolanStream();
			s.WriteFloat(value.SecondsLeft).WriteUInt32(value.FactionCounter);
			return s.ToArray();
		}

		public static WaveRespawnTimer Parse(in ReadOnlySpan<byte> data)
		{
			var r = new SpanReader(data, nameof(WaveRespawnTimerCodec));
			var value = new WaveRespawnTimer(r.ReadF32Be(), r.ReadU32Be());
			r.EnsureAtEnd();
			return value;
		}
	}

	/// <param name="SecondsLeft">Seconds until the next respawn wave.</param>
	/// <param name="FactionCounter">The client's <c>factionCounter</c>; retail sends 2. Its meaning is not decoded.</param>
	public sealed record WaveRespawnTimer(float SecondsLeft, uint FactionCounter);
}
