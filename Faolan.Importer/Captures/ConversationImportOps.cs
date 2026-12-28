using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Tables;
using Faolan.Core.Network.Codecs.Dialogue;
using Faolan.Importer.Extractors;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Importer.Captures
{
	/// <summary>
	///     Capture-import orchestration for NPC conversations, driven by the modules (Faolan.Importer.Modules): the
	///     content-addressed dialogue graph fold, sitting above the per-subsystem extractors.
	/// </summary>
	public static class ConversationImportOps
	{
		/// <summary>
		///     Rebuilds the dialogue graph from the whole corpus: the harvested walks are columnized here, folded into
		///     content-addressed nodes plus explicit edges by <see cref="ConversationGraph" />, and written whole.
		/// </summary>
		/// <remarks>
		///     Whole-corpus only. The fold is a global partition over every walk - which screens merge, and which need a
		///     Discriminator, is decided by comparing them against each other - so folding one capture against a
		///     database that no longer remembers the walks it came from cannot reproduce the same classification. The
		///     merge rule "the most complete capture of a screen wins" is applied inside the fold, across all captures
		///     at once. Adding captures to a graph whose corpus is not at hand is <see cref="AppendConversations" />.
		///     A row marked Verified is hand-reviewed and survives untouched unless <paramref name="force" />. That is
		///     what makes "import the bulk, correct the tail by hand" a workflow. Edges and entries always rebuild: they
		///     are wiring between screens, not content, and half a rebuilt graph is not a graph.
		/// </remarks>
		public static async Task<ConversationImportResult> ImportConversations(DatabaseContext db, List<ConversationWalk> conversations, bool force = false)
		{
			ArgumentNullException.ThrowIfNull(conversations);

			var verified = force
				? []
				: (await db.ConversationNodes.Where(n => n.Verified).Select(n => n.Id).ToListAsync()).ToHashSet();

			var (graph, knownQuests, knownObjects) = await FoldAsync(db, conversations);

			// TravelDestinations FK a node and do cascade, so the delete below takes them with it - and the nodes then
			// come straight back under the same derived ids, so nothing about the trip has stopped being true. Snapshot
			// them here and put them back after the rebuild.
			//
			// This matters because the two halves of that table have different sources: `travel-wiring` re-harvests
			// the captured trips right after this, but the `{teleportplayer}` directive trips come from
			// `rdb-dialogue-teleports`, which is opt-in and needs an RdbDir, so a default run could not rebuild them.
			var travelBefore = await db.TravelDestinations.AsNoTracking().ToListAsync();

			// The rebuild drops the wiring before the screens: an edge names two nodes, and the model deliberately does
			// not cascade its inbound end (see DatabaseContext), so deleting a node underneath a live edge is a foreign
			// key violation rather than a silent orphan.
			await db.ConversationEntries.ExecuteDeleteAsync();
			await db.ConversationEdges.ExecuteDeleteAsync();
			await db.ConversationNodes.Where(n => force || !n.Verified).ExecuteDeleteAsync();

			// ExecuteDelete goes straight to the database and does not tell the change tracker, so anything this
			// context already holds would collide on the identity map when the same (derived) ids are re-added.
			db.ChangeTracker.Clear();

			var inserted = 0;
			foreach (var n in graph.Nodes)
			{
				if (verified.Contains(n.Id))
					continue; // hand-reviewed: the stored screen is the answer

				db.ConversationNodes.Add(new ConversationNode
				{
					Id = n.Id,
					NpcName = n.NpcName,
					ContentKey = n.ContentKey,
					Discriminator = n.Discriminator,
					NpcTemplateId = n.NpcTemplateId,
					Packets = n.Packets
				});
				inserted++;
			}

			await db.SaveChangesAsync();

			// The screens have to exist before anything can point at them, so the wiring is a second pass.
			var nodeIds = graph.Nodes.Select(n => n.Id).Concat(verified).ToHashSet();
			var edges = 0;
			foreach (var e in graph.Edges)
			{
				// A branch into or out of a screen that did not survive the fold is dangling wiring; dropping it is
				// what keeps the FK honest, and the count is reported rather than swallowed.
				if (!nodeIds.Contains(e.FromNodeId) || !nodeIds.Contains(e.ToNodeId))
					continue;

				db.ConversationEdges.Add(new ConversationEdge
				{
					Id = ConversationEdge.ComputeId(e.FromNodeId, e.OptionId, e.ConditionQuestId, e.ConditionQuestState),
					FromNodeId = e.FromNodeId,
					OptionId = e.OptionId,
					ToNodeId = e.ToNodeId,
					ConditionQuestId = e.ConditionQuestId,
					ConditionQuestState = e.ConditionQuestState,
					GrantQuestId = e.GrantQuestId is { } q && knownQuests.Contains(q)
						? q
						: null
				});
				edges++;
			}

			var entries = 0;
			foreach (var e in graph.Entries)
			{
				if (!nodeIds.Contains(e.NodeId))
					continue;

				db.ConversationEntries.Add(new ConversationEntry
				{
					Id = ConversationEntry.ComputeId(e.NpcTemplateId, e.Trigger, e.TriggerWorldObjectId, e.ConditionQuestId, e.ConditionQuestState, e.RequiresRepeatGreeting, e.MapId),
					NpcName = e.NpcName,
					NpcTemplateId = e.NpcTemplateId,
					Trigger = e.Trigger,
					TriggerWorldObjectId = e.TriggerWorldObjectId is { } w && knownObjects.Contains(w)
						? w
						: null,
					ConditionQuestId = e.ConditionQuestId,
					ConditionQuestState = e.ConditionQuestState,
					RepeatGreeting = e.RequiresRepeatGreeting,
					MapId = e.MapId,
					NodeId = e.NodeId
				});
				entries++;
			}

			await db.SaveChangesAsync();

			// Put the travel rows back on the screens that came back. Keyed by the node id, which is derived from the
			// screen's content - so a screen that still exists is the same screen, and the trip it sold is still the
			// trip it sells. A row whose screen did not survive the fold is genuinely dangling and is dropped,
			// counted, not silently swallowed.
			var travelRestored = 0;
			foreach (var t in travelBefore)
			{
				if (!nodeIds.Contains(t.FromNodeId))
					continue;

				db.TravelDestinations.Add(t);
				travelRestored++;
			}

			if (travelRestored > 0)
				await db.SaveChangesAsync();

			var travelLost = travelBefore.Count - travelRestored;
			if (travelLost > 0)
				graph.Report.Add($"{travelLost} travel destination(s) sat on a screen that did not survive the fold - dropped");

			var dropped = graph.Edges.Count - edges + (graph.Entries.Count - entries);
			if (dropped > 0)
				graph.Report.Add($"{dropped} edge(s)/entrie(s) point at a screen that did not survive the fold - dropped");

			return new ConversationImportResult(inserted, edges, entries, verified.Count, graph.Report);
		}

		/// <summary>
		///     Adds the dialogue a set of captures holds to a populated graph without changing a stored row:
		///     the walks are folded on their own, and each screen, branch and root is inserted only where its derived id
		///     is not stored yet.
		/// </summary>
		/// <remarks>
		///     This is the import for a database whose graph came from captures that are no longer at hand, where a
		///     whole-corpus rebuild would delete everything those captures produced.
		///     The fold is append-stable only because a node's id is <c>(template, contentKey, discriminator)</c> and
		///     the discriminator is the variant's index within its <c>(template, contentKey)</c> group. Folding a subset
		///     reproduces the corpus fold's ids exactly when every group it touches holds one variant on both sides. A
		///     group that holds several, in the harvest or in the database, can only be numbered against the walks that
		///     built it, so the whole group is skipped and reported, and only a full rebuild can add it.
		///     A disagreement this harvest cannot settle keeps the stored row: a branch or root whose id is stored with
		///     another target, or a screen whose new capture holds more packets than the stored one. Each is counted in
		///     the report, never applied, so a hand-verified row is never touched.
		///     The one stored row it replaces is a map-less root whose twin (same NPC, trigger, gate and screen) this
		///     harvest captured on a map: the map joins the derived id, so the root moves to the mapped id instead of a
		///     second row keeping the greeting live on every map.
		/// </remarks>
		public static async Task<ConversationImportResult> AppendConversations(DatabaseContext db, List<ConversationWalk> conversations)
		{
			ArgumentNullException.ThrowIfNull(conversations);

			var (graph, knownQuests, knownObjects) = await FoldAsync(db, conversations);

			var stored = await db.ConversationNodes.AsNoTracking()
				.Select(n => new
				{
					n.Id,
					n.NpcTemplateId,
					n.ContentKey,
					n.Discriminator,
					PacketCount = n.Packets.Count
				})
				.ToListAsync();
			var storedById = stored.ToDictionary(n => n.Id);

			// A group several variants share is numbered against the walks that built it, which this harvest may not
			// hold - so neither side's ids can be trusted to line up, and the group is left for a full rebuild. A group the
			// database holds nothing of has no numbering to line up with, so the harvest's own stands: skipping it would lose
			// the screen altogether, and with it a quest accepted twice in one capture, whose two goodbyes make two variants.
			var held = stored.Select(n => (n.NpcTemplateId, n.ContentKey)).ToHashSet();
			var ambiguous = stored.GroupBy(n => (n.NpcTemplateId, n.ContentKey))
				.Where(g => g.Count() > 1 || g.Any(n => n.Discriminator > 0))
				.Select(g => g.Key)
				.Concat(graph.Nodes.GroupBy(n => (n.NpcTemplateId, n.ContentKey))
					.Where(g => held.Contains(g.Key) && (g.Count() > 1 || g.Any(n => n.Discriminator > 0)))
					.Select(g => g.Key))
				.ToHashSet();

			// The branches and roots that touch such a group belong to whichever variant the walk was in, which the
			// group's own numbering is what tells apart - so they are skipped with it.
			var ambiguousIds = graph.Nodes.Where(n => ambiguous.Contains((n.NpcTemplateId, n.ContentKey))).Select(n => n.Id).ToHashSet();

			var inserted = 0;
			var skippedAmbiguous = 0;
			var richer = 0;
			var nodeIds = storedById.Keys.ToHashSet();
			foreach (var n in graph.Nodes)
			{
				if (ambiguous.Contains((n.NpcTemplateId, n.ContentKey)))
				{
					skippedAmbiguous++;
					continue;
				}

				if (storedById.TryGetValue(n.Id, out var existing))
				{
					if (n.Packets.Count > existing.PacketCount)
						richer++;
					continue;
				}

				db.ConversationNodes.Add(new ConversationNode
				{
					Id = n.Id,
					NpcName = n.NpcName,
					ContentKey = n.ContentKey,
					Discriminator = n.Discriminator,
					NpcTemplateId = n.NpcTemplateId,
					Packets = n.Packets
				});
				nodeIds.Add(n.Id);
				inserted++;
			}

			await db.SaveChangesAsync();

			var storedEdges = await db.ConversationEdges.AsNoTracking().ToDictionaryAsync(e => e.Id, e => e.ToNodeId);

			// A branch gated on the player's race, archetype or sex is authored: the harvest never states the gate, so the
			// same branch comes back from a capture under the ungated id and would sit beside it, open to everyone
			// (Nadini's "[MAGE]Glyphs on old parchment..." answer, 2948, is the Mage's only). Such a slot is left alone.
			var playerGated = (await db.ConversationEdges.AsNoTracking()
					.Where(e => e.ConditionArchetype != null || e.ConditionRace != null || e.ConditionSex != null)
					.Select(e => new { e.FromNodeId, e.OptionId, e.ConditionQuestId, e.ConditionQuestState })
					.ToListAsync())
				.Select(e => (e.FromNodeId, e.OptionId, e.ConditionQuestId, e.ConditionQuestState))
				.ToHashSet();
			var edges = 0;
			var edgeConflicts = 0;
			var edgesDangling = 0;
			var edgesPlayerGated = 0;
			var wiringAmbiguous = 0;
			foreach (var e in graph.Edges)
			{
				if (ambiguousIds.Contains(e.FromNodeId) || ambiguousIds.Contains(e.ToNodeId))
				{
					wiringAmbiguous++;
					continue;
				}

				if (!nodeIds.Contains(e.FromNodeId) || !nodeIds.Contains(e.ToNodeId))
				{
					edgesDangling++;
					continue;
				}

				var id = ConversationEdge.ComputeId(e.FromNodeId, e.OptionId, e.ConditionQuestId, e.ConditionQuestState);
				if (storedEdges.TryGetValue(id, out var storedTarget))
				{
					if (storedTarget != e.ToNodeId)
						edgeConflicts++;
					continue;
				}

				if (playerGated.Contains((e.FromNodeId, e.OptionId, e.ConditionQuestId, e.ConditionQuestState)))
				{
					edgesPlayerGated++;
					continue;
				}

				db.ConversationEdges.Add(new ConversationEdge
				{
					Id = id,
					FromNodeId = e.FromNodeId,
					OptionId = e.OptionId,
					ToNodeId = e.ToNodeId,
					ConditionQuestId = e.ConditionQuestId,
					ConditionQuestState = e.ConditionQuestState,
					GrantQuestId = e.GrantQuestId is { } q && knownQuests.Contains(q)
						? q
						: null
				});
				storedEdges[id] = e.ToNodeId;
				edges++;
			}

			var storedEntries = await db.ConversationEntries.AsNoTracking().ToDictionaryAsync(e => e.Id, e => e.NodeId);
			// A map-less root goes where PlaceMaplessRoots would put it, before it is keyed: placed after the insert, a root
			// whose mapped copy is stored is inserted and dropped again on every run. The roots on a map come first, so
			// a map-less one sees every mapped root this harvest adds, as PlaceMaplessRoots would.
			var placement = await MaplessRootPlacement.LoadAsync(db);
			var rootsOnAMap = await db.ConversationEntries.AsNoTracking().Where(e => e.MapId != null).ToListAsync();
			var keyOf = stored.ToDictionary(n => n.Id, n => n.ContentKey);
			foreach (var n in graph.Nodes)
				keyOf.TryAdd(n.Id, n.ContentKey);
			var entries = 0;
			var entryConflicts = 0;
			var fuller = new List<string>();
			var entriesDangling = 0;
			var rekeyed = 0;
			var placedOnAMap = 0;
			var twinCopies = 0;
			foreach (var harvested in graph.Entries.OrderBy(e => e.MapId == null))
			{
				var e = harvested;
				if (ambiguousIds.Contains(e.NodeId))
				{
					wiringAmbiguous++;
					continue;
				}

				if (!nodeIds.Contains(e.NodeId))
				{
					entriesDangling++;
					continue;
				}

				var root = new ConversationEntry
				{
					NpcName = e.NpcName,
					NpcTemplateId = e.NpcTemplateId,
					Trigger = e.Trigger,
					TriggerWorldObjectId = e.TriggerWorldObjectId is { } w && knownObjects.Contains(w)
						? w
						: null,
					ConditionQuestId = e.ConditionQuestId,
					ConditionQuestState = e.ConditionQuestState,
					RepeatGreeting = e.RequiresRepeatGreeting,
					MapId = e.MapId,
					NodeId = e.NodeId
				};
				if (root.MapId == null)
				{
					// PlaceMaplessRoots' rules in its order: a copy of mapped twins is dropped, then a multi-map NPC's root
					// is placed where the evidence puts it.
					if (placement.IsCopyOfMappedTwins(root, rootsOnAMap))
					{
						twinCopies++;
						continue;
					}

					if (placement.MapFor(e.NpcTemplateId, e.Trigger, e.NodeId, e.ConditionQuestId, rootsOnAMap) is { } map)
					{
						e = e with { MapId = map };
						root.MapId = map;
						placedOnAMap++;
					}
				}

				var id = ConversationEntry.ComputeId(e.NpcTemplateId, e.Trigger, e.TriggerWorldObjectId, e.ConditionQuestId, e.ConditionQuestState, e.RequiresRepeatGreeting, e.MapId);
				if (storedEntries.TryGetValue(id, out var storedNode))
				{
					// The fuller greeting takes the slot (ConversationGraph.IsFullerRoot). Changing a stored root is an
					// overwrite, so an additive run's KeepExistingGuard puts it back unless --allow-overwrite.
					if (storedNode != e.NodeId && keyOf.TryGetValue(storedNode, out var storedKey) && ConversationGraph.IsFullerRoot(keyOf[e.NodeId], storedKey))
					{
						var row = await db.ConversationEntries.FindAsync(id);
						row!.NodeId = e.NodeId;
						storedEntries[id] = e.NodeId;
						fuller.Add($"{e.NpcName} ({e.NpcTemplateId}) {storedKey} -> {keyOf[e.NodeId]}");
					}
					else if (storedNode != e.NodeId)
						entryConflicts++;
					continue;
				}

				root.Id = id;
				db.ConversationEntries.Add(root);
				if (root.MapId != null)
					rootsOnAMap.Add(root);
				storedEntries[id] = e.NodeId;
				entries++;

				// A stored map-less root with this one's gate on the same screen is this greeting, harvested before its map
				// was recorded: the capture now names the map, so the root moves there rather than standing beside it on
				// every map (the strongest evidence PlaceMaplessRoots takes; KeepExistingGuard.RowRules accepts the move).
				if (e.MapId != null)
				{
					var mapless = ConversationEntry.ComputeId(e.NpcTemplateId, e.Trigger, e.TriggerWorldObjectId, e.ConditionQuestId, e.ConditionQuestState, e.RequiresRepeatGreeting);
					if (storedEntries.TryGetValue(mapless, out var maplessNode) && maplessNode == e.NodeId &&
						await db.ConversationEntries.FindAsync(mapless) is { MapId: null, ConditionGoalId: null } twin)
					{
						db.ConversationEntries.Remove(twin);
						storedEntries.Remove(mapless);
						rekeyed++;
					}
				}
			}

			await db.SaveChangesAsync();

			graph.Report.Add($"append: {inserted} new screen(s), {graph.Nodes.Count - inserted - skippedAmbiguous} already stored");
			if (placedOnAMap > 0)
				graph.Report.Add($"append: {placedOnAMap} map-less root(s) of multi-map NPCs keyed on the map the evidence gives them (PlaceMaplessRoots)");
			if (twinCopies > 0)
				graph.Report.Add($"append: {twinCopies} map-less root(s) skipped, their twin stands on every map the NPC does (PlaceMaplessRoots)");
			if (skippedAmbiguous > 0)
				graph.Report.Add($"append: {skippedAmbiguous} screen(s) and {wiringAmbiguous} branch(es)/root(s) in a group with more than one variant - skipped, only a full rebuild can number them");
			if (richer > 0)
				graph.Report.Add($"append: {richer} stored screen(s) have fewer packets than this harvest - kept as stored");
			if (fuller.Count > 0)
			{
				graph.Report.Add($"append: {fuller.Count} root(s) take a fuller greeting than the stored one:");
				graph.Report.AddRange(fuller.Select(f => $"  {f}"));
			}
			if (edgesPlayerGated > 0)
				graph.Report.Add($"append: {edgesPlayerGated} branch(es) leave a screen and option the store gates on the player's race, archetype or sex - kept as stored");
			if (edgeConflicts + entryConflicts > 0)
				graph.Report.Add($"append: {edgeConflicts} branch(es) and {entryConflicts} root(s) are stored with another target - kept as stored");
			if (rekeyed > 0)
				graph.Report.Add($"append: {rekeyed} stored map-less root(s) replaced by the same root this harvest places on a map");
			if (edgesDangling + entriesDangling > 0)
				graph.Report.Add($"append: {edgesDangling} branch(es) and {entriesDangling} root(s) point at a screen that is not stored - dropped");

			return new ConversationImportResult(inserted, edges, entries, 0, graph.Report);
		}

		/// <summary>
		///     Columnizes and folds the harvested walks, dropping a walk whose NPC template is not imported (it cannot be
		///     a row), and loads the quest and world-object ids a branch or root may reference.
		/// </summary>
		private static async Task<(ConversationGraph.Graph Graph, HashSet<uint> KnownQuests, HashSet<uint> KnownObjects)> FoldAsync(DatabaseContext db, List<ConversationWalk> conversations)
		{
			// A conversation NPC's template must exist to be the FK target, and it is also the screen's identity - so a
			// walk whose template is not imported is dropped rather than downgraded to a name-only row. The world is
			// pruned, so this can legitimately happen; the count is reported.
			var knownTemplates = (await db.NpcTemplates.Select(t => t.TemplateId).ToListAsync()).ToHashSet();
			var knownQuests = (await db.QuestDefinitions.Select(q => q.QuestId).ToListAsync()).ToHashSet();
			var knownObjects = (await db.WorldObjects.Select(o => o.Id).ToListAsync()).ToHashSet();

			// The name is only a label, so it is stored as harvested - empty where the capture never named the NPC.
			// What must be present is the template: a walk pointing at one that is not imported cannot be a row, so
			// it is filtered out here and the fold reports the rest (a walk with no template at all).
			var unknownTemplate = conversations.Count(e => e.NpcTemplateId is { } t && !knownTemplates.Contains(t));
			var harvested = conversations
				.Where(e => e.NpcTemplateId is not { } t || knownTemplates.Contains(t))
				.Select(e => new ConversationGraph.Harvested(e, [.. e.Packets.Select(BuildPacket)]))
				.ToList();

			var graph = ConversationGraph.Fold(harvested);
			if (unknownTemplate > 0)
				graph.Report.Add($"{unknownTemplate} walk(s) name an NPC template that is not imported - dropped (the world is pruned)");

			// The ids are derived from each row's identity, so a re-harvest of the same corpus reproduces them exactly
			// and faolan.sql does not churn. Two rows hashing to one id is either the same screen twice (the fold
			// should already have merged it) or a genuine hash collision - both are import bugs, so name the pair and
			// fail rather than let one silently overwrite the other.
			var byId = new Dictionary<uint, string>();
			foreach (var n in graph.Nodes)
			{
				if (!byId.TryAdd(n.Id, $"{n.NpcName} ({n.NpcTemplateId}) {n.ContentKey}#{n.Discriminator}"))
					throw new InvalidOperationException($"Conversation node id 0x{n.Id:X8} is not unique: '{n.NpcName} ({n.NpcTemplateId}) {n.ContentKey}' collides with '{byId[n.Id]}'.");
			}

			return (graph, knownQuests, knownObjects);
		}

		/// <summary>
		///     What a conversation rebuild produced: the screens, the branches between them, the roots that open them,
		///     and the rows skipped as hand-verified. <c>Report</c> carries what the fold could not do cleanly - a
		///     content group it had to discriminate, a branch whose option list was never captured.
		/// </summary>
		/// <summary>
		///     Gives a map to the stored roots that have none, for an NPC type that stands on more than one map, where the
		///     evidence settles which, and drops a map-less root whose twins on a map already cover every map its NPC
		///     stands on.
		/// </summary>
		/// <remarks>
		///     <para>
		///         The roots harvested before the map was recorded answer a click on every map, which is wrong only for the
		///         NPC types placed on two or more: Tina (2805) on day and night Tortage. Two pieces of evidence, the
		///         stronger first:
		///     </para>
		///     <list type="bullet">
		///         <item>A root that already names a map opens the same screen: the map-less copy is that greeting.</item>
		///         <item>
		///             The root's quest gate: the gating quest's line is set on one of the NPC's maps, or its region
		///             (the journal's "Tortage daytime" 4 / "Tortage nighttime" 5, QuestLine.RegionRefId) is the region of
		///             exactly one of them. A map's region is the one every quest line set on that map carries. Tina's
		///             13041 root is gated on "Dry Times", a region-4 line, so it is her day greeting (4020).
		///         </item>
		///     </list>
		///     A root neither settles keeps no map. Re-keying a root changes its derived id, so it is removed and added
		///     back; where the map-tagged copy already exists the map-less one is simply removed. A map-less root whose
		///     twin (same NPC, trigger, gate and screen) is stored on each map the NPC stands on is removed whatever the
		///     number of maps: an NPC on one map greets from its mapped root there, and the copy would only stand beside
		///     it. The guard accepts each of these as a move, not a deletion (KeepExistingGuard.RowRules).
		/// </remarks>
		public static async Task<(int Placed, int Duplicates, int Left)> PlaceMaplessRoots(DatabaseContext db)
		{
			var placement = await MaplessRootPlacement.LoadAsync(db);
			var all = await db.ConversationEntries.ToListAsync();
			var ids = all.Select(e => e.Id).ToHashSet();
			int placed = 0, duplicates = 0, left = 0;
			foreach (var e in all.Where(e => e.MapId == null).ToList())
			{
				// Its twin on a map - the same root, gate and screen - stands on every map the NPC does: the map-less copy
				// adds nothing anywhere, whatever the number of maps.
				if (placement.IsCopyOfMappedTwins(e, all))
				{
					db.ConversationEntries.Remove(e);
					ids.Remove(e.Id);
					duplicates++;
					continue;
				}

				if (!placement.IsOnSeveralMaps(e.NpcTemplateId))
					continue;

				if (placement.MapFor(e.NpcTemplateId, e.Trigger, e.NodeId, e.ConditionQuestId, all) is not { } map)
				{
					left++;
					continue;
				}

				var moved = new ConversationEntry
				{
					NpcName = e.NpcName,
					NpcTemplateId = e.NpcTemplateId,
					Trigger = e.Trigger,
					TriggerWorldObjectId = e.TriggerWorldObjectId,
					ConditionQuestId = e.ConditionQuestId,
					ConditionQuestState = e.ConditionQuestState,
					ConditionGoalId = e.ConditionGoalId,
					RepeatGreeting = e.RepeatGreeting,
					MapId = map,
					NodeId = e.NodeId
				};
				moved.Id = moved.ComputeId();
				db.ConversationEntries.Remove(e);
				ids.Remove(e.Id);
				if (!ids.Add(moved.Id))
				{
					duplicates++;
					continue;
				}

				db.ConversationEntries.Add(moved);
				all.Add(moved);
				placed++;
			}

			await db.SaveChangesAsync();
			return (placed, duplicates, left);
		}

		public sealed record ConversationImportResult(int Nodes, int Edges, int Entries, int Protected, List<string> Report);

		/// <summary>
		///     The evidence <see cref="PlaceMaplessRoots" /> weighs for a map-less root: the maps each NPC type stands on,
		///     and the map or region of each quest's line. The append places a harvested map-less root with it too, so a
		///     run stores the root where the fold leaves it.
		/// </summary>
		private sealed class MaplessRootPlacement
		{
			private readonly Dictionary<uint, (uint QuestLineId, uint MapRefId, uint RegionRefId)> _lineById;
			private readonly Dictionary<uint, uint> _lineOfQuest;
			private readonly Dictionary<uint, HashSet<uint>> _mapsByTemplate;
			private readonly Dictionary<uint, uint> _regionOfMap;

			private MaplessRootPlacement(Dictionary<uint, HashSet<uint>> mapsByTemplate, Dictionary<uint, (uint QuestLineId, uint MapRefId, uint RegionRefId)> lineById,
				Dictionary<uint, uint> regionOfMap, Dictionary<uint, uint> lineOfQuest)
			{
				_mapsByTemplate = mapsByTemplate;
				_lineById = lineById;
				_regionOfMap = regionOfMap;
				_lineOfQuest = lineOfQuest;
			}

			public static async Task<MaplessRootPlacement> LoadAsync(DatabaseContext db)
			{
				var mapsByTemplate = (await db.NpcSpawns.AsNoTracking().Select(s => new { s.NpcTemplateId, s.MapId }).Distinct().ToListAsync())
					.GroupBy(x => x.NpcTemplateId)
					.ToDictionary(g => g.Key, g => g.Select(x => x.MapId).ToHashSet());
				var lines = (await db.QuestLines.AsNoTracking().Select(l => new { l.QuestLineId, l.MapRefId, l.RegionRefId }).ToListAsync())
					.Select(l => (l.QuestLineId, l.MapRefId, l.RegionRefId))
					.ToList();
				var lineById = lines.GroupBy(l => l.QuestLineId).ToDictionary(g => g.Key, g => g.First());
				var regionOfMap = lines.Where(l => l is { MapRefId: not 0, RegionRefId: not 0 })
					.GroupBy(l => l.MapRefId)
					.Where(g => g.Select(l => l.RegionRefId).Distinct().Count() == 1)
					.ToDictionary(g => g.Key, g => g.First().RegionRefId);
				var lineOfQuest = await db.QuestDefinitions.AsNoTracking().ToDictionaryAsync(q => q.QuestId, q => q.QuestLineId);
				return new MaplessRootPlacement(mapsByTemplate, lineById, regionOfMap, lineOfQuest);
			}

			/// <summary>Whether the NPC type stands on two or more maps, the only case a map-less root is placed in.</summary>
			public bool IsOnSeveralMaps(uint template)
			{
				return _mapsByTemplate.TryGetValue(template, out var maps) && maps.Count >= 2;
			}

			/// <summary>
			///     Whether a map-less root only copies roots already on a map: its twin (same NPC, trigger, gate and screen)
			///     stands on every map the NPC does, whatever the number of maps. <paramref name="roots" /> are the roots to
			///     compare against; only those on a map are read.
			/// </summary>
			public bool IsCopyOfMappedTwins(ConversationEntry root, IEnumerable<ConversationEntry> roots)
			{
				if (!_mapsByTemplate.TryGetValue(root.NpcTemplateId, out var maps))
					return false;

				var twinMaps = roots.Where(o => o.MapId != null && o.NodeId == root.NodeId && IsTwin(o, root)).Select(o => o.MapId!.Value).ToHashSet();
				return twinMaps.Count > 0 && maps.IsSubsetOf(twinMaps);
			}

			/// <summary>
			///     The map a map-less root of this NPC belongs on, or null when the NPC stands on fewer than two maps or the
			///     evidence does not settle one. <paramref name="roots" /> are the roots to compare against; only those on a
			///     map are read.
			/// </summary>
			public uint? MapFor(uint template, ConversationTrigger trigger, uint nodeId, uint? conditionQuestId, IEnumerable<ConversationEntry> roots)
			{
				if (!_mapsByTemplate.TryGetValue(template, out var maps) || maps.Count < 2)
					return null;

				var sameScreen = roots.Where(o => o.MapId != null && o.NpcTemplateId == template && o.Trigger == trigger && o.NodeId == nodeId)
					.Select(o => o.MapId!.Value)
					.Distinct()
					.ToList();
				if (sameScreen.Count == 1)
					return sameScreen[0];

				if (conditionQuestId is not { } quest || !_lineOfQuest.TryGetValue(quest, out var lineId) || !_lineById.TryGetValue(lineId, out var line))
					return null;

				if (maps.Contains(line.MapRefId))
					return line.MapRefId;

				return maps.Where(m => _regionOfMap.TryGetValue(m, out var r) && r == line.RegionRefId).ToList() is [var only]
					? only
					: null;
			}

			// The same root but for the map: every column of the derived id other than MapId.
			private static bool IsTwin(ConversationEntry a, ConversationEntry b)
			{
				return a.NpcTemplateId == b.NpcTemplateId && a.Trigger == b.Trigger && a.TriggerWorldObjectId == b.TriggerWorldObjectId &&
				       a.ConditionQuestId == b.ConditionQuestId && a.ConditionQuestState == b.ConditionQuestState &&
				       a.ConditionGoalId == b.ConditionGoalId && a.RepeatGreeting == b.RepeatGreeting;
			}
		}

		/// <summary>
		///     Columnizes one captured conversation packet: decoded into typed columns plus ConversationScreen rows, no
		///     raw Data blob.
		/// </summary>
		/// <exception cref="InvalidOperationException">
		///     The packet does not decode to a recognised sub-opcode. The runtime has no Data fallback, so an
		///     un-decodable packet must surface here rather than be stored for a silent raw replay.
		/// </exception>
		internal static ConversationPacket BuildPacket(byte[] data, int sequence)
		{
			if (ConversationScreenDecoder.Decode(data) is not { } cols)
				throw new InvalidOperationException($"Conversation packet #{sequence} did not decode to a recognised sub-opcode (no Data fallback exists).");

			var pkt = new ConversationPacket
			{
				Sequence = sequence,
				SubOpcode = cols.SubOpcode,
				Env = cols.Env,
				Field = cols.Field,
				Flag = cols.Flag,
				SenderInstance = cols.SenderInstance,
				ShotSize = cols.Camera?.ShotSize,
				ShotType = cols.Camera?.ShotType,
				ShotEmphasis = cols.Camera?.ShotEmphasis,
				ShotFov = cols.Camera?.ShotFov,
				ShotTilt = cols.Camera?.ShotTilt,
				Autoface = cols.Camera?.Autoface,
				HeadPaddingY = cols.Camera?.HeadPaddingY
			};
			if (cols.Screens != null)
			{
				for (var i = 0; i < cols.Screens.Count; i++)
					// Throws if a screen is not byte-exact round-trippable; stores it with the session slots (the capturing
					// player's name/guild, the retail server label) blanked - the runtime fills them from the live player.
					pkt.Screens.Add(ConversationScreenColumns.ToStoredRow(cols.Screens[i], i));
			}

			return pkt;
		}
	}
}
