using System;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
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
			Assert.Equal(new StartParticleEffectAction(StartParticleEffectActionCodec.RezzpointDiscovered, Vector3.Zero, StartParticleEffectActionCodec.RezzpointAttractor), effect);

			Assert.Equal(body, GameActionListCodec.Build(list with { ActionTail = StartParticleEffectActionCodec.Build(effect) }));
		}

		[Fact]
		public async Task RezzpointEffect_IsSentOnThePlayer_AsRetailSendsIt()
		{
			var client = new RecordingNetworkClient(Player);

			await GameWire.SendRespawnPointDiscoveredEffect(client);

			// Everything but the element's live instance counter is retail's.
			var sent = GameActionListCodec.Parse(Body(Assert.Single(client.Sent)));
			var retail = GameActionListCodec.Parse(Convert.FromHexString(RetailRezzpointEffect));
			Assert.Equal(retail.FrameHandle, sent.FrameHandle);
			Assert.Equal(retail.DynelHandle, sent.DynelHandle);
			Assert.True(retail.ActionTail.SequenceEqual(sent.ActionTail));
		}

		// A world IIR goes out as a DispatchPassBlob whose body is [u32 length][record].
		private static byte[] Body(byte[] frame)
		{
			return Rpc.Parse(frame).Body.ToArray()[4..];
		}
	}
}
