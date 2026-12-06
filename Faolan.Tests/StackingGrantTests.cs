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
	// A stackable item arriving in the bag tops up the stack already there, as retail does: a looted Gold Tooth landing
	// on two more is one DispatchSetItemStat "Bag slot 2 StackSize = 3" and no DispatchAddItem (a level 1-10 barbarian
	// capture, frames 6796 to 12481). Only what does not fit takes a new cell.
	public class StackingGrantTests
	{
		private const uint CharacterId = 7;
		private const uint GoldTooth = 3478921; // MaxStackSize 100
		private const uint GarishTop = 873953; // does not stack

		[Fact]
		public async Task AStackableItem_LandsOnTheStackItMatches()
		{
			await WithBag([(GoldTooth, 2, 2u)], async (economy, repo, client) =>
			{
				Assert.Equal(2, await economy.GrantItemToBackpack(client, GoldTooth));

				var bag = await repo.GetCharacterItems(CharacterId, ContainerKind.Bag);
				Assert.Equal(3u, Assert.Single(bag, i => i.TemplateId == GoldTooth).Count);
				var sent = Assert.Single(client.Sent);
				Assert.True(sent.AsSpan().EndsWith(SetItemStatCodec.Build(SetItemStats.StackSize(ContainerKind.Bag, CharacterId, 2, 3))), "the one packet is the StackSize write");
			});
		}

		[Fact]
		public async Task WhatDoesNotFit_TakesANewCell()
		{
			await WithBag([(GoldTooth, 2, 99u)], async (economy, repo, client) =>
			{
				await economy.GrantItemToBackpack(client, GoldTooth, 3);

				var stacks = (await repo.GetCharacterItems(CharacterId, ContainerKind.Bag)).Where(i => i.TemplateId == GoldTooth).OrderByDescending(i => i.Count).ToList();
				Assert.Equal([100u, 2u], stacks.Select(i => i.Count));
			});
		}

		[Fact]
		public async Task AnItemThatDoesNotStack_TakesItsOwnCell()
		{
			await WithBag([(GarishTop, 2, 1u)], async (economy, repo, client) =>
			{
				await economy.GrantItemToBackpack(client, GarishTop);

				Assert.Equal(2, (await repo.GetCharacterItems(CharacterId, ContainerKind.Bag)).Count(i => i.TemplateId == GarishTop));
			});
		}

		// The room a quest reward needs is measured by the grant's own rule: a full backpack takes nothing that needs a
		// cell, but still takes what fits on a stack it already holds.
		[Fact]
		public async Task AFullBackpack_HasRoomOnlyForWhatStacks()
		{
			var full = Enumerable.Range(0, 24).Select(slot => slot == 2 ? (GoldTooth, slot, 2u) : (GarishTop, slot, 1u)).ToArray();
			await WithBag(full, async (economy, _, _) =>
			{
				Assert.False(await economy.HasRoomFor(CharacterId, [(GarishTop, 1u)]));
				Assert.True(await economy.HasRoomFor(CharacterId, [(GoldTooth, 3u)]));
				Assert.False(await economy.HasRoomFor(CharacterId, [(GoldTooth, 99u)])); // 98 fit on the stack, 1 needs a cell
			});
		}

		[Fact]
		public async Task OneFreeCell_TakesOneItemThatNeedsACellButNotTwo()
		{
			var nearlyFull = Enumerable.Range(0, 23).Select(slot => (GarishTop, slot, 1u)).ToArray();
			await WithBag(nearlyFull, async (economy, _, _) =>
			{
				Assert.True(await economy.HasRoomFor(CharacterId, [(GarishTop, 1u)]));
				Assert.False(await economy.HasRoomFor(CharacterId, [(GarishTop, 1u), (GoldTooth, 1u)]));
			});
		}

		private static async Task WithBag((uint Template, int Slot, uint Count)[] held, Func<EconomyOutbound, DatabaseRepository, RecordingNetworkClient, Task> assert)
		{
			var path = Path.Combine(Path.GetTempPath(), $"faolan-stacks-{Guid.NewGuid():N}.db");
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
						Id = CharacterId, Name = "Looter", Class = ConanClass.Barbarian, Level = 5, Race = Race.Cimmerian,
						Sex = Sex.Male, RealmId = realm, AccountId = account
					});
					foreach (var (template, slot, count) in held)
						ctx.ItemInstances.Add(new ItemInstance { OwnerCharacterId = CharacterId, Container = ContainerKind.Bag, Slot = slot, TemplateId = template, Count = count });
					await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
				}

				var repo = new DatabaseRepository(new Factory(options));
				var economy = new EconomyOutbound(new ConnectionRegistry(), repo, repo, NullLogger.Instance);
				economy.BindCollectGoals((_, _, _) => Task.CompletedTask);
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
