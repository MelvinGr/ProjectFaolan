using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.Economy;
using Faolan.GameServer.Inventory;
using Faolan.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	// The Switch Weapons button. Retail answers the press (PerformSpecialAction 0x103) with the player's own
	// SwapAlternateEquipmentCommand record, then re-stamps each weapon cell that holds an item once the two sets have
	// traded cells. The swap is an exchange of cells, not a flag: the stamped cells follow the items.
	public class WeaponSetSwapTests
	{
		private const uint Ranger = 0x0131B662;
		private const uint Barbarian = 0x0131B54F;

		// The record, sheathed (75123) and drawn (75108): the args prefix with flags 8 and no tail.
		// [Character20035170_rogue-ranger_create_level1-5 fr24694; Captchabarb_rogue-barbarian_login_level30-33 fr88693
		// and fr97155]
		[Theory]
		[InlineData("642CD3D60000C3500131B66200040000002E0000000A08F3CA04186328083000", Ranger, false, 0x63u)]
		[InlineData("642CD3D60000C3500131B54F00040000002E0000000A08E4CA04187328083000", Barbarian, true, 0x73u)]
		[InlineData("642CD3D60000C3500131B54F00040000002E0000000B08F3CA04189F0228083000", Barbarian, false, 0x11Fu)]
		public void WeaponSwap_MatchesTheCapturedRecord(string hex, uint actor, bool drawn, uint phase)
		{
			Assert.Equal(Convert.FromHexString(hex), BehaviorControlCenterCodec.Build(BehaviorAnimations.WeaponSwap(actor, drawn, phase)));
		}

		// One re-stamp: Equipped(101) slot 8, stat 0x17. [Character20035170_rogue-ranger_create_level1-5 fr24705]
		[Fact]
		public void StaticInstanceStamp_MatchesTheCapturedRecord()
		{
			Assert.Equal(Convert.FromHexString("000000650131B662000000080000001700041854"),
				SetItemStatCodec.Build(SetItemStats.StaticInstance(ContainerKind.Equipped, Ranger, 8, 0x41854)));
		}

		// The ranger's three presses: melee weapon and off hand in 6/8, bow in 20. Each press trades the sets, and
		// the stamped cells are 6, 20, 21 then 6, 20, 8 then 6, 20, 21 - the off hand moving between 8 and 21.
		// [Character20035170_rogue-ranger_create_level1-5 fr24694, fr24705, fr24714]
		[Fact]
		public async Task TwoSets_TradeCells_AndStampWhereTheItemsLand()
		{
			await WithWorn([(CharacterEquipmentSlot.MainWeapon, 100), (CharacterEquipmentSlot.OffHandWeapon, 101), (CharacterEquipmentSlot.RangedWeapon, 200)],
				async (service, client, repo) =>
				{
					Assert.Equal([6, 20, 21], await service.PersistWeaponSetSwap(client));
					Assert.Equal(new Dictionary<int, uint> { [6] = 200, [20] = 100, [21] = 101 }, await Weapons(repo));

					Assert.Equal([6, 20, 8], await service.PersistWeaponSetSwap(client));
					Assert.Equal(new Dictionary<int, uint> { [6] = 100, [8] = 101, [20] = 200 }, await Weapons(repo));
				});
		}

		// A single two-hander: it moves to 20 and back, and only its cell is stamped each time.
		// [Captchabarb_rogue-barbarian_login_level18-20 fr15123 slot 20, fr15141 slot 6]
		[Fact]
		public async Task OneWeapon_MovesToTheAlternateCellAndBack()
		{
			await WithWorn([(CharacterEquipmentSlot.MainWeapon, 100), (CharacterEquipmentSlot.Chest, 3)], async (service, client, repo) =>
			{
				Assert.Equal([20], await service.PersistWeaponSetSwap(client));
				Assert.Equal(new Dictionary<int, uint> { [20] = 100 }, await Weapons(repo));
				// Armour stays where it is.
				Assert.Equal(3u, (await repo.GetCharacterItemSlot(CharacterId, ContainerKind.Equipped, (int)CharacterEquipmentSlot.Chest))!.TemplateId);

				Assert.Equal([6], await service.PersistWeaponSetSwap(client));
				Assert.Equal(new Dictionary<int, uint> { [6] = 100 }, await Weapons(repo));
			});
		}

		// The drawn set is always the one in 6/8, so after a swap the stat aggregate counts the other set's weapons.
		[Fact]
		public async Task AfterASwap_ThePrimaryCellsHoldTheOtherSet()
		{
			await WithWorn([(CharacterEquipmentSlot.MainWeapon, 100), (CharacterEquipmentSlot.RangedWeapon, 200)], async (service, client, repo) =>
			{
				await service.PersistWeaponSetSwap(client);
				Assert.Equal(new uint[] { 200 }, (await repo.GetEquippedStatItems(CharacterId, WeaponSet.Primary)).Select(i => i.Id).ToArray());
			});
		}

		private const uint CharacterId = 7;

		private static async Task<Dictionary<int, uint>> Weapons(DatabaseRepository repo)
		{
			return (await repo.GetCharacterItems(CharacterId, ContainerKind.Equipped))
				.Where(i => i.Slot is 6 or 8 or 20 or 21)
				.ToDictionary(i => i.Slot, i => i.TemplateId);
		}

		// A writable copy of the shipped fixture (Character hangs off Account, Realm and Map), as
		// CharacterEquipmentStatSlotsTests does.
		private static async Task WithWorn(IEnumerable<(CharacterEquipmentSlot Slot, uint Template)> worn, Func<EquipmentService, RecordingNetworkClient, DatabaseRepository, Task> act)
		{
			var path = Path.Combine(Path.GetTempPath(), $"faolan-weapon-swap-{Guid.NewGuid():N}.db");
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
						Id = CharacterId, Name = "Swaptest", Class = ConanClass.Ranger, Level = 5, Race = Race.Aquilonian,
						Sex = Sex.Female, RealmId = realm, AccountId = account
					});

					foreach (var (slot, template) in worn)
					{
						ctx.Items.Add(new Item
						{
							Id = template,
							Name = $"Test {slot}"
						});
						ctx.ItemInstances.Add(new ItemInstance
						{
							OwnerCharacterId = CharacterId,
							Container = ContainerKind.Equipped,
							Slot = (int)slot,
							TemplateId = template
						});
					}

					await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
				}

				var repo = new DatabaseRepository(new Factory(options));
				var client = new RecordingNetworkClient(CharacterId);
				client.Session.Character = (await repo.GetCharacter(CharacterId))!;
				await act(new EquipmentService(repo, NullLogger.Instance), client, repo);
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

			public Task<DatabaseContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
			{
				return Task.FromResult(new DatabaseContext(options));
			}
		}
	}
}
