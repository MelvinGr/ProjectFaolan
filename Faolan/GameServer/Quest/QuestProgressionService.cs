using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Dialogue;
using Faolan.Core.Network.Codecs.Quest;
using Faolan.Core.Progression;
using Faolan.Core.Network.Server.ChatServer;
using Faolan.GameServer.Economy;
using Faolan.GameServer.Progression;
using Faolan.GameServer.Scripting;
using Faolan.GameServer.World;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.Quest
{
	/// <summary>
	///     The multi-stage quest-chain supersession engine. Each stage of a chain is its own quest id; completing a
	///     stage's goal supersedes it with the next.
	/// </summary>
	/// <remarks>
	///     <para>
	///         The captured wire sequence (Blablatest_..._casilda_quest_first_stage, fr1356/1446/1605) is:
	///     </para>
	///     <code>
	///     QuestGoal(completing, goalId, required)   the objective counter hits its required count
	///     QuestIIR(completing, StateActive=2)       journal: active or update
	///     QuestIIR(completing, StateCompleted=4)    journal: completed
	///     QuestFullUpdate(next)                     supersession: the client swaps the displayed quest to the next stage
	///     </code>
	///     <para>
	///         The wire output is identical for every goal type; the type (Kill, LootFromNpc, TalkToNpc, Escort) only
	///         selects which server trigger matches, so the three trigger owners - CombatService for a kill,
	///         LootService for a corpse bag, ConversationService for a talk - all funnel through this one engine. The
	///         Tortage intro chain is 13479 (kill Tuut) -&gt; 13563 (loot Tuut's bag) -&gt; 13480 (talk Casilda) -&gt;
	///         12407 (escort) -&gt; end.
	///     </para>
	/// </remarks>
	public sealed class QuestProgressionService : INightQuests
	{
		// How close, in horizontal world units, the player must get to a ReachArea goal's marker to solve it. The markers
		// are approximate - Shipwrecked's "Enter the jungle" is at 416/701, about 28 u off the spawn-to-Saddur path - so
		// this is generous enough to fire while walking past, yet far enough (94 u) not to trip at the spawn.
		private const float ReachRadius = 40f;

		// How close a placed NPC must stand to a ReachArea goal's marker for the goal to be "go and see them" rather than
		// a place: Laranga stands 0.5 u from "The City of Tortage"'s pin, Varinia 0.3 u and Zefat 1.0 u from theirs,
		// and the next nearest NPC to any reach pin is 4.5 u off.
		internal const float MarkerNpcRadius = 2f;
		private readonly IChatServerDispatcher _agents;
		private readonly IDatabaseRepository _database;

		// The inventory half of a hand-in: a Deliver goal takes what it hands over. Reached through the economy port,
		// like every other cross-cutting outbound operation.
		private readonly IEconomyOutbound _economy;
		private readonly ILogger _logger;
		private readonly IQuestOutbound _outbound;
		private readonly QuestRewardService _rewards;
		private readonly TortageIntroService _tortageIntro;

		// A reach goal with an in-world cutscene is asked about rather than solved: the player's Play/Skip answer solves it.
		private readonly QuestCutsceneService _cutscenes;

		// A quest line ending is one of retail's daily challenges, and the tick rides the completion it is measured
		// against - see DailyChallengeService for why the hook is the chain end rather than every stage.
		private readonly DailyChallengeService _dailyChallenges;

		// A satisfied goal may have a scene behind it (QuestGoalSceneCatalog). Optional: a headless run plays none.
		private readonly QuestGoalSceneService? _goalScenes;

		public QuestProgressionService(IDatabaseRepository database, IQuestOutbound outbound, IEconomyOutbound economy, TortageIntroService tortageIntro,
			IChatServerDispatcher agents, QuestRewardService rewards, DailyChallengeService dailyChallenges, QuestCutsceneService cutscenes, ILogger logger,
			QuestGoalSceneService? goalScenes = null)
		{
			_cutscenes = cutscenes;
			_goalScenes = goalScenes;
			_database = database;
			_outbound = outbound;
			_economy = economy;
			_tortageIntro = tortageIntro;
			_agents = agents;
			_rewards = rewards;
			_dailyChallenges = dailyChallenges;
			_logger = logger;
		}

		/// <summary>
		///     Accepts a quest for the player: persists it active with its first objective seeded, and returns the
		///     definition so the caller can render it.
		/// </summary>
		/// <remarks>
		///     Lives here rather than on the dialogue service because a grant has two callers: a conversation node that
		///     hands the quest over, and a team-mate's accepted quest share. <paramref name="source" /> is for the log line
		///     only.
		/// </remarks>
		/// <returns>
		///     Null when the player already holds the quest - accepting twice must not re-grant - or when it has no
		///     definition. The state is persisted either way; there is simply nothing to draw.
		/// </returns>
		public async Task<QuestDefinition?> Grant(INetworkClient client, uint questId, string source)
		{
			var character = client.Session.Character;

			var existing = await _database.GetCharacterQuests(character.Id);
			if (existing.Any(q => q.QuestId == questId))
				return null; // already accepted (active) or completed - don't re-grant

			var def = await _database.GetQuestDefinition(questId);

			// Seed the quest's first objective so kills can advance it: GoalRequired is the goal record's decoded count
			// (QuestGoalDefinition.RequiredCount) and GoalTargetName the seeded kill target (QuestGoalDefinition.TargetName,
			// which is server-side and sourced per quest because it is not on the wire). With both set, AdvanceKillGoals
			// matches a kill of that NPC and advances or completes the quest - Casilda's 13479 is kill 1 "Scavenger Tuut".
			// A talk or collect goal leaves TargetName null, so there is no kill matching and the count is 0.
			var firstGoal = def == null ? null : QuestProgress.InPlayOrder(def.Goals).FirstOrDefault();
			var goalRequired = firstGoal is { RequiredCount: > 0 }
				? firstGoal.RequiredCount
				: 0u;
			var goalTargetName = firstGoal?.TargetName;

			await _database.SetCharacterQuest(character.Id, questId, QuestState.Active, goalRequired: goalRequired, goalTargetName: goalTargetName);
			_outbound.ForgetQuestMarkers(character.Id);
			// The pending reach goals are cached at the player's first move, so a visit quest taken after it would
			// otherwise stay unseen until the next map change.
			_outbound.InvalidateReachGoals(client);
			if (def != null)
				await GrantHandedOverItems(client, def);
			_logger.LogInformation("Quest {QuestId} granted to {Name} from {Source} (goalRequired={Req}, target={Target}).", questId, character.Name, source, goalRequired,
				goalTargetName ?? "-");
			return def;
		}

		// The two retail grant packets in order: the QuestLogList, which populates the J-panel with all active quests
		// and the just-granted one tracked first, then the QuestFullUpdate carrying that quest's detail. Both the order
		// and the presence matter - the list is what makes the quest appear in the log at all.
		public async Task SendGrantPackets(INetworkClient client, QuestDefinition grantDef, bool announce = false)
		{
			var character = client.Session.Character;
			var active = await _database.GetCharacterQuests(character.Id, QuestState.Active);
			var ids = new List<uint>
			{
				grantDef.QuestId
			};
			ids.AddRange(active.Where(q => q.QuestId != grantDef.QuestId).Select(q => q.QuestId));

			await _outbound.SendQuestLogList(client, grantDef, ids);
			await _outbound.SendQuestFullUpdate(client, grantDef, announce: announce);
		}

		/// <summary>
		///     The player used a world object that starts a quest (<see cref="QuestStartObjectCatalog" />): grants the quest
		///     and announces it, and calls <paramref name="acknowledge" /> ahead of the quest packets, where retail acks the
		///     use.
		/// </summary>
		/// <returns>False when the object starts no quest, or one the player already holds or has done.</returns>
		public async Task<bool> TryStartFromObject(INetworkClient client, uint worldObjectId, Func<Task> acknowledge)
		{
			if (QuestStartObjectCatalog.ForWorldObject(worldObjectId) is not { } questId ||
			    await Grant(client, questId, $"world object {worldObjectId}") is not { } def)
				return false;

			await acknowledge();
			await SendGrantPackets(client, def, announce: true);
			await _outbound.RefreshQuestVisibility(client);
			return true;
		}

		/// <summary>
		///     A kill of the NPC by the player: advances any active kill goal targeting it.
		/// </summary>
		/// <remarks>
		///     Matched primarily by the stable template id, which is the goal's TrailingRefId, with the name as a fallback
		///     and category membership for a goal that names a kind of creature - see QuestProgress.MatchingKillGoal. A null
		///     <paramref name="templateId" /> means no type id is known, so the match is by name only.
		/// </remarks>
		public Task AdvanceKillGoals(INetworkClient client, uint? templateId, string npcName)
		{
			return Advance(client, QuestGoalType.Kill, npcName, templateId);
		}

		/// <summary>
		///     The player received <paramref name="grantedItemId" /> out of <paramref name="sourceNpcName" />'s corpse bag:
		///     advances the loot-from-NPC goal that asks for exactly that item from exactly that NPC.
		/// </summary>
		/// <remarks>
		///     Called per granted item, not per loot action: the goal is satisfied by holding the quest item rather than by
		///     having opened the bag it was in, so a take that failed to reach the backpack - a full bag returns the item -
		///     advances nothing.
		/// </remarks>
		public Task AdvanceLootGoals(INetworkClient client, string sourceNpcName, uint grantedItemId, uint? sourceTemplateId = null)
		{
			return Advance(client, QuestGoalType.LootFromNpc, sourceNpcName, grantedItemId, npcTemplateId: sourceTemplateId);
		}

		/// <summary>
		///     The player opened <paramref name="npcName" />'s greeting: advances any active talk goal targeting it.
		/// </summary>
		/// <remarks>
		///     <paramref name="npcTemplateId" /> is the greeted NPC's stable type; the name stays for goals with no
		///     resolved template, since the greeter may be on a map whose creatures are not imported.
		/// </remarks>
		/// <param name="includeDeliveries">
		///     False leaves the hand-in goals for the trade window (<see cref="HandInItems" />): retail takes the items and
		///     satisfies those goals only once the client answers <c>KnubotFinishTrade</c>, not on the greeting.
		/// </param>
		/// <param name="grantedHere">
		///     The quests the NPC's own dialogue grants. A quest whose successor is one of them is finished by that
		///     dialogue: its spoken goals for this NPC wait for the answer that grants the successor
		///     (<paramref name="finishing" />) rather than being met on the greeting. Tina's "Ask Tina about Nadini" (10287
		///     goal 7363) is met as the player takes "Then I'll see you tonight. (Night)", the answer that grants 10915, two
		///     screens after the Nadini question - a 1-10 barbarian capture, frame 32587. Hand-ins are not held back: they
		///     stay with the trade window.
		/// </param>
		/// <param name="finishing">
		///     The quest an answer is granting: only the quests it succeeds advance, their held-back goals included.
		/// </param>
		public async Task AdvanceTalkGoals(INetworkClient client, string npcName, uint? npcTemplateId = null, bool includeDeliveries = true, IReadOnlySet<uint>? grantedHere = null,
			uint? finishing = null)
		{
			// A successor the player already has is never granted here, so its answer would not come to finish the quest.
			var toGrant = grantedHere is { Count: > 0 } && client.Session.Character is { } character
				? grantedHere.Except((await _database.GetCharacterQuests(character.Id)).Select(q => q.QuestId)).ToHashSet()
				: grantedHere;
			await Advance(client, QuestGoalType.TalkToNpc, npcName, npcTemplateId: npcTemplateId, includeDeliveries: includeDeliveries,
				talkFilter: (def, goal) => QuestCutsceneCatalog.ForGoal(goal.GoalId)?.DialogueTrigger == null && (finishing is { } next
					? def.NextQuestId == next
					: QuestProgress.IsDelivery(goal) || def.NextQuestId is not { } successor || toGrant == null || !toGrant.Contains(successor)));
		}

		/// <summary>
		///     The player targeted <paramref name="npcName" />: advances any active find goal aimed at it
		///     (<see cref="QuestGoalType.SelectNpc" />).
		/// </summary>
		public Task AdvanceSelectGoals(INetworkClient client, string npcName, uint npcTemplateId)
		{
			return Advance(client, QuestGoalType.SelectNpc, npcName, npcTemplateId: npcTemplateId);
		}

		/// <summary>
		///     The player used an NPC that has nothing to say: meets an active goal aimed at it that spends an item the
		///     player holds. True when there was one.
		/// </summary>
		/// <remarks>
		///     "Use the Cure on a Sailor" (17844, goal 12037): the click on a Diseased Sailor opens no window, the cure
		///     leaves the quest bag and the quest completes (a level 19-20 necromancer capture, 1084.1-1088.2 s).
		/// </remarks>
		public async Task<bool> TryUseItemOnNpc(INetworkClient client, string npcName, uint npcTemplateId)
		{
			if (client.Session.Character is not { } character)
				return false;

			foreach (var (quest, def) in await _database.GetCharacterQuestsWithDefinitions(character.Id, QuestState.Active))
			{
				var goals = QuestProgress.MatchingGoals(def.Goals, QuestGoalType.TalkToNpc, npcName, npcTemplateId).Where(g => g.SpentItemId != null).ToList();
				if (goals.Count == 0 || await FirstOpenGoal(character.Id, quest, def, goals) is not { SpentItemId: { } item } || await HeldCount(character.Id, item) == 0)
					continue;

				await Advance(client, QuestGoalType.TalkToNpc, npcName, npcTemplateId: npcTemplateId, talkFilter: (_, goal) => goal.SpentItemId == item, itemUsedOnNpc: true);
				return true;
			}

			return false;
		}

		/// <summary>
		///     What the trade window asks for when the player hands <paramref name="npcName" /> the goods: one entry per
		///     open delivery goal aimed at the NPC whose item the player holds, in goal order.
		/// </summary>
		/// <remarks>
		///     Each entry names the item by the goal's ACGHash (<see cref="QuestProgress.TargetAcgHash" />), wants the goal's
		///     count, and points at the quest-bag slot that holds it. The Blacksmith's stall items are 2QP2, UMPE and XYGX in
		///     goal order (6509, 6516, 6517), each at its own slot. A level 1-10 barbarian capture, frame 46689.
		/// </remarks>
		public async Task<List<KnubotTradeItem>> HandInItems(INetworkClient client, string npcName, uint? npcTemplateId = null)
		{
			var items = new List<KnubotTradeItem>();
			var character = client.Session.Character;
			if (character == null)
				return items;

			var held = await _database.GetCharacterItems(character.Id);
			foreach (var (quest, def) in await _database.GetCharacterQuestsWithDefinitions(character.Id, QuestState.Active))
			{
				var talks = QuestProgress.MatchingGoals(def.Goals, QuestGoalType.TalkToNpc, npcName, npcTemplateId).Where(QuestProgress.IsDelivery).ToList();
				if (talks.Count == 0 || await FirstOpenGoal(character.Id, quest, def, talks) is not { } first)
					continue;

				foreach (var goal in await OpenGoalsOfPhase(character.Id, quest, def, first, talks))
				{
					var itemId = QuestProgress.DeliveryItemId(goal);
					var item = held.Where(i => i.TemplateId == itemId).OrderBy(i => i.Container == ContainerKind.Quest ? 0 : 1).ThenBy(i => i.Slot).FirstOrDefault();
					if (item == null || await GoalProgressOf(character.Id, quest, def, goal) >= GoalRequired(quest, def, goal))
						continue;

					items.Add(new KnubotTradeItem(QuestProgress.TargetAcgHash(goal) ?? "", 0, GoalRequired(quest, def, goal), (uint)item.Container, character.Id, (uint)item.Slot));
				}
			}

			return items;
		}

		/// <summary>
		///     Whether the player owes <paramref name="npcName" /> a delivery they cannot make yet: an active quest has an
		///     open delivery goal aimed at the NPC whose earlier goals are not met, or whose items they do not hold in full.
		/// </summary>
		/// <remarks>
		///     Retail's hand-in is the NPC's "hand them over" line, a trade window, and the goods leaving the bag before the
		///     goal is met and the quest moves on: Turach's "Oh? Faster than I'd feared, too. Hand them over.", then
		///     KnubotStartTrade, KnubotFinishTrade, the Quarry Stonebrick removed and The Quarry (12371) goal 3497 met (a
		///     level 1-10 barbarian capture, frames 30830-30858). Every capture reaches it holding the goods; a hand-in the
		///     player cannot pay is never served.
		/// </remarks>
		public async Task<bool> OwesUnpayableDelivery(Character? character, string npcName, uint? npcTemplateId = null)
		{
			if (character == null)
				return false;

			foreach (var (quest, def) in await _database.GetCharacterQuestsWithDefinitions(character.Id, QuestState.Active))
			{
				var deliveries = QuestProgress.MatchingGoals(def.Goals, QuestGoalType.TalkToNpc, npcName, npcTemplateId).Where(QuestProgress.IsDelivery).ToList();
				if (deliveries.Count == 0 || await FirstOpenGoal(character.Id, quest, def, deliveries) is not { } first ||
				    await GoalProgressOf(character.Id, quest, def, first) >= GoalRequired(quest, def, first))
					continue; // nothing owed to this NPC on this quest

				foreach (var earlier in def.Goals.Where(g => g.Phase < first.Phase && !g.Partial))
					if (await GoalProgressOf(character.Id, quest, def, earlier) < GoalRequired(quest, def, earlier))
						return true;

				foreach (var goal in await OpenGoalsOfPhase(character.Id, quest, def, first, deliveries))
					if (await HeldCount(character.Id, QuestProgress.DeliveryItemId(goal)) < GoalRequired(quest, def, goal))
						return true;
			}

			return false;
		}

		/// <summary>
		///     The escort reached its destination: completes any active Escort goal for the escortee template.
		/// </summary>
		/// <remarks>
		///     <para>
		///         Retail ends the Tortage escort when the player uses the city door, decoded from both beach-to-city
		///         captures: c2s UseObject, then QuestGoal 12407/3544 1/1, then QuestIIR Active and Completed, and only
		///         then does Casilda's farewell open. The door is the trigger and the conversation is a consequence.
		///     </para>
		///     <para>
		///         Which door is data-driven: the object that opens the escortee's server-opened farewell is the object the
		///         escort was leading to (ConversationNode.TriggerWorldObjectId), so the caller resolves the NPC from the
		///         used object and this only completes the goal.
		///     </para>
		///     <para>
		///         Matched by the escortee's template id, which is what an Escort goal's TrailingRefId holds (Casilda 9411
		///         on quest 12407, the only escort in the shipped data, resolving to a real NpcTemplate). That is not true
		///         of the other name-targeted goal types: a TalkToNpc goal's TrailingRefId is the item the player hands
		///         over, and a LootFromNpc goal carries none at all, so those two still match by name - see
		///         ConversationService.TryReplayConversation and QuestProgress.MatchingLootGoal.
		///     </para>
		/// </remarks>
		public Task AdvanceEscortGoals(INetworkClient client, uint npcTemplateId)
		{
			return Advance(client, QuestGoalType.Escort, null!, npcTemplateId);
		}

		/// <summary>
		///     The player broke a destructible world object of kind <paramref name="displayId" /> (its
		///     <c>WorldObject.DisplayId</c>): advances the DestroyObject goal that asks for that kind.
		/// </summary>
		public Task AdvanceDestroyGoals(INetworkClient client, uint displayId)
		{
			return Advance(client, QuestGoalType.DestroyObject, null!, displayId);
		}

		/// <summary>
		///     The player used a world object - a door, a gate, a lever: completes any active goal that is about using that
		///     object. Called from the same <c>UseDynel</c> choke point the escort hand-off uses, on the begin phase only.
		/// </summary>
		/// <remarks>
		///     The Acheronian Gate is the case it exists for. "Unlock the Acheronian gate" (12369/3492) is not a ReachArea
		///     goal: the gate stands on its own marker, so a proximity reading would complete the objective before the key
		///     had been looted and without the gate ever being touched. Retail's order is unambiguous - target the gate,
		///     send the use, and only then does the goal tick (`Hoxxling_mage-heraldofxotli_login_gameplay` fr12193 select,
		///     fr12196 use, fr12204 goal 3492 1/1).
		///     <para>
		///         Called on every phase of the use, not only the begin phase: a click on the gate with the key in hand
		///         has arrived as a single record that was not the begin phase, opened the gate and credited nothing. The
		///         re-fire guard in Advance (a satisfied goal is skipped) keeps a two-phase click from counting twice.
		///     </para>
		/// </remarks>
		/// <param name="announceLock">
		///     Whether a refusal for a missing key says "It is locked" - true on the begin phase only, so a two-phase click
		///     on a locked gate answers once.
		/// </param>
		public async Task AdvanceUseObjectGoals(INetworkClient client, uint worldObjectId, bool announceLock = true)
		{
			var characterId = client.Session.Character.Id;
			if (!announceLock && await IsLockedByQuest(characterId, worldObjectId))
				return;

			var named = await UseGoalObject(characterId, worldObjectId);
			if (await CountedUseGoal(characterId, named) is not { } counted)
			{
				await Advance(client, QuestGoalType.UseWorldObject, null!, named);
				return;
			}

			// A goal that counts several objects takes each of them once. A use that cannot count yet does not spend it.
			var (quest, def, goal) = counted;
			if (await PhaseOpen(characterId, quest, def, goal) && await HoldsRequiredItem(characterId, goal) &&
			    !_objectsUsed.TryAdd((characterId, goal.GoalId, worldObjectId), 0))
				return;

			await Advance(client, QuestGoalType.UseWorldObject, null!, named);
		}

		// The objects each character has used for a goal that counts several of them, by (character, goal, object).
		private readonly System.Collections.Concurrent.ConcurrentDictionary<(uint, uint, uint), byte> _objectsUsed = new();

		/// <summary>
		///     The object a use goal names for the one the player used: the object itself, or, where an open goal counts
		///     several uses, the named object of the same kind (<c>WorldObject.DisplayId</c>) on the same map.
		/// </summary>
		/// <remarks>
		///     "Free Stygian Soldiers" (12827, goal 4399) counts three Slave Cages and "Cut down Dead Bodies from Poles"
		///     (4443) three Impaled Soldiers, each a separate object; retail ticks once per object, and a second use of the
		///     same cage adds nothing (a level 40-41 barbarian capture).
		/// </remarks>
		private async Task<uint> UseGoalObject(uint characterId, uint worldObjectId)
		{
			foreach (var (_, def) in await _database.GetCharacterQuestsWithDefinitions(characterId, QuestState.Active))
				foreach (var goal in def.Goals.Where(g => g is { GoalType: QuestGoalType.UseWorldObject, RequiredCount: > 1, TargetWorldObjectId: not null, MapId: not null }))
				{
					if (goal.TargetWorldObjectId == worldObjectId)
						return worldObjectId;

					var objects = await _database.GetWorldObjects(goal.MapId!.Value);
					var used = objects.FirstOrDefault(o => o.Id == worldObjectId);
					var named = objects.FirstOrDefault(o => o.Id == goal.TargetWorldObjectId);
					if (used != null && named != null && used.DisplayId is > 0 && used.DisplayId == named.DisplayId)
						return named.Id;
				}

			return worldObjectId;
		}

		/// <summary>The goal a use of <paramref name="worldObjectId" /> is for: the first unfinished one on it, else the first.</summary>
		/// <remarks>
		///     One object can carry several goals in turn: the five parts of "A Fiendish Creation" (15017) all go on the Altar
		///     of Havoc, each use closing the next step (a level 41 barbarian capture, frames 91527-91955).
		/// </remarks>
		private async Task<QuestGoalDefinition?> UseObjectGoal(uint characterId, CharacterQuest quest, QuestDefinition def, uint worldObjectId)
		{
			var open = def.Goals.ToList();
			while (QuestProgress.MatchingUseObjectGoal(open, worldObjectId) is { } goal)
			{
				if (await GoalProgressOf(characterId, quest, def, goal) < GoalRequired(quest, def, goal))
					return goal;
				open.Remove(goal);
			}

			return QuestProgress.MatchingUseObjectGoal(def.Goals, worldObjectId);
		}

		private async Task<(CharacterQuest Quest, QuestDefinition Def, QuestGoalDefinition Goal)?> CountedUseGoal(uint characterId, uint worldObjectId)
		{
			foreach (var (quest, def) in await _database.GetCharacterQuestsWithDefinitions(characterId, QuestState.Active))
				if (await UseObjectGoal(characterId, quest, def, worldObjectId) is { RequiredCount: > 1 } goal)
					return (quest, def, goal);

			return null;
		}

		/// <summary>
		///     Starts a quest camera path's goal clock: true when <paramref name="path" />'s goal is open for the player
		///     and no run of it is already under way, in which case the goal is solved
		///     <see cref="QuestCameraPath.DurationSeconds" /> from now on the player's zone loop. The caller plays the
		///     path; see <see cref="QuestCameraPathCatalog" />.
		/// </summary>
		public async Task<bool> TryStartCameraPath(INetworkClient client, QuestCameraPath path, Func<Func<Task>, Task> onZoneLoop)
		{
			var characterId = client.Session.Character.Id;
			if (!await GoalOpen(characterId, path.QuestId, path.GoalId) || await GoalSolved(characterId, path.QuestId, path.GoalId) ||
			    !_cameraPathsRunning.TryAdd((characterId, path.GoalId), 0))
				return false;

			Task.RunAfter(TimeSpan.FromSeconds(path.DurationSeconds), () => onZoneLoop(async () =>
			{
				_cameraPathsRunning.TryRemove((characterId, path.GoalId), out _);
				if (client.Session.Character?.Id == characterId)
					await SolveGoal(client, path.GoalId);
			}), _logger);
			return true;
		}

		private async Task<bool> GoalOpen(uint characterId, uint questId, uint goalId)
		{
			foreach (var (quest, def) in await _database.GetCharacterQuestsWithDefinitions(characterId, QuestState.Active))
				if (quest.QuestId == questId && def.Goals.FirstOrDefault(g => g.GoalId == goalId) is { } goal)
					return await PhaseOpen(characterId, quest, def, goal);

			return false;
		}

		/// <summary>Whether <paramref name="goal" />'s earlier phases are done, so it can advance (<c>QuestProgress.PhaseOpen</c>).</summary>
		private async Task<bool> PhaseOpen(uint characterId, CharacterQuest quest, QuestDefinition def, QuestGoalDefinition goal)
		{
			return QuestProgress.PhaseOpen(def.Goals, goal, await ProgressAfterTick(characterId, quest, def, goal, await GoalProgressOf(characterId, quest, def, goal)));
		}

		private async Task<bool> GoalSolved(uint characterId, uint questId, uint goalId)
		{
			foreach (var (quest, def) in await _database.GetCharacterQuestsWithDefinitions(characterId, QuestState.Active))
				if (quest.QuestId == questId && def.Goals.FirstOrDefault(g => g.GoalId == goalId) is { } goal)
					return await GoalProgressOf(characterId, quest, def, goal) >= GoalRequired(quest, def, goal);
			return false;
		}

		/// <summary>
		///     Asks the Play/Skip question of a cutscene played on using <paramref name="worldObjectId" />, when the player
		///     holds that scene's goal open. True means the question is out (or already was): the use does nothing else.
		/// </summary>
		/// <remarks>
		///     For the King's volcano scene: retail asks 16 ms after echoing the use of the blood supply, with nothing of
		///     the object's own action between (a level 20-21 barbarian capture, frames 101215-101217), so the use neither
		///     teleports nor opens. Once the goal is solved the object is an ordinary object again.
		/// </remarks>
		public async Task<bool> TryAskUseObjectCutscene(INetworkClient client, uint worldObjectId)
		{
			var character = client.Session.Character;
			if (character == null)
				return false;

			foreach (var scene in QuestCutsceneCatalog.ForUseObject(worldObjectId))
			{
				foreach (var (quest, def) in await _database.GetCharacterQuestsWithDefinitions(character.Id, QuestState.Active))
				{
					var goal = def.Goals.FirstOrDefault(g => g.GoalId == scene.GoalId);
					if (goal == null || await GoalProgressOf(character.Id, quest, def, goal) >= GoalRequired(quest, def, goal))
						continue;

					return await _cutscenes.TryAsk(client, scene.GoalId);
				}
			}

			return false;
		}

		// The camera paths whose goal clock is running, by (character, goal): a second use of the crane meanwhile
		// plays nothing.
		private readonly System.Collections.Concurrent.ConcurrentDictionary<(uint, uint), byte> _cameraPathsRunning = new();

		/// <summary>
		///     The player's rank in the named faction, or null when that cannot be answered - which is the case while there
		///     is no faction and reputation system.
		/// </summary>
		/// <remarks>
		///     This is the one place that changes when there is one. Null means "not met" in
		///     QuestProgress.PreconditionMet, so the three rank-gated goals stay inert and start working the moment this
		///     can answer, with no goal re-wired and no capture re-harvested.
		/// </remarks>
		private static uint? ResolveFactionRank(string factionTitle)
		{
			return null;
		}

		/// <summary>
		///     Whether the player still needs <paramref name="itemTemplateId" /> for a quest: an active quest has an unfinished
		///     goal that is satisfied by receiving it - a LootFromNpc goal naming it as its QuestItemId, or a CollectItem goal
		///     naming it in its TrailingRefId. The item a UseWorldObject goal wants in hand counts while the player holds none.
		/// </summary>
		/// <remarks>
		///     The loot window asks this when it opens: a quest item the looter no longer needs is taken out of the bag
		///     first (<c>LootService.OpenLootBag</c>). A query with no side effects.
		///     <para>
		///         The arms and the Mystical Source "A Fiendish Creation" (15017) and "The Spark of Life" (15018) put on the
		///         Altar of Havoc come from the Preservers and Fenyang with no collect goal of their own (a level 41
		///         barbarian capture).
		///     </para>
		/// </remarks>
		public async Task<bool> NeedsQuestItem(uint characterId, uint itemTemplateId)
		{
			if (itemTemplateId == 0)
				return false;

			foreach (var (quest, def) in await _database.GetCharacterQuestsWithDefinitions(characterId, QuestState.Active))
			{
				foreach (var goal in def.Goals.Where(g => g.GoalType == QuestGoalType.LootFromNpc && g.QuestItemId == itemTemplateId
				                                          || g.GoalType == QuestGoalType.CollectItem && g.TrailingRefId == itemTemplateId))
				{
					if (await GoalProgressOf(characterId, quest, def, goal) < GoalRequired(quest, def, goal))
						return true;
				}

				foreach (var goal in def.Goals.Where(g => QuestProgress.RequiredHeldItemId(g) == itemTemplateId))
				{
					if (await GoalProgressOf(characterId, quest, def, goal) < GoalRequired(quest, def, goal) && !await HoldsRequiredItem(characterId, goal))
						return true;
				}
			}

			return false;
		}

		/// <summary>
		///     Whether a quest keeps this world object shut for the player: an active, unfinished goal is about using it
		///     and wants an item in hand that the player is not holding - the Acheronian Gate without its key.
		/// </summary>
		/// <remarks>
		///     A query with no side effects, so the use path can ask it on every phase of the click: the begin phase is
		///     where <see cref="AdvanceUseObjectGoals" /> answers "It is locked", and no other phase may open the gate
		///     either. Opening it anyway reads as the objective solved while the credit never comes and the key is
		///     still lying in its bag.
		/// </remarks>
		public async Task<bool> IsLockedByQuest(uint characterId, uint worldObjectId)
		{
			worldObjectId = await UseGoalObject(characterId, worldObjectId);
			foreach (var (quest, def) in await _database.GetCharacterQuestsWithDefinitions(characterId, QuestState.Active))
			{
				var goal = await UseObjectGoal(characterId, quest, def, worldObjectId);
				if (goal == null || await HoldsRequiredItem(characterId, goal))
					continue;

				if (await GoalProgressOf(characterId, quest, def, goal) < GoalRequired(quest, def, goal))
					return true;
			}

			return false;
		}

		/// <summary>
		///     Whether the player holds an active quest with an objective on <paramref name="mapId" /> - what opens a
		///     quest-instance door (<c>WorldObject.QuestEntryOnly</c>) whose destination is that map.
		/// </summary>
		public async Task<bool> HoldsQuestOnMap(uint characterId, uint mapId)
		{
			foreach (var (_, def) in await _database.GetCharacterQuestsWithDefinitions(characterId, QuestState.Active))
				if (def.Goals.Any(g => g.MapId == mapId))
					return true;

			return false;
		}

		/// <summary>
		///     Whether the player has completed <paramref name="questId" /> - what opens a door that waits for a quest
		///     (<c>WorldObject.EntryAfterQuestId</c>).
		/// </summary>
		public async Task<bool> HasCompletedQuest(uint characterId, uint questId)
		{
			return (await _database.GetCharacterQuestsWithDefinitions(characterId, QuestState.Completed)).Any(q => q.Quest.QuestId == questId);
		}

		/// <summary>
		///     Whether the player is currently escorting the NPC template - an active quest with an unfinished Escort goal
		///     pointing at it through the goal's TrailingRefId.
		/// </summary>
		/// <remarks>
		///     The caller needs this before advancing, to tell the one door use that ends an escort from every later use of
		///     the same door: the farewell plays once, and the zone line behaves normally afterwards.
		/// </remarks>
		public async Task<bool> HasActiveEscortGoal(uint characterId, uint npcTemplateId)
		{
			foreach (var (quest, def) in await _database.GetCharacterQuestsWithDefinitions(characterId, QuestState.Active))
			{
				var goal = def.Goals.FirstOrDefault(g => g.GoalType == QuestGoalType.Escort && g.TrailingRefId == npcTemplateId);
				if (goal == null)
					continue;

				if (await GoalProgressOf(characterId, quest, def, goal) < GoalRequired(quest, def, goal))
					return true;
			}

			return false;
		}

		/// <summary>
		///     The ReachArea goals the player still needs to reach, as in-memory targets for the move-handler proximity
		///     check (WorldEntity.PendingReachGoals).
		/// </summary>
		/// <remarks>
		///     Loaded once at the first move so the per-move test hits no database. Goals already solved are skipped, so a
		///     relog past the area does not re-fire, as is every non-ReachArea goal. A ReachArea goal has no TargetName:
		///     its objective is the (MapId, MarkerX, MarkerY) point, which is the objective's world location.
		/// </remarks>
		public async Task<List<ReachGoalTarget>> LoadReachGoals(uint characterId)
		{
			var targets = new List<ReachGoalTarget>();
			foreach (var (quest, def) in await _database.GetCharacterQuestsWithDefinitions(characterId, QuestState.Active))
			{
				foreach (var goal in def.Goals.Where(g => g.GoalType == QuestGoalType.ReachArea || QuestReachSpots.ForGoal(g.GoalId) != null))
				{
					// A goal met by holding out there, not by arriving (ConarchNight).
					if (ConarchNightCatalog.IsStand(goal.GoalId))
						continue;

					// A goal a camera path owns is solved when its path has run, never by walking near its marker.
					if (QuestCameraPathCatalog.ForGoal(goal.GoalId) != null)
						continue;

					var required = GoalRequired(quest, def, goal);
					if (await GoalProgressOf(characterId, quest, def, goal) >= required)
						continue; // already reached

					// A cutscene asked on the use of a world object is that use's to ask (TryAskUseObjectCutscene), never a
					// spot's: For the King's goal row is typed ReachArea with its pin on the blood supply, which would ask
					// as the player walked up to it.
					if (QuestCutsceneCatalog.ForGoal(goal.GoalId) is { TriggerWorldObjectId: not null })
						continue;

					// A spot retail's region script measures and the client data does not ship, in a cylinder
					// (QuestReachSpots): the goal's row is untyped, so the spot is its whole trigger.
					if (QuestReachSpots.ForGoal(goal.GoalId) is { } measured)
					{
						var spot = measured.Spot;
						targets.Add(new ReachGoalTarget(quest.QuestId, goal.GoalId, measured.MapId, spot.Center.X, spot.Center.Z, spot.Radius * spot.Radius,
							Center: spot.Center, HalfHeight: spot.HalfHeight));
						continue;
					}

					// A cutscene goal whose spot the server's region script measures asks there, in a sphere: the
					// marker's circle would ask from the alley below or the roof above (QuestCutsceneCatalog).
					if (QuestCutsceneCatalog.ForGoal(goal.GoalId) is { Trigger: { } trigger } scene)
					{
						targets.Add(new ReachGoalTarget(quest.QuestId, goal.GoalId, scene.MapId, trigger.Center.X, trigger.Center.Z, trigger.Radius * trigger.Radius,
							Center: trigger.Center, HalfHeight: trigger.HalfHeight));
						continue;
					}

					// A reach goal's whole target is its pin, so a placeholder marker would make it solvable by
					// standing in the corner of the map. `(50, 50)` appears on nine different playfields in the shipped
					// data and `(1, 1)` on three, which is not what a place looks like - see QuestProgress. A goal
					// carrying the client's real trigger region is exempt: the volume is the target then, and the
					// marker is only a map pin.
					if (goal.Region == null && !QuestProgress.HasReachablePin(goal))
					{
						_logger.LogDebug("Quest {Quest} goal {Goal} is typed ReachArea but has no usable marker ({X}/{Y} on map {Map}); not tracked.", quest.QuestId, goal.GoalId,
							goal.MarkerX, goal.MarkerY, goal.MapId);
						continue;
					}

					// A pin with an NPC standing on it is that NPC's to solve, in their dialogue (SolveMarkerGoalsOf):
					// retail players stood 1-3 u from Laranga for seconds without "The City of Tortage" completing, and it
					// completed only on the dialogue pick that handed over "The Blacksmith".
					if (goal.RegionId == null && await MarkerNpcOf(goal) != null)
						continue;

					// The client's real trigger volume where the goal carries one, else the marker radius. The region's
					// own MapId wins when the goal has none: goal 14073 carries no map at all, and its region
					// (`BossRoom`) is what says which playfield it is on.
					targets.Add(new ReachGoalTarget(quest.QuestId, goal.GoalId, goal.Region?.MapId ?? goal.MapId ?? 0, goal.MarkerX ?? 0, goal.MarkerY ?? 0,
						ReachRadius * ReachRadius, goal.Region));
				}
			}

			return targets;
		}

		/// <summary>
		///     Solves the player's open ReachArea goals whose pin this NPC stands on. Called from the dialogue at the
		///     moment it hands over a quest.
		/// </summary>
		/// <remarks>
		///     Retail completes "The City of Tortage" (12373, goal 3498, pinned on Laranga) on the dialogue pick that
		///     grants "The Blacksmith" (10320): the goal's Satisfied and the quest's completion ride the same frame as
		///     that grant, after the screen's text and before its options (a level 1-10 barbarian capture, frames
		///     22062-22082; a 5-10 bear shaman capture, frame 3369). Neither player had completed it while standing at
		///     him for seconds before, so the pin is not a proximity trigger.
		/// </remarks>
		public async Task SolveMarkerGoalsOf(INetworkClient client, uint npcTemplateId)
		{
			var character = client.Session.Character;
			if (character == null)
				return;

			foreach (var (quest, def) in await _database.GetCharacterQuestsWithDefinitions(character.Id, QuestState.Active))
			{
				foreach (var goal in def.Goals.Where(g => g.GoalType == QuestGoalType.ReachArea && g.RegionId == null))
				{
					if (await MarkerNpcOf(goal) != npcTemplateId || await GoalProgressOf(character.Id, quest, def, goal) >= GoalRequired(quest, def, goal))
						continue;

					_logger.LogInformation("Quest {Quest} goal {Goal} solved in the dialogue of the NPC on its pin (template {Npc}) for {Char}.", quest.QuestId, goal.GoalId,
						npcTemplateId, character.Name);
					await SolveGoal(client, goal.GoalId);
				}
			}
		}

		/// <summary>
		///     The scene a dialogue line of NPC type <paramref name="npcTemplateId" /> showing <paramref name="screenIds" /> starts,
		///     when the player still has its goal open; null otherwise, and the line is an ordinary one.
		/// </summary>
		public async Task<QuestCutscene?> DialogueSceneFor(INetworkClient client, uint npcTemplateId, IEnumerable<uint> screenIds)
		{
			if (QuestCutsceneCatalog.ForDialogue(npcTemplateId, screenIds) is not { } scene || client.Session.Character is not { } character)
				return null;

			foreach (var (quest, def) in await _database.GetCharacterQuestsWithDefinitions(character.Id, QuestState.Active))
			{
				if (def.Goals.FirstOrDefault(g => g.GoalId == scene.GoalId) is { } goal &&
				    await GoalProgressOf(character.Id, quest, def, goal) < GoalRequired(quest, def, goal))
					return scene;
			}

			return null;
		}

		/// <summary>
		///     The line that starts <paramref name="scene" /> has been said: its scry event goes out on the NPC, the goal is
		///     solved, and the scene plays. Retail's order, Kira's Crypt (frames 63750-63763): the line, <c>SendScryEvent</c>
		///     <c>CutHand</c>, the goal's Satisfied and Advanced, the revealed demon, the script group.
		/// </summary>
		/// <param name="closeDialogue">The line's own window close, which the scene holds until the client's camera takes over.</param>
		public async Task PlayDialogueScene(INetworkClient client, QuestCutscene scene, uint npcHandle, Func<Task> closeDialogue)
		{
			var dialogue = scene.Dialogue!;
			await WorldIir.Send(client, QuestCutsceneService.BuildScryEvent(npcHandle, client.Session.Character.Id, dialogue.EventString, Faolan.Core.Network.Codecs.World.GameActionInstanceId.Next()));

			await SolveGoal(client, scene.GoalId);
			_outbound.InvalidateReachGoals(client); // the spot that armed it is spent

			if (!_cutscenes.PlayFromDialogue(client, scene, closeDialogue))
				await closeDialogue();
		}

		// The NPC standing on a reach goal's pin, if any.
		private Task<uint?> MarkerNpcOf(QuestGoalDefinition goal)
		{
			return goal is { MapId: { } map, MarkerX: { } x, MarkerY: { } z }
				? _database.GetNpcTemplateNear(map, x, z, MarkerNpcRadius)
				: Task.FromResult<uint?>(null);
		}

		/// <summary>
		///     Solves goal <paramref name="goalId" /> directly - the reach-a-spot proximity path. Finds the active quest
		///     that owns the goal, primary or secondary, and jumps that goal to its required count; the quest completes
		///     only once every goal is done. No target-name match is needed, because reaching the spot has already decided
		///     it is solved.
		/// </summary>
		/// <remarks>Advances scripted objectives without bespoke per-quest code.</remarks>
		public async Task SolveGoal(INetworkClient client, uint goalId)
		{
			var character = client.Session.Character;
			if (character == null || goalId == 0)
				return;

			var changed = false;
			foreach (var (quest, def) in await _database.GetCharacterQuestsWithDefinitions(character.Id, QuestState.Active))
			{
				var goal = def.Goals.FirstOrDefault(g => g.GoalId == goalId);
				if (goal == null)
					continue;

				var required = GoalRequired(quest, def, goal);
				if (await GoalProgressOf(character.Id, quest, def, goal) >= required)
					continue; // already solved
				if (!await PhaseOpen(character.Id, quest, def, goal))
					continue; // an earlier phase is still open (QuestProgress.PhaseOpen)

				changed = true;
				await PersistGoalProgress(character.Id, quest, def, goal, required); // solve = jump to required
				if (await AllGoalsComplete(character.Id, quest, def, goal, required))
					await CompleteObjective(client!, character, quest, def!, goal, required);
				else
					await SendGoalUpdate(client!, quest.QuestId, goal.GoalId, true, await PhaseComplete(character.Id, quest, def, goal, required), QuestProgress.OpenedStep(def.Goals, goal));

				_logger.LogInformation("Quest {Quest} goal {Goal} solved (reach) for {Char}.", quest.QuestId, goalId, character.Name);
				await CreditHeldItems(client!, quest.QuestId);
			}

			if (changed)
				await _outbound.RefreshQuestVisibility(client!);
		}

		/// <summary>
		///     The player interacted with a quest-pickup world object - a QuestItemEffect dynel such as a quarry stone
		///     brick or a Tortage stall prop. One item per call.
		/// </summary>
		/// <param name="pickupItemId">The item this object hands over (<c>WorldObject.PickupItemId</c>), or null when no capture used it.</param>
		/// <remarks>
		///     Resolve only: it deliberately does not advance the goal. The caller grants the item, and the grant is what
		///     ticks the goal (AdvanceCollectGoals, off GrantItemToBackpack); advancing here as well would double-count
		///     every pickup. The rule is <see cref="PickupItemFor" />.
		/// </remarks>
		/// <returns>The item to hand over, or null when the pickup gives this player nothing.</returns>
		public async Task<uint?> ResolveCollectPickupItem(INetworkClient client, uint? pickupItemId)
		{
			var character = client.Session.Character;

			// Every collect goal still short of its count, across all active quests - a quest can ask for several
			// things at once (Dead Men's Tools: a Meat Cleaver, a Roll of Leather and a Rolling Pin).
			var wanted = new List<uint>();
			foreach (var (quest, def) in await _database.GetCharacterQuestsWithDefinitions(character.Id, QuestState.Active))
			{
				foreach (var goal in def.Goals.Where(g => g.GoalType == QuestGoalType.CollectItem && g.TrailingRefId != 0))
				{
					if (await GoalProgressOf(character.Id, quest, def, goal) < GoalRequired(quest, def, goal))
						wanted.Add(goal.TrailingRefId);
				}
			}

			return PickupItemFor(pickupItemId, wanted);
		}

		/// <summary>
		///     Hands over what an NPC gives for the answer the player picked (<see cref="ConversationOptionItem" />), each item
		///     only while its quest is active and that quest's collect goal for it is still short.
		/// </summary>
		/// <remarks>
		///     The grant itself ticks the goal, as for a pickup (<see cref="ResolveCollectPickupItem" />). An item a goal
		///     only spends ticks nothing: the Alchemical Tools hand over the cure (4501715) right after granting "Experimental
		///     Cures: First Test" (17844), a level 19-20 necromancer capture, 1077.9 s.
		/// </remarks>
		/// <param name="granted">The quest the answer has just granted, for what it hands over; null for quests already held.</param>
		public async Task GiveAnswerItems(INetworkClient client, uint npcTemplateId, uint optionId, uint? granted = null)
		{
			var rows = await _database.GetConversationOptionItems(npcTemplateId, optionId);
			if (rows.Length == 0)
				return;

			var character = client.Session.Character;
			foreach (var (quest, def) in await _database.GetCharacterQuestsWithDefinitions(character.Id, QuestState.Active))
			{
				foreach (var row in rows.Where(r => r.QuestId == def.QuestId && (granted == null || r.QuestId == granted)))
				{
					var spent = def.Goals.Any(g => g.SpentItemId == row.ItemTemplateId);
					if (spent && await HeldCount(character.Id, row.ItemTemplateId) > 0)
						continue;

					var goal = def.Goals.FirstOrDefault(g => g.GoalType == QuestGoalType.CollectItem && g.TrailingRefId == row.ItemTemplateId);
					if (!spent && (goal == null || await GoalProgressOf(character.Id, quest, def, goal) >= GoalRequired(quest, def, goal)))
						continue;

					if (await _economy.GrantItemToBackpack(client, row.ItemTemplateId) == null)
						_logger.LogWarning("Quest {Quest}: NPC {Npc} could not hand {Char} item {Item} for option {Option}.", def.QuestId, npcTemplateId, character.Name,
							row.ItemTemplateId, optionId);
				}
			}
		}

		/// <summary>
		///     What a pickup hands over, given the item it is known to give and the items the player's open collect goals
		///     still want.
		/// </summary>
		/// <remarks>
		///     A pickup gives its own item and nothing else, and only while a goal wants it - which is what keeps a
		///     node inert for a player without the quest. Using a Tortage stall's Rolling Pin while also collecting
		///     Sparkling Blue Stones must not hand over a stone. A pickup no capture used has no known item; it gives the
		///     one item an open goal wants when exactly one is wanted, and nothing when several are, rather than guess.
		/// </remarks>
		internal static uint? PickupItemFor(uint? pickupItemId, IReadOnlyCollection<uint> wanted)
		{
			if (pickupItemId is { } item)
				return wanted.Contains(item) ? item : null;

			var distinct = wanted.Distinct().ToList();
			return distinct.Count == 1 ? distinct[0] : null;
		}

		/// <summary>
		///     An item reached the player's inventory - advances any active CollectItem goal asking for it.
		/// </summary>
		/// <remarks>
		///     Fired from the one grant choke point (GrantItemToBackpack), so it covers every way an item arrives: a
		///     quest-pickup node, a mob's corpse bag, a vendor purchase, a harvest, a claim, `.additem`. That is
		///     deliberate: a gather objective is "hold N of item X", and the client's own quest data says nothing about how
		///     the item is obtained - the goal's typed reference (LDB category 50200) names an item and stops there. Wiring
		///     per-source triggers would mean guessing loot against pickup against bought per quest, and a wrong guess
		///     makes the quest silently un-completable.
		/// </remarks>
		public Task AdvanceCollectGoals(INetworkClient client, uint itemTemplateId, uint count = 1)
		{
			// `count` is the stack size granted; a stack of three advances a collect goal by three.
			return Advance(client, QuestGoalType.CollectItem, null!, itemTemplateId, Math.Max(1u, count));
		}

		/// <summary>
		///     The player used an item out of a bag - advances any active UseItem goal asking for it.
		/// </summary>
		/// <remarks>
		///     Fired from <c>UseInventoryItem</c>, the one right-click choke point, after the item's own effect has been
		///     applied, so an item that is both a consumable and a quest objective does both. One use is one tick
		///     regardless of the stack: a stack of five vials is five uses, not one worth five.
		/// </remarks>
		public Task AdvanceUseGoals(INetworkClient client, uint itemTemplateId)
		{
			return Advance(client, QuestGoalType.UseItem, null!, itemTemplateId);
		}

		/// <summary>
		///     Advances the goal matching <paramref name="triggerType" /> and <paramref name="targetName" /> for each of
		///     the player's active quests.
		/// </summary>
		/// <remarks>
		///     <para>
		///         A quest can have several goals, so the trigger ticks the matching goal rather than always the first; the
		///         quest completes only once every goal has reached its required count. A tick that leaves the quest
		///         incomplete - this goal not yet done, or a sibling goal still pending - refreshes the HUD and stays
		///         Active. A complete quest supersedes to the next stage, or completes outright when it has none.
		///     </para>
		///     <para>
		///         There are two id parameters because <paramref name="targetTemplateId" /> does not mean one thing across
		///         the trigger types: it is the killed or escorted NPC for Kill and Escort, but the item for Collect and
		///         Loot. <paramref name="npcTemplateId" /> is always the NPC - the bag's source creature on a loot, the
		///         greeted creature on a talk - so the loot path can match on both halves of what it knows. Kill and Escort
		///         leave it null, because their NPC is already in the other slot.
		///     </para>
		/// </remarks>
		/// <param name="step">
		///     How much a single trigger is worth: 1 for a kill, talk or loot, but a granted stack advances a collect goal
		///     by its whole count, so picking up three bricks at once is three of the three.
		/// </param>
		private async Task Advance(INetworkClient client, QuestGoalType triggerType, string targetName, uint? targetTemplateId = null, uint step = 1,
			uint? npcTemplateId = null, bool includeDeliveries = true, Func<QuestDefinition, QuestGoalDefinition, bool>? talkFilter = null, bool itemUsedOnNpc = false)
		{
			var character = client.Session.Character;
			if (character == null || (string.IsNullOrEmpty(targetName) && targetTemplateId is null))
				return;

			// The creature categories this kill counts for: a goal can ask for "Picts" rather than for one type.
			var categories = triggerType == QuestGoalType.Kill && targetTemplateId is > 0 and { } killed
				? await _database.GetKillCategories(killed)
				: null;

			// Snapshot the quests up front: CompleteAndSupersede writes the next stage Active, but the captured chain
			// never re-matches the same trigger on the just-granted stage, so iterating the snapshot is safe.
			var opened = new HashSet<uint>(); // quests a goal of which this trigger met, whose next step may now be open
			var changed = false;
			foreach (var (quest, def) in await _database.GetCharacterQuestsWithDefinitions(character.Id, QuestState.Active))
			{
				// The talk goals this trigger may advance. A greeting leaves the deliveries for the trade window.
				IEnumerable<QuestGoalDefinition> Talks() => QuestProgress.MatchingGoals(def.Goals, triggerType, targetName, npcTemplateId)
					.Where(g => (includeDeliveries || !QuestProgress.IsDelivery(g)) && (talkFilter == null || talkFilter(def, g)));

				// Match the goal to advance: a kill by the stable target template id with the name as fallback; a
				// collect by its item id (TrailingRefId); an escort by the escortee's template (TrailingRefId); a loot
				// by the bag's source NPC and the item received; a talk by the greeted NPC.
				//
				// The loot and talk paths pass the NPC's template alongside its name, so they match the same way the
				// kill path does - id first, name only where the goal has no resolved template. A talk goal's own
				// TrailingRefId is no help there, being the hand-over item rather than the NPC; the resolved
				// `TargetTemplateId` column is what gives those two an id to match on at all.
				// Only a goal whose earlier phases are done can advance (QuestProgress.PhaseOpen): the turn-in waits for the
				// objectives before it.
				var talks = new List<QuestGoalDefinition>();
				foreach (var g in Talks())
					if (await PhaseOpen(character.Id, quest, def, g))
						talks.Add(g);

				var single = triggerType switch
				{
					QuestGoalType.Kill        => QuestProgress.MatchingKillGoal(def.Goals, targetTemplateId, targetName, categories),
					QuestGoalType.CollectItem => QuestProgress.MatchingCollectGoal(def.Goals, targetTemplateId ?? 0),
					QuestGoalType.UseItem     => QuestProgress.MatchingUseGoal(def.Goals, targetTemplateId ?? 0),
					QuestGoalType.LootFromNpc => QuestProgress.MatchingLootGoal(def.Goals, targetName, targetTemplateId ?? 0, npcTemplateId),
					QuestGoalType.Escort      => QuestProgress.MatchingEscortGoal(def.Goals, targetTemplateId ?? 0),
					QuestGoalType.UseWorldObject => await UseObjectGoal(character.Id, quest, def, targetTemplateId ?? 0),
					QuestGoalType.DestroyObject => QuestProgress.MatchingDestroyGoal(def.Goals, targetTemplateId ?? 0),
					_                         => await FirstOpenGoal(character.Id, quest, def, talks)
				};
				if (single != null && !await PhaseOpen(character.Id, quest, def, single))
					single = null;

				// A talk hands over everything the NPC is owed at once: every open goal of the phase that aims at it, not only
				// the first. "A New Value" (14030) has three Phase 1 goals on the Blacksmith, one per stall item, and retail
				// satisfies all three in one burst, each after its own DispatchRemoveItem (a level 1-10 barbarian capture,
				// frames 46679-46830). Goals in a later phase still wait for their turn: "The Barmaid" asks Tina about the
				// letter (Phase 1) and only then about Nadini (Phase 2), two separate talks.
				var goals = triggerType == QuestGoalType.TalkToNpc && single != null
					? await OpenGoalsOfPhase(character.Id, quest, def, single, talks)
					: single == null ? [] : [single];
				foreach (var goal in goals)
				{
					// A stated precondition must hold before the goal can advance. Enforced here, at the trigger, rather than
					// by refusing to wire the goal: the level check works today, and the faction-rank one starts working the
					// day ResolveFactionRank has a real answer, with no re-harvest and no re-wiring.
					if (!QuestProgress.PreconditionMet(goal, character.Level, ResolveFactionRank))
					{
						await _agents.SendSystemMessage(character.Id, goal.RequiredLevel is { } lvl
							? $"You must be level {lvl} for this."
							: "You are not of high enough standing for this yet.");
						break; // one answer for the whole hand-in, not one per goal
					}

					// A Deliver goal is a hand-in, so the player must actually be carrying what it hands over. Without this
					// the talk alone solves it and "deliver a supply crate to Croiss" completes by walking up empty-handed.
					if (!await HoldsDeliveryItem(character.Id, goal))
					{
						// Answered rather than dropped: the player is on the right quest talking to the right NPC, so
						// silence reads as a broken quest. This only fires once the goal has already matched.
						await _agents.SendSystemMessage(character.Id, "You are not carrying what this delivery needs.");
						break; // one answer for the whole hand-in, not one per goal
					}

					// An "unlock X" goal wants the key in hand. The same shape as the delivery check above, and a separate
					// rule for one reason: this one does not take the item, so the key stays in the bag (see
					// QuestProgress.RequiredHeldItemId). Without it, "Unlock the Acheronian gate" is solved by shoving the
					// gate empty-handed.
					if (!await HoldsRequiredItem(character.Id, goal))
					{
						await _agents.SendSystemMessage(character.Id, "It is locked. You need the key.");
						break; // one answer for the whole hand-in, not one per goal
					}

					var required = GoalRequired(quest, def, goal);
					// A talk goal is binary: talking to the NPC solves it, jumping to the required count regardless of the
					// display count. That lets a "deliver N to X" hand-in - Shipwrecked V's "deliver 3 bricks to Turach",
					// RequiredCount 3 for the captured objective text - complete in one talk. Every other trigger is +1.
					var current = await GoalProgressOf(character.Id, quest, def, goal);
					if (current >= required)
						continue; // already complete (a re-fired trigger on a satisfied objective)

					var progress = triggerType == QuestGoalType.TalkToNpc
						? required
						: Math.Min(required, current + step);

					// The hand-in takes the goods. Placed after the `current >= required` re-fire guard above, so talking to
					// the recipient a second time cannot take a second set; HoldsDeliveryItem has already verified the count
					// is present.
					//
					// The corpus shows this removal (`--report quest-container`): in xxx_mage-necromancer_login_play2 the
					// 0x71 slot is emptied at packet 5765 and quest 12371 - whose completing goal is "Deliver 3 stone bricks
					// to Turach" - completes four packets later at 5769.
					if (QuestProgress.IsDelivery(goal))
						await ConsumeDeliveryItems(client!, character.Id, goal, required);

					changed = true;
					await PersistGoalProgress(character.Id, quest, def, goal, progress);
					// The next goal of the same hand-in reads the primary goal's progress off this snapshot.
					if (IsPrimaryGoal(def, goal))
						quest.GoalProgress = progress;

					// The goal's first advance can spring an ambush - the Quarry Bat Demon on the first of three stone
					// bricks. First only: the captured session picks up all three and gets exactly one Bat Demon, so the
					// gate is `current == 0` rather than every tick. Persisted progress is what makes it survive a relog, so
					// a player who already holds a brick is not ambushed again.
					if (current == 0 && await _database.GetNpcAmbushForGoal(def.QuestId, goal.GoalId) is { } ambush)
						_outbound.ScheduleQuestAmbush(client!, ambush);

					// The whole quest is done only when this goal hit its count and every other goal is already complete.
					if (progress >= required && await AllGoalsComplete(character.Id, quest, def, goal, progress))
					{
						// An item used on an NPC leaves the bag before the quest closes: the cure of 17844 goes in frame 22277
						// and the quest closes in frame 22289 of a level 19-20 necromancer capture.
						if (itemUsedOnNpc)
						{
							await ConsumeRequiredItem(client!, character.Id, goal);
							await CompleteObjective(client!, character, quest, def, goal, required, itemUsedOnNpc: true);
							break;
						}

						await CompleteObjective(client!, character, quest, def, goal, required);

						// The key an "unlock X" goal demanded is spent by the unlocking, and it goes after the completion
						// because that is where retail puts it: fr12205 QuestIIR completed, fr12206 DispatchRemoveItem 0x71
						// slot 0. The delivery consume above lands before its completion for the same reason (fr5765
						// remove, fr5769 completed), so both orderings are retail's. A key an earlier objective demanded goes
						// here too: both chest keys of 14668 and the cage key of 12827 leave the container in
						// the frames after the quest completes, not when their own objective is met.
						foreach (var spender in def.Goals.Where(g => g.GoalId == goal.GoalId || QuestProgress.RequiredHeldItemId(g) != 0).DistinctBy(QuestProgress.RequiredHeldItemId))
							await ConsumeRequiredItem(client!, character.Id, spender);
						break; // the quest is done, and every other goal was already complete
					}

					// An objective tick - 2/5 kills, or one of several goals done: refresh the HUD and leave the quest
					// Active. A tick that reaches the required count says Satisfied even though the quest as a whole is not
					// done, which is what retail sends on the third of three stone bricks, and it closes with Advanced.
					await SendGoalUpdate(client!, quest.QuestId, goal.GoalId, progress >= required,
						progress >= required && await PhaseComplete(character.Id, quest, def, goal, progress), QuestProgress.OpenedStep(def.Goals, goal));
					// A spent item goes when its goal is satisfied, completion or not. An unlock's key keeps retail's place
					// after the completion, above.
					if (progress >= required && goal.SpentItemId != null && QuestProgress.RequiredHeldItemId(goal) == 0)
						await ConsumeRequiredItem(client!, character.Id, goal);
					await _agents.SendSystemMessage(character.Id, $"Objective {progress}/{required}.");
					if (progress >= required)
						opened.Add(quest.QuestId);
				}
			}

			foreach (var questId in opened)
				await CreditHeldItems(client!, questId);

			// A stage change can un-gate or re-gate NPCs - completing Casilda's kill stage despawns Tuut - so re-run the
			// player's interest pass and gated visibility tracks the new quest state immediately.
			if (changed)
				await _outbound.RefreshQuestVisibility(client!);
		}

		/// <summary>
		///     The key an "unlock X" goal demanded is spent by the unlocking. A no-op for every other goal.
		/// </summary>
		/// <remarks>
		///     The rule is "the goal that spends it takes it", not "a completed quest clears its container", and the
		///     second reading is refuted rather than merely unchosen. Measured by <c>--report quest-container</c> over the
		///     whole corpus: of 17 quest completions that happened while the 0x71 container held something, 7 kept their
		///     items. The decisive pair is one chain in one capture:
		///     <list type="bullet">
		///         <item>
		///             13563 "Get the Scavenger's Key", a <c>LootFromNpc</c> acquire goal, completes at packet 1431
		///             holding the key - and the key stays, so a completion did not clear the container.
		///         </item>
		///         <item>
		///             13480 "Free Casilda" completes at 1899 and the key is removed at 1902, because that is the step
		///             that uses it.
		///         </item>
		///     </list>
		///     Two goals name what they spend. A <c>UseWorldObject</c> goal names its key in <c>QuestItemId</c> (12369's
		///     gate goal naming 193186), and the hold check has already demanded it. Any other goal that uses up an earlier
		///     goal's item names it in <c>SpentItemId</c>, harvested from the captures ("Free Casilda", 5745, spends 319224);
		///     no check demands that one, so a player who no longer holds it simply has nothing taken.
		/// </remarks>
		private async Task ConsumeRequiredItem(INetworkClient client, uint characterId, QuestGoalDefinition goal)
		{
			var itemId = QuestProgress.RequiredHeldItemId(goal);
			if (itemId != 0)
			{
				if (await _economy.TakeItemsFromInventory(client, itemId, 1) < 1)
					_logger.LogWarning("Goal {Goal} spent key {Item}, but character {Character} no longer held it - the hold check passed, so the inventory changed under it.", goal.GoalId, itemId, characterId);
				return;
			}

			if (goal.SpentItemId is { } spent && await _economy.TakeItemsFromInventory(client, spent, 1) < 1)
				_logger.LogInformation("Goal {Goal} spends item {Item}, which character {Character} does not hold; nothing taken.", goal.GoalId, spent, characterId);
		}

		/// <summary>
		///     The other half of the hand-in: HoldsDeliveryItem checks, this takes. <c>required</c> is the count the goal
		///     asks for, which is what the check demanded, so it is what gets handed over - extras the player is carrying
		///     stay theirs.
		/// </summary>
		/// <remarks>
		///     The removal is a decoded fact: in xxx_mage-necromancer_login_play2 the 0x71 slot empties at packet 5765 and
		///     quest 12371 - completing goal "Deliver 3 stone bricks to Turach" - completes at 5769, four packets later.
		///     A short take is logged rather than tolerated silently: the caller has already verified the player holds
		///     enough, so removing fewer means the inventory moved underneath it. The goal still advances, because refusing
		///     to complete a quest the player has legitimately finished is the worse failure of the two.
		/// </remarks>
		private async Task ConsumeDeliveryItems(INetworkClient client, uint characterId, QuestGoalDefinition goal, uint required)
		{
			var wanted = Math.Max(1u, required);
			// The item comes from QuestProgress.DeliveryItemId rather than from the wire field directly: a delivery
			// resolved from the client's catalog sentence names its item in QuestItemId and has no trailing reference.
			var itemId = QuestProgress.DeliveryItemId(goal);
			var taken = await _economy.TakeItemsFromInventory(client, itemId, wanted);
			if (taken < wanted)
			{
				_logger.LogWarning("Hand-in of goal {Goal}: took {Taken} of {Wanted} x item {Item} from character {Character} - the delivery check passed, so the inventory changed mid-hand-in.",
					goal.GoalId, taken, wanted, itemId, characterId);
			}
		}

		/// <summary>
		///     Whether the player is carrying what a Deliver goal hands over. The rule itself is QuestProgress.CanHandIn
		///     and this only supplies the count; ConsumeDeliveryItems takes them once the hand-in goes through.
		/// </summary>
		private async Task<bool> HoldsDeliveryItem(uint characterId, QuestGoalDefinition goal)
		{
			if (!QuestProgress.IsDelivery(goal))
				return true;

			// Summed across slots: a stack can be split over several cells, and a split stack is still the items.
			var itemId = QuestProgress.DeliveryItemId(goal);
			return QuestProgress.CanHandIn(goal, await HeldCount(characterId, itemId));
		}

		/// <summary>
		///     Whether the player is carrying what an "unlock" needs - the gate key. True when the goal names no such item,
		///     so this is a no-op on every other goal type.
		/// </summary>
		/// <remarks>
		///     Separate from <see cref="HoldsDeliveryItem" />, and the difference is what happens next: a delivery's item
		///     is taken when the hand-in goes through, and a key is not. One is a hand-over, the other a prerequisite.
		/// </remarks>
		private async Task<bool> HoldsRequiredItem(uint characterId, QuestGoalDefinition goal)
		{
			var itemId = QuestProgress.RequiredHeldItemId(goal);
			return itemId == 0 || await HeldCount(characterId, itemId) > 0;
		}

		/// <summary>
		///     How many of <paramref name="itemId" /> the character holds, summed across slots: a stack can be split over
		///     several cells, and a split stack is still the items.
		/// </summary>
		/// <summary>
		///     Gives the player what the quest giver hands over as the quest starts (<see cref="QuestProgress.HandedOverItems" />),
		///     topping up to the count its delivery asks for, so a hand-in such as "Give Laranga's letter to Tina" has
		///     something to hand in.
		/// </summary>
		/// <remarks>
		///     Called before the quest's QuestFullUpdate, the order retail sends them in (DispatchAddItem 222055, then the
		///     QuestFullUpdate for 10287, both in packet 31396 of the 1-10 barbarian capture). What the player already
		///     holds is not granted again, so an item an earlier stage of the chain had them fetch is not duplicated.
		/// </remarks>
		private async Task GrantHandedOverItems(INetworkClient client, QuestDefinition def)
		{
			var character = client.Session.Character;
			foreach (var (itemId, count) in QuestProgress.HandedOverItems(def.Goals))
			{
				var held = await HeldCount(character.Id, itemId);
				if (held >= count)
					continue;

				if (await _economy.GrantItemToBackpack(client, itemId, count - held) == null)
					_logger.LogWarning("Quest {Quest}: could not hand {Char} item {Item} x{Count} for its delivery.", def.QuestId, character.Name, itemId, count - held);
			}
		}

		/// <summary>
		///     Whether every goal of the character's active <paramref name="questId" /> has reached its required count. A
		///     quest with no goal rows falls back to its primary progress.
		/// </summary>
		/// <remarks>
		///     The giver turn-in asks this rather than reading the primary progress alone: "Shipwrecked V" (12371) has its
		///     primary goal full at 3 collected bricks while "Deliver 3 stone bricks to Turach" is still open, and
		///     completing it there skips the hand-in that takes the bricks.
		/// </remarks>
		public async Task<bool> EveryGoalComplete(uint characterId, uint questId)
		{
			foreach (var (quest, def) in await _database.GetCharacterQuestsWithDefinitions(characterId, QuestState.Active))
			{
				if (quest.QuestId != questId)
					continue;

				if (def.Goals.Count == 0)
					return quest.GoalRequired > 0 && quest.GoalProgress >= quest.GoalRequired;

				foreach (var goal in def.Goals)
					if (await GoalProgressOf(characterId, quest, def, goal) < GoalRequired(quest, def, goal))
						return false;

				return true;
			}

			return false;
		}

		/// <summary>
		///     The first of <paramref name="candidates" /> not yet at its required count, or the first candidate when all
		///     are done, so a re-fired trigger on a finished objective still meets the caller's re-fire guard.
		/// </summary>
		private async Task<QuestGoalDefinition?> FirstOpenGoal(uint characterId, CharacterQuest quest, QuestDefinition def, IEnumerable<QuestGoalDefinition> candidates)
		{
			QuestGoalDefinition? first = null;
			foreach (var goal in candidates)
			{
				first ??= goal;
				if (await GoalProgressOf(characterId, quest, def, goal) < GoalRequired(quest, def, goal))
					return goal;
			}

			return first;
		}

		/// <summary>
		///     The goals of <paramref name="candidates" /> in <paramref name="first" />'s phase that are not yet at their
		///     required count, in sequence order; <paramref name="first" /> alone when none is open, so a re-fired trigger
		///     still meets the caller's re-fire guard.
		/// </summary>
		private async Task<List<QuestGoalDefinition>> OpenGoalsOfPhase(uint characterId, CharacterQuest quest, QuestDefinition def, QuestGoalDefinition first,
			IEnumerable<QuestGoalDefinition> candidates)
		{
			var open = new List<QuestGoalDefinition>();
			foreach (var goal in candidates.Where(g => g.Phase == first.Phase))
				if (await GoalProgressOf(characterId, quest, def, goal) < GoalRequired(quest, def, goal))
					open.Add(goal);

			return open.Count == 0 ? [first] : open;
		}

		/// <summary>
		///     Counts what the player already carries toward the collect goals of <paramref name="questId" /> that have just
		///     opened: a goal of a later phase ignores its item while it is closed, so one obtained early would otherwise
		///     never count.
		/// </summary>
		/// <remarks>
		///     The Zingaran Bandits speak up while Xantia's Tiger still lives, and hand over the Cursed Jawbone that "The
		///     Screaming Horror" (10204) asks for only after the tiger (goal 280, phase 1; goal 3477, phase 2). They do not
		///     offer it twice.
		/// </remarks>
		private async Task CreditHeldItems(INetworkClient client, uint questId)
		{
			var characterId = client.Session.Character.Id;
			foreach (var (quest, def) in await _database.GetCharacterQuestsWithDefinitions(characterId, QuestState.Active))
			{
				if (quest.QuestId != questId)
					continue;

				foreach (var goal in def.Goals.Where(g => g is { GoalType: QuestGoalType.CollectItem, Phase: > 1, TrailingRefId: not 0 }))
				{
					if (await GoalProgressOf(characterId, quest, def, goal) != 0 || !await PhaseOpen(characterId, quest, def, goal))
						continue;

					var held = await HeldCount(characterId, goal.TrailingRefId);
					if (held > 0)
						await AdvanceCollectGoals(client, goal.TrailingRefId, held);
				}
			}
		}

		private async Task<uint> HeldCount(uint characterId, uint itemId)
		{
			return (await _database.GetCharacterItems(characterId)).Where(i => i.TemplateId == itemId).Aggregate(0u, (sum, i) => sum + Math.Max(1u, i.Count));
		}

		/// <summary>Whether the player is on <paramref name="questId" />.</summary>
		public async Task<bool> IsActive(INetworkClient client, uint questId)
		{
			return (await _database.GetCharacterQuests(client.Session.Character.Id, QuestState.Active)).Any(q => q.QuestId == questId);
		}

		/// <summary>
		///     Bisclavret knocks the player out, once they have pressed him to it. One who left the night before its end is
		///     knocked out again by talking to him: how retail lets them back in was not captured.
		/// </summary>
		public async Task KnockOut(INetworkClient client)
		{
			var done = (await _database.GetCharacterQuests(client.Session.Character.Id, QuestState.Completed)).Select(q => q.QuestId).ToHashSet();
			if (done.Contains(ConarchNightCatalog.Knockout) && !done.Contains(ConarchNightCatalog.Pack))
				_goalScenes?.KnockOut(client);
		}

		async Task<NightProgress> INightQuests.ProgressOf(uint characterId)
		{
			var open = new HashSet<uint>();
			var active = new HashSet<uint>();
			foreach (var (quest, def) in await _database.GetCharacterQuestsWithDefinitions(characterId, QuestState.Active))
			{
				active.Add(quest.QuestId);
				foreach (var goal in def.Goals)
				{
					if (await GoalProgressOf(characterId, quest, def, goal) < GoalRequired(quest, def, goal) && await PhaseOpen(characterId, quest, def, goal))
						open.Add(goal.GoalId);
				}
			}

			return new NightProgress(open, active, (await _database.GetCharacterQuests(characterId, QuestState.Completed)).Select(q => q.QuestId).ToHashSet());
		}

		async Task INightQuests.Give(INetworkClient client, uint questId)
		{
			if (await Grant(client, questId, "the night in Conarch Village") is not { } def)
				return;

			await SendGrantPackets(client, def, announce: true);
			await _outbound.RefreshQuestVisibility(client);
		}

		Task INightQuests.Travel(INetworkClient client, uint mapId, Vector3 spot)
		{
			return _goalScenes?.Travel(client, mapId, spot) ?? Task.CompletedTask;
		}

		/// <summary>
		///     Whether every goal of the quest has now reached its required count.
		/// </summary>
		/// <remarks>
		///     <paramref name="justTicked" /> and <paramref name="justProgress" /> are the goal written this pass, read
		///     back from the arguments rather than the database, because the write may not be visible yet on a fresh
		///     short-lived context. All other goals are read from their store: the primary scalar, or the secondary rows.
		/// </remarks>
		private async Task<bool> AllGoalsComplete(uint characterId, CharacterQuest quest, QuestDefinition def, QuestGoalDefinition justTicked, uint justProgress)
		{
			return QuestProgress.AllGoalsComplete(def.Goals, await ProgressAfterTick(characterId, quest, def, justTicked, justProgress));
		}

		private async Task<bool> PhaseComplete(uint characterId, CharacterQuest quest, QuestDefinition def, QuestGoalDefinition justTicked, uint justProgress)
		{
			return QuestProgress.PhaseComplete(def.Goals, justTicked, await ProgressAfterTick(characterId, quest, def, justTicked, justProgress));
		}

		// Every goal's progress as it stands once `justTicked` has moved to `justProgress`.
		private async Task<Func<QuestGoalDefinition, uint>> ProgressAfterTick(uint characterId, CharacterQuest quest, QuestDefinition def,
			QuestGoalDefinition justTicked, uint justProgress)
		{
			var primary = QuestProgress.InPlayOrder(def.Goals).FirstOrDefault();
			var rows = await _database.GetCharacterQuestGoals(characterId, quest.QuestId);
			return g =>
			{
				if (g.GoalId == justTicked.GoalId)
					return justProgress;
				if (primary != null && g.GoalId == primary.GoalId)
					return quest.GoalProgress;

				return rows.FirstOrDefault(r => r.GoalId == g.GoalId)?.Progress ?? 0;
			};
		}

		/// <summary>
		///     Completes stage N and supersedes it with stage N+1: the captured wire sequence plus the state flip - mark N
		///     Completed, grant N+1 Active with its goal seeded.
		/// </summary>
		/// <remarks>
		///     The next stage's QuestFullUpdate is what makes the client swap the displayed quest in place. No QuestLogList
		///     is sent, because the supersession reuses the existing log slot (fr1356).
		/// </remarks>
		private async Task CompleteAndSupersede(INetworkClient client, Character character, CharacterQuest quest, QuestDefinition def, uint goalId, bool itemUsedOnNpc)
		{
			var required = Math.Max(quest.GoalRequired, 1);
			await SendStageCompletion(client, quest.QuestId, goalId, itemUsedOnNpc);
			await _database.SetCharacterQuest(character.Id, quest.QuestId, QuestState.Completed, required, required, quest.GoalTargetName);
			_outbound.ForgetQuestMarkers(character.Id);

			// Reached only through CompleteObjective's `NextQuestId is not null` guard, so the successor id is present.
			var nextQuestId = def.NextQuestId!.Value;

			// A successor the player already took from an NPC's own greeting, or has done, keeps its state: the bandits of
			// 10204 can be talked into granting 10205 before the tiger is dead, and granting it again would reset it.
			if ((await _database.GetCharacterQuests(character.Id)).Any(q => q.QuestId == nextQuestId))
			{
				_logger.LogInformation("Quest {Quest} completed for {Char}; its successor {Next} is already held.", quest.QuestId, character.Name, nextQuestId);
				return;
			}

			var nextDef = await _database.GetQuestDefinition(nextQuestId);
			var nextGoal = nextDef == null ? null : QuestProgress.InPlayOrder(nextDef.Goals).FirstOrDefault();
			await _database.SetCharacterQuest(character.Id, nextQuestId, QuestState.Active, 0, nextGoal?.RequiredCount ?? 0, nextGoal?.TargetName);
			_outbound.ForgetQuestMarkers(character.Id);
			if (nextDef != null)
			{
				await GrantHandedOverItems(client, nextDef);
				await _outbound.SendQuestFullUpdate(client, nextDef);
			}

			// If the next stage is "talk to NPC X" - 13563 loot leading to 13480 talk Casilda - push X's '?' marker now.
			// The supersession happens away from X, at Tuut's corpse, so without this the marker would not appear until
			// the client re-polls or re-streams her, and she is often still in view, so that never fires.
			if (nextGoal?.GoalType == QuestGoalType.TalkToNpc && (!string.IsNullOrEmpty(nextGoal.TargetName) || nextGoal.TargetTemplateId is > 0))
				await _outbound.RefreshQuestMarkerFor(client, nextGoal.TargetName!, nextGoal.TargetTemplateId);

			// The new stage may carry a ReachArea goal - Shipwrecked II "find the gate key", III "enter the city" - so
			// drop the player's lazy reach cache and the next move reloads it and starts watching the new area.
			_outbound.InvalidateReachGoals(client);

			// A new escort stage means the escortee becomes the player's companion and follows them, stepped along by
			// the world tick. Data-driven off the Escort goal, resolved by the escortee's template id (TrailingRefId,
			// e.g. Casilda 9411) rather than a hard-coded name; the player's world handle is its ClientInstance.
			if (nextGoal is { GoalType: QuestGoalType.Escort, TrailingRefId: not 0 })
			{
				// After-quest world effects now that the escort is active - the beach chain-wall collision drops,
				// data-driven off WorldObject.EffectQuestId and map-scoped, so it no-ops off the beach.
				await _outbound.ApplyQuestWorldEffects(client);

				// The release itself - unchained, a little emote, then the follow - waits for the freeing dialogue to
				// close, as retail's does (TortageIntroService.FreedUnchainDelay). The stage completes while the window
				// is still open, because retail completes it the moment the turn-in text is on the wire; a stage
				// completed with no window open (a GM solve) plays it out at once.
				var mapId = character.MapId;
				var characterId = character.Id;
				var escorteeTemplateId = nextGoal.TrailingRefId;
				void Release()
				{
					_tortageIntro.PlayEscorteeFreed(client, () =>
					{
						_outbound.SetNpcFollowByTemplate(mapId, escorteeTemplateId, characterId, true);
						return Task.CompletedTask;
					});
				}

				if (client.Session.ConversationNpcHandle is not null)
					client.Session.ConversationEndAction = Release;
				else
					Release();
			}

			_logger.LogInformation("Quest {Quest} completed for {Char}; superseded by {Next} (goal {Type}, target {Target}).", quest.QuestId, character.Name, nextQuestId, nextGoal?.GoalType,
				nextGoal?.TargetName ?? "-");
			await _agents.SendSystemMessage(character.Id, "Quest updated.");
		}

		// The final stage of a chain, or a quest with no chain: complete it outright, with no successor to grant.
		private async Task CompleteFinal(INetworkClient client, Character character, CharacterQuest quest, uint goalId, uint required, bool itemUsedOnNpc)
		{
			await SendStageCompletion(client, quest.QuestId, goalId, itemUsedOnNpc);
			await _database.SetCharacterQuest(character.Id, quest.QuestId, QuestState.Completed, required, required, quest.GoalTargetName);
			_outbound.ForgetQuestMarkers(character.Id);

			// Retail ticks DailyQuestsCompleted here and not on a superseded stage: the chain end is the event its five
			// captured occurrences line up with, one for one.
			await _dailyChallenges.RecordQuestLineCompleted(client, character.Id, DateTimeOffset.UtcNow);

			_logger.LogInformation("Quest {Quest} completed for {Char} (chain end).", quest.QuestId, character.Name);
			await _agents.SendSystemMessage(character.Id, "Quest complete!");
		}

		/// <summary>
		///     The objective for <paramref name="quest" />'s goal has hit its required count: completes the stage.
		/// </summary>
		/// <remarks>
		///     <para>
		///         Shared by the trigger path (Advance) and the direct-solve path (SolveGoal): the completion is identical,
		///         only how the objective is reached differs. It supersedes to the next stage or completes outright, then runs the goal's
		///         completion side-effects. Keyed off the goal rather than the trigger, so both callers share one code path.
		///         It does not run
		///         RefreshQuestVisibility; the caller does that once after its loop.
		///     </para>
		///     <para>
		///         A kill completes its quest like any other goal: over every dump, each quest that closed on a kill sent
		///         QuestIIR 2 and 4 in the kill's own burst, before the corpse's death record, with or without a successor
		///         (11607 "Bring Down Strom", 14888 "A Lonely Message", 12057 "Destroying the Defilers"). A quest that ends
		///         at its giver states a talk goal for it.
		///     </para>
		///     <para>
		///         The completion packet names the goal that just completed, not <c>def.GoalId</c>. On a single-goal quest
		///         those are the same id; on a multi-goal quest retail closes 12371 on g3497, 10238 on g3490 and 10287 on
		///         g7363 - the last goal - while <c>def.GoalId</c> holds the quest's head goal (3495, 1448, 400).
		///         [V2: same four captures as the Advanced pairs]
		///     </para>
		/// </remarks>
		private async Task CompleteObjective(INetworkClient client, Character character, CharacterQuest quest, QuestDefinition def, QuestGoalDefinition goal, uint required, bool itemUsedOnNpc = false)
		{
			if (def.NextQuestId is not null)
				await CompleteAndSupersede(client, character, quest, def, goal.GoalId, itemUsedOnNpc); // the escort follow / beach wall fire from here when the NEXT stage is an Escort
			else
				await CompleteFinal(client, character, quest, goal.GoalId, required, itemUsedOnNpc);

			// The XP and money the quest's own record states, and its reward window: the captures put the offer inside the
			// completion burst.
			await _rewards.GrantCompletionRewards(client, quest.QuestId);
			await _rewards.OfferOnCompletion(client, quest.QuestId);
		}

		/// <summary>
		///     Whether <paramref name="held" /> waits only for its turn-in at a giver: active, its primary objective counted
		///     full, and every goal complete.
		/// </summary>
		/// <remarks>
		///     No objective leaves a quest in this state, which completes when its last goal is met
		///     (<see cref="CompleteObjective" />); a character saved in it by an earlier build is still let out at the giver.
		///     The primary goal being full is not the quest being done: an open hand-in goal is completed by the hand-in,
		///     which takes the items (12371's bricks go to Turach after its primary "Get 3 stone bricks" is full).
		/// </remarks>
		internal async Task<bool> TurnInDue(uint characterId, CharacterQuest held)
		{
			return held is { State: QuestState.Active, GoalRequired: > 0 } && held.GoalProgress >= held.GoalRequired
			                                                              && await EveryGoalComplete(characterId, held.QuestId);
		}

		/// <summary>
		///     Whether goal <paramref name="goalId" /> of the player's active quest <paramref name="questId" /> has reached its
		///     count, read as the engine reads it; false when the quest is not active. For the headless playthrough
		///     (<c>--report quest-playthrough</c>).
		/// </summary>
		internal async Task<bool> GoalReached(uint characterId, uint questId, uint goalId)
		{
			foreach (var (quest, def) in await _database.GetCharacterQuestsWithDefinitions(characterId, QuestState.Active))
			{
				if (quest.QuestId != questId || def.Goals.FirstOrDefault(g => g.GoalId == goalId) is not { } goal)
					continue;

				return await GoalProgressOf(characterId, quest, def, goal) >= GoalRequired(quest, def, goal);
			}

			return false;
		}

		private async Task<uint> GoalProgressOf(uint characterId, CharacterQuest quest, QuestDefinition def, QuestGoalDefinition goal)
		{
			if (IsPrimaryGoal(def, goal))
				return quest.GoalProgress;

			var rows = await _database.GetCharacterQuestGoals(characterId, quest.QuestId);
			return rows.FirstOrDefault(r => r.GoalId == goal.GoalId)?.Progress ?? 0;
		}

		private async Task PersistGoalProgress(uint characterId, CharacterQuest quest, QuestDefinition def, QuestGoalDefinition goal, uint progress)
		{
			if (IsPrimaryGoal(def, goal))
				await _database.SetCharacterQuest(characterId, quest.QuestId, QuestState.Active, progress, quest.GoalRequired, quest.GoalTargetName);
			else
				await _database.SetCharacterQuestGoal(characterId, quest.QuestId, goal.GoalId, progress);
			_outbound.ForgetQuestMarkers(characterId); // after either branch
		}

		/// <summary>
		///     The HUD update for a goal that moved but did not finish the whole quest.
		/// </summary>
		/// <remarks>
		///     <para>
		///         Retail has exactly two shapes here, and neither carries a QuestIIR - the journal state flip (Active 2 to
		///         Completed 4) belongs to completion only, in SendStageCompletion:
		///     </para>
		///     <code>
		///     still short of the count        -&gt; QuestGoal(Progress)
		///     count reached, quest not done   -&gt; QuestGoal(Satisfied), QuestGoal(Advanced)
		///     count reached, phase still open -&gt; QuestGoal(Satisfied)
		///     </code>
		///     <para>
		///         The last line is a goal with open siblings in its phase (see <c>QuestProgress.PhaseComplete</c>): the
		///         step has not closed, so there is nothing to hand off.
		///     </para>
		///     <para>
		///         Advanced is the hand-off marker on the goal being left behind: it rides in the same frame as that goal's
		///         own Satisfied, and the successor goal's Satisfied follows whenever it is actually solved, up to eight
		///         minutes later in the corpus. It means "this one closed", not "the next goal opened".
		///     </para>
		///     <para>
		///         [V2: all 10 captured Advanced sightings are that pair - 10238 g1448, 12369 g7134, 12371 g3495, 10287
		///         g400 across Hoxxling_mage-heraldofxotli_login_gameplay{,2}, xxx_mage-{demo,necromancer}_login_play*,
		///         loot-drag-1538. The last goal of a quest (10238 g3490, 12369 g3492, 12371 g3497, 10287 g7363) sends
		///         Satisfied then QuestIIR 2/4 and no Advanced. No QuestIIR appears in any Progress or Advanced frame.]
		///     </para>
		/// </remarks>
		private async Task SendGoalUpdate(INetworkClient client, uint questId, uint goalId, bool satisfied, bool closesPhase, uint openedStep)
		{
			await _outbound.SendQuestGoal(client, questId, goalId, satisfied
				? QuestGoalUpdate.Satisfied
				: QuestGoalUpdate.Progress);

			if (satisfied && closesPhase)
				await _outbound.SendQuestGoal(client, questId, goalId, QuestGoalUpdate.Advanced, openedStep);
			if (satisfied)
				_goalScenes?.Queue(client, questId, goalId);
		}

		/// <summary>
		///     The shared head of every completion: QuestGoal (the goal is met), then QuestIIR active (2) and completed (4).
		/// </summary>
		/// <remarks>
		///     A quest closed by using an item on an NPC sends no QuestGoal, and QuestIIR 3 in place of 2: 17844, 17845 and
		///     17847 in frames 22289, 23630 and 24642 of a level 19-20 necromancer capture.
		/// </remarks>
		private async Task SendStageCompletion(INetworkClient client, uint questId, uint goalId, bool itemUsedOnNpc)
		{
			if (itemUsedOnNpc)
			{
				_goalScenes?.Queue(client, questId, goalId);
				await _outbound.SendQuestIir(client, questId, QuestCodec.StateClosedWithoutGoal);
				await _outbound.SendQuestIir(client, questId, QuestCodec.StateCompleted);
				return;
			}

			await _outbound.SendQuestGoal(client, questId, goalId, QuestGoalUpdate.Satisfied);
			_goalScenes?.Queue(client, questId, goalId); // runs once this burst is done, behind the successor and spent item
			await _outbound.SendQuestIir(client, questId, QuestCodec.StateActive);
			await _outbound.SendQuestIir(client, questId, QuestCodec.StateCompleted);
		}

		private static uint GoalRequired(CharacterQuest quest, QuestDefinition def, QuestGoalDefinition goal)
		{
			return Math.Max(IsPrimaryGoal(def, goal)
				? quest.GoalRequired
				: goal.RequiredCount, 1);
		}

		// Per-goal progress plumbing: the primary (lowest-Sequence) goal lives in the scalar CharacterQuest fields, and
		// secondary goals live in CharacterQuestGoal rows. These helpers route to the right store by goal identity.

		private static bool IsPrimaryGoal(QuestDefinition def, QuestGoalDefinition goal)
		{
			var primary = QuestProgress.InPlayOrder(def.Goals).FirstOrDefault();
			return primary != null && primary.GoalId == goal.GoalId;
		}

		/// <summary>
		///     Solves any ReachArea quest goal the player has just walked into range of. Called from the move handler on
		///     every accepted player move.
		/// </summary>
		/// <remarks>
		///     The goal targets are cached on the player's WorldEntity and loaded lazily once, so this stays a pure
		///     in-memory distance test with no database hit until a goal actually fires. A solved target is removed so it
		///     fires exactly once; SolveGoal handles the tick, completion and chain supersession. It lives here rather than
		///     in the move handler because deciding whether a goal is reached is quest logic, and both halves it needs -
		///     LoadReachGoals and SolveGoal - belong to this service.
		/// </remarks>
		public async Task CheckReachGoals(INetworkClient client, WorldEntity player, Vector3 position)
		{
			// A spot scene plays on arrival while its quest is active, whether or not the player has a reach goal left.
			if (_goalScenes != null)
				await _goalScenes.CheckSpots(client, player, position,
					async questId => (await _database.GetCharacterQuests(client.Session.Character.Id, QuestState.Active)).Any(q => q.QuestId == questId));

			var pending = player.Knowledge.PendingReachGoals ??= await LoadReachGoals(client.Session.Character.Id);
			if (pending.Count == 0)
				return;

			// Snapshot the in-range targets before solving: SolveGoal can complete a stage whose supersession calls
			// InvalidateReachGoals, setting PendingReachGoals to null for a reload on the next move, so the live list must
			// not be indexed across a solve. Removes are null-safe, and a target solved after an invalidation is excluded
			// from the reload because LoadReachGoals skips completed goals, so nothing double-fires.
			foreach (var target in pending.Where(t => t.MapId == player.MapId).ToList())
				await _cutscenes.TrySetup(client, target.GoalId, position);

			var reached = pending.Where(t => t.MapId == player.MapId && ReachedTarget(t, position)).ToList();
			foreach (var target in reached)
			{
				// A spot reached before its phase opens stays pending, so arriving again once it is open solves it.
				if (!await GoalOpen(client.Session.Character.Id, target.QuestId, target.GoalId))
					continue;

				player.Knowledge.PendingReachGoals?.Remove(target);
				_logger.LogInformation("Player {Char} reached quest {Quest} goal {Goal} area ({X},{Z}).", client.Session.Character.Name, target.QuestId, target.GoalId, target.X, target.Z);

				// A goal with a cutscene waits for the player's Play/Skip answer, which solves it (QuestCutsceneService).
				if (await _cutscenes.TryAsk(client, target.GoalId))
					continue;

				await SolveGoal(client, target.GoalId);
			}
		}

		// Inside the goal's client trigger volume where it has one - the full prism test, so a goal region stacked over
		// another does not fire from the wrong floor - else inside a cutscene's measured cylinder, else within the marker
		// radius, a horizontal circle around the goal's map pin.
		internal static bool ReachedTarget(ReachGoalTarget t, Vector3 position)
		{
			if (t.Region != null)
				return EnvironmentService.Contains(t.Region, position);
			if (t.Center is { } center)
				return MathF.Abs(position.Y - center.Y) <= t.HalfHeight
				       && (position.X - center.X) * (position.X - center.X) + (position.Z - center.Z) * (position.Z - center.Z) <= t.RadiusSq;
			return (position.X - t.X) * (position.X - t.X) + (position.Z - t.Z) * (position.Z - t.Z) <= t.RadiusSq;
		}
	}
}
