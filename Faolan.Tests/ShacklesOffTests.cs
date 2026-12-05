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
using Faolan.Core.Network.Constants;
using Faolan.GameServer.Economy;
using Faolan.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	// The client raises "ShacklesOff" when Turach's brick hand-in completes, and retail answers by deleting the Slave
	// Manacles from the wrist cell: the unequip behaviour that redraws the wrist, a DispatchRemoveItem for Equipped 0x12,
	// then both containers whole.
	public class ShacklesOffTests
	{
		private const uint CharacterId = 7;

		[Fact]
		public async Task TheManaclesComeOffTheWrist_AndAreGone()
		{
			await WithWrist(StartingData.StartingWristItem, async (economy, repo, client) =>
			{
				Assert.True(await economy.TakeOffShackles(client, 0x6C));

				Assert.Null(await repo.GetCharacterItemSlot(CharacterId, ContainerKind.Equipped, (int)CharacterEquipmentSlot.Wrist));
				Assert.DoesNotContain(await repo.GetCharacterItems(CharacterId), i => i.TemplateId == StartingData.StartingWristItem);
				Assert.Equal(4, client.Sent.Count); // the unequip behaviour, the removal, then Equipped and Bag in full
			});
		}

		// The script is a client claim: a wrist holding anything but the manacles is left alone.
		[Fact]
		public async Task AnyOtherWristItem_StaysOn()
		{
			await WithWrist(4242, async (economy, repo, client) =>
			{
				Assert.False(await economy.TakeOffShackles(client, 0x6C));

				Assert.Equal(4242u, (await repo.GetCharacterItemSlot(CharacterId, ContainerKind.Equipped, (int)CharacterEquipmentSlot.Wrist))?.TemplateId);
				Assert.Empty(client.Sent);
			});
		}

		private static async Task WithWrist(uint wristTemplate, Func<EconomyOutbound, DatabaseRepository, RecordingNetworkClient, Task> assert)
		{
			var path = Path.Combine(Path.GetTempPath(), $"faolan-shackles-{Guid.NewGuid():N}.db");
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
						Id = CharacterId, Name = "Slave", Class = ConanClass.Barbarian, Level = 5, Race = Race.Cimmerian,
						Sex = Sex.Male, RealmId = realm, AccountId = account
					});

					if (!await ctx.Items.AnyAsync(i => i.Id == wristTemplate, TestContext.Current.CancellationToken))
						ctx.Items.Add(new Item { Id = wristTemplate, Name = "Bracer" });

					ctx.ItemInstances.Add(new ItemInstance
					{
						OwnerCharacterId = CharacterId,
						Container = ContainerKind.Equipped,
						Slot = (int)CharacterEquipmentSlot.Wrist,
						TemplateId = wristTemplate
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
