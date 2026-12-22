using System.Collections.Generic;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.GameServer.Quest;
using Xunit;

namespace Faolan.Tests
{
	// The offer band judges only a quest that starts its own chain and whose captured line is not a Destiny line: each of
	// the others is granted by retail far above the player (QuestOfferBand's remarks hold the measurements).
	public class QuestOfferBandTests
	{
		[Fact]
		public void OnlyAChainStartOfACapturedNonDestinyLine_IsJudged()
		{
			QuestDefinition[] definitions =
			[
				new QuestDefinition { QuestId = 10346, ChainHeadQuestId = 10346, Level = 21 }, // Staying Alive
				new QuestDefinition { QuestId = 11195, ChainHeadQuestId = 10346, Level = 22 }, // a later step of its line
				new QuestDefinition { QuestId = 13225, ChainHeadQuestId = 13225, Level = 30 }, // Blood and Sweat
				new QuestDefinition { QuestId = 19431, ChainHeadQuestId = 19431, Level = 80 } // a Festival of Set quest
			];
			var lines = new Dictionary<uint, QuestLineMembership?>
			{
				[10346] = new QuestLineMembership(10346, 267, 21, 1, "[NPE] Feeding the Hungry"),
				[11195] = new QuestLineMembership(11195, 267, 22, 2, "[NPE] Feeding the Hungry"),
				[13225] = new QuestLineMembership(13225, 1448, 30, 1, "[Destiny middlequest 20 - 30 Cimmeria] Blood and Sweat"),
				[19431] = new QuestLineMembership(19431, 3798, 80, 0)
			};

			Assert.Equal(new Dictionary<uint, uint> { [10346] = 21 }, QuestOfferBand.JudgedLevels(definitions, lines));
		}

		// Devilish Designs (level 37) was offered and granted at level 29, the band's observed edge.
		[Theory]
		[InlineData(29u, 37u, false)]
		[InlineData(28u, 37u, true)]
		[InlineData(18u, 21u, false)]
		[InlineData(21u, 0u, false)] // unknown level
		[InlineData(30u, 21u, false)]
		public void TheBand_ReachesEightLevelsAboveThePlayer(uint player, uint quest, bool above)
		{
			Assert.Equal(above, QuestOfferBand.Above(player, quest));
		}
	}
}
