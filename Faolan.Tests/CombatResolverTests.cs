using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.GameServer.Combat;
using Xunit;

namespace Faolan.Tests
{
	// Melee damage is driven by the equipped weapon's min/max (RDB fields 286/285, decoded from the client's
	// GUIGetMin/MaxDamage), not a flat level value. This pins the resolver's weapon-vs-fallback behaviour.
	public class CombatResolverTests
	{
		[Fact]
		public void ArmorMitigation_ReducesDamage_DiminishingAndNeverToZero()
		{
			const uint k = CombatResolver.ArmorHalfMitigation;

			Assert.Equal(100, CombatResolver.ApplyPhysicalMitigation(100, 0)); // no armor = no reduction
			Assert.Equal(50, CombatResolver.ApplyPhysicalMitigation(100, k)); // armor == K halves the hit
			Assert.True(CombatResolver.ApplyPhysicalMitigation(100, k * 9) >= 1); // heavy armor never fully negates
			Assert.True(CombatResolver.ApplyPhysicalMitigation(100, 4000) < CombatResolver.ApplyPhysicalMitigation(100, 1000)); // more armor = less damage
		}

		// A cleave's secondaries take a measured share of the swing: about half for a lone secondary, shrinking with the
		// square root of how many share it (the per-count medians of retail's multi-victim acks, 0.52 / 0.37 / 0.29).
		[Theory]
		[InlineData(1, 0.50)]
		[InlineData(2, 0.354)]
		[InlineData(3, 0.289)]
		[InlineData(4, 0.25)]
		public void Splash_TakesAShrinkingShareOfTheSwing(int secondaries, double expected)
		{
			Assert.Equal(expected, CombatResolver.SplashDamageFactor(secondaries), 3);
		}

		[Fact]
		public void Splash_IsLessThanTheSwing_AndNeverZeroOnALandedHit()
		{
			Assert.Equal(500, CombatResolver.ApplySplash(1000, 1));
			Assert.Equal(354, CombatResolver.ApplySplash(1000, 2));
			Assert.True(CombatResolver.ApplySplash(1000, 1) < 1000); // the primary always takes more
			Assert.Equal(1, CombatResolver.ApplySplash(1, 4)); // a landed splash always shows a number
			Assert.Equal(0, CombatResolver.ApplySplash(0, 1));
			Assert.Equal(CombatResolver.SplashDamageFactor(1), CombatResolver.SplashDamageFactor(0)); // no count reads as one
		}

		[Theory]
		// Retail, rose-neutral (unguarded / 1.2, `--report melee-damage`), against what the formula gives:
		//   level-2 Herald of Xotli, Strength 2, Broken Oar (1342..3130) on a level-2 mob                    retail 8.89   -> 8
		//   level-5 Herald of Xotli, Strength 4, Broken Oar on a level-5 mob                                 retail 10.11  -> 11
		//   level-8 Barbarian, Strength 21 + the weapon's 3, Alley Crusher (the same 1342..3130) on level 8  retail 20.85  -> 21
		//   level-19 Barbarian, Strength 53, Malefic Iron Great Scimitar (995..5637) on a level-17 mob       retail 52.26  -> 56
		[InlineData(1342, 3130, 2, 2u, 2u, 8)]
		[InlineData(1342, 3130, 5, 4u, 5u, 11)]
		[InlineData(1342, 3130, 8, 24u, 8u, 21)]
		[InlineData(995, 5637, 19, 53u, 17u, 56)]
		public void Weapon_ScalesWithStrength_AndMatchesRetail(int min, int max, int level, uint strength, uint targetLevel, int expected)
		{
			Assert.Equal(expected, CombatResolver.ResolveMeleeDamage(min, max, (ushort)level, 50, strength, targetLevel));
		}

		[Fact]
		public void Weapon_StrongerCharacterHitsHarder_WithTheSameWeapon()
		{
			// The same weapon stores the same damage at every level; the wielder is what moves the hit.
			Assert.True(CombatResolver.ResolveMeleeDamage(1342, 3130, 8, 50, 24, 8) > CombatResolver.ResolveMeleeDamage(1342, 3130, 8, 50, 7, 8));
		}

		[Theory]
		[InlineData(10u, 10u, 1.0)]
		[InlineData(15u, 10u, 1.65)] // +5: retail 1.67
		[InlineData(10u, 15u, 0.35)] // -5: retail 0.43, the measured floor
		[InlineData(30u, 10u, 2.3)] // clamped at +10, the last captured gap
		[InlineData(10u, 30u, 0.35)] // clamped at -5
		public void MeleeGapFactor_IsTheMeasuredSlope_ClampedToTheCapturedRange(uint attacker, uint target, double expected)
		{
			Assert.Equal(expected, CombatResolver.MeleeGapFactor(attacker, target), 3);
		}

		[Fact]
		public void Weapon_UnknownTargetLevel_ReadsAsEvenLevel()
		{
			Assert.Equal(CombatResolver.ResolveMeleeDamage(1342, 3130, 6, 50, 10, 6), CombatResolver.ResolveMeleeDamage(1342, 3130, 6, 50, 10));
		}

		[Theory]
		// The formula by hand: 0.55 x weapon average + 0.35 x Dexterity + 0.05 x Combat Rating, x the level-gap factor.
		//   level-13 shooter, Dexterity 52, Combat Rating 11 on a level-11 mob, a level-13 bow (1143..8003)   retail 61.0 -> 55.3
		//   level-80 bow (6439..45076) with no stats, then with a geared shooter's
		[InlineData(1143, 8003, 13, 52u, 11u, 11u, 55.3)]
		[InlineData(6439, 45076, 80, 0u, 0u, 80u, 141.7)]
		[InlineData(6439, 45076, 80, 600u, 400u, 80u, 371.7)]
		public void Shot_IsWeaponPlusDexterityPlusCombatRating(int min, int max, int level, uint dexterity, uint combatRating, uint targetLevel, double expected)
		{
			Assert.Equal(expected, CombatResolver.ResolveRangedDamage(min, max, (ushort)level, 50, dexterity, combatRating, targetLevel), 1);
		}

		[Fact]
		public void Shot_RollsTheWholeHit_NotTheWeaponsRange()
		{
			var low = CombatResolver.ResolveRangedDamage(6439, 45076, 80, 0, 600, 400, 80);
			var average = CombatResolver.ResolveRangedDamage(6439, 45076, 80, 50, 600, 400, 80);
			var high = CombatResolver.ResolveRangedDamage(6439, 45076, 80, 100, 600, 400, 80);

			Assert.Equal(0.73, low / average, 3);
			Assert.Equal(1.27, high / average, 3);
		}

		[Theory]
		[InlineData(20u, 5u, 2.3)] // clamped at +10
		[InlineData(13u, 11u, 1.26)]
		[InlineData(10u, 10u, 1.0)]
		[InlineData(10u, 15u, 1.0)] // -5: retail 1.01
		[InlineData(10u, 16u, 0.2)]
		[InlineData(10u, 17u, 0.05)] // -7: retail 0.043
		[InlineData(10u, 80u, 0.05)]
		public void RangedGapFactor_SlopesBelow_AndFallsOffACliffAbove(uint shooter, uint target, double expected)
		{
			Assert.Equal(expected, CombatResolver.RangedGapFactor(shooter, target), 3);
		}

		[Fact]
		public void RangedCrit_AddsToTheRoseStep_RatherThanMultiplyingIt()
		{
			// A neutral 100 into 030's bare left arc and its three middle shields, plain and with a +100% crit.
			Assert.Equal(120u, CombatResolver.LandedRangedDamage(100, 0, 0, 30, ShieldArc.Left, false));
			Assert.Equal(34u, CombatResolver.LandedRangedDamage(100, 0, 0, 30, ShieldArc.Mid, false));
			Assert.Equal(220u, CombatResolver.LandedRangedDamage(100, 1, 0, 30, ShieldArc.Left, false));
			Assert.Equal(134u, CombatResolver.LandedRangedDamage(100, 1, 0, 30, ShieldArc.Mid, false));
			// A finisher's spell damage takes the rose and not the crit.
			Assert.Equal(151u, CombatResolver.LandedRangedDamage(100, 1, 50, 30, ShieldArc.Mid, false));
			Assert.Equal(1u, CombatResolver.LandedRangedDamage(0.1, 0, 0, 0, ShieldArc.Mid, false));
		}

		[Fact]
		public void RangedCrit_ChanceAndBonus_FollowTheRatings()
		{
			Assert.True(CombatResolver.IsRangedCriticalHit(0, 439));
			Assert.False(CombatResolver.IsRangedCriticalHit(0, 440));
			Assert.True(CombatResolver.IsRangedCriticalHit(500, 2039));
			Assert.False(CombatResolver.IsRangedCriticalHit(500, 2040));
			Assert.False(CombatResolver.IsRangedCriticalHit(1_000_000, 7500)); // capped
			Assert.Equal(0.87, CombatResolver.RangedCritBonus(0), 3);
			Assert.Equal(1.05, CombatResolver.RangedCritBonus(600), 3);
		}

		[Fact]
		public void Shot_WithoutWeaponDamage_FallsBackToTheLevelCurve()
		{
			Assert.Equal(CombatResolver.ResolveSpellDamage(0, 10), CombatResolver.ResolveRangedDamage(null, null, 10, 50, 100, 100, 10));
		}

		[Fact]
		public void Crit_ChanceRisesWithCriticalRating_IsCapped_AndDamageScalesWithCritDamageRating()
		{
			Assert.Equal(CombatResolver.BaseCritChancePercent, CombatResolver.CritChancePercent(0)); // no gear = base chance
			Assert.True(CombatResolver.CritChancePercent(1000) > CombatResolver.CritChancePercent(100)); // more Critical Rating = more crits
			Assert.Equal(CombatResolver.MaxCritChancePercent, CombatResolver.CritChancePercent(1_000_000)); // capped

			// A roll below the chance crits; at/above does not.
			Assert.True(CombatResolver.IsCriticalHit(0, CombatResolver.BaseCritChancePercent - 1));
			Assert.False(CombatResolver.IsCriticalHit(0, CombatResolver.BaseCritChancePercent));

			Assert.Equal(150, CombatResolver.ApplyCritDamage(100, 0)); // base 1.5x with no Critical Damage Rating
			Assert.Equal(245, CombatResolver.ApplyCritDamage(100, 95)); // +95 Critical Damage Rating -> 2.45x
			Assert.True(CombatResolver.ApplyCritDamage(0, 0) >= 1); // floored at 1
		}

		[Fact]
		public void MagicMitigation_UsesProtection_ItsOwnHalfPoint()
		{
			const uint k = CombatResolver.ProtectionHalfMitigation;
			Assert.Equal(100, CombatResolver.ApplyMagicMitigation(100, 0)); // no Protection = no reduction
			Assert.Equal(50, CombatResolver.ApplyMagicMitigation(100, k)); // Protection == K halves the hit
			Assert.True(CombatResolver.ApplyMagicMitigation(100, k * 9) >= 1); // never fully negates
		}

		[Fact]
		public void Unarmed_IsTheMeasuredPunch()
		{
			// The measured anchors, rose-neutral, rounded to display units (1.98, 6.53, 8.46, 10.31, 49.15, 85.09).
			Assert.Equal(2, CombatResolver.ResolveUnarmedDamage(1));
			Assert.Equal(7, CombatResolver.ResolveUnarmedDamage(2));
			Assert.Equal(8, CombatResolver.ResolveUnarmedDamage(3));
			Assert.Equal(10, CombatResolver.ResolveUnarmedDamage(5));
			Assert.Equal(49, CombatResolver.ResolveUnarmedDamage(52));
			Assert.Equal(85, CombatResolver.ResolveUnarmedDamage(80));
			Assert.Equal(2, CombatResolver.ResolveUnarmedDamage(0)); // level 0 reads as 1
			Assert.Equal(85, CombatResolver.ResolveUnarmedDamage(90)); // past the last anchor holds it
		}

		[Fact]
		public void Unarmed_InterpolatesBetweenAnchors()
		{
			// Level 4 is halfway between 8.46 and 10.31; level 30 is 25/47 of the way from 10.31 to 49.15 (30.97).
			Assert.Equal(9, CombatResolver.ResolveUnarmedDamage(4));
			Assert.Equal(31, CombatResolver.ResolveUnarmedDamage(30));
			for (ushort level = 2; level <= 80; level++)
				Assert.True(CombatResolver.ResolveUnarmedDamage(level) >= CombatResolver.ResolveUnarmedDamage((ushort)(level - 1)));
		}

		[Fact]
		public void Unarmed_UnguardedArcIsRetailsUnguardedPunch()
		{
			// Retail's level-80 punch into an unguarded arc landed 102.11 (outcome 0x16): the anchor times the rose's +20%.
			var unguarded = CombatShieldRose.ApplyArcMitigation((uint)CombatResolver.ResolveUnarmedDamage(80), CombatShieldDistribution.Pack(3, 0, 0), ShieldArc.Mid);
			Assert.Equal(102u, unguarded);
		}

		[Fact]
		public void NoWeapon_FallsBackToTheLevelPlaceholder()
		{
			// Unarmed, or no imported weapon damage, falls back to the level curve (20 + level*5).
			Assert.Equal(20 + 10 * 5, CombatResolver.ResolveMeleeDamage(null, null, 10));
			Assert.Equal(CombatResolver.ResolveSpellDamage(0, 8), CombatResolver.ResolveMeleeDamage(null, null, 8));
		}

		[Fact]
		public void SpellDamage_AddsMagicDamageFlat()
		{
			var baseDmg = CombatResolver.ResolveSpellDamage(123, 10);
			var geared = CombatResolver.ResolveSpellDamage(123, 10, 52); // +52 Magic Damage (a Royal Signet's worth)

			Assert.Equal(baseDmg + 52, geared);
			Assert.Equal(baseDmg, CombatResolver.ResolveSpellDamage(123, 10)); // no gear = base
		}

		// The percent step the spell-line feat boost and the combo feat bonuses share, so the two cannot drift
		// on rounding or on the floor rule. The unit is hundredths of a percent - 3000 is +30%.
		[Theory]
		[InlineData(100, 0, 100)] // no bonus is the identity, not a x1 round-trip
		[InlineData(100, 3000, 130)]
		[InlineData(100, 10000, 200)]
		[InlineData(100, -5000, 50)]
		public void PercentBonus_ScalesAFinishedNumber(int damage, int percentHundredths, int expected)
		{
			Assert.Equal(expected, CombatResolver.ApplyPercentBonus(damage, percentHundredths));
		}

		// A debuff-shaped negative floors at 1: an attack that stops dealing damage entirely would read as a miss,
		// which is a different thing from a heavily debuffed hit.
		[Fact]
		public void PercentBonus_NeverTakesADamagingHitToZero()
		{
			Assert.Equal(1, CombatResolver.ApplyPercentBonus(100, -10000));
			Assert.Equal(1, CombatResolver.ApplyPercentBonus(100, -50000));
		}

		// A spell states its own crit chance, in hundredths of a percent - 250 is 2.50%, the modal value, and
		// what `Fires of Gehenna` and `Shockstrike` carry. The caster's Critical Rating adds on the melee curve
		// (rating/10 percent = rating x 10 hundredths).
		[Theory]
		[InlineData(250u, 0u, 250)]
		[InlineData(250u, 30u, 550)]
		[InlineData(1500u, 0u, 1500)]
		public void SpellCritChance_IsTheSpellsOwnPlusTheCastersRating(uint spellChance, uint rating, int expected)
		{
			Assert.Equal(expected, CombatResolver.SpellCritChanceHundredths(spellChance, rating));
		}

		// The load-bearing negative. A spell whose record states no chance does not crit at all - it does not fall
		// back to the melee base. That base exists because everyone crits sometimes with a weapon; extending it here
		// would give the 20,278 spell records that say nothing a 5% crit on no evidence, and the whole value of the
		// field is that the client is saying which spells crit.
		[Fact]
		public void SpellCritChance_IsZeroWhenTheRecordStatesNone()
		{
			Assert.Equal(0, CombatResolver.SpellCritChanceHundredths(0, 0));
			Assert.Equal(0, CombatResolver.SpellCritChanceHundredths(0, 500)); // even for a heavily crit-geared caster
		}

		// The chance is capped by the same ceiling a swing's is, so a rating stack cannot make every cast a crit.
		[Fact]
		public void SpellCritChance_IsCapped()
		{
			Assert.Equal(CombatResolver.MaxCritChancePercent * 100, CombatResolver.SpellCritChanceHundredths(250, 100_000));
		}

		// The spell's own bonus is over 100%, so 5000 = +50% = the 1.5x this file already assumed - which is what
		// makes the field a corroboration of `BaseCritDamagePercent` rather than a replacement for it.
		[Fact]
		public void SpellCritDamage_ModalValueReproducesTheBaseCrit()
		{
			Assert.Equal(CombatResolver.ApplyCritDamage(200, 0), CombatResolver.ApplySpellCritDamage(200, 5000, 0));
			Assert.Equal(300, CombatResolver.ApplySpellCritDamage(200, 5000, 0));
		}

		// A record stating none takes that base; a bigger bonus hits harder; and the caster's Critical Damage Rating
		// adds a point per percent either way.
		[Theory]
		[InlineData(200, 0u, 0u, 300)] // no field -> the 1.5x base
		[InlineData(200, 10000u, 0u, 400)] // +100%
		[InlineData(200, 5000u, 50u, 400)] // +50% plus 50 rating
		public void SpellCritDamage_ScalesTheHit(int damage, uint spellCritDamage, uint rating, int expected)
		{
			Assert.Equal(expected, CombatResolver.ApplySpellCritDamage(damage, spellCritDamage, rating));
		}

		// Roughly half the carriers hold a bare `1` on one or both columns. It is not special-cased, and this is
		// the gate that says it does not need to be: read literally, a 1 is a 0.01% chance of a crit worth +0.01%,
		// which is a spell that does not meaningfully crit - self-consistent, and never a crit that hits for less
		// than a normal hit.
		[Fact]
		public void SpellCrit_TheBareOneSentinelIsHarmlessReadLiterally()
		{
			Assert.Equal(1, CombatResolver.SpellCritChanceHundredths(1, 0));
			Assert.Equal(200, CombatResolver.ApplySpellCritDamage(200, 1, 0));
		}

		// The client's own rule, recovered from FUN_01118ce0 and confirmed independently by RDB field 847 -
		// docs/rdb/spell-scaling.md. Wisdom for every caster; Intelligence for the three classes the client
		// special-cases; and the rate is TKW_MagicalDpsAbilityModifier = 0.6, truncated (the client's CVTTSS2SI).
		[Theory]
		[InlineData(ConanClass.Necromancer, CharacterStatId.Intelligence)]
		[InlineData(ConanClass.Demonologist, CharacterStatId.Intelligence)]
		[InlineData(ConanClass.HeraldOfXotli, CharacterStatId.Intelligence)]
		[InlineData(ConanClass.PriestOfMitra, CharacterStatId.Wisdom)]
		[InlineData(ConanClass.TempestOfSet, CharacterStatId.Wisdom)]
		[InlineData(ConanClass.DarkTemplar, CharacterStatId.Wisdom)]
		[InlineData(ConanClass.Assassin, CharacterStatId.Wisdom)]
		public void MagicDamage_ScalesOffTheClassAttribute_AtTheClientsTweakedRate(ConanClass @class, CharacterStatId expected)
		{
			Assert.Equal(expected, CombatResolver.MagicDamageAttribute(@class));

			// Intelligence 110, Wisdom 40 - deliberately unequal, so the two branches cannot both pass by accident.
			var attributes = new VitalAttributes(Strength: 20, Constitution: 30, Intelligence: 110, Wisdom: 40, Dexterity: 50);
			var score = expected == CharacterStatId.Intelligence ? 110u : 40u;

			Assert.Equal(score * 600 / 1000, CombatResolver.ResolveMagicDamage(0, @class, attributes));
			// The worn-gear rating is added flat on top of the attribute term, not scaled by it.
			Assert.Equal(52 + score * 600 / 1000, CombatResolver.ResolveMagicDamage(52, @class, attributes));
		}

		// RDB field 847 is a per-spell override of the class rule - the six Demonologist spells that scale off Wisdom
		// where their class scales off Intelligence. 0 means "no override", not "no scaling".
		[Fact]
		public void MagicDamage_SpellScalingAttribute_OverridesTheClassRule()
		{
			var attributes = new VitalAttributes(Strength: 200, Constitution: 30, Intelligence: 110, Wisdom: 40, Dexterity: 50);

			Assert.Equal(CharacterStatId.Intelligence, CombatResolver.MagicDamageAttribute(ConanClass.Demonologist));
			Assert.Equal(CharacterStatId.Wisdom,
				CombatResolver.MagicDamageAttribute(ConanClass.Demonologist, (uint)CharacterStatId.Wisdom));

			Assert.Equal(110u * 600 / 1000, CombatResolver.ResolveMagicDamage(0, ConanClass.Demonologist, attributes));
			Assert.Equal(40u * 600 / 1000,
				CombatResolver.ResolveMagicDamage(0, ConanClass.Demonologist, attributes, (uint)CharacterStatId.Wisdom));
			// The Conqueror's five Strength-scaled records: an attribute outside the caster pair still resolves.
			Assert.Equal(200u * 600 / 1000,
				CombatResolver.ResolveMagicDamage(0, ConanClass.Conqueror, attributes, (uint)CharacterStatId.Strength));
		}

		[Fact]
		public void Weapon_NeverDealsLessThanOne_AndLevelZeroMapsToOne()
		{
			Assert.True(CombatResolver.ResolveMeleeDamage(1, 1, 0) >= 1);
		}

		[Fact]
		public void Weapon_RollInterpolatesMinToMax()
		{
			// roll 0 -> min end, 100 -> max end, 50 -> midpoint (the default). Strength 0 leaves only the base term.
			var atMin = CombatResolver.ResolveMeleeDamage(1000, 5000, 1, 0);
			var atMax = CombatResolver.ResolveMeleeDamage(1000, 5000, 1, 100);
			var atMid = CombatResolver.ResolveMeleeDamage(1000, 5000, 1);

			Assert.Equal(2, atMin); // 10 x 0.15 = 1.5, rounded away from zero
			Assert.Equal(8, atMax); // 50 x 0.15 = 7.5
			Assert.Equal(CombatResolver.ResolveMeleeDamage(1000, 5000, 1, 50), atMid); // default == midpoint
			Assert.True(atMin < atMax);
		}

		[Fact]
		public void Weapon_BetterWeaponHitsHarder_AtTheSameStrength()
		{
			var dagger = CombatResolver.ResolveMeleeDamage(257, 1802, 10, 50, 20, 10);
			var greatsword = CombatResolver.ResolveMeleeDamage(2393, 13559, 10, 50, 20, 10);

			Assert.True(greatsword > dagger);
		}

		// The client's own mitigation curve, pinned to its GameCode/ArmorMitigation trace (2026-07-26). NecroL80: level 80,
		// gear armour 2017, raw Strength 710 (displayed 71). Both trace points are reproduced, which is what makes this a
		// verification rather than a plausible formula:
		//   with ApprenticeLevel unset:        adjusted -168246 -> Final Mitigation 0.938747
		//   with ApprenticeLevel = level:      adjusted    2157 -> Final Mitigation 0.0982419
		// Two characters, independently: TotalArmorValue = armour + AttributeBonus, where the bonus is
		// ((rawStrength - 10) / 10) * 2.0 = 140 for both (each has raw Strength 710 / displayed 71).
		[Theory]
		[InlineData(2017u, 0.0982419)] // NecroL80      - client: TotalArmorValue 2157, Final Mitigation 0.0982419
		[InlineData(1903u, 0.0930497)] // DemoL80      - client: TotalArmorValue 2043, Final Mitigation 0.0930497
		public void MitigationFraction_ReproducesTheClientsOwnTrace(uint armour, double expected)
		{
			Assert.Equal(expected, CombatResolver.MitigationFraction(armour, 80, 710), 6);
		}

		[Fact]
		public void MitigationFraction_IsLevelNormalised_SoTheSameArmourMitigatesLessAsYouLevel()
		{
			// This is the property the old `K / (armor + K)` constant could not express at all.
			var atL20 = CombatResolver.MitigationFraction(2017, 20, 710);
			var atL80 = CombatResolver.MitigationFraction(2017, 80, 710);

			Assert.True(atL20 > atL80, $"L20 {atL20:F4} should mitigate more than L80 {atL80:F4}");
		}

		[Fact]
		public void MitigationFraction_SwitchesToTheAsymptoticBranchOnceArmourPassesTheLevelTarget()
		{
			// target = level * 137.225; below it the client uses (adjusted/target) * 0.5, at/above it
			// adjusted/(target+adjusted) - which is continuous at the boundary (both give 0.5).
			const uint level = 10;
			var target = (uint)(level * CombatResolver.TargetArmorPerLevel);

			Assert.Equal(0.5, CombatResolver.MitigationFraction(target, level), 3);
			Assert.True(CombatResolver.MitigationFraction(target * 4, level) > 0.5);
			Assert.True(CombatResolver.MitigationFraction(target * 4, level) < CombatResolver.MaxMitigationFraction + 1e-9);
		}

		[Fact]
		public void ApplyPhysicalMitigation_WithNoLevel_KeepsTheOldCurve()
		{
			// Callers that do not know the defender's level (NPC-on-NPC, tests) must not silently get 0 mitigation.
			Assert.Equal(50, CombatResolver.ApplyPhysicalMitigation(100, CombatResolver.ArmorHalfMitigation));
		}

		[Fact]
		public void ApplyPhysicalMitigation_NeverFullyNegatesAHit()
		{
			Assert.True(CombatResolver.ApplyPhysicalMitigation(10, 999999, 80, 5000) >= 1);
		}

		[Fact]
		public void MitigationFraction_ZeroArmourOrZeroLevel_IsNoMitigation()
		{
			Assert.Equal(0, CombatResolver.MitigationFraction(0, 80, 710));
			Assert.Equal(0, CombatResolver.MitigationFraction(2017, 0, 710));
		}

		// The magical twin, pinned to the two magical lookups in the same client trace. NecroL80, level 80, so the target
		// is 80 * 46.0625 = 3685; the client logs no intermediates on this branch, so these were solved from the final
		// fraction and cross-checked against the logged AdjustedRoll - and both `adjusted` values land on exactly the
		// Protection scores from her character sheet, which is what confirms the branch and the target.
		[Theory]
		[InlineData(80u, 342u, 0.0464043, 90.7191)] // NecroL80  L80 - Protection Cold / Electrical / Fire
		[InlineData(80u, 55u, 0.00746269, 98.5075)] // NecroL80  L80 - Protection Holy / Unholy
		[InlineData(80u, 270u, 0.036635, 92.673)] // DemoL80  L80 - a second character, different Protection
		[InlineData(80u, 119u, 0.0161465, 96.7707)] // DemoL80  L80
		// Level 23 - the case that actually tests the level normalisation, since the target is level * 46.0625
		// (1059.4375 here, not 3685). The four L80 rows above cannot distinguish a per-level target from a constant.
		[InlineData(23u, 13u, 0.0061355, 98.7729)] // AssassinL23 L23 assassin
		// NB AssassinL23's other protection group solves to 19.5 - fractional - so it cannot be expressed here: the client's
		// protection is not necessarily integral (roll 98.1594 -> final 0.009203 -> adjusted 19.500). Our uint-based
		// API therefore rounds; a defender with a half-point of protection mitigates a hair less than the client says.
		public void ProtectionMitigationFraction_ReproducesTheClientsMagicalLookups(uint level, uint protection, double expectedFraction, double expectedAdjustedRoll)
		{
			var fraction = CombatResolver.ProtectionMitigationFraction(protection, level);

			Assert.Equal(expectedFraction, fraction, 5);
			// the client's AdjustedRoll is 100 - (adjusted / target * 100), which the same numbers must reproduce
			// 4 decimals, matching the precision the client prints: the exact value is 98.507462686..., logged as 98.5075.
			Assert.Equal(expectedAdjustedRoll, 100.0 - protection / (level * CombatResolver.TargetProtectionPerLevel) * 100.0, 4);
		}

		[Fact]
		public void ProtectionMitigatesHarderThanArmourAtEqualRating_BecauseItsPerLevelTargetIsLower()
		{
			// 46.0625 vs 137.225: the same rating is worth ~3x as much against magic as against melee.
			Assert.True(CombatResolver.ProtectionMitigationFraction(500, 80) > CombatResolver.MitigationFraction(500, 80));
		}

		[Fact]
		public void ApplyMagicMitigation_WithNoLevel_KeepsTheOldCurve()
		{
			Assert.Equal(50, CombatResolver.ApplyMagicMitigation(100, CombatResolver.ProtectionHalfMitigation));
		}

		// The mana a cast costs is the client's own formula over RDB field 132, not a level placeholder,
		// and which of its two modes applies is stated by bit 2 of the record's flags word rather than guessed from
		// the magnitude. The numbers are the shipped catalog's - Ice Strike (Rank 6) carries 9 with the bit set, Dark
		// Knowledge (Rank 4) 42200 with it clear - so a regression shows up as a real spell costing the wrong thing.
		[Theory]
		[InlineData(0, 6523, true, 0)] // no field / a literal 0 = free, which is retail's own reading
		[InlineData(9, 6523, true, 587)] // Ice Strike (Rank 6): 9% of the pool
		[InlineData(5, 6523, true, 326)] // Pestilential Blast (Rank 6)
		[InlineData(100, 6523, true, 6523)] // the whole pool
		[InlineData(42200, 6523, false, 422)] // Dark Knowledge (Rank 4): flat, in wire hundredths
		[InlineData(12800, 900, false, 128)] // ...its rank 2, and a flat cost does not scale with the pool
		[InlineData(12800, 6523, false, 128)]
		// The 215 records where the flag and the old `<= 100 is a percent` heuristic disagree are all of this shape:
		// a tiny flat cost the magnitude rule read as a percentage. 1 means 0.01 mana, not 1% of the pool.
		[InlineData(1, 6523, false, 0)]
		public void SpellManaCost_ReadsFieldInTheModeTheRecordStates(int field, uint maxMana, bool isPercent, uint expected)
		{
			Assert.Equal(expected, CombatResolver.ResolveSpellManaCost((ushort)field, maxMana, isPercent));
		}

		[Fact]
		public void SpellManaCost_PercentModeScalesWithTheCasterSoOneSpellCostsMoreAsThePoolGrows()
		{
			// The whole point of the percent mode: Ice Strike is 9% of the pool at every level, so it costs a
			// levelling caster progressively more mana without the catalog carrying a per-level number.
			Assert.Equal(43u, CombatResolver.ResolveSpellManaCost(9, 485, true));
			Assert.Equal(234u, CombatResolver.ResolveSpellManaCost(9, 2604, true));
			Assert.Equal(587u, CombatResolver.ResolveSpellManaCost(9, 6523, true));
		}
	}
}
