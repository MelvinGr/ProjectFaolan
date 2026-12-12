using System.Collections.Generic;
using System.Linq;
using Faolan.Core.Database.Tables;
using Faolan.GameServer.Dialogue;
using Xunit;

namespace Faolan.Tests
{
	// Sassan's dialogue, as captured: his greeting offers his quest (14510) and "tell me about yourself" (14517), whose
	// screen offers 14510 again. 14510 leads through two screens to the grant of Sassan's Hut (14014). Once the quest is
	// held, the offer goes and "tell me about" stays - the shape a capture shows after the quest is done.
	public class ConversationSpentOfferTests
	{
		// The greeting's line is swapped for one drawn from all its greetings' lines; the menu stays.
		[Fact]
		public void ARotatingGreeting_DrawsItsLineFromEveryGreeting()
		{
			static ConversationNode Greeting(uint id, uint line) => new ConversationNode
			{
				Id = id,
				Packets =
				[
					new ConversationPacket { Sequence = 1, Screens = [new ConversationScreen { Sequence = 0, Category = 50001, ScreenId = 99 }] },
					new ConversationPacket { Sequence = 2, Screens = [new ConversationScreen { Sequence = 0, Category = 50002, ScreenId = line }] }
				]
			};

			ConversationNode[] greetings = [Greeting(1, 2674), Greeting(2, 20141), Greeting(3, 20144)];
			var seen = new HashSet<uint>();
			var rng = new System.Random(7);
			for (var i = 0; i < 60; i++)
			{
				var opening = Greeting(1, 2674);
				ConversationService.RotateGreetingLine(opening, greetings, rng);
				var screens = opening.Packets.SelectMany(p => p.Screens).ToArray();
				Assert.Equal(99u, screens.Single(s => s.Category == 50001).ScreenId);
				seen.Add(screens.Single(s => s.Category == 50002).ScreenId);
			}

			Assert.Equal([2674u, 20141u, 20144u], seen.Order().ToArray());
		}

		// A withdrawn option leaves the menu only while the player holds its quest in its state.
		[Fact]
		public void AWithdrawnOption_LeavesOnlyAtItsQuestState()
		{
			ConversationOptionWithdrawal[] nadini = [new ConversationOptionWithdrawal { NpcTemplateId = 956, OptionId = 1061, QuestId = 10915, QuestState = QuestState.Completed }];
			uint[] offered = [1061, 0];

			Assert.Empty(ConversationService.WithdrawnOptions(offered, nadini, []));
			Assert.Empty(ConversationService.WithdrawnOptions(offered, nadini, [new CharacterQuest { QuestId = 10915, State = QuestState.Active }]));
			Assert.Equal([1061u], ConversationService.WithdrawnOptions(offered, nadini, [new CharacterQuest { QuestId = 10915, State = QuestState.Completed }]));
			Assert.Empty(ConversationService.WithdrawnOptions([0u], nadini, [new CharacterQuest { QuestId = 10915, State = QuestState.Completed }]));
		}

		private const uint Greeting = 1, TellMe = 2, Pitch = 3, Accept = 4, Accepted = 5, Farewell = 6, MoreTalk = 7;
		private const uint QuestOption = 14510, TellMeOption = 14517, PitchOption = 14511, AcceptOption = 14512, AskMoreOption = 14513;
		private const uint SassansHut = 14014;

		private static readonly Dictionary<uint, ConversationEdge[]> Sassan = new()
		{
			[Greeting] = [Edge(QuestOption, Pitch), Edge(TellMeOption, TellMe), Edge(0, Farewell)],
			[TellMe] = [Edge(QuestOption, Pitch), Edge(0, Farewell)],
			[Pitch] = [Edge(PitchOption, Accept), Edge(0, Farewell)],
			[Accept] = [Edge(AcceptOption, Accepted, SassansHut), Edge(AskMoreOption, MoreTalk)],
			[MoreTalk] = [Edge(AcceptOption, Accepted, SassansHut)],
			[Accepted] = [Edge(0, Farewell)],
			[Farewell] = []
		};

		[Fact]
		public void AHeldQuest_DropsItsOffer_AndKeepsTheDetour()
		{
			var spent = ConversationService.SpentOffers(Greeting, [QuestOption, TellMeOption, 0], Sassan, new HashSet<uint> { SassansHut });

			Assert.Equal([QuestOption], spent);
		}

		// The detour's own screen then offers nothing but "Goodbye!", as retail's does.
		[Fact]
		public void TheDetoursScreen_DropsTheOfferToo()
		{
			Assert.Equal([QuestOption], ConversationService.SpentOffers(TellMe, [QuestOption, 0], Sassan, new HashSet<uint> { SassansHut }));
		}

		[Fact]
		public void AQuestNotYetHeld_KeepsEveryOption()
		{
			Assert.Empty(ConversationService.SpentOffers(Greeting, [QuestOption, TellMeOption, 0], Sassan, new HashSet<uint> { 10238 }));
		}

		// A branch that grants a held quest and another that is not held still has something to give.
		[Fact]
		public void ABranchThatStillGrantsSomething_IsKept()
		{
			var graph = new Dictionary<uint, ConversationEdge[]>
			{
				[1] = [Edge(7, 2)],
				[2] = [Edge(8, 3, 100), Edge(9, 4, 200)],
				[3] = [],
				[4] = []
			};

			Assert.Empty(ConversationService.SpentOffers(1, [7], graph, new HashSet<uint> { 100 }));
			Assert.Equal([7u], ConversationService.SpentOffers(1, [7], graph, new HashSet<uint> { 100, 200 }));
		}

		// An option that grants nothing is lore, never spent.
		[Fact]
		public void AnOptionThatGrantsNothing_IsKept()
		{
			var graph = new Dictionary<uint, ConversationEdge[]> { [1] = [Edge(7, 2)], [2] = [Edge(0, 3)], [3] = [] };

			Assert.Empty(ConversationService.SpentOffers(1, [7, 0], graph, new HashSet<uint> { 100 }));
		}

		// An offer goes where the quest marker goes dark: a quest more than two levels above the player
		// (QuestMarkerResolver.AboveLitBand). Idogbe's level 7 and 8 quests are both offered to a level 6 player.
		[Fact]
		public void AnOfferPastTheMarkersLevelBand_IsLeftOff()
		{
			const uint blockade = 19655, thoughtful = 19671, tellMe = 19681;
			var graph = new Dictionary<uint, ConversationEdge[]>
			{
				[1] = [Edge(blockade, 2), Edge(thoughtful, 3), Edge(tellMe, 4), Edge(0, 5)],
				[2] = [Edge(1, 5, 14792)],
				[3] = [Edge(1, 5, 14795)],
				[4] = [Edge(0, 5)],
				[5] = []
			};
			var levels = new Dictionary<uint, uint> { [14792] = 8, [14795] = 7 };
			uint[] offered = [blockade, thoughtful, tellMe, 0];

			Assert.Empty(ConversationService.OffersAboveLevel(1, offered, graph, levels, 6));
			Assert.Equal(new HashSet<uint> { blockade }, ConversationService.OffersAboveLevel(1, offered, graph, levels, 5));
			Assert.Equal(new HashSet<uint> { blockade, thoughtful }, ConversationService.OffersAboveLevel(1, offered, graph, levels, 4));
			Assert.Empty(ConversationService.OffersAboveLevel(1, offered, graph, new Dictionary<uint, uint>(), 1)); // unknown level never hides
		}

		// An option is judged by where it leads anywhere in the NPC's dialogue, not just from the screen it sits on: a
		// greeting can carry an option the captures only clicked on another screen. "Goodbye" is never followed.
		[Fact]
		public void OptionGrants_FollowsTheOptionFromEveryScreen_ButNotGoodbye()
		{
			ConversationEdge[] graph =
			[
				EdgeFrom(10, 7, 11), EdgeFrom(11, 8, 12, 100),
				EdgeFrom(20, 7, 21), EdgeFrom(21, 0, 22), EdgeFrom(22, 9, 23, 300),
				EdgeFrom(30, 5, 31, 200)
			];

			Assert.Equal(new HashSet<uint> { 100 }, ConversationService.OptionGrants(graph, 7));
			Assert.Equal(new HashSet<uint> { 200 }, ConversationService.OptionGrants(graph, 5));
			Assert.Empty(ConversationService.OptionGrants(graph, 4));
		}

		private static ConversationEdge EdgeFrom(uint from, uint option, uint to, uint? grant = null)
		{
			return new ConversationEdge { FromNodeId = from, OptionId = option, ToNodeId = to, GrantQuestId = grant };
		}

		private static ConversationEdge Edge(uint option, uint to, uint? grant = null)
		{
			return new ConversationEdge { OptionId = option, ToNodeId = to, GrantQuestId = grant };
		}
	}
}
