using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	// A kill on the Tortage beach is for good: across the retail captures no creature on Tortage Island (4010) came back
	// after it died, so the map carries Map.NpcsStayDead and its zone loads every creature - placed and pooled - as one
	// that fades after death, with no pool topping the camp back up. City of Tortage keeps the ordinary respawn.
	public class StayDeadMapTests
	{
		private const uint CityOfTortageId = 4020;
		private const uint Instance = 1;

		[Fact]
		public async Task OnlyTortageIsland_KeepsItsDead()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));

			var stayDead = await db.Maps.AsNoTracking().Where(m => m.NpcsStayDead).Select(m => m.Id).ToListAsync(TestContext.Current.CancellationToken);

			Assert.Equal([Map.TortageBeachId], stayDead);
		}

		[Fact]
		public async Task TortageBeach_LoadsEveryCreatureToStayDead_AndNoPoolReplacesAKill()
		{
			var (loader, ambient, sim) = Loader();

			await loader.EnsureZoneNpcs(Map.TortageBeachId, Instance, ConanClass.Barbarian);
			var zone = sim.World.ZoneFor(Map.TortageBeachId, Instance);

			var npcs = zone.Entities.Where(e => !e.IsPlayer).ToList();
			Assert.NotEmpty(npcs);
			Assert.Contains(npcs, e => e.SpawnAreaId != null); // the crocodile and ape pools are part of the beach too
			Assert.Equal([], npcs.Where(e => !e.Route.NoRespawn).Select(e => $"{e.Name} 0x{e.Handle:X}"));

			// Kill one member of every pool: nothing is spawned to replace it.
			foreach (var member in npcs.Where(e => e.SpawnAreaId != null).GroupBy(e => e.SpawnAreaId).Select(g => g.First()))
				member.Vitals!.Health = 0;
			Assert.Empty(ambient.Replenish(zone));
		}

		[Fact]
		public async Task CityOfTortage_KeepsTheOrdinaryRespawn()
		{
			var (loader, _, sim) = Loader();

			await loader.EnsureZoneNpcs(CityOfTortageId, Instance, ConanClass.Barbarian);
			var zone = sim.World.ZoneFor(CityOfTortageId, Instance);

			Assert.Contains(zone.Entities, e => !e.IsPlayer && e.SpawnAreaId == null && !e.Route.NoRespawn);
		}

		private static (ZonePopulationLoader Loader, AmbientPoolService Ambient, WorldSimulation Sim) Loader()
		{
			var repo = new DatabaseRepository(new TestDb.ContextFactory(TestDb.ReadOnly(TestDb.GameDatabase)));
			var sim = TestWorld.Build(repo).Sim;
			var combos = new ComboService(repo, NullLogger.Instance);
			var ambient = new AmbientPoolService(sim, repo, new RuntimeHandleAllocator(), combos, NullLogger.Instance);
			return (new ZonePopulationLoader(sim, repo, repo, combos, ambient, NullLogger.Instance), ambient, sim);
		}
	}
}
