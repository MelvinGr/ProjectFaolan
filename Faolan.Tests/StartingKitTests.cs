using Faolan.Core.Enums;
using Faolan.Core.Network.Constants;
using Xunit;

namespace Faolan.Tests
{
	// The starting kit pieces that live in code rather than in the class tables, pinned to what the barbarian and ranger
	// create captures show: the weapon retail hands a new barbarian or ranger, and the race dance it learns at level 5.
	public class StartingKitTests
	{
		[Theory]
		[InlineData(ConanClass.Barbarian)]
		[InlineData(ConanClass.Ranger)]
		public void ABarbarianAndARangerStartWithTheBrokenOar(ConanClass @class)
		{
			Assert.Equal(23246u, StartingData.StartingWeapon[@class]);
		}

		[Theory]
		[InlineData(4u, 5u, 4307375u)] // the ding to 5
		[InlineData(1u, 10u, 4307375u)] // a jump across 5
		[InlineData(5u, 6u, null)] // already past it
		[InlineData(3u, 4u, null)] // not there yet
		public void ACimmerianLearnsItsDanceOnReachingLevelFive(uint from, uint to, uint? expected)
		{
			Assert.Equal(expected, StartingData.RaceDanceCrossed(Race.Cimmerian, from, to));
		}

		// Each race learns its own dance and only that one.
		[Theory]
		[InlineData(Race.Aquilonian, 4307373u)]
		[InlineData(Race.Stygian, 4307374u)]
		[InlineData(Race.Khitan, 4307372u)]
		public void EachRaceLearnsItsOwnDance(Race race, uint dance)
		{
			Assert.Equal(dance, StartingData.RaceDanceCrossed(race, 4, 5));
		}
	}
}
