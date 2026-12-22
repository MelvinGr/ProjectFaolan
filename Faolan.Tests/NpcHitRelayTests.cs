using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     Locks <see cref="WorldBroadcaster.BroadcastHitToOtherViewers" /> and
	///     <see cref="WorldBroadcaster.BroadcastNpcAttackToViewers" />: a hit is sent to every other player who has built
	///     the entity it concerns, and not to the player whose own client is sent it directly.
	/// </summary>
	public class NpcHitRelayTests
	{
		private const uint MapId = 4010;
		private const uint MobHandle = 0x00A00001;

		[Fact]
		public async Task BroadcastHitToOtherViewers_ReachesOtherViewersOfTheMob_NotTheAttackerOrAStranger()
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

			var record = DamageResultCodec.Build(MobHandle, 0x01316e68, 4200, DamageSchool.Crushing);
			await broadcaster.BroadcastHitToOtherViewers(mob, sim.PlayerWorldEntity(attacker), record);

			Assert.Empty(attacker.Sent);
			Assert.Empty(stranger.Sent);
			var sent = Assert.Single(helper.Sent);
			Assert.Equal(record, sent[^record.Length..]);
		}

		[Fact]
		public async Task BroadcastNpcAttackToViewers_ShowsTheMobsAttackToEveryoneWhoSeesTheMob_NotTheVictim()
		{
			var sim = TestWorld.Simulation();
			var broadcaster = TestWorld.Broadcaster(sim);

			var victim = Place(sim, 0x01316e68);
			var bystander = Place(sim, 0x01316e71); // watching the mob
			var stranger = Place(sim, 0x01316d99); // in the zone, never built the mob

			var mob = new WorldEntity(MobHandle, MapId, false, "Mob", null!);
			sim.World.Place(mob, MapId, Vector3.Zero, Quaternion.Identity);
			sim.PlayerWorldEntity(victim)!.Knowledge.Known.Add(MobHandle);
			sim.PlayerWorldEntity(bystander)!.Knowledge.Known.Add(MobHandle);

			var record = new byte[] { 1, 2, 3, 4 };
			await broadcaster.BroadcastNpcAttackToViewers(victim, MobHandle, record);

			Assert.Empty(victim.Sent);
			Assert.Empty(stranger.Sent);
			var sent = Assert.Single(bystander.Sent);
			Assert.Equal(record, sent[^record.Length..]);
		}

		[Fact]
		public async Task BroadcastNpcAttackToViewers_ShowsTheVictimsHitToEveryoneWhoSeesTheVictim()
		{
			var sim = TestWorld.Simulation();
			var broadcaster = TestWorld.Broadcaster(sim);

			var victim = Place(sim, 0x01316e68);
			var groupmate = Place(sim, 0x01316e71); // has the victim loaded
			var stranger = Place(sim, 0x01316d99); // does not
			sim.PlayerWorldEntity(groupmate)!.Knowledge.Known.Add(0x01316e68);

			var record = DamageResultCodec.Build(0x01316e68, MobHandle, 1500, DamageSchool.Piercing);
			await broadcaster.BroadcastNpcAttackToViewers(victim, 0x01316e68, record);

			Assert.Empty(victim.Sent);
			Assert.Empty(stranger.Sent);
			var sent = Assert.Single(groupmate.Sent);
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
