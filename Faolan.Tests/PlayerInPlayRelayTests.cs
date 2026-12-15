using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     Locks what keeps a player's health right on everyone else's screen:
	///     <see cref="WorldBroadcaster.BroadcastCharInPlay" /> puts them in play for the clients that already have them,
	///     and <see cref="WorldBroadcaster.RelayPlayerRecordToViewers" /> relays their regen and health StatDamage. Each
	///     reaches only the clients that have the player spawned.
	/// </summary>
	public class PlayerInPlayRelayTests
	{
		private const uint MapId = 4010;

		[Fact]
		public async Task BroadcastCharInPlay_ReachesEveryoneWhoHasThePlayer_NotThePlayerOrAStranger()
		{
			var sim = TestWorld.Simulation();
			var broadcaster = TestWorld.Broadcaster(sim);

			const uint playerHandle = 0x01316e68;
			var player = Place(sim, playerHandle);
			var groupmate = Place(sim, 0x01316e71); // was sent the player while it loaded
			var stranger = Place(sim, 0x01316d99); // in the zone, never sent the player
			sim.PlayerWorldEntity(groupmate)!.Knowledge.Known.Add(playerHandle);

			await broadcaster.BroadcastCharInPlay(sim.PlayerWorldEntity(player)!);

			Assert.Empty(player.Sent);
			Assert.Empty(stranger.Sent);
			var sent = Assert.Single(groupmate.Sent);
			var record = CharInPlayCodec.Build(new CharInPlayIIR(playerHandle));
			Assert.Equal(record, sent[^record.Length..]);
		}

		[Fact]
		public async Task RelayPlayerRecordToViewers_ReachesEveryoneWhoHasThePlayer_NotThePlayerOrAStranger()
		{
			var sim = TestWorld.Simulation();
			var broadcaster = TestWorld.Broadcaster(sim);

			const uint playerHandle = 0x01316e68;
			var player = Place(sim, playerHandle);
			var groupmate = Place(sim, 0x01316e71);
			var stranger = Place(sim, 0x01316d99);
			sim.PlayerWorldEntity(groupmate)!.Knowledge.Known.Add(playerHandle);

			var record = CombatService.RegenRecord(playerHandle, 1500, 0, 0);
			await broadcaster.RelayPlayerRecordToViewers(player, record);

			Assert.Empty(player.Sent);
			Assert.Empty(stranger.Sent);
			var sent = Assert.Single(groupmate.Sent);
			Assert.Equal(record, sent[^record.Length..]);
		}

		[Fact]
		public void InPlayPlayerHeader_DiffersFromTheDefaultOnlyByTheInPlayBit()
		{
			// Bit 1 is the client's in-play stat (0xC2); the rest of the word is the player shape both carry.
			Assert.Equal(SimpleCharFullUpdateIIR.DefaultCoreCharIirHeader | 0x2u, SimpleCharFullUpdateIIR.InPlayPlayerCoreCharIirHeader);
			Assert.Equal(0u, SimpleCharFullUpdateIIR.DefaultCoreCharIirHeader & 0x2u);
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
