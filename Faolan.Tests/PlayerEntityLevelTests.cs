using System.Collections.Generic;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.GameServer.Combat;
using Faolan.Tests.Support;
using Xunit;

namespace Faolan.Tests
{
	// A player's live entity has to carry their level. With `Level` set for NPCs only, every player entity runs at
	// Level 0, and two things read it:
	//
	//   * BuffStatEffects resolves a ramped buff delta off it (the same buff is +887 health at level 20 and +17,500
	//     at level 80), so every ramped buff on a player resolves at level 0;
	//   * the attribute rebase passes it to CharacterMaxStats.ClassBaseHundredths, which throws on 0.
	//
	// The throw is the only visible symptom, and only in one narrow case: the rebase runs when an equip changes an
	// attribute, so equipping a piece with an attribute bonus throws out of the packet loop and drops the player's
	// connection. Everything else reads the level-0 answer quietly.
	public class PlayerEntityLevelTests
	{
		[Fact]
		public void RegisterPlayerInWorld_SeedsTheEntitysLevelFromTheCharacter()
		{
			var sim = TestWorld.Simulation();
			var client = new RecordingNetworkClient(0x0802E5D4);
			client.Session.Character = new Character
			{
				Id = 0x0802E5D4,
				Name = "NecroL80",
				Class = ConanClass.Necromancer,
				Level = 80,
				MapId = 2000
			};

			sim.RegisterPlayerInWorld(client);

			Assert.Equal(80u, sim.PlayerWorldEntity(client)!.Level);
		}

		// The end-to-end shape of the crash: a level-80 player whose attributes change (what an equip does) must
		// recompute without throwing. At Level 0 this is an ArgumentOutOfRangeException out of ClassBaseHundredths.
		[Fact]
		public void RecomputingAfterAnAttributeChange_DoesNotThrow_ForARegisteredPlayer()
		{
			var sim = TestWorld.Simulation();
			var client = new RecordingNetworkClient(0x0802E5D4);
			client.Session.Character = new Character
			{
				Id = 0x0802E5D4,
				Name = "NecroL80",
				Class = ConanClass.Necromancer,
				Level = 80,
				MapId = 2000
			};

			sim.RegisterPlayerInWorld(client);
			var entity = sim.PlayerWorldEntity(client)!;

			// The equip's effect: new gear attributes, so the recompute takes the rebase branch.
			entity.GearBonuses = new System.Collections.Generic.Dictionary<CharacterStatId, int>
			{
				[CharacterStatId.Constitution] = 25,
				[CharacterStatId.Intelligence] = 40
			};

			// Recompute rather than Sync: Sync's only extra job is loading the catalog from the DB, and an empty catalog
			// is the right input anyway - this is about the attribute rebase, not about any buff.
			BuffStatEffects.Recompute(entity, BuffStatEffects.BuildCatalog([]));

			Assert.Equal(80u, entity.Level);
			Assert.Equal(25u, entity.Attributes.Constitution); // the rebase actually ran
		}

		// The level-6 Barbarian's ClassAttributeBases row and the level-5 one it entered the world with (raw wire).
		private static Dictionary<CharacterStatId, int> BarbarianBase(int str, int con, int dex)
		{
			return new Dictionary<CharacterStatId, int>
			{
				[CharacterStatId.Strength] = str,
				[CharacterStatId.Constitution] = con,
				[CharacterStatId.Intelligence] = 50,
				[CharacterStatId.Wisdom] = 50,
				[CharacterStatId.Dexterity] = dex
			};
		}

		// Ding 5 -> 6 mid-session, then equip a +3 Strength, +35 health weapon. The ding's reseed restates the level-6
		// pools, but the entity kept the level-5 class base it entered with, so the equip's rebase read Strength 13,
		// Constitution 7, Dexterity 11 against the level-6 curve: 386 health and 380 stamina against the client's
		// 394 / 390, with regen stopping short of the bar.
		[Fact]
		public void AnEquipAfterADing_RebasesThePoolsOnTheNewLevelsAttributes()
		{
			var sim = TestWorld.Simulation();
			var client = new RecordingNetworkClient(0x02000000);
			var character = new Character { Id = 0x02000000, Name = "BarbarianL5", Class = ConanClass.Barbarian, Level = 5, MapId = 2000 };
			client.Session.Character = character;
			var noGear = new Dictionary<CharacterStatId, int>();

			sim.RegisterPlayerInWorld(client, statBonuses: noGear, classBase: BarbarianBase(130, 70, 110));
			var entity = sim.PlayerWorldEntity(client)!;

			// The ding, as LevelUpService and CombatService.ReseedFromMaxStats run it.
			character.Level = 6;
			entity.Level = 6;
			var level6 = BarbarianBase(150, 80, 130);
			entity.Vitals!.ReseedMaxFrom(EntityVitals.FromCharacter(character, noGear, level6));
			entity.RestateStatInputs(level6, noGear);
			Assert.Equal((359u, 384u), (entity.Vitals.MaxHealth, entity.Vitals.MaxStamina));

			// The equip, as BuffService.RefreshGearBonuses runs it.
			entity.GearBonuses = new Dictionary<CharacterStatId, int> { [CharacterStatId.Strength] = 3, [CharacterStatId.HealthMax] = 35 };
			BuffStatEffects.Recompute(entity, BuffStatEffects.BuildCatalog([]));

			Assert.Equal((394u, 390u), (entity.Vitals.MaxHealth, entity.Vitals.MaxStamina));
		}
	}
}
