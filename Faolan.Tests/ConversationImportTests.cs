using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Importer.Captures;
using Faolan.Importer.Extractors;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Faolan.Tests
{
	// The conversation import writing the folded graph, against a real database: the screens, the branches
	// between them, the roots that open them, and the delete order that lets a rebuild reuse the same derived keys.
	//
	// ConversationGraphTests pins the fold itself; this pins that what the fold produced survives the round-trip -
	// including the FK shape, which is where an edge naming two nodes is easy to get wrong.
	//
	// The fold is a global partition over every harvested walk, so a rebuild needs the whole corpus; the merge rule
	// ("the most complete capture of a screen wins") runs inside the fold. Appending to a graph whose corpus is gone
	// is the separate insert-only path, pinned by the An*Append* tests below.
	public class ConversationImportTests
	{
		private const uint QuestLineId = 241;
		private const uint GrantedQuestId = 13479;
		private const uint MapId = 4010;
		private const uint OtherMapId = 4020;
		private const uint TypeId = 42008;

		// Casilda's real NPC template - the screen's identity, and a real FK, so the row has to exist.
		private const uint NpcTemplate = 9411;

		[Fact]
		public async Task TheFoldedGraphSurvivesTheRoundTrip()
		{
			await WithDatabase(async db =>
			{
				var result = await ConversationImportOps.ImportConversations(db, [Walk(""), Walk("0", grant: GrantedQuestId)]);

				Assert.Equal(2, result.Nodes);
				Assert.Equal(1, result.Edges);
				Assert.Equal(1, result.Entries);

				var root = await db.ConversationEntries.SingleAsync(TestContext.Current.CancellationToken);
				Assert.Equal(ConversationTrigger.Talk, root.Trigger);
				Assert.Equal("Casilda", root.NpcName);

				// The branch leaves the root's screen, is named by the captured option's own LDB id, and carries the
				// grant - none of which is a property of the screen it lands on.
				var edge = await db.ConversationEdges.SingleAsync(TestContext.Current.CancellationToken);
				Assert.Equal(root.NodeId, edge.FromNodeId);
				Assert.NotEqual(root.NodeId, edge.ToNodeId);
				Assert.Equal(GrantedQuestId, edge.GrantQuestId);
			});
		}

		// A rebuild reuses the very same derived ids, so it must drop the wiring before the screens: an edge names two
		// nodes and the inbound end deliberately does not cascade, so deleting a screen underneath a live edge is a
		// foreign-key violation rather than a silent orphan.
		[Fact]
		public async Task ARebuildOverTheSameCorpusIsIdempotent()
		{
			await WithDatabase(async db =>
			{
				await ConversationImportOps.ImportConversations(db, [Walk(""), Walk("0")]);
				var before = await db.ConversationNodes.Select(n => n.Id).OrderBy(i => i).ToListAsync(TestContext.Current.CancellationToken);

				await ConversationImportOps.ImportConversations(db, [Walk(""), Walk("0")]);

				Assert.Equal(before, await db.ConversationNodes.Select(n => n.Id).OrderBy(i => i).ToListAsync(TestContext.Current.CancellationToken));
				Assert.Equal(1, await db.ConversationEdges.CountAsync(TestContext.Current.CancellationToken));
			});
		}

		// The rebuild is what the corpus says: a screen the new set does not produce goes, together with the branch
		// that reached it.
		[Fact]
		public async Task ARebuildDropsWhatTheCorpusNoLongerProduces()
		{
			await WithDatabase(async db =>
			{
				await ConversationImportOps.ImportConversations(db, [Walk(""), Walk("0")]);
				await ConversationImportOps.ImportConversations(db, [Walk("")]);

				Assert.Equal(1, await db.ConversationNodes.CountAsync(TestContext.Current.CancellationToken));
				Assert.Equal(0, await db.ConversationEdges.CountAsync(TestContext.Current.CancellationToken));
			});
		}

		// Appending is how a database whose corpus is gone takes a new capture: the stored screen keeps its row and its
		// id, and the new capture adds the screen and the branch it reached. The ids are the ones a full rebuild over
		// both would write, which is what keeps faolan.sql from churning when the corpus does come back.
		[Fact]
		public async Task AnAppendAddsWhatARebuildOverBothWouldWrite()
		{
			var rebuilt = await GraphIdsAfter(db => ConversationImportOps.ImportConversations(db, [Walk(""), Walk("0")]));
			var appended = await GraphIdsAfter(async db =>
			{
				await ConversationImportOps.ImportConversations(db, [Walk("")]);
				var result = await ConversationImportOps.AppendConversations(db, [Walk(""), Walk("0")]);

				Assert.Equal(1, result.Nodes);
				Assert.Equal(1, result.Edges);
				Assert.Equal(0, result.Entries);
			});

			Assert.Equal(rebuilt, appended);
		}

		// An append never deletes: a screen the new captures do not hold is a screen they did not reach, not one that
		// stopped being true.
		[Fact]
		public async Task AnAppendDeletesNothing()
		{
			await WithDatabase(async db =>
			{
				await ConversationImportOps.ImportConversations(db, [Walk(""), Walk("0")]);
				var result = await ConversationImportOps.AppendConversations(db, [Walk("")]);

				Assert.Equal(0, result.Nodes);
				Assert.Equal(2, await db.ConversationNodes.CountAsync(TestContext.Current.CancellationToken));
				Assert.Equal(1, await db.ConversationEdges.CountAsync(TestContext.Current.CancellationToken));
				Assert.Equal(1, await db.ConversationEntries.CountAsync(TestContext.Current.CancellationToken));
			});
		}

		// A root harvested before its map was recorded answers a click on every map. Captured again on a map, it moves
		// there: the append does not add the mapped root beside the stored map-less copy.
		[Fact]
		public async Task AnAppendMovesAStoredMaplessRootOntoTheMapItIsCapturedOn()
		{
			await WithDatabase(async db =>
			{
				await ConversationImportOps.ImportConversations(db, [Walk("")]);
				Assert.Null((await db.ConversationEntries.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).MapId);

				var result = await ConversationImportOps.AppendConversations(db, [Walk("") with { MapId = MapId }]);

				var root = await db.ConversationEntries.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
				Assert.Equal(MapId, root.MapId);
				Assert.Equal(root.ComputeId(), root.Id);
				Assert.Equal(1, result.Entries);
				Assert.Contains(result.Report, l => l.Contains("map-less root(s) replaced"));
			});
		}

		// A map-less root whose twin (same NPC, trigger, gate and screen) stands on every map the NPC does adds nothing
		// anywhere, even for an NPC on one map; a map-less root with another gate is another greeting and stays.
		[Fact]
		public async Task PlacingMaplessRoots_DropsACopyItsMappedTwinsCover_AndKeepsAnotherGate()
		{
			await WithDatabase(async db =>
			{
				await ConversationImportOps.ImportConversations(db, [Walk("")]);
				var node = (await db.ConversationEntries.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).NodeId;
				db.NpcSpawns.Add(new NpcSpawn { Id = NpcSpawn.ComputeId(MapId, 0, 0, 0, null), MapId = MapId, NpcTemplateId = NpcTemplate });
				var twin = new ConversationEntry { NpcName = "Casilda", NpcTemplateId = NpcTemplate, Trigger = ConversationTrigger.Talk, MapId = MapId, NodeId = node };
				var repeat = new ConversationEntry { NpcName = "Casilda", NpcTemplateId = NpcTemplate, Trigger = ConversationTrigger.Talk, RepeatGreeting = true, NodeId = node };
				twin.Id = twin.ComputeId();
				repeat.Id = repeat.ComputeId();
				db.ConversationEntries.AddRange(twin, repeat);
				await db.SaveChangesAsync(TestContext.Current.CancellationToken);

				var (placed, duplicates, left) = await ConversationImportOps.PlaceMaplessRoots(db);

				Assert.Equal((0, 1, 0), (placed, duplicates, left));
				var roots = await db.ConversationEntries.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken);
				Assert.Equal(2, roots.Count);
				Assert.Contains(roots, r => r is { MapId: MapId, RepeatGreeting: null });
				Assert.Contains(roots, r => r is { MapId: null, RepeatGreeting: true });
			});
		}

		// A group already holding two variants was numbered against walks this harvest may not have, so neither the
		// screen nor the wiring touching it can be matched - the append leaves the whole group, and its branches, alone.
		[Fact]
		public async Task AnAppendSkipsAGroupWithMoreThanOneVariant()
		{
			await WithDatabase(async db =>
			{
				await ConversationImportOps.ImportConversations(db, [Walk("")]);
				var root = await db.ConversationNodes.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
				db.ConversationNodes.Add(new ConversationNode
				{
					NpcName = root.NpcName,
					NpcTemplateId = root.NpcTemplateId,
					ContentKey = root.ContentKey,
					Discriminator = 1
				});
				await db.SaveChangesAsync(TestContext.Current.CancellationToken);

				var result = await ConversationImportOps.AppendConversations(db, [Walk(""), Walk("0")]);

				Assert.Equal(1, result.Nodes); // the child, which is in a group of its own
				Assert.Equal(0, result.Edges); // the branch leaves the ambiguous root
				Assert.Contains(result.Report, l => l.Contains("more than one variant"));
			});
		}

		// A capture taken before the map was recorded harvests a map-less root. For an NPC standing on two maps whose
		// screen a root on one of them already opens, PlaceMaplessRoots drops that root as a copy, so the append keys it
		// on that map before inserting it: inserted map-less, the root came back on every run and was dropped again.
		[Fact]
		public async Task AnAppendKeysAMaplessRootOnTheMapItsScreenIsOpenedOn()
		{
			await WithDatabase(async db =>
			{
				var ct = TestContext.Current.CancellationToken;
				await StandOnTwoMaps(db);
				await ConversationImportOps.ImportConversations(db, [Walk("") with { MapId = MapId }, Walk("0") with { MapId = MapId }]);
				var stored = await db.ConversationEntries.AsNoTracking().Select(e => e.Id).SingleAsync(ct);

				for (var run = 0; run < 2; run++)
				{
					var result = await ConversationImportOps.AppendConversations(db, [Walk(""), Walk("0")]);
					var (placed, duplicates, _) = await ConversationImportOps.PlaceMaplessRoots(db);

					Assert.Equal(0, result.Entries);
					Assert.Equal((0, 0), (placed, duplicates));
					Assert.Equal(stored, await db.ConversationEntries.AsNoTracking().Select(e => e.Id).SingleAsync(ct));
				}
			});
		}

		// The same within one harvest: a capture with the map and one without both reach the screen, and the append keeps
		// the root on the map alone, whichever order the fold lists them in.
		[Fact]
		public async Task AnAppendOfAMappedAndAMaplessCaptureOfOneRootStoresTheMappedOne()
		{
			await WithDatabase(async db =>
			{
				var ct = TestContext.Current.CancellationToken;
				await StandOnTwoMaps(db);

				var result = await ConversationImportOps.AppendConversations(db, [Walk(""), Walk("") with { MapId = MapId }]);
				var (_, duplicates, _) = await ConversationImportOps.PlaceMaplessRoots(db);

				Assert.Equal(1, result.Entries);
				Assert.Equal(0, duplicates);
				Assert.Equal(MapId, await db.ConversationEntries.AsNoTracking().Select(e => e.MapId).SingleAsync(ct));
			});
		}

		// One capture can reach a screen twice and leave it by two different answers' screens, as a quest abandoned and
		// taken again does. The database holds nothing of that screen, so there is no numbering to disagree with, and
		// leaving it out would lose the screen and the branches off it.
		[Fact]
		public async Task AnAppendTakesANewScreenHarvestedInTwoVariants()
		{
			await WithDatabase(async db =>
			{
				var second = new ConversationWalk(TypeId, "1>0", 0x4DEE9, [Packet(KnubotCodecTestData.AppendTextBody)], "Casilda", NpcTemplate);
				var result = await ConversationImportOps.AppendConversations(db, [Walk(""), Walk("0"), Walk("1") with { Packets = Walk("").Packets }, second]);

				var nodes = await db.ConversationNodes.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken);
				Assert.Contains(nodes, n => n.Discriminator == 1); // the two variants are there
				Assert.Equal(4, result.Nodes);
				Assert.DoesNotContain(result.Report, l => l.Contains("more than one variant"));
			});
		}

		// A branch gated on the player's archetype was authored: the harvest never states the gate, so the same branch
		// comes back under its ungated id. Adding it would open the archetype's answer to everyone.
		[Fact]
		public async Task AnAppendLeavesAPlayerGatedBranchAlone()
		{
			await WithDatabase(async db =>
			{
				await ConversationImportOps.ImportConversations(db, [Walk(""), Walk("0")]);
				var edge = await db.ConversationEdges.SingleAsync(TestContext.Current.CancellationToken);
				db.ConversationEdges.Remove(edge);
				await db.SaveChangesAsync(TestContext.Current.CancellationToken);
				edge.ConditionArchetype = ConanArchetype.Priest;
				edge.Id = edge.ComputeId();
				db.ConversationEdges.Add(edge);
				await db.SaveChangesAsync(TestContext.Current.CancellationToken);

				var result = await ConversationImportOps.AppendConversations(db, [Walk(""), Walk("0")]);

				Assert.Equal(0, result.Edges);
				Assert.Equal(ConanArchetype.Priest, (await db.ConversationEdges.SingleAsync(TestContext.Current.CancellationToken)).ConditionArchetype);
				Assert.Contains(result.Report, l => l.Contains("race, archetype or sex"));
			});
		}

		// Every shipped node's id must be the function of its own columns - the same contract DatabaseConventionTests
		// enforces over faolan.db, checked here on a freshly written graph so a broken ComputeId fails at the import
		// rather than at the next full harvest.
		[Fact]
		public async Task EveryWrittenRowAgreesWithItsDerivedKey()
		{
			await WithDatabase(async db =>
			{
				await ConversationImportOps.ImportConversations(db, [Walk(""), Walk("0")]);

				foreach (var n in await db.ConversationNodes.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken))
					Assert.Equal(n.ComputeId(), n.Id);
				foreach (var e in await db.ConversationEdges.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken))
					Assert.Equal(e.ComputeId(), e.Id);
				foreach (var e in await db.ConversationEntries.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken))
					Assert.Equal(e.ComputeId(), e.Id);
			});
		}

		// One harvested walk. The root is a spoken line plus the captured answer list, which is what names the branch out
		// of it; the child is a terminal close, so the two screens differ in content and stay two nodes (identical
		// content would - correctly - fold into one). Real captured records: the importer rejects a packet it cannot
		// decode and rebuild byte-for-byte, so a synthetic blob would not survive the import.
		private static ConversationWalk Walk(string answerPath, uint grant = 0)
		{
			return new ConversationWalk(TypeId, answerPath, 0x4DEE9, answerPath.Length == 0
				? [Packet(KnubotCodecTestData.AppendTextBody), Packet(KnubotCodecTestData.AnswerListBody)]
				: [Packet(KnubotCodecTestData.CloseChatWindowBody)], "Casilda", NpcTemplate, GrantQuestId: grant);
		}

		// A captured record wrapped in the carrier the decoder scans by offset (12-byte frame head + an empty rpcHeader).
		private static byte[] Packet(string recordHex)
		{
			var record = Convert.FromHexString(recordHex);
			var packet = new byte[12 + record.Length];
			packet.WriteU32Be(8, 0); // rpcHeader length
			Buffer.BlockCopy(record, 0, packet, 12, record.Length);
			return packet;
		}

		// Casilda placed on this test's map and on a second one, so her map-less roots are the ones PlaceMaplessRoots places.
		private static async Task StandOnTwoMaps(DatabaseContext db)
		{
			db.Maps.Add(new Map
			{
				Id = OtherMapId,
				Name = "Tortage Night"
			});
			foreach (var map in new[] { MapId, OtherMapId })
				db.NpcSpawns.Add(new NpcSpawn
				{
					Id = NpcSpawn.ComputeId(map, 100, 0, 100, null),
					MapId = map,
					NpcTemplateId = NpcTemplate,
					PositionX = 100,
					PositionZ = 100
				});
			await db.SaveChangesAsync(TestContext.Current.CancellationToken);
			db.ChangeTracker.Clear();
		}

		private static async Task<string> GraphIdsAfter(Func<DatabaseContext, Task> import)
		{
			var ids = "";
			await WithDatabase(async db =>
			{
				await import(db);
				var ct = TestContext.Current.CancellationToken;
				var nodes = await db.ConversationNodes.Select(n => n.Id).OrderBy(i => i).ToListAsync(ct);
				var edges = await db.ConversationEdges.Select(e => e.Id).OrderBy(i => i).ToListAsync(ct);
				var entries = await db.ConversationEntries.Select(e => e.Id).OrderBy(i => i).ToListAsync(ct);
				ids = $"nodes {string.Join(",", nodes)} edges {string.Join(",", edges)} entries {string.Join(",", entries)}";
			});
			return ids;
		}

		private static async Task WithDatabase(Func<DatabaseContext, Task> body)
		{
			var path = Path.Combine(Path.GetTempPath(), $"faolan-convgraph-{Guid.NewGuid():N}.db");
			try
			{
				await using var db = new DatabaseContext(TestDb.Options(path));
				await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);

				// GrantQuestId is a real FK, and a QuestDefinition FKs its area and map in turn - so the grant a branch
				// carries needs that whole chain present before it can be referenced. The NPC template is a non-null FK
				// on both the node and the root, so it joins that set.
				db.Maps.Add(new Map
				{
					Id = MapId,
					Name = "Tortage Island"
				});
				db.NpcTemplates.Add(new NpcTemplate
				{
					TemplateId = NpcTemplate,
					Name = "Casilda"
				});
				db.QuestLines.Add(new QuestLine
				{
					QuestLineId = QuestLineId
				});
				db.QuestDefinitions.Add(new QuestDefinition
				{
					QuestId = GrantedQuestId,
					QuestLineId = QuestLineId,
					MapId = MapId
				});
				await db.SaveChangesAsync(TestContext.Current.CancellationToken);
				await body(db);
			}
			finally
			{
				TestDb.Delete(path);
			}
		}
	}
}
