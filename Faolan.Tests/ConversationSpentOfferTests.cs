using System.Collections.Generic;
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

		private static ConversationEdge Edge(uint option, uint to, uint? grant = null)
		{
			return new ConversationEdge { OptionId = option, ToNodeId = to, GrantQuestId = grant };
		}
	}
}
