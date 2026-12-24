using System;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.GameServer.World;
using Xunit;

namespace Faolan.Tests
{
	public class WaveRespawnTimerTests
	{
		/// <summary>
		///     The two retail replies to RequestWaveRespawnTimerUpdate, after the level 5-10 Bear Shaman's White Sands PvP
		///     death (frames 28941 and 29019): 12.25 s and 7.55 s to the wave, faction counter 2.
		/// </summary>
		[Theory]
		[InlineData("4143fbb400000002", 12.2489f)]
		[InlineData("40f1a8e500000002", 7.5518f)]
		public void CapturedReplies_RoundTripByteExact(string hex, float seconds)
		{
			var bytes = Convert.FromHexString(hex);

			var timer = WaveRespawnTimerCodec.Parse(bytes);

			Assert.Equal(seconds, timer.SecondsLeft, 3);
			Assert.Equal(2u, timer.FactionCounter);
			Assert.Equal(bytes, WaveRespawnTimerCodec.Build(timer));
		}

		[Fact]
		public void Waves_FallOnFifteenSecondBoundaries()
		{
			var start = DateTimeOffset.FromUnixTimeMilliseconds(15_000L * 1000);

			Assert.Equal(15f, PlayerDeathService.SecondsToNextWave(start));
			Assert.Equal(2.5f, PlayerDeathService.SecondsToNextWave(start.AddSeconds(12.5)));
			Assert.Equal(PlayerDeathService.WaveIndex(start) + 1, PlayerDeathService.WaveIndex(start.AddSeconds(15)));
		}
	}
}
