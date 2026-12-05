using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Faolan.Tests
{
	// A ReachArea goal whose pin an NPC stands on is "go and see them", solved in their dialogue rather than by walking
	// up: retail completes "The City of Tortage" (12373, goal 3498) only on Laranga's dialogue pick that grants "The
	// Blacksmith", though both captured players stood 1-3 u from him for seconds first.
	public class ReachGoalMarkerNpcTests
	{
		private const uint Laranga = 956;

		[Fact]
		public async Task TheCityOfTortagesPin_IsLaranga()
		{
			var goal = await Goal(3498);
			var repo = new DatabaseRepository(new TestDb.ContextFactory(TestDb.ReadOnly(TestDb.GameDatabase)));

			Assert.Equal(Laranga, await repo.GetNpcTemplateNear(goal.MapId!.Value, goal.MarkerX!.Value, goal.MarkerY!.Value, 2f));
		}

		// "Enter the jungle" is a place: the nearest NPC to its pin stands 6.6 u off, and retail solves it by walking.
		[Fact]
		public async Task EnterTheJunglesPin_HasNoNpcOnIt()
		{
			var goal = await Goal(1448);
			var repo = new DatabaseRepository(new TestDb.ContextFactory(TestDb.ReadOnly(TestDb.GameDatabase)));

			Assert.Null(await repo.GetNpcTemplateNear(goal.MapId!.Value, goal.MarkerX!.Value, goal.MarkerY!.Value, 2f));
		}

		private static async Task<QuestGoalDefinition> Goal(uint goalId)
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			return await db.QuestGoalDefinitions.AsNoTracking().SingleAsync(g => g.GoalId == goalId, TestContext.Current.CancellationToken);
		}
	}
}
