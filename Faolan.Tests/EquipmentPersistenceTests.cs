using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.GameServer.Inventory;
using Faolan.Importer.Captures;
using Faolan.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	// Runs EquipmentService's real equip/unequip against a temp DB and verifies the change is visible in a separate
	// context - i.e. it actually hit disk. Replicating the service's EF operations inline would only ever prove that
	// the replica worked; the service is small enough to call, so it is called.
	//
	// The invariant that matters is that an equip is a move: the instance that was in the bag is the one now worn, so
	// its id, its crafter and its socketed gems come with it. Re-creating the item at its destination copies whatever
	// the code remembers to copy, and the gems are exactly what it does not.
	public class EquipmentPersistenceTests
	{
		[Fact]
		public async Task Equip_MovesTheInstance_CarryingItsCrafterAndGems()
		{
			var dbPath = Path.Combine(Path.GetTempPath(), $"faolan-equip-{Guid.NewGuid():N}.db");
			try
			{
				const uint characterId = 35020544;
				const uint royalSignet = 3735601; // a buildable item present in strie-login-inventory.bin
				const uint manacles = 3361557;
				const int bagSlot = 4;
				uint instanceId;

				// Arrange: import items from a capture, seed a character, and put a crafted, gemmed signet in the bag.
				await using (var db = NewContext(dbPath))
				{
					await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
					await CaptureItemImporter.ImportAsync(db, [await File.ReadAllBytesAsync(TestPaths.Asset("strie-login-inventory.bin"), TestContext.Current.CancellationToken)]);

					TestDb.SeedWorld(db);
					db.Characters.Add(new Character
					{
						Id = characterId,
						Name = "Tester",
						AccountId = 1,
						RealmId = 1,
						Class = ConanClass.Barbarian,
						Race = Race.Cimmerian
					});

					var signet = new ItemInstance
					{
						OwnerCharacterId = characterId,
						Container = ContainerKind.Bag,
						Slot = bagSlot,
						TemplateId = royalSignet,
						CreatorName = "NecroL80"
					};
					signet.Sockets.Add(new ItemInstanceSocket
					{
						SocketIndex = 0,
						GemItemId = manacles // any catalog item stands in for a gem here; the FK is what matters
					});
					db.ItemInstances.Add(signet);
					await db.SaveChangesAsync(TestContext.Current.CancellationToken);
					instanceId = signet.Id;
				}

				Assert.NotEqual(0u, instanceId); // the identity key really is store-generated

				// Act: the real service, on the real repository.
				var repo = new DatabaseRepository(new Factory(TestDb.Options(dbPath)));
				var service = new EquipmentService(repo, NullLogger.Instance);
				var client = new RecordingNetworkClient(characterId);
				client.Session.Character = (await repo.GetCharacter(characterId))!;

				await service.PersistEquip(client, CharacterEquipmentSlot.LeftRing, royalSignet, bagSlot);

				// Assert: worn, same instance, crafter and gem intact - and the bag cell empty.
				var worn = await repo.GetEquippedItems(characterId);
				var ring = worn[CharacterEquipmentSlot.LeftRing];
				Assert.Equal((instanceId, royalSignet, "NecroL80"), (ring.Id, ring.TemplateId, ring.CreatorName));
				Assert.Equal(manacles, Assert.Single(ring.Sockets).GemItemId);
				Assert.Null(await repo.GetCharacterItemSlot(characterId, ContainerKind.Bag, bagSlot));

				// And unequipping it back into a different bag cell is the same instance again.
				await service.PersistUnequip(client, CharacterEquipmentSlot.LeftRing, 9);

				var back = await repo.GetCharacterItemSlot(characterId, ContainerKind.Bag, 9);
				Assert.Equal((instanceId, "NecroL80"), (back!.Id, back.CreatorName));
				Assert.Equal(manacles, Assert.Single(back.Sockets).GemItemId);
				Assert.Empty(await repo.GetEquippedItems(characterId));
			}
			finally
			{
				TestDb.Delete(dbPath);
			}
		}

		// A swap: equipping into an occupied slot puts the piece that was worn into the bag cell the new one came from,
		// which is what the client shows. Both instances survive - neither is re-minted.
		[Fact]
		public async Task Equip_IntoAnOccupiedSlot_SwapsBothInstances()
		{
			var dbPath = Path.Combine(Path.GetTempPath(), $"faolan-equip-swap-{Guid.NewGuid():N}.db");
			try
			{
				const uint characterId = 35020544;
				const uint royalSignet = 3735601;
				const uint manacles = 3361557;
				const int bagSlot = 4;
				uint incoming, outgoing;

				await using (var db = NewContext(dbPath))
				{
					await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
					await CaptureItemImporter.ImportAsync(db, [await File.ReadAllBytesAsync(TestPaths.Asset("strie-login-inventory.bin"), TestContext.Current.CancellationToken)]);

					TestDb.SeedWorld(db);
					db.Characters.Add(new Character
					{
						Id = characterId,
						Name = "Tester",
						AccountId = 1,
						RealmId = 1,
						Class = ConanClass.Barbarian,
						Race = Race.Cimmerian
					});

					var inBag = new ItemInstance
					{
						OwnerCharacterId = characterId, Container = ContainerKind.Bag, Slot = bagSlot, TemplateId = royalSignet
					};
					var alreadyWorn = new ItemInstance
					{
						OwnerCharacterId = characterId, Container = ContainerKind.Equipped, Slot = (int)CharacterEquipmentSlot.LeftRing, TemplateId = manacles
					};
					db.ItemInstances.AddRange(inBag, alreadyWorn);
					await db.SaveChangesAsync(TestContext.Current.CancellationToken);
					(incoming, outgoing) = (inBag.Id, alreadyWorn.Id);
				}

				var repo = new DatabaseRepository(new Factory(TestDb.Options(dbPath)));
				var client = new RecordingNetworkClient(characterId);
				client.Session.Character = (await repo.GetCharacter(characterId))!;

				await new EquipmentService(repo, NullLogger.Instance).PersistEquip(client, CharacterEquipmentSlot.LeftRing, royalSignet, bagSlot);

				Assert.Equal(incoming, (await repo.GetEquippedItems(characterId))[CharacterEquipmentSlot.LeftRing].Id);
				Assert.Equal(outgoing, (await repo.GetCharacterItemSlot(characterId, ContainerKind.Bag, bagSlot))!.Id);
				Assert.Equal(2, (await repo.GetCharacterItems(characterId)).Length); // nothing minted, nothing lost
			}
			finally
			{
				TestDb.Delete(dbPath);
			}
		}

		// Dual-wielding and equipping a two-hander over the main hand: the main hand swaps into the cell the two-hander
		// came from, and the off hand goes to the lowest free backpack cell - never left worn beside the two-hander.
		[Fact]
		public async Task EquippingATwoHander_MovesTheOffHandToTheBackpack()
		{
			const uint longsword = 3145335, gaff = 3237313, dagger = 3237314;
			const int fromCell = 1;
			var (options, path) = TestDb.NewSeededDatabase();
			try
			{
				uint characterId, twoHander, mainHand, offHand;
				await using (var db = new DatabaseContext(options))
				{
					characterId = (await db.Characters.SingleAsync(TestContext.Current.CancellationToken)).Id;
					db.Items.AddRange(
						new Item { Id = longsword, Name = "Acolyte's Longsword", Placement = 64, DefaultPos = 6, OccupySlots = 256 },
						new Item { Id = gaff, Name = "Poacher's Gaff", Placement = 320, DefaultPos = 6 },
						new Item { Id = dagger, Name = "Filler", Placement = 320, DefaultPos = 6 });

					var inBag = new ItemInstance { OwnerCharacterId = characterId, Container = ContainerKind.Bag, Slot = fromCell, TemplateId = longsword };
					var main = new ItemInstance { OwnerCharacterId = characterId, Container = ContainerKind.Equipped, Slot = (int)CharacterEquipmentSlot.MainWeapon, TemplateId = gaff };
					var off = new ItemInstance { OwnerCharacterId = characterId, Container = ContainerKind.Equipped, Slot = (int)CharacterEquipmentSlot.OffHandWeapon, TemplateId = gaff };
					var filler = new ItemInstance { OwnerCharacterId = characterId, Container = ContainerKind.Bag, Slot = 0, TemplateId = dagger };
					db.ItemInstances.AddRange(inBag, main, off, filler);
					await db.SaveChangesAsync(TestContext.Current.CancellationToken);
					(twoHander, mainHand, offHand) = (inBag.Id, main.Id, off.Id);
				}

				var repo = new DatabaseRepository(new Factory(options));
				var client = new RecordingNetworkClient(characterId);
				client.Session.Character = (await repo.GetCharacter(characterId))!;
				var service = new EquipmentService(repo, NullLogger.Instance);

				var displaced = await service.ClearSlotsFor(client, CharacterEquipmentSlot.MainWeapon, longsword, fromCell, 24);
				await service.PersistEquip(client, CharacterEquipmentSlot.MainWeapon, longsword, fromCell);

				// The off hand took the lowest free cell (0 holds the filler, 1 the two-hander being equipped).
				var move = Assert.Single(displaced!);
				Assert.Equal((CharacterEquipmentSlot.OffHandWeapon, 2), ((CharacterEquipmentSlot)move.FromSlot, move.ToSlot));

				var worn = await repo.GetEquippedItems(characterId);
				Assert.Equal(twoHander, Assert.Single(worn).Value.Id);
				Assert.Equal(mainHand, (await repo.GetCharacterItemSlot(characterId, ContainerKind.Bag, fromCell))!.Id);
				Assert.Equal(offHand, (await repo.GetCharacterItemSlot(characterId, ContainerKind.Bag, 2))!.Id);
			}
			finally
			{
				TestDb.Delete(path);
			}
		}

		// No room in the backpack for what is in the way: nothing moves, and the caller must not persist the equip.
		[Fact]
		public async Task EquippingATwoHander_WithAFullBackpack_MovesNothing()
		{
			const uint longsword = 3145335, gaff = 3237313;
			var (options, path) = TestDb.NewSeededDatabase();
			try
			{
				uint characterId;
				await using (var db = new DatabaseContext(options))
				{
					characterId = (await db.Characters.SingleAsync(TestContext.Current.CancellationToken)).Id;
					db.Items.AddRange(
						new Item { Id = longsword, Name = "Acolyte's Longsword", Placement = 64, DefaultPos = 6, OccupySlots = 256 },
						new Item { Id = gaff, Name = "Poacher's Gaff", Placement = 320, DefaultPos = 6 });
					db.ItemInstances.AddRange(
						new ItemInstance { OwnerCharacterId = characterId, Container = ContainerKind.Bag, Slot = 0, TemplateId = longsword },
						new ItemInstance { OwnerCharacterId = characterId, Container = ContainerKind.Equipped, Slot = (int)CharacterEquipmentSlot.OffHandWeapon, TemplateId = gaff });
					await db.SaveChangesAsync(TestContext.Current.CancellationToken);
				}

				var repo = new DatabaseRepository(new Factory(options));
				var client = new RecordingNetworkClient(characterId);
				client.Session.Character = (await repo.GetCharacter(characterId))!;

				// A one-cell backpack, already holding the two-hander.
				Assert.Null(await new EquipmentService(repo, NullLogger.Instance).ClearSlotsFor(client, CharacterEquipmentSlot.MainWeapon, longsword, 0, 1));
				Assert.NotNull(await repo.GetCharacterItemSlot(characterId, ContainerKind.Equipped, (int)CharacterEquipmentSlot.OffHandWeapon));
			}
			finally
			{
				TestDb.Delete(path);
			}
		}

		private static DatabaseContext NewContext(string path)
		{
			return new DatabaseContext(TestDb.Options(path, true));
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
