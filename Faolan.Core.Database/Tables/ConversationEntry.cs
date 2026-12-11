using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Faolan.Core.Database.Attributes;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Core.Database.Tables
{
	// A root of an NPC's dialogue graph: what opens the conversation, and on which screen it opens.
	//
	// The three ways retail opens a window are one enum on this row rather than a spread of flags across the node, so
	// every runtime lookup filters on the same column.
	[Index(nameof(NpcTemplateId))]
	public class ConversationEntry : IDerivedKey, IQuestGated
	{
		[Key]
		[DatabaseGenerated(DatabaseGeneratedOption.None)]
		public uint Id { get; set; }

		// Whose root this is: the NPC's template id, and part of the entry's identity. Same reasoning as
		// ConversationNode's - a display name is ambiguous in the world and cannot key a root.
		public uint NpcTemplateId { get; set; }

		[ForeignKey(nameof(NpcTemplateId))]
		public virtual NpcTemplate NpcTemplate { get; set; } = null!;

		// The NPC's display name - a label for logs and reports, never routed on.
		[MaxLength(128)]
		public string NpcName { get; set; } = null!;

		[ConstrainToEnumValues]
		public ConversationTrigger Trigger { get; set; }

		// For a UseWorldObject trigger: the world object whose use opened this conversation. Null otherwise.
		//
		// Casilda's city-door farewell is the worked example: BehaviorId.UseDynel (0x12) on WorldObjects.Id 1044692756
		// (map 4010, `object_closed`, DestinationMapId 4020 - the zone line into Tortage), reproduced in both
		// beach-to-city captures. SetNull rather than Cascade: losing the object should degrade the conversation to
		// "trigger unknown", not delete the dialogue.
		public uint? TriggerWorldObjectId { get; set; }

		[ForeignKey(nameof(TriggerWorldObjectId))]
		public virtual WorldObject? TriggerWorldObject { get; set; }

		// The quest-state gate on this root - which of an NPC's greetings a player gets. Same rule as
		// ConversationEdge's: Null is the unconditional fallback, gates can overlap, and the runtime takes the one
		// whose quest was accepted most recently.
		public uint? ConditionQuestId { get; set; }

		[ConstrainToEnumValues]
		public QuestState? ConditionQuestState { get; set; }

		// The goal of the gating quest this greeting belongs to: the root applies only while that goal is the quest's
		// current one (unfinished, every goal of an earlier phase finished), and where it applies it replaces the roots
		// gated on the same quest state without a goal (ConversationService.AtCurrentGoal). Null on every harvested
		// root, because a capture's quest state says which quests were held, not which goal of one was current. It is
		// hand-authored where one quest asks the same NPC two things: The Barmaid (10287) has Tina take Laranga's
		// letter (goal 400, "Are you Tina?") and then tell about Nadini (goal 7363, "I'm looking for a sage called
		// Nadini."), and both screens open on her "Always ready!" while the quest is active. Joins the derived Id only
		// when set, so a harvested root keeps its key and a re-harvest cannot collide with the authored one.
		public uint? ConditionGoalId { get; set; }

		[ForeignKey(nameof(ConditionGoalId))]
		public virtual QuestGoalDefinition? ConditionGoal { get; set; }

		// The greeting-count gate: retail's NPCs open with a full welcome the first time a player opens their
		// window and a terse line every time after - Elethia's "Hello.{social greet}" becomes "What now?", Sancha's
		// "Anything for a paying customer." becomes "Hmm? Yes?". Null is the unconditional root (nearly all of them:
		// the split is conflict-driven, so only an NPC the corpus caught saying two different things gets one), false
		// serves only on a first meeting, true only on a repeat.
		//
		// Not settled, and the competing reading is that retail simply picks a greeting at random. What the corpus
		// says, over all 21 sequences where one capture opens an NPC's window more than once:
		//   - a line never recurs once a different one has appeared (0 of ~12 opportunities). Random predicts A>B>A.
		//   - 8 NPCs greeted 2-4 times give the same line every time (Turach four times), so re-greeting does not by
		//     itself reroll anything.
		//   - of the four NPCs this gate covers, only two are informative: Sancha and Elethia, both A>B>B. Dathos and
		//     Ulfheoinn were opened twice, and with two openings and two lines the first always differs, so they say
		//     nothing. Two informative cases is 9:1 for a counter over a uniform draw - suggestive, not decisive.
		// The text is what tips it: `{social greet}` is on the first line and absent from the second, and "What now?" /
		// "Hmm? Yes?" are not first-contact lines. This model also reproduces every captured sequence exactly, which a
		// random pick does not. Nothing in a capture can separate the two outright, so treat it as the best-supported
		// reading rather than a decoded fact.
		//
		// Whether retail's own flag is per session or per character for life is likewise undecidable here - no capture
		// has one character meet one of these four NPCs across two dumps - so the runtime holds it per session, which
		// is the reading a single capture supports.
		public bool? RepeatGreeting { get; set; }

		// The map the greeting was captured on, or null when no capture said. Retail spawns one NPC type on more than
		// one map - Tina (2805) tends the Thirsty Dog on day Tortage (4020) and on night Tortage (4022) - and says
		// different things on each: only the night greeting, "Welcome to the Thirsty Dog!", offers the [NIGHT TO DAY]
		// option that takes the player back to the day map. Without the map both greetings answer the
		// same click, and the conflict split invents a quest gate to tell them apart (a daytime quest that happened to
		// be active on one capture), which then serves the day greeting at night.
		//
		// The runtime serves a root on its own map only, and a root that names the map replaces a map-less root with
		// the same gate (ConversationService.EligibleRoots). Null means every map: a root whose walk saw no playfield
		// marker, which the conversations module places afterwards (ConversationImportOps.PlaceMaplessRoots) where the
		// NPC's other roots or the gating quest's line name the map, and leaves null where nothing does. The map joins
		// the derived Id only when it is known, so a map-less root keeps its key.
		public uint? MapId { get; set; }

		public uint NodeId { get; set; }

		[ForeignKey(nameof(NodeId))]
		public virtual ConversationNode Node { get; set; } = null!;

		public static uint ComputeId(uint npcTemplateId, ConversationTrigger trigger, uint? triggerWorldObjectId, uint? conditionQuestId, QuestState? conditionQuestState,
			bool? repeatGreeting, uint? mapId, uint? conditionGoalId)
		{
			return conditionGoalId is { } goal
				? DerivedKey.From(ComputeId(npcTemplateId, trigger, triggerWorldObjectId, conditionQuestId, conditionQuestState, repeatGreeting, mapId), goal)
				: ComputeId(npcTemplateId, trigger, triggerWorldObjectId, conditionQuestId, conditionQuestState, repeatGreeting, mapId);
		}

		public static uint ComputeId(uint npcTemplateId, ConversationTrigger trigger, uint? triggerWorldObjectId, uint? conditionQuestId, QuestState? conditionQuestState,
			bool? repeatGreeting, uint? mapId = null)
		{
			// The map joins the identity only when it is known, so a root with no map keeps the id it always had and the
			// day and night roots of one NPC under one gate are two rows rather than a collision.
			if (mapId is { } map)
				return DerivedKey.From(ComputeId(npcTemplateId, trigger, triggerWorldObjectId, conditionQuestId, conditionQuestState, repeatGreeting), map);

			return DerivedKey.From(npcTemplateId, (uint)trigger, triggerWorldObjectId, conditionQuestId, conditionQuestState, repeatGreeting switch
			{
				null => null,
				false => (uint?)0,
				true => 1
			});
		}

		public uint ComputeId()
		{
			return ComputeId(NpcTemplateId, Trigger, TriggerWorldObjectId, ConditionQuestId, ConditionQuestState, RepeatGreeting, MapId, ConditionGoalId);
		}

		public override string ToString()
		{
			return $"{Id} [{nameof(ConversationEntry)}] {NpcName} ({NpcTemplateId}) {Trigger} -> {NodeId}";
		}
	}

	// How retail opens the conversation. Two of the three are server-initiated - there is no player TalkToNpc in
	// front of them, which is also why they carry no BCC action id.
	public enum ConversationTrigger
	{
		// The player clicked the NPC (a BehaviorId.UseCharacter TalkToNpc). Every captured talk root carries BCC action
		// 42008, so the action id is the trigger and needs no column of its own.
		Talk = 0,

		// The player used a world object and the server then opened the window - Casilda's city-door farewell.
		UseWorldObject = 1,

		// The player walked up to the NPC. Saddur's beach confrontation ("{hidegoodbye}Who stands before Saddur?") is
		// the worked example. This is proximity to the NPC, not entry into a bounded area; only volume-entry lives in
		// RDB 1000053 and the two are different mechanisms.
		Approach = 2
	}
}
