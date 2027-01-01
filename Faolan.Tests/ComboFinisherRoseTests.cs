using Faolan.Core.Database.Tables;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.GameServer.Combat;
using Xunit;

namespace Faolan.Tests
{
	// A combo finisher meets the defender's shield rose like any swing. Retail's finisher hits, scored against the
	// victim's last CombatShieldIIR on the arc the hit's own direction code names, land x1.24 / x1.00 / x0.67 / x0.36 of
	// the one-shield hit for 0 / 1 / 2 / 3 guards (1,290 hits, `--report combo-rose`), the same steps as a plain swing.
	// Retail states the finisher as one hit - the swing's ack and DamageResult carry the whole damage, and no StatDamage of
	// the combo's spell follows - so the spell's direct damage rides the swing and the guard meets the sum
	// (ComboFinisher.RollDamage -> CombatService.SendNormalAttackResponse -> CombatService.LandedMeleeDamage).
	public class ComboFinisherRoseTests
	{
		// `Rogue_19_..._Cunning_Strike_VI_dagger` is `UL,UR,UP`: the finisher is the third key, Overhead.
		private static readonly Combo CunningStrike = new() { Id = 229063, Name = "Rogue_19_damagedetaunt_Cunning_Strike_VI_dagger", Actions = "UL,UR,UP", Animation = "" };

		private static ComboSwing Finisher(SwingDirection? key)
		{
			return new ComboSwing(CunningStrike, 2, 3, 0, 0, key);
		}

		[Fact]
		public void AFinisherWithNoDirectionAbility_StrikesTheArcOfItsOwnKey()
		{
			// No ability on the tail (a combo step names none): the key the player pressed is the zone.
			Assert.Equal(ShieldArc.Mid, CombatShieldRose.ArcOf(CombatShieldRose.SwingDirectionOf(0, Finisher(SwingDirection.Overhead))));
			Assert.Equal(ShieldArc.Right, CombatShieldRose.ArcOf(CombatShieldRose.SwingDirectionOf(0, Finisher(SwingDirection.UpperLeft))));
		}

		[Fact]
		public void ADirectionAbilityOnTheTail_WinsOverTheComboKey()
		{
			Assert.Equal(SwingDirection.UpperRight, CombatShieldRose.SwingDirectionOf(769095, Finisher(SwingDirection.Overhead)));
		}

		[Fact]
		public void AComboWithNoKeySequence_FallsBackToOverhead()
		{
			Assert.Equal(SwingDirection.Overhead, CombatShieldRose.SwingDirectionOf(0, Finisher(null)));
			Assert.Equal(SwingDirection.Overhead, CombatShieldRose.SwingDirectionOf(0, null));
		}

		// The finisher's whole hit on its arc: retail's measured steps are the swing's own, over swing and spell together.
		[Theory]
		[InlineData(300u, 120u)] // no guard on Mid: +20%
		[InlineData(111u, 100u)] // one guard: neutral
		[InlineData(021u, 67u)] // two guards
		[InlineData(030u, 34u)] // three guards: -66%
		public void AFinishersWholeHit_MeetsTheRoseOnTheArcItsSwingStruck(uint rose, uint expected)
		{
			var arc = CombatShieldRose.ArcOf(CombatShieldRose.SwingDirectionOf(0, Finisher(SwingDirection.Overhead)));
			Assert.Equal(expected, CombatService.LandedMeleeDamage(30, 0, 70, rose, arc, pvp: false));
		}

		// One number: the swing and the finisher's spell damage are summed before the guard, not mitigated apart and
		// rounded twice - and a swing that carries nothing is the plain swing.
		[Fact]
		public void AFinishersHit_IsTheSwingPlusTheSpell_InOneNumber()
		{
			Assert.Equal(CombatShieldRose.ApplyArcMitigation(13 + 29, 021, ShieldArc.Mid), CombatService.LandedMeleeDamage(13, 0, 29, 021, ShieldArc.Mid, pvp: false));
			Assert.Equal(CombatShieldRose.ApplyArcMitigation(13, 021, ShieldArc.Mid), CombatService.LandedMeleeDamage(13, 0, 0, 021, ShieldArc.Mid, pvp: false));
			Assert.Equal(13u, CombatService.LandedMeleeDamage(13, 0, -5, 0, ShieldArc.Mid, pvp: false));
		}

		// A player defender switches the guard to the PvP column for the whole hit as well.
		[Fact]
		public void AFinishersHitOnAPlayer_UsesThePvpColumn()
		{
			Assert.Equal(CombatShieldRose.ApplyArcMitigation(100, 030, ShieldArc.Mid, true), CombatService.LandedMeleeDamage(40, 0, 60, 030, ShieldArc.Mid, pvp: true));
		}

		[Fact]
		public void AFinisherOnAnUnrolledRose_IsUnchanged()
		{
			Assert.Equal(100u, CombatShieldRose.ApplyArcMitigation(100, 0, ShieldArc.Mid));
		}
	}
}
