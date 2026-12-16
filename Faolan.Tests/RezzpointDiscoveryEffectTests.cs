using System;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Text;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Network.Protocol;
using Faolan.GameServer.Wire;
using Faolan.Tests.Support;
using Xunit;

namespace Faolan.Tests
{
	// The particle effect retail starts on a player who discovers a resurrection point. The expected body is retail's,
	// with the captured player's handle replaced by Player.
	public class RezzpointDiscoveryEffectTests
	{
		private const uint Player = 0x00001234;
		private const string ShortEffect = "special_rezzpoint_player";
		private const string LongEffect = "special_rezzpoint_player.particleeffect";

		// 1-10 barbarian capture fr12087: the effect started on the player who discovered a resurrection point.
		private const string RetailRezzpointEffect =
			"f508f4c10000c3500000123400000007e20000cff60000926500000004000000000000000100000000000000010000000000187370656369616c5f72657a7a706f696e745f706c6179657200000023000000000000000000000000000000000000000000";

		[Fact]
		public void RezzpointEffect_RoundTripsRetailsBody()
		{
			var body = Convert.FromHexString(RetailRezzpointEffect);

			var list = GameActionListCodec.Parse(body);
			Assert.True(list.IsParticleEffectAction);

			var effect = StartParticleEffectActionCodec.Parse(list.ActionTail);
			Assert.Equal(new StartParticleEffectAction(ShortEffect, Vector3.Zero, StartParticleEffectActionCodec.RezzpointAttractor), effect);

			Assert.Equal(body, GameActionListCodec.Build(list with { ActionTail = StartParticleEffectActionCodec.Build(effect) }));
		}

		[Fact]
		public async Task RezzpointEffect_IsSentOnThePlayer_AsRetailSendsIt()
		{
			var client = new RecordingNetworkClient(Player);

			await GameWire.SendRespawnPointDiscoveredEffect(client, ShortEffect);

			// Everything but the element's live instance counter is retail's.
			var sent = GameActionListCodec.Parse(Body(Assert.Single(client.Sent)));
			var retail = GameActionListCodec.Parse(Convert.FromHexString(RetailRezzpointEffect));
			Assert.Equal(retail.FrameHandle, sent.FrameHandle);
			Assert.Equal(retail.DynelHandle, sent.DynelHandle);
			Assert.True(retail.ActionTail.SequenceEqual(sent.ActionTail));
		}

		[Fact]
		public async Task RezzpointEffect_NamesThePointsOwnEffect()
		{
			// The Khemi festival points play the asset's long name (the 1-10 and level-80 assassin captures).
			var client = new RecordingNetworkClient(Player);

			await GameWire.SendRespawnPointDiscoveredEffect(client, LongEffect);

			var sent = GameActionListCodec.Parse(Body(Assert.Single(client.Sent)));
			Assert.Equal(new StartParticleEffectAction(LongEffect, Vector3.Zero, StartParticleEffectActionCodec.RezzpointAttractor),
				StartParticleEffectActionCodec.Parse(sent.ActionTail));
		}

		[Theory]
		[InlineData(784237u, null)]
		[InlineData(3512713u, "K3y&#36;x")]
		public void DiscoveryBanner_ParsesBackToThePoint(uint pointId, string? nameKey)
		{
			var banner = new RespawnPointDiscovered(pointId, nameKey);
			Assert.Equal(banner, RespawnPointDiscoveredCodec.Parse(RespawnPointDiscoveredCodec.Build(banner)));
		}

		[Fact]
		public void DiscoveryBanner_RefusesAnotherFeedbackString()
		{
			Assert.Throws<CodecParseException>(() => RespawnPointDiscoveredCodec.Parse(FeedbackXml.TradeWasAborted));
		}

		// A world IIR goes out as a DispatchPassBlob whose body is [u32 length][record].
		private static byte[] Body(byte[] frame)
		{
			return Rpc.Parse(frame).Body.ToArray()[4..];
		}
	}
}
