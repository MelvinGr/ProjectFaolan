using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Quest;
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
	// An item an NPC hands over for an answer. Donus gives his shirt (29219) for quest 10591's goal 3703 as the player
	// picks option 8968: DispatchAddItem and the goal's Satisfied in frame 35109 of a 14-16 bear shaman capture, ahead of
	// his reply in frame 35117.
	public class QuestAnswerItemTests : IDisposable
	{
		private const uint CharacterId = 0x01000003;
		private const uint Donus = 9682;
		private const uint GiveShirt = 8968;
		private const uint ShirtsQuest = 10591;
		private const uint Shirt = 29219;

		private readonly string _path = Path.Combine(Path.GetTempPath(), $"faolan-answer-{Guid.NewGuid():N}.db");

		public void Dispose()
		{
			TestDb.Delete(_path);
		}

		[Fact]
		public async Task PickingTheAnswer_HandsOverTheItem_Once()
		{
			var (service, repo, client, _) = await Harness();
			await service.Grant(client, ShirtsQuest, nameof(QuestAnswerItemTests));

			await service.GiveAnswerItems(client, Donus, GiveShirt);
			await service.GiveAnswerItems(client, Donus, GiveShirt);

			Assert.Single(await repo.GetCharacterItems(CharacterId, ContainerKind.Quest), i => i.TemplateId == Shirt);
		}

		[Fact]
		public async Task WithoutTheQuest_TheAnswerGivesNothing()
		{
			var (service, repo, client, _) = await Harness();

			await service.GiveAnswerItems(client, Donus, GiveShirt);

			Assert.DoesNotContain(await repo.GetCharacterItems(CharacterId, ContainerKind.Quest), i => i.TemplateId == Shirt);
		}

		// The Alchemical Tools hand over the cure as they grant the test, and using it on a sailor, who has nothing to say,
		// spends it and completes the quest (a 19-20 necromancer capture, 1077.9-1088.2 s).
		[Fact]
		public async Task TheCure_ComesWithItsQuest_AndIsSpentOnASailor()
		{
			const uint firstTest = 17844, tools = 19423, lastIngredient = 31811, cure = 4501715, sailor = 19219;
			var (service, repo, client, _) = await Harness();
			await service.Grant(client, firstTest, nameof(QuestAnswerItemTests));
			Assert.False(await service.TryUseItemOnNpc(client, "Diseased Sailor", sailor));

			await service.GiveAnswerItems(client, tools, lastIngredient, firstTest);
			Assert.Single(await repo.GetCharacterItems(CharacterId, ContainerKind.Quest), i => i.TemplateId == cure);

			Assert.True(await service.TryUseItemOnNpc(client, "Diseased Sailor", sailor));
			Assert.DoesNotContain(await repo.GetCharacterItems(CharacterId, ContainerKind.Quest), i => i.TemplateId == cure);
			Assert.Contains(await repo.GetCharacterQuests(CharacterId), q => q.QuestId == firstTest && q.State == QuestState.Completed);
		}

		// Retail takes the cure, then closes the quest with QuestIIR 3 and 4 and no QuestGoal, and swaps in the successor: the
		// removals are frames 22277, 23626 and 24618 of the same capture, the closes frames 22289, 23630 and 24642.
		[Theory]
		[InlineData(17844u, 17840u)]
		[InlineData(17845u, 17842u)]
		[InlineData(17847u, 17835u)]
		public async Task UsingTheCure_TakesItAndClosesTheQuest_WithoutAGoalTick(uint test, uint successor)
		{
			const uint tools = 19423, sailor = 19219;
			var (service, repo, client, outbound) = await Harness();
			await service.Grant(client, test, nameof(QuestAnswerItemTests));
			await using (var ctx = new DatabaseContext(TestDb.Options(_path)))
				foreach (var answer in await ctx.ConversationOptionItems.Where(i => i.NpcTemplateId == tools).ToListAsync(TestContext.Current.CancellationToken))
					await service.GiveAnswerItems(client, tools, answer.OptionId, test);
			Assert.NotEmpty(await repo.GetCharacterItems(CharacterId, ContainerKind.Quest));
			outbound.Calls.Clear();
			outbound.QuestBagCount = async () => (await repo.GetCharacterItems(CharacterId, ContainerKind.Quest)).Length;

			Assert.True(await service.TryUseItemOnNpc(client, "Diseased Sailor", sailor));

			Assert.Equal([$"quest {test} state 3, 0 in bag", $"quest {test} state 4, 0 in bag", $"full update {successor}"], outbound.Calls);
		}

		// The bandits hand over the jawbone (22143) while the tiger of the first step still lives: it counts once that step is
		// done, and the quest completes.
		[Fact]
		public async Task AnItemHandedOverBeforeItsStep_CountsWhenTheStepOpens()
		{
			const uint screamingHorror = 10204, bandit = 9010, option = 3075, tiger = 9497;
			var (service, repo, client, _) = await Harness();
			await service.Grant(client, screamingHorror, nameof(QuestAnswerItemTests));

			await service.GiveAnswerItems(client, bandit, option);
			Assert.Contains(await repo.GetCharacterQuests(CharacterId), q => q.QuestId == screamingHorror && q.State == QuestState.Active);

			await service.AdvanceKillGoals(client, tiger, "Xantia's Tiger");
			Assert.Contains(await repo.GetCharacterQuests(CharacterId), q => q.QuestId == screamingHorror && q.State == QuestState.Completed);
		}

		// The bandits' last answer grants the successor (10205) while the tiger still lives. Completing 10204 afterwards must
		// not hand it out again: a player already done with it would be set back.
		[Fact]
		public async Task CompletingAQuest_LeavesASuccessorAlreadyDone_Alone()
		{
			const uint screamingHorror = 10204, successor = 10205, bandit = 9010, option = 3075, tiger = 9497;
			var (service, repo, client, _) = await Harness();
			await service.Grant(client, screamingHorror, nameof(QuestAnswerItemTests));
			await repo.SetCharacterQuest(CharacterId, successor, QuestState.Completed);

			await service.GiveAnswerItems(client, bandit, option);
			await service.AdvanceKillGoals(client, tiger, "Xantia's Tiger");

			var quests = await repo.GetCharacterQuests(CharacterId);
			Assert.Equal(QuestState.Completed, quests.Single(q => q.QuestId == screamingHorror).State);
			Assert.Equal(QuestState.Completed, quests.Single(q => q.QuestId == successor).State);
		}

		// The pending reach goals are cached at the first move: a visit quest accepted after it must drop them.
		[Fact]
		public async Task AcceptingAQuest_ReloadsThePendingReachGoals()
		{
			var (service, _, client, outbound) = await Harness();

			await service.Grant(client, ShirtsQuest, nameof(QuestAnswerItemTests));

			Assert.Equal(1, outbound.Invalidated);
		}

		private async Task<(QuestProgressionService Service, DatabaseRepository Repo, INetworkClient Client, ReachOutbound Outbound)> Harness()
		{
			File.Copy(TestDb.GameDatabase, _path);
			var options = TestDb.Options(_path);
			await using (var ctx = new DatabaseContext(options))
			{
				var ct = TestContext.Current.CancellationToken;
				ctx.Characters.Add(new Character
				{
					Id = CharacterId, Name = "Shirts", Class = ConanClass.Barbarian, Level = 15, Race = Race.Cimmerian, Sex = Sex.Male,
					RealmId = await ctx.Realms.Select(r => r.Id).FirstAsync(ct), AccountId = await ctx.Accounts.Select(a => a.Id).FirstAsync(ct)
				});
				await ctx.SaveChangesAsync(ct);
			}

			var repo = new DatabaseRepository(new Factory(options));
			var outbound = new ReachOutbound();
			var economy = new EconomyOutbound(new ConnectionRegistry(), repo, repo, NullLogger.Instance);
			var service = new QuestProgressionService(repo, outbound, economy, null!, new ChatServerDispatcher(),
				new QuestRewardService(repo, outbound, null!, (_, _) => Task.CompletedTask, NullLogger.Instance), new DailyChallengeService(repo, NullLogger.Instance),
				null!, NullLogger.Instance);
			economy.BindCollectGoals(service.AdvanceCollectGoals);
			return (service, repo, new RecordingNetworkClient(CharacterId), outbound);
		}

		private sealed class ReachOutbound : NoOpQuestOutbound
		{
			public int Invalidated { get; private set; }

			public List<string> Calls { get; } = [];
			public Func<Task<int>> QuestBagCount { get; set; } = () => Task.FromResult(0);

			public override Task SendQuestGoal(INetworkClient client, uint questId, uint goalId, QuestGoalUpdate update, uint openedStep = 2)
			{
				Calls.Add($"goal {goalId} {update}");
				return Task.CompletedTask;
			}

			public override async Task SendQuestIir(INetworkClient client, uint questId, uint state)
			{
				Calls.Add($"quest {questId} state {state}, {await QuestBagCount()} in bag");
			}

			public override Task SendQuestFullUpdate(INetworkClient client, QuestDefinition def, uint? level = null, bool announce = false)
			{
				Calls.Add($"full update {def.QuestId}");
				return Task.CompletedTask;
			}

			public override void InvalidateReachGoals(INetworkClient client) => Invalidated++;
		}

		private sealed class Factory(DbContextOptions<DatabaseContext> options) : IDbContextFactory<DatabaseContext>
		{
			public DatabaseContext CreateDbContext() => new DatabaseContext(options);
			public Task<DatabaseContext> CreateDbContextAsync(System.Threading.CancellationToken ct = default) => Task.FromResult(new DatabaseContext(options));
		}
	}
}
