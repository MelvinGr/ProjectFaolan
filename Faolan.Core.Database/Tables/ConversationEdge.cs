using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Faolan.Core.Database.Attributes;
using Faolan.Core.Enums;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Core.Database.Tables
{
	// One branch of an NPC's dialogue graph: clicking option `OptionId` on screen `From` serves screen `To`.
	//
	// The option is named by its own LDB string id - the same id the option button's remoteformat carries, `0` being
	// the universal "Goodbye" - not by the index it happened to occupy. An index is only meaningful relative to the
	// screen that was just sent, and the same screen offers different option lists in different quest states (Casilda's
	// greeting has six), so index `0` means six different things. The string id means one thing everywhere.
	//
	// Because the branch is stated rather than implied by an unrolled path, a menu that loops back is just an edge to a
	// screen already in the graph. Three genuine cycles exist in the shipped data - Bhaltair of Lacheish (7 screens),
	// Guard Captain Marcus (4) and Hadrathus (2) - and each is one set of rows however many laps the player walks.
	[Index(nameof(FromNodeId))]
	public class ConversationEdge : IDerivedKey, IQuestGated
	{
		[Key]
		[DatabaseGenerated(DatabaseGeneratedOption.None)]
		public uint Id { get; set; }

		public uint FromNodeId { get; set; }

		[ForeignKey(nameof(FromNodeId))]
		public virtual ConversationNode From { get; set; } = null!;

		// The clicked option's LDB string id (category 50001; 0 = "Goodbye", which 417 screens share).
		public uint OptionId { get; set; }

		public uint ToNodeId { get; set; }

		[ForeignKey(nameof(ToNodeId))]
		public virtual ConversationNode To { get; set; } = null!;

		// The quest-state gate on this branch - which is where it belongs, rather than on the screen. Two harvested
		// walks reached Turach's `2832` by the same option with identical screen content, one granting quest 12371 and
		// one granting nothing; the difference is how you got there, not what the screen says.
		//
		// Null = unconditional (the fallback). When set, the branch applies only while the player holds
		// ConditionQuestId in state ConditionQuestState. Several gates can pass at once - a player deep in a chain
		// still holds every earlier quest of it - so the runtime takes the branch gated on the quest accepted most
		// recently, and the unconditional one only when none passes (ConversationService.PickByLatestQuest).
		public uint? ConditionQuestId { get; set; }

		[ConstrainToEnumValues]
		public QuestState? ConditionQuestState { get; set; }

		// The player gates on this branch: the archetype, race and sex it is for (null = any). Retail offers some answers
		// to one kind of player only and hides them from the rest, and the designers tagged each such answer at the head
		// of its text - "[CIMMERIAN]No, sage. My life is a ghost to me.", "[ROGUE]Shadows close about me...",
		// "[FEMALE]I'll wait until the sun has set." So the same option out of the same screen leads to a different screen
		// per player: Nadini's destiny dialogue forks first by race and then by archetype, and her Awakening I quest is
		// the archetype's own. `rdb-dialogue-player-gates` reads the tags and gates the branches into a screen whose
		// answers all carry one; a branch gated on another player is never taken (ConversationService.ForPlayer).
		[ConstrainToEnumValues]
		public ConanArchetype? ConditionArchetype { get; set; }

		[ConstrainToEnumValues]
		public Race? ConditionRace { get; set; }

		[ConstrainToEnumValues]
		public Sex? ConditionSex { get; set; }

		// The RDB quest id this branch grants when taken (null = none). Harvested from the captures: a QuestFullUpdate
		// for a quest arrived while the destination screen's responses were being collected (i.e. the player walked the
		// accept branch). When the runtime takes the branch it persists the quest (active) for the player and sends its
		// journal content - this is how "talk to NPC -> accept quest -> it appears in the J-panel" works, generically.
		public uint? GrantQuestId { get; set; }

		[ForeignKey(nameof(GrantQuestId))]
		public virtual QuestDefinition? GrantQuest { get; set; }

		// The branch's identity: which screen it leaves, which option takes it, and under which gates. The destination is
		// deliberately not part of it - two edges agreeing on all of these and disagreeing on the target are a
		// contradiction the import must fail on, not two rows to keep. The player gates join the identity only when one is
		// set, so a branch without them keeps the id it has always had.
		public static uint ComputeId(uint fromNodeId, uint optionId, uint? conditionQuestId, QuestState? conditionQuestState, ConanArchetype? conditionArchetype = null,
			Race? conditionRace = null, Sex? conditionSex = null)
		{
			return conditionArchetype == null && conditionRace == null && conditionSex == null
				? DerivedKey.From(fromNodeId, optionId, conditionQuestId, conditionQuestState)
				: DerivedKey.From(fromNodeId, optionId, conditionQuestId, conditionQuestState, conditionArchetype, conditionRace, conditionSex);
		}

		public uint ComputeId()
		{
			return ComputeId(FromNodeId, OptionId, ConditionQuestId, ConditionQuestState, ConditionArchetype, ConditionRace, ConditionSex);
		}

		// How many player gates this branch sets: a branch for the player's own race and archetype beats one for any.
		[NotMapped]
		public int PlayerGateCount => (ConditionArchetype == null ? 0 : 1) + (ConditionRace == null ? 0 : 1) + (ConditionSex == null ? 0 : 1);

		// Whether a player of this archetype, race and sex may take the branch.
		public bool AdmitsPlayer(ConanArchetype? archetype, Race? race, Sex? sex)
		{
			return (ConditionArchetype == null || ConditionArchetype == archetype) && (ConditionRace == null || ConditionRace == race) && (ConditionSex == null || ConditionSex == sex);
		}

		public override string ToString()
		{
			return $"{Id} [{nameof(ConversationEdge)}] {FromNodeId} -{OptionId}-> {ToNodeId}";
		}
	}
}
