using System;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.GameServer.World;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     The Black One Executioner's execution against the records retail sent for it: the mark's debuff, the finisher's
	///     swing, the strike's melee hit, the Fatality the boss puts on itself as it kills, and the two ends, byte for byte.
	///     No health record names the mark.
	/// </summary>
	/// <remarks>
	///     The Prisoner rows are the White Sands world boss capture of 11 August 2026, frames 6123 to 6245 (the boss
	///     0x3E5DF executing Prisoner 0x3E58D); the player row is the level 80 Assassin's capture of the same day, frame
	///     19345. The clock stamps and levels are the captured ones.
	/// </remarks>
	public sealed class ExecutionFinisherCaptureTests
	{
		private const uint Boss = 0x0003e5df;
		private const uint Prisoner = 0x0003e58d;

		[Fact]
		public void TheMark_IsATenSecondDebuffFromTheBoss()
		{
			const string captured =
				"6b87e3160000c3500003e58d00004c2b2e000000c3500003e5df0000000000000000000003e800000000000100000000004c2b2e0000005000000001000000000000000000000050000000000a215a2d";
			var data = MagicBuffDataCodec.Parse(MagicBuffCodec.Parse(Convert.FromHexString(captured)).Data);

			var built = NpcCombatService.MarkRecord(Prisoner, Boss, CreatureKits.ExecutionersMark, data.Descriptor[3], data.CastingLevel, data.ExpiryStamp);

			Assert.Equal(captured, Hex(built));
			Assert.Equal(CreatureKits.ExecutionersFinisher.MarkCentiseconds, data.Duration);
		}

		[Fact]
		public void TheFinishersSwing_CarriesItsComboAndTheStrikesDamage()
		{
			const string captured =
				"642cd3d60000c3500003e5df00040000000f0000001e08b3c702180528083000389bd6b002520808d08603108dcb0f587860c40100000000000000000000000100000030000000000000000000000000003c7d4800000009000000010000c3500003e58d0100000006000000ca00000006000000010034e932000000010000000000000000";

			var built = NpcCombatService.FinisherSwingRecord(Boss, Prisoner, CreatureKits.ExecutionersFinisher, 34675.70, 5, 9);

			Assert.Equal(captured, Hex(built));
		}

		[Fact]
		public void TheFinishersSwing_OnATargetItWillNotKill_IsTheCombosStep()
		{
			// frame 52586: the boss's swing at a player the hit left standing.
			const string captured =
				"642cd3d60000c3500003e5df00040000000f0000001f08b3c702187c28083000389bd6b002520908d08603109a93e008581d60af01000000000000000000000001000000200000000000000000000000000000000000000000000000010000c3500118099a0000000006000000ca0000000700000001000b7c39000000010000000000000000";

			var built = NpcCombatService.FinisherSwingRecord(Boss, 0x0118099au, CreatureKits.ExecutionersFinisher, 7526.97, 124, null);

			Assert.Equal(captured, Hex(built));
		}

		[Theory]
		[InlineData(Prisoner, 3467570u, "fec4158a0000c3500003e58d000000c3500003e5df0034e932000000010000000000000000")] // frame 6229
		[InlineData(0x012e7a15u, 3137742u, "fec4158a0000c350012e7a15000000c35000037cf3002fe0ce000000010000000000000000")] // the Assassin, frame 19345
		public void TheStrike_IsAMeleeHit_NamingNoSpell(uint victim, uint wireDamage, string captured)
		{
			var boss = victim == Prisoner ? Boss : 0x00037cf3u;

			Assert.Equal(captured, Hex(NpcCombatService.StrikeRecord(victim, boss, CreatureKits.ExecutionersFinisher, wireDamage / 100.0)));
		}

		[Fact]
		public void TheFatality_IsTenCentisecondsOnTheBossItself()
		{
			const string captured =
				"6b87e3160000c3500003e5df00004d5fcd000000c3500003e5df00000000000000000000000a00000000000100000000004d5fcd0000005000000000000000000000000000000050000000000a213b57";
			var data = MagicBuffDataCodec.Parse(MagicBuffCodec.Parse(Convert.FromHexString(captured)).Data);

			Assert.Equal(captured, Hex(NpcCombatService.FatalityRecord(Boss, CreatureKits.ExecutionersFinisher, data.CastingLevel, data.ExpiryStamp)));
		}

		[Fact]
		public void TheMarkAndTheFatality_EndNamingTheBoss()
		{
			Assert.Equal("6b87e3160000c3500003e58d00004c2b2e010000c3500003e5df", Hex(NpcCombatService.BuffEndRecord(Prisoner, Boss, CreatureKits.ExecutionersMark.SpellBaseId))); // frame 6229
			Assert.Equal("6b87e3160000c3500003e5df00004d5fcd010000c3500003e5df",
				Hex(NpcCombatService.BuffEndRecord(Boss, Boss, CreatureKits.ExecutionersFinisher.FatalitySpellId))); // frame 6245
		}

		private static string Hex(byte[] body)
		{
			return Convert.ToHexString(body).ToLowerInvariant();
		}
	}
}
