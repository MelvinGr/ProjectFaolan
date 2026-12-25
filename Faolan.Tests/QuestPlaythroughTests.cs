using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Importer.Audit;
using Xunit;

namespace Faolan.Tests
{
	// The shipped quests, played headless through the server's quest engine (`--report quest-playthrough`). A ratchet
	// like QuestAuditTests: each logic-failure outcome may not cover more quests than it does today, so a change to the
	// engine or the data that stops a playable quest from completing - or lets one complete early - fails here.
	public class QuestPlaythroughTests
	{
		// Quests per outcome at the last fix. Lower a number when a fix lands; never raise one to make a run pass.
		private static readonly Dictionary<string, int> Ceiling = new()
		{
			["goal-stuck"] = 1,
			["early-complete"] = 0,
			["early-advance"] = 0,
			["not-completed"] = 0,
			["successor-not-granted"] = 0,
			["grant-failed"] = 0,
			["crash"] = 0
		};

		[Fact]
		public async Task NoLogicFailureOutcomeGrows()
		{
			var results = await QuestPlaythrough.Run(TestDb.GameDatabase);

			var grown = results.Where(r => r.Failed).GroupBy(r => r.Outcome)
				.Where(g => g.Count() > Ceiling.GetValueOrDefault(g.Key))
				.Select(g => $"{g.Key}: {g.Count()} quests, ceiling {Ceiling.GetValueOrDefault(g.Key)} - e.g. {g.First().QuestId} {g.First().Name}: {g.First().Detail}")
				.ToList();
			Assert.True(grown.Count == 0, string.Join("; ", grown));

			Assert.Contains(results, r => r.Outcome == "completes");
		}
	}
}
