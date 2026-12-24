using System;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Xunit;

namespace Faolan.Tests
{
	// Rest, as the 1-10 barbarian and 5-10 bear shaman captures show it: every 0.5 s the resting player regains 5% of max
	// health, stamina and mana and 10% of max energy, each announced as a StatDamageIIR crediting the `Resting` spell,
	// until the pools are full.
	public class RestTests
	{
		private const uint Player = 0x02000001;

		// The health record of a rest tick, in retail's layout (fr55354, the resting player's handle replaced by a
		// pseudonymous one): resulting health 25812, stat 27, count 2, delta +1987, caster self, idx 1, spell 3164147,
		// magnitude 6.
		private const string HealthTickHex =
			"e9f241840000c35002000001" + "00" +
			"000064d4" + "00000000" + "00000000" + "00000000" + "0000001b" + "00000002" +
			"000007c3" + "00000000" +
			"0000c350" + "02000001" + "00000001" + "00000000" + "003047f3" + "00000006" + "00000000" + "00000000" + "00000000";

		[Fact]
		public void ARestTick_IsRetailsRestingStatDamage()
		{
			var body = StatDamageCodec.Build(StatDamages.Resting(Player, 0x1B, 25812, 1987, 6));

			Assert.Equal(HealthTickHex, Convert.ToHexStringLower(body));
		}

		// The magnitude word is the resting character's level: 6 in the record above, 80 on a level 80 character.
		[Theory]
		[InlineData(26u, "0000001a")]
		[InlineData(80u, "00000050")]
		public void TheMagnitude_IsTheRestingCharactersLevel(uint level, string levelHex)
		{
			var expected = HealthTickHex.Replace("003047f3" + "00000006", "003047f3" + levelHex);

			Assert.Equal(expected, Convert.ToHexStringLower(StatDamageCodec.Build(StatDamages.Resting(Player, 0x1B, 25812, 1987, level))));
		}

		[Fact]
		public void ATick_RestoresFivePercentOfEachMax()
		{
			// The capture's barbarian: 397.40 health and 390 stamina max.
			var vitals = EntityVitals.FromMax(397, 0, 390);
			vitals.Health = 200;
			vitals.Stamina = 100;

			Assert.Equal(new RestGain(20, 20, 0), WorldSimulation.RestGains(vitals));
		}

		[Fact]
		public void TheLastTick_OnlyTopsOffWhatIsMissing()
		{
			var vitals = EntityVitals.FromMax(397, 0, 390);
			vitals.Health = 394;
			vitals.Stamina = 383;

			Assert.Equal(new RestGain(3, 7, 0), WorldSimulation.RestGains(vitals));
		}

		[Fact]
		public void FullPools_GainNothing()
		{
			Assert.Equal(new RestGain(0, 0, 0), WorldSimulation.RestGains(EntityVitals.FromMax(397, 0, 390)));
		}
			// The bear shaman tick's mana and energy records (the resting player's handle replaced as above): mana stat 0x1FA
		// to 21538, +2010; Energy 0xF425C to 2162, +1400 - energy already x100, as the session holds it.
		[Theory]
		[InlineData(0x1FAu, 21538u, 2010, "00005422", "000001fa", "000007da")]
		[InlineData(0xF425Cu, 2162u, 1400, "00000872", "000f425c", "00000578")]
		public void ManaAndEnergyTicks_AreRetailsRestingStatDamage(uint statId, uint value, int delta, string valueHex, string statHex, string deltaHex)
		{
			var expected = "e9f241840000c35002000001" + "00" + valueHex + "00000000" + "00000000" + "00000000" + statHex + "00000002" + deltaHex + "00000000" +
			               "0000c350" + "02000001" + "00000001" + "00000000" + "003047f3" + "00000006" + "00000000" + "00000000" + "00000000";

			Assert.Equal(expected, Convert.ToHexStringLower(StatDamageCodec.Build(StatDamages.Resting(Player, statId, value, delta, 6))));
		}

		[Fact]
		public void Mana_RisesFivePercentOfItsMax()
		{
			// The bear shaman's 402 max mana gains 20.10 a tick; whole units here, so 20.
			var vitals = EntityVitals.FromMax(372, 402, 354);
			vitals.Mana = 100;

			Assert.Equal(20u, WorldSimulation.RestGains(vitals).Mana);
		}

		[Theory]
		[InlineData(2162u, 14000u, 1400u)] // the captured tick
		[InlineData(13741u, 14000u, 259u)] // the last tick only tops off
		[InlineData(14000u, 14000u, 0u)]
		[InlineData(0u, 0u, 0u)] // a pool not yet initialised is taken as full
		public void Energy_RisesTenPercentOfItsMax(uint energy, uint max, uint expected)
		{
			Assert.Equal(expected, WorldSimulation.RestEnergyGain(energy, max));
		}
	}
}
