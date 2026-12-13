using System.Linq;
using Faolan.Core.Database.Tables;
using Faolan.GameServer.Quest;
using Xunit;

namespace Faolan.Tests
{
	// Which of an NPC's grants its dialogue can reach for a player, walked the way the runtime picks roots and branches.
	public class QuestMarkerDialogueGateTests
	{
		private const uint Tortage = 4020;

		// Idogbe, as harvested: his greeting's option 19684 goes to "Evil Deeds of Evil Men" (14792) while the player
		// holds "Traces of the Past" (10607) active, and to "Gutting the Beasts" (14795) otherwise. Retail lights him
		// silver while 14795 is carried without 10607, so 14792 is outstanding but out of reach.
		private const uint Greeting = 1, EvilDeedsPitch = 2, GuttingPitch = 3, Granted = 4;
		private const uint TracesOfThePast = 10607, EvilDeeds = 14792, Gutting = 14795;

		private static readonly ConversationEntry[] IdogbeRoots = [new ConversationEntry { NodeId = Greeting }];

		private static readonly ConversationEdge[] IdogbeEdges =
		[
			new ConversationEdge { FromNodeId = Greeting, OptionId = 19684, ToNodeId = EvilDeedsPitch, ConditionQuestId = TracesOfThePast, ConditionQuestState = QuestState.Active },
			new ConversationEdge { FromNodeId = Greeting, OptionId = 19684, ToNodeId = GuttingPitch },
			new ConversationEdge { FromNodeId = EvilDeedsPitch, OptionId = 19666, ToNodeId = Granted, GrantQuestId = EvilDeeds },
			new ConversationEdge { FromNodeId = GuttingPitch, OptionId = 19676, ToNodeId = Granted, GrantQuestId = Gutting }
		];

		[Fact]
		public void WithoutTheGateQuest_TheGatedGrantIsOutOfReach()
		{
			var gated = QuestMarkerResolver.DialogueGatedGrants(IdogbeRoots, IdogbeEdges, [Held(1, Gutting)], Tortage);

			Assert.Equal([EvilDeeds], gated.ToArray());
		}

		// Holding 10607 turns the option to 14792, so 14795 is the one the dialogue no longer reaches.
		[Fact]
		public void HoldingTheGateQuest_OpensItsBranch()
		{
			var gated = QuestMarkerResolver.DialogueGatedGrants(IdogbeRoots, IdogbeEdges, [Held(1, TracesOfThePast)], Tortage);

			Assert.Equal([Gutting], gated.ToArray());
		}

		// Laranga, as harvested: once "Stalkers in the Wild" (12938) is held his Tortage greeting is the one gated on
		// it, which offers nothing, so "Brutal Pirates" (14013) - reachable only from his mapless 12938 greeting - is
		// out of reach there. The latest-accepted quest picks the greeting, as it does in the dialogue.
		[Fact]
		public void TheGreetingForTheLatestQuestOnThisMap_DecidesWhatIsInReach()
		{
			const uint Bushwhacking = 10359, Stalkers = 12938, BrutalPirates = 14013;
			ConversationEntry[] roots =
			[
				new ConversationEntry { NodeId = 10, ConditionQuestId = Bushwhacking, ConditionQuestState = QuestState.Active, MapId = Tortage },
				new ConversationEntry { NodeId = 20, ConditionQuestId = Stalkers, ConditionQuestState = QuestState.Active, MapId = Tortage },
				new ConversationEntry { NodeId = 30, ConditionQuestId = Stalkers, ConditionQuestState = QuestState.Active }
			];
			ConversationEdge[] edges =
			[
				new ConversationEdge { FromNodeId = 10, OptionId = 10143, ToNodeId = 11, GrantQuestId = Stalkers },
				new ConversationEdge { FromNodeId = 30, OptionId = 14661, ToNodeId = 31, GrantQuestId = BrutalPirates }
			];

			var gated = QuestMarkerResolver.DialogueGatedGrants(roots, edges, [Held(52, Bushwhacking), Held(53, Stalkers)], Tortage);

			Assert.Equal([Stalkers, BrutalPirates], gated.Order().ToArray());
		}

		// Sancha, as harvested: her Tortage greeting displays "Time to Pay" (14702) but no capture clicked it there, only on
		// her other greeting, where it leads to the "Bloodlust" (14012) pitch. The dialogue borrows that branch for the
		// unclicked option, so the grant is in reach and the marker must not grey it.
		[Fact]
		public void AnOptionOnlyWalkedFromAnotherGreeting_IsBorrowedAsTheDialogueDoes()
		{
			const uint Bloodlust = 14012;
			var tortageGreeting = new ConversationNode { Id = 10, ContentKey = "50002:16900,50001:14702,50001:10370,50001:0" };
			var otherGreeting = new ConversationNode { Id = 20, ContentKey = "50002:16899,50001:14702,50001:10370,50001:0" };
			var pitch = new ConversationNode { Id = 30, ContentKey = "50002:23898,50001:14705,50001:0" };
			var granted = new ConversationNode { Id = 40, ContentKey = "50002:1" };
			ConversationEntry[] roots = [new ConversationEntry { NodeId = tortageGreeting.Id, Node = tortageGreeting, MapId = Tortage }];
			ConversationEdge[] edges =
			[
				new ConversationEdge { FromNodeId = otherGreeting.Id, From = otherGreeting, OptionId = 14702, ToNodeId = pitch.Id, To = pitch },
				new ConversationEdge { FromNodeId = pitch.Id, From = pitch, OptionId = 14705, ToNodeId = granted.Id, To = granted, GrantQuestId = Bloodlust }
			];

			Assert.Empty(QuestMarkerResolver.DialogueGatedGrants(roots, edges, [], Tortage));
		}

		// Past every captured state the dialogue serves a greeting of offers alone (ConversationService.AnyStateGreeting);
		// the marker walks that greeting too, so a quest it offers is in reach and the giver wears the gold marker. Laranga
		// greeted nobody who had finished The Hidden Path, and his marker stayed grey over offers he now makes.
		[Fact]
		public void TheGreetingServedPastTheGates_IsWalkedAsAnOpening()
		{
			const uint HiddenPath = 10286, Bushwhacking = 10359;
			ConversationEntry[] roots =
			[
				new ConversationEntry { NodeId = 10, ConditionQuestId = HiddenPath, ConditionQuestState = QuestState.Active, MapId = Tortage },
				new ConversationEntry { NodeId = 20, ConditionQuestId = 11176, ConditionQuestState = QuestState.Active, MapId = Tortage }
			];
			ConversationEdge[] edges = [new ConversationEdge { FromNodeId = 20, OptionId = 17637, ToNodeId = 21, GrantQuestId = Bushwhacking }];

			Assert.Equal([Bushwhacking], QuestMarkerResolver.DialogueGatedGrants(roots, edges, [], Tortage).ToArray());
			Assert.Empty(QuestMarkerResolver.DialogueGatedGrants(roots, edges, [], Tortage, extraOpenings: [20]));
		}

		// A grant no root reaches at all is a harvest gap, never reported.
		[Fact]
		public void AnOrphanGrant_IsNeverReported()
		{
			ConversationEdge[] edges = [new ConversationEdge { FromNodeId = 99, OptionId = 1, ToNodeId = 98, GrantQuestId = EvilDeeds }];

			Assert.Empty(QuestMarkerResolver.DialogueGatedGrants(IdogbeRoots, edges, [], Tortage));
		}

		private static CharacterQuest Held(uint rowId, uint questId)
		{
			return new CharacterQuest { Id = rowId, QuestId = questId, State = QuestState.Active };
		}
	}
}
