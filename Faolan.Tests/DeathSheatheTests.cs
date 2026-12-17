using System.Threading.Tasks;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	// A player who dies in a fight is not sheathed: retail follows the LimboDeath with the threat drop and no stance
	// Transition, and the death puts the weapon away so the next fight is drawn afresh.
	public class DeathSheatheTests
	{
		[Fact]
		public async Task ADeadPlayer_IsNotSheathed_AndTheWeaponIsAway()
		{
			var player = new WorldEntity(0x1000, 4010, true, "Tester", null!) { Vitals = EntityVitals.FromMax(100, 0, 0), WeaponDrawn = true };
			player.Vitals.Health = 0;

			// No dependency is touched: a send would reach the null simulation, broadcaster and stat repository.
			var stances = new StanceService(null!, null!, null!, null!, null!, NullLogger.Instance);
			await stances.SheatheWeapon(player);

			Assert.False(player.WeaponDrawn);
		}

		[Fact]
		public void Death_PutsTheWeaponAway()
		{
			var player = new WorldEntity(0x1000, 4010, true, "Tester", null!) { WeaponDrawn = true };

			StanceService.WeaponLostToDeath(player);

			Assert.False(player.WeaponDrawn);
		}
	}
}
