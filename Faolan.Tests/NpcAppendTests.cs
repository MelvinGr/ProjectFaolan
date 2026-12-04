using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Tables;
using Faolan.Importer.Captures;
using Faolan.Importer.Extractors;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Faolan.Tests
{
	// The NPC append against a real database: what a capture adds to a world whose corpus is gone, and what it must
	// leave alone. A spawn is keyed on its exact position, so the rule that matters is the one that tells "the same NPC
	// seen again somewhere else" from "an NPC the world does not place yet".
	public class NpcAppendTests
	{
		private const uint MapId = 4020;
		private const uint Pirate = 9001;
		private const uint Snake = 9002;
		private const uint NewType = 9003;

		// Seen again within the radius is the stored NPC; seen far from any of its type is another one; a type the map
		// has never placed is new wherever it stands.
		[Fact]
		public async Task AnAppendAddsOnlyWhatNoStoredNpcOfTheTypeCovers()
		{
			await WithDatabase(async db =>
			{
				var report = await NpcImportOps.AppendNpcSpawns(db,
				[
					Spawn(Pirate, 110, 100), // 10u from the stored pirate: the same one
					Spawn(Pirate, 300, 300), // far from it: another pirate
					Spawn(NewType, 50, 50, "Quesado") // a type the database has never seen
				], [], [Spawn(Pirate, 110, 100), Spawn(Pirate, 300, 300), Spawn(NewType, 50, 50, "Quesado")]);

				var spawns = await db.NpcSpawns.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken);
				Assert.Equal(3, spawns.Count);
				Assert.Contains(spawns, s => s.NpcTemplateId == Pirate && s.PositionX == 300);
				Assert.Contains(spawns, s => s.NpcTemplateId == NewType);
				Assert.DoesNotContain(spawns, s => s.PositionX == 110);
				Assert.Equal("Quesado", (await db.NpcTemplates.SingleAsync(t => t.TemplateId == NewType, TestContext.Current.CancellationToken)).Name);
				Assert.Contains(report, l => l.Contains("2 spawn(s) added"));
			});
		}

		// An append never edits: the stored spawn keeps its level and the stored type its name, whatever this capture saw.
		[Fact]
		public async Task AnAppendNeverChangesAStoredRow()
		{
			await WithDatabase(async db =>
			{
				await NpcImportOps.AppendNpcSpawns(db, [Spawn(Pirate, 100, 100, level: 9)], [], [Spawn(Pirate, 100, 100, "Renamed Pirate", level: 9)]);

				var stored = await db.NpcSpawns.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
				Assert.Equal(5u, stored.Level);
				Assert.Equal("Brutal Pirate", (await db.NpcTemplates.SingleAsync(t => t.TemplateId == Pirate, TestContext.Current.CancellationToken)).Name);
			});
		}

		// A patroller is caught wherever it is on its beat, so a sighting near any waypoint of a stored route of its
		// type is that patroller, however far it is from the spawn point.
		[Fact]
		public async Task ASightingOnAStoredRouteIsThePatroller()
		{
			await WithDatabase(async db =>
			{
				var stored = await db.NpcSpawns.SingleAsync(TestContext.Current.CancellationToken);
				stored.PatrolNodes.Add(new PatrolNode { OrdinalPath = "" });
				await db.SaveChangesAsync(TestContext.Current.CancellationToken);
				db.PatrolNodeWaypoints.Add(new PatrolNodeWaypoint { NpcSpawnId = stored.Id, OrdinalPath = "", Ordinal = 0, PositionX = 500, PositionZ = 500 });
				await db.SaveChangesAsync(TestContext.Current.CancellationToken);

				await NpcImportOps.AppendNpcSpawns(db, [Spawn(Pirate, 505, 500)], [], [Spawn(Pirate, 505, 500)]);

				Assert.Equal(1, await db.NpcSpawns.CountAsync(TestContext.Current.CancellationToken));
			});
		}

		// The server fills an ambient spawn area itself, so a creature of the area's type standing in it is one of the
		// area's own; placing it as well would stand it on top of the pool.
		[Fact]
		public async Task ACreatureInsideASpawnAreaOfItsTypeIsLeftToTheArea()
		{
			await WithDatabase(async db =>
			{
				db.NpcSpawnAreas.Add(new NpcSpawnArea
				{
					MapId = MapId, NpcTemplateId = Snake, MaxCount = 5, Category = "", GroupKey = "", GroupName = "",
					BoundsMinX = 800, BoundsMaxX = 820, BoundsMinZ = 800, BoundsMaxZ = 820
				});
				await db.SaveChangesAsync(TestContext.Current.CancellationToken);

				await NpcImportOps.AppendNpcSpawns(db, [Spawn(Snake, 810, 810), Spawn(Snake, 1000, 1000)], [], [Spawn(Snake, 810, 810), Spawn(Snake, 1000, 1000)]);

				var snakes = await db.NpcSpawns.Where(s => s.NpcTemplateId == Snake).ToListAsync(TestContext.Current.CancellationToken);
				Assert.Equal(1000f, Assert.Single(snakes).PositionX);
			});
		}

		// The spawn id is the placement itself, so another type on the exact spot of a stored NPC cannot be a row.
		[Fact]
		public async Task ASpotAnotherTypeHoldsIsNotTakenOver()
		{
			await WithDatabase(async db =>
			{
				var report = await NpcImportOps.AppendNpcSpawns(db, [Spawn(Snake, 100, 100)], [], [Spawn(Snake, 100, 100)]);

				Assert.Equal(1, await db.NpcSpawns.CountAsync(TestContext.Current.CancellationToken));
				Assert.Contains(report, l => l.Contains("1 on a spot another type holds"));
			});
		}

		[Fact]
		public async Task AnAppendAddsOnlyNewSpellPairs()
		{
			await WithDatabase(async db =>
			{
				db.NpcSpells.Add(new NpcSpell { NpcTemplateId = Pirate, SpellId = 77, CastingLevel = 3 });
				await db.SaveChangesAsync(TestContext.Current.CancellationToken);

				var added = await NpcImportOps.AppendNpcSpells(db, [new NpcSpellEntry("Brutal Pirate", 77, []), new NpcSpellEntry("Brutal Pirate", 78, [])]);

				Assert.Equal(1, added);
				Assert.Equal(3, (await db.NpcSpells.SingleAsync(s => s.SpellId == 77, TestContext.Current.CancellationToken)).CastingLevel);
			});
		}

		private static NpcSpawnEntry Spawn(uint template, float x, float z, string name = "", uint level = 5)
		{
			return new NpcSpawnEntry(MapId, name, 0, x, 0, z, [])
			{
				TemplateId = template,
				Level = level
			};
		}

		// One stored Brutal Pirate standing at (100, 100), and a Spotted Snake type with no placement on the map.
		private static async Task WithDatabase(Func<DatabaseContext, Task> body)
		{
			var path = Path.Combine(Path.GetTempPath(), $"faolan-npcappend-{Guid.NewGuid():N}.db");
			try
			{
				await using var db = new DatabaseContext(TestDb.Options(path));
				await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);

				db.Maps.Add(new Map { Id = MapId, Name = "City of Tortage" });
				db.NpcTemplates.Add(new NpcTemplate { TemplateId = Pirate, Name = "Brutal Pirate" });
				db.NpcTemplates.Add(new NpcTemplate { TemplateId = Snake, Name = "Spotted Snake" });
				db.NpcSpawns.Add(new NpcSpawn
				{
					Id = NpcSpawn.ComputeId(MapId, 100, 0, 100, null),
					MapId = MapId, NpcTemplateId = Pirate, PositionX = 100, PositionZ = 100, Level = 5
				});
				await db.SaveChangesAsync(TestContext.Current.CancellationToken);
				db.ChangeTracker.Clear();
				await body(db);
			}
			finally
			{
				TestDb.Delete(path);
			}
		}
	}
}
