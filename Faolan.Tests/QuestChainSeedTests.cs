using System.Threading.Tasks;
using Faolan.Core.Database;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Faolan.Tests
{
	// The shipped quest chains. A chain is a supersession: completing stage N grants stage N+1 in the same burst. No wire
	// field states it, so each one is seeded from the captures (QuestGoalWiring), and a missing one silently ends the line.
	public class QuestChainSeedTests
	{
		// Retail completes Dead Men's Tools on the third stall pickup and hands over 14030, the walk back to the
		// Blacksmith, in the same burst, in both captures that run it.
		[Theory]
		[InlineData(14020u, 14030u)]
		[InlineData(10238u, 12369u)]
		[InlineData(13479u, 13563u)]
		public async Task AChainedStage_NamesItsSuccessor(uint questId, uint nextQuestId)
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var quest = await db.QuestDefinitions.AsNoTracking().SingleAsync(q => q.QuestId == questId, TestContext.Current.CancellationToken);

			Assert.Equal(nextQuestId, quest.NextQuestId);
		}
	}
}
