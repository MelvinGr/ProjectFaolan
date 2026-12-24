using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Faolan.Tests
{
	// A capture whose client answers arrive ahead of the server's screens (a lossy stretch, then the screens in one
	// burst) is harvested as screens glued from several replies, each re-showing the greeting. The harvest gates the
	// glued branch on the quest state of that capture, so it outranks the clean unconditional branch for every player
	// in that state.
	public class ConversationCaptureGlueTests
	{
		// Turach, with 12373 The City of Tortage active: "Turach. Why?" (0xFF6D4F1B) answers "I'm looking for the
		// city." (8086) with "Look around you..." (0xF82CD62C) in every clean capture. A glued 12373-gated branch
		// re-showed his greeting instead and led on to a grant of 12371 The Quarry, which lit his quest marker two
		// beats early.
		[Fact]
		public async Task Turach_LookingForTheCity_AnswersLookAroundYou_UnderEveryQuestState()
		{
			const uint turachWhy = 0xFF6D4F1B, lookingForTheCity = 8086, lookAroundYou = 0xF82CD62C;
			var repo = new DatabaseRepository(new Factory(TestDb.ReadOnly(TestDb.GameDatabase)));

			var branches = (await repo.GetConversationEdges(turachWhy)).Where(e => e.OptionId == lookingForTheCity).ToArray();

			Assert.NotEmpty(branches);
			Assert.All(branches, e => Assert.Equal(lookAroundYou, e.ToNodeId));
		}

		// The same capture glued a Goodbye after "Thank you, Turach." onto a 12373-gated branch that granted 10286
		// The Guard; Turach's farewell grants nothing.
		[Fact]
		public async Task Turach_Goodbye_GrantsNothing()
		{
			const uint thankYouReply = 0xE4ABAB43;
			var repo = new DatabaseRepository(new Factory(TestDb.ReadOnly(TestDb.GameDatabase)));

			Assert.All(await repo.GetConversationEdges(thankYouReply), e => Assert.Null(e.GrantQuestId));
		}

		// Tina, with 10287 Tina's note active: "I am. Why do you ask?" (0xB4066560) answers "Laranga sent me with a note
		// for you." (2040) with "A note? Let me see." (0x947F5A0B) in retail. Two glued branches, gated on 10238 and on
		// 10928, re-opened the chat window mid-screen instead: the client closed the old window, the server ended the
		// conversation, and the player was left in the dialogue camera.
		[Fact]
		public async Task Tina_LarangasNote_AnswersLetMeSee_UnderEveryQuestState()
		{
			const uint whyDoYouAsk = 0xB4066560, larangaSentMe = 2040, aNote = 0x947F5A0B;
			var repo = new DatabaseRepository(new Factory(TestDb.ReadOnly(TestDb.GameDatabase)));

			var branches = (await repo.GetConversationEdges(whyDoYouAsk)).Where(e => e.OptionId == larangaSentMe).ToArray();

			Assert.NotEmpty(branches);
			Assert.All(branches, e => Assert.Equal(aNote, e.ToNodeId));
		}

		// The shipped dialogue holds no glued screen. A screen ends in its answer list, so a line after it, or a chat
		// window opened after the screen's first packet, is replies from several picks collected into one screen. The
		// window re-open is the harmful form: the client closes the window on display, the server ends the
		// conversation, and the player is left in the dialogue camera (Tina, Laranga's note).
		[Fact]
		public async Task NoShippedScreen_RunsOnPastItsAnswerList()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var keys = await db.ConversationNodes.Select(n => new { n.Id, n.NpcName, n.ContentKey }).ToListAsync(ct);
			var reopens = await db.ConversationPackets.Where(p => p.SubOpcode == ConversationSubOpcode.KnubotOpenChatWindow && p.Sequence > 0)
				.Select(p => p.ConversationNodeId).ToListAsync(ct);

			Assert.Empty(keys.Where(n => Regex.IsMatch(n.ContentKey, "50001:[0-9]+,50002:")).Select(n => $"{n.NpcName} 0x{n.Id:X8} {n.ContentKey}"));
			Assert.Empty(reopens);
		}

		// Junia's "I have returned, noble lady." turn-in greeting (screen 0xF7C85E8F) belongs to The Bitter Noblewoman
		// (14026). A 5-10 bear shaman capture walked it while also holding Stones and Bones (10792), Bartholomo's unrelated
		// quest, and the roots it recorded under that gate served the turn-in to any player holding 10792.
		[Fact]
		public async Task Junia_ServesHerTurnIn_OnlyOnHerOwnQuest()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var gates = await db.ConversationEntries.Where(e => e.NpcTemplateId == 12230 && e.NodeId == 0xF7C85E8F)
				.Select(e => e.ConditionQuestId).ToListAsync(TestContext.Current.CancellationToken);
			Assert.NotEmpty(gates);
			Assert.All(gates, g => Assert.Equal(14026u, g));
		}

		// A screen walked while the capturing player happened to hold an unrelated quest records that quest as a gate too,
		// and the root then serves the screen to anyone holding it. Where the screen also has a root on a quest its NPC
		// does take part in, the stray gate is dropped: Turach's Traces of the Past (10607), Skeggi's Search the Ruins for
		// Genzio (10202), Valerius's The Famous Captain Redrik (10163). Checked with --report quest-conformance: every
		// captured screen is served as before.
		[Theory]
		[InlineData(951u, 0x6D474668u, 10607u)]
		[InlineData(12135u, 0x74402F3Eu, 10202u)]
		[InlineData(887u, 0xED481F3Cu, 10163u)]
		public async Task AScreenWithARelatedGate_HasNoStrayOne(uint npcTemplate, uint node, uint strayQuest)
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;
			Assert.True(await db.ConversationEntries.AnyAsync(e => e.NpcTemplateId == npcTemplate && e.NodeId == node, ct));
			Assert.False(await db.ConversationEntries.AnyAsync(e => e.NpcTemplateId == npcTemplate && e.NodeId == node && e.ConditionQuestId == strayQuest, ct));
		}

		// Past the city gate (The Barmaid, 10287, completed) Turach greets with "[LEGENDARY TURACH] That is a fine weapon."
		// (option 8156), the blue ore quest. A 5-10 bear shaman capture at level 6 shows that greeting with no other offer;
		// the harvest stored it under 10287 active only, so a player past the gate fell back to the greeting recorded after
		// the blue ore quest was taken, which offers Dousing the Fire (8431) alone.
		[Fact]
		public async Task Turach_PastTheGate_OffersTheBlueOreQuest()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			Assert.True(await db.ConversationEntries.AnyAsync(e => e.NpcTemplateId == 951 && e.NodeId == 0x15227951 && e.ConditionQuestId == 10287
				&& e.ConditionQuestState == QuestState.Completed, TestContext.Current.CancellationToken));
		}

		// Retail never opens Casilda's window when the player walks up: approaching her fires the "ApproachCasilda" script
		// and her scream (1-10 barbarian, frames 3589 and 5612), and the window opens only on the click that follows, or
		// unprompted once at the city gate, behind the door use (frame 19902). Screens whose click or door use a capture
		// lost were harvested as approach roots, so she greeted every player who walked past.
		[Fact]
		public async Task Casilda_NeverGreetsOnApproach()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			Assert.False(await db.ConversationEntries.AnyAsync(e => e.NpcTemplateId == 9411 && e.Trigger == ConversationTrigger.Approach,
				TestContext.Current.CancellationToken));
		}

		// Past the city gate (The Barmaid, 10287, completed) Laranga greets with his city quests, "[GARDEN OF CURSED
		// MYSTERIES] What troubles plague you today, wall-captain?" (17637, Bushwhacking) among them: a level 1-10 barbarian
		// capture opens Bushwhacking from that greeting with 10287 completed (frame 47444). The harvest stored it under
		// 10287 active only, so a player past the gate fell back to his Casilda-gated greeting from before the gate.
		[Fact]
		public async Task Laranga_PastTheGate_GreetsWithHisCityQuests()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			Assert.True(await db.ConversationEntries.AnyAsync(e => e.NpcTemplateId == 956 && e.NodeId == 0x74A315B5 && e.ConditionQuestId == 10287
				&& e.ConditionQuestState == QuestState.Completed, TestContext.Current.CancellationToken));
		}

		private sealed class Factory(DbContextOptions<DatabaseContext> options) : IDbContextFactory<DatabaseContext>
		{
			public DatabaseContext CreateDbContext() => new DatabaseContext(options);
			public Task<DatabaseContext> CreateDbContextAsync(CancellationToken ct = default) => Task.FromResult(new DatabaseContext(options));
		}
	}
}
