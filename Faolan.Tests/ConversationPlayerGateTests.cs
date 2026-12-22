using System.Linq;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.GameServer.Dialogue;
using Faolan.GameServer.Quest;
using Faolan.Importer.Rdb;
using Xunit;

namespace Faolan.Tests
{
	// The archetype, race and sex gates on dialogue branches: read from the answers' tags, and honoured when the runtime
	// picks a branch and when the quest marker walks the dialogue.
	public class ConversationPlayerGateTests
	{
		private const uint Tortage = 4022;

		// Nadini's destiny dialogue as the shipped content holds it: "I need your help, Nadini." (2968) forks by race,
		// and the race's screen forks by archetype into that archetype's Awakening I (the Mage's 10928, the Rogue's 11317).
		private const uint Greeting = 1, Aquilonian = 2, Cimmerian = 3, MageLine = 4, RogueLine = 5, Granted = 6;
		private const uint MageAwakening = 10928, RogueAwakening = 11317;

		private static readonly ConversationEntry[] NadiniRoots = [new ConversationEntry { NodeId = Greeting }];

		private static readonly ConversationEdge[] NadiniEdges =
		[
			new ConversationEdge { FromNodeId = Greeting, OptionId = 2968, ToNodeId = Aquilonian, ConditionRace = Race.Aquilonian },
			new ConversationEdge { FromNodeId = Greeting, OptionId = 2968, ToNodeId = Cimmerian, ConditionRace = Race.Cimmerian },
			new ConversationEdge { FromNodeId = Aquilonian, OptionId = 2948, ToNodeId = MageLine, ConditionArchetype = ConanArchetype.Mage },
			new ConversationEdge { FromNodeId = Cimmerian, OptionId = 2949, ToNodeId = RogueLine, ConditionArchetype = ConanArchetype.Rogue },
			new ConversationEdge { FromNodeId = MageLine, OptionId = 3090, ToNodeId = Granted, GrantQuestId = MageAwakening },
			new ConversationEdge { FromNodeId = RogueLine, OptionId = 3088, ToNodeId = Granted, GrantQuestId = RogueAwakening }
		];

		[Theory]
		[InlineData("[ROGUE]Shadows close about me, and I hold a man's death in my hands.", ConanArchetype.Rogue)]
		[InlineData("[MAGE]Glyphs on old parchment, and my hand wreathed in dark fire.", ConanArchetype.Mage)]
		[InlineData("{camera size=3 emphasis=1}[PRIEST]A prayer on my lips.", ConanArchetype.Priest)]
		public void AnArchetypeTag_GatesOnTheArchetype(string text, ConanArchetype archetype)
		{
			var gate = RdbDialoguePlayerGateImporter.TagOf(text);

			Assert.NotNull(gate);
			Assert.Equal(archetype, gate.Archetype);
			Assert.Empty(gate.Races);
			Assert.Null(gate.Sex);
		}

		[Fact]
		public void ARaceTag_GatesOnTheRace_AndACombinedOneOnEach()
		{
			Assert.Equal([Race.Cimmerian], RdbDialoguePlayerGateImporter.TagOf("[CIMMERIAN]No, sage. My life is a ghost to me.")!.Races);
			Assert.Equal([Race.Aquilonian, Race.Stygian], RdbDialoguePlayerGateImporter.TagOf("[STYGIAN/AQUILONIAN]I know the city.")!.Races);
			Assert.Equal(Sex.Female, RdbDialoguePlayerGateImporter.TagOf("[FEMALE]I'll wait until the sun has set.")!.Sex);
		}

		// The designers tag answers by quest, level band and object held too; those name no player and gate nothing here.
		[Theory]
		[InlineData("[ROGUE DESTINY QUEST I]Nadini sent me to talk to you.")]
		[InlineData("[NIGHT TO DAY]I wish to adventure with my companions.")]
		[InlineData("[HAS SHACKLES]I seek to enter the city.")]
		[InlineData("I need your help, Nadini. A man called Kalanthes sent me to you.")]
		public void AnyOtherTag_GatesNothing(string text)
		{
			Assert.Null(RdbDialoguePlayerGateImporter.TagOf(text));
		}

		[Fact]
		public void AScreenIsGated_WhenEveryTaggedAnswerAgrees()
		{
			var rogue = RdbDialoguePlayerGateImporter.TagOf("[ROGUE]a");
			var mage = RdbDialoguePlayerGateImporter.TagOf("[MAGE]b");

			Assert.Equal(ConanArchetype.Rogue, RdbDialoguePlayerGateImporter.GateOf([rogue, RdbDialoguePlayerGateImporter.TagOf("[ROGUE]c")])!.Archetype);
			Assert.Null(RdbDialoguePlayerGateImporter.GateOf([rogue, mage]));
			Assert.Null(RdbDialoguePlayerGateImporter.GateOf([null, null]));
			Assert.Null(RdbDialoguePlayerGateImporter.GateOf([]));
		}

		// Turach's "That's piss-poor Stygian work" offers "[STYGIAN]You mock Stygian iron?" beside two common answers,
		// to a Stygian only: the untagged answers do not keep the screen open to everyone.
		[Fact]
		public void OneTaggedAnswer_AmongCommonOnes_GatesTheScreen()
		{
			var stygian = RdbDialoguePlayerGateImporter.TagOf("[STYGIAN]You mock Stygian iron? The metalcraft of my homeland?");

			Assert.Equal([Race.Stygian], RdbDialoguePlayerGateImporter.GateOf([null, null, stygian])!.Races);
		}

		[Fact]
		public void ABranchGatedOnAnotherPlayer_IsNeverTaken()
		{
			var cimmerianRogue = ConversationService.ForPlayer(NadiniEdges.Where(e => e.FromNodeId == Greeting), ConanArchetype.Rogue, Race.Cimmerian, Sex.Male);
			var stygian = ConversationService.ForPlayer(NadiniEdges.Where(e => e.FromNodeId == Greeting), ConanArchetype.Mage, Race.Stygian, Sex.Female);

			Assert.Equal([Cimmerian], cimmerianRogue.Select(e => e.ToNodeId));
			Assert.Empty(stygian);
		}

		// An ungated branch stays open to everyone, behind the branch for the player's own kind.
		[Fact]
		public void TheGatedBranch_ComesBeforeTheUngatedOne()
		{
			ConversationEdge[] branches =
			[
				new ConversationEdge { FromNodeId = Greeting, OptionId = 7, ToNodeId = Aquilonian },
				new ConversationEdge { FromNodeId = Greeting, OptionId = 7, ToNodeId = Cimmerian, ConditionSex = Sex.Female }
			];

			Assert.Equal([Cimmerian, Aquilonian], ConversationService.ForPlayer(branches, null, Race.Cimmerian, Sex.Female).Select(e => e.ToNodeId));
			Assert.Equal([Aquilonian], ConversationService.ForPlayer(branches, null, Race.Cimmerian, Sex.Male).Select(e => e.ToNodeId));
			Assert.Equal([Aquilonian], ConversationService.ForPlayer(branches, (Character?)null).Select(e => e.ToNodeId));
		}

		// A Cimmerian Barbarian (a Rogue) reaches the Rogue Awakening I and not the Mage one, so Nadini's marker does not
		// offer the Mage quest.
		[Fact]
		public void TheMarkerWalk_ReachesOnlyThePlayersOwnAwakening()
		{
			var barbarian = new Character { Class = ConanClass.Barbarian, Race = Race.Cimmerian, Sex = Sex.Male };
			var necromancer = new Character { Class = ConanClass.Necromancer, Race = Race.Aquilonian, Sex = Sex.Female };

			Assert.Equal([MageAwakening], QuestMarkerResolver.DialogueGatedGrants(NadiniRoots, NadiniEdges, [], Tortage, barbarian).ToArray());
			Assert.Equal([RogueAwakening], QuestMarkerResolver.DialogueGatedGrants(NadiniRoots, NadiniEdges, [], Tortage, necromancer).ToArray());
		}

		[Fact]
		public void AnUngatedBranch_KeepsItsId()
		{
			var edge = new ConversationEdge { FromNodeId = Greeting, OptionId = 2968, ToNodeId = Aquilonian };
			var gated = new ConversationEdge { FromNodeId = Greeting, OptionId = 2968, ToNodeId = Aquilonian, ConditionRace = Race.Aquilonian };

			Assert.Equal(ConversationEdge.ComputeId(Greeting, 2968, null, null), edge.ComputeId());
			Assert.NotEqual(edge.ComputeId(), gated.ComputeId());
		}
	}
}
