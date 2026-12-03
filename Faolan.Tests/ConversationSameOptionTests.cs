using System.Threading;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.GameServer.Dialogue;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Faolan.Tests
{
	// An answer offered on several of an NPC's screens is only wired where a capture picked it. When the screen on
	// display has no branch for the picked option, the conversation takes the branch the same option takes elsewhere in
	// that NPC's dialogue - but only when that is one unambiguous answer.
	public class ConversationSameOptionTests
	{
		// Laranga: "Hail, I am Wall-Captain Laranga." (0x0873F55E) offers "[HAS SHACKLES]I seek to enter the city."
		// (1062), which no capture picked there; out of her Nadini screen (0x0B31B896) the same 1062 leads to "I can't
		// let you in." (0x810D201F).
		private const uint LarangaGreeting = 0x0873F55E;
		private const uint SeekToEnterTheCity = 1062;
		private const uint CannotLetYouIn = 0x810D201F;

		[Fact]
		public async Task Laranga_SeekToEnterTheCity_IsBorrowedFromHerNadiniScreen()
		{
			var repo = new DatabaseRepository(new Factory(TestDb.ReadOnly(TestDb.GameDatabase)));

			Assert.DoesNotContain(await repo.GetConversationEdges(LarangaGreeting), e => e.OptionId == SeekToEnterTheCity);
			var borrowed = ConversationService.BorrowSameOption(await repo.GetSameOptionEdgesElsewhere(LarangaGreeting, SeekToEnterTheCity));

			Assert.NotNull(borrowed);
			Assert.Equal(CannotLetYouIn, borrowed.ToNodeId);
			Assert.Null(borrowed.GrantQuestId);
		}

		[Fact]
		public void NoBranchElsewhere_BorrowsNothing()
		{
			Assert.Null(ConversationService.BorrowSameOption([]));
		}

		[Fact]
		public void BranchesThatDisagreeOnTheScreen_BorrowNothing()
		{
			Assert.Null(ConversationService.BorrowSameOption([Edge(7, 0xA), Edge(7, 0xB)]));
		}

		[Fact]
		public void BranchesThatDisagreeOnTheGrant_BorrowNothing()
		{
			Assert.Null(ConversationService.BorrowSameOption([Edge(7, 0xA), Edge(7, 0xA, grant: 10320)]));
		}

		[Fact]
		public void AGatedBranch_IsNeverBorrowed()
		{
			Assert.Null(ConversationService.BorrowSameOption([Edge(7, 0xA, gate: 10320)]));
		}

		// "Goodbye" is shared by hundreds of screens and each has its own farewell, so it is never one answer.
		[Fact]
		public void Goodbye_IsNeverBorrowed()
		{
			Assert.Null(ConversationService.BorrowSameOption([Edge(0, 0xA)]));
		}

		[Fact]
		public void BranchesThatAgree_BorrowTheirScreen()
		{
			Assert.Equal(0xAu, ConversationService.BorrowSameOption([Edge(7, 0xA, grant: 10320), Edge(7, 0xA, grant: 10320)])?.ToNodeId);
		}

		private static ConversationEdge Edge(uint option, uint to, uint? grant = null, uint? gate = null)
		{
			return new ConversationEdge
			{
				OptionId = option, ToNodeId = to, GrantQuestId = grant, ConditionQuestId = gate,
				ConditionQuestState = gate == null ? null : QuestState.Active
			};
		}

		private sealed class Factory(DbContextOptions<DatabaseContext> options) : IDbContextFactory<DatabaseContext>
		{
			public DatabaseContext CreateDbContext() => new DatabaseContext(options);
			public Task<DatabaseContext> CreateDbContextAsync(CancellationToken ct = default) => Task.FromResult(new DatabaseContext(options));
		}
	}
}
