using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Importer.Captures;
using Faolan.Importer.Cli;
using Microsoft.EntityFrameworkCore;
using Faolan.Tests.Support;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     An import run keeps what is already in the database: a module may add rows and fill empty fields, but a value
	///     it changes and a row it deletes are put back, unless the run is given <c>--allow-overwrite</c>.
	/// </summary>
	public class KeepExistingGuardTests
	{
		[Fact]
		public async Task ARun_KeepsExistingValuesAndRows_AndTakesNewRowsAndFills()
		{
			await WithDatabase(async db =>
			{
				await Seed(db);

				await ImportRunner.RunAsync(Context(db, false), [new ClobberingModule()]);

				var maps = await Maps(db);
				Assert.Equal(("Kept", 10), maps[1]);   // changed name and blanked number put back
				Assert.Equal(("Filled", 25), maps[2]); // an empty number may be filled
				Assert.Equal(("Deleted", 5), maps[3]); // a deleted row comes back
				Assert.Equal(("New", 1), maps[4]);     // a new row stays
			});
		}

		[Fact]
		public async Task ARun_WithAllowOverwrite_KeepsTheModulesChanges()
		{
			await WithDatabase(async db =>
			{
				await Seed(db);

				await ImportRunner.RunAsync(Context(db, true), [new ClobberingModule()]);

				var maps = await Maps(db);
				Assert.Equal(("Clobbered", 0), maps[1]);
				Assert.False(maps.ContainsKey(3));
				Assert.Equal(("New", 1), maps[4]);
			});
		}

		[Fact]
		public async Task ARun_PutsBackATrueFlagAModuleCleared_AndReportsFillsAndPutBacks()
		{
			await WithDatabase(async db =>
			{
				await Seed(db);
				var log = new StringWriter();

				await ImportRunner.RunAsync(Context(db, false, log), [new ClobberingModule()]);

				Assert.True((await db.Maps.AsNoTracking().SingleAsync(m => m.Id == 1, TestContext.Current.CancellationToken)).ClassSpecific);
				Assert.True((await db.Maps.AsNoTracking().SingleAsync(m => m.Id == 2, TestContext.Current.CancellationToken)).ClassSpecific);
				var text = log.ToString();
				Assert.Contains("Maps", text);
				Assert.Matches(@"Filled empty fields[\s\S]*Maps\s+2 value\(s\) \((?=.*PopulationCap)(?=.*ClassSpecific).*\)", text);
				Assert.Matches(@"Maps\s+1 row\(s\) the modules deleted, put back", text);
				Assert.Matches(@"Maps\s+3 value\(s\) the modules changed, put back \((?=.*Name)(?=.*PopulationCap)(?=.*ClassSpecific).*\)", text);
			});
		}

		[Fact]
		public async Task TheGuard_CoversGameContent_NotPlayerOrDeploymentState()
		{
			await WithDatabase(async db =>
			{
				await using var tx = await db.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
				var guard = await KeepExistingGuard.CaptureAsync(db);

				Assert.Contains("Maps", guard.Tables);
				Assert.Contains("NpcSpawns", guard.Tables);
				Assert.Contains("QuestTextRefs", guard.Tables);
				// A capture states a bank or a bag whole and the module replaces it under new store-generated ids.
				Assert.DoesNotContain("ItemInstances", guard.Tables);
				Assert.DoesNotContain("ItemInstanceSockets", guard.Tables);
				Assert.DoesNotContain("Characters", guard.Tables);
				Assert.DoesNotContain("Accounts", guard.Tables);
				Assert.DoesNotContain("Realms", guard.Tables);
				await guard.RestoreAsync(TextWriter.Null);
			});
		}

		[Theory]
		[InlineData(null, false, false)]
		[InlineData("upsert", false, false)]
		[InlineData("insert", false, false)]
		[InlineData("overwrite", false, true)]
		[InlineData("npcs=overwrite,items=insert", false, true)]
		[InlineData("overwrite", true, false)]
		[InlineData("npcs=overwrite", true, false)]
		public void OverwriteMode_IsRefused_WithoutAllowOverwrite(string? mode, bool allowOverwrite, bool refused)
		{
			Assert.Equal(refused, ImportCli.RefusesOverwrite(mode, allowOverwrite));
		}

		[Fact]
		public async Task ColumnRules_TakeTheirImportersOwnEmptyAndOrder()
		{
			await WithDatabase(async db =>
			{
				db.Abilities.Add(new Ability { Id = 7, Name = "Test ability" });
				db.ClassAbilities.AddRange(
					new ClassAbility { AbilityId = 7, Class = ConanClass.Barbarian, Level = 10 },
					new ClassAbility { AbilityId = 7, Class = ConanClass.Guardian, Level = 10 });
				db.Spells.AddRange(
					new Spell { Id = 1, Name = "No duration in the RDB", DurationMs = 10 },
					new Spell { Id = 2, Name = "A stated duration", DurationMs = 5000 });
				db.Maps.Add(new Map { Id = 1, Name = "Map", PlayfieldFieldC = 7 });
				await db.SaveChangesAsync(TestContext.Current.CancellationToken);
				db.ChangeTracker.Clear();

				await ImportRunner.RunAsync(Context(db, false), [new LambdaModule(async ctx =>
				{
					var abilities = await ctx.Db.ClassAbilities.ToListAsync();
					abilities.Single(a => a.Class == ConanClass.Barbarian).Level = 4;  // a lower minimum
					abilities.Single(a => a.Class == ConanClass.Guardian).Level = 12;  // never raised
					var spells = await ctx.Db.Spells.ToDictionaryAsync(x => x.Id);
					spells[1].DurationMs = 3000; // fills the RDB's empty 10 ms
					spells[2].DurationMs = 7000; // a stated duration is kept
					(await ctx.Db.Maps.SingleAsync()).PlayfieldFieldC = 0; // the per-map word the capture states
					await ctx.Db.SaveChangesAsync();
				})]);

				db.ChangeTracker.Clear();
				var levels = await db.ClassAbilities.AsNoTracking().ToDictionaryAsync(a => a.Class, a => a.Level, TestContext.Current.CancellationToken);
				Assert.Equal(4, levels[ConanClass.Barbarian]);
				Assert.Equal(10, levels[ConanClass.Guardian]);
				var durations = await db.Spells.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.DurationMs, TestContext.Current.CancellationToken);
				Assert.Equal(3000u, durations[1]);
				Assert.Equal(5000u, durations[2]);
				Assert.Equal(0u, (await db.Maps.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).PlayfieldFieldC);
			});
		}

		[Fact]
		public async Task AGroupKey_KeepsTheStoredKey_AndTheGroupsNewMembersJoinIt()
		{
			await WithDatabase(async db =>
			{
				const uint mapId = 1;
				db.Maps.Add(new Map { Id = mapId, Name = "Map" });
				db.NpcTemplates.Add(new NpcTemplate { TemplateId = 9, Name = "Guard" });
				uint[] stored = [100, 100, 0, 700, 800, 0];
				for (var i = 0; i < stored.Length; i++)
				{
					db.NpcSpawns.Add(new NpcSpawn
					{
						Id = NpcSpawn.ComputeId(mapId, i, 0, 0, null), MapId = mapId, NpcTemplateId = 9, PositionX = i,
						PlacementId = stored[i] == 0 ? null : stored[i]
					});
				}

				await db.SaveChangesAsync(TestContext.Current.CancellationToken);
				db.ChangeTracker.Clear();

				// Spawns 1-3: a stored pool of two that a third joined, re-keyed as 200. Spawns 4-6: two stored pools
				// and a newcomer the module merged as 900, which the guard cannot pick one key for.
				uint[] rekeyed = [200, 200, 200, 900, 900, 900];
				await ImportRunner.RunAsync(Context(db, false), [new LambdaModule(async ctx =>
				{
					foreach (var spawn in await ctx.Db.NpcSpawns.ToListAsync())
						spawn.PlacementId = rekeyed[(int)spawn.PositionX];
					await ctx.Db.SaveChangesAsync();
				})]);

				db.ChangeTracker.Clear();
				var keys = await db.NpcSpawns.AsNoTracking().OrderBy(n => n.PositionX).Select(n => n.PlacementId).ToListAsync(TestContext.Current.CancellationToken);
				Assert.Equal([100u, 100u, 100u, 700u, 800u, 900u], keys.Select(k => k!.Value));
			});
		}

		[Fact]
		public async Task TheConversationsFold_DropsAMaplessRootForItsMappedTwin_AndADeletedRootWithNoTwinComesBack()
		{
			await WithDatabase(async db =>
			{
				var (greeting, other) = await SeedConversation(db);
				db.ConversationEntries.AddRange(
					Root(greeting, null),     // the map-less copy of ...
					Root(greeting, MapOne),   // ... the greeting stored on the NPC's map
					Root(other, null, ConversationTrigger.Approach));
				await db.SaveChangesAsync(TestContext.Current.CancellationToken);
				db.ChangeTracker.Clear();
				var log = new StringWriter();

				await ImportRunner.RunAsync(Context(db, false, log), [new LambdaModule(async ctx =>
				{
					var (_, duplicates, _) = await ConversationImportOps.PlaceMaplessRoots(ctx.Db);
					Assert.Equal(1, duplicates);
					// A deletion no fold made: the root has no twin on a map, so the guard puts it back.
					ctx.Db.ConversationEntries.Remove(await ctx.Db.ConversationEntries.SingleAsync(e => e.NodeId == other));
					await ctx.Db.SaveChangesAsync();
				})]);

				var roots = await Roots(db);
				Assert.Equal([(greeting, ConversationTrigger.Talk, MapOne, null), (other, ConversationTrigger.Approach, null, null)], roots);
				Assert.Matches(@"ConversationEntries: 1 row\(s\) moved to the key their MapId gave them", log.ToString());
				Assert.Matches(@"ConversationEntries\s+1 row\(s\) the modules deleted, put back", log.ToString());
			});
		}

		[Fact]
		public async Task AMaplessRoot_ComesBack_WhenTheMappedRowDiffersInGateOrScreen()
		{
			await WithDatabase(async db =>
			{
				var (greeting, other) = await SeedConversation(db);
				db.ConversationEntries.AddRange(
					Root(greeting, null),
					Root(greeting, null, repeat: true),
					Root(greeting, null, ConversationTrigger.Approach));
				await db.SaveChangesAsync(TestContext.Current.CancellationToken);
				db.ChangeTracker.Clear();

				await ImportRunner.RunAsync(Context(db, false), [new LambdaModule(async ctx =>
				{
					ctx.Db.ConversationEntries.RemoveRange(await ctx.Db.ConversationEntries.ToListAsync());
					ctx.Db.ConversationEntries.AddRange(
						Root(greeting, MapOne),                                    // the first root, moved: not put back
						Root(greeting, MapOne, repeat: false),                     // another gate than the repeat greeting's
						Root(other, MapOne, ConversationTrigger.Approach));        // another screen than the approach root's
					await ctx.Db.SaveChangesAsync();
				})]);

				var roots = await Roots(db);
				Assert.Equal(
				[
					(greeting, ConversationTrigger.Talk, MapOne, null),
					(greeting, ConversationTrigger.Talk, MapOne, false),
					(greeting, ConversationTrigger.Talk, null, true),
					(greeting, ConversationTrigger.Approach, null, null),
					(other, ConversationTrigger.Approach, MapOne, null)
				], roots);
			});
		}

		[Fact]
		public async Task ColumnRules_NameGuardedColumnsThatExist()
		{
			await WithDatabase(async db =>
			{
				await using var tx = await db.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
				var guard = await KeepExistingGuard.CaptureAsync(db);
				foreach (var (table, column) in KeepExistingGuard.Rules.Keys)
				{
					Assert.Contains(table, guard.Tables);
					Assert.Contains(db.Model.GetEntityTypes().Where(e => e.GetTableName() == table).SelectMany(e => e.GetProperties()),
						p => p.GetColumnName() == column);
				}

				foreach (var (table, rule) in KeepExistingGuard.RowRules)
				{
					Assert.Contains(table, guard.Tables);
					var columns = db.Model.GetEntityTypes().Where(e => e.GetTableName() == table).SelectMany(e => e.GetProperties()).Select(p => p.GetColumnName()).ToList();
					Assert.All(rule.Same.Append(rule.Column), c => Assert.Contains(c, columns));
				}

				await guard.RestoreAsync(TextWriter.Null);
			});
		}

		[Theory]
		[InlineData(false, new[] { WriteMode.Overwrite, WriteMode.Insert }, WriteMode.Insert)]
		[InlineData(true, new[] { WriteMode.Overwrite, WriteMode.Insert }, WriteMode.Overwrite)]
		[InlineData(false, new[] { WriteMode.Overwrite }, WriteMode.Overwrite)]
		[InlineData(false, new[] { WriteMode.Upsert, WriteMode.Insert }, WriteMode.Upsert)]
		public void AModuleWithoutUpsert_FallsBackToItsAppend_UnderTheGuard(bool allowOverwrite, WriteMode[] supported, WriteMode expected)
		{
			Assert.Equal(expected, ImportRunner.FallbackMode(supported.ToHashSet(), allowOverwrite));
		}

		private sealed class LambdaModule(Func<ImportContext, Task> body) : IImportModule
		{
			public IReadOnlyList<string> DependsOn => [];
			public IReadOnlySet<WriteMode> SupportedModes => new HashSet<WriteMode> { WriteMode.Upsert };
			public ImportSource Source => ImportSource.Db;
			public string Description => "test";
			public string Name => "lambda";

			public async Task<ImportResult> RunAsync(ImportContext ctx)
			{
				await body(ctx);
				return new ImportResult("done");
			}
		}

		private const uint MapOne = 1;
		private const uint Npc = 9;

		/// <summary>An NPC on one map with two screens: the greeting a root opens, and another.</summary>
		private static async Task<(uint Greeting, uint Other)> SeedConversation(DatabaseContext db)
		{
			db.Maps.Add(new Map { Id = MapOne, Name = "Map" });
			db.NpcTemplates.Add(new NpcTemplate { TemplateId = Npc, Name = "Guard" });
			db.NpcSpawns.Add(new NpcSpawn { Id = NpcSpawn.ComputeId(MapOne, 0, 0, 0, null), MapId = MapOne, NpcTemplateId = Npc });
			var greeting = new ConversationNode { NpcName = "Guard", NpcTemplateId = Npc, ContentKey = "greeting" };
			var other = new ConversationNode { NpcName = "Guard", NpcTemplateId = Npc, ContentKey = "other" };
			greeting.Id = greeting.ComputeId();
			other.Id = other.ComputeId();
			db.ConversationNodes.AddRange(greeting, other);
			await db.SaveChangesAsync(TestContext.Current.CancellationToken);
			return (greeting.Id, other.Id);
		}

		private static ConversationEntry Root(uint node, uint? map, ConversationTrigger trigger = ConversationTrigger.Talk, bool? repeat = null)
		{
			var root = new ConversationEntry { NpcName = "Guard", NpcTemplateId = Npc, Trigger = trigger, RepeatGreeting = repeat, MapId = map, NodeId = node };
			root.Id = root.ComputeId();
			return root;
		}

		private static async Task<HashSet<(uint Node, ConversationTrigger Trigger, uint? Map, bool? Repeat)>> Roots(DatabaseContext db)
		{
			db.ChangeTracker.Clear();
			var roots = await db.ConversationEntries.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken);
			Assert.All(roots, r => Assert.Equal(r.ComputeId(), r.Id));
			return roots.Select(r => (r.NodeId, r.Trigger, r.MapId, r.RepeatGreeting)).ToHashSet();
		}

		private static async Task Seed(DatabaseContext db)
		{
			db.Maps.AddRange(
				new Map { Id = 1, Name = "Kept", PopulationCap = 10, ClassSpecific = true },
				new Map { Id = 2, Name = "Filled", PopulationCap = 0, ClassSpecific = false },
				new Map { Id = 3, Name = "Deleted", PopulationCap = 5 });
			await db.SaveChangesAsync(TestContext.Current.CancellationToken);
			db.ChangeTracker.Clear();
		}

		private static async Task<Dictionary<uint, (string, int)>> Maps(DatabaseContext db)
		{
			db.ChangeTracker.Clear();
			return (await db.Maps.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken))
				.ToDictionary(m => m.Id, m => (m.Name, m.PopulationCap));
		}

		/// <summary>A module that does everything an import may do to existing rows: change, blank, fill, delete, add.</summary>
		private sealed class ClobberingModule : IImportModule
		{
			public IReadOnlyList<string> DependsOn => [];
			public IReadOnlySet<WriteMode> SupportedModes => new HashSet<WriteMode> { WriteMode.Upsert };
			public ImportSource Source => ImportSource.Db;
			public string Description => "test";
			public string Name => "clobber";

			public async Task<ImportResult> RunAsync(ImportContext ctx)
			{
				var maps = await ctx.Db.Maps.ToDictionaryAsync(m => m.Id);
				maps[1].Name = "Clobbered";
				maps[1].PopulationCap = 0;
				maps[1].ClassSpecific = false;
				maps[2].PopulationCap = 25;
				maps[2].ClassSpecific = true;
				ctx.Db.Maps.Remove(maps[3]);
				ctx.Db.Maps.Add(new Map { Id = 4, Name = "New", PopulationCap = 1 });
				await ctx.Db.SaveChangesAsync();
				return new ImportResult("done");
			}
		}

		private static ImportContext Context(DatabaseContext db, bool allowOverwrite, TextWriter? log = null) => new ImportContext
		{
			Db = db,
			CreateCaptures = [],
			Captures = [],
			RawPackets = [],
			CapturesDir = "",
			RdbProxyBase = null,
			AllowOverwrite = allowOverwrite,
			Out = log ?? TextWriter.Null
		};

		private static async Task WithDatabase(Func<DatabaseContext, Task> body)
		{
			var dbPath = Path.Combine(Path.GetTempPath(), $"faolan-keepguard-{Guid.NewGuid():N}.db");
			try
			{
				await using var db = new DatabaseContext(TestDb.Options(dbPath));
				await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
				await body(db);
			}
			finally
			{
				TestDb.Delete(dbPath);
			}
		}
	}
}
