using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network;
using Faolan.Core.Network.Server.ChatServer;
using Faolan.GameServer.Economy;
using Faolan.GameServer.Progression;
using Faolan.GameServer.Quest;
using Faolan.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	// What a quest takes from the quest bag when it is done. "Free Casilda" (5745) spends the Scavenger's Key that an
	// earlier quest looted: retail removes it in the burst that frees her (a level 1-10 barbarian capture, packets 5746
	// and 5756). And a quest whose primary goal is full but whose hand-in is still open is not done: greeting the giver
	// must not complete it, or the hand-in that takes the items never runs (12371's bricks, delivered to Turach).
	public class QuestSpentItemTests : IDisposable
	{
		private const uint CharacterId = 0x01000002;
		private const uint QuestId = 90103;
		private const uint Key = 319224; // Scavenger's Key
		private const uint Brick = 193400; // Quarry Stonebrick

		private readonly List<string> _databases = [];

		public void Dispose()
		{
			foreach (var path in _databases)
				TestDb.Delete(path);
		}

		[Fact]
		public async Task AGoalThatSpendsAnItem_TakesItFromTheQuestBag()
		{
			var (service, repo, client) = await Harness(
				[new QuestGoalDefinition { GoalId = 905745, Phase = 1, GoalType = QuestGoalType.TalkToNpc, RequiredCount = 1, TargetName = "Casilda", SpentItemId = Key }],
				[(Key, 0, 1u)], primaryProgress: 0);

			await service.AdvanceTalkGoals(client, "Casilda");

			Assert.DoesNotContain(await repo.GetCharacterItems(CharacterId, ContainerKind.Quest), i => i.TemplateId == Key);
			Assert.Contains(await repo.GetCharacterQuests(CharacterId), q => q.QuestId == QuestId && q.State == QuestState.Completed);
		}

		[Fact]
		public async Task AFullPrimaryGoal_WithAnOpenHandIn_IsNotComplete()
		{
			var (service, _, _) = await Harness(
			[
				new QuestGoalDefinition { GoalId = 903495, Phase = 1, GoalType = QuestGoalType.CollectItem, RequiredCount = 3, TrailingRefId = Brick },
				new QuestGoalDefinition
				{
					GoalId = 903497, Phase = 2, GoalType = QuestGoalType.TalkToNpc, RequiredCount = 3, TargetName = "Turach", Separator = (uint)QuestGoalKind.Deliver,
					TrailingCategory = Core.Network.Codecs.Quest.QuestProgress.ItemNameCategory, TrailingRefId = Brick
				}
			], [(Brick, 1, 3u)], primaryProgress: 3);

			Assert.False(await service.EveryGoalComplete(CharacterId, QuestId));
		}

		private async Task<(QuestProgressionService Service, DatabaseRepository Repo, INetworkClient Client)> Harness(QuestGoalDefinition[] goals,
			(uint Template, int Slot, uint Count)[] questBag, uint primaryProgress)
		{
			// The game database, for the item rows the quest bag and SpentItemId point at.
			var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"faolan-spent-{Guid.NewGuid():N}.db");
			System.IO.File.Copy(TestDb.GameDatabase, path);
			_databases.Add(path);
			var options = TestDb.Options(path);

			await using (var ctx = new DatabaseContext(options))
			{
				var realm = await ctx.Realms.Select(r => r.Id).FirstAsync(TestContext.Current.CancellationToken);
				var account = await ctx.Accounts.Select(a => a.Id).FirstAsync(TestContext.Current.CancellationToken);
				ctx.Characters.Add(new Character
				{
					Id = CharacterId, Name = "Freer", Class = ConanClass.Barbarian, Level = 5, Race = Race.Cimmerian, Sex = Sex.Male, RealmId = realm, AccountId = account
				});
				ctx.QuestLines.Add(new QuestLine { QuestLineId = 9102 });
				ctx.QuestDefinitions.Add(new QuestDefinition { QuestId = QuestId, QuestLineId = 9102, Name = "Spent", GoalId = goals[0].GoalId });
				var sequence = 1u;
				foreach (var goal in goals)
				{
					goal.QuestDefinitionId = QuestId;
					goal.Sequence = sequence++;
					ctx.QuestGoalDefinitions.Add(goal);
				}

				foreach (var (template, slot, count) in questBag)
					ctx.ItemInstances.Add(new ItemInstance { OwnerCharacterId = CharacterId, Container = ContainerKind.Quest, Slot = slot, TemplateId = template, Count = count });

				ctx.CharacterQuests.Add(new CharacterQuest
				{
					CharacterId = CharacterId, QuestId = QuestId, State = QuestState.Active, GoalProgress = primaryProgress, GoalRequired = goals[0].RequiredCount,
					GoalTargetName = goals[0].TargetName
				});
				await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
			}

			var repo = new DatabaseRepository(new Factory(options));
			var outbound = new RecordingQuestOutbound();
			var economy = new EconomyOutbound(new ConnectionRegistry(), repo, repo, NullLogger.Instance);
			economy.BindCollectGoals((_, _, _) => Task.CompletedTask);
			var service = new QuestProgressionService(repo, outbound, economy, null!, new ChatServerDispatcher(),
				new QuestRewardService(repo, outbound, null!, (_, _) => Task.CompletedTask, NullLogger.Instance), new DailyChallengeService(repo, NullLogger.Instance),
				null!, NullLogger.Instance);

			return (service, repo, new RecordingNetworkClient(CharacterId));
		}

		private sealed class Factory(DbContextOptions<DatabaseContext> options) : IDbContextFactory<DatabaseContext>
		{
			public DatabaseContext CreateDbContext() => new DatabaseContext(options);
			public Task<DatabaseContext> CreateDbContextAsync(System.Threading.CancellationToken ct = default) => Task.FromResult(new DatabaseContext(options));
		}
	}
}
