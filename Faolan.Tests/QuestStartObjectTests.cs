using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Network.Codecs.Quest;
using Faolan.Core.Network.Server.ChatServer;
using Faolan.Core.Progression;
using Faolan.GameServer.Progression;
using Faolan.GameServer.Quest;
using Faolan.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>The quests a world object starts (<see cref="QuestStartObjectCatalog" />): the use acked, then an announced grant, once.</summary>
	public class QuestStartObjectTests : IDisposable
	{
		private const uint CharacterId = 0x01000001;
		private const uint BloodiedSpear = 1133363430;
		private const uint QuestId = 12409;

		private readonly List<string> _databases = [];

		public void Dispose()
		{
			foreach (var path in _databases)
				TestDb.Delete(path);

			GC.SuppressFinalize(this);
		}

		[Fact]
		public async Task UsingTheObject_AcksThenGrantsAnnounced_AndOnlyOnce()
		{
			var (options, path) = TestDb.NewSeededDatabase(CharacterId);
			_databases.Add(path);
			await using (var ctx = new DatabaseContext(options))
			{
				ctx.QuestLines.Add(new QuestLine { QuestLineId = 9100 });
				ctx.QuestDefinitions.Add(new QuestDefinition { QuestId = QuestId, QuestLineId = 9100, Name = "The Bloodied Spear" });
				await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
			}

			var database = new DatabaseRepository(new Factory(options));
			var outbound = new RecordingQuestOutbound();
			var service = new QuestProgressionService(database, outbound, null!, null!, new ChatServerDispatcher(),
				new QuestRewardService(database, outbound, null!, (_, _) => Task.CompletedTask, NullLogger.Instance), new DailyChallengeService(database, NullLogger.Instance), null!,
				NullLogger.Instance);
			var client = new RecordingNetworkClient(CharacterId);

			Task Acknowledge()
			{
				outbound.Calls.Add("ack");
				return Task.CompletedTask;
			}

			Assert.True(await service.TryStartFromObject(client, BloodiedSpear, Acknowledge));
			Assert.Equal(["ack", "log-list", "full-update announced"], outbound.Calls.GetRange(0, 3));

			outbound.Calls.Clear();
			Assert.False(await service.TryStartFromObject(client, BloodiedSpear, Acknowledge)); // already held
			Assert.False(await service.TryStartFromObject(client, 1, Acknowledge)); // starts nothing
			Assert.Empty(outbound.Calls);
		}

		[Fact]
		public async Task EveryObject_IsInTheSeed_AndItsQuestIsHarvested()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;
			foreach (var (objectId, questId) in QuestStartObjectCatalog.Quests)
			{
				Assert.True(await db.WorldObjects.AnyAsync(o => o.Id == objectId, ct), $"object {objectId}");

				var quest = await db.QuestDefinitions.Include(q => q.Goals).Include(q => q.TextRefs).SingleOrDefaultAsync(q => q.QuestId == questId, ct);
				Assert.True(quest != null, $"quest {questId}");
				Assert.False(string.IsNullOrEmpty(quest.Name), $"quest {questId} has no name");
				Assert.True(quest.Level != 0, $"quest {questId} has no level");
				Assert.True(quest.Goals.Any(g => g.GoalId == quest.GoalId), $"quest {questId} has no row for its goal {quest.GoalId}");
				// Without this the grant falls back to one synthesized goal in place of the quest's own list.
				Assert.True(QuestFullUpdates.CanBuildFullGoalList(quest), $"quest {questId} has goals without their captured texts");
			}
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
