using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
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
	// One talk hands the NPC everything the current phase owes him. "A New Value" (14030) has three Phase 1 goals on
	// the Blacksmith, one per stall item, and retail satisfies all three in one burst before the quest completes
	// (a level 1-10 barbarian capture, frames 46679-46830). A later phase still waits for a talk of its own.
	public class QuestHandInTests : IDisposable
	{
		private const uint CharacterId = 0x01000001;
		private const uint QuestId = 90102;
		private const string Recipient = "Blacksmith";

		private readonly List<string> _databases = [];

		public void Dispose()
		{
			foreach (var path in _databases)
				TestDb.Delete(path);
		}

		[Fact]
		public async Task OneTalk_SatisfiesEveryGoalOfThePhase_ThenCompletes()
		{
			var (service, client, outbound) = await Harness((6509, 1), (6516, 1), (6517, 1));

			await service.AdvanceTalkGoals(client, Recipient);

			Assert.Equal([
				"goal 6509 Satisfied",
				"goal 6516 Satisfied",
				"goal 6517 Satisfied",
				$"quest state {QuestCodec.StateActive}",
				$"quest state {QuestCodec.StateCompleted}"
			], outbound.Calls);
		}

		// "The Barmaid" shape: Tina twice, in two phases. The first talk solves only the first phase.
		[Fact]
		public async Task ALaterPhase_WaitsForItsOwnTalk()
		{
			var (service, client, outbound) = await Harness((400, 1), (7363, 2));

			await service.AdvanceTalkGoals(client, Recipient);

			Assert.DoesNotContain("goal 7363 Satisfied", outbound.Calls);
			Assert.Contains("goal 400 Satisfied", outbound.Calls);
		}

		// An NPC who takes hand-ins through the trade window keeps its deliveries for the window: the greeting must not
		// take the goods, which retail only does on KnubotFinishTrade.
		[Fact]
		public async Task AGreetingThatLeavesDeliveries_TakesNothing()
		{
			var (service, client, outbound) = await Harness(delivery: true, (6509, 1), (6516, 1), (6517, 1));

			await service.AdvanceTalkGoals(client, Recipient, includeDeliveries: false);

			Assert.Empty(outbound.Calls);
		}

		// "The Barmaid" again, as Tina's own dialogue finishes it: the answer "Then I'll see you tonight. (Night)" grants its
		// successor (10915), and that answer - not a greeting - asks her about Nadini (a 1-10 barbarian capture, frame
		// 32587). A greeting that knows her dialogue grants the successor leaves the goal for that answer. (The letter,
		// goal 400, is a hand-in and stays with the trade window.)
		[Fact]
		public async Task AGoalTheDialogueFinishes_WaitsForTheAnswerThatGrantsTheSuccessor()
		{
			_next = SuccessorId;
			var (service, client, outbound) = await Harness((7363, 1));

			await service.AdvanceTalkGoals(client, Recipient, grantedHere: new HashSet<uint> { SuccessorId });
			Assert.Empty(outbound.Calls);

			await service.AdvanceTalkGoals(client, Recipient, finishing: SuccessorId);
			Assert.Equal(["goal 7363 Satisfied", $"quest state {QuestCodec.StateActive}", $"quest state {QuestCodec.StateCompleted}"], outbound.Calls.GetRange(0, 3));
		}

		// Only the quest the answer succeeds advances on it.
		[Fact]
		public async Task AnAnswerGrantingSomethingElse_FinishesNothing()
		{
			_next = SuccessorId;
			var (service, client, outbound) = await Harness((7363, 1));

			await service.AdvanceTalkGoals(client, Recipient, finishing: SuccessorId + 1);

			Assert.Empty(outbound.Calls);
		}

		// The Quarry's hand-in: Turach takes the stonebricks through the trade window, and every capture reaches it holding
		// them (a level 1-10 barbarian capture, frames 30830-30858). A player without the goods owes a delivery they
		// cannot make, so neither the "[HAS WAGON]" option nor its hand-in is served.
		[Fact]
		public async Task ADeliveryWithoutTheGoods_CannotBePaid()
		{
			var (service, client, _) = await Harness(delivery: true, (3497, 1));

			Assert.True(await service.OwesUnpayableDelivery(client.Session.Character, Recipient));
		}

		[Fact]
		public async Task ADeliveryWithTheGoodsInTheBag_CanBePaid()
		{
			_holdsDeliveryItem = true;
			var (service, client, _) = await Harness(delivery: true, (3497, 1));

			Assert.False(await service.OwesUnpayableDelivery(client.Session.Character, Recipient));
		}

		// Nothing owed to this NPC at all: an ordinary talk is not a hand-in the player has to pay.
		[Fact]
		public async Task AQuestWithNoDelivery_OwesNothing()
		{
			var (service, client, _) = await Harness((400, 1));

			Assert.False(await service.OwesUnpayableDelivery(client.Session.Character, Recipient));
		}

		private const uint SuccessorId = 90103;
		private uint? _next;
		private bool _holdsDeliveryItem;

		private Task<(QuestProgressionService Service, INetworkClient Client, RecordingQuestOutbound Outbound)> Harness(params (uint GoalId, uint Phase)[] goals)
		{
			return Harness(false, goals);
		}

		private async Task<(QuestProgressionService Service, INetworkClient Client, RecordingQuestOutbound Outbound)> Harness(bool delivery, params (uint GoalId, uint Phase)[] goals)
		{
			var (options, path) = TestDb.NewSeededDatabase(CharacterId);
			_databases.Add(path);

			await using (var ctx = new DatabaseContext(options))
			{
				ctx.QuestLines.Add(new QuestLine { QuestLineId = 9101 });
				ctx.QuestDefinitions.Add(new QuestDefinition { QuestId = QuestId, QuestLineId = 9101, Name = "Hand-in", GoalId = goals[0].GoalId, NextQuestId = _next });
				if (_next is { } next)
					ctx.QuestDefinitions.Add(new QuestDefinition { QuestId = next, QuestLineId = 9101, Name = "Successor" });
				var sequence = 1u;
				foreach (var (goalId, phase) in goals)
					ctx.QuestGoalDefinitions.Add(new QuestGoalDefinition
					{
						GoalId = goalId, QuestDefinitionId = QuestId, Sequence = sequence++, Phase = phase, GoalType = QuestGoalType.TalkToNpc,
						RequiredCount = 1, TargetName = Recipient,
						// The captured Deliver shape: "deliver the item to the NPC" (QuestProgress.IsDelivery).
						Separator = delivery ? (uint)QuestGoalKind.Deliver : 0, TrailingCategory = delivery ? QuestProgress.ItemNameCategory : 0,
						TrailingRefId = delivery ? 784930 + goalId : 0
					});
				await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
			}

			var database = new DatabaseRepository(new Factory(options));
			var outbound = new RecordingQuestOutbound();
			var service = new QuestProgressionService(database, outbound, null!, null!, new ChatServerDispatcher(),
				new QuestRewardService(database, outbound, null!, (_, _) => Task.CompletedTask, NullLogger.Instance), new DailyChallengeService(database, NullLogger.Instance),
				null!, NullLogger.Instance);

			var client = new RecordingNetworkClient(CharacterId);
			if (delivery)
			{
				// Held Active directly: a grant hands the delivery items over, which needs the economy this harness omits.
				await using var ctx = new DatabaseContext(options);
				ctx.CharacterQuests.Add(new CharacterQuest { CharacterId = CharacterId, QuestId = QuestId, State = QuestState.Active, GoalRequired = 1, GoalTargetName = Recipient });
				if (_holdsDeliveryItem)
					foreach (var (goalId, _) in goals)
					{
						ctx.Items.Add(new Item { Id = 784930 + goalId, Name = "Delivery", MaxStackSize = 1 });
						ctx.ItemInstances.Add(new ItemInstance { OwnerCharacterId = CharacterId, Container = ContainerKind.Quest, Slot = (int)goalId % 30, TemplateId = 784930 + goalId, Count = 1 });
					}

				await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
			}
			else
				await service.Grant(client, QuestId, nameof(QuestHandInTests));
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
