using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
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
	}
}
