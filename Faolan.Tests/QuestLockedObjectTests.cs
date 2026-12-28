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
using Faolan.GameServer.Progression;
using Faolan.GameServer.Quest;
using Faolan.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	// An "unlock X" goal keeps its object shut until the player holds the key. Shaped like The Acheronian Gate (12369):
	// loot the key from Saddur, then use the gate. Retail only opens the gate with the key in the quest container
	// (1-10 barbarian capture: key looted at fr16850, gate used at fr17028, object_open + goal 3492 Satisfied at fr17036);
	// opening it without the key reads as the objective done while the credit never comes.
	public class QuestLockedObjectTests : IDisposable
	{
		private const uint CharacterId = 0x01000001;
		private const uint QuestId = 90201;
		private const uint FindKeyGoal = 7134;
		private const uint UnlockGoal = 3492;
		private const uint KeyItemId = 193186;
		private const uint OtherObjectId = 244779243;

		// A world object's id is derived from its map, position and display (IDerivedKey), and the context stamps it
		// on save, so the gate's id is computed rather than pinned.
		private static readonly WorldObject Gate = new() { MapId = Map.TortageBeachId, PositionX = 523.4f, PositionY = 162.6f, PositionZ = 754.7f, Name = "Acheronian Gate" };
		private static readonly uint GateId = Gate.ComputeId();

		private readonly List<string> _databases = [];

		public void Dispose()
		{
			foreach (var path in _databases)
				TestDb.Delete(path);
		}

		[Fact]
		public async Task WithoutTheKey_TheGateIsLockedAndTheUseCreditsNothing()
		{
			var (service, client, outbound) = await Harness(holdsKey: false);

			Assert.True(await service.IsLockedByQuest(CharacterId, GateId));
			await service.AdvanceUseObjectGoals(client, GateId);
			Assert.Empty(outbound.Calls);
		}

		[Fact]
		public async Task WithTheKey_TheGateIsNotLockedAndTheUseSatisfiesTheGoal()
		{
			var (service, client, outbound) = await Harness(holdsKey: true);

			Assert.False(await service.IsLockedByQuest(CharacterId, GateId));
			await service.AdvanceUseObjectGoals(client, GateId);
			Assert.Contains($"goal {UnlockGoal} Satisfied", outbound.Calls);
		}

		// A use that is not the begin phase still credits the goal: the gate opened on such a record with the key in hand
		// and gave nothing, because only the begin phase ever reached the goal.
		[Fact]
		public async Task WithTheKey_AUseThatIsNotTheBeginPhase_StillSatisfiesTheGoal()
		{
			var (service, client, outbound) = await Harness(holdsKey: true);

			await service.AdvanceUseObjectGoals(client, GateId, announceLock: false);
			Assert.Contains($"goal {UnlockGoal} Satisfied", outbound.Calls);
		}

		[Fact]
		public async Task WithoutTheKey_AUseThatIsNotTheBeginPhase_CreditsNothing()
		{
			var (service, client, outbound) = await Harness(holdsKey: false);

			await service.AdvanceUseObjectGoals(client, GateId, announceLock: false);
			Assert.Empty(outbound.Calls);
		}

		[Fact]
		public async Task AnObjectNoGoalIsAbout_IsNeverLocked()
		{
			var (service, _, _) = await Harness(holdsKey: false);

			Assert.False(await service.IsLockedByQuest(CharacterId, OtherObjectId));
		}

		// "Free Stygian Soldiers" (12827, goal 4399) counts three cages of one kind: each counts once, in any order, and a
		// use before its turn does not spend the object (a level 40-41 barbarian capture, frames of 3536-3548 s).
		[Fact]
		public async Task AGoalCountingSeveralObjects_TakesEachOfThatKindOnce()
		{
			const uint cageKind = 3504358;
			var cages = new[] { 386f, 356f, 388f }.Select(x => new WorldObject { MapId = Map.TortageBeachId, PositionX = x, Name = "Slave Cage", DisplayId = cageKind, DisplayKind = (InnerElementKind)2 }).ToArray();
			foreach (var cage in cages)
				cage.Id = cage.ComputeId();
			var other = new WorldObject { MapId = Map.TortageBeachId, PositionX = 420f, Name = "Crate", DisplayId = 77, DisplayKind = (InnerElementKind)2 };
			var (service, client, outbound) = await Harness(holdsKey: true, (ctx, goal) =>
			{
				ctx.WorldObjects.AddRange(cages);
				other.Id = other.ComputeId();
				ctx.WorldObjects.Add(other);
				goal.MapId = Map.TortageBeachId;
				goal.RequiredCount = 3;
				goal.TargetWorldObjectId = cages[0].ComputeId();
			});

			await service.AdvanceUseObjectGoals(client, cages[2].ComputeId());
			await service.AdvanceUseObjectGoals(client, cages[2].ComputeId());
			await service.AdvanceUseObjectGoals(client, other.ComputeId());
			await service.AdvanceUseObjectGoals(client, cages[0].ComputeId());
			Assert.DoesNotContain($"goal {UnlockGoal} Satisfied", outbound.Calls);

			await service.AdvanceUseObjectGoals(client, cages[1].ComputeId());
			Assert.Contains($"goal {UnlockGoal} Satisfied", outbound.Calls);
		}

		private async Task<(QuestProgressionService Service, INetworkClient Client, RecordingQuestOutbound Outbound)> Harness(bool holdsKey,
			Action<DatabaseContext, QuestGoalDefinition>? shape = null)
		{
			var (options, path) = TestDb.NewSeededDatabase(CharacterId);
			_databases.Add(path);

			await using (var ctx = new DatabaseContext(options))
			{
				ctx.Items.Add(new Item { Id = KeyItemId, Name = "Acheronian Gate Key" });
				ctx.WorldObjects.Add(new WorldObject { MapId = Gate.MapId, PositionX = Gate.PositionX, PositionY = Gate.PositionY, PositionZ = Gate.PositionZ, Name = Gate.Name });
				ctx.QuestLines.Add(new QuestLine { QuestLineId = 9200 });
				ctx.QuestDefinitions.Add(new QuestDefinition { QuestId = QuestId, QuestLineId = 9200, Name = "The gate", GoalId = FindKeyGoal });
				ctx.QuestGoalDefinitions.Add(new QuestGoalDefinition
				{
					GoalId = FindKeyGoal, QuestDefinitionId = QuestId, Sequence = 1, GoalType = QuestGoalType.LootFromNpc,
					RequiredCount = 1, TargetName = "Saddur", QuestItemId = KeyItemId
				});
				var unlock = new QuestGoalDefinition
				{
					GoalId = UnlockGoal, QuestDefinitionId = QuestId, Sequence = 2, GoalType = QuestGoalType.UseWorldObject,
					RequiredCount = 1, QuestItemId = KeyItemId, TargetWorldObjectId = GateId
				};
				shape?.Invoke(ctx, unlock);
				ctx.QuestGoalDefinitions.Add(unlock);
				if (holdsKey)
					ctx.ItemInstances.Add(new ItemInstance { OwnerCharacterId = CharacterId, Container = ContainerKind.Quest, Slot = 0, TemplateId = KeyItemId });
				await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
			}

			var database = new DatabaseRepository(new Factory(options));
			var outbound = new RecordingQuestOutbound();
			var service = new QuestProgressionService(database, outbound, null!, null!, new ChatServerDispatcher(),
				new QuestRewardService(database, outbound, null!, (_, _) => Task.CompletedTask, NullLogger.Instance), new DailyChallengeService(database, NullLogger.Instance),
				null!, NullLogger.Instance);

			var client = new RecordingNetworkClient(CharacterId);
			await service.Grant(client, QuestId, nameof(QuestLockedObjectTests));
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
