using System.Numerics;
using Faolan.Core.Enums;
using System.Threading.Tasks;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.Core.Network.Codecs.World;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     Locks <see cref="WorldBroadcaster.BroadcastHealthToOtherViewers" />: when one player hits a mob, every other
	///     player who has built that mob is sent its new health, and the attacker is not (their own client was told by
	///     the swing ack or their own pin, and a second application would double the hit).
	/// </summary>
	public class NpcHealthRelayTests
	{
		private const uint MapId = 4010;
		private const uint MobHandle = 0x00A00001;

		[Fact]
		public async Task BroadcastHealthToOtherViewers_ReachesOtherViewersOfTheMob_NotTheAttackerOrAStranger()
		{
			var sim = TestWorld.Simulation();
			var broadcaster = TestWorld.Broadcaster(sim);

			var attacker = Place(sim, 0x01316e68);
			var helper = Place(sim, 0x01316e71); // fighting the same mob
			var stranger = Place(sim, 0x01316d99); // in the zone, never built the mob

			var mob = new WorldEntity(MobHandle, MapId, false, "Mob", null!);
			sim.World.Place(mob, MapId, Vector3.Zero, Quaternion.Identity);
			sim.PlayerWorldEntity(attacker)!.Knowledge.Known.Add(MobHandle);
			sim.PlayerWorldEntity(helper)!.Knowledge.Known.Add(MobHandle);

			var currents = new CharacterStatBlock().Set(CharacterStatId.HealthCurrent, 4200);
			await broadcaster.BroadcastHealthToOtherViewers(mob, sim.PlayerWorldEntity(attacker), currents);

			Assert.Empty(attacker.Sent);
			Assert.Empty(stranger.Sent);
			var sent = Assert.Single(helper.Sent);

			var record = StatUpdateCodec.Build(MobHandle, currents);
			Assert.Equal(record, sent[^record.Length..]);
		}

		private static RecordingNetworkClient Place(WorldSimulation sim, uint handle)
		{
			var client = new RecordingNetworkClient(handle);
			var entity = new WorldEntity(handle, MapId, true, $"P{handle:x8}", client);
			sim.Players[client] = entity;
			sim.World.Place(entity, MapId, Vector3.Zero, Quaternion.Identity);
			return client;
		}
	}
}
