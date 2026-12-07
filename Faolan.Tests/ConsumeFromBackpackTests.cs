using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Economy;
using Faolan.GameServer.Economy;
using Faolan.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	// Using a consumable uses up one of its stack, not the stack. Retail answers a use that leaves some with one
	// DispatchSetItemStat StackSize carrying what is left, and the use that takes the last one with StackSize 0 and a
	// DispatchRemoveItem; no container push follows either.
	public class ConsumeFromBackpackTests
	{
		private const uint CharacterId = 7;
		private const uint FoodTemplate = 4243;
		private const int Slot = 3;

		[Fact]
		public async Task UsingOneOfAStack_LeavesTheRest()
		{
			await WithStack(5, async (economy, repo, client) =>
			{
				Assert.True(await economy.ConsumeFromBackpack(client, Slot));

				Assert.Equal(4u, (await repo.GetCharacterItemSlot(CharacterId, ContainerKind.Bag, Slot))?.Count);
				var sent = Assert.Single(client.Sent);
				Assert.True(Contains(sent, SetItemStatCodec.Build(SetItemStats.StackSize(ContainerKind.Bag, CharacterId, Slot, 4))));
			});
		}

		[Fact]
		public async Task UsingTheLastOne_EmptiesTheCell()
		{
			await WithStack(1, async (economy, repo, client) =>
			{
				Assert.True(await economy.ConsumeFromBackpack(client, Slot));

				Assert.Null(await repo.GetCharacterItemSlot(CharacterId, ContainerKind.Bag, Slot));
				Assert.Equal(2, client.Sent.Count);
				Assert.True(Contains(client.Sent[0], SetItemStatCodec.Build(SetItemStats.StackSize(ContainerKind.Bag, CharacterId, Slot, 0))));
				Assert.True(Contains(client.Sent[1], RemoveItemCodec.Build(new RemoveItem(ContainerKind.Bag, CharacterId, Slot))));
			});
		}

		[Fact]
		public async Task AnEmptyCell_SendsNothing()
		{
			await WithStack(5, async (economy, _, client) =>
			{
				Assert.False(await economy.ConsumeFromBackpack(client, Slot + 1));
				Assert.Empty(client.Sent);
			});
		}

		private static bool Contains(byte[] frame, byte[] body)
		{
			return frame.AsSpan().IndexOf(body) >= 0;
		}

		private static async Task WithStack(uint count, Func<EconomyOutbound, DatabaseRepository, RecordingNetworkClient, Task> assert)
		{
			var path = Path.Combine(Path.GetTempPath(), $"faolan-consume-{Guid.NewGuid():N}.db");
			File.Copy(TestDb.GameDatabase, path);
			try
			{
				var options = TestDb.Options(path);
				await using (var ctx = new DatabaseContext(options))
				{
					var realm = await ctx.Realms.Select(r => r.Id).FirstAsync(TestContext.Current.CancellationToken);
					var account = await ctx.Accounts.Select(a => a.Id).FirstAsync(TestContext.Current.CancellationToken);
					ctx.Characters.Add(new Character
					{
						Id = CharacterId, Name = "Eater", Class = ConanClass.Barbarian, Level = 5, Race = Race.Cimmerian,
						Sex = Sex.Male, RealmId = realm, AccountId = account
					});

					if (!await ctx.Items.AnyAsync(i => i.Id == FoodTemplate, TestContext.Current.CancellationToken))
						ctx.Items.Add(new Item { Id = FoodTemplate, Name = "Rat-in-a-trap", MaxStackSize = 20 });

					ctx.ItemInstances.Add(new ItemInstance
					{
						OwnerCharacterId = CharacterId,
						Container = ContainerKind.Bag,
						Slot = Slot,
						TemplateId = FoodTemplate,
						Count = count
					});
					await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
				}

				var repo = new DatabaseRepository(new Factory(options));
				var economy = new EconomyOutbound(new ConnectionRegistry(), repo, repo, NullLogger.Instance);
				await assert(economy, repo, new RecordingNetworkClient(CharacterId));
			}
			finally
			{
				TestDb.Delete(path);
			}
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
