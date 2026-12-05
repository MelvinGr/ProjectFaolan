using Faolan.Core.Enums;
using Faolan.GameServer.Combat;
using Xunit;

namespace Faolan.Tests
{
	// Hearty Meal (+17 Health, +2.6 Non Combat Health Regen) on a level-8 character: the server's pool went 262 -> 279 and
	// was pushed as HealthMax. The client takes the wire's HealthMax as a base and adds its own bonuses on top, so it drew
	// 408 while the server held healing at 279. Retail sends no max after a buff, only the stats the client cannot
	// derive itself.
	public class BuffStatPushTests
	{
		[Fact]
		public void ABuffSync_DoesNotPushTheMaxPools()
		{
			var told = BuffService.StatsTheClientIsTold([
				(CharacterStatId.HealthMax, 279u),
				(CharacterStatId.ManaMax, 475u),
				(CharacterStatId.StaminaMax, 300u),
				(CharacterStatId.NonCombatHealthRegen, 22u)
			]);

			Assert.Equal([(CharacterStatId.NonCombatHealthRegen, 22u)], told);
		}
	}
}
