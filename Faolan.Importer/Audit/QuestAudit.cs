using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Quest;
using Faolan.Core.Progression;
using Faolan.GameServer.Dialogue;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Importer.Audit
{
	/// <summary>How bad a <see cref="QuestFinding" /> is, and who has to act on it.</summary>
	public enum QuestFindingSeverity
	{
		/// <summary>Worth knowing, blocks nothing.</summary>
		Info = 0,

		/// <summary>The quest cannot be played yet because the world lacks data (an NPC, a spawn, a drop source).</summary>
		Blocked = 1,

		/// <summary>The quest's own data or the engine is wrong: it plays, but not the way retail does.</summary>
		Fail = 2
	}

	/// <summary>One thing the audit found about one quest step.</summary>
	public sealed record QuestFinding(uint QuestId, uint? GoalId, string Code, QuestFindingSeverity Severity, string Detail);

	/// <summary>
	///     A static audit of every quest step in the database against the four things a playable quest needs: its offer
	///     is taken from dialogue and then goes away, its turn-in cannot come before its objectives, every objective has a
	///     trigger that the world can fire, and its scenes are known. It reads the database only, so it runs on a plain
	///     clone after any import.
	/// </summary>
	/// <remarks>
	///     <para>
	///         The dialogue checks run the server's own offer rules (<see cref="ConversationService.SpentOffers" />,
	///         <see cref="ConversationService.BlockedOptions" />, <see cref="ConversationService.QuestConditionMet" />)
	///         over each giver's whole graph at simulated quest states, so a finding is what a player at that state would
	///         be able to click. The root choice is simplified: a root gated on a quest state the player holds replaces the
	///         ungated roots, and map and goal refinements are not evaluated. That can only add reachable screens, so an
	///         "offer shown while active" is worth a look, never a proof.
	///     </para>
	///     <para>
	///         Retail conformance (does the dialogue match what retail showed, does each captured cutscene have a scene)
	///         needs the captures and is a separate report; this one answers "can it be played, and can it be cheated".
	///     </para>
	/// </remarks>
	public sealed class QuestAudit
	{
		private const string OptionPrefix = "50001:";

		private readonly Dictionary<uint, QuestDefinition> _quests;
		private readonly Dictionary<uint, NpcTemplate> _templates;
		private readonly ILookup<string, uint> _templatesByName;
		private readonly ILookup<uint, uint> _killCategories;
		private readonly HashSet<uint> _spawnedTemplates;
		private readonly HashSet<uint> _templatesWithDialogue;
		private readonly HashSet<uint> _droppedItems;
		private readonly HashSet<uint> _pickupItems;
		private readonly HashSet<uint> _worldObjects;
		private readonly HashSet<uint> _mapsWithSpawns;
		private readonly Dictionary<uint, NpcGraph> _graphs;
		private readonly HashSet<uint> _followUps;

		private QuestAudit(Dictionary<uint, QuestDefinition> quests, Dictionary<uint, NpcTemplate> templates, HashSet<uint> spawnedTemplates,
			HashSet<uint> droppedItems, HashSet<uint> pickupItems, HashSet<uint> worldObjects, HashSet<uint> mapsWithSpawns, Dictionary<uint, NpcGraph> graphs,
			ILookup<uint, uint> killCategories)
		{
			_quests = quests;
			_templates = templates;
			_templatesByName = templates.Values.ToLookup(t => t.Name, t => t.TemplateId, StringComparer.OrdinalIgnoreCase);
			_killCategories = killCategories;
			_spawnedTemplates = spawnedTemplates;
			_droppedItems = droppedItems;
			_pickupItems = pickupItems;
			_worldObjects = worldObjects;
			_mapsWithSpawns = mapsWithSpawns;
			_graphs = graphs;
			_templatesWithDialogue = graphs.Keys.ToHashSet();
			_followUps = quests.Values.Where(q => q.NextQuestId is > 0).Select(q => q.NextQuestId!.Value).ToHashSet();
		}

		/// <summary>Every quest step, by id.</summary>
		internal IReadOnlyDictionary<uint, QuestDefinition> Quests => _quests;

		/// <summary>The quests another quest names as its successor.</summary>
		internal IReadOnlySet<uint> FollowUps => _followUps;

		/// <summary>One NPC type's dialogue, or null when it has none.</summary>
		internal NpcGraph? GraphOf(uint npcTemplateId) => _graphs.GetValueOrDefault(npcTemplateId);

		/// <summary>The name of an NPC type, or its id when it is not in the catalog.</summary>
		internal string NameOf(uint npcTemplateId) => _templates.TryGetValue(npcTemplateId, out var t) ? t.Name : npcTemplateId.ToString();

		/// <summary>Loads everything the audit reads, in one pass over the database.</summary>
		public static async Task<QuestAudit> Load(DatabaseContext db)
		{
			var quests = await db.QuestDefinitions.AsNoTracking().Include(q => q.Goals).ToDictionaryAsync(q => q.QuestId);
			var templates = await db.NpcTemplates.AsNoTracking().ToDictionaryAsync(t => t.TemplateId);

			// A type the world can put in front of a player: a placement, or an ambush a goal springs.
			var spawned = (await db.NpcSpawns.AsNoTracking().Select(s => s.NpcTemplateId).Distinct().ToListAsync()).ToHashSet();
			spawned.UnionWith(await db.NpcAmbushes.AsNoTracking().Select(a => a.NpcTemplateId).Distinct().ToListAsync());

			var dropped = (await db.NpcQuestDrops.AsNoTracking().Select(d => d.ItemTemplateId).Distinct().ToListAsync()).ToHashSet();
			var pickups = (await db.WorldObjects.AsNoTracking().Where(o => o.PickupItemId != null).Select(o => o.PickupItemId!.Value).Distinct().ToListAsync())
				.ToHashSet();
			var worldObjects = (await db.WorldObjects.AsNoTracking().Select(o => o.Id).ToListAsync()).ToHashSet();
			var killCategories = (await db.KillCategoryMembers.AsNoTracking().ToListAsync()).ToLookup(m => m.CategoryId, m => m.NpcTemplateId);
			var maps = (await db.NpcSpawns.AsNoTracking().Select(s => s.MapId).Distinct().ToListAsync()).ToHashSet();

			var nodes = await db.ConversationNodes.AsNoTracking().Select(n => new { n.Id, n.NpcTemplateId, n.ContentKey }).ToListAsync();
			var edges = await db.ConversationEdges.AsNoTracking().ToListAsync();
			var entries = await db.ConversationEntries.AsNoTracking().ToListAsync();
			var withdrawals = await db.ConversationOptionWithdrawals.AsNoTracking().ToListAsync();
			var requirements = await db.ConversationOptionRequirements.AsNoTracking().ToListAsync();

			var nodeTemplate = nodes.ToDictionary(n => n.Id, n => n.NpcTemplateId);

			// FullestMenu reads a greeting's options off its node.
			var stubs = nodes.ToDictionary(n => n.Id, n => new ConversationNode { Id = n.Id, NpcTemplateId = n.NpcTemplateId, ContentKey = n.ContentKey });
			foreach (var e in entries)
				if (stubs.TryGetValue(e.NodeId, out var node))
					e.Node = node;

			// Lending a branch between screens (ConversationService.BorrowSameOption) reads the menus of both ends.
			foreach (var e in edges)
			{
				if (stubs.TryGetValue(e.FromNodeId, out var from))
					e.From = from;
				if (stubs.TryGetValue(e.ToNodeId, out var to))
					e.To = to;
			}

			// ConversationService.RotateGreetingLine and PickFarewell: the lines an NPC opens and parts with.
			var opening = (await db.ConversationPackets.AsNoTracking().Where(p => p.SubOpcode == ConversationSubOpcode.KnubotOpenChatWindow)
				.Select(p => p.ConversationNodeId).Distinct().ToListAsync()).ToHashSet();
			var serverOpened = entries.GroupBy(e => e.NodeId).Where(g => g.All(e => e.Trigger != ConversationTrigger.Talk)).Select(g => g.Key).ToHashSet();
			var special = (await db.ConversationNodes.AsNoTracking().Where(n => n.TradeLineId != null || n.ClientScriptId != null).Select(n => n.Id).ToListAsync()).ToHashSet();
			var tradeLines = await db.ConversationNodes.AsNoTracking().Where(n => n.TradeLineId != null).ToDictionaryAsync(n => n.Id, n => n.TradeLineId!.Value);
			var goodbyes = edges.Where(e => e.OptionId == 0).Select(e => e.ToNodeId).ToHashSet();
			var answers = edges.Where(e => e.GrantQuestId != null || (e.OptionId != 0 && !goodbyes.Contains(e.ToNodeId))).Select(e => e.ToNodeId).Concat(entries.Select(e => e.NodeId)).ToHashSet();
			var rotating = (await db.RotatingGreetings.AsNoTracking().Select(r => r.NpcTemplateId).ToListAsync()).ToHashSet();
			var graphs = new Dictionary<uint, NpcGraph>();
			foreach (var byTemplate in nodes.GroupBy(n => n.NpcTemplateId))
			{
				var ids = byTemplate.Select(n => n.Id).ToHashSet();
				graphs[byTemplate.Key] = new NpcGraph(
					byTemplate.Key,
					byTemplate.ToDictionary(n => n.Id, n => n.ContentKey),
					byTemplate.ToDictionary(n => n.Id, n => OptionsOf(n.ContentKey)),
					edges.Where(e => ids.Contains(e.FromNodeId)).GroupBy(e => e.FromNodeId).ToDictionary(g => g.Key, g => g.ToArray()),
					entries.Where(e => e.NpcTemplateId == byTemplate.Key && nodeTemplate.ContainsKey(e.NodeId)).ToArray(),
					withdrawals.Where(w => w.NpcTemplateId == byTemplate.Key).ToArray(),
					requirements.Where(r => r.NpcTemplateId == byTemplate.Key).ToArray())
				{
					Draws = rotating.Contains(byTemplate.Key),
					Refusals = byTemplate.Where(n => tradeLines.ContainsKey(n.Id))
						.Select(n => (n.Id, Refusal: ConversationService.RefusalNodeFor(n.Id, tradeLines[n.Id],
							byTemplate.Select(k => (k.Id, k.ContentKey, tradeLines.TryGetValue(k.Id, out var line) ? line : (uint?)null)))))
						.Where(p => p.Refusal != null).ToDictionary(p => p.Id, p => p.Refusal!.Value),
					GreetingScreens = ids.Where(id => opening.Contains(id) && !serverOpened.Contains(id) && !special.Contains(id)).ToHashSet(),
					Farewells = [.. byTemplate.Where(n => ConversationNode.IsFarewell(n.ContentKey) && !special.Contains(n.Id) && !answers.Contains(n.Id)).Select(n => stubs[n.Id])]
				};
			}

			return new QuestAudit(quests, templates, spawned, dropped, pickups, worldObjects, maps, graphs, killCategories);
		}

		/// <summary>The option buttons a screen shows, by LDB id, in order: the <c>50001:</c> entries of its content key.</summary>
		internal static uint[] OptionsOf(string contentKey)
		{
			return contentKey.Split(',', StringSplitOptions.RemoveEmptyEntries)
				.Where(p => p.StartsWith(OptionPrefix, StringComparison.Ordinal))
				.Select(p => uint.TryParse(p.AsSpan(OptionPrefix.Length), out var id) ? id : (uint?)null)
				.OfType<uint>()
				.ToArray();
		}

		/// <summary>Every finding, over every quest step (or the ones named).</summary>
		public List<QuestFinding> Run(IReadOnlyCollection<uint>? only = null)
		{
			var findings = new List<QuestFinding>();
			var grantedBy = GrantersByQuest();
			var reachable = ReachableQuests(grantedBy.Keys);
			var followUps = _quests.Values.Where(q => q.NextQuestId is > 0).Select(q => q.NextQuestId!.Value).ToHashSet();

			foreach (var quest in _quests.Values.OrderBy(q => q.QuestId))
			{
				if (only is { Count: > 0 } && !only.Contains(quest.QuestId))
					continue;

				CheckReach(quest, grantedBy, reachable, followUps, findings);
				CheckOffers(quest, grantedBy, findings);
				CheckOrder(quest, findings);
				CheckGoals(quest, findings);
				CheckScenes(quest, findings);
			}

			return findings;
		}

		// ---- reach -----------------------------------------------------------------------------------------------------

		private Dictionary<uint, List<uint>> GrantersByQuest()
		{
			var granters = new Dictionary<uint, List<uint>>();
			foreach (var graph in _graphs.Values)
			foreach (var e in graph.Edges.Values.SelectMany(es => es))
			{
				if (e.GrantQuestId is not { } q)
					continue;

				if (!granters.TryGetValue(q, out var list))
					granters[q] = list = [];
				if (!list.Contains(graph.TemplateId))
					list.Add(graph.TemplateId);
			}

			return granters;
		}

		// A quest is reachable when dialogue grants it, or a reachable quest names it as its successor.
		private HashSet<uint> ReachableQuests(IEnumerable<uint> granted)
		{
			var reachable = new HashSet<uint>(granted);
			var queue = new Queue<uint>(reachable);
			while (queue.Count > 0)
			{
				if (_quests.TryGetValue(queue.Dequeue(), out var q) && q.NextQuestId is > 0 and { } next && reachable.Add(next))
					queue.Enqueue(next);
			}

			return reachable;
		}

		private void CheckReach(QuestDefinition quest, Dictionary<uint, List<uint>> grantedBy, HashSet<uint> reachable, HashSet<uint> followUps,
			List<QuestFinding> findings)
		{
			if (!reachable.Contains(quest.QuestId))
			{
				findings.Add(new QuestFinding(quest.QuestId, null, "no-grant", QuestFindingSeverity.Blocked,
					followUps.Contains(quest.QuestId)
						? "only a predecessor's NextQuestId names it, and nothing grants that predecessor"
						: "no dialogue grants it and no quest chains to it"));
			}

			if (quest.NextQuestId is > 0 and { } next && !_quests.ContainsKey(next))
				findings.Add(new QuestFinding(quest.QuestId, null, "chain-broken", QuestFindingSeverity.Fail, $"NextQuestId {next} has no QuestDefinition"));
		}

		// ---- 1. the offer is takeable, and gone once taken ---------------------------------------------------------------

		private void CheckOffers(QuestDefinition quest, Dictionary<uint, List<uint>> grantedBy, List<QuestFinding> findings)
		{
			if (!grantedBy.TryGetValue(quest.QuestId, out var givers))
				return;

			foreach (var giver in givers)
			{
				var graph = _graphs[giver];
				var name = _templates.TryGetValue(giver, out var t) ? t.Name : giver.ToString();
				if (!_spawnedTemplates.Contains(giver))
					findings.Add(new QuestFinding(quest.QuestId, null, "giver-unspawned", QuestFindingSeverity.Blocked, $"{name} ({giver}) has no placement"));

				// The state before the offer: nothing held, or whatever the dialogue itself asks to have been done first.
				var prerequisite = PrerequisiteStates(quest.QuestId, graph).FirstOrDefault(s => graph.Grants(s, quest.QuestId, _quests, _followUps));
				if (prerequisite == null)
				{
					findings.Add(new QuestFinding(quest.QuestId, null, "offer-unreachable", QuestFindingSeverity.Fail,
						$"{name} ({giver}): no walk from a greeting reaches the grant, with nothing held or after its predecessors"));
					continue;
				}

				var active = prerequisite.Append(Held(quest.QuestId, QuestState.Active)).ToArray();
				if (graph.PathToGrant(active, quest.QuestId, _quests, _followUps) is { } whileActive)
				{
					findings.Add(new QuestFinding(quest.QuestId, null, "offer-shown-while-active", QuestFindingSeverity.Fail,
						$"{name} ({giver}): still clickable with {Describe(active)}: {whileActive}"));
				}

				// Information only: retail often offers a completed quest's path again (ConversationService.SpentOffers), and the
				// grant never repeats, so this is a failure only where a capture shows retail dropping it.
				var done = prerequisite.Append(Held(quest.QuestId, QuestState.Completed)).ToArray();
				if (graph.PathToGrant(done, quest.QuestId, _quests, _followUps) is { } afterDone)
				{
					findings.Add(new QuestFinding(quest.QuestId, null, "offer-shown-after-complete", QuestFindingSeverity.Info,
						$"{name} ({giver}): still clickable with {Describe(done)}: {afterDone}"));
				}

				if (!graph.Entries.Any(e => e.ConditionQuestId == quest.QuestId && e.ConditionQuestState == QuestState.Active) &&
				    !graph.Edges.Values.SelectMany(es => es).Any(e => e.ConditionQuestId == quest.QuestId && e.ConditionQuestState == QuestState.Active))
				{
					findings.Add(new QuestFinding(quest.QuestId, null, "giver-no-active-variant", QuestFindingSeverity.Info,
						$"{name} ({giver}) has no greeting or branch for the quest in progress; the player gets the plain greeting with the offer removed"));
				}
			}
		}

		// The quest states a player could hold before the offer: nothing; then each quest the giver's dialogue gates on, or
		// that chains to this one, held active or done; then all of those done. An offer often stands on another quest
		// being in progress rather than finished: Laranga offers The Barmaid (10287) on her greeting for The Guard (10286)
		// active.
		private IEnumerable<CharacterQuest[]> PrerequisiteStates(uint questId, NpcGraph graph)
		{
			yield return [];

			var before = new HashSet<uint>(_quests.Values.Where(q => q.NextQuestId == questId).Select(q => q.QuestId));
			foreach (var gated in graph.Entries.Cast<IQuestGated>().Concat(graph.Edges.Values.SelectMany(es => es)))
			{
				if (gated.ConditionQuestId is { } c && c != questId)
					before.Add(c);
			}

			foreach (var q in before.Order())
			{
				yield return [Held(q, QuestState.Active)];
				yield return [Held(q, QuestState.Active, pastFirstGoal: true)];
				yield return [Held(q, QuestState.Completed)];
			}

			if (before.Count > 1)
				yield return before.Select(q => Held(q, QuestState.Completed)).ToArray();

			// What each route to the grant asks for: the greeting's gate, the gates of the branches it takes and the quests
			// its options wait on, held together. The greeting's gate is taken last, so it is the latest-held quest.
			foreach (var route in graph.RoutesToGrant(questId))
				yield return route;
		}

		private static uint _heldRows;

		private static string Describe(IEnumerable<CharacterQuest> quests)
		{
			return string.Join(", ", quests.Select(q => $"{q.QuestId} {(q.State == QuestState.Completed ? "done" : q.GoalProgress > 0 ? "active past goal 1" : "active")}"));
		}

		// pastFirstGoal: a ConversationOptionRequirement with AfterFirstGoal holds an option back until then.
		private static CharacterQuest Held(uint questId, QuestState state, bool pastFirstGoal = false)
		{
			// The row id is what PickByLatestQuest reads as "taken most recently", so each new row outranks the ones before it.
			return new CharacterQuest
			{
				Id = ++_heldRows, QuestId = questId, State = state, GoalRequired = 1, GoalProgress = state == QuestState.Completed || pastFirstGoal ? 1u : 0u
			};
		}

		// ---- 2. the turn-in cannot come before the objectives ----------------------------------------------------------

		private static void CheckOrder(QuestDefinition quest, List<QuestFinding> findings)
		{
			var live = quest.Goals.Where(g => !g.Partial && g.GoalType != QuestGoalType.None).ToArray();
			if (live.Length < 2)
				return;

			// A talk goal that is the last thing the quest asks is its turn-in. It must stand in a later phase than the
			// objectives, or it can be solved first and the quest then completes in the field, skipping the turn-in screen.
			var lastPhase = live.Max(g => g.Phase);
			foreach (var turnIn in live.Where(g => g.GoalType == QuestGoalType.TalkToNpc && g.Phase == lastPhase))
			{
				var siblings = live.Where(g => g.GoalId != turnIn.GoalId && g.GoalType != QuestGoalType.TalkToNpc &&
				                               (g.Phase == turnIn.Phase || g.Phase == 0 || turnIn.Phase == 0)).ToArray();
				if (siblings.Length > 0)
				{
					findings.Add(new QuestFinding(quest.QuestId, turnIn.GoalId, "turnin-same-phase", QuestFindingSeverity.Fail,
						$"talk goal {turnIn.GoalId} (phase {turnIn.Phase}) is not ordered after goal(s) {string.Join(",", siblings.Select(s => $"{s.GoalId}:{s.GoalType}"))}"));
				}
			}

			// A quest whose objectives are all live but one is unwired completes without that objective.
			var unwired = quest.Goals.Where(g => !g.Partial && g.GoalType == QuestGoalType.None).ToArray();
			if (unwired.Length > 0)
			{
				findings.Add(new QuestFinding(quest.QuestId, unwired[0].GoalId, "partly-wired", QuestFindingSeverity.Fail,
					$"{unwired.Length} goal(s) have no trigger while {live.Length} do: the quest can never complete"));
			}
		}

		// ---- 4. every objective has a trigger the world can fire -------------------------------------------------------

		private void CheckGoals(QuestDefinition quest, List<QuestFinding> findings)
		{
			var goals = quest.Goals.Where(g => !g.Partial).ToArray();
			if (goals.Length == 0)
			{
				findings.Add(new QuestFinding(quest.QuestId, null, "no-live-goals", QuestFindingSeverity.Fail,
					quest.Goals.Count == 0 ? "the quest has no goals" : "every goal is partial (harvested mid-session), so nothing can advance it"));
				return;
			}

			if (goals.All(g => g.GoalType == QuestGoalType.None))
			{
				findings.Add(new QuestFinding(quest.QuestId, null, "unwired", QuestFindingSeverity.Blocked, $"none of its {goals.Length} goal(s) has a trigger"));
				return;
			}

			foreach (var g in goals)
			{
				if (g.GoalType != QuestGoalType.None && g.MapId is > 0 and { } map && !_mapsWithSpawns.Contains(map))
					findings.Add(new QuestFinding(quest.QuestId, g.GoalId, "map-not-imported", QuestFindingSeverity.Blocked, $"map {map} has no NPC placements"));

				if (g.RequiredRankTitle != null)
					findings.Add(new QuestFinding(quest.QuestId, g.GoalId, "rank-gated", QuestFindingSeverity.Blocked, $"needs faction rank {g.RequiredRankTitle}"));

				switch (g.GoalType)
				{
					case QuestGoalType.TalkToNpc:
					case QuestGoalType.SelectNpc:
						CheckNpcTarget(quest, g, "talk", findings, needsDialogue: g.GoalType == QuestGoalType.TalkToNpc);
						break;
					case QuestGoalType.Kill:
					case QuestGoalType.Escort:
						CheckNpcTarget(quest, g, g.GoalType == QuestGoalType.Kill ? "kill" : "escort", findings, needsDialogue: false);
						break;
					case QuestGoalType.LootFromNpc:
						CheckNpcTarget(quest, g, "loot", findings, needsDialogue: false);
						if (g.QuestItemId is not > 0)
							findings.Add(new QuestFinding(quest.QuestId, g.GoalId, "loot-no-item", QuestFindingSeverity.Fail, "no QuestItemId names what the bag must hold"));
						break;
					case QuestGoalType.CollectItem:
						if (!_droppedItems.Contains(g.TrailingRefId) && !_pickupItems.Contains(g.TrailingRefId))
						{
							findings.Add(new QuestFinding(quest.QuestId, g.GoalId, "collect-no-source", QuestFindingSeverity.Blocked,
								$"item {g.TrailingRefId}: no NPC drops it and no pickup hands it over"));
						}

						break;
					case QuestGoalType.ReachArea:
						if (!QuestProgress.HasReachablePin(g) && g.RegionId == null && QuestCutsceneCatalog.ForGoal(g.GoalId)?.Trigger == null)
							findings.Add(new QuestFinding(quest.QuestId, g.GoalId, "reach-no-spot", QuestFindingSeverity.Fail, "no map pin, region or scene trigger to arrive at"));
						break;
					case QuestGoalType.UseWorldObject:
						if (g.TargetWorldObjectId is not { } wo || !_worldObjects.Contains(wo))
							findings.Add(new QuestFinding(quest.QuestId, g.GoalId, "use-no-object", QuestFindingSeverity.Blocked, "the object to use is not in WorldObjects"));
						break;
				}
			}
		}

		private void CheckNpcTarget(QuestDefinition quest, QuestGoalDefinition g, string verb, List<QuestFinding> findings, bool needsDialogue)
		{
			var members = g is { GoalType: QuestGoalType.Kill, TrailingCategory: QuestProgress.CreatureCategoryNameCategory }
				? _killCategories[g.TrailingRefId].ToArray()
				: [];
			var templates = members.Length > 0
				? members
				: QuestProgress.TargetTemplateOf(g) is { } id
				? [id]
				: string.IsNullOrEmpty(g.TargetName)
					? []
					: _templatesByName[g.TargetName].ToArray();

			var label = g.TargetName ?? QuestProgress.TargetTemplateOf(g)?.ToString() ?? "?";
			if (templates.Length == 0 || !templates.Any(_templates.ContainsKey))
			{
				findings.Add(new QuestFinding(quest.QuestId, g.GoalId, $"{verb}-target-unknown", QuestFindingSeverity.Blocked, $"{label} is not an NpcTemplate"));
				return;
			}

			if (!templates.Any(_spawnedTemplates.Contains))
				findings.Add(new QuestFinding(quest.QuestId, g.GoalId, $"{verb}-target-unspawned", QuestFindingSeverity.Blocked, $"{label} has no placement"));

			// A talk goal advances only after a greeting is served, so an NPC with no dialogue can never solve one.
			if (needsDialogue && !templates.Any(_templatesWithDialogue.Contains))
				findings.Add(new QuestFinding(quest.QuestId, g.GoalId, "talk-target-no-dialogue", QuestFindingSeverity.Blocked, $"{label} has no conversation"));
		}

		// ---- 3. scenes ---------------------------------------------------------------------------------------------------

		private static void CheckScenes(QuestDefinition quest, List<QuestFinding> findings)
		{
			foreach (var g in quest.Goals)
			{
				if (QuestCutsceneCatalog.ForGoal(g.GoalId) is { } scene)
					findings.Add(new QuestFinding(quest.QuestId, g.GoalId, "has-scene", QuestFindingSeverity.Info, $"plays the {scene.Name} scene (token {scene.PlayOrSkipToken})"));
			}
		}

		/// <summary>One NPC type's dialogue: its screens' options, its branches by screen, its roots and its option gates.</summary>
		/// <remarks>
		///     The walk calls the server's own rules wherever they are static: the greeting is chosen by
		///     <see cref="ConversationService.EligibleRoots" />, <see cref="ConversationService.AtCurrentGoal" />,
		///     <see cref="ConversationService.AimedAt" />, <see cref="ConversationService.PickByLatestQuest{T}" /> and
		///     <see cref="ConversationService.FullestMenu(ConversationEntry, ConversationEntry[], IReadOnlyDictionary{uint, ConversationEdge[]}, IReadOnlyDictionary{uint, QuestDefinition}, IReadOnlySet{uint}, uint, string, IReadOnlySet{uint}?)" />,
		///     a screen's options are trimmed by <see cref="ConversationService.SpentOffers" /> and
		///     <see cref="ConversationService.BlockedOptions" />, and an answer takes its branch the way
		///     <c>PickConversationEdge</c> does. What it does not evaluate - the player's map, level, archetype, race and
		///     sex, a delivery they cannot pay, the greeting a player past every captured state gets - can only make it
		///     reach more than one player would, never less, except that last one: past the gates it reaches nothing.
		/// </remarks>
		/// <summary>What a capture tells about the player a conversation was served to; null fields are unknown.</summary>
		internal sealed record PlayerFacts(ConanArchetype? Archetype, Race? Race, Sex? Sex, uint? Level);

		internal sealed record NpcGraph(
			uint TemplateId,
			Dictionary<uint, string> ContentKeys,
			Dictionary<uint, uint[]> Options,
			Dictionary<uint, ConversationEdge[]> Edges,
			ConversationEntry[] Entries,
			ConversationOptionWithdrawal[] Withdrawals,
			ConversationOptionRequirement[] Requirements)
		{
			private const int MaxScreens = 512;

			/// <summary>Whether the NPC draws its greeting and farewell lines (<see cref="RotatingGreeting" />).</summary>
			public bool Draws { get; init; }

			/// <summary>The screen served when the player keeps the goods, by the hand-in screen (<see cref="ConversationService.RefusalNodeFor" />).</summary>
			public IReadOnlyDictionary<uint, uint> Refusals { get; init; } = new Dictionary<uint, uint>();

			/// <summary>The screens whose line a drawn greeting takes (<c>GetGreetingScreens</c>, less those that trade or start a script).</summary>
			public IReadOnlySet<uint> GreetingScreens { get; init; } = new HashSet<uint>();

			/// <summary>The screens "Goodbye" is answered with (<c>GetFarewellScreens</c>).</summary>
			public IReadOnlyList<ConversationNode> Farewells { get; init; } = [];

			/// <summary>
			///     The screens "Goodbye" can be answered with on <paramref name="node" /> besides a captured branch
			///     (<see cref="ConversationService.PickFarewell" />): all the NPC's farewells where it draws, its one farewell
			///     where no capture said "Goodbye" there.
			/// </summary>
			public IEnumerable<uint> FarewellsFrom(uint node)
			{
				var captured = (Edges.GetValueOrDefault(node) ?? []).Where(e => e.OptionId == 0).ToArray();
				if (captured.Length > 0 && !captured.Any(e => Farewells.Any(f => f.Id == e.ToNodeId)))
					return [];

				return (Draws && Farewells.Count > 1) || (captured.Length == 0 && Farewells.Count == 1) ? Farewells.Select(f => f.Id) : [];
			}

			private string Name => Entries.FirstOrDefault()?.NpcName ?? "";

			/// <summary>Whether a player holding <paramref name="quests" /> can click through to a grant of <paramref name="questId" />.</summary>
			public bool Grants(IReadOnlyCollection<CharacterQuest> quests, uint questId, IReadOnlyDictionary<uint, QuestDefinition> defs, IReadOnlySet<uint> followUps)
			{
				return PathToGrant(quests, questId, defs, followUps) != null;
			}

			/// <summary>
			///     The clicks that reach a grant of <paramref name="questId" />, as <c>greeting 0xNODE &gt; option &gt; option</c>,
			///     or null when none does.
			/// </summary>
			public string? PathToGrant(IReadOnlyCollection<CharacterQuest> quests, uint questId, IReadOnlyDictionary<uint, QuestDefinition> defs, IReadOnlySet<uint> followUps)
			{
				var via = new Dictionary<uint, (uint From, uint Option)>();
				foreach (var (screen, e) in ReachableEdges(quests, defs, followUps, via))
				{
					if (e.GrantQuestId != questId)
						continue;

					var clicks = new List<string> { e.OptionId.ToString() };
					var at = screen;
					var guard = 0;
					while (via.TryGetValue(at, out var step) && guard++ < 64)
					{
						clicks.Add(step.Option.ToString());
						at = step.From;
					}

					clicks.Reverse();
					return $"greeting 0x{at:X8} > {string.Join(" > ", clicks)}";
				}

				return null;
			}

			/// <summary>
			///     Every branch a player holding <paramref name="quests" /> can take, walking from the greeting they get, with the
			///     screen it is clicked on (a borrowed branch's own <c>FromNodeId</c> is the screen it was captured on).
			/// </summary>
			public IEnumerable<(uint Screen, ConversationEdge Edge)> ReachableEdges(IReadOnlyCollection<CharacterQuest> quests, IReadOnlyDictionary<uint, QuestDefinition> defs,
				IReadOnlySet<uint> followUps, Dictionary<uint, (uint From, uint Option)>? via = null)
			{
				var seen = new HashSet<uint>();
				var queue = new Queue<uint>(Openings(quests, defs, followUps).Select(r => r.NodeId));
				while (queue.Count > 0 && seen.Count < MaxScreens)
				{
					var node = queue.Dequeue();
					if (!seen.Add(node))
						continue;

					foreach (var option in Displayed(node, quests).Append(0u).Distinct())
					{
						foreach (var e in Players(option).Select(p => Pick(node, option, quests, p)).OfType<ConversationEdge>().DistinctBy(e => e.Id))
						{
							via?.TryAdd(e.ToNodeId, (node, option));
							yield return (node, e);
							queue.Enqueue(e.ToNodeId);
						}
					}
				}
			}

			/// <summary>
			///     For each route from a greeting to a grant of <paramref name="questId" />, walked without evaluating any gate,
			///     the quest state its gates ask for; a route whose gates contradict each other is skipped.
			/// </summary>
			public IEnumerable<CharacterQuest[]> RoutesToGrant(uint questId, int maxRoutes = 64)
			{
				var grants = Edges.Values.SelectMany(es => es).Where(e => e.GrantQuestId == questId).ToArray();
				if (grants.Length == 0)
					yield break;

				var routes = 0;
				foreach (var root in Entries)
				{
					var stack = new Stack<(uint Node, ImmutableList<ConversationEdge> Path)>([(root.NodeId, ImmutableList<ConversationEdge>.Empty)]);
					while (stack.Count > 0 && routes < maxRoutes)
					{
						var (node, path) = stack.Pop();
						foreach (var e in Edges.GetValueOrDefault(node) ?? [])
						{
							if (path.Count > 12 || path.Exists(p => p.FromNodeId == e.ToNodeId) || e.ToNodeId == root.NodeId)
								continue;

							var next = path.Add(e);
							if (e.GrantQuestId == questId)
							{
								routes++;
								if (StateFor(root, next, questId) is { } state)
									yield return state;
							}
							else
								stack.Push((e.ToNodeId, next));
						}
					}
				}
			}

			private CharacterQuest[]? StateFor(ConversationEntry root, IReadOnlyList<ConversationEdge> path, uint questId)
			{
				var want = new Dictionary<uint, (QuestState State, bool PastFirst)>();
				bool Need(uint quest, QuestState state, bool pastFirst)
				{
					if (quest == questId)
						return false; // a route that needs the quest itself is not a way to be offered it
					if (want.TryGetValue(quest, out var had))
					{
						if (had.State != state)
							return false;
						pastFirst |= had.PastFirst;
					}

					want[quest] = (state, pastFirst);
					return true;
				}

				foreach (var e in path)
				{
					if (e.ConditionQuestId is { } q && e.ConditionQuestState is { } st && !Need(q, st, false))
						return null;
					foreach (var r in Requirements.Where(r => r.OptionId == e.OptionId))
						if (!Need(r.QuestId, QuestState.Active, r.AfterFirstGoal))
							return null;
				}

				if (root.ConditionQuestId is { } rq && root.ConditionQuestState is { } rs && !Need(rq, rs, false))
					return null;

				var order = want.Keys.Where(k => k != root.ConditionQuestId).Append(root.ConditionQuestId ?? 0).Where(k => want.ContainsKey(k));
				return order.Select(k => Held(k, want[k].State, want[k].PastFirst)).ToArray();
			}

			/// <summary>
			///     The options <paramref name="node" /> puts on screen for a player holding <paramref name="quests" />: its own,
			///     less offers of quests already held (<see cref="ConversationService.SpentOffers" />) and options withdrawn or held
			///     back (<see cref="ConversationService.BlockedOptions" />). With a known <paramref name="player" /> level and the
			///     <paramref name="judgedLevels" />, offers above the player go too (<see cref="ConversationService.OffersAboveLevel" />).
			/// </summary>
			public uint[] Displayed(uint node, IReadOnlyCollection<CharacterQuest> quests, PlayerFacts? player = null, IReadOnlyDictionary<uint, uint>? judgedLevels = null)
			{
				var offered = Options.GetValueOrDefault(node) ?? [];
				var unavailable = new HashSet<uint>(ConversationService.SpentOffers(node, offered, Edges, quests.Select(q => q.QuestId).ToHashSet(),
					quests.Where(q => q.State == QuestState.Completed).Select(q => q.QuestId).ToHashSet(), ContentKeys.GetValueOrDefault(node), ContentKeys.Values));
				unavailable.UnionWith(ConversationService.BlockedOptions(offered, Withdrawals, Requirements, quests));
				if (player?.Level is { } level && judgedLevels != null)
					unavailable.UnionWith(ConversationService.OffersAboveLevel(node, offered, Edges, judgedLevels, level));
				unavailable.UnionWith(BorrowedOffersGone(node, offered, quests, player, judgedLevels));
				return [.. offered.Where(o => !unavailable.Contains(o))];
			}

			private ConversationEdge[]? _allEdges;

			private ConversationEdge[] AllEdges => _allEdges ??= [.. Edges.Values.SelectMany(es => es)];

			/// <summary>
			///     The options of <paramref name="node" /> that no capture clicked there, whose borrowed branch
			///     (<see cref="Pick" />) only grants quests the player holds or, with a known level, quests above it: the
			///     server judges such an offer by where the option leads anywhere in the NPC's dialogue
			///     (<see cref="ConversationService.OptionGrants" />, in <c>ConversationService.UnavailableOffersFor</c>).
			/// </summary>
			private IEnumerable<uint> BorrowedOffersGone(uint node, uint[] offered, IReadOnlyCollection<CharacterQuest> quests, PlayerFacts? player,
				IReadOnlyDictionary<uint, uint>? judgedLevels)
			{
				return ConversationService.BorrowedOffersGone(ContentKeys.GetValueOrDefault(node) ?? "", offered, Edges.GetValueOrDefault(node) ?? [], AllEdges, [.. ContentKeys.Values],
					quests.Select(q => q.QuestId).ToHashSet(),
					quests.Where(q => q.State == QuestState.Completed).Select(q => q.QuestId).ToHashSet(), player?.Level != null ? judgedLevels : null, player?.Level ?? 0);
			}

			/// <summary>
			///     Which offer rule takes <paramref name="option" /> off <paramref name="node" />'s menu: <c>spent</c>
			///     (<see cref="ConversationService.SpentOffers" />), <c>blocked</c> (<see cref="ConversationService.BlockedOptions" />),
			///     <c>level</c> (<see cref="ConversationService.OffersAboveLevel" />), <c>not-on-screen</c> when the screen
			///     does not offer it at all, or null when it is displayed.
			/// </summary>
			public string? HiddenBy(uint node, uint option, IReadOnlyCollection<CharacterQuest> quests, PlayerFacts? player = null,
				IReadOnlyDictionary<uint, uint>? judgedLevels = null)
			{
				var offered = Options.GetValueOrDefault(node) ?? [];
				if (!offered.Contains(option))
					return "not-on-screen";
				if (ConversationService.SpentOffers(node, offered, Edges, quests.Select(q => q.QuestId).ToHashSet(),
					quests.Where(q => q.State == QuestState.Completed).Select(q => q.QuestId).ToHashSet(), ContentKeys.GetValueOrDefault(node), ContentKeys.Values).Contains(option))
					return "spent";
				if (BorrowedOffersGone(node, offered, quests, null, null).Contains(option))
					return "spent";
				if (ConversationService.BlockedOptions(offered, Withdrawals, Requirements, quests).Contains(option))
					return "blocked";
				if (player?.Level is { } level && judgedLevels != null && (ConversationService.OffersAboveLevel(node, offered, Edges, judgedLevels, level).Contains(option) ||
				                                                          BorrowedOffersGone(node, offered, quests, player, judgedLevels).Contains(option)))
					return "level";
				return null;
			}

			/// <summary>The quests the branches below an option of <paramref name="node" /> grant (none for a detour or "Goodbye").</summary>
			public IReadOnlySet<uint> GrantsBelow(uint node, uint option)
			{
				return ConversationService.OfferGrants(node, option, Options.GetValueOrDefault(node) ?? [], Edges) ?? [];
			}

			// The players an option can lead to different screens for: nobody in particular, then each kind its branches are gated on.
			private IEnumerable<PlayerFacts?> Players(uint option)
			{
				return AllEdges.Where(e => e.OptionId == option && e.PlayerGateCount > 0)
					.Select(e => (PlayerFacts?)new PlayerFacts(e.ConditionArchetype, e.ConditionRace, e.ConditionSex, null)).Distinct().Prepend(null);
			}

			// PickConversationEdge: one branch is taken as is, several go to the latest-held gate, else the ungated one. An
			// option never walked out of this screen takes the branches of a screen with the same menu, or borrows its branch
			// from another screen when that is one answer.
			public ConversationEdge? Pick(uint node, uint option, IReadOnlyCollection<CharacterQuest> quests, PlayerFacts? player = null)
			{
				var branches = ForPlayer((Edges.GetValueOrDefault(node) ?? []).Where(e => e.OptionId == option), player);
				if (branches.Length == 0 && option != 0)
				{
					var elsewhere = ForPlayer(Edges.Where(kv => kv.Key != node).SelectMany(kv => kv.Value).Where(e => e.OptionId == option), player);
					var sameMenu = ConversationService.SameMenuBranches(elsewhere, ContentKeys.GetValueOrDefault(node));
					if (!sameMenu.Any(e => e.ConditionQuestId != null))
						return ConversationService.BorrowSameOption(elsewhere, ContentKeys.GetValueOrDefault(node));

					branches = [.. sameMenu];
				}

				return branches.Length switch
				{
					0 => null,
					1 => branches[0],
					_ => ConversationService.PickByLatestQuest(branches, quests) ?? Array.Find(branches, e => e.ConditionQuestId == null)
				};
			}

			// The branches a known player may take (ConversationService.ForPlayer); with no player, every branch, since the
			// audit evaluates no player gate.
			private static ConversationEdge[] ForPlayer(IEnumerable<ConversationEdge> branches, PlayerFacts? player)
			{
				return player == null ? [.. branches] : ConversationService.ForPlayer(branches, player.Archetype, player.Race, player.Sex);
			}

			// OpenRoot, for every trigger, both the first meeting and a repeat one, and every map the NPC's roots name: an
			// NPC who stands on several maps greets on each with that map's roots (ConversationService.EligibleRoots), so
			// Hadrathus's offers of 19527 and 19528 are on his 30200 and 30201 greetings only.
			private IEnumerable<ConversationEntry> Openings(IReadOnlyCollection<CharacterQuest> quests, IReadOnlyDictionary<uint, QuestDefinition> defs,
				IReadOnlySet<uint> followUps)
			{
				var maps = Entries.Select(e => e.MapId).Distinct().ToArray();
				foreach (var trigger in Entries.Select(e => (e.Trigger, e.TriggerWorldObjectId)).Distinct())
				foreach (var repeat in new[] { false, true })
				foreach (var map in maps)
				{
					if (Opening(trigger.Trigger, trigger.TriggerWorldObjectId, repeat, map, quests, [], defs, followUps) is { } opening)
						yield return opening;
				}
			}

			/// <summary>
			///     The greeting <c>ConversationService.OpenRoot</c> serves a player holding <paramref name="quests" /> (with
			///     <paramref name="goalRows" /> for the goals past the first) on <paramref name="mapId" />, or null when it serves
			///     none. A player past every captured state gets the server's any-state greeting
			///     (<see cref="ConversationService.AnyStateGreeting(ConversationEntry[], IReadOnlyCollection{ConversationEdge}, IReadOnlySet{uint}, IReadOnlyDictionary{uint, QuestDefinition}, IReadOnlyDictionary{uint, uint}, uint, IReadOnlySet{uint})" />)
			///     when <paramref name="level" /> and <paramref name="judgedLevels" /> are given, and null without them.
			/// </summary>
			public ConversationEntry? Opening(ConversationTrigger trigger, uint? worldObjectId, bool repeat, uint? mapId, IReadOnlyCollection<CharacterQuest> quests,
				IReadOnlyCollection<CharacterQuestGoal> goalRows, IReadOnlyDictionary<uint, QuestDefinition> defs, IReadOnlySet<uint> followUps, uint? level = null,
				IReadOnlyDictionary<uint, uint>? judgedLevels = null)
			{
				var roots = ConversationService.EligibleRoots(Entries.Where(e => e.Trigger == trigger && e.TriggerWorldObjectId == worldObjectId).ToArray(), mapId);
				if (roots.Length == 0)
					return null;

				var withDefs = quests.Where(q => defs.ContainsKey(q.QuestId)).Select(q => (Quest: q, Def: defs[q.QuestId])).ToArray();
				var eligible = Array.FindAll(roots, r => r.RepeatGreeting == null || r.RepeatGreeting == repeat);
				if (eligible.Length == 0)
					eligible = roots;

				var active = withDefs.Where(q => q.Quest.State == QuestState.Active).ToArray();
				var atGoal = ConversationService.AtCurrentGoal(eligible, active, goalRows);
				var opening = ConversationService.PickByLatestQuest(ConversationService.AimedAt(atGoal, withDefs, TemplateId, Name), quests);
				if (opening == null)
				{
					if (ConversationService.PastTheGates(eligible, withDefs.Where(q => q.Quest.State == QuestState.Completed), TemplateId, Name))
						opening = level is { } l && judgedLevels != null
							? ConversationService.AnyStateGreeting(eligible, AllEdges, quests.Select(q => q.QuestId).ToHashSet(), defs, judgedLevels, l, followUps)
							: null;
					else
						opening = Array.Find(eligible, r => r.ConditionQuestId == null);
				}

				if (opening == null)
					return null;

				var blocked = ConversationService.BlockedOptions(eligible.SelectMany(r => Options.GetValueOrDefault(r.NodeId) ?? []).Distinct(), Withdrawals, Requirements,
					quests);
				return ConversationService.FullestMenu(opening, eligible, Edges, defs, blocked, TemplateId, Name, followUps);
			}
		}
	}
}
