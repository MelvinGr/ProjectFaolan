using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Enums;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Network.Codecs.Quest;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Network.Constants;
using Faolan.Importer.Captures;
using Faolan.Importer.Rdb;
using Faolan.Importer.Modules;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Faolan.Tests
{
	// The shipped seed actually carries its content.
	//
	// Every other gate asserts that content is correct; this one asserts that it is there - a floor under each table
	// the game is unplayable without, so a destructive migration or a broken import fails loudly instead of shipping
	// an empty world.
	//
	// The floors are deliberately well below the current counts: this is a canary for catastrophic loss, not a
	// ratchet that fights every legitimate data change. Runs against the fixture built from faolan.sql.
	public class SeedContentTests
	{
		// Conarch Armory - the class-specific instance behind Conarch Village's `Armory` door, and the only one any
		// capture has walked into (Hakotep as a Herald of Xotli, NecroL80 as a Necromancer).
		private const uint ConarchArmoryMapId = 5007;

		// The harvester's own leg-join tolerance (PatrolPathExtractor.LegJoinTolerance) - legs that are one beat
		// join within this, a leg that belongs elsewhere misses by far more.
		private const float PatrolLegJoinTolerance = 5f;

		// A reach objective needs somewhere to walk to. The runtime solves one by proximity to the goal's own map
		// marker, so a ReachArea goal with no marker can never be completed - and a quest that cannot be completed is
		// strictly worse than one that is visibly inert, because nothing says so.
		//
		// `MapId`/`MarkerX`/`MarkerY` are nullable, so a rule guarding on `goal.MapId == 0` lets a markerless goal
		// through - a silent break no row count would show.
		[Fact]
		public async Task EveryReachAreaGoal_HasAMarkerToReach()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var goals = await db
				.QuestGoalDefinitions.AsNoTracking()
				.Where(g => g.GoalType == QuestGoalType.ReachArea)
				.Select(g => new { g.QuestDefinitionId, g.GoalId, g.MapId, g.MarkerX, g.MarkerY, g.RegionId })
				.ToListAsync(ct);

			Assert.NotEmpty(goals);

			// A RegionId is the other way to name a place (the client's own bounded-area volume), so either will do.
			var placeless = goals
				.Where(g => g.RegionId == null && (g.MapId is null or 0 || (g.MarkerX == null && g.MarkerY == null)))
				.Select(g => $"quest {g.QuestDefinitionId} goal {g.GoalId}")
				.ToArray();

			Assert.Equal([], placeless);
		}

		// A door's arrival facing is stored whole: the West Gates were seeded with W and Y but X and Z null, and the use
		// handler that read them dropped the player's connection at the gate.
		[Fact]
		public async Task EveryDoorFacing_IsStoredWhole()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var partial = await db.WorldObjects.AsNoTracking()
				.Where(o => o.DestinationRotationW != null
				            && (o.DestinationRotationX == null || o.DestinationRotationY == null || o.DestinationRotationZ == null))
				.Select(o => o.Id)
				.ToListAsync(TestContext.Current.CancellationToken);

			Assert.Empty(partial);
		}

		// The City of Tortage West Gate, day (4020) and night (4022), opens and moves nobody: across the corpus every use
		// of it is answered with object_open. The teleports once harvested for it were other players' - one leaving the
		// Thirsty Dog Inn, one the same player using the inn door next.
		[Fact]
		public async Task TheTortageWestGate_MovesNobody()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var gates = await db.WorldObjects.AsNoTracking()
				.Where(o => o.Name == "West Gate" && (o.MapId == 4020 || o.MapId == 4022))
				.Select(o => new { o.MapId, o.InteractAction, o.DestinationMapId })
				.ToListAsync(TestContext.Current.CancellationToken);

			Assert.Equal(2, gates.Count);
			Assert.All(gates, g => Assert.True(g.InteractAction == InteractAction.None && g.DestinationMapId == null, $"map {g.MapId}: {g.InteractAction} -> {g.DestinationMapId}"));
		}

		// ...and one stored with gaps is a malformed row, named in the error, not a yaw with zeros filled in.
		[Fact]
		public void ADoorFacing_WithMissingComponents_IsAnErrorNamingTheObject()
		{
			var row = new WorldObject { Id = 1789644242, Name = "West Gate", MapId = 4022, DestinationRotationY = 0.766f, DestinationRotationW = 0.643f };

			var e = Assert.Throws<System.IO.InvalidDataException>(() => row.DestinationRotation);
			Assert.Contains("1789644242", e.Message);
			Assert.Contains("West Gate", e.Message);
			Assert.Null(new WorldObject().DestinationRotation);
		}

		[Fact]
		public async Task EveryEssentialTable_CarriesItsContent()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var counts = new (string Table, int Actual, int Floor)[]
			{
				("Items", await db.Items.CountAsync(ct), 1000),
				("Spells", await db.Spells.CountAsync(ct), 100),
				("Maps", await db.Maps.CountAsync(ct), 10),
				("NpcTemplates", await db.NpcTemplates.CountAsync(ct), 100),
				("NpcSpawns", await db.NpcSpawns.CountAsync(ct), 500),
				("NpcSpawnEquipment", await db.NpcSpawnEquipment.CountAsync(ct), 1000),
				("NpcSpawnMorphs", await db.NpcSpawnMorphs.CountAsync(ct), 1000),
				("NpcSpawnAreas", await db.NpcSpawnAreas.CountAsync(ct), 500),
				("WorldObjects", await db.WorldObjects.CountAsync(ct), 500),
				("Shops", await db.Shops.CountAsync(ct), 10),
				("ShopItems", await db.ShopItems.CountAsync(ct), 300),
				("QuestDefinitions", await db.QuestDefinitions.CountAsync(ct), 50),
				("ConversationNodes", await db.ConversationNodes.CountAsync(ct), 100),
				("ConversationEdges", await db.ConversationEdges.CountAsync(ct), 100),
				("ConversationEntries", await db.ConversationEntries.CountAsync(ct), 10),
				("ConversationPackets", await db.ConversationPackets.CountAsync(ct), 300),
				("ConversationScreenParameters", await db.ConversationScreenParameters.CountAsync(ct), 3000),
				("Recipes", await db.Recipes.CountAsync(ct), 100),
				("RecipeItems", await db.RecipeItems.CountAsync(ct), 1000),
				("AppearanceChoices", await db.AppearanceChoices.CountAsync(ct), 300),
				("PatrolNodes (roots)", await db.PatrolNodes.CountAsync(n => n.ParentPath == null, ct), 50),
				("PatrolNodes", await db.PatrolNodes.CountAsync(ct), 300)
			};

			var empty = counts.Where(c => c.Actual < c.Floor).Select(c => $"{c.Table}={c.Actual} (floor {c.Floor})").ToList();
			Assert.True(empty.Count == 0, $"The shipped seed is missing content: {string.Join(", ", empty)}");
		}

		// Every race's Totem of Origins destination actually resolves. RecallToRacialHomeCommand maps the character's
		// Race to a home city map and then takes that map's default respawn point, so a map id that is absent from the
		// seed - or present with no respawn point - means the Totem silently does nothing for everyone of that race.
		// Both failures are content gaps a row count cannot see, and the map ids are hand-authored constants rather
		// than imported rows, which is exactly the kind of thing that rots when the seed is re-harvested.
		// The Trainer of Mages completes, and offers its reward window, on the Cramaleico answer that grants Rescue
		// Arias, as Tina's last answer does for Trainer of Rogues (QuestGoalWiring.SeedMageTrainerChain). Truth Revealed
		// completes on Tina's "[LETTER TO THE KING]" answer that grants The Stygian Refugee, not on her greeting
		// (QuestGoalWiring.SeedTruthRevealedChain).
		[Theory]
		[InlineData(10928u, 10830u)]
		[InlineData(11317u, 11176u)]
		[InlineData(11180u, 12562u)]
		public async Task TrainerQuests_ChainToTheStepTheirTrainerGrants(uint trainerQuest, uint next)
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));

			var linked = await db.QuestDefinitions.Where(q => q.QuestId == trainerQuest).Select(q => q.NextQuestId).SingleAsync(TestContext.Current.CancellationToken);

			Assert.Equal(next, linked);
		}

		// "Save him, and I'll help you. Do we have a deal?" - Cramaleico's "Yes." takes the player to the same screen as
		// the captured "You ask much..." -> "I'll do it.": "The only sensible choice!", which grants Rescue Arias.
		[Fact]
		public async Task CramaleicosYes_GrantsRescueArias()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));

			var yes = await db.ConversationEdges.SingleAsync(e => e.FromNodeId == 0x43DC4C30 && e.OptionId == 12259, TestContext.Current.CancellationToken);

			Assert.Equal(0xA16A3CA6u, yes.ToNodeId);
			Assert.Equal(10830u, yes.GrantQuestId);
		}
		// Turach's brick hand-in line starts client script 18263, which raises ShacklesOff and takes the beach slave's
		// manacles off; nothing else does. The directive is only in the client's LDB text, so it reaches the seed only
		// through `rdb-dialogue-scripts` - a seed regenerated without that module leaves the player shackled.
		[Fact]
		public async Task TurachsHandIn_StartsTheShacklesOffScript()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));

			var handIn = await db.ConversationNodes.SingleAsync(n => n.Id == 0xA56CF4B4, TestContext.Current.CancellationToken);

			Assert.Equal(18263u, handIn.ClientScriptId);
			Assert.False(handIn.ClientScriptOnNpc);
		}

		// The Astromancer's offer names the archetype it is for: "[ACCEPT QUEST ROGUE]" (36490) grants "The Twelve Portents" as
		// the Rogue's 19312 and is served to a Rogue; the other captured screen's 36488 grants 19314.
		[Fact]
		public async Task TheAstromancersOffer_IsTheRoguesOwn_ForARogue()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var offers = await db.ConversationEdges.Where(e => e.FromNodeId == 3168282040 && e.OptionId == 36487).ToListAsync(TestContext.Current.CancellationToken);

			var rogues = Assert.Single(offers, e => e.ConditionArchetype == ConanArchetype.Rogue);
			Assert.Equal(19312u, (await db.ConversationEdges.SingleAsync(e => e.FromNodeId == rogues.ToNodeId && e.OptionId == 36490, TestContext.Current.CancellationToken)).GrantQuestId);
		}

		// Nadini's destiny dialogue words "No, sage..." by race and then sends each class to its own trainer: "I need your
		// help, Nadini." (2968) leads to the "[AQUILONIAN]No, sage..." screen for an Aquilonian only, and only a Mage is
		// walked to the screen answering "[MAGE]Glyphs on old parchment...", the road to the Mage's Awakening I (10928).
		// A captured Stygian Mage gets the Mage answers too, so the class decides whatever the race.
		[Fact]
		public async Task NadinisMageAwakening_IsOnlyDownTheMageBranches_OfEveryRace()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var byRace = await db.ConversationEdges.Where(e => e.FromNodeId == 0xE4C25C84 && e.OptionId == 2968).ToDictionaryAsync(e => e.ToNodeId, e => e.ConditionRace, ct);
			Assert.Equal(3, byRace.Count);
			Assert.Equal(Race.Aquilonian, byRace[0xBF3EB9B6]);
			Assert.Equal(Race.Cimmerian, byRace[0x09BF66ED]);
			Assert.Equal(Race.Stygian, byRace[0x2452F38F]);

			var toMageTrainer = await db.ConversationEdges.Where(e => e.ToNodeId == 0x80EB1DC4).ToListAsync(ct);
			Assert.All(toMageTrainer, e => Assert.Equal(ConanArchetype.Mage, e.ConditionArchetype));
			Assert.Equal([0x09BF66EDu, 0x2452F38Fu, 0x53490B86u, 0xBF3EB9B6u], toMageTrainer.Select(e => e.FromNodeId).Order());
		}

		// Turach answers "Turach, can you break these shackles?" (2142) with the screen offering "[STYGIAN]You mock
		// Stygian iron?" (17310) to a Stygian only: a Herald of Xotli capture is offered it at frame 5936, and Cimmerian
		// and Aquilonian players get the screen without it (0xBB9D3F0A).
		[Fact]
		public async Task TurachsStygianIronAnswer_IsOnlyOfferedToAStygian()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var branches = await db.ConversationEdges.Where(e => e.FromNodeId == 0xF9CFB67E && e.OptionId == 2142).ToListAsync(ct);

			var stygian = Assert.Single(branches, e => e.ToNodeId == 0x48E9CCF4);
			var common = Assert.Single(branches, e => e.ToNodeId == 0xBB9D3F0A);
			Assert.Equal(Race.Stygian, stygian.ConditionRace);
			Assert.Null(common.ConditionRace);
		}

		[Fact]
		public async Task EveryRacialHomeMap_HasADefaultSpawn()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;
			var broken = new List<string>();

			foreach (var (race, mapId) in StartingData.RacialHomeMap)
			{
				if (!await db.Maps.AnyAsync(m => m.Id == mapId, ct))
				{
					broken.Add($"{race} -> map {mapId} is not in the seed");
					continue;
				}

				// Mirrors GetDefaultSpawn: the AlwaysKnown starter, else any point on the map.
				var points = db.RespawnPoints.Where(r => r.MapId == mapId);
				if (!await points.AnyAsync(ct))
					broken.Add($"{race} -> map {mapId} has no respawn point at all");
				else if (!await points.AnyAsync(r => r.AlwaysKnown, ct))
					broken.Add($"{race} -> map {mapId} has no AlwaysKnown point, so arrival depends on row order");
			}

			Assert.True(broken.Count == 0, $"Totem of Origins destinations that do not resolve: {string.Join("; ", broken)}");
		}

		// The outlaw resurrection points survived the harvest. RespawnPoint.Shady comes from a single RDB attribute that
		// 222 of the exported elements omit entirely, so a parser or dialect regression does not fail loudly - it just
		// silently files every criminal point as a normal one, and the whole outlaw revive destination quietly becomes
		// "wherever a law-abiding player would go". A bare RespawnPoints row count cannot see that, which is precisely
		// why this asserts on the flag rather than the table.
		[Fact]
		public async Task OutlawRespawnPoints_AreInTheSeed()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var shady = await db.RespawnPoints.Where(r => r.Shady).ToListAsync(ct);
			Assert.True(shady.Count >= 40, $"The seed carries {shady.Count} outlaw (shady) respawn points; the import yields 49 across the major playfields.");

			// One per playfield, and known without discovery - an outlaw is sent there, they do not go looking for it.
			Assert.All(shady, p => Assert.True(p.AlwaysKnown, $"Outlaw point {p.Id} on map {p.MapId} is not AlwaysKnown."));
			Assert.Equal(shady.Count, shady.Select(p => p.MapId).Distinct().Count());

			// The flag must agree with the designers' labels: no point named for the outlaw system may be filed normal.
			// The naming and the attribute agree exactly in the client's export.
			var misfiled = await db
				.RespawnPoints.Where(r => !r.Shady && (r.Name.Contains("Outlaw") || r.Name.Contains("Shady")))
				.Select(r => $"{r.Id} '{r.Name}'")
				.ToListAsync(ct);
			Assert.True(misfiled.Count == 0, $"Outlaw-named points filed as normal: {string.Join(", ", misfiled)}");
		}

		// The imported bounded-area regions and, more importantly, their links. A MapRegion nothing points at is dead
		// weight: the whole point of the table is that only regions a consumer resolves to are imported, so an unlinked
		// row means the resolution silently stopped working while the row count looked healthy.
		[Fact]
		public async Task MapRegions_AreLinkedToTheirConsumers()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var regions = await db.MapRegions.Include(r => r.Vertices).ToListAsync(ct);
			Assert.NotEmpty(regions);

			// Every region is a testable prism: a real ring and a real height range. A degenerate one can never
			// contain anybody, so it would disable the consumer it was imported for without failing anything.
			Assert.All(regions, r =>
			{
				Assert.True(r.Vertices.Count >= 3, $"region {r.Name} on map {r.MapId} has {r.Vertices.Count} vertices");
				Assert.True(r.MaxY > r.MinY, $"region {r.Name} on map {r.MapId} has an empty height range");
				Assert.Equal(Enumerable.Range(0, r.Vertices.Count), r.Vertices.OrderBy(v => v.Sequence).Select(v => v.Sequence));
			});

			var discovery = await db.RespawnPoints.CountAsync(p => p.DiscoveryRegionId != null, ct);
			var goals = await db.QuestGoalDefinitions.CountAsync(g => g.RegionId != null, ct);
			var banners = await db.MapRegions.CountAsync(r => r.AreaNameId != null, ct);
			var hazards = await db.MapHazards.CountAsync(ct);
			var noMount = await db.MapRegions.CountAsync(r => r.NoMount, ct);
			Assert.True(discovery >= 68, $"{discovery} respawn points carry a discovery volume; the import resolves 68.");
			Assert.True(goals >= 3, $"{goals} quest goals carry a region; the import resolves 3.");
			Assert.True(banners >= 140, $"{banners} volumes carry an area banner; the import resolves 140+.");
			Assert.True(hazards >= 100, $"{hazards} hazard volumes carry behaviour; the lava import resolves 100+.");
			Assert.True(noMount == 14, $"{noMount} volumes forbid riding; the client ships 14.");

			var linked = (await db.RespawnPoints.Where(p => p.DiscoveryRegionId != null).Select(p => p.DiscoveryRegionId!.Value).ToListAsync(ct))
				.Concat(await db.QuestGoalDefinitions.Where(g => g.RegionId != null).Select(g => g.RegionId!.Value).ToListAsync(ct))
				.Concat(await db.MapRegions.Where(r => r.AreaNameId != null).Select(r => r.Id).ToListAsync(ct))
				.Concat(await db.MapHazards.Select(h => h.RegionId).ToListAsync(ct))
				// A no-mount volume is consumed by its own flag - there is no other table to point from, because the
				// behaviour has no parameters to put in one.
				.Concat(await db.MapRegions.Where(r => r.NoMount).Select(r => r.Id).ToListAsync(ct))
				.ToHashSet();
			var orphans = regions.Where(r => !linked.Contains(r.Id)).Select(r => $"{r.MapId}/{r.Name}").ToList();
			Assert.True(orphans.Count == 0, $"MapRegions nothing links to: {string.Join(", ", orphans)}");
		}

		// A discovery volume is tighter than the 30-unit radius it replaces, asserted on the shipped data rather than in
		// prose. If a future harvest widened them, the "our radius is too generous" premise the column exists for would
		// be false and nobody would notice.
		[Fact]
		public async Task DiscoveryVolumes_AreTighterThanTheFallbackRadius()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var volumes = await db
				.RespawnPoints.Where(p => p.DiscoveryRegionId != null)
				.Select(p => p.DiscoveryRegion!)
				.Distinct()
				.ToListAsync(ct);

			Assert.NotEmpty(volumes);
			Assert.All(volumes, r =>
			{
				// The fallback is a 30-unit radius: a 60 x 60 footprint, unbounded vertically.
				Assert.True(r.MaxX - r.MinX < 60f && r.MaxZ - r.MinZ < 60f,
					$"{r.Name} is {r.MaxX - r.MinX:F0} x {r.MaxZ - r.MinZ:F0}, no tighter than the 60 x 60 radius box it replaces");
				Assert.True(r.MaxY - r.MinY < 60f, $"{r.Name} is {r.MaxY - r.MinY:F0} units tall - the volumes are ~10");
			});
		}

		// No gather objective is left at the fresh-harvest default. A goal whose trailing reference is an item (LDB
		// category 50200) and whose kind tag says it acquires one is a collect objective; un-typed, it is a quest that
		// can never complete. `TypeItemGoalsFromTrailingCategory` types them, and this stops a re-harvest reintroducing
		// the inert form: the row count never moves, only the GoalType does. The un-typed default is `None`, which is
		// what this half of the gate reads.
		//
		// The verbs where obtaining the item is not doing the objective are excluded on purpose and must stay excluded -
		// `Deliver` hands it over, `Craft` makes it, `Use` uses it on something, `DestroyObject` destroys a thing that
		// never enters the bag, and `Investigate` is a place you go and look at. Typing any of them collect completes the
		// quest the moment the item reaches the backpack, skipping the objective: a silent chain bug, where inert is at
		// least visibly stuck. Both halves of this gate carry the same list, so a future "tidy up the last inert goals"
		// pass has to answer the verb rather than just widening the rule - and so that this gate cannot end up asserting
		// the very mistyping the importer's rule removes.
		// the gate asserting the very mistyping the same commit had just removed.
		private static readonly uint[] NotSatisfiedByArrival =
		[
			(uint)QuestGoalKind.Deliver, (uint)QuestGoalKind.Craft, (uint)QuestGoalKind.Use, (uint)QuestGoalKind.DestroyObject, (uint)QuestGoalKind.Investigate
		];

		[Fact]
		public async Task ItemGoals_AreTypedByTheirKindTag()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var inert = await db
				.QuestGoalDefinitions.Where(g => g.TrailingCategory == 50200 && g.TrailingRefId > 0
				                                 && g.GoalType == QuestGoalType.None
				                                 && !NotSatisfiedByArrival.Contains(g.Separator ?? 0))
				.Select(g => $"goal {g.GoalId} (quest {g.QuestDefinitionId}, kind {g.Separator})")
				.ToListAsync(ct);

			Assert.True(inert.Count == 0, $"acquire-kind item goals still un-typed: {string.Join(", ", inert)}");

			// ...and the typing actually happened rather than the category vanishing from the harvest.
			var collect = await db.QuestGoalDefinitions.CountAsync(g => g.TrailingCategory == 50200 && g.GoalType == QuestGoalType.CollectItem, ct);
			Assert.True(collect >= 42, $"only {collect} item goals are CollectItem; the harvest carries 42.");

			// ...and none of the five is quietly collect-typed.
			var mistyped = await db
				.QuestGoalDefinitions.Where(g => NotSatisfiedByArrival.Contains(g.Separator ?? 0) && g.GoalType == QuestGoalType.CollectItem)
				.Select(g => $"goal {g.GoalId} (kind {g.Separator})")
				.ToListAsync(ct);

			Assert.True(mistyped.Count == 0, $"goals whose verb is not satisfied by the item arriving are typed CollectItem: {string.Join(", ", mistyped)}");
		}

		// A goal is typed `Kill` because the client called it a kill, and for no other reason.
		//
		// `QuestGoalType.Kill` must never be enum value 0, which is also the un-typed default: 7,148 catalog goals carry
		// no verb and no target, and as kill goals every one of them makes `QuestProgress.MatchingKillGoal` false-fire.
		// Making Kill the default, or adding a rule that types a goal Kill for any reason but its verb, puts that whole
		// class of false-fire back silently, so it is worth a gate rather than a comment.
		//
		// The escape hatch is deliberate and narrow: a goal with a `TargetName` was configured by hand (a Seed* or the
		// Quest editor), and a human naming the NPC to kill is evidence in its own right - it is how the beach and
		// Casilda chains are wired. A goal with neither the verb nor a hand-set target has no evidence at all.
		[Fact]
		public async Task KillGoals_AreTypedFromTheClientsOwnVerb()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var kills = await db
				.QuestGoalDefinitions.Where(g => g.GoalType == QuestGoalType.Kill)
				.Select(g => new { g.GoalId, g.QuestDefinitionId, g.Separator, g.TargetName, g.TargetTemplateId, g.Name })
				.ToListAsync(ct);

			// The evidence is the client's own kill verb - as the wire's kind tag, or as the objective sentence
			// (TypeKillGoalsFromCatalogName). A hand-seeded target is the third and last way.
			var unevidenced = kills
				.Where(g => g.Separator != (uint)QuestGoalKind.Kill
				            && !QuestObjectiveText.KillObjective.IsMatch(g.Name ?? "")
				            && g.TargetName == null)
				.Select(g => $"goal {g.GoalId} (quest {g.QuestDefinitionId}, kind {g.Separator})")
				.ToList();

			Assert.True(unevidenced.Count == 0,
				$"goals typed Kill with neither the client's kill verb nor a hand-set target: {string.Join(", ", unevidenced)}");

			// The safety property of the sentence rule: a catalog-only kill goal's target must resolve to exactly one
			// creature we hold. A name we do not hold would be stored and never match anything - inert dressed up as
			// wired - and a name several templates share does not say which creature the quest meant (three distinct
			// "Scavenger Lackey" templates is the known case).
			//
			// ...unless the goal already carries a `TargetTemplateId`, which is the id half of that pair and says outright
			// which creature the quest meant - the name is only its fallback. A resolved goal is not ambiguous however many
			// templates share its name, so requiring name-uniqueness of it tests the wrong thing.
			var names = await db.NpcTemplates.Where(t => t.Name != null).Select(t => t.Name!).ToListAsync(ct);
			var owners = names.GroupBy(n => n, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

			var unresolvable = kills
				.Where(g => g.Separator == null && g.TargetName != null && g.TargetTemplateId == null)
				.Where(g => !owners.TryGetValue(g.TargetName!, out var n) || n != 1)
				.Select(g => $"goal {g.GoalId} targets '{g.TargetName}'")
				.ToList();

			Assert.True(unresolvable.Count == 0,
				$"catalog-only kill goals whose target is not exactly one creature we hold: {string.Join(", ", unresolvable)}");

			Assert.True(kills.Count(g => g.Separator == null) >= 45,
				$"only {kills.Count(g => g.Separator == null)} catalog-only kill goals are typed; the sentence rule types 45.");

			// ...and the typing ran, rather than the verb vanishing from the harvest. All 30 kill-verb goals are typed:
			// the 24 naming an NPC template (51000) and those naming a creature category (51100), which
			// KillCategoryMembers resolves to NPC types.
			var byVerb = await db.QuestGoalDefinitions.CountAsync(g => g.Separator == (uint)QuestGoalKind.Kill && g.GoalType == QuestGoalType.Kill, ct);
			Assert.True(byVerb >= 30, $"only {byVerb} kill-verb goals are typed Kill; the harvest carries 30.");

			// The other half of the same rule, on the runtime side: MatchingKillGoal only matches TrailingRefId against a
			// killed entity's template id when the goal's own typed reference says it holds one. Nothing may be typed
			// Kill while pointing at an item or a bounded area - those ids are different spaces, and comparing them is
			// safe only until one collides.
			var wrongSpace = await db
				.QuestGoalDefinitions.Where(g => g.GoalType == QuestGoalType.Kill && g.TrailingRefId > 0
				                                 && g.TrailingCategory != 0 && g.TrailingCategory != QuestProgress.NpcTemplateNameCategory
				                                 && g.TrailingCategory != 51100)
				.Select(g => $"goal {g.GoalId} (category {g.TrailingCategory})")
				.ToListAsync(ct);

			Assert.True(wrongSpace.Count == 0, $"Kill goals whose target reference is not an NPC: {string.Join(", ", wrongSpace)}");
		}

		// A `TargetName` is a match key - it is compared for equality against the live entity's name - so a name we hold
		// must be stored the way the catalog spells it.
		//
		// Prose uses the short form where the world uses the full one: *"Talk to Bronwith in Conarch Village"* names
		// `Bronwith`, which can never equal the live **Battlemaster Bronwith**, and *"Speak to Chael"* names `Chael`
		// against **Tanner Chael**. Storing the prose form leaves a goal that reads as wired and can never fire, which is
		// why `RdbQuestGoalTargetImporter` lets the catalog win wherever it exists.
		//
		// A target we do not hold is fine and expected (33 of 57): the name is the client's own statement of who the
		// goal is about, and the goal starts working the day its map is imported. What must never happen is a target
		// that is *nearly* a held NPC.
		[Fact]
		public async Task ATargetName_IsSpeltTheWayTheCatalogSpellsIt()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var targets = await db
				.QuestGoalDefinitions.Where(g => g.TargetName != null && g.TargetName != "")
				.Select(g => new { g.GoalId, Target = g.TargetName! })
				.ToListAsync(ct);
			var npcs = await db.NpcTemplates.Where(t => t.Name != null).Select(t => t.Name!).Distinct().ToListAsync(ct);

			Assert.NotEmpty(targets);

			var shortForms = targets
				.Where(g => !npcs.Contains(g.Target, StringComparer.OrdinalIgnoreCase)
				            && npcs.Any(n => n.EndsWith(' ' + g.Target, StringComparison.OrdinalIgnoreCase)))
				.Select(g => $"goal {g.GoalId} '{g.Target}' vs live '{npcs.First(n => n.EndsWith(' ' + g.Target, StringComparison.OrdinalIgnoreCase))}'")
				.ToList();

			Assert.True(shortForms.Count == 0,
				$"TargetNames that are a SHORT FORM of an NPC we hold, so the equality match can never fire: {string.Join(", ", shortForms)}");
		}

		// A goal flagged `GatesTargetVisibility` or `TargetStaysDead` must have resolved to a template, because those
		// flags are the only input to `GetQuestGatedNpcMap` / `GetStoryKillTargets` and both are keyed by template. An
		// unresolved flagged goal is not a smaller gate - it is no gate: the NPC stops being hidden and
		// stops being NoRespawn, so a one-time story kill target respawns and is visible to everyone, silently. The
		// flag would read as set and do nothing.
		//
		// This is cheap to satisfy - both flagged goals carry a 51000 reference, so the rule's strongest source already
		// resolves them - and it is exactly the case where a silent failure is most expensive, since nothing in-client
		// distinguishes "not gated" from "gated and you qualify".
		[Fact]
		public async Task EveryGatedGoal_ResolvesToATemplate()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var flagged = await db
				.QuestGoalDefinitions.Where(g => g.GatesTargetVisibility || g.TargetStaysDead)
				.Select(g => new { g.GoalId, g.TargetName, g.TargetTemplateId })
				.ToListAsync(ct);

			Assert.NotEmpty(flagged);

			var unresolved = flagged.Where(g => g.TargetTemplateId is null or 0).Select(g => $"goal {g.GoalId} '{g.TargetName}'").ToList();

			Assert.True(unresolved.Count == 0,
				$"gated / stays-dead goals with no TargetTemplateId - the flag is silently inert on these: {string.Join(", ", unresolved)}");
		}

		// A resolved `TargetTemplateId` must agree with the goal's own typed reference wherever the goal carries one.
		// The two are independent statements of the same fact - the client's 51000 `npc_template.name` ref, and a lookup
		// of the name that ref's LDB string produced - so a disagreement means the resolution rule drifted off the
		// evidence rather than reading it.
		//
		// It stays a gate rather than a one-off measurement because the rule has three sources and the other two are
		// inferential: this is the only place the inference can be checked against something the client actually said.
		// place the inference can be checked against something the client actually said.
		[Fact]
		public async Task AResolvedTargetTemplate_AgreesWithTheGoalsOwnReference()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var disagreements = await db
				.QuestGoalDefinitions.Where(g => g.TargetTemplateId != null
				                                 && g.TrailingCategory == QuestProgress.NpcTemplateNameCategory && g.TrailingRefId > 0
				                                 && g.TargetTemplateId != g.TrailingRefId)
				.Select(g => $"goal {g.GoalId} resolved {g.TargetTemplateId} but its 51000 ref says {g.TrailingRefId}")
				.ToListAsync(ct);

			Assert.True(disagreements.Count == 0,
				$"TargetTemplateId contradicting the goal's own npc_template reference: {string.Join(", ", disagreements)}");
		}

		// The delivery objectives are not typed from their sentence, and that has to stay true.
		//
		// They are the larger set by far - Give 656, Hand 504, Return 385, Deliver 309, against Talk 473 / Speak 242 /
		// Report 225 - so the temptation to sweep them up with the talk goals is real and recurring. A delivery hands
		// an item over, so it must be gated on the player holding it: `QuestProgress.CanHandIn` keys on the wire kind
		// (`Separator` = Deliver) and on the item the trailing reference names. A catalog-only goal has neither, so
		// typing one `TalkToNpc` completes it on a bare greeting with the goods still in the shop.
		//
		// Scoped to goals never seen on the wire (`Separator` null): the set with no kind tag and no trailing reference,
		// which is exactly what the sentence rules reach. A goal the wire has shown carries its kind and the `Deliver`
		// machinery owns it - `IsDelivery` reads those two captured fields.
		//
		// The invariant is not "no hand-in is typed" - it is "a typed hand-in is gateable". `TypeHandInGoalsFromCatalogName`
		// types the ones whose sentence resolves both ends and records the item in `QuestItemId`, which is precisely
		// what `CanHandIn` reads. What must never appear is a hand-in typed `TalkToNpc` with neither. The set shrinks as
		// captures arrive: a goal whose wire record is captured gains a `Separator` and leaves the scope, still gated.
		//
		// (One captured hand-in is genuinely ungated and stays that way, which is why the scope above matters: goal 400
		// "Give Laranga's letter to Tina" is a `Deliver` whose wire record carries no trailing reference - the corpus
		// only ever full-updates it - and "Laranga's letter" is not in `Items` either, so gating on it would make the
		// Shipwrecked chain uncompletable rather than merely un-gated.)
		[Fact]
		public async Task DeliveryObjectives_AreOnlyTypedWhenTheHandInCanBeGated()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var handIns = await db
				.QuestGoalDefinitions.Where(g => g.GoalType == QuestGoalType.TalkToNpc && g.Separator == null && g.Name != null
				                                 && (g.Name.StartsWith("Give ") || g.Name.StartsWith("Hand ")
				                                     || g.Name.StartsWith("Deliver ") || g.Name.StartsWith("Return ")
				                                     || g.Name.StartsWith("Bring ")))
				.Select(g => new { g.GoalId, g.QuestItemId, Name = g.Name! })
				.ToListAsync(ct);

			var ungated = handIns.Where(g => g.QuestItemId is null or 0).Select(g => $"goal {g.GoalId} '{g.Name}'").ToList();
			Assert.True(ungated.Count == 0,
				"catalog-only hand-in goals typed TalkToNpc with no QuestItemId for CanHandIn to gate on "
				+ $"- they complete on a bare greeting: {string.Join(", ", ungated)}");

			// ...and every item they do name is a real catalog row, or the gate tests an item nobody can hold and the
			// quest becomes uncompletable instead of merely un-gated.
			foreach (var handIn in handIns)
				Assert.True(await db.Items.AnyAsync(i => i.Id == handIn.QuestItemId, ct),
					$"goal {handIn.GoalId} '{handIn.Name}' hands over item {handIn.QuestItemId}, which is not in the catalog.");

			// ...and both sentence rules really did run, so none of this is vacuous.
			Assert.True(handIns.Count >= 7, $"only {handIns.Count} catalog-only hand-in goals are typed; the rule types 7.");
			var talk = await db.QuestGoalDefinitions.CountAsync(g => g.GoalType == QuestGoalType.TalkToNpc && g.Separator == null, ct);
			// Every capture that shows a goal's wire record moves it out of this catalog-only scope, so the floor only has to
			// prove the rules ran.
			Assert.True(talk >= 600, $"only {talk} catalog-only goals are typed TalkToNpc; the sentence rules type several hundred.");
		}

		// A goal that asks for N states N in its own objective sentence, and it must be stored.
		//
		// `RequiredCount` otherwise comes only from the wire goal record, so a goal no capture has shown sits at 0 -
		// and the runtime reads 0 as one (`Math.Max(RequiredCount, 1)`). 58 shipped goals are reachable only through the
		// sentence, 28 of them asking for more than one: without it, *"Hand in 20 Yew"* completes on the first log with
		// the journal showing 1/1.
		//
		// The client's quest catalog is the only source for these counts, so a regression here restores a bug nothing
		// else can see - the quest looks finished because as far as the server knows it is.
		[Fact]
		public async Task GoalsThatStateAnAmount_CarryIt()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var named = await db
				.QuestGoalDefinitions.Where(g => g.Name != null && g.Name != "")
				.Select(g => new
				{
					g.GoalId, g.RequiredCount, g.Separator, Name = g.Name!,
					Item = db.Items.Where(i => g.TrailingCategory == 50200 && i.Id == g.TrailingRefId).Select(i => i.Name).FirstOrDefault()
				})
				.ToListAsync(ct);

			// A number inside the item's own name counts nothing: "Deliver Seven Red Grains to Phocas" asks for one "Seven
			// Red Grains", and the wire says 1.
			named.RemoveAll(g => QuestObjectiveText.StatedCount("Deliver " + g.Item) is not null && g.Name.Contains(g.Item!, System.StringComparison.OrdinalIgnoreCase));

			var missing = named
				.Where(g => QuestObjectiveText.StatedCount(g.Name) is { } n and > 1 && g.RequiredCount < n)
				.Select(g => $"goal {g.GoalId} '{g.Name}' asks for {QuestObjectiveText.StatedCount(g.Name)} but stores {g.RequiredCount}")
				.ToList();

			Assert.True(missing.Count == 0,
				$"goals whose objective states an amount larger than their RequiredCount - they complete early: {string.Join(", ", missing)}");

			// ...and the rule ran. 28 of the 58 ask for more than one.
			var counted = named.Count(g => QuestObjectiveText.StatedCount(g.Name) is > 1 && g.RequiredCount > 1);
			Assert.True(counted >= 28, $"only {counted} goals carry a stated amount above 1; the catalog states 28.");

			// And the two the wire also carries must still match it - `RequiredCount` is written back out in the
			// byte-exact @609 region, so a sentence-read value overwriting a captured one breaks a golden test. The
			// rule is scoped to catalog-only goals precisely to make that impossible.
			foreach (var wire in named.Where(g => g.Separator != null && QuestObjectiveText.StatedCount(g.Name) is not null))
				Assert.True(QuestObjectiveText.StatedCount(wire.Name) == wire.RequiredCount,
					$"goal {wire.GoalId} '{wire.Name}': the sentence says {QuestObjectiveText.StatedCount(wire.Name)}, the capture says {wire.RequiredCount}.");
		}

		// A goal's own sentence outranks its map marker.
		//
		// The marker is the weakest evidence a goal carries, so `TypeLocationGoalsFromTrailingCategory` must not read it
		// first: *"Speak to Chulainn"* has a pin at Chulainn's feet and *"Escort Casilda to the city"* has one where
		// Casilda stands when the escort is granted, so typing either `ReachArea` completes it by walking up to the NPC -
		// the talk goal without its conversation ever playing, the escort the instant it begins.
		//
		// This gate reads the shipped rows rather than the rule: it is the state a clean rebuild has to keep reproducing,
		// and a favourable ordering plus the bootstrap guard can otherwise hide a broken rule.
		[Fact]
		public async Task GoalsWhoseObjectiveIsATalkOrEscort_AreNotTypedFromTheirMarker()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var reaches = await db
				.QuestGoalDefinitions.Where(g => g.GoalType == QuestGoalType.ReachArea && g.Name != null)
				.Select(g => new { g.GoalId, Name = g.Name! })
				.ToListAsync(ct);

			Assert.NotEmpty(reaches);

			// No exceptions: a talk goal whose NPC has no dialogue yet stays inert until it does, which is better than
			// completing on the stairs to the NPC's door.
			var fromMarker = reaches
				.Where(g => QuestObjectiveText.NeedsMoreThanReachingItsMarker(g.Name))
				.Select(g => $"goal {g.GoalId} '{g.Name}'")
				.ToList();

			Assert.True(fromMarker.Count == 0,
				$"goals typed ReachArea whose own objective asks for a talk or an escort: {string.Join(", ", fromMarker)}");
		}

		// The kind tag agrees with the wiring wherever a human established the goal's semantics from a capture. This is
		// what the QuestGoalKind decode rests on, so it is worth failing loudly if a re-harvest disturbs it - most of
		// all the pair that proves the tag describes the verb and not the target: quest 12371's two goals reference the
		// same item with the same count, and are 23 (collect) and 20 (deliver).
		[Fact]
		public async Task GoalKindTag_AgreesWithTheHandWiredGoals()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;
			var goals = await db.QuestGoalDefinitions.Where(g => g.GoalId == 1448 || g.GoalId == 3490 || g.QuestDefinitionId == 12371).ToListAsync(ct);

			var collect = goals.Single(g => g.GoalId == 3495);
			var deliver = goals.Single(g => g.GoalId == 3497);
			Assert.Equal(collect.TrailingRefId, deliver.TrailingRefId); // the same item...
			Assert.Equal(collect.RequiredCount, deliver.RequiredCount); // ...and the same count...
			Assert.Equal((uint)QuestGoalKind.Collect, collect.Separator); // ...but different kinds
			Assert.Equal((uint)QuestGoalKind.Deliver, deliver.Separator);

			Assert.Equal((uint)QuestGoalKind.RegionScoped, goals.Single(g => g.GoalId == 1448).Separator);
			Assert.Equal((uint)QuestGoalKind.Kill, goals.Single(g => g.GoalId == 3490).Separator);
		}

		// Every goal whose trailing reference is an npc_template (LDB category 51000) names its target, and where we
		// hold that template the name is the catalog's - i.e. the exact string the runtime compares against
		// (QuestProgress.MatchingKillGoal's name fallback, QuestMarkerResolver.MarkerStateFor).
		//
		// LDB[51000] is keyed by template id and carries the client's own name, but 27 of our 1,018 templates were
		// captured under the shared placeholder `Halen van Dummy`, and for those the LDB's real name would look resolved
		// and never match. So the catalog wins wherever it exists; the LDB fills only the templates we do not hold,
		// which are inert until their map is imported.
		[Fact]
		public async Task NpcGoals_NameTheirTargetWithTheCatalogsOwnName()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var goals = await db.QuestGoalDefinitions.Where(g => g.TrailingCategory == 51000 && g.TrailingRefId > 0).ToListAsync(ct);
			Assert.True(goals.Count >= 24, $"only {goals.Count} npc-referencing goals - the harvest carries 24.");

			var unnamed = goals.Where(g => string.IsNullOrEmpty(g.TargetName)).Select(g => g.GoalId).ToList();
			Assert.True(unnamed.Count == 0, $"npc-referencing goals with no TargetName: {string.Join(", ", unnamed)}");

			var templates = await db.NpcTemplates.ToDictionaryAsync(t => t.TemplateId, t => t.Name, ct);
			foreach (var g in goals)
			{
				if (templates.TryGetValue(g.TrailingRefId, out var stored))
					Assert.Equal(stored, g.TargetName);
			}
		}

		// A quest-gated kill target must be killable enough times to finish its goal. The gate forces NoRespawn (a
		// story target stays dead), so the world has to hold at least `RequiredCount` spawns of that name - otherwise
		// the goal sticks one short with nothing left alive and the quest is permanently uncompletable.
		//
		// Membership must never be derived from "a Kill goal that has a TargetName": that holds for the uniquely-named
		// story targets and fails the moment target names are filled mechanically (quest 12057 asks for 9 Vanir Polluter
		// kills against 8 spawns in the world). `GatesTargetVisibility` is an explicit, hand-set column, and this asserts
		// the property that makes setting one safe rather than the current membership.
		[Fact]
		public async Task GatedKillTargets_HaveEnoughSpawnsToFinishTheGoal()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			// The flag that makes the kill count a hard cap is `TargetStaysDead`, not the visibility gate - a gated
			// target that respawns can always be killed again. So this reads the respawn column.
			var gated = await db.QuestGoalDefinitions.Where(g => g.TargetStaysDead).ToListAsync(ct);
			Assert.NotEmpty(gated); // the two story targets; an empty set would mean the flag was lost, not that it is unused

			var spawnsByName = await db
				.NpcSpawns.GroupBy(s => s.NpcTemplate.Name)
				.Select(grp => new { Name = grp.Key, Count = grp.Count() })
				.ToDictionaryAsync(x => x.Name, x => x.Count, ct);

			foreach (var g in gated)
			{
				Assert.False(string.IsNullOrEmpty(g.TargetName), $"goal {g.GoalId} kills a one-time target but names no target");
				var spawns = spawnsByName.GetValueOrDefault(g.TargetName!, 0);
				var needed = Math.Max(1, (int)g.RequiredCount);
				Assert.True(spawns >= needed,
					$"goal {g.GoalId} (quest {g.QuestDefinitionId}) needs {needed} kill(s) of '{g.TargetName}' but the world holds {spawns} spawn(s), " +
					"and a TargetStaysDead target does not respawn - the quest can never complete.");
			}
		}

		// A trigger-spawned type is never a world placement. Two kinds today: a `NpcAmbush` ambusher (a quest goal
		// advancing spawns it) and a `NpcEncounter` boss (a proximity lure swaps into it). Neither stands anywhere, so
		// a `NpcSpawns` row for one is a harvest of the trigger firing, and rendering it puts a creature in the world
		// permanently that retail only ever shows to a player who triggered it.
		//
		// `NpcImportOps.BuildBurstTruthSpawns` excludes both by rule. Position dedup is not a substitute: an encounter
		// boss spawning on the exact spot her lure vacated is dropped by it only until a capture catches the swap a few
		// units off.
		[Fact]
		public async Task NoTriggerSpawnedType_HasAWorldPlacement()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var ambushes = await db.NpcAmbushes.ToListAsync(ct);
			var bosses = await db.NpcEncounters.Select(e => e.BossNpcTemplateId).ToListAsync(ct);
			var triggerSpawned = ambushes.Select(a => a.NpcTemplateId).Concat(bosses).ToHashSet();
			Assert.NotEmpty(triggerSpawned); // an empty set would mean the tables were lost, not that the rule is unused

			// An ambush on a fixed spot claims only its spot (`NpcAmbush.Covers`): Tapah springs at the Strong Gate and
			// also stands in the Ruins in his own right.
			var placed = (await db
					.NpcSpawns.Where(s => triggerSpawned.Contains(s.NpcTemplateId))
					.Select(s => new { s.NpcTemplateId, s.NpcTemplate.Name, s.MapId, s.PositionX, s.PositionZ })
					.ToListAsync(ct))
				.Where(s => bosses.Contains(s.NpcTemplateId) || ambushes.Any(a => a.Covers(s.MapId, s.NpcTemplateId, s.PositionX, s.PositionZ)))
				.ToList();

			Assert.True(placed.Count == 0,
				"trigger-spawned types with a world placement: " +
				string.Join(", ", placed.Select(p => $"{p.Name} ({p.NpcTemplateId}) on map {p.MapId}")));
		}

		// A scripted spawn point holds no placement of its type: the volcano's victims appear there only while the eruption
		// runs, and a seeded row on the point would stand there permanently with a burning copy spawned on top of it.
		[Fact]
		public async Task NoScriptedSpawnPoint_HasAWorldPlacement()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var points = NpcsModule.ScriptedSpawnPoints;
			var maps = points.Select(p => p.MapId).ToHashSet();
			var types = points.Select(p => p.TemplateId).ToHashSet();
			var candidates = await db.NpcSpawns.Where(s => maps.Contains(s.MapId) && types.Contains(s.NpcTemplateId))
				.Select(s => new { s.Id, s.MapId, s.NpcTemplateId, s.PositionX, s.PositionY, s.PositionZ })
				.ToListAsync(ct);

			var onAPoint = candidates.Where(s => points.Any(p => p.MapId == s.MapId && p.TemplateId == s.NpcTemplateId &&
				Vector3.Distance(p.Position, new Vector3(s.PositionX, s.PositionY, s.PositionZ)) <= NpcImportOps.ScriptedSpawnRadius)).ToList();
			Assert.True(onAPoint.Count == 0, "placements on a scripted spawn point: " + string.Join(", ", onAPoint.Select(s => s.Id)));
		}

		// Once The Barmaid (10287) is done, day Tina offers the way back to the night on every visit: "[DAY TO NIGHT]I wish
		// to continue seeking my destiny." with "Tell me about yourself." (a level 1-10 barbarian capture, frame 63581, and
		// two later sessions). The captures only held that screen while Bushwhacking happened to be open, so the root on
		// The Barmaid completed is authored; a conversations rebuild in overwrite mode drops it, and this test notices.
		[Fact]
		public async Task Tina_AfterTheBarmaid_OffersTheNightEveryDay()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var root = await db.ConversationEntries.Include(e => e.Node)
				.SingleAsync(e => e.NpcTemplateId == 2805 && e.ConditionQuestId == 10287 && e.ConditionQuestState == QuestState.Completed && e.MapId == 4020, ct);
			Assert.Equal("50002:4223,50001:18426,50001:2038,50001:0", root.Node.ContentKey);
		}

		// Once Laranga's letter is handed over, Tina's day greeting carries the Nadini question instead of "Are you Tina?":
		// a root authored on The Barmaid's (10287) second goal, on the screen retail opened while that goal was current
		// ("Always ready!" / "I'm looking for a sage called Nadini."). A conversations rebuild in overwrite mode drops
		// every root, this one included; the test is what notices.
		[Fact]
		public async Task Tina_AfterTheLetter_AsksAboutNadini()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var root = await db.ConversationEntries.Include(e => e.Node).SingleAsync(e => e.NpcTemplateId == 2805 && e.ConditionGoalId == 7363, ct);
			Assert.Equal((10287u, QuestState.Active, 4020u), (root.ConditionQuestId!.Value, root.ConditionQuestState!.Value, root.MapId!.Value));
			Assert.Equal("50002:4221,50001:2041,50001:0", root.Node.ContentKey);
			Assert.Contains(await db.ConversationEntries.Where(e => e.NpcTemplateId == 2805 && e.ConditionGoalId == null).Select(e => new { e.ConditionQuestId, e.MapId }).ToListAsync(ct),
				e => e.ConditionQuestId == 10287 && e.MapId == 4020); // the letter greeting it refines
		}

		// No shipped goal carries kind 0, because the wire never sends one. The tag takes 5/9/10/12/20/22/23/24/25
		// across all 158 snapshot goals and all 111 full-update ones, and 0 is not among them: a row holding 0 is not a
		// Proxima's "Coin for your thoughts?" (19635) leads to "Nothing worth spending money on, my friend..." (31026) from
		// both her greetings, as every capture that picks it shows; "I am Proxima of Aquilonia" (31033) answers "Tell me of
		// yourself." (19637) only. A capture fold once attached that answer under the wrong option of the "Hello." greeting.
		[Fact]
		public async Task Proxima_CoinForYourThoughts_IsAnsweredWithNothingWorthSpending()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var greetings = await db.ConversationEntries.Where(e => e.NpcTemplateId == 14498).Select(e => e.NodeId).Distinct().ToListAsync(ct);
			var coin = await db.ConversationEdges.Where(e => greetings.Contains(e.FromNodeId) && e.OptionId == 19635)
				.Join(db.ConversationNodes, e => e.ToNodeId, n => n.Id, (e, n) => n.ContentKey).ToListAsync(ct);
			Assert.NotEmpty(coin);
			Assert.All(coin, key => Assert.StartsWith("50002:31026,", key));
		}

		// Laranga offers "I'm looking for Nadini." (1061) until the quest Nadini (10915) is completed and never after (a
		// level 1-10 barbarian capture). His later greetings were captured before that and carry the option, so a
		// withdrawal row takes it away; it is authored, not harvested, and a conversations re-import must not lose it.
		[Fact]
		public async Task Laranga_WithdrawsTheNadiniOption_OnceNadiniIsDone()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			Assert.True(await db.ConversationOptionWithdrawals.AnyAsync(w =>
				w.NpcTemplateId == 956 && w.OptionId == 1061 && w.QuestId == 10915 && w.QuestState == QuestState.Completed, ct));
		}

		// Idogbe's blockade offer waits on Traces of the Past; the requirement is authored, so a re-import must keep it.
		[Fact]
		public async Task Idogbe_HoldsTheBlockadeOffer_UntilTracesOfThePast()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			Assert.True(await db.ConversationOptionRequirements.AnyAsync(r => r.NpcTemplateId == 14499 && r.OptionId == 19655 && r.QuestId == 10607, ct));
		}

		// Laranga offers his city quests only once Tina has his letter: no capture shows Bushwhacking, Stalkers in the Wild
		// or The Unwritten Law on his menu before The Barmaid's (10287) first goal is met, and the 5-10 bear shaman capture
		// shows them while its second goal is still open.
		[Fact]
		public async Task Laranga_HoldsHisCityQuests_UntilHeLetsThePlayerIn()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			foreach (var option in new uint[] { 17637, 10137, 14659 })
				Assert.True(await db.ConversationOptionRequirements.AnyAsync(r => r.NpcTemplateId == 956 && r.OptionId == option && r.QuestId == 10287 && r.AfterFirstGoal, ct), $"option {option}");
		}

		// Turach, outside the gate, offers his city quests only once Laranga has let the player in: every capture walks
		// straight from his stonebrick hand-in to Laranga, and "[LEGENDARY TURACH]That is a fine weapon." and The Wine Cellar
		// appear only after The Barmaid (10287) is granted there.
		[Fact]
		public async Task Turach_HoldsHisCityQuests_UntilLarangaLetsThePlayerIn()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			foreach (var option in new uint[] { 8156, 8431 })
				Assert.True(await db.ConversationOptionRequirements.AnyAsync(r => r.NpcTemplateId == 951 && r.OptionId == option && r.QuestId == 10287, ct), $"option {option}");
		}

		// Ninus, like Turach, offers his quests only once Laranga has let the player in: every capture that talks to him is
		// past the gate, with The Barmaid (10287) already granted.
		[Fact]
		public async Task Ninus_HoldsHisQuests_UntilLarangaLetsThePlayerIn()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			foreach (var option in new uint[] { 14643, 14648, 1300, 2129, 8780 })
				Assert.True(await db.ConversationOptionRequirements.AnyAsync(r => r.NpcTemplateId == 2485 && r.OptionId == option && r.QuestId == 10287, ct), $"option {option}");
		}

		// Night Tina's "Arias never made it to the harbor." hands in Spirited Away (11177), which Paranoia grants as the
		// Arias scene completes it: the level 1-10 barbarian capture first offers it after that (frame 69716). It waits on
		// holding Spirited Away, since her later greetings carrying it are otherwise borrowed while the player still sneaks.
		[Fact]
		public async Task NightTina_HoldsTheAriasReport_UntilSpiritedAwayIsHeld()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			Assert.True(await db.ConversationOptionRequirements.AnyAsync(r => r.NpcTemplateId == 2805 && r.OptionId == 3124 && r.QuestId == 11177,
				TestContext.Current.CancellationToken));
		}

		// Laranga draws his greeting line at random (a level 1-10 barbarian capture greets Welcome, Greetings, then Welcome
		// again in one session), and his greetings carry five distinct lines to draw from.
		[Fact]
		public async Task Laranga_RotatesHisGreetingLine_AmongFive()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			Assert.True(await db.RotatingGreetings.AnyAsync(r => r.NpcTemplateId == 956, ct));
			var greetings = await db.ConversationEntries.Where(e => e.NpcTemplateId == 956 && e.Trigger == ConversationTrigger.Talk)
				.Join(db.ConversationNodes, e => e.NodeId, n => n.Id, (e, n) => n.ContentKey).ToListAsync(ct);
			Assert.Equal(5, greetings.Select(k => k.Split(',')[0]).Distinct().Count());
		}

		// Idogbe's full menu, both offers on one screen as a level 10-13 capture shows it, is what a greeting chosen by an
		// unrelated quest is widened to (ConversationService.FullestMenu); both offers start a chain, which is the only kind
		// it may add.
		[Fact]
		public async Task Idogbe_HasBothOffersOnOneGreeting()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var keys = await db.ConversationEntries.Include(e => e.Node).Where(e => e.NpcTemplateId == 14499).Select(e => e.Node.ContentKey).ToListAsync(ct);
			Assert.Contains("50002:31047,50001:19655,50001:19671,50001:19681,50001:0", keys);
			var quests = await db.QuestDefinitions.Where(q => q.QuestId == 14792 || q.QuestId == 14795).ToListAsync(ct);
			Assert.All(quests, q => Assert.Equal(q.QuestId, q.ChainHeadQuestId));
			Assert.Equal(new[] { (14792u, 8u), (14795u, 7u) }, quests.OrderBy(q => q.QuestId).Select(q => (q.QuestId, q.Level)));
		}

		// kind at all but an un-harvested default, which reads as an untargeted verb-less objective.
		//
		// A regression gate rather than a decode claim: a re-harvest that stops lifting the tag repopulates that phantom
		// silently.
		[Fact]
		public async Task NoGoalCarriesTheUnharvestedKindZero()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var untagged = await db
				.QuestGoalDefinitions.Where(g => g.Separator == 0)
				.Select(g => $"goal {g.GoalId} (quest {g.QuestDefinitionId})")
				.ToListAsync(ct);

			Assert.True(untagged.Count == 0, "goals with no kind tag - the full-update's `K` word is not being harvested:\n  " + string.Join("\n  ", untagged));

			// ...and the tag is only ever a kind the corpus actually shows, so a stray value is caught too. Null is
			// excluded rather than asserted against: it means "never seen on the wire", which is every goal that comes
			// from the client's quest catalog rather than a capture (see QuestGoalDefinition.Separator).
			var known = Enum.GetValues<QuestGoalKind>().Select(k => (uint)k).ToHashSet();
			var stray = await db.QuestGoalDefinitions.Where(g => g.Separator != null).Select(g => g.Separator!.Value).Distinct().ToListAsync(ct);
			Assert.All(stray, s => Assert.Contains(s, known));
		}

		// The quest index's per-line catalog may never contain a quest the captures never showed.
		//
		// The index block lists its line's quest ids plus a (sequence, remaining) pair built from the line's count, so
		// the 3011 quests that come from the client's quest catalog (RDB 1000104) rather than a capture would change
		// that region for the 56 snapshot-eligible quests sharing a line with one. The goldens cannot catch it: the only
		// index golden covers quest 10238, whose line 241 is complete either way.
		//
		// It goes through the repository on purpose. The filter lives in GetQuestDefinitionsByLine, so a test that
		// re-implements the query would pass no matter what the repository does.
		[Fact]
		public async Task QuestIndexCatalog_HoldsOnlyQuestsTheCapturesShowed()
		{
			var options = TestDb.ReadOnly(TestDb.GameDatabase);
			var repo = new DatabaseRepository(new SeedContextFactory(options));
			await using var db = new DatabaseContext(options);
			var ct = TestContext.Current.CancellationToken;

			// The lines that can actually reach a login snapshot - the ones whose index region is built and sent.
			var lines = await db
				.QuestDefinitions.Where(q => q.HasSnapshotRecord)
				.Select(q => q.QuestLineId)
				.Distinct()
				.ToListAsync(ct);

			Assert.NotEmpty(lines);

			var withRefs = (await db.QuestTextRefs.Select(r => r.QuestId).Distinct().ToListAsync(ct)).ToHashSet();

			var leaked = new List<string>();
			foreach (var line in lines)
			foreach (var q in await repo.GetQuestDefinitionsByLine(line))
				if (!withRefs.Contains(q.QuestId))
					leaked.Add($"quest {q.QuestId} (line {line}, '{q.Name}')");

			Assert.True(leaked.Count == 0,
				$"{leaked.Count} catalog-only quest(s) reached a snapshot-eligible line's index catalog. They carry no journal " +
				"text, so no capture ever listed them - shipping them changes the index block's id list AND its `remaining` " +
				"count:\n  " + string.Join("\n  ", leaked.Take(20)));
		}

		// The two quests that carry a captured line catalog (IndexQuestLineQuestIds) are a byte-level oracle for the
		// list the index builder derives from the DB: the CSV is what the wire actually sent.
		//
		// Necessary but not sufficient: both sit in lines (241 and 1054) the client's quest catalog does not grow, so
		// this locks the derivation only for the two lines we can prove.
		// QuestIndexCatalog_HoldsOnlyQuestsTheCapturesShowed covers the other 80.
		[Fact]
		public async Task DerivedLineCatalog_MatchesTheCapturedCsv()
		{
			var options = TestDb.ReadOnly(TestDb.GameDatabase);
			var repo = new DatabaseRepository(new SeedContextFactory(options));
			await using var db = new DatabaseContext(options);
			var ct = TestContext.Current.CancellationToken;

			var withCsv = await db
				.QuestDefinitions.Where(q => q.IndexQuestLineQuestIds != null)
				.Select(q => new { q.QuestId, q.QuestLineId, q.IndexQuestLineQuestIds })
				.ToListAsync(ct);

			Assert.NotEmpty(withCsv);

			foreach (var q in withCsv)
			{
				var derived = (await repo.GetQuestDefinitionsByLine(q.QuestLineId)).Select(d => d.QuestId).ToList();
				var captured = q.IndexQuestLineQuestIds!.Split(',').Select(uint.Parse).ToList();
				Assert.Equal(captured, derived);
			}
		}

		private sealed class SeedContextFactory(DbContextOptions<DatabaseContext> options) : IDbContextFactory<DatabaseContext>
		{
			public DatabaseContext CreateDbContext()
			{
				return new DatabaseContext(options);
			}

			public Task<DatabaseContext> CreateDbContextAsync(CancellationToken ct = default)
			{
				return Task.FromResult(new DatabaseContext(options));
			}
		}

		// Every server-opened conversation is reachable: it has a trigger the runtime can fire, and an NPC to speak it.
		//
		// The two kinds are complementary and exhaustive - a world object (use it) or an approach (walk up to the NPC) -
		// so a node with neither is dead data: imported, keyed, and unreachable by any code path.
		[Fact]
		public async Task ServerOpenedConversations_AreReachable()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var openings = await db
				.Set<ConversationEntry>().Where(e => e.Trigger != ConversationTrigger.Talk)
				.Select(e => new { e.Id, e.NpcName, e.Trigger, e.TriggerWorldObjectId })
				.ToListAsync(ct);

			Assert.NotEmpty(openings); // Casilda's city-door farewell and Saddur's beach confrontation are shipped content

			foreach (var o in openings)
			{
				// The trigger is what keeps these out of the talk path: the runtime looks a root up by trigger, so a
				// server-opened root can never be reached by clicking the NPC - which is not how retail opens it.
				Assert.Equal(o.Trigger == ConversationTrigger.UseWorldObject, o.TriggerWorldObjectId != null);

				// An approach trigger needs no column - the NPC is the target - but it does need an NPC that exists.
				Assert.True(await db.Set<NpcTemplate>().AnyAsync(t => t.Name == o.NpcName, ct),
					$"server-opened conversation for '{o.NpcName}' has no NpcTemplate - nothing can speak it.");

				if (o.TriggerWorldObjectId is { } obj)
					Assert.True(await db.Set<WorldObject>().AnyAsync(w => w.Id == obj, ct),
						$"'{o.NpcName}' is triggered by world object {obj}, which is not in WorldObjects.");
			}
		}

		// The escort can actually end. Its completion is data-driven off the escortee's server-opened conversation:
		// using the world object that plays her farewell is what completes the goal, so the chain closes only if the
		// shipped data still connects escort goal -> escortee -> a server-initiated node with a trigger.
		//
		// Worth a gate because the link spans three tables and a re-harvest could quietly break any leg of it - and the
		// symptom would be an escort that silently never ends.
		[Fact]
		public async Task EscortGoal_HasAWorldObjectThatCanCompleteIt()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var escorts = await db
				.QuestGoalDefinitions.Where(g => g.GoalType == QuestGoalType.Escort && g.TargetName != null)
				.Select(g => new { g.GoalId, Target = g.TargetName! })
				.ToListAsync(ct);

			Assert.NotEmpty(escorts); // the Tortage escort (12407/3544, Casilda) is shipped content

			foreach (var escort in escorts)
			{
				var trigger = await db
					.Set<ConversationEntry>()
					.Where(e => e.NpcName == escort.Target && e.Trigger == ConversationTrigger.UseWorldObject && e.TriggerWorldObjectId != null)
					.Select(e => e.TriggerWorldObjectId)
					.FirstOrDefaultAsync(ct);

				Assert.True(trigger != null,
					$"escort goal {escort.GoalId} targets '{escort.Target}', who has no server-opened conversation with a world-object trigger - nothing can complete the escort.");

				// ...and that object must still exist, or the trigger points at nothing.
				Assert.True(await db.Set<WorldObject>().AnyAsync(w => w.Id == trigger, ct),
					$"escort goal {escort.GoalId}'s trigger object {trigger} is not in WorldObjects.");
			}
		}

		// A `Deliver` goal hands its item over by talking to the recipient, so the trigger must be TalkToNpc - never
		// CollectItem, which would complete the quest the moment the player picks the item up and skip the delivery.
		//
		// It deliberately does not require the recipient to be an NPC we hold. The name comes from the client's own
		// objective text, the goal is inert either way, and recording it means the goal works the moment its map is
		// imported. Coverage is preferred over precision here; what is not allowed is a wrong trigger, which would
		// mis-complete a quest we can actually play.
		[Fact]
		public async Task DeliverGoals_HandInByTalking()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var wired = await db
				.QuestGoalDefinitions.Where(g => g.Separator == (uint)QuestGoalKind.Deliver && g.TargetName != null)
				.Select(g => new { g.GoalId, g.GoalType, Target = g.TargetName! })
				.ToListAsync(ct);

			Assert.NotEmpty(wired);

			var wrongTrigger = wired.Where(g => g.GoalType != QuestGoalType.TalkToNpc).Select(g => $"goal {g.GoalId} is {g.GoalType}").ToList();
			Assert.True(wrongTrigger.Count == 0, $"Deliver goals with a target but not TalkToNpc: {string.Join(", ", wrongTrigger)}");

			// The two whose recipients we do hold are the playable ones, pinned by name so a re-harvest that dropped or
			// mis-parsed either is caught. `Amun` in particular must not have become `Amunarton` (an exact-match test).
			Assert.Equal("Turach", wired.Single(g => g.GoalId == 3497).Target);
			Assert.Equal("Croiss", wired.Single(g => g.GoalId == 5792).Target);
			Assert.Equal("Amun", wired.Single(g => g.GoalId == 4334).Target);
		}

		// The night City of Tortage (4022) West Gate and Wharf Door carry their collision. Retail spawns each of them
		// closed with kd 0 and no base animation in the world-entry burst of some login captures, and closed with its
		// kd-tree and `object_closed` everywhere else; a kd-0 door opens and closes by animation alone, so a harvest
		// that kept the bare spawn would leave the door with no collision. WorldObjectExtractor.Merge ranks the full
		// spawn first; this pins the outcome.
		[Theory]
		[InlineData(1789644242u, "West Gate", 192182u)]
		[InlineData(4196408080u, "Wharf Door", 196786u)]
		public async Task NightTortageDoors_CarryTheirCollision(uint id, string name, uint kdtree)
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var door = await db.WorldObjects.SingleAsync(o => o.Id == id, TestContext.Current.CancellationToken);

			Assert.Equal(4022u, door.MapId);
			Assert.Equal(name, door.Name);
			Assert.Equal(kdtree, door.Kdtree);
			Assert.Equal("object_closed", door.GeometryName);
		}

		[Fact]
		public async Task EveryShop_HasWares()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var empty = await db.Shops.Where(s => !s.Items.Any()).Select(s => s.VendorName).ToListAsync(TestContext.Current.CancellationToken);

			Assert.True(empty.Count == 0, $"Shops with no wares: {string.Join(", ", empty)}");
		}

		// Same shape one level down: a conversation node with no packets serves nothing, and a screen with no
		// parameters renders an empty line.
		[Fact]
		public async Task EveryConversationNode_HasPackets()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var empty = await db.ConversationNodes.Where(n => !n.Packets.Any()).CountAsync(TestContext.Current.CancellationToken);

			Assert.True(empty == 0, $"{empty} conversation node(s) carry no packets.");
		}

		// Every shipped patrol rebuilds into a wire task. This reads the committed rows, which is what
		// PatrolNodeRoundTripTests cannot see: that one converts a captured record in memory (parse -> ToNode ->
		// ToTask) and never touches a row, so an importer that fails to persist a column still looks healthy. A null
		// column is fatal at runtime - `ToTask` dereferences PathTrailerWord on every mode-1 node, so a Path patrol
		// throws inside EnsureZoneNpcs and aborts world entry, leaving a half-built zone with no NPCs.
		//
		// ToTask throws loudly on a missing column by design (a patrol that cannot be rebuilt byte-exact must not be
		// silently emitted short), which makes simply calling it the whole assertion.
		// A shipped world object with no display element never lifted, so WorldObjectCodec refuses to build it and it
		// silently never spawns - dead weight in the seed. The grammar side of this is WorldObjectCorpusLiftTests; this
		// is the seed side, and it also catches a row left stale by a lift fix, since lifting changes the derived id and
		// the old row is not deleted.
		[Fact]
		public async Task EveryShippedWorldObject_IsLifted()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var unlifted = await db.WorldObjects.Where(o => o.DisplayKind == null)
				.Select(o => new { o.Id, o.MapId, o.Name }).AsNoTracking().ToListAsync(ct);

			Assert.True(unlifted.Count == 0,
				$"{unlifted.Count} shipped world object(s) have no display element, so they can never spawn: " +
				string.Join(" | ", unlifted.Take(5).Select(o => $"{o.Id} map {o.MapId} {o.Name}")));
		}

		[Fact]
		public async Task EveryShippedPatrol_RebuildsIntoAWireTask()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var nodes = await db.PatrolNodes.Include(n => n.Waypoints).Include(n => n.Words).AsNoTracking().ToListAsync(ct);
			Assert.NotEmpty(nodes);

			// Rebuild the parent/child links from the stored path keys - the same shape the runtime loads.
			var byKey = nodes.ToDictionary(n => (n.NpcSpawnId, n.OrdinalPath));
			foreach (var n in nodes.Where(n => n.ParentPath != null))
			{
				if (byKey.TryGetValue((n.NpcSpawnId, n.ParentPath!), out var parent))
					parent.Children.Add(n);
			}

			var failures = new List<string>();
			foreach (var root in nodes.Where(n => n.ParentPath == null))
			{
				try
				{
					PatrolNodeMapper.ToTask(root);
				}
				catch (Exception ex)
				{
					failures.Add($"spawn {root.NpcSpawnId}: {ex.Message}");
				}
			}

			Assert.True(failures.Count == 0, $"{failures.Count} shipped patrol(s) cannot be rebuilt: {string.Join(" | ", failures.Take(5))}");
		}

		// Every shipped route must be one continuous polyline. The runtime walks a route waypoint by waypoint, so a
		// break in it is not a gap the NPC skips - it is walked, as a straight line between the two sides, through
		// whatever stands there (Old Tarantia's guards crossing the buildings is the symptom).
		//
		// A captured task carries the NPC's current short step as well as the beat it is walking, as two mode-1 legs of
		// one mode-4 list. Where they join (median 0.7u) they are genuinely one path; where they don't, concatenating
		// them fabricates a chord of up to 495.9u. PatrolPathExtractor.TrimToContinuousRoute drops the non-joining leg
		// at harvest; this is the seed side of that.
		[Fact]
		public async Task EveryShippedPatrol_IsOneContinuousPolyline()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var legs = await db.PatrolNodes.Include(n => n.Waypoints).AsNoTracking()
				.Where(n => n.Waypoints.Count > 0).ToListAsync(ct);
			Assert.NotEmpty(legs);

			var breaks = new List<string>();
			foreach (var spawn in legs.GroupBy(n => n.NpcSpawnId))
			{
				// Walk order is the tree's own ordering, the same one PatrolRoute.Waypoints concatenates in.
				var ordered = spawn.OrderBy(n => n.Ordinal).ThenBy(n => n.OrdinalPath, StringComparer.Ordinal).ToList();
				for (var i = 1; i < ordered.Count; i++)
				{
					var previous = ordered[i - 1].Waypoints.OrderBy(w => w.Ordinal).Last();
					var next = ordered[i].Waypoints.OrderBy(w => w.Ordinal).First();
					var gap = Vector3.Distance(
						new Vector3(previous.PositionX, previous.PositionY, previous.PositionZ),
						new Vector3(next.PositionX, next.PositionY, next.PositionZ));

					if (gap > PatrolLegJoinTolerance)
						breaks.Add($"spawn {ordered[i].NpcSpawnId}: {gap:F1}u between legs '{ordered[i - 1].OrdinalPath}' and '{ordered[i].OrdinalPath}'");
				}
			}

			Assert.True(breaks.Count == 0,
				$"{breaks.Count} shipped route(s) are not continuous - each break is walked as a straight line through whatever is between: {string.Join(" | ", breaks.Take(5))}");
		}

		// The night playfields are single-player destiny areas: no other player is ever placed in your copy of night
		// Tortage (the Thirsty Dog Inn included, which is a same-playfield door inside it) or any other city's night.
		// Retail's own PlayfieldProxy carries the personal-owner type 2 on City of Tortage Night (4022), its End Battle
		// (4030) and Khemi Night (3011); the rest of the night maps are the same story instance in other cities.
		[Fact]
		public async Task EveryNightMap_IsSolo()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var maps = await db.Maps.AsNoTracking().ToListAsync(ct);
			var night = maps.Where(m => m.Name.EndsWith(" Night") || m.Id == 4030).ToList();
			Assert.Contains(night, m => m.Id == 4022);

			var notSolo = night.Where(m => m.InstanceMode != MapInstanceMode.Solo).Select(m => $"{m.Id} {m.Name} ({m.InstanceMode})").ToList();
			Assert.True(notSolo.Count == 0, $"Night map(s) not instanced Solo: {string.Join(", ", notSolo)}");
		}

		// A door retail answers with the ACG bind box ("this instance will be bound to you") leads into a personal copy:
		// each captured entry minted a fresh instance number. The client data carries no single-player marker - the
		// playfield description's PlayfieldFlags is 0 or absent on every private map - so the door is the evidence, and
		// every map one leads to has to be Solo.
		[Fact]
		public async Task EveryAcgDoorDestination_IsSolo()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var destinations = await db
				.WorldObjects.Where(o => o.DestinationPlayfieldClass != null && o.DestinationPlayfieldClass != 0 && o.DestinationMapId != null)
				.Select(o => o.DestinationMapId!.Value)
				.Distinct()
				.ToListAsync(ct);
			Assert.NotEmpty(destinations);

			var notSolo = await db
				.Maps.Where(m => destinations.Contains(m.Id) && m.InstanceMode != MapInstanceMode.Solo)
				.Select(m => $"{m.Id} {m.Name} ({m.InstanceMode})")
				.ToListAsync(ct);
			Assert.True(notSolo.Count == 0, $"ACG door destination(s) not instanced Solo: {string.Join(", ", notSolo)}");
		}

		// A class-specific map (the city armories) holds a different NPC set per class, so every spawn on one must say
		// which class it belongs to. A row left class-agnostic there is served to all twelve classes on top of their
		// own set, so an armory shows one class's quartermasters to everybody.
		//
		// Also gates the mode: two classes cannot share one zone copy of a playfield whose population differs by class,
		// so a class-specific map has to be Solo. Shared would hand the second entrant whichever class's copy the first
		// one caused to be built.
		[Fact]
		public async Task EveryClassSpecificMap_IsSoloAndFullyAttributed()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var maps = await db.Maps.Where(m => m.ClassSpecific).AsNoTracking().ToListAsync(ct);
			Assert.NotEmpty(maps);

			var notSolo = maps.Where(m => m.InstanceMode != MapInstanceMode.Solo).Select(m => $"{m.Id} {m.Name} ({m.InstanceMode})").ToList();
			Assert.True(notSolo.Count == 0, $"Class-specific map(s) not instanced Solo: {string.Join(", ", notSolo)}");

			var mapIds = maps.Select(m => m.Id).ToList();
			var unattributed = await db
				.NpcSpawns.Where(n => mapIds.Contains(n.MapId) && n.ClassId == null)
				.Select(n => new
				{
					n.Id,
					n.MapId
				})
				.AsNoTracking()
				.ToListAsync(ct);

			Assert.True(unattributed.Count == 0,
				$"{unattributed.Count} spawn(s) on a class-specific map carry no class, so every class sees them: " + string.Join(" | ", unattributed.Take(5).Select(n => $"{n.Id} map {n.MapId}")));
		}

		// The Conarch Armory is the capture-proven case, and the shape is specific: the same five quartermaster posts
		// hold a different NPC per class (Zahur/Sabola, Akila/Imogen, Ebo/Chuma, Pancras/Ofir at identical positions),
		// which is why the class is part of the spawn's unique index and its derived key. Without it the second class's
		// import collides with the first and one whole set is silently dropped.
		[Fact]
		public async Task ConarchArmory_CarriesMoreThanOneClassSet()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var spawns = await db
				.NpcSpawns.Where(n => n.MapId == ConarchArmoryMapId)
				.Select(n => new
				{
					n.ClassId,
					n.NpcTemplateId,
					n.PositionX,
					n.PositionZ
				})
				.AsNoTracking()
				.ToListAsync(ct);

			var classes = spawns.Select(s => s.ClassId).Distinct().ToList();
			Assert.True(classes.Count >= 2, $"The Conarch Armory ({ConarchArmoryMapId}) carries only {classes.Count} class set(s) - the per-class population was lost.");

			// At least one post is genuinely shared between two classes with a different NPC on it. This is the
			// assertion a (map, position) key cannot survive.
			var contested = spawns.GroupBy(s => (s.PositionX, s.PositionZ)).Any(g => g.Select(s => s.NpcTemplateId).Distinct().Count() > 1);
			Assert.True(contested, "No armory post is held by a different NPC per class - the two class sets are no longer sharing positions, so this gate no longer proves anything.");
		}

		// The ambient barks harvested from the client's LDB are in the seed, and the two-hander rule holds.
		//
		// A capture only catches the lines an NPC happened to say while someone was recording, so the importer fills in
		// the rest of each captured group's conversation from category 50015 - which it can do because that category is
		// plaintext and a line's id is computable from its token. The harvested rows are identifiable by their empty
		// FormatKey: a key is only read for an encrypted string, so a harvested line legitimately has none.
		//
		// The second assertion is the one that matters. `RenownBystanderLovers` is one conversation shared by the
		// Nobleman and the Noblewoman, and its lines interleave the two speakers - so harvesting it would put her lines
		// in his mouth. If a keyless Lovers row ever appears, the single-speaker guard has been lost.
		//
		// The third guard is that the harvest only fills ambient channels. A conditional channel's siblings belong to
		// the script's states: the crier's `sendtell` set is 18 lines, 13 of them stages of a guild-advertising
		// transaction, and a slot-free filter over it selects "Excuse me, I wanted to ask you something." as a greeting.
		[Fact]
		public async Task HarvestedBarks_AreInTheSeed_AndNoTwoHanderGroupWasHarvested()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var barks = await db.NpcChatter.AsNoTracking().ToListAsync(ct);
			var harvested = barks.Where(b => b.FormatKey.IsEmpty).ToList();

			Assert.True(harvested.Count >= 8, $"The seed carries {harvested.Count} harvested bark(s); the sweep yields 8 across the single-speaker AMBIENT groups.");
			Assert.True(barks.Count > harvested.Count, "Every bark is keyless - the CAPTURED lines have lost their keys.");

			// The two-hander must never be harvested onto either speaker.
			var lovers = harvested.Where(b => b.Group == "RenownBystanderLovers").ToList();
			Assert.True(lovers.Count == 0,
				$"{lovers.Count} line(s) of the shared Nobleman/Noblewoman conversation were harvested - the single-speaker guard is gone, so one speaker is now saying the other's lines.");

			// A harvested line must never carry a template slot: its wire form would need a <parameter> nobody fills.
			Assert.All(harvested, b => Assert.DoesNotContain("{", b.Group, StringComparison.Ordinal));

			// ...and never a conditional channel, where the script's state picks the line rather than a random draw.
			Assert.All(harvested, b => Assert.DoesNotContain(b.Channel, new[] { "sendtell", "eventactions", "event" }));
		}

		// The abilities a levelled character earns reach all twelve classes, not just the four the corpus has a levelled
		// character for.
		//
		// This is a gate on a corpus hole, which is why a row count cannot stand in for it. Every gameplay ability is
		// harvested from a per-character grant, and the corpus has exactly four levelled characters (Assassin 23,
		// HoX 24, Necro 80, Demo 80) - so without the universal pass, Search / Hide / Path of Asura land on those four
		// classes and a level-80 Barbarian has no search, no hide and no recall, which reads as a design decision in the
		// data and is really just "nobody captured a Barbarian past level 1".
		//
		// The other half matters as much: the pass must not over-generalise. Spellweaving, the pet bar and the mount
		// abilities are all held by exactly the two level-80 casters, and each is independently known not to be
		// universal - so if they ever appear on all twelve, the witness threshold has been weakened.
		[Fact]
		public async Task AbilitiesEveryLevelledClassEarns_ReachAllTwelveClasses()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var byName = await db
				.ClassAbilities.Join(db.Abilities, ca => ca.AbilityId, a => a.Id, (ca, a) => new
				{
					a.Name,
					ca.Class
				})
				.AsNoTracking()
				.ToListAsync(ct);
			var classCount = byName.GroupBy(x => x.Name).ToDictionary(g => g.Key, g => g.Select(x => x.Class).Distinct().Count());

			// Universal but not part of the level-1 create kit - the three the levelled roster agrees on.
			foreach (var ability in new[] { "Search", "Hide", "Path of Asura" })
				Assert.True(classCount.TryGetValue(ability, out var n) && n == 12,
					$"'{ability}' reaches {(classCount.TryGetValue(ability, out var m) ? m : 0)} of 12 classes - it is earned by every levelled class the corpus has, so withholding it from the rest is a capture artefact.");

			// Class kit, and it must stay class kit.
			foreach (var ability in new[] { "Spellweaving", "Pet Attack", "Pet Dismiss" })
				Assert.True(!classCount.TryGetValue(ability, out var n) || n < 12,
					$"'{ability}' reaches all 12 classes - it is held by exactly the two captured level-80 casters, so the universal-witness threshold has been weakened into treating a caster pair as the whole roster.");

			// A mount ability is not class kit at all, not even narrow class kit: it comes with a riding feat. A derivation
			// over the captured holders would file it under their classes, so the assertion is zero classes, not "fewer
			// than twelve": one row of it in ClassAbility means riding is being read as class.
			var mountAbilities = byName.Where(x => x.Name.StartsWith(Ability.MountAbilityNamePrefix, StringComparison.Ordinal)).Select(x => x.Name).Distinct().ToList();
			Assert.True(mountAbilities.Count == 0,
				$"mount abilities are in ClassAbility ({string.Join(", ", mountAbilities)}) - they come with the riding feats, not with a class, and CharacterLoadout grants them from the character's feats.");
		}

		// A multi-goal quest's play order is the client's `Phase`. `Sequence` is a wire value and must never be
		// renumbered to serve as one - see QuestGoalDefinition.Sequence, and QuestProgress.InPlayOrder, which is the
		// only way the runtime is allowed to ask.
		//
		// This gate is on the shipped data, not the code: it pins the five quests whose goals all carry `N` = 1 because
		// their objectives are parallel. Renumbering them 1..n to make them sortable rewrites bytes retail sent.
		[Fact]
		public async Task ParallelGoalQuests_KeepTheirCapturedOrdinal()
		{
			var ct = TestContext.Current.CancellationToken;
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));

			foreach (var questId in new uint[] { 14020, 16004, 16183, 16888, 17350 })
			{
				var seqs = await db.QuestGoalDefinitions.AsNoTracking().Where(g => g.QuestDefinitionId == questId).Select(g => g.Sequence).ToListAsync(ct);
				Assert.True(seqs.Count > 1, $"quest {questId} should be multi-goal");
				Assert.True(seqs.TrueForAll(n => n == 1),
					$"quest {questId}'s goals carry ordinals [{string.Join(",", seqs)}] - retail numbers every goal of a PARALLEL quest 1, and rewriting them breaks the captured objective region.");
			}
		}

		// No goal may stay `Partial`. A partial goal is skipped by AllGoalsComplete, MatchingKillGoal and
		// QuestObjectiveRegion.Build, so a multi-goal quest carrying one silently presents - and completes - as a
		// quest with fewer goals than it has. The shipped count is zero, so any new one has to be resolved rather than
		// accumulating.
		[Fact]
		public async Task NoQuestGoal_IsStillPartial()
		{
			var ct = TestContext.Current.CancellationToken;
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var partial = await db.QuestGoalDefinitions.AsNoTracking().Where(g => g.Partial).Select(g => new { g.QuestDefinitionId, g.GoalId, g.Name }).ToListAsync(ct);

			Assert.True(partial.Count == 0,
				$"partial goals remain: {string.Join(", ", partial.Select(p => $"{p.QuestDefinitionId}/{p.GoalId} '{p.Name}'"))} - each is invisible to the progression engine.");
		}

		// The Acheronian Gate (12369) is the one shipped quest where `Phase` and `Sequence` disagree, so it is also the
		// gate on InPlayOrder actually being used. Its two goals are easy to swap: Saddur spawns at 521/757 and the
		// world object "Acheronian Gate" stands at 523.4/754.7, ~3u apart, so the markers do not distinguish them and
		// the goal's own name is what settles which is which.
		[Fact]
		public async Task TheAcheronianGate_HasItsTwoGoalsTheRightWayRound()
		{
			var ct = TestContext.Current.CancellationToken;
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var goals = await db.QuestGoalDefinitions.AsNoTracking().Where(g => g.QuestDefinitionId == 12369).ToListAsync(ct);
			goals = QuestProgress.InPlayOrder(goals).ToList();

			Assert.Equal(2, goals.Count);

			// Find the gate key first - it is the goal the corpus shows taking the `Advanced` hand-off.
			Assert.Equal(7134u, goals[0].GoalId);
			Assert.Equal(QuestGoalType.LootFromNpc, goals[0].GoalType);
			Assert.Equal("Saddur", goals[0].TargetName);
			Assert.Equal(193186u, goals[0].QuestItemId); // "Acheronian Gate Key"

			// Then unlock the gate - by using the gate object, holding the key.
			//
			// Not `ReachArea`, even though the gate object does stand on the goal's marker: a reach would complete the
			// objective the moment the player walked up to the gate, before the key was looted and without the gate ever
			// being touched. "The marker is where the target is" makes a reach look right for any goal whose target is a
			// thing you interact with; a reach is the right type only when arriving is the objective. Retail sends the use
			// and ticks the goal after it.
			Assert.Equal(3492u, goals[1].GoalId);
			Assert.Equal(QuestGoalType.UseWorldObject, goals[1].GoalType);
			Assert.Null(goals[1].TargetName);
			Assert.Equal(975369919u, goals[1].TargetWorldObjectId); // the "Acheronian Gate" world object
			Assert.Equal(193186u, goals[1].QuestItemId); // ...which needs the key in hand to open
		}

		// The Thirsty Dog Inn's door turns the player to face into the inn, as retail's same-map n3Teleport does: a level
		// 1-10 barbarian capture lands at (45, 158, 124) facing (0, 0.7934, 0, 0.6087) by day and (0, 0.7660, 0, 0.6428)
		// by night.
		[Theory]
		[InlineData(4020u, 0.7934f, 0.6088f)]
		[InlineData(4022u, 0.7660f, 0.6428f)]
		public async Task ThirstyDogDoor_FacesTheArrivalIntoTheInn(uint mapId, float y, float w)
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));

			var door = await db.WorldObjects.SingleAsync(o => o.MapId == mapId && o.Name == "Thirsty Dog Inn" && o.DestinationMapId == mapId, TestContext.Current.CancellationToken);

			var facing = Assert.NotNull(door.DestinationRotation);
			Assert.Equal(0, facing.X);
			Assert.Equal(y, facing.Y, 4);
			Assert.Equal(0, facing.Z);
			Assert.Equal(w, facing.W, 4);
		}

		[Fact]
		public async Task NightTina_HoldsNadinisReferral_UntilTheAwakeningIsHeld()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			Assert.True(await db.ConversationOptionRequirements.AnyAsync(r => r.NpcTemplateId == 2805 && r.OptionId == 3103 && r.QuestId == 11317,
				TestContext.Current.CancellationToken));
		}

		[Fact]
		public async Task Tina_HoldsYouNeedSomething_UntilTheVolcanoEscapeIsDone()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			Assert.True(await db.ConversationOptionRequirements.AnyAsync(r => r.NpcTemplateId == 2805 && r.OptionId == 9249 && r.QuestId == 14395,
				TestContext.Current.CancellationToken));
		}

		[Fact]
		public async Task Tina_HoldsRedriksLetter_UntilRedrikHasIt()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			Assert.True(await db.ConversationOptionRequirements.AnyAsync(r => r.NpcTemplateId == 2805 && r.OptionId == 10864 && r.QuestId == 12702 && r.AfterFirstGoal,
				TestContext.Current.CancellationToken));
		}

		[Fact]
		public async Task Tina_TellMeAboutYourself_IsNotHerFarewell()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			const uint farewell = 0x72BB4640;
			Assert.False(await db.ConversationEdges.AnyAsync(e => e.OptionId == 2038 && e.ToNodeId == farewell, TestContext.Current.CancellationToken));
		}

		[Fact]
		public async Task Delia_OffersRabozsSeal_OnlyWhileTheWestWallStepIsActive()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;
			Assert.True(await db.ConversationOptionRequirements.AnyAsync(r => r.NpcTemplateId == 785 && r.OptionId == 2304 && r.QuestId == 10215, ct));
			Assert.True(await db.ConversationOptionWithdrawals.AnyAsync(w => w.NpcTemplateId == 785 && w.OptionId == 2304 && w.QuestId == 10215
				&& w.QuestState == QuestState.Completed, ct));
		}

		[Fact]
		public async Task Delia_OffersTheShirtsHandIn_OnlyWhileItsStepIsActive()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;
			Assert.True(await db.ConversationOptionRequirements.AnyAsync(r => r.NpcTemplateId == 785 && r.OptionId == 2307 && r.QuestId == 10216, ct));
			Assert.True(await db.ConversationOptionWithdrawals.AnyAsync(w => w.NpcTemplateId == 785 && w.OptionId == 2307 && w.QuestId == 10216
				&& w.QuestState == QuestState.Completed, ct));
		}

		[Fact]
		public async Task Padraig_WithdrawsThePrisonRevengeOffer_OnceItIsTaken()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;
			foreach (var state in new[] { QuestState.Active, QuestState.Completed })
				Assert.True(await db.ConversationOptionWithdrawals.AnyAsync(w => w.NpcTemplateId == 8301 && w.OptionId == 10414 && w.QuestId == 12945
					&& w.QuestState == state, ct), $"{state}");
		}

		[Theory]
		[InlineData(816u, 1157u, 10163u)]
		[InlineData(2757u, 1161u, 10289u)]
		public async Task ALegendaryTurachStep_IsOfferedOnlyWhileActive(uint npcTemplate, uint option, uint quest)
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;
			Assert.True(await db.ConversationOptionRequirements.AnyAsync(r => r.NpcTemplateId == npcTemplate && r.OptionId == option && r.QuestId == quest, ct));
			Assert.True(await db.ConversationOptionWithdrawals.AnyAsync(w => w.NpcTemplateId == npcTemplate && w.OptionId == option && w.QuestId == quest
				&& w.QuestState == QuestState.Completed, ct));
		}

		[Fact]
		public async Task Blacksmith_WithdrawsTheDeadMensToolsPitch_OnceItIsDone()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			Assert.True(await db.ConversationOptionWithdrawals.AnyAsync(w => w.NpcTemplateId == 9707 && w.OptionId == 14649 && w.QuestId == 14020
				&& w.QuestState == QuestState.Completed, TestContext.Current.CancellationToken));
		}

		[Fact]
		public async Task UlricsMansion_OpensOnlyForItsQuest()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;
			Assert.True(await db.WorldObjects.AnyAsync(o => o.DestinationMapId == 4555 && o.QuestEntryOnly, ct));
			Assert.True(await db.QuestGoalDefinitions.AnyAsync(g => g.QuestDefinitionId == 11901 && g.MapId == 4555, ct));
		}

		[Theory]
		[InlineData(4015u)]
		[InlineData(4557u)]
		public async Task QuestInstanceDoor_OpensOnlyDuringAQuestInside(uint destinationMapId)
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;
			Assert.True(await db.WorldObjects.AnyAsync(o => o.DestinationMapId == destinationMapId, ct));
			Assert.False(await db.WorldObjects.AnyAsync(o => o.DestinationMapId == destinationMapId && !o.QuestEntryOnly, ct));
		}

		[Fact]
		public async Task AbandonedWarehouse_OpensWithoutAQuest()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			Assert.True(await db.WorldObjects.AnyAsync(o => o.DestinationMapId == 4579 && o.EntryAfterQuestId == null && !o.QuestEntryOnly,
				TestContext.Current.CancellationToken));
		}

		// A world object's display reference is the name the client shows, and one reference is one string, so the objects
		// that share a reference share a display text. An object a harvest added without `rdb-world-object-names` after it
		// shows here as a reference with a text on some rows and none on others.
		[Fact]
		public async Task ObjectsSharingADisplayReference_ShareADisplayText()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var rows = await db.WorldObjects.AsNoTracking()
				.Where(o => o.DisplayKind == InnerElementKind.RemoteFormat && o.DisplayId != null)
				.Select(o => new { o.DisplayCategory, o.DisplayId, o.DisplayText })
				.ToListAsync(TestContext.Current.CancellationToken);

			Assert.Contains(rows, o => o.DisplayText == "Kaphil Bloom");
			Assert.Empty(rows.GroupBy(o => (o.DisplayCategory, o.DisplayId))
				.Where(g => g.Select(o => o.DisplayText).Distinct().Count() > 1)
				.Select(g => $"{g.Key.DisplayCategory}:{g.Key.DisplayId} {string.Join(" / ", g.Select(o => o.DisplayText).Distinct())}"));
		}

		// The wire's name field is the captured one, however unlike the display text it reads.
		[Fact]
		public async Task AWorldObjectsDisplayText_IsNeverSent()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var rows = await db.WorldObjects.AsNoTracking()
				.Where(o => o.DisplayText != null && o.DisplayText != o.Name)
				.ToListAsync(TestContext.Current.CancellationToken);

			Assert.NotEmpty(rows);
			Assert.All(rows, o => Assert.Equal(o.Name, WorldObjectColumns.ToMessage(o).Name));
		}

		// A spawn that carries a guild is a guild city's or battlekeep's staff: it exists only while a guild owns the
		// site, so it is never static zone content, whatever capture streamed it.
		[Fact]
		public async Task NoSpawn_BelongsToAGuild()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			Assert.Empty(await db.NpcSpawns.Where(s => s.GuildId != null).Select(s => s.Id).ToListAsync(TestContext.Current.CancellationToken));
		}

		// Si-Khu arrives in the Thirsty Dog with "Letter to the King I" (12562) and stays (NpcSpawn.ShowFromQuestId). For a
		// priest he also lies in the Mitra temple from "Ninus the Priest" (11367) on, where "The Poisoned" (11374) gives him
		// the bloodroot: a level 6-13 bear shaman capture streams him there during both and after them.
		[Fact]
		public async Task SiKhu_ArrivesWithLetterToTheKing()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));

			var gates = await db.NpcSpawns.Where(s => s.NpcTemplate.Name == "Si-Khu").Select(s => new { InTheInn = s.PositionX < 100, s.ShowFromQuestId })
				.ToListAsync(TestContext.Current.CancellationToken);

			Assert.Equal(12562u, Assert.Single(gates, g => g.InTheInn).ShowFromQuestId);
			Assert.Equal(11367u, Assert.Single(gates, g => !g.InTheInn).ShowFromQuestId);
		}

		[Fact]
		public async Task TheTraitorsAlleyScene_IsStagedForTheTraitor()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var alley = await db.NpcSpawns
				.Where(s => s.MapId == 4022 && s.PositionX > 950 && s.PositionX < 995 && s.PositionZ > 630 && s.PositionZ < 690)
				.Select(s => new { s.NpcTemplate.Name, s.ShowWhileQuestId, s.ShowFromQuestId }).ToListAsync(ct);

			var meeting = alley.Where(s => s.Name is "Ulric" or "Quesado" or "Quesado's Bodyguard").ToList();
			Assert.Equal(9, meeting.Count);
			Assert.All(meeting, s => Assert.Equal(11179u, s.ShowWhileQuestId));

			var guards = alley.Where(s => s.Name == "Red Hand Guard").ToList();
			Assert.Equal(4, guards.Count);
			Assert.All(guards, s =>
			{
				Assert.Null(s.ShowWhileQuestId);
				Assert.Equal(11179u, s.ShowFromQuestId);
			});
		}

		[Fact]
		public async Task UlricsWalk_IsStagedForTheScroll()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var walk = await db.NpcSpawns.Where(s => s.MapId == 4022 && (s.NpcTemplateId == 9746 || s.NpcTemplateId == 12792)
			                                         && s.PositionX > 1005 && s.PositionX < 1025 && s.PositionZ > 640 && s.PositionZ < 660)
				.Select(s => new { s.NpcTemplateId, s.ShowWhileQuestId }).ToListAsync(ct);

			Assert.Equal([9746u, 12792u, 12792u], walk.Select(s => s.NpcTemplateId).Order());
			Assert.All(walk, s => Assert.Equal(12540u, s.ShowWhileQuestId));
			Assert.True(await db.NpcFollowPairs.AnyAsync(p => p.FollowerTemplateId == 12792 && p.LeaderTemplateId == 9746, ct));
			var ulric = await db.NpcSpawns.Where(s => s.MapId == 4022 && s.NpcTemplateId == 9746).Select(s => s.Id).SingleAsync(ct);
			Assert.True(await db.PatrolNodes.AnyAsync(n => n.NpcSpawnId == ulric, ct), "Ulric's walk lost its route");
		}

		[Fact]
		public async Task ValeriasRevealAndKirasCrypt_AreStagedForTheirQuests()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var valeria = await db.NpcSpawns.Where(s => s.MapId == 4022 && s.NpcTemplateId == 5299)
				.Select(s => new { s.ShowWhileQuestId, s.ShowFromQuestId }).SingleAsync(ct);
			Assert.Null(valeria.ShowWhileQuestId);
			Assert.Equal(11906u, valeria.ShowFromQuestId);

			var crypt = await db.NpcSpawns.Where(s => s.MapId == 4565 && (s.NpcTemplateId == 5101 || s.NpcTemplateId == 5102))
				.Select(s => s.ShowWhileQuestId).ToListAsync(ct);
			Assert.Equal(2, crypt.Count);
			Assert.All(crypt, q => Assert.Equal(10223u, q));
		}

		[Fact]
		public async Task FindGoals_AreTypedSelectNpc()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var finds = await db.QuestGoalDefinitions.Where(g => g.Separator == (uint)QuestGoalKind.FindNpc).ToListAsync(ct);
			Assert.True(finds.Count >= 3, $"only {finds.Count} find goals in the seed; quest 12943 carries 3.");

			Assert.All(finds, g =>
			{
				Assert.Equal(QuestGoalType.SelectNpc, g.GoalType);
				Assert.NotNull(QuestProgress.TargetTemplateOf(g));
			});
		}

		[Fact]
		public async Task TheParanoiaGuards_StandOnlyWhileTheQuestIsActive()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var docks = await db.NpcSpawns.Where(s => s.MapId == 4022 && (s.NpcTemplateId == 11419 || s.NpcTemplateId == 9548 || s.NpcTemplateId == 8289 ||
			                                                             (s.NpcTemplateId == 12792 && s.PositionX > 1060)))
				.Select(s => new { s.Id, s.ShowWhileQuestId })
				.ToListAsync(TestContext.Current.CancellationToken);

			Assert.Equal(13, docks.Count);
			Assert.All(docks, s => Assert.Equal(11176u, s.ShowWhileQuestId));
		}

		[Theory]
		[InlineData(14101u, new uint[] { 29193, 29194, 29196 })] // The Smuggler
		[InlineData(14498u, new uint[] { 31022, 31023 })] // Proxima
		[InlineData(7370u, new uint[] { 10756, 11000, 11002 })] // Gormley
		[InlineData(12386u, new uint[] { 25354, 25355, 25356 })] // Borcha
		[InlineData(9512u, new uint[] { 12982, 12983 })] // Arrun of Lacheish
		[InlineData(12236u, new uint[] { 23640, 23641, 23642 })] // Halen van Dummy
		[InlineData(11072u, new uint[] { 22628, 22631, 22632 })] // Viltren Al'mackra
		[InlineData(18877u, new uint[] { 48352, 48353, 48354 })] // Caravan Master
		public async Task ADrawingNpc_RotatesOnlyAmongTheLinesItWasSeenDrawing(uint npc, uint[] drawn)
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			Assert.True(await db.RotatingGreetings.AnyAsync(r => r.NpcTemplateId == npc, ct));
			var greetings = await db.ConversationEntries.Where(e => e.NpcTemplateId == npc && e.Trigger == ConversationTrigger.Talk)
				.Join(db.ConversationNodes, e => e.NodeId, n => n.Id, (e, n) => n.ContentKey).ToListAsync(ct);
			var lines = greetings.Select(k => k.Split(',').First(p => p.StartsWith("50002:", System.StringComparison.Ordinal))).Distinct().Order().ToArray();
			Assert.Equal(drawn.Select(l => $"50002:{l}").Order().ToArray(), lines);
		}

		// A goal is met at the NPC its marker points at: of several NPCs sharing a name, the one standing on the goal's map.
		// "Slaying Ulric" (11901) marks the Ulric asleep in the mansion (4555), not the one of the Noble District alley.
		[Fact]
		public async Task AGoalsTarget_StandsOnTheGoalsMap_WhenANamesakeDoes()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;
			var spawns = (await db.NpcSpawns.Select(s => new { s.NpcTemplateId, s.NpcTemplate.Name, s.MapId }).Distinct().ToListAsync(ct));
			var names = spawns.ToLookup(s => s.NpcTemplateId, s => s.Name);
			var goals = await db.QuestGoalDefinitions.Where(g => g.TargetTemplateId != null && g.MapId != null).Select(g => new { g.GoalId, g.TargetTemplateId, g.MapId }).ToListAsync(ct);

			var astray = goals.Where(g => !spawns.Any(s => s.NpcTemplateId == g.TargetTemplateId && s.MapId == g.MapId) &&
				spawns.Any(s => s.MapId == g.MapId && s.NpcTemplateId != g.TargetTemplateId && names[g.TargetTemplateId!.Value].Contains(s.Name))).Select(g => g.GoalId);

			Assert.Empty(astray);
		}

		[Fact]
		public async Task EveryAmbush_HasExactlyOneTrigger()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ambushes = await db.NpcAmbushes.ToListAsync(TestContext.Current.CancellationToken);

			Assert.NotEmpty(ambushes);
			Assert.All(ambushes, a =>
			{
				Assert.Equal(a.QuestDefinitionId == null, a.GoalId == null);
				Assert.True(a.GoalId != null ^ a.TriggerWorldObjectId != null, $"ambush of type {a.NpcTemplateId} on map {a.MapId} has {(a.GoalId == null ? "no" : "two")} triggers");
			});
		}

		[Fact]
		public async Task TheStrongGate_SpawnsClosed_AndSpringsTapah()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var gate = await db.WorldObjects.SingleAsync(o => o.MapId == 4025 && o.Name == "Strong Gate", ct);
			Assert.Equal("object_closed", gate.GeometryName);
			Assert.NotEqual(0u, gate.Kdtree);
			Assert.Equal(1.0f, gate.OpeningSeconds);
			Assert.Equal(955f, gate.OpenSeconds);

			var ambush = await db.NpcAmbushes.SingleAsync(a => a.TriggerWorldObjectId == gate.Id, ct);
			Assert.Equal(9745u, ambush.NpcTemplateId);
			Assert.Equal(349.8f, ambush.SpotX!.Value, 0.1f);
			Assert.Equal(151.2f, ambush.SpotZ!.Value, 0.1f);

			var standing = await db.NpcSpawns.Where(s => s.MapId == 4025 && s.NpcTemplateId == 9745).Select(s => new { s.PositionX, s.PositionZ }).ToListAsync(ct);
			Assert.Single(standing);
			Assert.False(ambush.Covers(4025, 9745, standing[0].PositionX, standing[0].PositionZ));
		}

		// The night Casilda (11860) has one placement, in the Thirsty Dog, for "Blood of a Whore" through "For the King":
		// a level 20-21 barbarian capture streams her there (frame 88400) in her dress, with her own face and hair.
		[Fact]
		public async Task TheNightCasilda_StandsDressedInTheTavern_ForHerQuestOnly()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var casilda = await db.NpcSpawns.Include(s => s.Equipment).Include(s => s.Morphs).SingleAsync(s => s.NpcTemplateId == 11860, ct);
			Assert.Equal(4022u, casilda.MapId);
			Assert.Equal(65.27f, casilda.PositionX, 0.1f);
			Assert.Equal(12795u, casilda.ShowFromQuestId);
			Assert.Equal(12564u, casilda.ShowWhileQuestId);
			Assert.Equal(3, casilda.Equipment.Count);
			Assert.Equal(15, casilda.Morphs.Count);
		}

		// Each of the five steps of "A Fiendish Creation" (15017) puts its own body part on the Altar of Havoc, and the
		// quest's text sends the player to the Preservers for them.
		[Fact]
		public async Task EachPartOfTheFiendishCreation_NeedsItsOwnItem_DroppedByThePreservers()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var steps = await db.QuestGoalDefinitions.Where(g => g.QuestDefinitionId == 15017).OrderBy(g => g.Phase).Select(g => g.QuestItemId).ToListAsync(ct);
			Assert.Equal([3819936u, 3819937u, 3819935u, 3819934u, 3819941u], steps);

			foreach (var part in steps)
				Assert.True(await db.NpcQuestDrops.AnyAsync(d => d.ItemTemplateId == part && d.NpcTemplate.Name == "Preserver", ct), $"no Preserver drops {part}");
		}

		// A placement flagged as wearing equipment has rows for it: without them the client draws the bare body.
		[Fact]
		public async Task EveryPlacementThatWearsEquipment_HasIt()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var bare = await db.NpcSpawns.Where(s => s.HasEquipment && !s.Equipment.Any())
				.Select(s => $"{s.NpcTemplate.Name} ({s.Id}) on map {s.MapId}").ToListAsync(TestContext.Current.CancellationToken);

			Assert.True(bare.Count == 0, "undressed placements: " + string.Join(", ", bare));
		}
	}
}
