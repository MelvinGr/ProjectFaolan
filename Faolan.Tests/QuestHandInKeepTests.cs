using System;
using System.Threading;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Network.Codecs.Dialogue;
using Faolan.Core.Network.Codecs.Text;
using Faolan.GameServer.Dialogue;
using Faolan.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Faolan.Tests
{
	// Pressing Keep in an NPC hand-in's trade window hands nothing over. Retail answers it with DispatchAbortTrade, the
	// TradeWasAborted line and the NPC's own refusal, and the quest stays open (a 17-18 barbarian capture, frames
	// 19281-19284, and nine more Keeps like it). The pieces that decide it are pinned here; the order of the reply is
	// ConversationService.RefuseTrade.
	public class QuestHandInKeepTests : IDisposable
	{
		// The Keep click: the flag word after the NPC handle is 1.
		private const string KeepBody = "000000237446f3fa0000c3500131b54f0000010000c350000167d6000000010000000000000000";

		// A hand-over on the same window shape: the flag is 0.
		private const string GiveBody = "000000237446f3fa0000c35001316e710000010000c35000004fec000000000000000000000000";

		// The feedback line that follows the abort (frame 19282).
		private const string TradeWasAbortedBody = "000000938d5a8b6b0000c3500131b54f0100000000000000000000000000743c72656d6f7465666f726d617420746f6b656e3d22547261646557617341626f72746564222063617465676f72793d2231303022206b65793d224b6e675a3f454740516e79706c615348656f262333363b262333363b22206b6e75626f743d22302220203e3c2f72656d6f7465666f726d61743e00000001";

		private readonly System.Collections.Generic.List<string> _databases = [];

		public void Dispose()
		{
			foreach (var path in _databases)
				TestDb.Delete(path);
		}

		[Fact]
		public void FinishTrade_ReadsTheKeepFlag_AndRoundTrips()
		{
			var keep = CapturedRecord.Bytes(KeepBody);
			var kept = KnubotFinishTradeCodec.Parse(keep);
			Assert.True(kept.Kept);
			Assert.Equal(0x000167d6u, kept.TargetInstance);
			Assert.Equal(keep, KnubotFinishTradeCodec.Build(kept));

			var give = CapturedRecord.Bytes(GiveBody);
			var given = KnubotFinishTradeCodec.Parse(give);
			Assert.False(given.Kept);
			Assert.Equal(give, KnubotFinishTradeCodec.Build(given));
		}

		[Fact]
		public void TradeWasAborted_MatchesCapture()
		{
			var captured = CapturedRecord.Bytes(TradeWasAbortedBody);
			var p = FormatFeedbackCodec.Parse(captured);

			var rebuilt = FormatFeedbackCodec.Build(p.Instance, new FeedbackLiteral(FeedbackXml.TradeWasAborted));

			Assert.Equal(CapturedRecord.Hex(TradeWasAbortedBody), Convert.ToHexStringLower(rebuilt));
		}

		// The Red Hand Sergeant as imported: the hand-over node (16827 then his thanks, 16835) and the captured Keep
		// (16827 then "you didn't give me anything", 16833), beside nodes that do not open with the hand-in line.
		[Fact]
		public void RefusalNode_IsTheNonTradeNodeOpeningWithTheHandInLine()
		{
			(uint, string, uint?)[] nodes =
			[
				(2861921228, "50002:16827,50002:16835,50001:11902,50001:0", 16827),
				(771616803, "50002:16827,50002:16833,50001:0", null),
				(4189699477, "50002:28005,50001:10352,50001:19644,50001:0", null),
				(1, "50002:168270,50001:0", null)
			];

			Assert.Equal(771616803u, ConversationService.RefusalNodeFor(2861921228, 16827, nodes));
		}

		[Fact]
		public void RefusalNode_IsNoneWhenNotCaptured_OrAmbiguous()
		{
			(uint, string, uint?)[] none = [(10, "50002:500,50002:501,50001:0", 500), (11, "50002:600,50001:0", null)];
			Assert.Null(ConversationService.RefusalNodeFor(10, 500, none));

			(uint, string, uint?)[] two = [(10, "50002:500,50002:501,50001:0", 500), (11, "50002:500,50002:502,50001:0", null), (12, "50002:500,50002:503,50001:0", null)];
			Assert.Null(ConversationService.RefusalNodeFor(10, 500, two));
		}

		// "[NPE] Dry Times" as the client's catalog states it: Stones for Ale (13030) has no chain successor, because
		// the Sergeant's dialogue grants 13031, but it is not the line's last quest. The line's reward is 13031's.
		[Fact]
		public async Task TheLineReward_WaitsForTheLinesLastQuest_NotTheFirstWithoutASuccessor()
		{
			var (options, path) = TestDb.NewSeededDatabase();
			_databases.Add(path);
			await using (var ctx = new DatabaseContext(options))
			{
				ctx.QuestLines.Add(new QuestLine { QuestLineId = 1318, FirstQuestId = 13041, LastQuestId = 13031 });
				ctx.QuestDefinitions.Add(new QuestDefinition { QuestId = 13029, QuestLineId = 1318, Name = "Sparkling Blue Stones", NextQuestId = 13030 });
				ctx.QuestDefinitions.Add(new QuestDefinition { QuestId = 13030, QuestLineId = 1318, Name = "Stones for Ale" });
				ctx.QuestDefinitions.Add(new QuestDefinition { QuestId = 13031, QuestLineId = 1318, Name = "Report back to Alyssa" });
				ctx.QuestLineRewards.Add(new QuestLineReward { QuestLineId = 1318, Pos = 0, ItemTemplateId = 3431674, Optional = true, Quantity = 1 });
				ctx.QuestLineRewards.Add(new QuestLineReward { QuestLineId = 1318, Pos = 1, ItemTemplateId = 3431663, Optional = true, Quantity = 1 });
				await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
			}

			var database = new DatabaseRepository(new Factory(options));

			Assert.Empty(await database.GetQuestRewardOptions(13029));
			Assert.Empty(await database.GetQuestRewardOptions(13030));
			Assert.Equal(2, (await database.GetQuestRewardOptions(13031)).Length);
		}

		private sealed class Factory(DbContextOptions<DatabaseContext> options) : IDbContextFactory<DatabaseContext>
		{
			public DatabaseContext CreateDbContext()
			{
				return new DatabaseContext(options);
			}

			public Task<DatabaseContext> CreateDbContextAsync(CancellationToken ct = default)
			{
				return Task.FromResult(new DatabaseContext(options));
			}
		}
	}
}
