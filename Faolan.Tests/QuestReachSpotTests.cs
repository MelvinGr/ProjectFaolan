using System.Numerics;
using Faolan.Core.Progression;
using Faolan.GameServer.Quest;
using Faolan.GameServer.World;
using Xunit;

namespace Faolan.Tests
{
	public class QuestReachSpotTests
	{
		// "Climb to the Rooftops" credits on the roof at the ladder's top, where retail did (f72238 then f72241), and not
		// from the ladder below it or the street, which the capture's player passed through uncredited.
		[Fact]
		public void ClimbToTheRooftops_CreditsOnTheRoofOnly()
		{
			var (map, spot) = QuestReachSpots.ForGoal(1766)!.Value;
			var target = new ReachGoalTarget(11179, 1766, map, spot.Center.X, spot.Center.Z, spot.Radius * spot.Radius, Center: spot.Center,
				HalfHeight: spot.HalfHeight);

			Assert.Equal(4022u, map);
			Assert.True(QuestProgressionService.ReachedTarget(target, new Vector3(964.76f, 178.10f, 636.32f)), "f72238");
			Assert.True(QuestProgressionService.ReachedTarget(target, new Vector3(963.98f, 178.61f, 636.86f)), "f72181, the step onto the roof");
			Assert.False(QuestProgressionService.ReachedTarget(target, new Vector3(962.99f, 176.11f, 637.73f)), "the ladder's top rung (f72178)");
			Assert.False(QuestProgressionService.ReachedTarget(target, new Vector3(962.99f, 165.51f, 637.73f)), "the ladder's foot (f72096)");
		}

		// "Find Menamon": a hostile creature stands on the goal's pin, so the measured spot is what credits it.
		[Fact]
		public void FindMenamon_CreditsWhereRetailDid()
		{
			var (map, spot) = QuestReachSpots.ForGoal(6697)!.Value;
			var target = new ReachGoalTarget(14160, 6697, map, spot.Center.X, spot.Center.Z, spot.Radius * spot.Radius, Center: spot.Center, HalfHeight: spot.HalfHeight);

			Assert.Equal(3024u, map);
			Assert.True(QuestProgressionService.ReachedTarget(target, new Vector3(169.91f, 9.58f, 136.67f)), "f110569");
			Assert.False(QuestProgressionService.ReachedTarget(target, new Vector3(186.4f, 9.6f, 127.3f)), "the Master Torturer's post");
		}
	}
}
