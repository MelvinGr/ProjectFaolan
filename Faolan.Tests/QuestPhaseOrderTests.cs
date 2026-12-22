using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Quest;
using Faolan.Core.Network.Server.ChatServer;
using Faolan.GameServer.Progression;
using Faolan.GameServer.Quest;
using Faolan.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	// A quest is played phase by phase. "Kill the wolf, then report to the giver" must not let the report come first:
	// the talk would solve the last goal early, and the kill would then complete the quest in the field with no turn-in.
	public class QuestPhaseOrderTests : IDisposable
	{
		private const uint CharacterId = 0x01000001;
		private const uint QuestId = 90202;
		private const uint KillGoal = 9301;
		private const uint ReportGoal = 9302;
		private const string Giver = "Giver";
		private const string Wolf = "Wolf";

		private readonly List<string> _databases = [];

		public void Dispose()
		{
			foreach (var path in _databases)
				TestDb.Delete(path);
		}

		[Fact]
		public async Task TheReport_WaitsForTheKill()
		{
			var (service, client, outbound) = await Harness(killPhase: 1, reportPhase: 2);

			await service.AdvanceTalkGoals(client, Giver);
			Assert.Empty(outbound.Calls);

			await service.AdvanceKillGoals(client, null, Wolf);
			Assert.Contains($"goal {KillGoal} Satisfied", outbound.Calls);
			Assert.DoesNotContain($"quest state {QuestCodec.StateCompleted}", outbound.Calls);

			outbound.Calls.Clear();
			await service.AdvanceTalkGoals(client, Giver);
			Assert.Contains($"goal {ReportGoal} Satisfied", outbound.Calls);
			Assert.Contains($"quest state {QuestCodec.StateCompleted}", outbound.Calls);
		}

		// Goals of one phase are parallel: either may come first.
		[Fact]
		public async Task GoalsOfOnePhase_AreOpenTogether()
		{
			var (service, client, outbound) = await Harness(killPhase: 1, reportPhase: 1);

			await service.AdvanceTalkGoals(client, Giver);

			Assert.Contains($"goal {ReportGoal} Satisfied", outbound.Calls);
		}

		[Theory]
		[InlineData(0u, 2u, 0u, true)] // an unordered goal is always open
		[InlineData(2u, 1u, 0u, false)] // phase 2 waits for phase 1
		[InlineData(2u, 1u, 1u, true)] // and opens once it is done
		[InlineData(1u, 1u, 0u, true)] // the same phase never waits for itself
		public void PhaseOpen_WaitsForEveryEarlierPhase(uint goalPhase, uint otherPhase, uint otherProgress, bool open)
		{
			var goal = new QuestGoalDefinition { GoalId = 1, Phase = goalPhase, RequiredCount = 1 };
			var other = new QuestGoalDefinition { GoalId = 2, Phase = otherPhase, RequiredCount = 1 };

			Assert.Equal(open, QuestProgress.PhaseOpen([goal, other], goal, g => g.GoalId == 2 ? otherProgress : 0));
		}

		[Fact]
		public void APartialGoal_HoldsNothingBack()
		{
			var goal = new QuestGoalDefinition { GoalId = 1, Phase = 2, RequiredCount = 1 };
			var partial = new QuestGoalDefinition { GoalId = 2, Phase = 1, RequiredCount = 1, Partial = true };

			Assert.True(QuestProgress.PhaseOpen([goal, partial], goal, _ => 0));
		}

		private async Task<(QuestProgressionService Service, INetworkClient Client, RecordingQuestOutbound Outbound)> Harness(uint killPhase, uint reportPhase)
		{
			var (options, path) = TestDb.NewSeededDatabase(CharacterId);
			_databases.Add(path);

			await using (var ctx = new DatabaseContext(options))
			{
				ctx.QuestLines.Add(new QuestLine { QuestLineId = 9201 });
				ctx.QuestDefinitions.Add(new QuestDefinition { QuestId = QuestId, QuestLineId = 9201, Name = "Kill and report", GoalId = KillGoal });
				ctx.QuestGoalDefinitions.Add(new QuestGoalDefinition
				{
					GoalId = KillGoal, QuestDefinitionId = QuestId, Sequence = 1, Phase = killPhase, GoalType = QuestGoalType.Kill, RequiredCount = 1, TargetName = Wolf
				});
				ctx.QuestGoalDefinitions.Add(new QuestGoalDefinition
				{
					GoalId = ReportGoal, QuestDefinitionId = QuestId, Sequence = 2, Phase = reportPhase, GoalType = QuestGoalType.TalkToNpc, RequiredCount = 1,
					TargetName = Giver
				});
				await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
			}

			var database = new DatabaseRepository(new Factory(options));
			var outbound = new RecordingQuestOutbound();
			var service = new QuestProgressionService(database, outbound, null!, null!, new ChatServerDispatcher(),
				new QuestRewardService(database, outbound, null!, (_, _) => Task.CompletedTask, NullLogger.Instance), new DailyChallengeService(database, NullLogger.Instance),
				null!, NullLogger.Instance);

			var client = new RecordingNetworkClient(CharacterId);
			await service.Grant(client, QuestId, nameof(QuestPhaseOrderTests));
			outbound.Calls.Clear();
			return (service, client, outbound);
		}

		private sealed class Factory(DbContextOptions<DatabaseContext> options) : IDbContextFactory<DatabaseContext>
		{
			public DatabaseContext CreateDbContext() => new DatabaseContext(options);
			public Task<DatabaseContext> CreateDbContextAsync(System.Threading.CancellationToken ct = default) => Task.FromResult(new DatabaseContext(options));
		}
	}
}
