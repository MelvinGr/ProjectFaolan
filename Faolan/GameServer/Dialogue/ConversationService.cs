using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Threading.Tasks;
using Faolan.Core.Constants;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network;
using Faolan.Core.Progression;
using Faolan.Core.Network.Codecs.Dialogue;
using Faolan.Core.Network.Codecs.Quest;
using Faolan.Core.Network.Codecs.Text;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Network.Constants;
using Faolan.Core.Network.Protocol;
using Faolan.Core.Network.Server.ChatServer;
using Faolan.GameServer.Quest;
using Faolan.GameServer.Wire;
using Faolan.GameServer.World;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.Dialogue
{
	/// <summary>
	///     The NPC dialogue runtime: routes a TalkToNpc or KnubotAnswer to the captured conversation node for the
	///     requested (NPC, typeId, answer-path), re-addresses its packets to the live player and clicked NPC, advances
	///     the tree, and grants quests reached in a branch.
	/// </summary>
	/// <remarks>
	///     Quest-journal pushes go through the WorldBroadcaster; branch conditions match the player's quest state.
	/// </remarks>
	public sealed class ConversationService
	{
		// The GameAgent sender instance to use when a packet has none stored (retail's most common value); the real
		// per-conversation instance comes from ConversationPacket.SenderInstance.
		private const uint DefaultSenderInstance = 0x08;
		// The Knubot packets that end a conversation stage: an answer list (the next options) or a close-window.

		// The Knubot packets constructed from the typed codec (KnubotCodec) rather than replayed and substituted: all
		// four record types - the spoken line (AppendText), the window-open, the answer list and the close. Their
		// content - XML, options, value - is lifted from the captured record and rebuilt with the live player and NPC
		// endpoints, byte-identical to a substitution (ConversationConstruct tests) but routed through the typed codec.

		/// <summary>
		///     How soon after a screen is served a repeat greeting for the same NPC counts as the client's double-fire
		///     rather than a new talk. The in-client double-fire arrived 0.38 s after the first request and 0.19 s after the
		///     screen went out, which is what this is measured from; 0.75 s is that with headroom for lag. It only ever
		///     applies while the conversation is still open server-side - closing the window clears it, so a deliberate
		///     re-talk after a close is never held up by this.
		/// </summary>
		internal static readonly TimeSpan DuplicateGreetingWindow = TimeSpan.FromSeconds(0.75);

		// A KnubotCloseChatWindow (0xC4AF39EB) body, captured verbatim. It closes the NPC chat window with an empty
		// answer list - the remoteformat is id="0" with no options - which is retail's "this NPC has nothing more to
		// say" reply. The remoteformat, including its key, is byte-identical across every capture, so it is a reusable
		// constant; only the player instance at offset 12 is re-addressed. See SendConversationClose.
		private static readonly byte[] KnubotCloseChatWindowBody =
		[
			0x00, 0x00, 0x00, 0x7C, 0xC4, 0xAF, 0x39, 0xEB, 0x00, 0x00, 0xC3, 0x50, 0x01, 0x31, 0x6E, 0x71, 0x00, 0x00, 0x01, 0x00, 0x00, 0xC3, 0x50, 0x00, 0x01, 0x7E, 0x03, 0x00, 0x00, 0x00,
			0x01, 0x00, 0x5F, 0x3C, 0x72, 0x65, 0x6D, 0x6F, 0x74, 0x65, 0x66, 0x6F, 0x72, 0x6D, 0x61, 0x74, 0x20, 0x69, 0x64, 0x3D, 0x22, 0x30, 0x22, 0x20, 0x63, 0x61, 0x74, 0x65, 0x67, 0x6F,
			0x72, 0x79, 0x3D, 0x22, 0x31, 0x30, 0x30, 0x22, 0x20, 0x6B, 0x65, 0x79, 0x3D, 0x22, 0x2E, 0x66, 0x7A, 0x54, 0x75, 0x45, 0x79, 0x69, 0x75, 0x37, 0x42, 0x26, 0x23, 0x39, 0x32, 0x3B,
			0x5A, 0x59, 0x5A, 0x4D, 0x6F, 0x71, 0x31, 0x2D, 0x22, 0x20, 0x6B, 0x6E, 0x75, 0x62, 0x6F, 0x74, 0x3D, 0x22, 0x30, 0x22, 0x20, 0x20, 0x3E, 0x3C, 0x2F, 0x72, 0x65, 0x6D, 0x6F, 0x74,
			0x65, 0x66, 0x6F, 0x72, 0x6D, 0x61, 0x74, 0x3E
		];

		private readonly IChatServerDispatcher _agents;
		private readonly IDatabaseRepository _database;
		private readonly ILogger _logger;
		private readonly QuestProgressionService _questProgression;
		private readonly WorldBroadcaster _broadcaster;
		private readonly NpcBroadcaster _npcs;
		private readonly QuestBroadcaster _questBroadcaster;

		// The live world model - the approach trigger asks it who is standing near the player.
		private readonly WorldSimulation _sim;
		private readonly TeleportService _teleport;
		private readonly TravelService _travel;

		// A turn-in is a quest completion, so it pays the quest's stated reward the same way the objective path does.
		// Reached directly rather than through the progression service, which would only be forwarding.
		private readonly QuestRewardService _rewards;

		public ConversationService(IDatabaseRepository database, ILogger logger, WorldBroadcaster broadcaster, NpcBroadcaster npcs, QuestBroadcaster questBroadcaster, WorldSimulation sim,
			QuestProgressionService questProgression, TravelService travel, IChatServerDispatcher agents, QuestRewardService rewards, TeleportService teleport)
		{
			_teleport = teleport;
			_database = database;
			_agents = agents;
			_logger = logger;
			_broadcaster = broadcaster;
			_npcs = npcs;
			_questBroadcaster = questBroadcaster;
			_sim = sim;
			_questProgression = questProgression;
			_travel = travel;
			_rewards = rewards;
		}

		// How close the player must come to an NPC for its approach-triggered conversation to open. Measured at 12.9,
		// 13.8 and 10.9 units across three independent captures of Saddur's beach confrontation.
		private const float ApproachRadius = 15f;

		// The NPC templates that have an approach-triggered conversation, cached on first use. A small static set, so
		// the per-move check costs one hash lookup for the overwhelming majority of players, who are near nobody
		// special.
		private HashSet<uint>? _approachNpcs;

		/// <summary>
		///     Opens a conversation the player has just walked up to an NPC for - the approach trigger. Saddur's beach
		///     confrontation is the worked example: "{hidegoodbye}Who stands before Saddur?" fires on approach, with no
		///     click and no object.
		/// </summary>
		/// <remarks>
		///     <para>
		///         The radius is measured, not chosen: across three independent captures the window opens at 12.9, 13.8 and
		///         10.9 units from Saddur's spawn, so 15 covers all three with a little slack and stays far short of the
		///         next NPC (Casilda at 153 and beyond). It is deliberately small - a generous radius would open the
		///         conversation across a room.
		///     </para>
		///     <para>
		///         This is proximity to the NPC, not a bounded-area volume. Only volume entry lives in RDB 1000053 and the
		///         two are different mechanisms, so nothing here needs region geometry.
		///     </para>
		///     <para>
		///         It fires once per NPC per session (<c>ApproachedConversationNpcs</c>): Saddur's nodes carry no quest
		///         gate, so without a latch the window would re-open on every step taken near him. The templates that have
		///         one at all are cached here - matching on a display name would open Saddur's confrontation on any NPC
		///         sharing it - so a player walking past ordinary NPCs pays one hash lookup and no database hit.
		///     </para>
		/// </remarks>
		public async Task CheckApproach(INetworkClient client, WorldEntity player, Vector3 position)
		{
			var templates = _approachNpcs ??= [.. await _database.GetApproachConversationNpcs()];
			if (templates.Count == 0 || client.Session.ConversationNodeId != null)
				return; // nothing to open, or a conversation is already up

			var zone = _sim.World.ZoneForEntity(player);
			foreach (var npc in zone.EntitiesInRange(position, ApproachRadius, player.Handle))
			{
				if (npc.IsPlayer || !templates.Contains(npc.NpcTemplateId))
					continue;
				if (!client.Session.ApproachedConversationNpcs.Add(npc.Handle))
					continue; // already opened for this NPC this session

				if (await TryOpenApproachConversation(client, npc.NpcTemplateId, npc.Handle))
				{
					_logger.LogInformation("Player {Char} approached {Npc} - opening its server-initiated conversation.", client.Session.Character.Name, npc.Name);
					return; // one conversation at a time
				}
			}
		}

		/// <summary>
		///     The player picked option <paramref name="answerIndex" /> in the active conversation: resolves it to the
		///     option's own LDB id on the screen last sent, takes the edge that option opens, and serves where it lands. A
		///     branch the captures never walked closes the window gracefully so the client never hangs. An answer with no
		///     conversation behind it closes the window it came from, for the same reason.
		/// </summary>
		/// <remarks>
		///     The index is resolved against the screen actually on the player's display and is never persisted. The same
		///     screen offers different option lists in different quest states - Casilda's greeting has six - so an index
		///     means six different things while the option's string id means one.
		/// </remarks>
		public async Task AdvanceConversation(INetworkClient client, uint answerIndex, uint answeredNpcHandle = 0)
		{
			// An active conversation means both slots are set; guarding them here states that invariant once rather than
			// defaulting each further down, where a 0 handle would silently address the wrong NPC.
			if (client.Session.ConversationNodeId is not { } fromNodeId || client.Session.ConversationNpcHandle is not { } npcHandle)
			{
				// The client still shows a window and waits for the answer's reply; ignoring it leaves the player locked in
				// the dialogue. Close the window the answer names.
				_logger.LogInformation("Conversation: answer {Index} to NPC 0x{Npc:X} with no conversation open; closing its window.", answerIndex, answeredNpcHandle);
				if (answeredNpcHandle != 0)
					await SendConversationClose(client, answeredNpcHandle);
				return;
			}

			var npcName = client.Session.ConversationNpcName;
			if (client.Session.ConversationOptions.Count <= answerIndex)
			{
				// The client offered an option the screen just sent does not have. That is not a coverage gap but a
				// disagreement about what is on screen, so it is reported rather than closed as an un-walked branch.
				_logger.LogWarning("Conversation: npc={Name} answered option {Index} but the served screen offers {Count}; closing.", npcName, answerIndex,
					client.Session.ConversationOptions.Count);
				await SendConversationClose(client);
				return;
			}

			var optionId = client.Session.ConversationOptions[(int)answerIndex];
			var edge = await PickConversationEdge(client, fromNodeId, optionId);
			if (optionId == 0 && await Farewell(fromNodeId, edge) is { } farewell)
			{
				await ServeScreen(client, farewell, npcHandle);
				return;
			}

			if (edge == null)
			{
				_logger.LogInformation("Conversation: npc={Name} has no captured branch for option {Option} out of screen 0x{Node:X8}; closing.", npcName, optionId, fromNodeId);
				await SendConversationClose(client);
				return;
			}

			// Local travel rides this walk, and both of its steps are dialogue picks, which is why the hook is here
			// rather than in ServeScreen - a root can never be either one.
			//
			// The fare comes off before the screen that presents the destination list: retail's DispatchUpdateCash sits
			// immediately in front of "Your coin is good enough. Where to?", so it is charged here, on the way in. A
			// refusal - criminal, or too poor - must not then hand the player the list, so the window is closed instead.
			// The corpus has no refused traveller, so closing is the conservative reading rather than a captured one.
			if (!await _travel.TryChargeFare(client, edge.ToNodeId))
			{
				await SendConversationClose(client);
				return;
			}

			// A hand-in the player cannot pay is not served: the NPC's line would play on past the trade window and finish
			// the quest without the goods. The option leading to it is normally not offered (UnavailableOffersFor); this
			// holds where it was anyway.
			if (edge.To.TradeLineId != null && await _questProgression.OwesUnpayableDelivery(client.Session.Character, edge.To.NpcName, edge.To.NpcTemplateId))
			{
				_logger.LogInformation("Conversation: npc={Name} hand-in 0x{Node:X8} refused: the player cannot deliver the goods yet; closing.", npcName, edge.ToNodeId);
				await SendConversationClose(client);
				return;
			}

			// What the answer has the NPC hand over reaches the bag, and its goal is Satisfied, ahead of the reply.
			await _questProgression.GiveAnswerItems(client, edge.To.NpcTemplateId, optionId);

			await ServeScreen(client, edge.To, npcHandle, edge.GrantQuestId);

			// What the quest just granted uses up is handed over after its journal entry.
			if (edge.GrantQuestId is { } taken)
				await _questProgression.GiveAnswerItems(client, edge.To.NpcTemplateId, optionId, taken);

			// The destination pick: retail closes the chat window and then teleports - the close is the served screen's
			// only packet - so the trip runs after the screen, in the same text-precedes-state order the quest grants
			// follow.
			await _travel.TryTravel(client, fromNodeId, optionId);
		}

		/// <summary>
		///     Opens a conversation the server initiates - one with no player TalkToNpc in front of it, served because an
		///     event fired. Casilda's city-door farewell is the worked example: the player uses the door, the escort
		///     completes, and retail opens her window unprompted.
		/// </summary>
		/// <returns>
		///     False when the NPC has no such root, or - for the object trigger - when it is not spawned for this player,
		///     which is the right outcome for an escortee who is not there.
		/// </returns>
		public async Task<bool> TryOpenApproachConversation(INetworkClient client, uint npcTemplateId, uint npcHandle)
		{
			return await OpenRoot(client, npcTemplateId, ConversationTrigger.Approach, null, npcHandle) != null;
		}

		public async Task<bool> TryOpenTriggeredConversation(INetworkClient client, uint npcTemplateId, uint worldObjectId)
		{
			// The escortee is found by template, so a same-named bystander cannot answer for them. The session already
			// carries this map beside the name one, written on the adjacent line.
			var handle = client.Session.SpawnedNpcTemplatesByHandle
				.FirstOrDefault(kv => kv.Value == npcTemplateId)
				.Key;
			if (handle == 0)
				return false; // the escortee is not spawned for this player - the conversation simply does not open

			if (EligibleRoots(await _database.GetConversationEntries(npcTemplateId, ConversationTrigger.UseWorldObject, worldObjectId), client.Session.Character?.MapId).Length == 0)
				return false;

			// The escort is over: she stops, walks up to her farewell spot short of the object, and her window opens as
			// she arrives. Left following, the client still holds her in formation and the dialogue camera frames the
			// wrong spot; opened at once, the camera catches the client still walking her onto her stop.
			if (_sim.PlayerWorldEntity(client) is not { } player || !_sim.World.ZoneForEntity(player).TryGet(handle, out var escortee))
				return await OpenRoot(client, npcTemplateId, ConversationTrigger.UseWorldObject, worldObjectId, handle) != null;

			if (escortee.Following)
				await _npcs.StandDownFollower(escortee);

			var walk = TimeSpan.Zero;
			if (_sim.World.ZoneForEntity(player).WorldObjects.FirstOrDefault(o => o.Row.Id == worldObjectId) is { } gate)
				walk = await _npcs.WalkToStandOff(escortee, gate.Position, FarewellStandOff);

			// The object stays shut to the player until she has gone through it (NpcBroadcaster.ScheduleScriptedExit):
			// the hold lifts when she leaves the world.
			escortee.FarewellAtObjectId = worldObjectId;
			Task.RunAfter(walk + FarewellAfterArrival, () => _sim.RunInZoneOf(client, async () =>
			{
				if (!_sim.World.ZoneForEntity(escortee).TryGet(handle, out _))
					return; // she left the world meanwhile

				// Retail's second StopIIR, in the window's own frame: she is placed where the window will frame her.
				await _npcs.BroadcastNpcStop(escortee);
				await OpenRoot(client, npcTemplateId, ConversationTrigger.UseWorldObject, worldObjectId, handle);
			}), _logger);
			return true;
		}

		/// <summary>
		///     How far short of the object that ended her escort the escortee stands for her farewell.
		/// </summary>
		/// <remarks>
		///     Retail completes the escort and stops her on the use, places her (SetPosIIR) ~10 units back, and she walks
		///     up to one spot - (738.9, 176.8, 665.7) in <c>1-5 ranger</c> frame 15531, (738.6, 176.9, 665.5) in
		///     <c>1-10 barbarian</c> frame 19901 - 8 units from the city gate. Her window opens with a second StopIIR
		///     there, 2.1 s and 1.8 s after the use: the ~10-unit walk at her 5 u/s, so the pause is the walk, not a
		///     clock.
		/// </remarks>
		private const float FarewellStandOff = 8f;

		/// <summary>The beat between the escortee arriving at her farewell spot and her window opening.</summary>
		private static readonly TimeSpan FarewellAfterArrival = TimeSpan.FromSeconds(0.1);

		/// <summary>How long after the window closes an NPC that turned hostile in its dialogue starts the fight.</summary>
		/// <remarks>
		///     Saddur's flip - the doubled CarsGroup restate, then the weapon draw, hate list and CombatMode 4 - lands 3.0 s
		///     after <c>KnubotCloseChatWindow</c> in all four captured fights (<c>1-5 ranger</c> frame 10531,
		///     <c>1-5 priest of mitra</c> frame 11136, <c>1-10 barbarian</c> frame 15968, <c>session-20261207-211646</c>
		///     frame 10577), and his first swing about a second after that.
		/// </remarks>
		private static readonly TimeSpan TurnHostileDelay = TimeSpan.FromSeconds(3.0);

		/// <summary>
		///     Opens one of an NPC's dialogue roots and serves its screen.
		/// </summary>
		/// <remarks>
		///     The three ways retail opens a window - the player clicking, using an object, or walking up - differ only in
		///     the trigger they look up with, so they are one method rather than three near-copies. Several roots can share
		///     a trigger and differ only by quest gate (Casilda has six talk roots); the gate rule is the one the branches
		///     use.
		/// </remarks>
		/// <returns>
		///     The root served, or null when the NPC has none for this trigger. The root rather than a bool because the
		///     caller needs the NPC's display name afterwards, for the talk-goal match, and the root is where that label
		///     lives - reading it back off the session would be wrong, since a terminal screen ends the conversation and
		///     clears it.
		/// </returns>
		private async Task<ConversationEntry?> OpenRoot(INetworkClient client, uint npcTemplateId, ConversationTrigger trigger, uint? worldObjectId, uint npcHandle)
		{
			var roots = EligibleRoots(await _database.GetConversationEntries(npcTemplateId, trigger, worldObjectId), client.Session.Character?.MapId);
			if (roots.Length == 0)
				return null;

			// Remember the door or gate that opened this window, for a script event fired when it closes: Casilda's
			// `RunToTortage` sends her to the object the player just used, and the handler that knew which one has
			// already returned by then.
			client.Session.ConversationTriggerObjectId = worldObjectId;

			var character = client.Session.Character;
			var quests = character == null
				? []
				: await _database.GetCharacterQuests(character.Id);

			// Retail's greeting is not one line: an NPC opens with a full welcome the first time a player opens its
			// window and a terse one every time after - Elethia's "Hello.{social greet}" becomes "What now?". Only four
			// NPCs in the corpus were captured saying both, so the column is null on nearly every root and narrows
			// nothing; where it is set, the roots for the other meeting must not be candidates at all.
			var repeat = !client.Session.GreetedConversationNpcs.Add(npcTemplateId);
			var eligible = Array.FindAll(roots, r => r.RepeatGreeting == null || r.RepeatGreeting == repeat);
			if (eligible.Length == 0)
				eligible = roots; // the captures only ever caught this NPC on the other meeting - serve what we have

			// A greeting gated on a quest that has business with this NPC beats one gated on a quest that merely happened to
			// be open when it was captured (AimedAt).
			// A greeting gated on a goal of a quest serves only while that goal is current (AtCurrentGoal).
			ConversationEntry? opening;
			if (character == null)
				opening = PickByLatestQuest(eligible, quests);
			else
			{
				var held = await _database.GetCharacterQuestsWithDefinitions(character.Id);
				var active = held.Where(q => q.Quest.State == QuestState.Active).ToArray();
				var atGoal = AtCurrentGoal(eligible, active, await _database.GetCharacterQuestGoals(character.Id));
				opening = PickByLatestQuest(AimedAt(atGoal, held, npcTemplateId, roots[0].NpcName), quests);
			}
			if (opening == null)
			{
				// No gate matched. For an NPC whose greetings are quest-gated, that means the player is in a state no
				// capture recorded, and its unconditional root is not a default - it is the greeting harvested for
				// somebody else's progress. Serving it hands the player plausible but wrong dialogue, so the gap is
				// reported instead: an uncaptured state is a gap to surface, not a hole to fill with the nearest thing.
				//
				// This applies only when the player is past the gated states, never before them. The ungated root is
				// the harvested greeting for a character with no chain progress (see
				// docs/subsystems/knubot-conversation-packets.md - "the least-informed class is the unconditional
				// fallback"), so a fresh character matches no gate for the ordinary reason and must still be served it,
				// or it can never start the chain. Only once a gating quest has been completed does falling through
				// mean a state after everything captured.
				//
				// Scoped to NPCs that have a gate: the 107 NPCs whose only root is unconditional are unaffected, and
				// their one greeting really is for everyone. 10 NPCs carry both shapes and are the ones this covers.
				//
				// And only a gate on a quest that concerns this NPC counts, the same test AimedAt applies. A gate can be
				// a quest that merely happened to be active when the greeting was captured: Alyssa's greetings are gated
				// on Paranoia (11176) and The Barmaid (10287), neither of which has a goal on her, and a player who has
				// finished both but never taken her Red Hand Guard (13041) is a player before her chain, whom retail
				// greets with the "[DRY TIMES]" offer (a level 1-10 barbarian capture, frame 37757).
				var pastTheGates = character != null && PastTheGates(eligible,
					(await _database.GetCharacterQuestsWithDefinitions(character.Id)).Where(q => q.Quest.State == QuestState.Completed), npcTemplateId, roots[0].NpcName);

				// Retail never leaves a quest giver mute: past every captured state, Laranga still greets and offers what the
				// player can take. A greeting whose every option is an offer they can take or one already used up serves
				// that, trimmed like any other (AnyStateGreeting).
				if (pastTheGates && character != null && await AnyStateGreeting(eligible, npcTemplateId, character) is { } fallback)
				{
					_logger.LogInformation("Conversation: npc={Name} ({Template}) is past its captured states; serving greeting 0x{Node:X8} of offers alone.", roots[0].NpcName,
						npcTemplateId, fallback.NodeId);
					opening = fallback;
				}
				else if (pastTheGates)
				{
					_logger.LogInformation("Conversation: npc={Name} ({Template}) has quest-gated greetings but none match this player's state - no capture of it, so nothing is served.",
						roots[0].NpcName, npcTemplateId);

					if (character != null)
						await _agents.CharacterSay(npcHandle, $"({roots[0].NpcName}: no dialogue captured for this quest state yet)", [character.Id]);

					return null;
				}
				else
					opening = Array.Find(eligible, r => r.ConditionQuestId == null);
			}

			if (opening == null)
				return null;

			if (character != null)
				opening = await FullestMenu(opening, eligible, quests, npcTemplateId, roots[0].NpcName);

			if (opening.ConditionQuestId != null)
				_logger.LogInformation("Conversation: npc={Name} ({Template}) opened its {Trigger} root gated on quest {Quest} {State}.", opening.NpcName, npcTemplateId, trigger,
					opening.ConditionQuestId, opening.ConditionQuestState);

			if (trigger == ConversationTrigger.Talk && await _database.RotatesGreeting(npcTemplateId))
				RotateGreetingLine(opening.Node, await _database.GetGreetingScreens(npcTemplateId), Random.Shared);

			await ServeScreen(client, opening.Node, npcHandle);
			return opening;
		}

		/// <summary>
		///     A greeting slower than this is logged as a warning, so a talk that seems to hang can be told apart from one
		///     the server never answered.
		/// </summary>
		private const int SlowGreetingMs = 250;

		/// <summary>
		///     Starts an NPC conversation from its greeting: routes by the clicked NPC's stable template id - handles are
		///     session-volatile and display names are ambiguous - to the NPC's Talk root, and serves the screen it opens on.
		/// </summary>
		/// <remarks>
		///     Runs for world-burst and create-world sessions alike; the create-world scripted intro stays the fallback for
		///     NPCs with no captured dialogue. The graph lives in the database (ConversationEntry, ConversationNode,
		///     ConversationEdge), imported from captures by Faolan.Importer. Option picks after the greeting are
		///     KnubotAnswers, handled by <see cref="AdvanceConversation" />.
		/// </remarks>
		/// <returns>True if a greeting was found and served.</returns>
		public async Task<bool> TryReplayConversation(INetworkClient client, uint field3, uint clickedNpcHandle)
		{
			if (client.Session is { WorldEntered: false, EntryMode: not WorldEntryMode.CreateWorld })
				return false;

			// The client sends TalkToNpc(field3=0), the greeting, then a TalkToNpc(field3!=0) follow-up, which the
			// behaviour handler commits. Only the greeting opens the dialogue; a non-greeting click while a
			// conversation is already active is absorbed - true, with no reply - so it does not reset or close it.
			if (field3 != 0)
				return client.Session.ConversationNodeId != null;

			// A second greeting for the NPC whose screen was just served is the client firing the talk twice - a double
			// click, or a click plus the interact key - and is absorbed the same way. Answered, it re-opens the window
			// over the one on display; the client then closes one of the two, which ends the conversation here, and
			// the answer the player picks on the window left standing is dropped, locking them in the dialogue camera.
			// Only inside DuplicateGreetingWindow, so a server that thinks a dialogue is still open never refuses a
			// deliberate talk for good.
			if (clickedNpcHandle != 0 && client.Session.ConversationNodeId != null && client.Session.ConversationNpcHandle == clickedNpcHandle &&
			    DateTimeOffset.UtcNow - client.Session.ConversationServedAt < DuplicateGreetingWindow)
			{
				_logger.LogInformation("Conversation: absorbed a duplicate greeting for NPC 0x{NpcTemplate:X} while its screen is open.", clickedNpcHandle);
				return true;
			}

			if (!client.Session.SpawnedNpcTemplatesByHandle.TryGetValue(clickedNpcHandle, out var npcTemplateId))
				return false; // unknown NPC (not spawned this session) -> create-world scripted intro fallback

			// Pick the greeting in the player's current, pre-completion quest state so a talk stage shows its own
			// dialogue: Casilda's "I'll protect you now" one-off is gated on HasQuest(13480), so it must be picked while
			// 13480 is still active.
			var clock = System.Diagnostics.Stopwatch.StartNew();
			if (await OpenRoot(client, npcTemplateId, ConversationTrigger.Talk, null, clickedNpcHandle) is not { } opened)
				return false;

			if (clock.ElapsedMilliseconds >= SlowGreetingMs)
				_logger.LogWarning("Conversation: greeting for NPC 0x{Npc:X} (template {Template}) took {Ms} ms to serve.", clickedNpcHandle, npcTemplateId, clock.ElapsedMilliseconds);

			// Serve first, complete after. Both quest-completion paths run here, once the text is on the wire, because
			// that is the order retail sends them in. Two independent captures agree, on different characters and
			// different quests:
			//
			//   compeltefirstquest  t=57.3 : KnubotOpenChatWindow -> KnubotAppendText "...{resolvegoal BJGY}{delay 1}"
			//                                -> QuestGoal Satisfied -> QuestIIR 2 -> QuestJournal -> QuestIIR 4
			//                                -> QuestFullUpdate (the next stage)
			//   ...questcomplete    t=373.3: byte-for-byte the same order
			//
			// The grant side is the same shape (...questcomplete t=334.5: AppendText -> MainQuestUpdate ->
			// QuestFullUpdate), so text-precedes-state is the rule for the whole dialogue rather than a completion quirk.
			//
			// The ordering is also what makes the greeting pick correct. Completing before PickConversationScreen flips
			// the quest to Completed, so the pick matches the HasCompletedQuest variant and the player is handed the
			// post-quest "already done" line instead of the turn-in line. Retail has no separate reward node to reach
			// for - the turn-in text is the in-progress variant, carrying an inline {resolvegoal <4CC>} directive - so
			// serving pre-completion serves exactly the right screen.
			await TryTurnInQuests(client, npcTemplateId);

			// Complete the TalkToNpc goal - freeing Casilda takes 13480 to the escort 12407 - so the freeing dialogue
			// shows once, then the stage completes and the next talk sees the completed state and gets the post-quest
			// greeting.
			//
			// Matched by template first, name second. A TalkToNpc goal's own TrailingRefId is not the NPC: on the 12
			// talk goals that carry one it is the item the player hands over (quest 12371's Turach goal carries 193400,
			// the Shipwrecked stone brick). `QuestGoalDefinition.TargetTemplateId` is the id to match on, resolved at
			// import from the name the client's own RDB data states. Both are passed because only 278 goals have
			// resolved so far; the rest name NPCs on maps that have not been imported and still match on the string.
			//
			// An NPC who takes hand-ins through the trade window keeps its delivery goals for the window: retail takes
			// the items only once the client answers KnubotFinishTrade (FinishTrade below), never on the greeting.
			await _questProgression.AdvanceTalkGoals(client, opened.NpcName, npcTemplateId,
				includeDeliveries: !await _database.TakesHandInsByTrade(npcTemplateId), grantedHere: await GrantedBy(npcTemplateId));
			return true;
		}

		/// <summary>
		///     The line the NPC parts with when the player answers "Goodbye" on <paramref name="fromNodeId" />, or null to take
		///     <paramref name="captured" /> as it is.
		/// </summary>
		private async Task<ConversationNode?> Farewell(uint fromNodeId, ConversationEdge? captured)
		{
			var farewells = await _database.GetFarewellScreens(fromNodeId);
			var draws = farewells.Length > 1 && await _database.RotatesGreeting(farewells[0].NpcTemplateId);
			return PickFarewell(captured, farewells, draws, Random.Shared);
		}

		/// <summary>The choice <see cref="Farewell" /> makes, over loaded data.</summary>
		/// <param name="captured">The branch "Goodbye" takes out of the screen, or null when no capture clicked it there.</param>
		/// <param name="farewells">The NPC's farewells (<c>GetFarewellScreens</c>).</param>
		/// <param name="draws">Whether the NPC draws its opening and parting lines (<see cref="RotatingGreeting" />).</param>
		/// <remarks>
		///     Retail's farewell belongs to the NPC, not to the screen: over the corpus Alyssa answers "Goodbye" on any of her
		///     screens with one of five lines, evenly, and an NPC with one farewell says it from every screen (Turach's
		///     2834, 36 times from 15 screens). So an NPC that draws takes any of its farewells, and a screen no capture said
		///     "Goodbye" on answers with the NPC's farewell where there is only one. A "Goodbye" that leads to anything but a
		///     farewell is served as captured.
		/// </remarks>
		internal static ConversationNode? PickFarewell(ConversationEdge? captured, IReadOnlyList<ConversationNode> farewells, bool draws, Random rng)
		{
			if (captured != null && farewells.All(f => f.Id != captured.ToNodeId))
				return null;
			if (draws && farewells.Count > 1)
				return farewells[rng.Next(farewells.Count)];

			return captured == null && farewells.Count == 1 ? farewells[0] : null;
		}

		/// <summary>
		///     The branch out of <paramref name="fromNodeId" /> that clicking option <paramref name="optionId" /> takes, or
		///     null when the captures never walked it.
		/// </summary>
		/// <remarks>
		///     The gate lives on the branch rather than on the screen: two harvested walks reached Turach's 2832 by the
		///     same option with identical screen content, one granting quest 12371 and one granting nothing, and that
		///     difference belongs to how the screen was reached. Most options have a single unconditional edge, which is
		///     the fast path.
		/// </remarks>
		private async Task<ConversationEdge?> PickConversationEdge(INetworkClient client, uint fromNodeId, uint optionId)
		{
			var character = client.Session.Character;
			var branches = ForPlayer((await _database.GetConversationEdges(fromNodeId)).Where(e => e.OptionId == optionId), character);
			if (branches.Length == 0 && optionId != 0)
			{
				// A greeting variant with the very menu of another is the same point in the NPC's script, so it answers
				// the way that one does, gates and all (SameMenuBranches).
				var sameMenu = SameMenuBranches(ForPlayer(await _database.GetSameOptionEdgesElsewhere(fromNodeId, optionId), character),
					await _database.GetConversationContentKey(fromNodeId));
				if (!sameMenu.Any(e => e.ConditionQuestId != null))
					return await SameOptionElsewhere(fromNodeId, optionId, character);

				_logger.LogInformation("Conversation: option {Option} was never walked out of screen 0x{Node:X8}; taking the gated branches of a screen with the same menu.", optionId,
					fromNodeId);
				branches = [.. sameMenu];
			}

			if (branches.Length == 0)
				return null;
			if (branches.Length == 1)
				return branches[0];

			var quests = character == null
				? []
				: await _database.GetCharacterQuests(character.Id);

			var matched = PickByLatestQuest(branches, quests);
			if (matched != null)
			{
				_logger.LogInformation("Conversation: option {Option} out of screen 0x{Node:X8} took the branch gated on quest {Quest} {State}.", optionId, fromNodeId, matched.ConditionQuestId,
					matched.ConditionQuestState);
				return matched;
			}

			return Array.Find(branches, e => e.ConditionQuestId == null);
		}

		/// <summary>
		///     The branch an un-walked option takes, borrowed from where the same option leads elsewhere in the same NPC's
		///     dialogue; null when that is not one unambiguous answer.
		/// </summary>
		/// <remarks>
		///     <para>
		///         The captures walk a branch out of the screen it was clicked on, so an answer offered on two screens is
		///         only wired where someone happened to pick it. Laranga's "Hail, I am Wall-Captain Laranga." offers
		///         "[HAS SHACKLES]I seek to enter the city." (1062) and no capture picked it there, while the same 1062
		///         out of her Nadini screen leads to "I can't let you in." - so the greeting's first answer closed the
		///         window.
		///     </para>
		///     <para>
		///         An option is the NPC's own LDB string, and the same string on the same NPC is the same answer, so where
		///         it went once is where it goes. Borrowed only when it is one answer: every other branch of that option
		///         agreeing on both the screen it serves and the quest it grants. "Goodbye" (0) is excluded, because each
		///         screen has its own farewell. Anything less closes the window.
		///     </para>
		///     <para>
		///         A gated branch blocks the borrow only when it answers differently from the unconditional ones. The
		///         importer gates a branch on the quest state its capture was in, so the same click recorded once with and
		///         once without a quest active leaves a gated twin that leads to the same screen. Such a gate says nothing
		///         about the answer. Laranga's "I'm looking for Nadini." (1061) is the case: every branch of it, gated on
		///         10592 or 10286 or not gated, reaches her line 1376, so her 12373 greeting, where no capture picked it,
		///         closed the window.
		///     </para>
		///     <para>
		///         When the branches disagree, the ones clicked on a screen offering exactly the menu on display decide,
		///         if they agree among themselves: the same option list is the same point in the NPC's script. Laranga's
		///         1062 leads to "I can't let you in." twice, once with her Nadini option and once without, and her
		///         greeting offers the Nadini option, so it is the variant that carries it.
		///         With no screen offering exactly that menu, the screens sharing the most of its buttons decide, on the
		///         same condition.
		///     </para>
		/// </remarks>
		private async Task<ConversationEdge?> SameOptionElsewhere(uint fromNodeId, uint optionId, Character? character)
		{
			if (optionId == 0)
				return null;

			var elsewhere = ForPlayer(await _database.GetSameOptionEdgesElsewhere(fromNodeId, optionId), character);
			var borrowed = BorrowSameOption(elsewhere, await _database.GetConversationContentKey(fromNodeId));
			if (borrowed != null)
				_logger.LogInformation("Conversation: option {Option} was never walked out of screen 0x{Node:X8}; taking the branch the same option takes elsewhere (to 0x{To:X8}).",
					optionId, fromNodeId, borrowed.ToNodeId);
			return borrowed;
		}

		/// <summary>
		///     The option's branches out of the NPC's screens offering exactly the menu of <paramref name="displayedContentKey" />,
		///     gates kept, one of each distinct branch.
		/// </summary>
		/// <remarks>
		///     The captures fold each greeting variant into a screen of its own, and a walk is stored only under the
		///     variant it was clicked on. Laranga's 10286 greeting is the case: "Hail, I am Wall-Captain Laranga." and
		///     "Another day on Tortage..." offer the same "[SHACKLES REMOVED]No slave irons, Laranga. Let me in.", the
		///     road to her letter for Tina (a 1-10 barbarian and a level 5-10 bear shaman capture both walk it), but only
		///     the second carries the branch - and that branch is gated on quest 10320, which <see cref="BorrowSameOption" />
		///     refuses to lend. A screen with the identical menu is the same moment, so its gated branches are lent whole
		///     and the gate is decided on the player, as on the screen itself.
		/// </remarks>
		internal static IReadOnlyList<ConversationEdge> SameMenuBranches(IReadOnlyList<ConversationEdge> elsewhere, string? displayedContentKey)
		{
			if (displayedContentKey == null)
				return [];

			var menu = OptionsOf(displayedContentKey);
			return
			[
				.. elsewhere.Where(e => e.OptionId != 0 && e.From != null && OptionsOf(e.From.ContentKey).SequenceEqual(menu))
					.DistinctBy(e => (e.ToNodeId, e.ConditionQuestId, e.ConditionQuestState, e.GrantQuestId))
			];
		}

		/// <summary>
		///     The one answer the same option's other branches agree on, or null: none, a gated one answering differently from
		///     the unconditional ones, or two that differ in the screen they serve or the quest they grant - unless the
		///     branches out of a screen with the same menu as <paramref name="displayedContentKey" />, or failing that the
		///     closest menu, agree. The rule of <see cref="SameOptionElsewhere" />.
		/// </summary>
		/// <param name="elsewhere">The option's branches out of the NPC's other screens, with <c>From</c> loaded for the tie-break.</param>
		/// <param name="displayedContentKey">The ContentKey of the screen on display, or null to apply no tie-break.</param>
		internal static ConversationEdge? BorrowSameOption(IReadOnlyList<ConversationEdge> elsewhere, string? displayedContentKey = null)
		{
			if (elsewhere.Count == 0 || elsewhere.Any(e => e.OptionId == 0))
				return null;

			// A gated branch that leads where an unconditional one does is a capture-state twin, not a different answer.
			var open = elsewhere.Where(e => e.ConditionQuestId == null).ToList();
			if (open.Count == 0 || elsewhere.Any(e => e.ConditionQuestId != null && !open.Exists(o => o.ToNodeId == e.ToNodeId && o.GrantQuestId == e.GrantQuestId)))
				return null;

			elsewhere = open;

			if (OneAnswer(elsewhere) is { } agreed)
				return agreed;

			if (displayedContentKey == null)
				return null;

			var menu = OptionsOf(displayedContentKey);
			var sameMenu = elsewhere.Where(e => e.From != null && OptionsOf(e.From.ContentKey).SequenceEqual(menu)).ToList();
			if (sameMenu.Count > 0)
				return OneAnswer(sameMenu);

			// No screen offers exactly this menu: the closest one decides, by how many of the displayed buttons it also
			// offers. Tina's night greeting is the case - its "[NIGHT TO DAY]" was only ever clicked on a quest
			// variant of that greeting (the same menu less the quest button) and on a one-button screen; the two lead
			// to the same line with and without "Goodbye!", and the greeting's own variant is the one that matches.
			// Equal overlap goes to the screen with the fewest buttons the display lacks: Laranga's "I can't let you in."
			// offers 12484, 12485 and "I'm looking for Nadini." (1061), and 1061 was clicked on screens offering 1061 and
			// Goodbye, and on screens adding 1062; both share two buttons with it, and only the first adds none.
			var byOverlap = elsewhere.Where(e => e.From != null)
				.GroupBy(e => (Shared: OptionsOf(e.From.ContentKey).Count(menu.Contains), Extra: OptionsOf(e.From.ContentKey).Count(o => !menu.Contains(o))))
				.OrderByDescending(g => g.Key.Shared)
				.ThenBy(g => g.Key.Extra)
				.FirstOrDefault();
			return byOverlap == null ? null : OneAnswer([.. byOverlap]);

			static ConversationEdge? OneAnswer(IReadOnlyList<ConversationEdge> edges)
			{
				var first = edges[0];
				if (edges.All(e => e.ToNodeId == first.ToNodeId && e.GrantQuestId == first.GrantQuestId))
					return first;

				// Two targets can still be one answer: a capture that re-sent the screen it was on ahead of the reply
				// stores the pair as one screen, and what stays on display is the reply. Agreeing on the screen left
				// showing, the clean one is the answer. The importer no longer harvests such screens and the shipped
				// data holds none (ConversationCaptureGlueTests); this keeps a database appended before then answering.
				if (edges.Any(e => e.To == null || e.GrantQuestId != first.GrantQuestId))
					return null;

				var shown = ScreenLeftShowing(first.To!.ContentKey);
				return edges.All(e => ScreenLeftShowing(e.To!.ContentKey) == shown)
					? edges.FirstOrDefault(e => e.To!.ContentKey == shown, first)
					: null;
			}
		}

		/// <summary>
		///     The part of a screen's ContentKey left on display: from the last NPC line that follows a run of options, or
		///     the whole key when no line does. A stored screen that carries a second line after its options is a capture
		///     that re-sent one screen ahead of the next.
		/// </summary>
		internal static string ScreenLeftShowing(string contentKey)
		{
			var parts = contentKey.Split(',');
			var start = 0;
			for (var i = 1; i < parts.Length; i++)
			{
				if (parts[i].StartsWith(NpcLinePrefix, StringComparison.Ordinal) && parts[i - 1].StartsWith(OptionCategoryPrefix, StringComparison.Ordinal))
					start = i;
			}

			return string.Join(",", parts.Skip(start));
		}

		/// <summary>
		///     The option buttons a screen offers, in order: the <c>50001</c> entries of its ContentKey.
		/// </summary>
		private static List<string> OptionsOf(string contentKey)
		{
			return [.. contentKey.Split(',').Where(part => part.StartsWith(OptionCategoryPrefix, StringComparison.Ordinal))];
		}

		/// <summary>
		///     The LDB category of an option button inside a ContentKey (<see cref="ConversationNode.ContentKey" />).
		/// </summary>
		private const string OptionCategoryPrefix = "50001:";

		/// <summary>
		///     The options of a screen the player is not offered now: offers of quests already held
		///     (<see cref="SpentOffers" />) or above the player's level (<see cref="OffersAboveLevel" />), and options the NPC
		///     withdraws or holds back at the player's quest state (<see cref="BlockedOptions" />).
		/// </summary>
		private async Task<IReadOnlySet<uint>> UnavailableOffersFor(Character character, ConversationNode node, IReadOnlyList<uint> offered)
		{
			var nodeId = node.Id;
			var edges = await OfferGraphBelow(nodeId);
			var quests = await _database.GetCharacterQuests(character.Id);
			var held = quests.Select(q => q.QuestId).ToHashSet();
			var completed = quests.Where(q => q.State == QuestState.Completed).Select(q => q.QuestId).ToHashSet();
			var keys = (await _database.GetConversationNodeKeys(node.NpcTemplateId)).Select(k => k.ContentKey).ToArray();
			var unavailable = new HashSet<uint>(SpentOffers(nodeId, offered, edges, held, completed, node.ContentKey, keys));
			unavailable.UnionWith(BlockedOptions(offered, await _database.GetConversationOptionWithdrawals(node.NpcTemplateId),
				await _database.GetConversationOptionRequirements(node.NpcTemplateId), quests));

			// An option this screen displays but no capture clicked here is answered with its branch from another screen of
			// the NPC (GetSameOptionEdgesElsewhere), so its offer is judged by that branch's grants.
			var here = edges.GetValueOrDefault(nodeId) ?? [];
			var borrowed = offered.Where(o => o != 0 && !Array.Exists(here, e => e.OptionId == o)).ToArray();
			if (borrowed.Length > 0)
			{
				var (_, graph) = await _database.GetConversationGraph(node.NpcTemplateId);
				var ids = borrowed.SelectMany(o => OptionGrants(graph, o)).Distinct().ToArray();
				unavailable.UnionWith(BorrowedOffersGone(node.ContentKey, offered, here, graph, keys, held, completed, await JudgedOfferLevels(ids), character.Level));
			}

			// An option that leads to a hand-in the player cannot pay - "[HAS WAGON]I've got your stonebricks." while the
			// stonebricks are still in the quarry - is not offered. Every capture shows it only once the goods are held.
			var handIns = offered.Where(o => o != 0 && LeadsToHandIn(nodeId, o, edges)).ToArray();
			if (handIns.Length > 0 && await _questProgression.OwesUnpayableDelivery(character, node.NpcName, node.NpcTemplateId))
				unavailable.UnionWith(handIns);

			var granted = edges.Values.SelectMany(es => es).Select(e => e.GrantQuestId).OfType<uint>().Distinct().ToArray();
			if (granted.Length > 0)
			{
				// Only the quests QuestOfferBand judges are held back by level: a chain step, a Destiny quest or a quest of an
				// uncaptured line is offered far above the player.
				unavailable.UnionWith(OffersAboveLevel(nodeId, offered, edges, await JudgedOfferLevels(granted), character.Level));
			}

			return unavailable;
		}

		/// <summary>The level of each of <paramref name="questIds" /> that <see cref="QuestOfferBand" /> judges.</summary>
		private async Task<Dictionary<uint, uint>> JudgedOfferLevels(IReadOnlyCollection<uint> questIds)
		{
			var lines = await _database.GetQuestLineMembership(questIds);
			return QuestOfferBand.JudgedLevels(await _database.GetQuestDefinitions([.. questIds]),
				lines.ToDictionary(l => l.Key, l => (QuestLineMembership?)l.Value));
		}

		/// <summary>
		///     Whether <paramref name="optionId" /> on <paramref name="nodeId" /> opens a hand-in: a screen with an NPC line
		///     that asks for the goods (<see cref="ConversationNode.TradeLineId" />).
		/// </summary>
		internal static bool LeadsToHandIn(uint nodeId, uint optionId, IReadOnlyDictionary<uint, ConversationEdge[]> edges)
		{
			return (edges.GetValueOrDefault(nodeId) ?? []).Any(e => e.OptionId == optionId && e.To?.TradeLineId != null);
		}

		/// <summary>
		///     For an NPC that draws its greeting line at random (<see cref="RotatingGreeting" />), swaps the line of the
		///     greeting about to be served for one drawn evenly from the distinct lines of its greetings, leaving the menu
		///     as it is. The line is the greeting's only category-50002 screen; its parameters are the session slots, which every
		///     greeting line carries alike.
		/// </summary>
		/// <param name="opening">The greeting to serve, loaded for this conversation only: it is changed in place.</param>
		internal static void RotateGreetingLine(ConversationNode opening, IEnumerable<ConversationNode> greetings, Random rng)
		{
			// A greeting that takes goods or starts a script does so by its own line.
			var target = opening.TradeLineId == null && opening.ClientScriptId == null ? LineOf(opening) : null;
			if (target == null)
				return;

			var lines = greetings.Where(g => g.TradeLineId == null && g.ClientScriptId == null).Select(LineOf).OfType<ConversationScreen>().DistinctBy(s => s.ScreenId).OrderBy(s => s.ScreenId).ToArray();
			if (lines.Length < 2)
				return;

			var drawn = lines[rng.Next(lines.Length)];
			target.ScreenId = drawn.ScreenId;
			target.Key = drawn.Key;
			target.Knubot = drawn.Knubot;
			target.Antitag = drawn.Antitag;
			target.Parameters = drawn.Parameters;

			// A greeting of several lines says something particular; only a one-line greeting is drawn.
			static ConversationScreen? LineOf(ConversationNode node)
			{
				var spoken = node.Packets.SelectMany(p => p.Screens).Where(s => s.Category == NpcLineCategory).ToArray();
				return spoken.Length == 1 ? spoken[0] : null;
			}
		}

		/// <summary>The LDB category of an NPC's spoken line in a screen (a ContentKey's <c>50002:N</c>).</summary>
		private const uint NpcLineCategory = 50002;

		/// <summary>
		///     The offered options a <see cref="ConversationOptionWithdrawal" /> takes away: the player holds its quest in its
		///     state. A greeting is one captured menu, so it carries options the capturing player still had; Laranga's "I'm
		///     looking for Nadini." rides on greetings captured before the quest Nadini was done.
		/// </summary>
		/// <summary>
		///     The options the player is not offered at their quest state: those a <see cref="ConversationOptionWithdrawal" />
		///     takes away (<see cref="WithdrawnOptions" />), and those a <see cref="ConversationOptionRequirement" /> holds
		///     back until a quest they have not taken.
		/// </summary>
		internal static IReadOnlySet<uint> BlockedOptions(IEnumerable<uint> options, IEnumerable<ConversationOptionWithdrawal> withdrawals,
			IEnumerable<ConversationOptionRequirement> requirements, IReadOnlyCollection<CharacterQuest> quests)
		{
			var offered = options.ToList();
			var blocked = new HashSet<uint>(WithdrawnOptions(offered, withdrawals, quests));
			foreach (var option in requirements.GroupBy(r => r.OptionId))
			{
				if (offered.Contains(option.Key) && !option.Any(r => quests.Any(q => q.QuestId == r.QuestId && (!r.AfterFirstGoal || PastFirstGoal(q)))))
					blocked.Add(option.Key);
			}

			return blocked;
		}

		/// <summary>
		///     Whether a quest's offer can stand on a menu by itself: it starts its own chain, or has no recorded chain and no
		///     quest names it as its successor. Spirited Away (11177) has no recorded chain but follows Paranoia (11176), and
		///     night Tina's "Arias never made it to the harbor." that leads to it must not reach a player still sneaking after
		///     Arias.
		/// </summary>
		/// <param name="followUps">The quests another quest names as its successor (<c>GetFollowUpQuests</c>).</param>
		internal static bool StartsAChain(QuestDefinition def, IReadOnlySet<uint>? followUps)
		{
			return def.ChainHeadQuestId == def.QuestId || (def.ChainHeadQuestId == 0 && followUps?.Contains(def.QuestId) != true);
		}

		/// <summary>
		///     Whether a held quest's first goal is met: its progress, which the quest row carries for that goal, has reached
		///     the count, or the quest is done.
		/// </summary>
		private static bool PastFirstGoal(CharacterQuest quest)
		{
			return quest.State == QuestState.Completed || quest.GoalProgress >= Math.Max(quest.GoalRequired, 1);
		}

		internal static IEnumerable<uint> WithdrawnOptions(IReadOnlyList<uint> offered, IEnumerable<ConversationOptionWithdrawal> withdrawals,
			IEnumerable<CharacterQuest> quests)
		{
			var states = quests.GroupBy(q => q.QuestId).ToDictionary(g => g.Key, g => g.Select(q => q.State).ToHashSet());
			return withdrawals
				.Where(w => offered.Contains(w.OptionId) && states.TryGetValue(w.QuestId, out var s) && s.Contains(w.QuestState))
				.Select(w => w.OptionId)
				.Distinct();
		}

		/// <summary>
		///     The branches below a screen, a breadth-first load bounded well past any captured pitch (the deepest is four
		///     screens) so a cyclic graph cannot run away.
		/// </summary>
		private async Task<Dictionary<uint, ConversationEdge[]>> OfferGraphBelow(uint nodeId)
		{
			var edges = new Dictionary<uint, ConversationEdge[]>();
			var queue = new Queue<uint>([nodeId]);
			while (queue.Count > 0 && edges.Count < MaxOfferScreens)
			{
				var at = queue.Dequeue();
				if (edges.ContainsKey(at))
					continue;

				edges[at] = await _database.GetConversationEdges(at);
				foreach (var e in edges[at])
					queue.Enqueue(e.ToNodeId);
			}

			return edges;
		}

		/// <summary>
		///     The options on <paramref name="nodeId" /> to leave off because every quest the branches below them grant is
		///     further above the player than retail offers.
		/// </summary>
		/// <param name="levels">
		///     The <see cref="QuestDefinition.Level" /> of each granted quest <see cref="QuestOfferBand" /> judges; a quest
		///     absent here, or of level 0, never hides an offer.
		/// </param>
		/// <remarks>
		///     The cutoff is <see cref="QuestOfferBand.Above" />: retail offers a quest up to eight levels above the player.
		///     The level is the one the quest's own packets carry; the client keeps no requirement of its own. An option that
		///     also leads to a quest the player can take stays. The measurement, and the quests the band leaves alone, are
		///     on <see cref="QuestOfferBand" />.
		/// </remarks>
		internal static IReadOnlySet<uint> OffersAboveLevel(uint nodeId, IReadOnlyList<uint> offered, IReadOnlyDictionary<uint, ConversationEdge[]> edges,
			IReadOnlyDictionary<uint, uint> levels, uint playerLevel)
		{
			var above = new HashSet<uint>();
			foreach (var option in offered.Distinct())
			{
				var grants = OfferGrants(nodeId, option, offered, edges);
				if (grants is { Count: > 0 } &&
				    grants.All(q => levels.TryGetValue(q, out var level) && QuestOfferBand.Above(playerLevel, level)))
					above.Add(option);
			}

			return above;
		}

		/// <summary>
		///     The quests the branches below one option grant, or null when the option is "Goodbye" or only a detour to
		///     another option the same screen offers (<see cref="SpentOffers" /> explains the detour).
		/// </summary>
		internal static HashSet<uint>? OfferGrants(uint nodeId, uint option, IReadOnlyList<uint> offered, IReadOnlyDictionary<uint, ConversationEdge[]> edges)
		{
			if (option == 0 || !edges.TryGetValue(nodeId, out var outOfScreen))
				return null;

			var detour = false;
			var grants = new HashSet<uint>();
			var seen = new HashSet<uint>();
			var queue = new Queue<ConversationEdge>(outOfScreen.Where(e => e.OptionId == option));
			while (queue.Count > 0)
			{
				var e = queue.Dequeue();
				if (e.GrantQuestId is { } grant)
					grants.Add(grant);
				if (!seen.Add(e.ToNodeId) || !edges.TryGetValue(e.ToNodeId, out var below))
					continue;

				foreach (var next in below)
				{
					if (next.OptionId != 0 && next.OptionId != option && offered.Contains(next.OptionId))
						detour = true;
					else
						queue.Enqueue(next);
				}
			}

			return detour && grants.Count == 0 ? null : grants;
		}

		private const int MaxOfferScreens = 64;

		/// <summary>
		///     The options on <paramref name="nodeId" /> to leave off because every branch below them ends in granting a
		///     quest the player already holds.
		/// </summary>
		/// <param name="offered">The options the screen offers, by LDB id.</param>
		/// <param name="edges">The edges out of each screen below this one, keyed by the screen.</param>
		/// <param name="held">Every quest the player holds, active or completed.</param>
		/// <param name="completed">The held quests that are completed; with the two keys, an offer of only these is spent only where retail was seen dropping it.</param>
		/// <param name="contentKey">This screen's ContentKey.</param>
		/// <param name="npcKeys">The ContentKeys of every screen of the NPC.</param>
		/// <remarks>
		///     <para>
		///         Retail drops a quest offer once it is taken. Sassan's greeting offers his quest (14510), which leads
		///         through two screens to the grant of 14014, and "tell me about yourself" (14517), whose screen offers
		///         14510 again. Once the quest is done, a capture shows the same greeting without the quest and the same
		///         "tell me about" line with nothing but "Goodbye!". The captured walks never revisit him while it is
		///         active, and the grant itself never repeats (<c>QuestProgressionService.Grant</c> refuses a held
		///         quest), so an offer that can no longer give anything is dropped then too.
		///     </para>
		///     <para>
		///         An option is spent when the branches below it grant at least one quest and every quest they grant is
		///         held. A branch that comes to another option this screen also offers is not followed through it: what lies
		///         there is that option's offer, and an option with no grant of its own is a detour and is kept. That is
		///         what keeps 14517 while 14510 goes, and what lets each offer of a hub that every answer returns to (Mizra
		///         Suffi's 12213) go on its own. "Goodbye" (0) is never spent. Edge gates are not evaluated here; a gated branch counts like
		///         any other, which can only keep an option, never hide one that leads somewhere new.
		///     </para>
		///     <para>
		///         While the quest is active the offer always goes. Once it is completed, retail often offers its path again:
		///         Sancha's "Find the Missing Girl" path (10381) is on her greeting again once 13034 is completed, Skeggi's
		///         "A Clean Beach" (19605) once 14784 is, and the corpus has retail showing the accept itself for a completed
		///         quest on 21 screens (Donus, The Architect, Borcha, ...; <c>--report quest-conformance</c>). Where retail
		///         does drop a completed offer, it serves another screen with the same lines and without the option, as
		///         Sassan's two lines are each stored with the offer and without it. So given the NPC's screens, an offer
		///         of only completed quests is spent only when a screen with the same lines offers this menu less it. The
		///         grant itself never repeats.
		///     </para>
		/// </remarks>
		internal static IReadOnlySet<uint> SpentOffers(uint nodeId, IReadOnlyList<uint> offered, IReadOnlyDictionary<uint, ConversationEdge[]> edges, IReadOnlySet<uint> held,
			IReadOnlySet<uint>? completed = null, string? contentKey = null, IEnumerable<string>? npcKeys = null)
		{
			var spent = new HashSet<uint>();
			foreach (var option in offered.Distinct())
			{
				if (OfferGrants(nodeId, option, offered, edges) is not { Count: > 0 } grants || !grants.All(held.Contains))
					continue;

				if (completed == null || contentKey == null || npcKeys == null || !grants.All(completed.Contains) || DroppedOnSameLines(contentKey, option, npcKeys))
					spent.Add(option);
			}

			return spent;
		}

		/// <summary>The LDB category of an NPC's spoken line inside a ContentKey.</summary>
		private const string NpcLinePrefix = "50002:";

		/// <summary>
		///     The roots that may answer on <paramref name="mapId" />: those captured on it and those with no map, where a
		///     root that names the map replaces a map-less one under the same gate.
		/// </summary>
		/// <remarks>
		///     One NPC type can stand on several maps and greet differently on each - Tina (2805) by day on 4020 and by
		///     night on 4022, where only the night greeting offers the [NIGHT TO DAY] trip back. A root captured on the
		///     other map is never a candidate, so a quest that happens to gate the day greeting cannot serve it at night.
		///     A map-less root is one no capture placed on a map; it answers everywhere unless the same gate has a root for
		///     this map, which is then the better-evidenced copy. With no map known (no character),
		///     nothing is filtered.
		/// </remarks>
		internal static ConversationEntry[] EligibleRoots(ConversationEntry[] roots, uint? mapId)
		{
			if (mapId is not { } map)
				return roots;

			var here = Array.FindAll(roots, r => r.MapId == null || r.MapId == map);
			return Array.FindAll(here, r => r.MapId != null || !Array.Exists(here,
				o => o.MapId == map && o.ConditionQuestId == r.ConditionQuestId && o.ConditionQuestState == r.ConditionQuestState && o.RepeatGreeting == r.RepeatGreeting));
		}

		/// <summary>
		///     The roots that apply at the player's current goals: a goal-gated root (<c>ConversationEntry.ConditionGoalId</c>)
		///     only while its goal is current, and where one applies, the roots gated on the same quest state without a goal
		///     drop out.
		/// </summary>
		/// <remarks>
		///     One quest can ask one NPC two things, and the quest state alone cannot tell the visits apart: The Barmaid
		///     (10287) has Tina take Laranga's letter and then tell about Nadini. Its quest-gated root is the letter
		///     greeting, so without the goal gate a player who has handed the letter over is offered it again. A goal is
		///     current while it is unfinished and every goal of an earlier phase is finished; the primary goal's progress
		///     is on the CharacterQuest row and the others' on CharacterQuestGoal rows, as the progression engine keeps them.
		/// </remarks>
		internal static ConversationEntry[] AtCurrentGoal(ConversationEntry[] roots, IReadOnlyCollection<(CharacterQuest Quest, QuestDefinition Def)> active,
			IReadOnlyCollection<CharacterQuestGoal> goalRows)
		{
			var applying = Array.FindAll(roots, r => r.ConditionGoalId is not { } goal || IsCurrentGoal(r.ConditionQuestId, goal, active, goalRows));
			var refined = applying.Where(r => r.ConditionGoalId != null).Select(r => (r.ConditionQuestId, r.ConditionQuestState)).ToHashSet();
			return Array.FindAll(applying, r => r.ConditionGoalId != null || !refined.Contains((r.ConditionQuestId, r.ConditionQuestState)));
		}

		private static bool IsCurrentGoal(uint? questId, uint goalId, IReadOnlyCollection<(CharacterQuest Quest, QuestDefinition Def)> active,
			IReadOnlyCollection<CharacterQuestGoal> goalRows)
		{
			var (quest, def) = active.FirstOrDefault(q => q.Quest.QuestId == questId);
			var goal = def?.Goals.FirstOrDefault(g => g.GoalId == goalId);
			if (quest == null || def == null || goal == null)
				return false;

			var primary = QuestProgress.InPlayOrder(def.Goals).First();
			bool Done(QuestGoalDefinition g)
			{
				return g.GoalId == primary.GoalId
					? quest.GoalProgress >= Math.Max(quest.GoalRequired, 1)
					: (goalRows.FirstOrDefault(r => r.QuestId == quest.QuestId && r.GoalId == g.GoalId)?.Progress ?? 0) >= Math.Max(g.RequiredCount, 1);
			}

			return !Done(goal) && def.Goals.Where(g => g.Phase < goal.Phase && !g.Partial).All(Done);
		}

		/// <summary>
		///     The roots gated on a quest with a goal aimed at this NPC, in the state the player holds it in, when there are
		///     any; otherwise all of them.
		/// </summary>
		/// <remarks>
		///     The importer gates a greeting on the quest state it was captured in, which includes quests that have nothing
		///     to do with the NPC. Tina's "Can I get you something?" carrying the Nadini question is gated on Bushwhacking
		///     (10359, "Slay Flesh Eaters") because a capture caught it while that quest was active; a player who takes
		///     Bushwhacking from Laranga before delivering his letter holds it more recently than The Barmaid (10287), and
		///     the latest-quest rule then served that greeting, which has no "Are you Tina?" and so no way to hand the
		///     letter over. The Barmaid's goals are all on Tina, so its greeting is the one for this visit.
		///     <para>
		///         A finished quest counts the same way. Once The Barmaid is completed, day Tina offers "[DAY TO NIGHT]" on
		///         every visit (a level 1-10 barbarian capture, frame 63581), and that greeting must beat one gated on
		///         Alyssa's Red Hand Guard (13041) being active, which a capture caught alongside the Nadini question.
		///     </para>
		/// </remarks>
		internal static ConversationEntry[] AimedAt(ConversationEntry[] roots, IEnumerable<(CharacterQuest Quest, QuestDefinition Def)> held, uint npcTemplateId, string npcName)
		{
			var aimed = held.Where(q => Concerns(q.Def, npcTemplateId, npcName))
				.Select(q => (q.Quest.QuestId, q.Quest.State))
				.ToHashSet();
			var forThisNpc = Array.FindAll(roots, r => r.ConditionQuestId is { } gate && r.ConditionQuestState is { } state && aimed.Contains((gate, state)));
			return forThisNpc.Length > 0
				? forThisNpc
				: roots;
		}

		/// <summary>
		///     The fullest captured variant of a greeting that was chosen by default or by a quest with no business with
		///     this NPC: another such root whose options include every one of the chosen root's that the player can be
		///     offered, and add only offers of quests that start a chain or have no recorded chain. Its offers are then trimmed per player
		///     (<see cref="UnavailableOffersFor" />).
		/// </summary>
		/// <remarks>
		///     Retail builds a quest giver's menu from the quests the player can take, and each capture caught one state of
		///     it. Idogbe offers "Hurt by the blockade, friend?" (14792), "You look thoughtful, merchant." (14795), both, or
		///     neither, by level and by what is already taken (a level 10-13 capture shows both); Laranga, once The Pict
		///     Threat is taken, still offers The Unwritten Law (a level 1-10 barbarian capture, frame 47621), though the
		///     greeting stored for that state has only "Goodbye!". The variants were stored under whatever quest happened to
		///     be open, so the one a gate picks is an accident of the capture; the fullest one, trimmed, is what retail
		///     shows. Only chain-start offers may be added, because a follow-up quest's offer waits on its predecessor, which
		///     the trim does not check, and an offer the captures show waiting on another quest says so in a
		///     <see cref="ConversationOptionRequirement" />. A greeting chosen by a gate on a quest that concerns this NPC,
		///     or on a goal, is served as chosen.
		/// </remarks>
		private async Task<ConversationEntry> FullestMenu(ConversationEntry opening, ConversationEntry[] eligible, IReadOnlyCollection<CharacterQuest> quests,
			uint npcTemplateId, string npcName)
		{
			if (eligible.Length < 2 || opening.ConditionGoalId != null)
				return opening;

			var (_, graph) = await _database.GetConversationGraph(npcTemplateId);
			var edges = graph.GroupBy(e => e.FromNodeId).ToDictionary(g => g.Key, g => g.ToArray());
			var ids = eligible.Select(r => r.ConditionQuestId).OfType<uint>().Concat(graph.Select(e => e.GrantQuestId).OfType<uint>()).Distinct().ToArray();
			var defs = (await _database.GetQuestDefinitions(ids)).ToDictionary(d => d.QuestId);
			var blocked = BlockedOptions(eligible.SelectMany(r => OptionIdsOf(r.Node.ContentKey)).Distinct(),
				await _database.GetConversationOptionWithdrawals(npcTemplateId), await _database.GetConversationOptionRequirements(npcTemplateId), quests);
			var followUps = (await _database.GetFollowUpQuests(ids)).ToHashSet();

			var best = FullestMenu(opening, eligible, edges, defs, blocked, npcTemplateId, npcName, followUps);
			if (best != opening)
				_logger.LogInformation("Conversation: npc={Name} ({Template}) serves its fuller greeting 0x{Node:X8} in place of 0x{Chosen:X8}.", npcName, npcTemplateId, best.NodeId,
					opening.NodeId);

			return best;
		}

		/// <summary>
		///     The choice <see cref="FullestMenu(ConversationEntry, ConversationEntry[], IReadOnlyCollection{CharacterQuest}, uint, string)" />
		///     makes, over loaded data, so the quest marker makes the same one (<c>QuestMarkerResolver</c>).
		/// </summary>
		/// <param name="edges">The NPC's branches by the screen they leave.</param>
		/// <param name="defs">The definitions of the greetings' gate quests and of every quest the NPC grants.</param>
		/// <param name="blocked">The options the player is not offered (<see cref="BlockedOptions" />).</param>
		internal static ConversationEntry FullestMenu(ConversationEntry opening, ConversationEntry[] eligible, IReadOnlyDictionary<uint, ConversationEdge[]> edges,
			IReadOnlyDictionary<uint, QuestDefinition> defs, IReadOnlySet<uint> blocked, uint npcTemplateId, string npcName, IReadOnlySet<uint>? followUps = null)
		{
			if (eligible.Length < 2 || opening.ConditionGoalId != null)
				return opening;

			bool Incidental(ConversationEntry r)
			{
				return r.ConditionGoalId == null &&
				       (r.ConditionQuestId is not { } quest || !defs.TryGetValue(quest, out var def) || !Concerns(def, npcTemplateId, npcName));
			}

			if (!Incidental(opening))
				return opening;

			var mine = OptionIdsOf(opening.Node.ContentKey).Where(o => !blocked.Contains(o)).ToList();
			var everyEdge = new Lazy<ConversationEdge[]>(() => edges.Values.SelectMany(es => es).ToArray());
			var best = opening;
			var bestCount = mine.Count;
			foreach (var other in eligible)
			{
				if (other.NodeId == best.NodeId || !Incidental(other))
					continue;

				var all = OptionIdsOf(other.Node.ContentKey);
				var theirs = all.Where(o => !blocked.Contains(o)).ToList();
				if (theirs.Count <= bestCount || !mine.All(theirs.Contains))
					continue;

				// An option the greeting displays but no capture clicked there is answered with its branch from another of
				// the NPC's screens, as the dialogue does when it is clicked (GetSameOptionEdgesElsewhere).
				var below = edges.GetValueOrDefault(other.NodeId) ?? [];
				var added = theirs.Except(mine)
					.Select(o => Array.Exists(below, e => e.OptionId == o) ? OfferGrants(other.NodeId, o, all, edges) : OptionGrants(everyEdge.Value, o))
					.ToArray();
				if (added.Any(g => g is not { Count: > 0 }))
					continue;

				// A quest with no recorded chain (ChainHeadQuestId 0) is offered like a chain start, as AnyStateGreeting does:
				// Brutal Pirates (14013) has none and sits on Laranga's fresh menus beside chain starts.
				if (added.SelectMany(g => g!).Distinct().Any(q => !defs.TryGetValue(q, out var d) || !StartsAChain(d, followUps)))
					continue;

				best = other;
				bestCount = theirs.Count;
			}

			return best;
		}

		/// <summary>
		///     A greeting fit for a player past every state captured for this NPC: one whose options are all quest offers,
		///     each either already used up or one the player can take, choosing the one that offers the most they can take.
		///     Null when no greeting is made only of offers.
		/// </summary>
		/// <remarks>
		///     Retail's quest givers always greet. Laranga opens with one of four lines in every capture, whatever the
		///     player's progress, followed by the offers their state allows and "Goodbye!" (a level 1-10 barbarian
		///     capture holds eight different menus of his). A lore or turn-in option is never borrowed this way, since it
		///     speaks to a state the player may not be in, unless it is on the NPC's greetings in every captured state
		///     (<see cref="OnEveryState" />); an offer is safe because the trim in
		///     <see cref="UnavailableOffersFor" /> removes it once taken, and a greeting whose offers are all taken still
		///     greets with "Goodbye!". An offer <see cref="QuestOfferBand" /> does not judge counts as one the player
		///     can take; one it judges must be within its band.
		///     <para>
		///         An option is judged by where it leads anywhere in the NPC's own dialogue (<see cref="OptionGrants" />),
		///         not only from the greeting it sits on: most of Laranga's greetings carry options the captures clicked
		///         on another of his screens, and the conversation borrows those branches (<see cref="PickConversationEdge" />).
		///     </para>
		/// </remarks>
		private async Task<ConversationEntry?> AnyStateGreeting(ConversationEntry[] eligible, uint npcTemplateId, Character character)
		{
			var held = (await _database.GetCharacterQuests(character.Id)).Select(q => q.QuestId).ToHashSet();
			var (_, graph) = await _database.GetConversationGraph(npcTemplateId);
			var granted = graph.Select(e => e.GrantQuestId).OfType<uint>().Distinct().ToArray();
			var defs = (await _database.GetQuestDefinitions(granted)).ToDictionary(d => d.QuestId);
			return AnyStateGreeting(eligible, graph, held, defs, await JudgedOfferLevels(granted), character.Level,
				(await _database.GetFollowUpQuests(granted)).ToHashSet());
		}

		/// <summary>
		///     The choice <see cref="AnyStateGreeting(ConversationEntry[], uint, Character)" /> makes, over loaded data, so
		///     the quest marker makes the same one (<c>QuestMarkerResolver</c>).
		/// </summary>
		/// <param name="defs">The definition of every quest the NPC's dialogue grants.</param>
		/// <param name="judged">The level of each of those quests that <see cref="QuestOfferBand" /> judges.</param>
		internal static ConversationEntry? AnyStateGreeting(ConversationEntry[] eligible, IReadOnlyCollection<ConversationEdge> graph, IReadOnlySet<uint> held,
			IReadOnlyDictionary<uint, QuestDefinition> defs, IReadOnlyDictionary<uint, uint> judged, uint playerLevel, IReadOnlySet<uint>? followUps = null)
		{
			var everyState = OnEveryState(eligible);
			ConversationEntry? best = null;
			var bestOpen = -1;
			foreach (var root in eligible.Where(r => r.ConditionGoalId == null))
			{
				var offered = OptionIdsOf(root.Node.ContentKey);
				var open = 0;
				var fit = true;
				foreach (var option in offered.Where(o => o != 0))
				{
					if (everyState.Contains(option))
						continue;

					if (OptionGrants(graph, option) is not { Count: > 0 } grants)
					{
						fit = false;
						break;
					}

					var fresh = grants.Where(q => !held.Contains(q)).ToArray();
					if (fresh.Length == 0)
						continue;

					var freshDefs = fresh.Select(q => defs.GetValueOrDefault(q)).ToArray();
					if (freshDefs.Any(d => d == null || !StartsAChain(d, followUps)))
					{
						fit = false;
						break;
					}

					if (freshDefs.Any(d => !(judged.TryGetValue(d!.QuestId, out var level) && QuestOfferBand.Above(playerLevel, level))))
						open++;
				}

				if (!fit || open < bestOpen || (open == bestOpen && best?.ConditionQuestId == null))
					continue;

				best = root;
				bestOpen = open;
			}

			return best;
		}

		/// <summary>
		///     The options on every one of an NPC's greetings, when those greetings were captured under at least two
		///     different quest states: options retail offers whatever the player's progress.
		/// </summary>
		/// <remarks>
		///     Sancha's "Tell me of yourself." sits on all of her greetings - before Time to Pay, with The House of Lust
		///     active, with Paranoia active, with Find the Missing Girl done - in every capture of her (a level 1-10
		///     barbarian capture frame 38455, a level 10-13 one frame 75284, a level 17-18 one frame 22681). It leads to lore
		///     and grants nothing, so it is neither an offer nor a turn-in, and a greeting that carries it is still one
		///     retail serves past every captured state. One state alone cannot show that an option is independent of it.
		/// </remarks>
		internal static HashSet<uint> OnEveryState(ConversationEntry[] roots)
		{
			var greetings = roots.Where(r => r.ConditionGoalId == null).ToArray();
			if (greetings.Select(r => (r.ConditionQuestId, r.ConditionQuestState)).Distinct().Count() < 2)
				return [];

			var common = OptionIdsOf(greetings[0].Node.ContentKey).ToHashSet();
			foreach (var root in greetings.Skip(1))
				common.IntersectWith(OptionIdsOf(root.Node.ContentKey));
			common.Remove(0);
			return common;
		}

		/// <summary>
		///     The quests an option leads to anywhere in one NPC's dialogue: every grant below each branch of that option,
		///     following the screens it opens through any option but "Goodbye".
		/// </summary>
		/// <param name="offered">
		///     The menu the option sits on, when it matters: a branch is not followed through another option of that menu, whose
		///     offer it is (<see cref="SpentOffers" />).
		/// </param>
		internal static HashSet<uint> OptionGrants(IReadOnlyCollection<ConversationEdge> graph, uint option, IReadOnlyCollection<uint>? offered = null)
		{
			var byNode = graph.GroupBy(e => e.FromNodeId).ToDictionary(g => g.Key, g => g.ToArray());
			var grants = new HashSet<uint>();
			var seen = new HashSet<uint>();
			var queue = new Queue<ConversationEdge>(graph.Where(e => e.OptionId == option));
			while (queue.Count > 0)
			{
				var e = queue.Dequeue();
				if (e.GrantQuestId is { } grant)
					grants.Add(grant);
				if (!seen.Add(e.ToNodeId) || !byNode.TryGetValue(e.ToNodeId, out var below))
					continue;

				foreach (var next in below)
				{
					if (next.OptionId != 0 && (offered == null || next.OptionId == option || !offered.Contains(next.OptionId)))
						queue.Enqueue(next);
				}
			}

			return grants;
		}

		/// <summary>
		///     The options of a screen that no capture clicked there and whose branch, borrowed from another of the NPC's
		///     screens, only leads to quests the player holds or that are too far above them.
		/// </summary>
		/// <param name="here">The branches out of this screen; an option with one of its own is judged by <see cref="SpentOffers" />.</param>
		/// <param name="graph">Every branch of the NPC.</param>
		/// <param name="levels">The levels <see cref="QuestOfferBand" /> judges, or null when the player's level is not known.</param>
		/// <remarks>
		///     The same two rules hold as on the screen's own branches (<see cref="SpentOffers" />). A detour is not an offer:
		///     "Tell me about yourself." is answered with a screen that offers the quest again, and it stays when the quest
		///     goes (The Gravesinger's 14485, Serving Wench's 492, Semira's 964). And a completed quest's path goes only
		///     where retail was seen dropping it.
		/// </remarks>
		internal static IReadOnlySet<uint> BorrowedOffersGone(string contentKey, IReadOnlyList<uint> offered, IReadOnlyCollection<ConversationEdge> here,
			IReadOnlyCollection<ConversationEdge> graph, IReadOnlyCollection<string> npcKeys, IReadOnlySet<uint> held, IReadOnlySet<uint> completed,
			IReadOnlyDictionary<uint, uint>? levels, uint playerLevel)
		{
			var gone = new HashSet<uint>();
			foreach (var option in offered.Distinct())
			{
				if (option == 0 || here.Any(e => e.OptionId == option) || OptionGrants(graph, option, offered) is not { Count: > 0 } grants)
					continue;

				if (grants.All(q => held.Contains(q) || TooHigh(q)) && (!grants.All(completed.Contains) || DroppedOnSameLines(contentKey, option, npcKeys)))
					gone.Add(option);
			}

			return gone;

			bool TooHigh(uint quest) => levels != null && levels.TryGetValue(quest, out var level) && QuestOfferBand.Above(playerLevel, level);
		}

		/// <summary>
		///     Whether some captured screen of the NPC says the same lines and offers this menu less <paramref name="option" />.
		/// </summary>
		/// <remarks>
		///     Only a variant that is this menu less some options says retail drops the option; one that offers something else
		///     in its place is the line at another quest state (Sancha's 16898 carries 10373, 10382 or 10472 beside 10370 by
		///     state).
		/// </remarks>
		private static bool DroppedOnSameLines(string contentKey, uint option, IEnumerable<string> npcKeys)
		{
			var lines = LinesOf(contentKey);
			var mine = OptionIdsOf(contentKey).ToHashSet();
			return npcKeys.Where(k => LinesOf(k) == lines).Select(k => OptionIdsOf(k).ToHashSet()).Any(has => has.IsSubsetOf(mine) && !has.Contains(option));
		}

		/// <summary>The NPC lines of a ContentKey, in order.</summary>
		private static string LinesOf(string key) => string.Join(",", key.Split(',').Where(p => p.StartsWith(NpcLinePrefix, StringComparison.Ordinal)));

		/// <summary>The option ids a screen offers, in order, read off its ContentKey.</summary>
		internal static List<uint> OptionIdsOf(string contentKey)
		{
			return [.. OptionsOf(contentKey).Select(o => uint.Parse(o.AsSpan(OptionCategoryPrefix.Length)))];
		}

		/// <summary>
		///     Whether the player has finished a quest that one of these roots is gated on and that concerns this NPC,
		///     which puts them past every state captured for it.
		/// </summary>
		internal static bool PastTheGates(ConversationEntry[] roots, IEnumerable<(CharacterQuest Quest, QuestDefinition Def)> completed, uint npcTemplateId, string npcName)
		{
			var gates = roots.Where(r => r.ConditionQuestId != null).Select(r => r.ConditionQuestId!.Value).ToHashSet();
			return completed.Any(q => gates.Contains(q.Quest.QuestId) && Concerns(q.Def, npcTemplateId, npcName));
		}

		/// <summary>Whether a goal of the quest is aimed at this NPC, by its type or, where the goal names no type, by name.</summary>
		private static bool Concerns(QuestDefinition def, uint npcTemplateId, string npcName)
		{
			return def.Goals.Any(g => g.TargetTemplateId == npcTemplateId ||
			                          (g.TargetTemplateId is null or 0 && string.Equals(g.TargetName, npcName, StringComparison.OrdinalIgnoreCase)));
		}

		/// <summary>
		///     The branches <paramref name="character" /> may take: those whose player gates (archetype, race, sex) all
		///     admit it, the most specific first.
		/// </summary>
		/// <remarks>
		///     A branch gated on another kind of player leads to a screen whose answers retail offers that player only
		///     (<see cref="ConversationEdge.ConditionArchetype" />), so it is never taken; with no character, only branches
		///     without player gates are. Ordering the specific ones first is what lets them win over a general branch under
		///     the same quest gate: <see cref="PickByLatestQuest{T}" /> keeps the first of equal ranks, and the
		///     unconditional fallback is the first branch without a quest gate.
		/// </remarks>
		internal static ConversationEdge[] ForPlayer(IEnumerable<ConversationEdge> branches, Character? character)
		{
			return ForPlayer(branches, character == null ? null : ConanArchetypes.ArchetypeOf(character.Class), character?.Race, character?.Sex);
		}

		/// <inheritdoc cref="ForPlayer(IEnumerable{ConversationEdge}, Character)" />
		internal static ConversationEdge[] ForPlayer(IEnumerable<ConversationEdge> branches, ConanArchetype? archetype, Race? race, Sex? sex)
		{
			return [.. branches.Where(e => e.AdmitsPlayer(archetype, race, sex)).OrderByDescending(e => e.PlayerGateCount)];
		}

		/// <summary>
		///     The gated row to use when several gates pass at once, or null when none does.
		/// </summary>
		/// <remarks>
		///     Gates overlap by construction: the importer derives them from the quest state each screen was captured in,
		///     and a player deep in a chain holds every earlier quest of it too - Casilda's escort greeting is gated on
		///     12407 Active, and the two greetings after it sit on top of a 12407 that is still active. The beat the player
		///     is actually on is the quest they accepted most recently, and CharacterQuest is insert-ordered, so the
		///     highest row id among the passing gates is that beat. Without this rule the pick falls to whatever order the
		///     query returns, which is a database detail rather than a rule.
		/// </remarks>
		internal static T? PickByLatestQuest<T>(IReadOnlyCollection<T> variants, IReadOnlyCollection<CharacterQuest> quests) where T : class, IQuestGated
		{
			T? best = null;
			var bestRank = 0u;
			foreach (var v in variants)
			{
				if (v.ConditionQuestId is not { } questId)
					continue;

				var held = quests.FirstOrDefault(q => q.QuestId == questId && q.State == v.ConditionQuestState);
				if (held == null || (best != null && held.Id <= bestRank))
					continue;

				best = v;
				bestRank = held.Id;
			}

			return best;
		}

		/// <summary>
		///     Serves one dialogue screen: re-addresses its captured response packets to the live player and clicked NPC
		///     and sends them, then records the screen as the session's position in the graph, together with the option ids
		///     it put on the player's display - which is what the next KnubotAnswer's index is resolved against.
		/// </summary>
		/// <param name="grantQuestId">
		///     The quest the branch that got here grants, not a property of the screen: the same screen reached two ways
		///     can grant on one route and not the other, as Turach's 2832 does.
		/// </param>
		/// <param name="resumeAfterSequence">
		///     Serve only the packets after this sequence: the rest of a screen a trade window paused (<see cref="FinishTrade" />).
		/// </param>
		/// <param name="inOpenWindow">
		///     The screen continues a window that is already open, so its own window-open and camera shot are not sent.
		///     Retail re-offers a menu after a Keep as the NPC's line and the answers alone (17-18 barbarian capture, frames
		///     19283-19284); a second KnubotOpenChatWindow makes the client close the window it has, and the answer it
		///     sends next then has no conversation to land in.
		/// </param>
		private async Task ServeScreen(INetworkClient client, ConversationNode node, uint clickedNpcHandle, uint? grantQuestId = null, int? resumeAfterSequence = null,
			bool inOpenWindow = false)
		{
			var liveInstance = client.Session.Character.Id;

			// The session slots are regenerated into each screen's remoteformat XML from live values, since the stored
			// screen has them blank: the player who is actually talking, their guild (empty when guildless), and the NPC
			// guild label, which carries this realm's name rather than the capture's retail server. Character.Guild is a
			// navigation nobody loads, lazy loading being off, so the guild is fetched by id.
			var character = client.Session.Character;
			var playerName = character?.Name ?? "";
			// The grammatical gender the localized text declines the player's name against. Every captured screen
			// carries flags="m" because every capture's player was male, so the stored flag must not be carried through
			// - it would decline a female character as male in every line of dialogue naming her.
			var playerSex = character?.Sex ?? Sex.None;
			var guildName = character?.GuildId is { } guildId
				? (await _database.GetGuild(guildId))?.Name ?? ""
				: "";
			var npcGuildName = RemoteFormatSession.NotInGuildLabel(character != null
				? (await _database.GetRealm(character.RealmId))?.Name ?? ""
				: "");

			// A captured screen that offers options (AnswerList 0xF164A4A5) sometimes also carries a trailing
			// CloseChatWindow (0xC4AF39EB), because the captured session closed the window right after. Replaying that
			// close auto-shuts the dialogue the player should be picking from - Casilda's greeting opens and instantly
			// closes, with no chance to accept. When the screen has a real AnswerList the spurious close is dropped; a
			// pure terminal screen, CloseChatWindow only, is kept.
			var orderedPackets = node.Packets.OrderBy(p => p.Sequence).ToList();
			var hasAnswerList = orderedPackets.Any(p => p.SubOpcode == ConversationSubOpcode.KnubotAnswerList);

			// Remember the GameAgent instance this conversation's packets are sent from; retail varies it per
			// conversation. SendConversationClose must reuse it - a close from a different instance does not match the
			// dialogue, and the client re-fires the greeting.
			if (orderedPackets.Count > 0)
				client.Session.ConversationAgentInstance = orderedPackets[0].SenderInstance ?? DefaultSenderInstance;

			// A grant node accepts a quest. Retail announces it interleaved inside the grant screen, in this order:
			// AppendText, QuestLogList (0x504B7924, the J-panel list), QuestFullUpdate (0x63268258, the detail), then
			// AnswerList, with no QuestIIR and no QuestJournal (capture randochar-login-get-casilda-quest frames
			// 687-688). The QuestLogList is what populates the log; sending only the detail leaves it empty.
			// An answer that grants the successor of a quest the player is on finishes that quest instead, when its last
			// words were to this NPC (AdvanceTalkGoals' grantedHere): the goal's Satisfied, the quest's completion and the
			// successor's detail, which the completion grants. Retail sends them after the NPC's line and before the
			// answers, where a grant goes - Turach's "This river won't dam itself..." then goal 436 and 12371, a 1-10
			// barbarian capture, frame 22562.
			// A hand-in screen opens the trade window, and the quest its answer grants waits for the goods: retail grants
			// it only after KnubotFinishTrade hands them over (14 of 14 grants around a captured hand-in, the Red Hand
			// Sergeant's 13031 and its Jack of Ale among them), and not at all when the player presses Keep.
			var handIn = resumeAfterSequence == null && node.TradeLineId != null
				? await _questProgression.HandInItems(client, node.NpcName, node.NpcTemplateId)
				: null;
			var heldGrant = handIn is { Count: > 0 } ? grantQuestId : null;
			if (heldGrant != null)
				grantQuestId = null;

			var finishing = grantQuestId is > 0 and { } successor && character != null &&
			                (await _database.GetCharacterQuestsWithDefinitions(character.Id, QuestState.Active)).Any(q => q.Item2.NextQuestId == successor)
				? grantQuestId
				: null;
			var grantDef = finishing == null && grantQuestId is > 0 and { } granted
				? await _questProgression.Grant(client, granted, $"{node.NpcName}'s dialogue")
				: null;

			// The quest packets of this answer, at the point of the screen retail sends them.
			async Task SendGrant()
			{
				if (finishing is { } next)
				{
					await _questProgression.AdvanceTalkGoals(client, node.NpcName, node.NpcTemplateId, finishing: next);
					// Its goals not all met yet, the predecessor is still open: the answer grants as any other does.
					grantDef = await _questProgression.Grant(client, next, $"{node.NpcName}'s dialogue");
					if (grantDef == null)
						return;
				}

				await _questProgression.SolveMarkerGoalsOf(client, node.NpcTemplateId);
				await _questProgression.SendGrantPackets(client, grantDef!);
			}
			var grantSent = false;

			var offered = orderedPackets
				.Where(p => p.SubOpcode == ConversationSubOpcode.KnubotAnswerList)
				.OrderBy(p => p.Sequence)
				.LastOrDefault()?.Screens.OrderBy(s => s.Sequence).Select(s => s.ScreenId).ToList() ?? [];
			var spent = character == null || offered.Count == 0
				? (IReadOnlySet<uint>)new HashSet<uint>()
				: await UnavailableOffersFor(character, node, offered);

			// A line that starts a quest scene (QuestCutsceneCatalog: Raboz's "I will.") keeps its window open: the scene
			// sends the line's close when the client's camera takes over, 3.6 s later in retail, not with the line.
			var scene = !hasAnswerList && resumeAfterSequence == null
				? await _questProgression.DialogueSceneFor(client, node.NpcTemplateId, orderedPackets.SelectMany(p => p.Screens).Select(s => s.ScreenId))
				: null;
			Func<Task>? sceneClose = null;

			foreach (var p in orderedPackets)
			{
				// Every conversation packet is stored structured: the importer requires a recognised SubOpcode, so the
				// columns are the sole construction path and there is no raw-data fallback. A null SubOpcode is an import
				// bug, and all 596 shipped packets have one. It must throw rather than log and skip: skipping hands the
				// player a conversation with a line missing from the middle, which reads as a content bug rather than a
				// broken import.
				var subOp = p.SubOpcode
					?? throw new InvalidOperationException($"Conversation packet #{p.Sequence} (node {node.Id}) has no SubOpcode - the importer did not columnize it, so this dialogue cannot be built.");

				if (hasAnswerList && subOp == ConversationSubOpcode.KnubotCloseChatWindow)
					continue; // skip the spurious close so the option list stays interactive

				if (resumeAfterSequence is { } resumeAfter && p.Sequence <= resumeAfter)
					continue; // already on the client, before the trade window

				if (inOpenWindow && subOp is ConversationSubOpcode.KnubotOpenChatWindow or ConversationSubOpcode.SetDialogueCamera)
					continue; // the window is already open and framed

				// Deliver the quest packets immediately before the screen's AnswerList, mirroring retail's order.
				if ((grantDef != null || finishing != null) && !grantSent && subOp == ConversationSubOpcode.KnubotAnswerList)
				{
					await SendGrant();
					grantSent = true;
				}

				// The sender instance, which retail varies per conversation, is a stored column; the record body is built
				// from the typed screen columns re-addressed to the live player and clicked NPC.
				var senderInstance = p.SenderInstance ?? DefaultSenderInstance;
				if (scene != null && subOp == ConversationSubOpcode.KnubotCloseChatWindow)
				{
					var close = BuildKnubotFromColumns(p, liveInstance, clickedNpcHandle, playerName, guildName, npcGuildName, playerSex, spent);
					sceneClose = () => SendConstructedKnubot(client, senderInstance, liveInstance, close);
					continue;
				}

				if (subOp == ConversationSubOpcode.SetDialogueCamera)
					await SendDialogueCamera(client, senderInstance, liveInstance, clickedNpcHandle, CameraArgsOf(p));
				else
					await SendConstructedKnubot(client, senderInstance, liveInstance,
						BuildKnubotFromColumns(p, liveInstance, clickedNpcHandle, playerName, guildName, npcGuildName, playerSex, spent));

				// A hand-in pauses the screen at the NPC's "hand it over" line: the trade window opens, and the rest of
				// the screen waits for the client's KnubotFinishTrade. With nothing to hand over the line just plays on.
				if (handIn is { Count: > 0 } && subOp == ConversationSubOpcode.KnubotAppendText && node.TradeLineId is { } tradeLine &&
				    p.Screens.Any(s => s.Category == TradeLineCategory && s.ScreenId == tradeLine))
				{
					await SendConstructedKnubot(client, senderInstance, liveInstance,
						BuildTradeWindow(p, liveInstance, clickedNpcHandle, handIn, playerName, guildName, npcGuildName, playerSex));
					client.Session.ConversationNpcName = node.NpcName;
					client.Session.ConversationNodeId = node.Id;
					client.Session.ConversationNpcHandle = clickedNpcHandle;
					client.Session.ConversationServedAt = DateTimeOffset.UtcNow;
					client.Session.ConversationOptions = [];
					client.Session.ConversationTradeAfterSequence = p.Sequence;
					client.Session.ConversationTradeGrantQuestId = heldGrant;
					_logger.LogInformation("Conversation: {Name} opened the trade window for {Count} hand-in item(s) after line {Line} (screen 0x{Node:X8}).", node.NpcName,
						handIn.Count, tradeLine, node.Id);
					return;
				}
			}

			if ((grantDef != null || finishing != null) && !grantSent) // no AnswerList on this screen - send after the (terminal) screen
				await SendGrant();

			if (scene != null)
				await _questProgression.PlayDialogueScene(client, scene, clickedNpcHandle, sceneClose ?? (() => Task.CompletedTask));

			// A line that starts a client-side script ({gameactiononplayer StartClientSideScryScript ScriptID N}) gets the
			// action right behind its screen, as retail sends it. The client runs the script and reports what it does:
			// Turach's hand-in starts 18263, which raises ShacklesOff, and that is what takes the manacles off.
			if (node.ClientScriptId is { } scriptId)
			{
				var on = node.ClientScriptOnNpc ? clickedNpcHandle : liveInstance;
				await WorldIir.Send(client, GameActionListCodec.Build(on, ClientScryScripts.Start(scriptId, GameActionInstanceId.Next()), true));
				_logger.LogInformation("Conversation: {Name}'s line started client script {Script} on 0x{On:X8}.", node.NpcName, scriptId, on);
			}

			// Accepting the quest changed the player's quest state, so the giver's '!' must update in place - retail
			// clears it to 0x00 the instant the quest is accepted (capture frame 698) - rather than persisting until
			// the NPC re-streams. The clicked NPC is the giver and is in view.
			if (grantDef != null || finishing != null)
			{
				await _questBroadcaster.RefreshQuestGiverMarker(client, clickedNpcHandle);
				// Accepting a quest may reveal quest-gated NPCs - Scavenger Tuut, once the player holds Casilda's kill
				// quest - so re-run interest and they stream in immediately rather than only after the next move.
				await _broadcaster.RefreshQuestVisibility(client);
			}

			// A pure terminal screen - a CloseChatWindow with no AnswerList - ends the dialogue: the window is now shut
			// on the client. Recording it as the active position would leave the session inside a finished
			// conversation, so the greeting the client fires right after would re-open it. Ending here arms the
			// post-close guard in EndConversation, and that follow-up greeting is absorbed.
			var isTerminalClose = !hasAnswerList && orderedPackets.Any(p => p.SubOpcode == ConversationSubOpcode.KnubotCloseChatWindow);
			if (isTerminalClose)
			{
				client.Session.ConversationNpcHandle = clickedNpcHandle; // ensure the guard arms for this NPC
				EndConversation(client);
				_logger.LogInformation("Conversation ended (npc={Name}, screen 0x{Node:X8}) for NPC 0x{NpcTemplate:X}.", node.NpcName, node.Id, clickedNpcHandle);
				await FireScriptEvents(client, node, clickedNpcHandle);
				return;
			}

			client.Session.ConversationNpcName = node.NpcName;
			client.Session.ConversationNodeId = node.Id;
			client.Session.ConversationServedAt = DateTimeOffset.UtcNow;
			// The option buttons as the client now draws them, so the next KnubotAnswer's index resolves to the
			// option's own LDB id. Taken from the screen just sent rather than looked up again: the index is only
			// meaningful against what is actually on the display.
			client.Session.ConversationOptions = [.. offered.Where(o => !spent.Contains(o))];
			client.Session.ConversationNpcHandle = clickedNpcHandle;

			_logger.LogInformation("Conversation screen (npc={Name}, screen 0x{Node:X8}) -> {Packets} packet(s), {Options} option(s) for NPC 0x{NpcTemplate:X}.", node.NpcName, node.Id,
				node.Packets.Count, client.Session.ConversationOptions.Count, clickedNpcHandle);
		}

		/// <summary>
		///     The scripted events this creature's dialogue fires, run once the window has closed - which is where retail
		///     runs them. In the capture, Saddur's `Fight` action rides the second-to-last screen and the fight itself
		///     starts 3 s after `KnubotCloseChatWindow` (<see cref="TurnHostileDelay" />): hate list, threat, CombatMode 4,
		///     then the first swing.
		/// </summary>
		/// <remarks>
		///     Dispatched on the row's action, never on the event string. The string is retail's and names one quest's
		///     fiction - `RunToTortage` fits nobody but Casilda - so matching it here would mean a new constant and a new
		///     branch for every dialogue that wants the same behaviour. The action is what the strings have in common, so a
		///     future `RunToKhemi` or `SpawnBandits` is wired by stamping <c>NpcScriptEvent.Action</c> and nothing here
		///     changes. An unmapped event - four of the seven shipped - is logged rather than passed over silently: an
		///     unimplemented script that says nothing is indistinguishable from one that does not exist.
		/// </remarks>
		private async Task FireScriptEvents(INetworkClient client, ConversationNode node, uint npcHandle)
		{
			var events = await _database.GetNpcScriptEvents(node.NpcTemplateId);
			if (events.Length == 0)
				return;

			foreach (var script in events)
			{
				var name = script.Event;
				if (script.Action == NpcScriptAction.TurnHostile)
				{
					// The flags, plus the one record only this path can send. The simulation's own aggro pass then
					// hate-lists the player, draws combat mode and swings - the same burst it produces for any other
					// aggro, and the one retail sends here - so authoring that again from this path would be a second
					// copy of the combat opening.
					//
					// The collision-group restate is not part of that burst and has to go out here, because it is the
					// only thing that distinguishes this flip from an ordinary mob's aggro: an ordinary mob spawned in
					// the mob group already, and this one spawned as a townsperson. Without it the NPC swings at the
					// player while still drawing peaceful and refusing to be hit - see BroadcastNpcTurnedHostile for the
					// corpus measurement that dates it to exactly here, ahead of the hate list.
					//
					// Not on the close itself: retail lets the window shut and the player stand a beat before the flip
					// (TurnHostileDelay). Until then the NPC stays the friendly creature it was.
					if (_sim.World.ZoneForEntity(_sim.PlayerWorldEntity(client)!)?.TryGet(npcHandle, out var npc) == true && npc != null)
					{
						var npcName = node.NpcName;
						var eventName = name;
						Task.RunAfter(TurnHostileDelay, () => _sim.RunInZoneOf(npc, async () =>
						{
							if (npc.IsDead || npc.Hostile)
								return;

							npc.Disposition = WorldEntity.DispositionHostile;
							npc.Hostile = true;
							await _npcs.BroadcastNpcTurnedHostile(npc);
							_logger.LogInformation("Script: {Name} fired \"{Event}\" - it turns on {Player}.", npcName, eventName, client.Session.Character?.Name);
						}), _logger);
					}
					else
					{
						_logger.LogWarning("Script: {Name} fired \"{Event}\" but handle 0x{Handle:X8} is not a live entity in the player's zone - it stays friendly.", node.NpcName, name,
							npcHandle);
					}

					continue;
				}

				if (script.Action == NpcScriptAction.LeaveWorld)
				{
					// The escort is over, so the escortee heads for the gate the player opened her window with and goes
					// through it. Retail plays it out - a MoveTask to the gate, then n3ToClientQuit as the gate opens -
					// rather than blinking her away, which is why the exit point is the trigger object rather than a
					// hard-coded pair of coordinates: the object that opened this conversation is the place the escort was
					// leading to, the same reasoning `TryOpenTriggeredConversation` uses to find the escortee at all.
					if (ExitObjectFor(client) is { } exit && _sim.World.ZoneForEntity(_sim.PlayerWorldEntity(client)!)?.TryGet(npcHandle, out var leaving) == true && leaving != null)
					{
						var characterId = client.Session.Character!.Id;
						_npcs.ScheduleScriptedExit(leaving, exit, () => FollowThrough(client, characterId, exit));
						_logger.LogInformation("Script: {Name} fired \"{Event}\" - she heads for the gate and leaves.", node.NpcName, name);
					}
					else
					{
						_logger.LogWarning("Script: {Name} fired \"{Event}\" but there is no trigger object to walk to - she stays put.", node.NpcName, name);
					}

					continue;
				}

				if (script.Action == NpcScriptAction.RevealQuestTargets)
				{
					// The creatures the player's quests are waiting on enter the world. Expressed as "re-evaluate what
					// the quests ask for" rather than "spawn creature N", because the event names no creature and
					// retail's second path agrees: on a relog Scavenger Tuut arrives in the ordinary world-entry stream
					// with no scry event, gated on the quest being held. The quest says who and this says when, which is
					// also why a future spawn script needs no code here - only a gated goal and this action stamped on
					// its event.
					await _broadcaster.RefreshQuestVisibility(client);
					_logger.LogInformation("Script: {Name} fired \"{Event}\" - its quests' creatures are now in the world.", node.NpcName, name);
					continue;
				}

				if (script.Action == NpcScriptAction.BringSheep)
				{
					if (await _questProgression.IsActive(client, ConarchNightCatalog.Sheep))
						await _broadcaster.BringSheep(client);
					continue;
				}

				if (script.Action == NpcScriptAction.KnockOut)
				{
					await _questProgression.KnockOut(client);
					continue;
				}

				_logger.LogInformation("Script: {Name} fired \"{Event}\", which is harvested but carries no mapped action yet.", node.NpcName, name);
			}
		}

		/// <summary>
		///     The player goes through the object the escortee just left by, as retail sends them into the city after
		///     Casilda (NpcBroadcaster.ScheduleScriptedExit). Only a player still beside it on the same map: one who has
		///     walked off, zoned or logged out meanwhile is left where they are.
		/// </summary>
		private async Task FollowThrough(INetworkClient client, uint characterId, LiveWorldObject exit)
		{
			if (client.IsStopped || _sim.PlayerWorldEntity(client) is not { } player || player.MapId != exit.Row.MapId
			    || Vector3.Distance(player.Position, exit.Position) > WorldSimulation.PlayerInterestRange)
				return;

			if (exit.Row.DestinationMapId is not { } destMap || destMap == 0)
			{
				_logger.LogInformation("Script: {Object} has no captured destination - the player stays.", exit.Row.Id);
				return;
			}

			await _teleport.DoTeleport(characterId, destMap, exit.Row.DestinationPosition);
		}

		/// <summary>
		///     Where a leaving NPC goes: the world object that opened this conversation. Null when the player opened it
		///     themselves, which is the honest answer - a farewell with no door behind it has no gate to head for.
		/// </summary>
		private LiveWorldObject? ExitObjectFor(INetworkClient client)
		{
			if (client.Session.ConversationTriggerObjectId is not { } objectId)
				return null;

			var player = _sim.PlayerWorldEntity(client);
			if (player == null)
				return null;

			foreach (var candidate in _sim.World.ZoneForEntity(player).WorldObjects)
			{
				if (candidate.Row.Id == objectId)
					return candidate;
			}

			return null;
		}

		/// <summary>
		///     Completes any quest given by the NPC template whose objective is done (Active with GoalProgress at or above
		///     GoalRequired): marks it Completed and sends QuestIIR state 2 then 4, so the client journal moves it to the
		///     completed tab.
		/// </summary>
		/// <remarks>
		///     The kill only advances the objective; the quest is marked Completed here, on turn-in at the giver. Called
		///     after the greeting has been served, so the state change follows the text on the wire as in retail, and the
		///     greeting is picked while the quest is still Active - the player sees the turn-in line rather than the
		///     post-quest "already done" one.
		/// </remarks>
		private async Task TryTurnInQuests(INetworkClient client, uint npcTemplateId)
		{
			var character = client.Session.Character;
			if (character == null)
				return;

			var givers = await _database.GetQuestGiverMap(); // NpcTemplateId -> EVERY quest id it grants
			if (!givers.TryGetValue(npcTemplateId, out var givenQuestIds))
				return;

			// Every quest the NPC grants, not just one: collapsing the map to a single quest id would let a giver who
			// hands out two - Turach's "The Quarry" and "The Guard", Laranga's "The Blacksmith" and "The Barmaid" - turn
			// in only one, leaving the other Active forever with its objective done.
			var quests = await _database.GetCharacterQuests(character.Id);
			foreach (var givenQuestId in givenQuestIds)
			{
				var held = Array.Find(quests, q => q.QuestId == givenQuestId);
				if (held == null || !await _questProgression.TurnInDue(character.Id, held))
					continue;

				await _database.SetCharacterQuest(character.Id, held.QuestId, QuestState.Completed, held.GoalProgress, held.GoalRequired, held.GoalTargetName);
				_questBroadcaster.ForgetMarkerContext(character.Id);
				await QuestBroadcaster.SendQuestIir(client, held.QuestId, QuestCodec.StateActive);
				await QuestBroadcaster.SendQuestIir(client, held.QuestId, QuestCodec.StateCompleted);

				// A turn-in quest completes here, so this is where it pays and opens its reward window. The guard above only
				// lets a quest through while it is still Active, so the flip - and the payment - happen exactly once.
				await _rewards.GrantCompletionRewards(client, held.QuestId);
				await _rewards.OfferOnCompletion(client, held.QuestId);
				_logger.LogInformation("Quest {Quest} turned in to template {NpcTemplate} by {Char} (objective {Progress}/{Required}).", held.QuestId, npcTemplateId, character.Name,
					held.GoalProgress, held.GoalRequired);
			}
		}

		/// <summary>
		///     A quest cutscene hands the dialogue it held open back: screen <paramref name="nodeId" /> is served into the
		///     window still up, with no window-open and no camera shot of its own, as retail sends Nadini's next answers
		///     after the Visions scene (an AnswerList alone, f86276). Nothing is sent once the player has closed the window.
		/// </summary>
		public async Task ResumeInOpenWindow(INetworkClient client, uint nodeId)
		{
			if (client.Session.ConversationNpcHandle is not { } npcHandle || await _database.GetConversationNode(nodeId) is not { } node)
			{
				_logger.LogInformation("Conversation: no open window to resume screen 0x{Node:X8} in; nothing sent.", nodeId);
				return;
			}

			await ServeScreen(client, node, npcHandle, inOpenWindow: true);
		}

		/// <summary>
		///     Clears the session's conversation state - the player is no longer in a dialogue. Sends nothing, so use it
		///     when the client ended the conversation by sending KnubotCloseChatWindow and no close should be echoed back.
		/// </summary>
		/// <remarks>Leaving the state set lets a stale conversation be re-entered.</remarks>
		public static void EndConversation(INetworkClient client)
		{
			client.Session.ConversationNodeId = null;
			client.Session.ConversationOptions = [];
			client.Session.ConversationNpcName = null!;
			client.Session.ConversationNpcHandle = null;
			client.Session.ConversationAgentInstance = null;
			client.Session.ConversationTradeAfterSequence = null;
			client.Session.ConversationTradeGrantQuestId = null;

			// Whatever was held for the window to shut runs now, once. It schedules its own work rather than doing it
			// here, so ending a conversation stays synchronous and cheap.
			if (client.Session.ConversationEndAction is { } onEnd)
			{
				client.Session.ConversationEndAction = null;
				onEnd();
			}
		}

		public static Task SendConversationClose(INetworkClient client, uint? npcHandle = null)
		{
			// The close's KnubotBase header carries the NPC handle the client uses to tear down that dialogue and
			// release its dialogue camera, so it must be the live handle (retail sends e.g. 0x6A0A for Kalanthes).
			// Keeping the captured, stale handle leaves the client unable to match the live dialogue: the camera stays
			// locked until a relog, and the client re-fires TalkToNpc so the conversation re-opens.
			//
			// Which window to close: the caller's NPC, else the active dialogue's - captured before EndConversation
			// clears it - else the captured handle as a last resort.
			var target = npcHandle ?? client.Session.ConversationNpcHandle;
			// The close must ride the same GameAgent instance the conversation's screens used, captured before
			// EndConversation clears it; 0x08 is the fallback when there was no active conversation.
			var agentInstance = client.Session.ConversationAgentInstance ?? 0x08;
			EndConversation(client); // end any active conversation
			var id = client.Session.Character.Id;

			// Construct the close through KnubotCodec from the captured empty-remoteformat reply, re-addressed to the
			// live player and the live NPC; the captured string itself is reused verbatim. AsSpan(4) skips the leading
			// [u32 len]: the captured blob is the whole carrier payload and that prefix belongs to the sender, which
			// SendConstructedKnubot writes back on.
			var captured = (KnubotCloseChatWindowIIR)KnubotCodec.Parse(KnubotCloseChatWindowBody.AsSpan(4));
			var record = KnubotCodec.Build(captured with
			{
				PlayerInstance = id,
				NpcHandle = target ?? captured.NpcHandle
			});

			return SendConstructedKnubot(client, agentInstance, id, record);
		}

		/// <summary>
		///     The client closed a hand-in's trade window (<c>KnubotFinishTrade</c>). Handed over, it takes the items,
		///     satisfies their goals and completes the quest, then serves the rest of the paused screen with the quest
		///     its answer grants. Kept, it takes nothing and the NPC refuses (<see cref="RefuseTrade" />).
		/// </summary>
		/// <remarks>
		///     The hand-over is retail's order on the Blacksmith's stall items: each DispatchRemoveItem with its goal's
		///     Satisfied, then the quest's completion, then "This is a fine haul, my friend." and its Goodbye. A level 1-10
		///     barbarian capture, frames 46697 to 46723. A FinishTrade with no window open is ignored.
		/// </remarks>
		/// <param name="kept">The player pressed Keep (<see cref="KnubotFinishTradeIIR.Kept" />).</param>
		public async Task FinishTrade(INetworkClient client, bool kept)
		{
			if (client.Session.ConversationTradeAfterSequence is not { } after || client.Session.ConversationNodeId is not { } nodeId)
			{
				_logger.LogWarning("Conversation: KnubotFinishTrade with no trade window open; ignored.");
				return;
			}

			var heldGrant = client.Session.ConversationTradeGrantQuestId;
			client.Session.ConversationTradeAfterSequence = null;
			client.Session.ConversationTradeGrantQuestId = null;
			var node = await _database.GetConversationNode(nodeId);
			if (node == null)
				return;

			var npcHandle = client.Session.ConversationNpcHandle ?? 0;
			if (kept)
			{
				await RefuseTrade(client, node, npcHandle);
				return;
			}

			await _questProgression.AdvanceTalkGoals(client, node.NpcName, node.NpcTemplateId, grantedHere: await GrantedBy(node.NpcTemplateId));
			await ServeScreen(client, node, npcHandle, heldGrant, resumeAfterSequence: after);
		}

		/// <summary>
		///     The player pressed Keep in a hand-in's trade window: nothing changes hands, the quest stays open, and the NPC
		///     says it got nothing and offers its menu again.
		/// </summary>
		/// <remarks>
		///     Retail's answer, the same on all eleven captured Keeps: <c>DispatchAbortTrade</c>, the
		///     <c>TradeWasAborted</c> feedback line, then the NPC's own refusal ("You didn't give me anything.") and the menu
		///     the hand-in was picked from (17-18 barbarian capture, frames 19281-19284). The refusal is that NPC's line: the
		///     captured Keeps carry a different text id for each NPC, so no generic line stands in for it. It is served from
		///     the node the importer stored for a captured Keep, the one that opens with the same hand-in line
		///     (<see cref="RefusalNodeFor" />), from just after it. An NPC with no captured Keep gets the abort and the
		///     feedback line, and the dialogue closes, as any uncaptured branch does.
		/// </remarks>
		private async Task RefuseTrade(INetworkClient client, ConversationNode tradeNode, uint npcHandle)
		{
			await GameWire.SendTradeAbort(client);
			await GameWire.SendFeedback(client, new FeedbackLiteral(FeedbackXml.TradeWasAborted));

			var tradeLine = tradeNode.TradeLineId ?? 0;
			if (RefusalNodeFor(tradeNode.Id, tradeLine, await _database.GetConversationNodeKeys(tradeNode.NpcTemplateId)) is { } refusalId &&
			    await _database.GetConversationNode(refusalId) is { } refusal &&
			    refusal.Packets.FirstOrDefault(p => p.Screens.Any(s => s.Category == TradeLineCategory && s.ScreenId == tradeLine)) is { } prompt)
			{
				_logger.LogInformation("Conversation: {Name}'s hand-in was kept; serving the captured refusal (screen 0x{Node:X8}).", tradeNode.NpcName, refusalId);
				await ServeScreen(client, refusal, npcHandle, resumeAfterSequence: prompt.Sequence);
				return;
			}

			var (_, edges) = await _database.GetConversationGraph(tradeNode.NpcTemplateId);
			var parents = edges.Where(e => e.ToNodeId == tradeNode.Id).Select(e => e.FromNodeId).Distinct().ToArray();
			if (parents.Length == 1 && await _database.GetConversationNode(parents[0]) is { } menu)
			{
				_logger.LogInformation("Conversation: {Name}'s hand-in was kept and no refusal is captured; re-serving screen 0x{Node:X8}.", tradeNode.NpcName, menu.Id);
				await ServeScreen(client, menu, npcHandle, inOpenWindow: true);
				return;
			}

			_logger.LogInformation("Conversation: {Name}'s hand-in was kept and no refusal is captured; closing.", tradeNode.NpcName);
			await SendConversationClose(client, npcHandle);
			EndConversation(client);
		}

		/// <summary>
		///     The node holding an NPC's refusal of a kept hand-in: the one non-trade node that opens with the same hand-in
		///     line as the trade node, which is how the importer stores a captured Keep (the Red Hand Sergeant's
		///     <c>16827, 16833</c> beside its hand-over <c>16827, 16835</c>). Null when there is none, or more than one.
		/// </summary>
		internal static uint? RefusalNodeFor(uint tradeNodeId, uint tradeLineId, IEnumerable<(uint Id, string ContentKey, uint? TradeLineId)> nodes)
		{
			var opening = $"{TradeLineCategory}:{tradeLineId},";
			var matches = nodes.Where(n => n.Id != tradeNodeId && n.TradeLineId == null && n.ContentKey.StartsWith(opening, StringComparison.Ordinal)).Select(n => n.Id).ToArray();
			return matches.Length == 1 ? matches[0] : null;
		}

		/// <summary>The quests an NPC's own dialogue grants, on any of its branches.</summary>
		private async Task<IReadOnlySet<uint>> GrantedBy(uint npcTemplateId)
		{
			var (_, edges) = await _database.GetConversationGraph(npcTemplateId);
			return edges.Where(e => e.GrantQuestId != null).Select(e => e.GrantQuestId!.Value).ToHashSet();
		}

		/// <summary>The category of an NPC's spoken lines, where <see cref="ConversationNode.TradeLineId" /> lives.</summary>
		private const uint TradeLineCategory = 50002;

		/// <summary>
		///     The trade window a hand-in opens after <paramref name="line" />: the items it asks for, under a text that
		///     carries the line's own parameter block (<see cref="KnubotTradeWindows.Title" />).
		/// </summary>
		internal static byte[] BuildTradeWindow(ConversationPacket line, uint liveInstance, uint npcHandle, IReadOnlyList<KnubotTradeItem> items, string playerName,
			string guildName, string npcGuildName = "", Sex playerSex = Sex.None)
		{
			var screen = ConversationScreenColumns.ToScreens(line.Screens)[0];
			if (!string.IsNullOrEmpty(playerName))
				screen = RemoteFormatSession.WithLivePlayer(screen, playerName, guildName ?? "", npcGuildName ?? "", playerSex);

			var text = Encoding.Latin1.GetBytes(RemoteFormatScreenCodec.Build(KnubotTradeWindows.Title(screen)));
			return KnubotStartTradeCodec.Build(new KnubotStartTradeIIR(liveInstance, 0, 1, EntityClass.Character, npcHandle, 0, items, text));
		}

		/// <summary>
		///     Constructs a Knubot record from the structured columns: the screen is rebuilt from its typed
		///     ConversationScreen rows (RemoteFormatScreenCodec.Build) with the live player name and guild regenerated in.
		/// </summary>
		/// <remarks>
		///     The rows are gated byte-exact at import (ConversationScreenCodec.Parse), so this build is authoritative and
		///     there is no raw-data fallback. It is byte-identical to a raw-capture construct for the same inputs
		///     (ConversationConstructTests). The record carries no length prefix - the sender frames it.
		/// </remarks>
		/// <param name="hiddenOptions">
		///     Options to leave off an AnswerList, by their LDB id (<see cref="SpentOffers" />); null or empty sends the
		///     list as captured.
		/// </param>
		internal static byte[] BuildKnubotFromColumns(ConversationPacket p, uint liveInstance, uint npcHandle, string playerName, string guildName, string npcGuildName = "",
			Sex playerSex = Sex.None, IReadOnlySet<uint>? hiddenOptions = null)
		{
			var env = p.Env ?? 0;
			var screens = ConversationScreenColumns.ToScreens(p.Screens); // ordered RemoteFormatScreen list
			var screenIds = p.Screens.OrderBy(s => s.Sequence).Select(s => s.ScreenId).ToList();

			if (p.SubOpcode == ConversationSubOpcode.KnubotOpenChatWindow)
				return KnubotCodec.Build(new KnubotOpenChatWindowIIR(liveInstance, npcHandle, env, p.Flag ?? 0));
			if (p.SubOpcode == ConversationSubOpcode.KnubotAppendText)
				return KnubotCodec.Build(new KnubotAppendTextIIR(liveInstance, npcHandle, env, p.Field ?? 1, Screen(0), p.Flag ?? 1));

			// CloseChatWindow carries one screen behind a TextType word rather than a string list, and the stored Field
			// is that word. Every captured close holds exactly one screen.
			if (p.SubOpcode == ConversationSubOpcode.KnubotCloseChatWindow)
				return KnubotCodec.Build(new KnubotCloseChatWindowIIR(liveInstance, npcHandle, env, p.Field ?? 1, screens.Count == 0 ? [] : Screen(0)));

			return KnubotCodec.Build(new KnubotAnswerListIIR(liveInstance, npcHandle, env,
				Enumerable.Range(0, screens.Count).Where(i => hiddenOptions == null || !hiddenOptions.Contains(screenIds[i])).Select(Screen).ToList()));

			byte[] Screen(int i)
			{
				// With no live player - an empty name - keep the screen's stored content as-is: the construct-against-capture
				// gate feeds it capture-parsed rows and expects them back verbatim. Otherwise regenerate the session slots -
				// player name, their guild, the NPC guild label - from the live values.
				var screen = string.IsNullOrEmpty(playerName)
					? screens[i]
					: RemoteFormatSession.WithLivePlayer(screens[i], playerName, guildName ?? "", npcGuildName ?? "", playerSex);

				return Encoding.Latin1.GetBytes(RemoteFormatScreenCodec.Build(screen));
			}
		}

		/// <summary>
		///     Whether a conditioned variant applies: the player holds ConditionQuestId in state ConditionQuestState.
		/// </summary>
		/// <remarks>
		///     These are the two shapes retail's dialogue Lua used: <c>HasCompletedQuest(X)</c> is (X, Completed), and
		///     <c>HasQuest(X) and not HasCompletedQuest(X)</c> is (X, Active). Kept internal and static so
		///     ConversationConditionTests can pin the gate.
		/// </remarks>
		internal static bool QuestConditionMet(IQuestGated gated, IReadOnlyCollection<CharacterQuest> quests)
		{
			return gated.ConditionQuestId is { } questId && quests.Any(q => q.QuestId == questId && q.State == gated.ConditionQuestState);
		}

		/// <summary>
		///     Frames a constructed Knubot record as retail does, verified against the captures: the conversation runs
		///     sender <c>GameAgent:&lt;conversationAgentInstance&gt;</c> to receiver
		///     <c>GameInterface:&lt;playerHandle&gt;</c> on opcode 0x2000.
		/// </summary>
		/// <remarks>
		///     Retail varies the GameAgent instance per conversation (0x07 to 0x5a observed, 0x08 the most common) and the
		///     client addresses its KnubotAnswer back to whatever instance sent the screen, so the captured packet's sender
		///     instance is preserved rather than hardcoded. The carrier's [u32 len] is written here; KnubotCodec emits the
		///     record alone.
		/// </remarks>
		private static Task SendConstructedKnubot(INetworkClient client, uint senderInstance, uint liveInstance, byte[] record)
		{
			return client.SendAsync(new Rpc(Endpoints.Endpoint(RpcInterfaces.GameAgentType, senderInstance), Endpoints.Endpoint(RpcInterfaces.GameInterfaceType, liveInstance),
				GameInterfaceMethods.DispatchPassBlob, s => s.WriteArrayUInt32Length(record)));
		}

		/// <summary>
		///     Constructs the dialogue camera (DispatchSetDialogueCamera 0x2015) from the structured columns:
		///     <c>GameCharAgent:&lt;agentInstance&gt;</c> to <c>GameCharInterface:&lt;player&gt;</c>, body
		///     [0xC350][npc][0xC350][player][params]. Byte-identical to the captured packet re-addressed, gated by the
		///     construct test.
		/// </summary>
		internal static Rpc BuildDialogueCameraPacket(uint agentInstance, uint liveInstance, uint npcHandle, CameraArgs camera)
		{
			return new Rpc(Endpoints.Endpoint(RpcInterfaces.GameCharAgentType, agentInstance), Endpoints.Endpoint(RpcInterfaces.GameCharInterfaceType, liveInstance),
				SetDialogueCameraCodec.Method, SetDialogueCameraCodec.Build(npcHandle, liveInstance, camera));
		}

		private static Task SendDialogueCamera(INetworkClient client, uint agentInstance, uint liveInstance, uint npcHandle, CameraArgs camera)
		{
			return client.SendAsync(BuildDialogueCameraPacket(agentInstance, liveInstance, npcHandle, camera));
		}

		// The camera arguments as they sit on the wire, rebuilt from the packet row's typed columns.
		internal static CameraArgs CameraArgsOf(ConversationPacket row)
		{
			ArgumentNullException.ThrowIfNull(row);

			return new CameraArgs(row.ShotSize ?? 0, row.ShotType ?? 0, row.ShotEmphasis ?? 0, row.ShotFov ?? 0, row.ShotTilt ?? 0, row.Autoface == true, row.HeadPaddingY ?? 0f);
		}
	}
}
