using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.Dialogue;
using Faolan.Core.Network.Codecs.Quest;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Protobuf;
using Faolan.Importer.Captures;

namespace Faolan.Importer.Extractors
{
	// One extracted conversation SCREEN, keyed by its answer-index path within the NPC's dialogue tree. The path is
	// the sequence of option indices the player picked to reach this screen ("" = the greeting, "0" = after picking
	// option 0, "0>1" = then option 1,...). Packets are the ordered server responses to replay for that screen.
	// NpcName is resolved from the same capture's FA015807 spawn for the clicked handle (the stable identity the
	// runtime routes on; the handle is session-volatile and only used as a fallback identity when no name resolves).
	// (Mode/Field3 were the OLD key but both are session-volatile counters, not branch ids - the AnswerPath is the
	// stable branch key; memory protocol_conversation_routing.)
	// QuestContextId: the quest that was active (last QuestFullUpdate) when the player opened this conversation - the
	// player's quest state at the GREETING. Lets a single capture that talks to one NPC at MULTIPLE chain stages (e.g.
	// Casilda: offer pre-quest, then "free me" once you have the key) be split per-state, since the answer path alone
	// ("" greeting both times) can't distinguish them. 0 = no quest active at the greeting.
	// RepeatGreeting: whether this instance RE-opened a window the capture had already opened on that NPC. The gate the
	// runtime serves on is `RequiresRepeatGreeting`, assigned by ConversationVariants when the flag is what tells two
	// captures of one screen apart - retail's NPCs say a full welcome the first time and a terse line thereafter.
	// ParentContentKey/OptionId: the screen the player was looking at when they picked, and the LDB id of the option
	// they clicked - both read straight off the wire. This is what LINKS the walk to its parent in the folded
	// graph, and it has to be harvested rather than derived from the answer path: the path only says "one pick
	// shallower", and when a screen has quest-gated VARIANTS that is several different screens. Casilda's `2` sub-tree
	// is the worked example - harvested under her 5-option 12373 greeting, but ungated itself, so a path-derived parent
	// attached it to the 3-option unconditional greeting and index 2 named the wrong option ("Goodbye").
	public sealed record ConversationWalk(
		uint TypeId,
		string AnswerPath,
		uint CapturedNpcHandle,
		List<byte[]> Packets,
		string NpcName,
		uint? NpcTemplateId = null,
		uint? ConditionQuestId = null,
		QuestState? ConditionQuestState = null,
		uint GrantQuestId = 0,
		uint QuestContextId = 0,
		bool ServerInitiated = false,
		uint? TriggerWorldObjectId = null,
		IReadOnlyDictionary<uint, QuestState>? QuestStates = null,
		string ParentContentKey = "",
		uint OptionId = 0,
		bool RepeatGreeting = false,
		bool? RequiresRepeatGreeting = null,
		uint? MapId = null,
		IReadOnlyDictionary<uint, int>? QuestRecency = null,
		IReadOnlySet<uint>? GoalsDone = null,
		int PacketIndex = 0);

	// Reconstructs each NPC's dialogue as a tree of screens keyed by answer-index path, from the captured request/
	// response flow. The grammar (memory protocol_conversation_routing): a conversation instance = TalkToNpc(f3=0)
	// [greeting] then the run of server responses + the player's KnubotAnswer(idx) picks, until the next greeting (a
	// re-walk). The greeting's responses are the "" screen; the responses after the player's first pick (idx i0) are
	// the "i0" screen; after the next pick they're "i0>i1"; etc. The branches are spread across the re-walks (each
	// Mode picked different options), so merging the instances by answer-path unions the full option tree.
	// `packets` must be one capture's GameServer packets in chronological order.
	public static class ConversationExtractor
	{

		// How far back a UseObject may sit and still be taken as the trigger for a server-opened window. measured over
		// the whole corpus: both door conversations open 45 packets after their UseObject, and the nearest interaction
		// behind any of the five proximity-triggered ones is 134 - so the two populations are cleanly separated and 90
		// sits between them with margin on both sides.
		//
		// Deliberately not "the last UseObject, whenever it was": attributing the wrong trigger is worse than
		// attributing none, since none merely leaves the node waiting for the proximity model.
		private const int UseObjectTriggerWindow = 90;

		// How recently a quest must have changed state for that change to be read as the beat a server-opened
		// conversation is about. Same reasoning as the trigger window, and the same failure it prevents: without it the
		// "most recent" change can be arbitrarily stale - Saddur's beach confrontation was gated on quest 12407, whose
		// grant was 6,600 packets earlier, when it plainly belongs to 10238 ("kill Saddur"), which completes moments
		// after it. Casilda's farewell sits 30 packets after its 12407 completion, so a window of a few hundred keeps
		// the real gate and drops the stale one. A wrong gate is worse than none: it hides the conversation from every
		// player not in that state.
		private const int QuestStateGateWindow = 300;

		// The speaker's template id inside a screen's `npcname` parameter - see NpcTemplateFromText.
		private static readonly Regex NpcNameParameter =
			new Regex(@"<parameter\s+value=""[^""]*?id=&quot;(\d+)&quot;[^""]*?category=&quot;51000&quot;[^""]*""\s+name=""npcname""", RegexOptions.Compiled);

		// The Knubot conversation-display response sub-opcodes - the family KnubotCodec parses (642CD3D6 echo excluded:
		// it is a generic interact ack, not a screen).
		/// <summary>The phase of the client's own talk click (UseCharacter); its follow-up is 0x0002, the server's replies 0x0004 and up.</summary>
		private const ushort TalkClickSeq = 0x0003;

		private static readonly HashSet<uint> ResponseSubOpcodes = [.. KnubotCodec.HandledTypes.Select(t => (uint)t)];

		public static List<ConversationWalk> Extract(IReadOnlyList<CapturedPacket> packets)
		{
			var namesByHandle = BuildSpawnNameMap(packets);
			// handle -> NPC template id: the runtime gates the conversation on the clicked NPC's template so a
			// same-named NPC (25 share "Halen van Dummy") can't open another's dialogue.
			var templatesByHandle = NpcSpawnExtractor.Extract(packets).Where(e => e.Handle != 0 && e.TemplateId != 0).GroupBy(e => e.Handle).ToDictionary(g => g.Key, g => g.First().TemplateId);

			// template -> name, joined over the handle the two maps share. A server-opened conversation has no
			// clicked handle to name its NPC by, but its text carries an `npcname` parameter holding the template id -
			// so this is how those get attributed.
			var namesByTemplate = new Dictionary<uint, string>();
			foreach (var (handle, template) in templatesByHandle)
			{
				if (namesByHandle.TryGetValue(handle, out var n) && !string.IsNullOrEmpty(n))
					namesByTemplate.TryAdd(template, n);
			}

			// handle -> the stable WorldObjects.Id of the object with that handle in this capture, so a UseObject trigger
			// resolves to a row rather than to a session-volatile handle. Same identity function the world-objects import
			// uses, so the two agree by construction.
			var worldObjectIdByHandle = new Dictionary<uint, uint>();
			foreach (var w in WorldObjectExtractor.Extract(packets))
			{
				if (w.Handle == 0)
					continue;

				try
				{
					worldObjectIdByHandle[w.Handle] = WorldObjectImportOps.PopulateObject(new WorldObject
					{
						MapId = w.MapId,
						PositionX = w.X,
						PositionY = w.Y,
						PositionZ = w.Z
					}, w).ComputeId();
				}
				catch
				{
					// An object whose blob will not populate cannot be a trigger target; it is not a conversation error.
				}
			}

			var entries = new List<ConversationWalk>();

			// Per-conversation-instance state, reset at each greeting (TalkToNpc f3=0).
			var active = false;
			uint typeId = 0, npc = 0, instance = 0;
			var serverInitiated = false; // this instance was opened by the server, with no player TalkToNpc
			uint serverNpcTemplate = 0; // its NPC, read out of the text's `npcname` parameter (there is no clicked handle)
			uint? serverTrigger = null; // the world object whose use opened it, when one is close enough behind
			// The quest whose state changed most recently, and that state. A server-opened conversation is about a quest
			// beat, and this is the cheapest honest reading of which: at Casilda's two openings it is 12407 both times,
			// Active at the first and Completed at the second - which is exactly what tells her two "" screens apart.
			uint lastQuestId = 0;
			QuestState? lastQuestState = null;
			var lastQuestAt = int.MinValue;
			// The player's whole quest state as the capture has told it so far - every quest the capture has seen a
			// full-update or a state flip for, in its latest state. QuestContextId (the single last quest) is a
			// one-quest projection of this, and it is too coarse to tell some variants apart: the Hoxxling gameplay
			// capture greets Casilda twice at context 13479 and gets a different option list each time, because what
			// actually changed between them was a different quest's state (ConversationVariants.SplitConflicts).
			var questStates = new Dictionary<uint, QuestState>();
			// When each of those last changed (packet index), and the goals retail has satisfied: what the server's greeting
			// choice reads besides the states (PickByLatestQuest takes the latest-held quest, AtCurrentGoal the current goal).
			var questRecency = new Dictionary<uint, int>();
			var goalsDone = new HashSet<uint>();
			(uint? Quest, QuestState? State) serverCondition = (null, null);
			uint lastUseObjectHandle = 0;
			var lastUseObjectAt = int.MinValue; // packet index of that UseObject, for the window test
			var index = -1;
			var path = ""; // answer-index path of the CURRENT screen (the one whose responses we're collecting)
			var screen = new List<byte[]>();
			var parentContentKey = ""; // the screen the player picked FROM, by content
			uint optionId = 0; // and the LDB id of the option they clicked
			uint grant = 0; // a quest the server granted while collecting THIS screen's responses (0 = none)
			var questsSeen = new HashSet<uint>(); // every quest whose full-update appeared earlier in THIS capture
			// The last quest whose full-update appeared - the active quest at any point in the capture.
			//
			// Seeded from the capture's first quest journal, because a full-update only fires on a grant or a
			// re-display: a capture that opens mid-chain has none for the quest the player is already on. Without the
			// seed every greeting before the first grant reads as context 0, which would mean both "no chain
			// progress" and "we have not been told yet". The journal is the missing half: it is the whole J-panel, so
			// its highlighted entry names the quest the player is on regardless of when the capture started. In the
			// necromancer play2 capture the first journal arrives at
			// 84.5s naming 12373, which is what the player was on for the two Turach greetings at 29.3s and 43.6s.
			var currentQuest = InitialQuestContext(packets);
			var instanceContext = currentQuest; // currentQuest AT the active instance's greeting - the player's state when they talked
			var instanceQuests = new Dictionary<uint, QuestState>(); // questStates AT that greeting - the whole picture, not just the last quest
			var instanceRecency = new Dictionary<uint, int>();
			// Which NPCs the player has already talked to here, and whether the active instance is a re-greeting.
			//
			// Retail's greeting is not one line: an NPC says a full welcome the first time you open his window and a
			// terse one every time after ("Hello.{social greet}" -> "What now?"). Four of the six screens the quest-state
			// split could not tell apart are exactly that pair, and the corpus states it outright - in every capture that
			// opens one of these windows twice, the first opening is the welcome and every later one the terse form.
			// Keyed by the clicked handle, which is the specific NPC the player re-approached.
			var greeted = new HashSet<uint>();
			var instanceRepeat = false;
			// Whether the active instance's walk has fallen out of step with its screens. A lossy capture can carry the
			// player's picks ahead of the screens they answer (the client's answers in one burst, then the server's
			// screens in another), and every reply after that point would be collected into one screen and filed under
			// the wrong pick: Turach and Tina were harvested that way, one screen re-opening the chat window halfway and
			// another re-showing a greeting under a quest gate that outranked the clean branch. A pick arriving while the
			// collected screen offers no option is that signature: a screen always ends in its answer list, so there is
			// nothing yet to have picked from. The screens collected before it are sound and kept; the rest of the
			// instance is dropped, because which pick each later reply belongs to cannot be read off the wire.
			var desynced = false;
			// Whether the active instance's chat window is up: opened and not yet closed.
			var windowOpen = false;
			// Whether the screen being collected has its answer list yet.
			var listed = false;
			// The playfield the player is on, and the one they were on when the active instance opened. One NPC type can
			// stand on several maps and say different things on each (Tina by day and by night), so the map is part of
			// what a greeting is. Cleared, never kept, on a map change that will not parse or is an epic copy - the same
			// rule NpcSpawnExtractor follows, so a greeting is never credited to the map the player just left.
			uint currentMap = 0;
			uint instanceMap = 0;

			foreach (var p in packets)
			{
				index++;
				if (p is { IsIirCarrier: true, SubOpcode: PlayfieldFCodec.Opcode })
				{
					currentMap = p.TryParse(PlayfieldFCodec.Parse, out var change) && !change.Proxy.IsEpic ? change.MapId : 0;
					continue;
				}

				if (p is { IsDownload: false, IsIirCarrier: true, SubOpcode: BehaviorControlCenterCodec.Opcode })
				{
					if (!p.TryParse(BehaviorControlCenterCodec.Parse, out var interact))
						continue;

					// A USE-OBJECT is remembered, not acted on: it is the trigger for a window the server opens a moment
					// later, so it only means anything once an unattributed OpenChatWindow shows up behind it.
					if (interact.BehaviorId == (uint)BehaviorId.UseDynel)
					{
						// The object handle is in the behaviour tail, not in args.Target - see BehaviorTailScan.
						if (BehaviorTailScan.InteractTargetHandle(interact.Tail) is var target and not 0)
						{
							lastUseObjectHandle = target;
							lastUseObjectAt = index;
						}

						continue;
					}

					if (interact.BehaviorId != (uint)BehaviorId.UseCharacter)
						continue;

					var (parsedTypeId, _, field3, parsedNpc) = ParseArgs(interact.Args);
					if (field3 != 0)
						continue; // a non-greeting TalkToNpc (retransmit / options re-request) - not an instance boundary

					// Only the click itself (phase 0x0003) opens a conversation. A refused click's phase-0x0002 follow-up
					// carries no server id either, and taken for a greeting it reset the instance after the screen had
					// arrived: a double click on Tina (Hoxxling gameplay2, frames 9215 and 9218, the second refused with a
					// phase 0x0005 status 4) emptied her greeting, and the pick that followed had nothing to pick from.
					if (interact.Seq != TalkClickSeq)
						continue;

					// A repeat click on the NPC whose window is already up is refused by retail (phase 0x0005, status 4)
					// and opens nothing: Cuirach (Captchabarb level22-23, frame 7427) took two more clicks after his
					// greeting had arrived. Only the same NPC, so a capture that lost a close does not swallow every
					// later conversation.
					if (active && windowOpen && parsedNpc == npc)
						continue;

					// A greeting opens a new conversation instance: flush the previous one's last screen, then reset.
					Flush();
					active = true;
					instanceMap = currentMap;
					serverInitiated = false;
					serverNpcTemplate = 0;
					serverTrigger = null;
					serverCondition = (null, null);
					typeId = parsedTypeId;
					npc = parsedNpc;
					instance = interact.Actor;
					path = "";
					screen = [];
					listed = false;
					grant = 0;
					parentContentKey = "";
					optionId = 0;
					instanceContext = currentQuest; // the quest active when the player opened this conversation
					instanceQuests = [with(questStates)];
					instanceRecency = [with(questRecency)];
					instanceRepeat = !greeted.Add(npc);
					desynced = false;
					windowOpen = false;
				}
				else if (p is { IsDownload: true, IsIirCarrier: true, SubOpcode: ConversationScreenDecoder.OpenChatWindow } && !active)
				{
					// Retail also opens a conversation itself, with no player TalkToNpc in front of it - Casilda's
					// city-door farewell is the worked example. Only a greeting starting an instance would drop every
					// one of those on the floor, taking its {resolvegoal}/{gameactiononnpc} payload with it.
					//
					// An OpenChatWindow arriving while no instance is active is exactly that case: a window opened inside
					// an active instance is that instance's own, and is collected as a response below.
					Flush();
					active = true;
					instanceMap = currentMap;
					serverInitiated = true;
					serverNpcTemplate = 0; // resolved from the first text screen's `npcname` parameter
					// Gate the conversation on the quest beat it belongs to. Casilda's two server-opened screens
					// both sit at AnswerPath "" and both are about quest 12407 - the first while it is Active, the second
					// once the door has Completed it - so the state is what tells them apart, through the same
					// ConditionQuestId/State the talk tree already uses (and which ComputeId already keys on).
					serverCondition = lastQuestId != 0 && index - lastQuestAt <= QuestStateGateWindow
						? ((uint?)lastQuestId, lastQuestState)
						: (null, null); // nothing changed recently enough to be what this conversation is about
					serverTrigger = index - lastUseObjectAt <= UseObjectTriggerWindow
						? worldObjectIdByHandle.GetValueOrDefault(lastUseObjectHandle) is var w and not 0
							? w
							: null
						: null; // no interaction close enough behind it -> a proximity trigger we cannot name yet
					typeId = 0; // there is no BCC action to take one from - see ConversationNode.ServerInitiated
					npc = 0;
					path = "";
					screen = [p.Bytes];
					listed = false;
					grant = 0;
					parentContentKey = "";
					optionId = 0;
					instanceContext = currentQuest;
					instanceQuests = [with(questStates)];
					instanceRecency = [with(questRecency)];
					instanceRepeat = false; // a server-opened window is an EVENT, not a greeting the player repeated
					desynced = false;
					windowOpen = true;
				}
				// The player picked option `idx`: the current screen is complete (emit it), and the responses that
				// follow belong to the child screen reached by that option. Selected by the record's type rather
				// than by a sub-opcode - the family codec is what knows which sub-opcodes it owns, and rule 7
				// keeps an IIR opcode from being named outside Codecs/.
				else if (p is { IsDownload: false, IsIirCarrier: true } && active
					&& p.TryParse(KnubotCodec.Parse, out var record) && record is KnubotAnswerIIR pick)
				{
					var idx = pick.Index;
					// The screen being flushed is the one that offered this option, so name the branch off it - that is
					// the whole point of harvesting the link rather than deriving it from the answer path.
					//
					// Named before the flush but ASSIGNED after it: Flush() emits the walk for the screen the player
					// is leaving, and that walk carries the link that reached it, not the one being taken now.
					var columnized = ConversationGraph.Columnize(screen);
					var offered = ConversationGraph.OptionIdsOf(columnized);
					var named = idx < offered.Count;
					if (!listed)
						desynced = true;
					Flush();
					parentContentKey = named ? ConversationGraph.ContentKeyOf(columnized) : "";
					optionId = named ? offered[(int)idx] : 0;
					path = path.Length == 0
						? idx.ToString()
						: $"{path}>{idx}";
					screen = [];
					listed = false;
					grant = 0;
				}
				else if (p is { IsDownload: true, IsIirCarrier: true, SubOpcode: QuestCodec.Opcode })
				{
					// Only the two states the journal actually flips through are taken.
					if (p.TryParse(QuestCodec.Parse, out var flip) && flip.State is QuestCodec.StateActive or QuestCodec.StateCompleted)
					{
						lastQuestId = flip.QuestId;
						lastQuestState = flip.State == QuestCodec.StateActive
							? QuestState.Active
							: QuestState.Completed;
						lastQuestAt = index;
						questStates[flip.QuestId] = lastQuestState.Value;
						questRecency[flip.QuestId] = index;
					}
				}
				else if (p is { IsDownload: true, IsIirCarrier: true, SubOpcode: QuestFullUpdateCodec.Opcode })
				{
					// A quest full-update. It's a grant (vs a login restore or a re-display) only if: a conversation is
					// active, the player has navigated past the greeting (path != ""), and this is the quest's first
					// appearance in the capture (a restore re-sends a quest first seen at login). That pins the accept to
					// the dialogue node the player walked. Always remember the quest so later re-sends aren't mistaken
					// for grants.
					//
					// Only the quest ID is wanted, and the record around it is the one region a level-80 journal can
					// still fail to decode - so this reads the id off the record's own key word rather than gating the
					// grant signal on the whole record parsing (the same reason ItemHashHarvester takes SnapshotRoot
					// over the full snapshot codec).
					if (QuestFullUpdates.TryReadQuestId(p.Record, out var questId))
					{
						currentQuest = questId; // track the active quest for the per-greeting QuestContextId

						// A full-update is also how a quest BECOMES active (the grant), and the escort arrives that way -
						// 12407 is granted by a full-update with no accompanying state flip - so it must count here too or
						// the gate for anything opened during it reads as "no quest".
						lastQuestId = questId;
						lastQuestState = QuestState.Active;
						lastQuestAt = index;

						// A full-update does not un-complete a quest: retail re-sends the record on a re-display, and the
						// journal keeps showing completed entries. Only an explicit state flip may move a quest back.
						if (questStates.GetValueOrDefault(questId) != QuestState.Completed)
							questStates[questId] = QuestState.Active;
						questRecency.TryAdd(questId, index);
						if (active && path.Length != 0 && questsSeen.Add(questId))
							grant = questId;
						else
							questsSeen.Add(questId);
					}
				}
				else if (p is { IsDownload: false, IsIirCarrier: true, SubOpcode: ConversationScreenDecoder.CloseChatWindow })
				{
					// The player closed the window (Escape, walking off): retail sends no close of its own then, so this is
					// the only sign the window is down. The instance stays open for its own boundary - the next greeting.
					windowOpen = false;
				}
				// Matched on the record, not IsDownload: that flag marks a compressed frame, and goal updates also ride plain ones.
				else if (p is { IsIirCarrier: true, SubOpcode: QuestGoalCodec.Opcode } && p.Direction != "c2s")
				{
					if (p.TryParse(QuestGoalCodec.Parse, out var goal) && goal.Update is QuestGoalUpdate.Satisfied or QuestGoalUpdate.Advanced)
						goalsDone.Add(goal.GoalId);
				}
				else if (p is { IsDownload: true, IsIirCarrier: true, SubOpcode: ConversationScreenDecoder.CloseChatWindow } && active)
				{
					// The window CLOSES: the instance is over. The close packet is part of the exchange, so it joins the
					// screen before the flush.
					//
					// Something has to end an instance. If `active` were set at the first greeting and never cleared,
					// every Knubot packet for the rest of the capture would be glued onto whatever screen was last
					// open, and the server-opened conversations would be hidden: they could not start one, and their
					// screens would be appended to an unrelated NPC's last screen instead. OpenChatWindow
					// and CloseChatWindow are exactly paired on the wire (4 and 4 in the beach-to-city capture), so the
					// close is the reliable boundary.
					screen.Add(p.Bytes);
					Flush();
					active = false;
					windowOpen = false;
					screen = [];
					listed = false;
				}
				else if (p.IsDownload && active && (p.WireOpcode == CapturedPacket.Wire(GameCharInterfaceMethods.DispatchSetDialogueCamera) || (p.IsIirCarrier && ResponseSubOpcodes.Contains(p.SubOpcode))))
				{
					// The other half of the desync rule: a line or a window open arriving after the screen's answer list,
					// with no pick between them. A screen ends in its answer list, so the next reply belongs to a pick the
					// capture lost - no clean capture carries one. The screen up to its answer list is sound and kept.
					if (p.IsIirCarrier && p.SubOpcode is ConversationScreenDecoder.AppendText or ConversationScreenDecoder.OpenChatWindow && listed && !desynced)
					{
						Flush();
						desynced = true;
					}

					screen.Add(p.Bytes);
					if (p.IsIirCarrier && p.SubOpcode == ConversationScreenDecoder.OpenChatWindow)
						windowOpen = true;
					if (p.IsIirCarrier && p.SubOpcode == ConversationScreenDecoder.AnswerList)
						listed = true;
					if (serverInitiated && serverNpcTemplate == 0)
						serverNpcTemplate = NpcTemplateFromText(p);
				}
			}

			Flush();
			return entries;

			void Flush()
			{
				if (!active || screen.Count == 0 || desynced)
					return;

				// A server-opened instance is named through its template (there is no clicked handle); a player-opened
				// one through the handle it clicked. Either can fail to resolve, and the fallback keeps the entry
				// distinct and addressable rather than dropping it - a silent skip here is data loss.
				var (name, template) = serverInitiated
					? (namesByTemplate.GetValueOrDefault(serverNpcTemplate) ?? (serverNpcTemplate != 0
						? $"#tpl{serverNpcTemplate}"
						: ""), serverNpcTemplate == 0
						? (uint?)null
						: serverNpcTemplate)
					: (namesByHandle.GetValueOrDefault(npc)!, templatesByHandle.TryGetValue(npc, out var tpl)
						? tpl
						: null);


				entries.Add(new ConversationWalk(typeId, path, npc, [.. screen], name, template,
					ConditionQuestId: serverInitiated
						? serverCondition.Quest
						: null,
					ConditionQuestState: serverInitiated
						? serverCondition.State
						: null,
					GrantQuestId: grant, QuestContextId: instanceContext, ServerInitiated: serverInitiated,
					TriggerWorldObjectId: serverTrigger, QuestStates: new Dictionary<uint, QuestState>(instanceQuests),
					ParentContentKey: parentContentKey, OptionId: optionId, RepeatGreeting: instanceRepeat,
					MapId: instanceMap == 0 ? null : instanceMap, QuestRecency: new Dictionary<uint, int>(instanceRecency), GoalsDone: new HashSet<uint>(goalsDone),
					PacketIndex: index));
			}
		}

		// Every distinct NPC (by resolved spawn name) the player sent a GREETING TalkToNpc to (field3 == 0) in these
		// packets - the DENOMINATOR for conversation coverage. An NPC greeted here but absent from ConversationNodes is
		// a gap: a dump of the interaction exists, but no dialogue was decoded/imported for it (it fell to the "no
		// dialogue imported" bubble). Greetings whose handle isn't in the capture's spawn-name map resolve to null and
		// are dropped (not attributable to a named NPC).
		public static IReadOnlyCollection<string> GreetedNpcNames(IReadOnlyList<CapturedPacket> packets)
		{
			var namesByHandle = BuildSpawnNameMap(packets);

			// Only handles that spawned as an NPC count. UseCharacter (0x16) is the generic "interact with a character", so
			// aiming it at a player is a TRADE REQUEST rather than a greeting - and since the spawn name map
			// covers players too, the two-client capture had both players counted as dialogue NPCs with missing
			// dialogue, quietly deflating the coverage figure this feeds (34/37 -> 34/39) and putting player names in
			// the gap list. A player has no NPC template, which is the cheapest way to tell them apart.
			var npcHandles = NpcSpawnExtractor.Extract(packets).Where(e => e.Handle != 0 && e.TemplateId != 0).Select(e => e.Handle).ToHashSet();
			var names = new HashSet<string>();
			foreach (var p in packets)
			{
				if (p is not { IsDownload: false, IsIirCarrier: true, SubOpcode: BehaviorControlCenterCodec.Opcode })
					continue;

				if (!p.TryParse(BehaviorControlCenterCodec.Parse, out var interact) || interact.BehaviorId != (uint)BehaviorId.UseCharacter)
					continue;

				var (_, _, field3, parsedNpc) = ParseArgs(interact.Args);
				if (field3 != 0)
					continue;

				if (npcHandles.Contains(parsedNpc) && namesByHandle.GetValueOrDefault(parsedNpc) is { Length: > 0 } name)
					names.Add(name);
			}

			return names;
		}

		// The quest the player was already on when the capture STARTED, from the first QuestJournalIIR in it.
		//
		// The journal is re-sent whole on every change and its trailing block names one quest again - in every capture
		// the entry that was just accepted or advanced (QuestJournalCodec). At the first journal of a capture that is
		// the quest the player was carrying before we started watching, which is exactly the context a pre-grant
		// greeting needs. 0 when the capture holds no journal, or none that parses - the honest answer there is still
		// "we do not know", and the caller treats 0 as the unconditional fallback.
		//
		// A journal that fails to parse is skipped rather than fatal: this is a context HINT for grouping, and a
		// capture whose journal we cannot read must still contribute its dialogue.
		private static uint InitialQuestContext(IReadOnlyList<CapturedPacket> packets)
		{
			foreach (var p in packets)
			{
				if (p is not { IsDownload: true, IsIirCarrier: true, SubOpcode: QuestJournalCodec.Opcode })
					continue;

				try
				{
					var journal = QuestJournalCodec.Parse(p.Record);
					if (journal.Current.QuestId != 0)
						return journal.Current.QuestId;

					// A one-quest journal carries (0, 0, [], 0) in the trailing block, so fall back to the single entry
					// the area block does hold.
					var only = journal.Area.Entries;
					return only.Count > 0 ? only[^1].QuestId : 0;
				}
				catch (CodecParseException)
				{
					return 0;
				}
			}

			return 0;
		}

		// Merges screens from many captures/instances, deduped by (NpcTemplateId, TypeId, AnswerPath) - the stable
		// branch key. This is what UNIONS the option tree: each conversation re-walk (a different Mode) explored a
		// different option at a screen, so it contributes a different answer-path screen; merging them assembles the
		// full tree. The winner is the MOST complete capture of the screen - the one with the most response packets; a
		// truncated capture must never displace a full one.
		//
		// the identity is the NPC's template, not its display name. Merging by name would union the walks of two
		// same-named but different NPCs into one screen here, before the fold ever sees them - and a name is ambiguous
		// in the world ("Halen van Dummy" is 27 templates). A walk whose template did not resolve falls back to the
		// name and then to the captured handle: it cannot become a row either way (the fold drops it), but grouping it
		// by the best signal left is what makes the fold's report say "Kalanthes: 5 walks" rather than one line per
		// handle.
		//
		// The captured varint width of the player instance is not part of the ranking: every packet is constructed
		// from typed columns with the live instance, so it cannot affect the result.

		// The NPC a walk belongs to, for grouping: its template where one resolved, else the display name, else
		// the captured handle. Shared by Merge and ConversationVariants so the two cannot disagree about which walks
		// belong to the same NPC.
		public static string WalkIdentity(ConversationWalk walk)
		{
			ArgumentNullException.ThrowIfNull(walk);
			if (walk.NpcTemplateId is { } template)
				return template.ToString(CultureInfo.InvariantCulture);

			return string.IsNullOrEmpty(walk.NpcName)
				? $"#{walk.CapturedNpcHandle}"
				: walk.NpcName;
		}

		public static List<ConversationWalk> Merge(IEnumerable<ConversationWalk> all)
		{
			var best = new Dictionary<(string, uint, string, uint?, QuestState?, uint?, bool?, uint?, string, uint), (int score, ConversationWalk entry)>();
			var lost = new List<ConversationWalk>();
			foreach (var e in all)
			{
				var identity = WalkIdentity(e);
				// The quest-state gate is part of the key so a NPC's conditioned variants (e.g. Casilda's pre- vs
				// post-first-quest greeting) stay SEPARATE rows instead of merging into one mixed screen.
				// The trigger is part of the key for the same reason it is part of ConversationEntry's identity: an NPC can
				// have several server-opened conversations, and they all sit at AnswerPath "". Without it Casilda's two
				// collapse into one here - before the importer ever computes an id - and the shorter (her city-door
				// "{hidegoodbye}Friend?" opener) loses to the longer.
				// RequiresRepeatGreeting likewise: a first-meeting welcome and its terse repeat are one screen at one
				// answer path with the same quest state, so without it the packet-count tiebreak drops one of them.
				// And the map, for the same reason: one NPC type on two maps has a greeting per map.
				// And the screen it was picked from with the option picked: the answer path counts answer POSITIONS, so
				// two different screens' first answers share one, and keyed on the path alone the reply to one is lost
				// (Ossian's 6674 out of 10964 lost its "10972" reply to another screen's first answer).
				var key = (identity, e.TypeId, e.AnswerPath, e.ConditionQuestId, e.ConditionQuestState, e.TriggerWorldObjectId, e.RequiresRepeatGreeting, e.MapId,
					e.ParentContentKey, e.OptionId);
				var score = e.Packets.Count;
				var contested = best.TryGetValue(key, out var cur);
				if (contested)
				{
					lost.Add(score > cur.score
						? cur.entry
						: e);
				}

				if (!contested || score > cur.score)
				{
					// Preserve a grant seen in any capture of this screen even if the highest-scoring replay didn't see it.
					var grant = e.GrantQuestId != 0
						? e.GrantQuestId
						: cur.entry?.GrantQuestId ?? 0;
					best[key] = (score, e with
					{
						GrantQuestId = grant
					});
				}
				else if (e.GrantQuestId != 0 && cur.entry.GrantQuestId == 0)
				{
					best[key] = (cur.score, cur.entry with
					{
						GrantQuestId = e.GrantQuestId
					});
				}
			}

			var merged = best.Values.Select(v => v.entry).ToList();
			KeepPickedScreens(merged, lost);
			return merged;
		}

		/// <summary>
		///     Puts back a screen that lost the merge when a surviving walk was picked from it and no surviving walk shows it.
		/// </summary>
		/// <remarks>
		///     One NPC's greetings share the answer path "", and its line rotates while its menu changes with the player's
		///     quests, so the winner is often a different screen from the one a pick names
		///     (<see cref="ConversationWalk.ParentContentKey" />). Without that screen the reply has nothing to branch from.
		/// </remarks>
		private static void KeepPickedScreens(List<ConversationWalk> merged, List<ConversationWalk> lost)
		{
			if (lost.Count == 0)
				return;

			var shown = merged.Select(w => (WalkIdentity(w), ScreenKey(w))).ToHashSet();
			// The richest first, as the merge itself prefers; the content key settles a tie so the order of the captures does not.
			var candidates = lost.Select(w => (Walk: w, Key: ScreenKey(w)))
				.OrderByDescending(c => c.Walk.Packets.Count)
				.ThenBy(c => c.Key, StringComparer.Ordinal)
				.ToLookup(c => (WalkIdentity(c.Walk), c.Key), c => c.Walk);

			// The list grows as it is read: a screen put back was itself picked from another one.
			for (var i = 0; i < merged.Count; i++)
			{
				var picked = (WalkIdentity(merged[i]), merged[i].ParentContentKey);
				if (picked.ParentContentKey.Length == 0 || !candidates.Contains(picked) || !shown.Add(picked))
					continue;

				merged.Add(candidates[picked].First());
			}

			static string ScreenKey(ConversationWalk walk)
			{
				return ConversationGraph.ContentKeyOf(ConversationGraph.Columnize(walk.Packets));
			}
		}

		// Maps each FA015807 spawn's handle to its embedded name (0x0A <len> <utf8>), so a conversation's NPC handle
		// can be resolved to a stable name within the same capture.
		internal static Dictionary<uint, string> BuildSpawnNameMap(IReadOnlyList<CapturedPacket> packets)
		{
			var map = new Dictionary<uint, string>();
			foreach (var p in packets)
			{
				if (!p.IsDownload || !p.IsIirCarrier || p.SubOpcode != SimpleCharFullUpdateCodec.Opcode)
					continue;

				var body = p.Body;
				if (body.Length < SpawnPacketBuilder.HandleOffset + sizeof(uint))
					continue;

				// The name comes off the CoreCharacter message; the handle is at the codec's own header offset. A
				// lenient byte scan is not good enough here: one that accepts a single-character run with no letter
				// in it names a Crocodile "\" off a stray 0x0A ahead of the message.
				if (SpawnBodyReader.TryReadCharacterMessage(body, out var read) && read.Message.Name is { Length: > 0 } name)
					map[body.ReadU32Be(SpawnPacketBuilder.HandleOffset)] = name;
			}

			return map;
		}


		// The TalkToNpc action's args message: a CommandMessage, the client-recovered BCC payload. The generated
		// class does the walking rather than a hand-written tag/varint parser here. The call sites already guarantee
		// the span is the args protobuf (they check the actionType and that the declared length fits), so a decode
		// failure is a real surprise and is left to throw rather than silently returning zeros.
		private static (uint BccActionId, uint CommandqueueClientId, uint CommandqueueServerId, uint NpcTemplate) ParseArgs(ReadOnlySpan<byte> a)
		{
			var args = a.FromProtobuf<CommandMessage>();

			// target is a ProtoID32 { type, instance }; the NPC handle is its instance. (The old model called this
			// field a "SpellTarget" and its first word a spell_id - it is an entity class, e.g. 0xC350.)
			return (args.BccActionId, args.CommandqueueClientId, args.CommandqueueServerId, args.Target?.Instance ?? 0);
		}

		// The NPC template id a conversation screen names itself with, or 0.
		//
		// Every screen retail sends carries an `npcname` parameter holding a typed LDB reference to the speaker:
		//   <parameter value="7;&lt;localized id=&quot;9411&quot; category=&quot;51000&quot; … &gt;" name="npcname" />
		// Category 51000 is `npc_template.name`, so the `id` is the template id - 9411 being Casilda. That is the only
		// statement of WHO is talking in a server-opened conversation, which has no clicked handle to resolve.
		//
		// The value is XML-escaped inside the attribute, so the inner id is matched as `&quot;`-wrapped rather than by
		// unescaping the whole document. Returns 0 for any screen that carries no such parameter.
		private static uint NpcTemplateFromText(CapturedPacket p)
		{
			if (ConversationScreenDecoder.Decode(p.Bytes)?.Screens is not { } screens)
				return 0;

			foreach (var xml in screens)
			{
				var m = NpcNameParameter.Match(xml);
				if (m.Success && uint.TryParse(m.Groups[1].Value, out var template))
					return template;
			}

			return 0;
		}


	}
}
