using System.Numerics;
using System.Threading.Tasks;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Xunit;

namespace Faolan.Tests
{
	// A despawn (n3ToClientQuit) goes only to a client that built the handle, and an NPC handle is marked built by the
	// client's 0x2020 poll. A client never polls for another player, so a player handle has to be confirmed some other
	// way, or no departing player is ever despawned: one who went through an inn door or walked out of range stayed
	// drawn where they were last seen, for ever. A player spawn counts as built once the viewer is past its loading
	// screen, which is the state the gate exists to protect.
	public class PlayerDespawnConfirmationTests
	{
		private const uint MapId = 4010; // Tortage Beach
		private const uint Viewer = 0x02000000;
		private const uint Other = 0x02000001;

		[Fact]
		public async Task APlayerSpawnedToAViewerInPlay_IsDespawnedWhenTheyLeave()
		{
			var (broadcaster, viewer, viewerEntity, other) = Harness();

			// The other player was spawned to the viewer: Known, and the dispatch's confirmation.
			viewerEntity.Knowledge.Known.Add(Other);
			PlayerKnowledge.NotePlayerSpawnSent(viewerEntity, other);
			Assert.Contains(Other, viewerEntity.Knowledge.Confirmed);

			other.Position = new Vector3(1000f, 0f, 1000f); // through the inn door
			await broadcaster.ResolveInterest(viewer);

			Assert.Single(viewer.Sent); // the n3ToClientQuit
			Assert.DoesNotContain(Other, viewerEntity.Knowledge.Known);
		}

		[Fact]
		// While the viewer is still on its loading screen the spawn is not yet counted as built, so a quick departure is
		// forgotten without a quit - the null-dynel crash the gate exists for.
		public void APlayerSpawnedToALoadingViewer_IsNotConfirmedYet()
		{
			var (_, viewer, viewerEntity, other) = Harness();
			viewer.Session.HasPendingPost205FFollowUp = true; // entry delivered, ready burst not flushed yet

			PlayerKnowledge.NotePlayerSpawnSent(viewerEntity, other);

			Assert.DoesNotContain(Other, viewerEntity.Knowledge.Confirmed);
		}

		[Fact]
		// An NPC is still confirmed only by the client's own poll.
		public void AnNpcSpawn_IsNotConfirmedBySending()
		{
			var (_, _, viewerEntity, _) = Harness();
			var npc = new WorldEntity(0x01400001, MapId, false, "Pict", null!);

			PlayerKnowledge.NotePlayerSpawnSent(viewerEntity, npc);

			Assert.DoesNotContain(npc.Handle, viewerEntity.Knowledge.Confirmed);
		}

		private static (WorldBroadcaster Broadcaster, RecordingNetworkClient Viewer, WorldEntity ViewerEntity, WorldEntity Other) Harness()
		{
			var sim = TestWorld.Simulation();
			var broadcaster = TestWorld.Broadcaster(sim);

			var (viewer, viewerEntity) = Place(sim, Viewer, Vector3.Zero);
			var (_, other) = Place(sim, Other, new Vector3(5f, 0f, 5f));
			return (broadcaster, viewer, viewerEntity, other);
		}

		private static (RecordingNetworkClient Client, WorldEntity Entity) Place(WorldSimulation sim, uint handle, Vector3 position)
		{
			var client = new RecordingNetworkClient(handle);
			client.Session.WorldEntryDelivered = true;
			var entity = new WorldEntity(handle, MapId, true, $"P{handle:x8}", client);
			sim.Players[client] = entity;
			sim.World.Place(entity, MapId, position, Quaternion.Identity);
			return (client, entity);
		}
	}
}
