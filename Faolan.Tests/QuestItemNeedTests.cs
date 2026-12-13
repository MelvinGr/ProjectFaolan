using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Network.Codecs.Quest;
using Faolan.Core.Network.Server.ChatServer;
using Faolan.GameServer.Combat;
using Faolan.GameServer.Progression;
using Faolan.GameServer.Quest;
using Faolan.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	// A quest item stays in a loot bag only for a looter who still needs it: retail took the Sparkling Blue Stone out of a
	// bag opened after "Sparkling Blue Stones" (13029, collect 7) was satisfied, so the bag opened empty (a 15-17
	// barbarian capture, bag 0x2800, frames 33793-33957). NeedsQuestItem is the question LootService.OpenLootBag asks.
	public class QuestItemNeedTests : IDisposable
	{
		private const uint CharacterId = 0x01000001;
		private const uint CollectQuestId = 90301;
		private const uint CollectGoal = 4815;
		private const uint StoneItemId = 234290;
		private const uint LootQuestId = 90302;
		private const uint LootGoal = 5867;
		private const uint KeyItemId = 319224;

		private readonly List<string> _databases = [];

		public void Dispose()
		{
			foreach (var path in _databases)
				TestDb.Delete(path);
		}

		[Fact]
		public async Task ACollectGoalShortOfItsCount_NeedsTheItem()
		{
			var (service, client) = await Harness();
			await service.Grant(client, CollectQuestId, nameof(QuestItemNeedTests));
			await service.AdvanceCollectGoals(client, StoneItemId, 6);

			Assert.True(await service.NeedsQuestItem(CharacterId, StoneItemId));
		}

		[Fact]
		public async Task ACollectGoalAtItsCount_NoLongerNeedsTheItem()
		{
			var (service, client) = await Harness();
			await service.Grant(client, CollectQuestId, nameof(QuestItemNeedTests));
			await service.AdvanceCollectGoals(client, StoneItemId, 7);

			Assert.False(await service.NeedsQuestItem(CharacterId, StoneItemId));
		}

		[Fact]
		public async Task AnOpenLootGoal_NeedsItsQuestItem_AndNotAnotherQuestsItem()
		{
			var (service, client) = await Harness();
			await service.Grant(client, LootQuestId, nameof(QuestItemNeedTests));

			Assert.True(await service.NeedsQuestItem(CharacterId, KeyItemId));
			Assert.False(await service.NeedsQuestItem(CharacterId, StoneItemId));
		}

		[Fact]
		public async Task APantherKill_DropsTheStoneWhileTheGoalIsShort_AndNotOnceItIsFull()
		{
			// The drop rule end to end over the real need question: a Panther Pict Hunter's captured stone drop goes in
			// the bag at six stones of seven, and stays out at seven.
			var (service, client) = await Harness();
			await service.Grant(client, CollectQuestId, nameof(QuestItemNeedTests));
			NpcQuestDrop[] drops = [new() { NpcTemplateId = 8378, ItemTemplateId = StoneItemId, Kills = 9, Drops = 9, MaxPerBag = 1 }];

			await service.AdvanceCollectGoals(client, StoneItemId, 6);
			Assert.Equal([StoneItemId], await LootResolver.RollQuestDrops(drops, item => service.NeedsQuestItem(CharacterId, item), () => 0.0));

			await service.AdvanceCollectGoals(client, StoneItemId, 7);
			Assert.Empty(await LootResolver.RollQuestDrops(drops, item => service.NeedsQuestItem(CharacterId, item), () => 0.0));
		}

		[Fact]
		public async Task WithoutTheQuest_NoQuestItemIsNeeded()
		{
			var (service, _) = await Harness();

			Assert.False(await service.NeedsQuestItem(CharacterId, StoneItemId));
			Assert.False(await service.NeedsQuestItem(CharacterId, KeyItemId));
		}

		private async Task<(QuestProgressionService Service, RecordingNetworkClient Client)> Harness()
		{
			var (options, path) = TestDb.NewSeededDatabase(CharacterId);
			_databases.Add(path);

			await using (var ctx = new DatabaseContext(options))
			{
				ctx.Items.Add(new Item { Id = StoneItemId, Name = "Sparkling Blue Stone" });
				ctx.Items.Add(new Item { Id = KeyItemId, Name = "Scavenger's Key" });
				ctx.QuestLines.Add(new QuestLine { QuestLineId = 9300 });
				ctx.QuestDefinitions.Add(new QuestDefinition { QuestId = CollectQuestId, QuestLineId = 9300, Name = "Stones", GoalId = CollectGoal });
				ctx.QuestGoalDefinitions.Add(new QuestGoalDefinition
				{
					GoalId = CollectGoal, QuestDefinitionId = CollectQuestId, Sequence = 1, GoalType = QuestGoalType.CollectItem,
					RequiredCount = 7, TrailingRefId = StoneItemId, TrailingCategory = QuestProgress.ItemNameCategory
				});
				ctx.QuestDefinitions.Add(new QuestDefinition { QuestId = LootQuestId, QuestLineId = 9300, Name = "Key", GoalId = LootGoal });
				ctx.QuestGoalDefinitions.Add(new QuestGoalDefinition
				{
					GoalId = LootGoal, QuestDefinitionId = LootQuestId, Sequence = 1, GoalType = QuestGoalType.LootFromNpc,
					RequiredCount = 1, TargetName = "Scavenger Tuut", QuestItemId = KeyItemId
				});
				await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
			}

			var database = new DatabaseRepository(new Factory(options));
			var outbound = new RecordingQuestOutbound();
			var service = new QuestProgressionService(database, outbound, null!, null!, new ChatServerDispatcher(),
				new QuestRewardService(database, outbound, null!, (_, _) => Task.CompletedTask, NullLogger.Instance), new DailyChallengeService(database, NullLogger.Instance),
				null!, NullLogger.Instance);

			return (service, new RecordingNetworkClient(CharacterId));
		}

		private sealed class Factory(DbContextOptions<DatabaseContext> options) : IDbContextFactory<DatabaseContext>
		{
			public DatabaseContext CreateDbContext() => new DatabaseContext(options);
			public Task<DatabaseContext> CreateDbContextAsync(System.Threading.CancellationToken ct = default) => Task.FromResult(new DatabaseContext(options));
		}
	}
}
