using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Xunit;

namespace Faolan.Tests
{
	// A type-built NPC (a quest ambusher, an encounter boss or its lure) takes its health from the stat core, which
	// stores the ×100 wire value. The Bat Demon of the Shipwrecked quest (level 5, stat core 18000) has 180 hit points;
	// seeded unscaled it had 18000 and never died.
	public class EncounterVitalsTests
	{
		[Fact]
		public void StatCoreHealth_IsScaledToHitPoints()
		{
			var vitals = EncounterService.VitalsFromWireHealth(18000);

			Assert.Equal(180u, vitals.MaxHealth);
			Assert.Equal(180u, vitals.Health);
		}

		[Fact]
		public void ATinyStatCoreHealth_StillLeavesAKillableNpc()
		{
			Assert.Equal(1u, EncounterService.VitalsFromWireHealth(50).MaxHealth);
		}

		// Mana and stamina come from the stat core as well, the pools the type-built spawn record tells the client. A
		// mana of 0 here emptied the blue bar on the first hit, as on the 4020 spawn-area scorpions (stat core 19100).
		[Fact]
		public void ATypeBuiltNpc_StartsWithTheStatCoresPools()
		{
			var core = new NpcStatCore { MaxMana = 19100, MaxStamina = 19100 };

			var vitals = EncounterService.VitalsFromWireHealth(19100, core);

			Assert.Equal(191u, vitals.Mana);
			Assert.Equal(191u, vitals.MaxMana);
			Assert.Equal(191u, vitals.Stamina);
			Assert.Equal(191u, vitals.ToCurrentsBlock()[CharacterStatId.ManaCurrent]);
		}

		// An ambient-pool member or a pet has the max its spawn record states, not the level curve's: the client applies
		// each acked hit to that max itself, so a level-7 Panther seeded at the curve's 214 against the record's 181.90
		// sat at 0% on the client while the server still needed another hit.
		[Fact]
		public void ATypeBuiltNpc_HasTheMaxHealthItsSpawnRecordStates()
		{
			Assert.Equal(181u, EntityVitals.TypeMaxHealth(new NpcStatCore { Level = 7, Health = 18190 }));
		}

		[Fact]
		public void ATypeWithNoStatedHealth_FallsBackToTheLevelCurve()
		{
			Assert.Equal(CombatResolver.NpcMaxHealthForLevel(7), EntityVitals.TypeMaxHealth(new NpcStatCore { Level = 7 }));
			Assert.Equal(1u, EntityVitals.TypeMaxHealth(null));
		}
	}
}
