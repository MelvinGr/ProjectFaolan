using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Quest;
using Faolan.Core.Network.Server.ChatServer;
using Faolan.GameServer.Progression;
using Faolan.GameServer.Quest;
using Faolan.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	// Retail closes a quest on the kill that meets its last objective, successor or not: "Destroying the Defilers" (12057)
	// asks for nine Vanir Polluters (the primary goal) and one Vanir Master Polluter, and its capture sends QuestIIR
	// completed in the last kill's own burst. And a goal that names a creature category counts every member of it.
	public class QuestKillCompletionTests : IDisposable
	{
		private const uint CharacterId = 0x01000001;
		private const uint QuestId = 90201;
		private const uint CategoryQuestId = 90202;
		private const uint Polluter = 9036, MasterPolluter = 9541, Watchman = 9066, Sentry = 9067;
		private const uint VanirGuards = 121264;

		private readonly List<string> _databases = [];

		public void Dispose()
		{
			foreach (var path in _databases)
				TestDb.Delete(path);
		}

		[Theory]
		[InlineData(true)]
		[InlineData(false)]
		public async Task TheLastKill_CompletesTheQuest_WhicheverGoalItWas(bool masterLast)
		{
			var (service, client, database) = await Harness();

			if (!masterLast)
				await service.AdvanceKillGoals(client, MasterPolluter, "Vanir Master Polluter");
			for (var i = 0; i < 3; i++)
				await service.AdvanceKillGoals(client, Polluter, "Vanir Polluter");
			if (masterLast)
				await service.AdvanceKillGoals(client, MasterPolluter, "Vanir Master Polluter");

			var held = (await database.GetCharacterQuests(CharacterId)).Single(q => q.QuestId == QuestId);
			Assert.Equal(QuestState.Completed, held.State);
		}

		[Fact]
		public async Task ACategoryGoal_CountsItsMembers_AndNothingElse()
		{
			var (service, client, database) = await Harness();
			await service.Grant(client, CategoryQuestId, nameof(QuestKillCompletionTests));

			await service.AdvanceKillGoals(client, Polluter, "Vanir Polluter"); // a Vanir, but no member
			await service.AdvanceKillGoals(client, Watchman, "Vanir Watchman");
			Assert.Equal(1u, (await Held()).GoalProgress);

			await service.AdvanceKillGoals(client, Sentry, "Vanir Sentry");
			Assert.Equal(QuestState.Completed, (await Held()).State);

			async Task<CharacterQuest> Held() => (await database.GetCharacterQuests(CharacterId)).Single(q => q.QuestId == CategoryQuestId);
		}

		private async Task<(QuestProgressionService Service, RecordingNetworkClient Client, DatabaseRepository Database)> Harness()
		{
			var (options, path) = TestDb.NewSeededDatabase(CharacterId);
			_databases.Add(path);

			await using (var ctx = new DatabaseContext(options))
			{
				ctx.QuestLines.Add(new QuestLine { QuestLineId = 9201 });
				ctx.QuestDefinitions.Add(new QuestDefinition { QuestId = QuestId, QuestLineId = 9201, Name = "Destroying the Defilers", GoalId = 2949 });
				ctx.QuestGoalDefinitions.Add(new QuestGoalDefinition
				{
					GoalId = 2949, QuestDefinitionId = QuestId, Sequence = 1, Phase = 1, GoalType = QuestGoalType.Kill, RequiredCount = 3, TargetName = "Vanir Polluter",
					TrailingRefId = Polluter
				});
				ctx.QuestGoalDefinitions.Add(new QuestGoalDefinition
				{
					GoalId = 3542, QuestDefinitionId = QuestId, Sequence = 2, Phase = 1, GoalType = QuestGoalType.Kill, RequiredCount = 1,
					TargetName = "Vanir Master Polluter", TrailingRefId = MasterPolluter
				});
				ctx.QuestDefinitions.Add(new QuestDefinition { QuestId = CategoryQuestId, QuestLineId = 9201, Name = "Invasion and Destruction", GoalId = 2981 });
				ctx.QuestGoalDefinitions.Add(new QuestGoalDefinition
				{
					GoalId = 2981, QuestDefinitionId = CategoryQuestId, Sequence = 1, Phase = 1, GoalType = QuestGoalType.Kill, RequiredCount = 2,
					TrailingCategory = QuestProgress.CreatureCategoryNameCategory, TrailingRefId = VanirGuards
				});
				foreach (var (id, name) in new[] { (Watchman, "Vanir Watchman"), (Sentry, "Vanir Sentry") })
				{
					ctx.NpcTemplates.Add(new NpcTemplate { TemplateId = id, Name = name });
					ctx.KillCategoryMembers.Add(new KillCategoryMember { CategoryId = VanirGuards, NpcTemplateId = id, Kills = 6 });
				}

				await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
			}

			var database = new DatabaseRepository(new TestDb.ContextFactory(options));
			var outbound = new RecordingQuestOutbound();
			var service = new QuestProgressionService(database, outbound, new NoOpEconomyOutbound(), null!, new ChatServerDispatcher(),
				new QuestRewardService(database, outbound, new NoOpEconomyOutbound(), (_, _) => Task.CompletedTask, NullLogger.Instance),
				new DailyChallengeService(database, NullLogger.Instance), null!, NullLogger.Instance);

			var client = new RecordingNetworkClient(CharacterId);
			await service.Grant(client, QuestId, nameof(QuestKillCompletionTests));
			return (service, client, database);
		}
	}
}
