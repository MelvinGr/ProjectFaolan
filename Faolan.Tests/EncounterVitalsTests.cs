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
	}
}
