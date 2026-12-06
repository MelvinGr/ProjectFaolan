using System.Linq;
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
		[Fact]
		public void SameMenuBranches_KeepGates_AndIgnoreOtherMenus()
		{
			var same = new ConversationNode { Id = 1, ContentKey = "50002:1,50001:7,50001:0" };
			var other = new ConversationNode { Id = 2, ContentKey = "50002:2,50001:7,50001:9,50001:0" };
			ConversationEdge[] elsewhere =
			[
				new() { FromNodeId = 1, From = same, OptionId = 7, ToNodeId = 0xA, ConditionQuestId = 10320, ConditionQuestState = QuestState.Completed },
				new() { FromNodeId = 1, From = same, OptionId = 7, ToNodeId = 0xB },
				new() { FromNodeId = 2, From = other, OptionId = 7, ToNodeId = 0xC }
			];

			var lent = ConversationService.SameMenuBranches(elsewhere, "50002:9,50001:7,50001:0");

			Assert.Equal([0xAu, 0xBu], lent.Select(e => e.ToNodeId).ToArray());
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

		// Two answers, but only one was clicked on a screen with the menu on display: that one is the same moment.
		[Fact]
		public void BranchesThatDisagree_TakeTheOneFromTheSameMenu()
		{
			const string displayed = "50002:1,50001:7,50001:8,50001:0";
			var borrowed = ConversationService.BorrowSameOption(
				[Edge(7, 0xA, from: "50002:2,50001:7,50001:0"), Edge(7, 0xB, from: "50002:3,50001:7,50001:8,50001:0")], displayed);

			Assert.Equal(0xBu, borrowed?.ToNodeId);
		}

		// The same menu has to settle it on its own: two same-menu screens that disagree borrow nothing.
		[Fact]
		public void SameMenuBranchesThatDisagree_BorrowNothing()
		{
			const string displayed = "50002:1,50001:7,50001:0";
			Assert.Null(ConversationService.BorrowSameOption(
				[Edge(7, 0xA, from: "50002:2,50001:7,50001:0"), Edge(7, 0xB, from: "50002:3,50001:7,50001:0")], displayed));
		}

		// No screen has the menu on display: the one sharing the most of its buttons decides. Tina's night greeting
		// offers [NIGHT TO DAY] (7 here) beside a quest button no other screen has; its quest variant, the same menu
		// less that button, beats a screen offering [NIGHT TO DAY] alone.
		[Fact]
		public void BranchesThatDisagree_WithNoSameMenu_TakeTheClosestMenu()
		{
			const string displayed = "50002:1,50001:9,50001:7,50001:8,50001:0";
			var borrowed = ConversationService.BorrowSameOption(
				[Edge(7, 0xA, from: "50002:2,50001:7"), Edge(7, 0xB, from: "50002:3,50001:7,50001:8,50001:0")], displayed);

			Assert.Equal(0xBu, borrowed?.ToNodeId);
		}

		// Two equally close screens that disagree still borrow nothing.
		[Fact]
		public void EquallyCloseMenusThatDisagree_BorrowNothing()
		{
			const string displayed = "50002:1,50001:9,50001:7,50001:0";
			Assert.Null(ConversationService.BorrowSameOption(
				[Edge(7, 0xA, from: "50002:2,50001:7,50001:0"), Edge(7, 0xB, from: "50002:3,50001:7,50001:0")], displayed));
		}

		// The tie-break never overrides a gate: a gated branch anywhere still borrows nothing.
		[Fact]
		public void TheSameMenu_NeverBorrowsPastAGate()
		{
			const string displayed = "50002:1,50001:7,50001:0";
			Assert.Null(ConversationService.BorrowSameOption(
				[Edge(7, 0xA, from: "50002:2,50001:7,50001:0"), Edge(7, 0xB, gate: 10320, from: "50002:3,50001:9,50001:0")], displayed));
		}

		private static ConversationEdge Edge(uint option, uint to, uint? grant = null, uint? gate = null, string? from = null)
		{
			return new ConversationEdge
			{
				OptionId = option, ToNodeId = to, GrantQuestId = grant, ConditionQuestId = gate,
				ConditionQuestState = gate == null ? null : QuestState.Active,
				From = from == null ? null! : new ConversationNode { ContentKey = from, NpcName = "" }
			};
		}

		private sealed class Factory(DbContextOptions<DatabaseContext> options) : IDbContextFactory<DatabaseContext>
		{
			public DatabaseContext CreateDbContext() => new DatabaseContext(options);
			public Task<DatabaseContext> CreateDbContextAsync(CancellationToken ct = default) => Task.FromResult(new DatabaseContext(options));
		}
	}
}
