using System;
using Faolan.Core.Enums;
using Faolan.Core.Network.Constants;
using Xunit;

namespace Faolan.Tests
{
	// The starting kit pieces that live in code rather than in the class tables, pinned to what the create captures
	// show: the weapon retail hands each class on the beach, and the race dance a character learns at level 5.
	public class StartingKitTests
	{
		// The item each class's create capture shows handed over on the beach IntroDone.
		[Theory]
		[InlineData(ConanClass.Barbarian, 23246u)] // Broken Oar
		[InlineData(ConanClass.Ranger, 23246u)]
		[InlineData(ConanClass.Guardian, 23246u)]
		[InlineData(ConanClass.Conqueror, 23246u)]
		[InlineData(ConanClass.DarkTemplar, 23246u)]
		[InlineData(ConanClass.BearShaman, 23246u)]
		[InlineData(ConanClass.HeraldOfXotli, 23246u)]
		[InlineData(ConanClass.PriestOfMitra, 215711u)] // Broken Bottle
		[InlineData(ConanClass.TempestOfSet, 215711u)]
		[InlineData(ConanClass.Necromancer, 3395744u)] // the other Broken Bottle
		[InlineData(ConanClass.Demonologist, 3395744u)]
		[InlineData(ConanClass.Assassin, 3735601u)] // Marlin Spike
		public void EachClassStartsWithItsCapturedWeapon(ConanClass @class, uint weapon)
		{
			Assert.Equal(weapon, StartingData.StartingWeapon[@class]);
		}

		[Fact]
		public void EveryClassHasAStartingWeapon()
		{
			Assert.All(Enum.GetValues<ConanClass>(), c => Assert.True(StartingData.StartingWeapon.ContainsKey(c), $"{c} has no starting weapon"));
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
