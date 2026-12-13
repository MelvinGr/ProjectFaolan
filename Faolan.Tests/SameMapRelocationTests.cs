using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Database.Tables;
using Faolan.Core.Database.Repositories;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Xunit;

namespace Faolan.Tests
{
	// A same-map teleport - an inn door such as the Thirsty Dog's - keeps the connection, so the disconnect despawn never
	// runs. The viewers left at the door still hold the player there unless the teleport itself re-runs interest: a
	// viewer at the origin needs the n3ToClientQuit, and one near the destination the spawn. That pass is
	// `ResolveInterest`, whose despawn and spawn halves `InterestManagerTests` gates; these gate that the teleport
	// runs it, for every player in the zone.
	public class SameMapRelocationTests
	{
		private const uint Teleporter = 0x02000000;
		private const uint Watcher = 0x02000001;
		private const uint FarAway = 0x02000002;

		[Fact]
		public async Task RelocateSameMap_ReResolvesInterestForEveryPlayerInTheZone()
		{
			var (options, path) = TestDb.NewSeededDatabase(Teleporter);
			try
			{
				var output = new RecordingWorldOutbound();
				var sim = TestWorld.Build(new DatabaseRepository(new TestDb.ContextFactory(options))).Sim;
				sim.BindOutbound(output);

				var teleporter = Place(sim, Teleporter, new Vector3(933f, 158.8f, 718f)); // the inn interior
				Place(sim, Watcher, new Vector3(935f, 158.8f, 720f)); // standing beside them at the inn door
				Place(sim, FarAway, new Vector3(5000f, 0f, 5000f)); // nowhere near either end

				var street = new Vector3(45f, 158f, 124f);
				await sim.RelocateSameMap(teleporter.Client, street);

				Assert.Equal(street, teleporter.Position);
				// The watcher at the origin must be re-resolved, or they keep the teleporter drawn at the door; the
				// bystander is swept too, since the pass sends nothing to a player whose view did not change.
				Assert.Equal([Teleporter, Watcher, FarAway], output.InterestResolves.Order());
			}
			finally
			{
				TestDb.Delete(path);
			}
		}

		private static WorldEntity Place(WorldSimulation sim, uint handle, Vector3 position)
		{
			var client = new RecordingNetworkClient(handle);
			client.Session.Character.MapId = Map.TortageBeachId;
			var player = new WorldEntity(handle, Map.TortageBeachId, true, $"Player{handle:X}", client);
			sim.Players[client] = player;
			sim.World.Place(player, Map.TortageBeachId, position, Quaternion.Identity);
			return player;
		}
	}
}
