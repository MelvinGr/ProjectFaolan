using System;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Network.Server.ChatServer;
using Faolan.GameServer.Progression;
using Faolan.GameServer.Quest;
using Faolan.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>A quest whose steps all use one object, as "A Fiendish Creation" (15017) does with the Altar of Havoc.</summary>
	public class QuestObjectStepTests : IDisposable
	{
		private const uint CharacterId = 0x01000001;
		private const uint QuestId = 15017;
		private const uint Altar = 1472822;
		private const uint LeftArm = 3819937;

		private string? _path;

		public void Dispose()
		{
			if (_path != null)
				TestDb.Delete(_path);
			GC.SuppressFinalize(this);
		}

		[Fact]
		public async Task EachUse_ClosesTheNextStep_AndTheStepsMissingItemIsNeeded()
		{
			var service = await Service(new RecordingQuestOutbound(), out var outbound, leftArmOnSecondStep: true);
			var client = new RecordingNetworkClient(CharacterId);

			Assert.True(await service.NeedsQuestItem(CharacterId, LeftArm)); // no collect goal asks for it, the altar does
			Assert.False(await service.NeedsQuestItem(CharacterId, 1));

			await service.AdvanceUseObjectGoals(client, Altar);
			Assert.Equal(["goal 1 Satisfied", "goal 1 Advanced"], outbound.Calls);

			outbound.Calls.Clear();
			await service.AdvanceUseObjectGoals(client, Altar); // the second step's arm is not in hand
			Assert.Empty(outbound.Calls);
			Assert.True(await service.IsLockedByQuest(CharacterId, Altar));
		}

		[Fact]
		public async Task TheSecondUse_MovesOnFromAFinishedStep()
		{
			var service = await Service(new RecordingQuestOutbound(), out var outbound, leftArmOnSecondStep: false);
			var client = new RecordingNetworkClient(CharacterId);

			await service.AdvanceUseObjectGoals(client, Altar);
			await service.AdvanceUseObjectGoals(client, Altar);
			Assert.Equal(["goal 1 Satisfied", "goal 1 Advanced", "goal 2 Satisfied", "goal 2 Advanced"], outbound.Calls);
		}

		private Task<QuestProgressionService> Service(RecordingQuestOutbound recording, out RecordingQuestOutbound outbound, bool leftArmOnSecondStep)
		{
			outbound = recording;
			return Create(recording, leftArmOnSecondStep);
		}

		private async Task<QuestProgressionService> Create(RecordingQuestOutbound outbound, bool leftArmOnSecondStep)
		{
			var (options, path) = TestDb.NewSeededDatabase(CharacterId);
			_path = path;
			await using (var ctx = new DatabaseContext(options))
			{
				// The altar and the arm are not in the test database; the switch lasts as long as this connection stays open.
				await ctx.Database.OpenConnectionAsync(TestContext.Current.CancellationToken);
				await ctx.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys=OFF", TestContext.Current.CancellationToken);
				ctx.QuestLines.Add(new QuestLine { QuestLineId = 9100 });
				var quest = new QuestDefinition { QuestId = QuestId, QuestLineId = 9100, Name = "A Fiendish Creation", GoalId = 1, Goals = [] };
				for (uint step = 1; step <= 3; step++)
				{
					quest.Goals.Add(new QuestGoalDefinition
					{
						GoalId = step, QuestDefinitionId = QuestId, Name = $"Part {step}", Phase = step, Sequence = step, RequiredCount = 1, GoalType = QuestGoalType.UseWorldObject,
						TargetWorldObjectId = Altar, QuestItemId = step == 2 && leftArmOnSecondStep ? LeftArm : null
					});
				}

				ctx.QuestDefinitions.Add(quest);
				ctx.CharacterQuests.Add(new CharacterQuest { CharacterId = CharacterId, QuestId = QuestId, State = QuestState.Active, GoalRequired = 1 });
				await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
			}

			var database = new DatabaseRepository(new Factory(options));
			return new QuestProgressionService(database, outbound, null!, null!, new ChatServerDispatcher(),
				new QuestRewardService(database, outbound, null!, (_, _) => Task.CompletedTask, NullLogger.Instance), new DailyChallengeService(database, NullLogger.Instance), null!,
				NullLogger.Instance);
		}

		private sealed class Factory(DbContextOptions<DatabaseContext> options) : IDbContextFactory<DatabaseContext>
		{
			public DatabaseContext CreateDbContext()
			{
				return new DatabaseContext(options);
			}
		}
	}
}
