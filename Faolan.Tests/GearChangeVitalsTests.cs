using System;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	// A Barbarian's pools through the real services: BuffService.RefreshStatBonuses for a gear change and
	// CombatService.ReseedFromMaxStats for a ding, against a throwaway database holding the class/level attribute rows
	// and a +3 Strength, +35 health weapon. Level 6 is 359 health and 384 stamina bare, 394 / 390 with the weapon.
	public class GearChangeVitalsTests
	{
		private const uint CharacterId = 0x01000001;
		private const uint WeaponTemplate = 3144117;

		// Taking the weapon off clamps stamina 390 -> 384 and pushes it. Putting it back raises the max to 390 and regen
		// then refills 384 -> 390 in one tick. That 390 is the value the client was told before the clamp, so unless the
		// clamp push recorded what it told, the regen push reads "nothing moved" and the client stays at 384 for good.
		[Fact]
		public async Task OffThenOnThenARegenTick_TellsTheClientTheRefill()
		{
			await WithBarbarian(6, wearing: true, async t =>
			{
				var (client, entity, buffs) = (t.Client, t.Entity, t.Buffs());
				var vitals = entity.Vitals!;
				Assert.Equal((394u, 390u), (vitals.MaxHealth, vitals.MaxStamina));
				vitals.ToChangedCurrentsBlock(); // the world-entry push: the client holds 394 / 390

				await t.SetWorn(false);
				var sentBefore = client.Sent.Count;
				await buffs.RefreshStatBonuses(client);
				Assert.Equal((384u, 384u), (vitals.MaxStamina, vitals.Stamina));
				Assert.Equal(sentBefore + 1, client.Sent.Count); // the clamp is pushed

				await t.SetWorn(true);
				await buffs.RefreshStatBonuses(client);
				Assert.Equal((390u, 384u), (vitals.MaxStamina, vitals.Stamina));

				vitals.Regenerate(0, 16, 0);
				Assert.Contains((CharacterStatId.StaminaCurrent, 390u * CharacterStatId.StaminaCurrent.GetScale()), vitals.ToChangedCurrentsBlock().Records);
			});
		}

		// The ding reseeds the pools for level 6; the equip after it must rebase on level 6's attributes, not on the
		// level-5 class base the entity entered the world with (which gave 386 / 380).
		[Fact]
		public async Task AnEquipAfterADing_RebasesOnTheNewLevelsAttributes()
		{
			await WithBarbarian(5, wearing: false, async t =>
			{
				var (client, entity) = (t.Client, t.Entity);
				var character = client.Session.Character;
				character.Level = 6;
				entity.Level = 6;
				await t.Combat().ReseedFromMaxStats(client);
				Assert.Equal((359u, 384u), (entity.Vitals!.MaxHealth, entity.Vitals.MaxStamina));

				await t.SetWorn(true);
				await t.Buffs().RefreshStatBonuses(client);

				Assert.Equal((394u, 390u), (entity.Vitals.MaxHealth, entity.Vitals.MaxStamina));
			});
		}

		private sealed record Scene(DatabaseRepository Repo, DbContextOptions<DatabaseContext> Options, WorldSimulation Sim, RecordingNetworkClient Client,
			WorldEntity Entity)
		{
			public BuffService Buffs()
			{
				return new BuffService(Repo, Repo, Repo, Sim, TestWorld.Broadcaster(Sim, Repo), null!, null!, new BuffStatEffects(Repo, NullLogger.Instance), null!, null!,
					NullLogger.Instance);
			}

			public CombatService Combat()
			{
				return new CombatService(Sim, Repo, Repo, Repo, null!, NullLogger.Instance, null!, null!, null!, null!, TestWorld.Broadcaster(Sim, Repo), null!,
					null!, null!, null!, new BuffStatEffects(Repo, NullLogger.Instance), false);
			}

			// Puts the weapon in, or takes it out of, the main-hand cell.
			public Task SetWorn(bool worn)
			{
				return GearChangeVitalsTests.SetWorn(Options, worn);
			}
		}

		private static async Task SetWorn(DbContextOptions<DatabaseContext> options, bool worn)
		{
			await using var ctx = new DatabaseContext(options);
			var instance = await ctx.ItemInstances.SingleAsync(i => i.OwnerCharacterId == CharacterId, TestContext.Current.CancellationToken);
			instance.Container = worn
				? ContainerKind.Equipped
				: ContainerKind.Bag;
			instance.Slot = worn
				? (int)CharacterEquipmentSlot.MainWeapon
				: 0;
			await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
		}

		private static async Task WithBarbarian(ushort level, bool wearing, Func<Scene, Task> act)
		{
			var (options, path) = TestDb.NewSeededDatabase(CharacterId, ConanClass.Barbarian);
			try
			{
				await using (var ctx = new DatabaseContext(options))
				{
					// ClassAttributeBases for a Barbarian, raw wire (x10): Strength, Constitution, Intelligence, Wisdom, Dexterity.
					foreach (var (lvl, str, con, dex) in new[] { (5u, 130, 70, 110), (6u, 150, 80, 130) })
						ctx.ClassAttributeBases.AddRange(
							new ClassAttributeBase { Class = ConanClass.Barbarian, Level = lvl, StatId = CharacterStatId.Strength, Amount = str },
							new ClassAttributeBase { Class = ConanClass.Barbarian, Level = lvl, StatId = CharacterStatId.Constitution, Amount = con },
							new ClassAttributeBase { Class = ConanClass.Barbarian, Level = lvl, StatId = CharacterStatId.Intelligence, Amount = 50 },
							new ClassAttributeBase { Class = ConanClass.Barbarian, Level = lvl, StatId = CharacterStatId.Wisdom, Amount = 50 },
							new ClassAttributeBase { Class = ConanClass.Barbarian, Level = lvl, StatId = CharacterStatId.Dexterity, Amount = dex });

					ctx.Items.Add(new Item
					{
						Id = WeaponTemplate,
						Name = "Test Crusher",
						StatModifiers =
						[
							new ItemStatModifier { StatId = CharacterStatId.Strength, Amount = 30 },
							new ItemStatModifier { StatId = CharacterStatId.HealthMax, Amount = 3500 }
						]
					});
					ctx.ItemInstances.Add(new ItemInstance { OwnerCharacterId = CharacterId, Container = ContainerKind.Bag, Slot = 0, TemplateId = WeaponTemplate });

					var row = await ctx.Characters.SingleAsync(c => c.Id == CharacterId, TestContext.Current.CancellationToken);
					row.Level = level;
					await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
				}

				var repo = new DatabaseRepository(new TestDb.ContextFactory(options));
				if (wearing)
					await SetWorn(options, true);

				var client = new RecordingNetworkClient(CharacterId);
				var character = (await repo.GetCharacter(CharacterId))!;
				client.Session.Character = character;

				var sim = TestWorld.Simulation(repo);
				sim.RegisterPlayerInWorld(client, statBonuses: await CharacterStatBonuses.For(repo, character),
					classBase: await repo.GetClassAttributeBase(character.Class, character.Level));

				await act(new Scene(repo, options, sim, client, sim.PlayerWorldEntity(client)!));
			}
			finally
			{
				TestDb.Delete(path);
			}
		}
	}
}
