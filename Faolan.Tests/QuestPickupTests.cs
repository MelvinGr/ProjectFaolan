using Faolan.GameServer.Quest;
using Xunit;

namespace Faolan.Tests
{
	// A quest pickup hands over its own item, and only while a collect goal wants it. Tortage's market stalls are the
	// case: their Rolling Pin, Roll of Leather and Meat Cleaver must not hand over a Sparkling Blue Stone to a player
	// collecting both.
	public class QuestPickupTests
	{
		private const uint RollingPin = 784953, RollOfLeather = 784930, MeatCleaver = 784954, SparklingBlueStone = 234290;

		[Fact]
		public void APickup_GivesItsOwnItem_NotTheFirstCollectGoals()
		{
			Assert.Equal(RollingPin, QuestProgressionService.PickupItemFor(RollingPin, [SparklingBlueStone, MeatCleaver, RollOfLeather, RollingPin]));
		}

		[Fact]
		public void APickupNoGoalWants_GivesNothing()
		{
			Assert.Null(QuestProgressionService.PickupItemFor(RollingPin, [SparklingBlueStone]));
		}

		// A pickup no capture used has no known item: one wanted item is the answer, several are a guess not taken.
		[Fact]
		public void AnUnknownPickup_GivesTheOnlyWantedItem_AndNothingWhenSeveralAre()
		{
			Assert.Equal(SparklingBlueStone, QuestProgressionService.PickupItemFor(null, [SparklingBlueStone]));
			Assert.Null(QuestProgressionService.PickupItemFor(null, [SparklingBlueStone, RollingPin]));
			Assert.Null(QuestProgressionService.PickupItemFor(null, []));
		}
	}
}
