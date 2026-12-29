using System;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Combat;

namespace Faolan.GameServer.Combat
{
	/// <summary>
	///     Combat math: damage, mitigation, crit and the per-level NPC curves.
	/// </summary>
	/// <remarks>
	///     <para>
	///         Every constant here is one of two things, and the comment on each says which. A <b>measured</b> one is
	///         derived from the capture corpus with its sample size recorded; change it only with new evidence, and name
	///         the capture. A <b>provisional</b> one is plausible rather than decoded, because the real formula is
	///         server-side GDB; tune it in-client freely.
	///     </para>
	///     <para>
	///         Re-derive the measured ones with:
	///     </para>
	///     <code>
	///     dotnet run --project Faolan.Importer -- --report npc-damage --captures &lt;data-repo&gt;/Captures
	///     </code>
	///     <para>
	///         It joins every captured damage record to the attacker's and target's spawn level and prints
	///         hits/min/median/mean/max per level per damage school, with the sample size beside each number, so a row
	///         built on four hits is visibly not a curve.
	///     </para>
	///     <para>
	///         The two damage packets are different things, which is why censusing one as the other reports no magical
	///         NPCs at all:
	///     </para>
	///     <list type="bullet">
	///         <item>DamageResultIIR 0xFEC4158A - the melee hit. One per swing, large: 91..133 at level 1.</item>
	///         <item>
	///             StatDamageIIR 0xE9F24184 - spell hits and damage-over-time ticks. Small and repeating (8, 8, 8...)
	///             for a bleed, large for a real cast. Its post-<c>delta</c> word is the damage school, not a stat id.
	///         </item>
	///     </list>
	///     <para>
	///         Both are sent in both directions, so one report measures NPC-&gt;player and player-&gt;NPC.
	///     </para>
	///     <para>
	///         Damage, spawn health and player health share one unit, which is what lets a damage constant be read
	///         against <c>NpcSpawn.Health</c> directly. Pairing a hit with the target's next health update does not
	///         establish that - retail pushes only four such pairs in the whole corpus - but the kill does: total damage
	///         dealt to an NPC that died equals the health its own spawn declared, ratio 0.73..1.10.
	///     </para>
	///     <para>
	///         The corpus only reaches level 6 densely: levels 1-6 have hundreds of hits each, above that it is single
	///         digits (level 41: 20 hits spanning 182..28,368; levels 42/44/80: 1-4 hits). The measured curves are
	///         extrapolated past level 6, so the high end is not verified.
	///     </para>
	/// </remarks>
	public static class CombatResolver
	{
		// Provisional. Nothing in the corpus separates a crit from a big hit - DamageResult carries no crit flag (the
		// two trailing words are always 0), so a crit is just a larger number and cannot be counted. It is measurable
		// in-client, though: the retail client's combat log (`/logcombat on`) labels them - "%s hit %s for %d points
		// of damage. Critical Hit!" - so this constant and BaseCritDamagePercent are waiting on a log, not a decode.
		// See docs/subsystems/combat.md.
		public const int BaseCritChancePercent = 5; // everyone crits sometimes, even with no Critical Rating gear

		// Critical-hit tuning, driven by the decoded crit stats: Critical Rating (0x138) is the chance, Critical Damage
		// Rating (0x2C7) the magnitude. A crit multiplies the hit and rides the wire as DamageResult type 3 (2 = normal,
		// 3 = crit or big hit - capture-derived, CombatEffectBuilder). Provisional for the same reason as the chance:
		// unmeasurable from the wire, because a crit is not labelled as one.
		public const int BaseCritDamagePercent = 150; // a crit with no Critical Damage Rating hits for 1.5x

		public const int MaxCritChancePercent = 75;

		// The divisor turning the raw RDB weapon-damage template values (fields 286/285 = min/max) into display units,
		// the same /100 as the vitals. It is a unit, not a tuning knob: what a swing actually lands is this times the
		// measured strength and level-gap terms below (ResolveMeleeDamage).
		public const int WeaponDamageScale = 100;

		// Player melee, fitted to retail (`--report melee-damage --out <dir>`, plain swings into an unguarded arc
		// divided by the rose's 1.2): hit = weapon average x (MeleeBasePermille + MeleePerRootStrengthPermille x
		// sqrt(Strength)) / 1000 x the level-gap factor. 375 hits on 12 weapons and 8 classes, levels 1-19; median
		// |log error| 0.145. Fitted with each weapon left out in turn, the held-out weapon is predicted at 0.86..1.30 of
		// retail for every weapon with more than 8 hits (Broken Oar 0.97, Alley Crusher 1.13, Saddur's Scimitar 0.94,
		// Innkeeper's Longsword 0.86, Malefic Iron Great Scimitar 0.92, Noxious Bronze Claymore 1.30, Pirate Cutlass
		// 1.24).
		//
		// The square root is what the high levels demand: a term linear in Strength fits levels 1-14 as well but
		// over-predicts the level 15-19 longsword and great scimitar by ~30% (0.65..0.87 held out), because Strength
		// keeps growing while the hit does not. sqrt and log(1+Strength) fit every level band evenly (0.14..0.17 on
		// either side of level 10); sqrt is the simpler of the two.
		//
		// The weapon's stored damage is not the item's power on its own: the Broken Oar (item level 1) and the Alley
		// Crusher (item level 5) store the same 1342..3130, and retail's Alley Crusher hits harder only because its
		// wielders are higher level and stronger. The client's own damage tooltip (CoreCombatManager::GUIGetMinDamage,
		// 0x743890) combines the same weapon numbers with DamageMultiplier 0x348, the WeaponAttribute 0x3CC bonus and
		// GenericDamageModifier 0x36B, but retail never sends those stats, so the server-side formula is measured here
		// rather than decoded.
		//
		// Strength is the attacker's display Strength (class base plus gear). The fit read only the class base and the
		// weapon's own Strength, so a character wearing more Strength gear lands a little above the fit. What is left
		// per weapon (the two-handers above the line, the longsword below) is consistent with that unseen gear or a
		// per-weapon-type term, which the corpus cannot yet separate.
		public const int MeleeBasePermille = 150;
		public const int MeleePerRootStrengthPermille = 162;

		// Each level the target sits below the attacker adds 13% to a player's swing, and each level above takes 13% off
		// - the same slope both ways. Measured within (player, level, weapon) groups, where the weapon and Strength
		// cancel: relative to the group's own gap-0/1 hits, +3 levels lands 1.23x, +5 1.67x, +6 1.73x, +10 2.58x, and
		// -5 0.43x (`--report melee-damage`; 309 hits in 21 groups). Clamped to the measured range, -5..+10, because
		// nothing past either end is captured. This is not the mob-on-player curve (LevelGapPercent), which is flat
		// and then falls off a cliff.
		public const int MeleeGapPercentPerLevel = 13;
		public const int MeleeGapMinLevels = -5;
		public const int MeleeGapMaxLevels = 10;

		// Player bow, crossbow and thrown shots, fitted to retail (`--report ranged-damage`, plain shots with the rose's
		// step divided out): hit = (55% of the weapon's average + 35% of Dexterity + 5% of Combat Rating) x the roll x the
		// level-gap factor. 21,612 hits by 117 shooters of 10 classes; the free fit reads 0.554 / 0.353 / 0.0503. With each
		// shooter left out of the fit in turn the held-out shooters are predicted without bias (x1.01) at a median error
		// of 12% (level-80 rangers 9%). Below level 80 the evidence is thin: nine shooters, median error 24%. The report
		// scores this code itself: retail / model 0.99 over 84 shooters, median error 11%.
		//
		// The terms add. The melee shape - weapon x a strength factor - reads four times too high for a level-80
		// non-ranger with either attribute in it, because most of a geared shooter's hit does not come from the weapon.
		// One set of constants serves every class; adding a Strength term gains nothing.
		//
		// Combat Rating is the summed item stat 0x36B, unscaled; Dexterity the display score, class base plus gear.
		// Another player's spawn states what they wear but not their buffs or feats, so those are part of the error.
		public const int RangedWeaponPercent = 55;
		public const int RangedDexterityPercent = 35;
		public const int RangedCombatRatingPercent = 5;

		// A shot varies by +/-27% of the whole hit, evenly, and not by the weapon's min..max: the ratio between a
		// shooter's consecutive hits on one target spreads the same whether the weapon is a quarter of the hit or three
		// quarters of it (median |ln ratio| 0.14..0.16 throughout), where a min..max roll would go from 0.10 to 0.29.
		// 15,689 consecutive pairs: quartiles 0.074 / 0.159 / 0.274 against this roll's 0.073 / 0.160 / 0.274.
		public const int RangedRollSpreadPercent = 27;

		// A shot at a target below the shooter gains melee's 13% a level, to the same +10. At a target above there is no
		// slope but a cliff: five levels up still lands in full (7 shooters, 2,103 hits, median 1.01), seven up lands
		// 4.3%, and 16, 19 and 31 up 4.8..5.5%. Two to four up are uncaptured for a plain shot and read as the full hit
		// either side of them; six up is uncaptured too and takes the mob-on-player table's 20% [V0: inferred].
		public const int RangedGapFullLevels = 5;
		public const double RangedGapSixAboveFactor = 0.2;
		public const double RangedGapFarAboveFactor = 0.05;

		// A ranged critical is labelled on the wire - outcome 1 in the shot's ack - so both halves are measured. The
		// chance at level 80 over 65 shooters is 4.4% plus 0.032% per point of Critical Rating. The bonus adds to the
		// shield rose's rather than multiplying it: over 4,574 crits, hit / neutral less the rose step is 1.02 / 1.04 /
		// 1.07 / 1.09 into 0 / 1 / 2 / 3 shields. By shooter it is 87% plus 0.03% per point of Critical Damage Rating.
		public const int RangedBaseCritChanceHundredths = 440;
		public const double RangedCritChanceHundredthsPerRating = 3.2;
		public const double RangedBaseCritBonus = 0.87;
		public const double RangedCritBonusPerRating = 0.0003;

		// The half-mitigation point for the fallback armor curve: the total armor rating at which incoming physical
		// damage is halved. Provisional, and only reached when the defender's level is unknown - MitigationFraction,
		// the client's own formula with the client's own tweak-table coefficients, is the real path.
		//
		// The client's physical branch (damage types 1/2/3/8, FUN_0113ba00, log tag GameCode/ArmorMitigation) is:
		//   TotalArmorValue         = clamp0( (C3*0.01 + 1.0)*armor(0x1c0) + (Strength(0x324)-10)*0.1*C4 )  (+ invuln 0x1c6 when flagged)
		//   ApprenticeAdjustedArmor = (2.0 - level(0x36)/stat(0x3c5)) * TotalArmorValue
		//   MitigationModification  = (ApprenticeAdjustedArmor / (level * C1)) * 100      // a percent
		//
		// The four coefficients read 0.0 in the image because they are filled at runtime from the client's tweak table
		// (RDB 1000516); XrefsTo finds only reads of them. Their roles and the branch each is used from pair them
		// one-to-one:
		//     0x02d24704  physical divisor        TWK_TargetPerLevelArmor         137.225
		//     0x02d24714  magical divisor         TWK_TargetPerLevelProtection     46.0625
		//     0x02d24724  magical ability weight  TWK_ProtectionAbilityModifier     0.5
		//     0x02d24734  physical ability weight TWK_ArmorAbilityModifier          2.0
		//
		// The percent term `(x * 0.01 + 1.0) * rating` is BonusArmor (0x1c2) on the physical branch and BonusProtection
		// (0x14e) on the magical one, and passing 0 for it is correct rather than a gap: a census of the [2][9] region
		// across all 3,317 item templates (`--report region-stat-census`) finds neither id on a single item, so nothing
		// in the item set grants an armour percentage and the term is always 1.0.
		public const uint ArmorHalfMitigation = 2000;

		// What retail puts in `StatDamageIIR.SpellBaseId` for the stat ids 0, 5 and 10: nothing. Measured over the
		// corpus - 3,059 of 3,061 such records carry 0 (all 50 with statId 10, all 2,892 with statId 0, all 119 with
		// statId 5); the two exceptions name an id absent from the whole spell catalog.
		//
		// That population does not include health, and health is the one that moves the bar. Measured over statId
		// 0x1B (27) on the player's own handle - 434 records across the corpus - retail names a real spell in 391 of
		// them. The only combination it ever pairs with 0 is school 12, the world as the damage source (all 43, which
		// is exactly the school-12 count): a fall or a hazard, which genuinely has no spell behind it.
		//
		// So use this constant for a stat the measurement covers, and the real base id for a health record, because
		// that is what retail states. A zeroed id does not void the record - the client's apply (`StatDamageIIR_t`
		// slot 2, `FUN_008d5960`) touches `spellBaseId` only under `if (deathReason == 10)` and the health write above
		// it runs unconditionally - but there is no reason to send one where retail sends a spell.
		public const uint RetailSpellBaseId = 0;

		// TWK_ArmorAbilityModifier and TWK_TargetPerLevelArmor from the client's own tweak table (RDB 1000516,
		// docs/rdb/client-tweak-table.md). These are retail's values, not tunable guesses.
		public const double ArmorAbilityModifier = 2.0;
		public const double TargetArmorPerLevel = 137.225;

		// The magical twins, from the same tweak table: TWK_ProtectionAbilityModifier / TWK_TargetPerLevelProtection.
		public const double ProtectionAbilityModifier = 0.5;
		public const double TargetProtectionPerLevel = 46.0625;

		// Never let armour fully negate a hit. The client's closed form cannot reach 1.0 on its own (its high branch is
		// asymptotic), so this only guards a pathological input.
		public const double MaxMitigationFraction = 0.95;

		// An NPC's armour reducing a player's hit cannot be sourced from captures: retail decides it server-side and
		// never puts it on the wire. Three independent checks say so, so this is not simply a failed search: the
		// stat-update IIR carries no armour-family stat (448/451/454 and the two Bonus percents) in 6,024 packets over
		// 29 distinct stat ids (tools/capture/scan_npc_armor_stat.py); the spawn's own CharacterStats message has no
		// armour field at all; and its `generic_stats` array - the only other place a per-NPC stat could ride - is
		// empty on all 11,373 captured NPC spawns (`--report npc-generic-stats`). The client RDB ships no NPC stat
		// tables either.
		//
		// NPC armour therefore has to be modelled, like DefaultNpcMaxHealth below, which is a balance decision rather
		// than a decode. The principled default if it lands: retail's tweak table defines the armour a level is
		// targeted at (TWK_TargetPerLevelArmor x level) and MitigationFraction gives exactly 50% at that value, so
		// `npcArmor = level * TargetArmorPerLevel * k` ties the curve to retail's scale with one tunable k.
		//
		// Player-side mitigation is wired: the client's own armour and protection reduce incoming damage in
		// WorldSimulation.

		// The half-mitigation point for the fallback magic-damage curve (Protection rating 0x1C3). Protection values are
		// much smaller than armor (a high piece ~185 against armor ~1500), so the half-point is lower. Provisional; tune
		// in-client.
		public const uint ProtectionHalfMitigation = 400;

		// The steady civilian-baseline slope past the last anchor (L40->60 grow ~53 HP/level), used to extrapolate.
		private const uint NpcHpPerLevelAboveCap = 53;

		// Captured civilian-baseline HP per level (NpcSpawns.Health; HP is level-derived - the same value recurs across
		// unrelated creatures, e.g. level 20 -> 933 for 43 NPCs, level 40 -> 2217 for 109). HP is piecewise-linear
		// between the anchors, and validates to under 1% at unsampled levels (level 35 -> 1953, level 45 -> 2482,
		// level 11 -> 386 against a captured 382).
		//
		// This is also why NpcSpawn.Health spans 9 to 1,108,500 without being broken: retail's world holds two
		// populations. Ordinary mobs follow this curve (a level-1 is 63, a level-10 is 318) while guards, bosses and
		// target dummies carry thousands to millions and are not meant to die, so a per-level average over
		// NpcSpawn.Health mixes the two and means nothing.
		private static readonly (uint Level, uint Hp)[] NpcHpAnchors = [(1, 63), (5, 150), (10, 318), (15, 658), (20, 933), (30, 1688), (40, 2217), (50, 2746), (60, 3276)];

		/// <summary>
		///     The share of a swing's damage each secondary victim of a cleave takes: half the swing for a lone secondary,
		///     falling with the square root of how many share the splash. Measured.
		/// </summary>
		/// <remarks>
		///     <para>
		///         Retail's swing ack lists every victim, the selected target first (all 1,941 multi-victim player swings
		///         across the corpus and the local captures), so each secondary's damage reads directly against the
		///         primary's in the same swing. The median ratio by secondary count (<c>--report melee-splash</c>):
		///     </para>
		///     <code>
		///     secondaries  swings  median per secondary   0.5/sqrt(n)
		///          1        1,529        0.52                0.50
		///          2          338        0.37                0.35
		///          3           61        0.29                0.29
		///          4           11        0.18                0.25
		///     </code>
		///     <para>
		///         The spread around each median is wide (the middle half of the one-secondary swings runs 0.38..0.67)
		///         because every victim takes its own critical roll and its own shield mitigation, so the factor applies
		///         to the swing's damage before either, and each secondary rolls the rest for itself. The ratio does not
		///         move with the swing's direction (0.45..0.55 across all five) or between captures (0.37..0.53).
		///     </para>
		///     <para>
		///         The shipped tweak <c>Combat_{PvE,PvP}DamageReductionMainOnSplash</c> = 1 is not this: the client
		///         registers it and never reads it, and its value is a no-op under any reading.
		///     </para>
		/// </remarks>
		/// <param name="secondaryCount">How many secondaries the swing hits; zero or less is treated as one.</param>
		public static double SplashDamageFactor(int secondaryCount)
		{
			return SplashLoneSecondaryFactor / Math.Sqrt(Math.Max(1, secondaryCount));
		}

		/// <summary>What a lone secondary takes of the swing (the one-secondary median, 0.52 over 1,529 swings).</summary>
		public const double SplashLoneSecondaryFactor = 0.5;

		/// <summary>
		///     A secondary victim's share of a swing's <paramref name="swingDamage" /> (before its crit and mitigation),
		///     floored at 1 so a landed splash always shows a number.
		/// </summary>
		public static int ApplySplash(int swingDamage, int secondaryCount)
		{
			return swingDamage <= 0
				? 0
				: Math.Max(1, (int)Math.Round(swingDamage * SplashDamageFactor(secondaryCount), MidpointRounding.AwayFromZero));
		}

		// The critical-hit damage: the normal hit scaled by (base 1.5x + the attacker's Critical Damage Rating, each
		// point ~ +1%). So more Critical Damage Rating -> harder crits. Floored at 1.
		public static int ApplyCritDamage(int damage, uint criticalDamageRating)
		{
			return Math.Max(1, damage * (BaseCritDamagePercent + (int)criticalDamageRating) / 100);
		}

		// A spell's own critical chance, in hundredths of a percent, plus what the caster's Critical Rating adds on the
		// same curve a swing uses. RDB field 147 `SpellCriticalChance`; 250 is 2.50%, its modal value.
		//
		// A spell whose record states no chance does not crit at all, rather than falling back to the melee base. That
		// base exists because everyone crits sometimes with a weapon; extending it to the 20,278 spell records that
		// state nothing would grant every one of them a 5% crit on no evidence, where the 1,224 that do state one are
		// the client saying which spells crit and how often.
		public static int SpellCritChanceHundredths(uint spellCriticalChanceHundredths, uint criticalRating)
		{
			return spellCriticalChanceHundredths == 0
				? 0
				: Math.Min(MaxCritChancePercent * 100, (int)spellCriticalChanceHundredths + ((int)criticalRating * 10));
		}

		// The critical damage of a spell hit: the spell's own bonus over 100%, plus the caster's Critical Damage
		// Rating at a point per percent (the melee rule).
		//
		// RDB field 129 `SpellCriticalDamage` is that bonus in hundredths of a percent, and its modal value - 5000 on
		// 607 of the 1,228 records that carry it - is +50%, i.e. the same 1.5x <see cref="BaseCritDamagePercent" />
		// assumes, so the client's spell table corroborates that constant. A record stating none takes the base.
		public static int ApplySpellCritDamage(int damage, uint spellCriticalDamageHundredths, uint criticalDamageRating)
		{
			var bonusHundredths = spellCriticalDamageHundredths > 0
				? (int)spellCriticalDamageHundredths
				: (BaseCritDamagePercent - 100) * 100;

			return Math.Max(1, (int)((long)damage * (PercentScale + bonusHundredths + ((int)criticalDamageRating * 100)) / PercentScale));
		}

		/// <summary>
		///     Reduces incoming magic damage by the defender's aggregated Protection rating - the magical mirror of
		///     armor mitigation, with the same diminishing-returns curve and its own half-point.
		/// </summary>
		public static int ApplyMagicMitigation(int rawDamage, uint protection, uint level = 0, uint attribute = 0)
		{
			if (level == 0)
				return Mitigate(rawDamage, protection, ProtectionHalfMitigation); // no level known: the fallback curve

			return Math.Max(1, (int)Math.Round(rawDamage * (1.0 - ProtectionMitigationFraction(protection, level, attribute))));
		}

		/// <summary>
		///     Reduces incoming physical damage by the defender's armour, using the client's own curve.
		/// </summary>
		/// <remarks>
		///     <para>
		///         The curve is level-normalised against a per-level target, so the same armour rating mitigates
		///         progressively less as the defender levels.
		///     </para>
		///     <para>
		///         Verified against the live client's GameCode/ArmorMitigation trace, which prints every intermediate.
		///         Two independent data points reproduce to seven decimals - NecroL80, level 80, armour 2017 plus a 140
		///         attribute bonus:
		///     </para>
		///     <code>
		///     apprentice level 1:  adjusted -168246 -&gt; Final Mitigation 0.938747
		///     apprentice level 80: adjusted    2157 -&gt; Final Mitigation 0.0982419
		///     </code>
		/// </remarks>
		public static double MitigationFraction(uint armorRating, uint level, uint strength = 0, double bonusArmorPercent = 0)
		{
			return MitigationFraction(armorRating, level, strength, bonusArmorPercent, TargetArmorPerLevel, ArmorAbilityModifier);
		}

		/// <summary>
		///     The magical twin of the armour curve: the same shape against a different per-level target.
		/// </summary>
		/// <remarks>
		///     <para>
		///         Verified against the same client trace, on the two magical lookups it logged for NecroL80 at level 80
		///         (target = 80 x 46.0625 = 3685). The magical branch does not log its intermediates - only the shared
		///         Roll and Final Mitigation - so these were solved back from the final fraction and cross-checked
		///         against the logged AdjustedRoll:
		///     </para>
		///     <code>
		///     Protection 342 (Cold/Electrical/Fire): final 0.0464043,  AdjustedRoll 90.7191
		///     Protection  55 (Holy/Unholy):          final 0.00746269, AdjustedRoll 98.5075
		///     </code>
		///     <para>
		///         Both adjusted values come out as exactly the Protection scores on that character's sheet, and both
		///         rolls match <c>100 - adjusted/target*100</c> to six figures, so the branch, the target and the curve
		///         are all pinned.
		///     </para>
		///     <para>
		///         <paramref name="attribute" /> is Intelligence for damage types 4/5/10 and Wisdom for 6/7; which of the
		///         two the client reads is per damage type. It contributes nothing in practice today because the client's
		///         stat store carries the baseline 10 for those attributes rather than the sheet's computed totals. The
		///         term is kept because it is what the client computes.
		///     </para>
		/// </remarks>
		public static double ProtectionMitigationFraction(uint protection, uint level, uint attribute = 0, double bonusProtectionPercent = 0)
		{
			return MitigationFraction(protection, level, attribute, bonusProtectionPercent, TargetProtectionPerLevel, ProtectionAbilityModifier);
		}

		private static double MitigationFraction(uint rating, uint level, uint attribute, double bonusPercent, double targetPerLevel, double abilityModifier)
		{
			if (rating == 0 || level == 0)
				return 0;

			// Strength adds armour at 0.1 per point above the baseline 10, scaled by TWK_ArmorAbilityModifier = 2.0. The
			// attribute is at the x10 raw wire scale, so a displayed 71 is 710 - that is what makes the trace's
			// AttributeBonus 140 come out exactly: ((710 - 10) / 10) x 2.
			var attributeBonus = attribute > 10
				? (attribute - 10) / 10.0 * abilityModifier
				: 0;
			var total = (bonusPercent * 0.01 + 1.0) * rating + attributeBonus;

			// (2.0 - level / apprenticeLevel) x total. An un-mentored character's apprentice level is its own level, so
			// the term is 1.0. ApprenticeLevel must therefore be sent as the character's level; left unset the client
			// computes 2 - 80/1 = -78.
			var target = level * targetPerLevel;

			// The client's closed form, taken when its ARMOR_MITIGATION table has no matching row - which on this build
			// is always: the table loads but the vector the lookup walks is empty, so it logs "No mitigation entry
			// found" and falls through. This is therefore the client's effective behaviour, not a degraded path. A build
			// that ships rows interpolates a (Min,Max) pair instead (docs/subsystems/combat.md).
			var fraction = total >= target
				? total / (target + total)
				: total / target * 0.5;

			return Math.Clamp(fraction, 0, MaxMitigationFraction);
		}

		/// <summary>Applies <see cref="MitigationFraction" /> to a hit. Floors at 1 so a hit is never fully negated.</summary>
		public static int ApplyPhysicalMitigation(int rawDamage, uint armorRating, uint level = 0, uint strength = 0)
		{
			if (level == 0)
				return Mitigate(rawDamage, armorRating, ArmorHalfMitigation); // no level known: the fallback curve

			return Math.Max(1, (int)Math.Round(rawDamage * (1.0 - MitigationFraction(armorRating, level, strength))));
		}

		// Crit chance from the attacker's aggregated Critical Rating: base + rating/10 (geared Critical Rating ~ 30-75
		// -> a meaningful bump), capped. Provisional scaling.
		public static int CritChancePercent(uint criticalRating)
		{
			return Math.Min(MaxCritChancePercent, BaseCritChancePercent + (int)(criticalRating / 10));
		}

		// Whether a swing crits, given the attacker's Critical Rating and a 0..99 roll (the caller supplies the roll so
		// this stays pure/testable; CombatService rolls with Random.Shared).
		public static bool IsCriticalHit(uint criticalRating, int rollPercent)
		{
			return rollPercent < CritChancePercent(criticalRating);
		}

		/// <summary>
		///     NPC max health from its level: piecewise-linear over the captured baseline anchors, +53 per level beyond
		///     the last. Level 0 maps to the level-1 value.
		/// </summary>
		/// <remarks>
		///     Tougher creatures are a multiplier on this in retail; without per-creature data the civilian baseline is
		///     the best single estimate.
		/// </remarks>
		public static uint NpcMaxHealthForLevel(uint level)
		{
			var lvl = level == 0
				? 1u
				: level;

			if (lvl <= NpcHpAnchors[0].Level)
				return NpcHpAnchors[0].Hp;

			for (var i = 1; i < NpcHpAnchors.Length; i++)
			{
				if (lvl > NpcHpAnchors[i].Level)
					continue;

				var (l0, h0) = NpcHpAnchors[i - 1];
				var (l1, h1) = NpcHpAnchors[i];
				return h0 + (uint)((ulong)(h1 - h0) * (lvl - l0) / (l1 - l0)); // linear interpolation
			}

			var last = NpcHpAnchors[^1];
			return last.Hp + (lvl - last.Level) * NpcHpPerLevelAboveCap;
		}

		/// <summary>
		///     A player's armed swing, in display units, before the crit and the defender's shield rose.
		/// </summary>
		/// <remarks>
		///     <para>
		///         The weapon roll (<paramref name="rollPercent" /> 0..100 interpolates min..max; the default 50 is the
		///         midpoint) over <see cref="WeaponDamageScale" />, times the strength term
		///         (<see cref="MeleeBasePermille" /> + <see cref="MeleePerRootStrengthPermille" /> x sqrt(Strength), per mille) and the level-gap
		///         factor (<see cref="MeleeGapFactor" />). The constants and their evidence are on the fields.
		///     </para>
		///     <para>
		///         With no weapon damage (a weapon whose RDB damage was not imported) it falls back to the level-scaled
		///         spell placeholder, which is not measured.
		///     </para>
		/// </remarks>
		/// <param name="strength">The attacker's display Strength (<c>WorldEntity.AttributeScore</c>).</param>
		/// <param name="targetLevel">The defender's level; 0 (unknown) reads as the attacker's own, so no gap term.</param>
		public static int ResolveMeleeDamage(int? weaponMinDamage, int? weaponMaxDamage, ushort casterLevel, int rollPercent = 50, uint strength = 0, uint targetLevel = 0)
		{
			var level = casterLevel == 0
				? (ushort)1
				: casterLevel;

			if (weaponMinDamage is not { } min || weaponMaxDamage is not ({ } max and > 0))
				return ResolveSpellDamage(0, level);

			var roll = Math.Clamp(rollPercent, 0, 100);
			var rolled = (min + (max - min) * roll / 100.0) / WeaponDamageScale; // interpolate min..max
			var strengthTerm = (MeleeBasePermille + MeleePerRootStrengthPermille * Math.Sqrt(strength)) / 1000.0;
			var gap = MeleeGapFactor(level, targetLevel == 0 ? level : targetLevel);
			return Math.Max(1, (int)Math.Round(rolled * strengthTerm * gap, MidpointRounding.AwayFromZero));
		}

		/// <summary>
		///     The level-gap factor on a player's swing: 1 + <see cref="MeleeGapPercentPerLevel" />% per level the target
		///     is below the attacker (less per level above), clamped to the measured -5..+10 range.
		/// </summary>
		public static double MeleeGapFactor(uint attackerLevel, uint targetLevel)
		{
			var gap = Math.Clamp((long)Math.Max(1u, attackerLevel) - Math.Max(1u, targetLevel), MeleeGapMinLevels, MeleeGapMaxLevels);
			return 1 + MeleeGapPercentPerLevel / 100.0 * gap;
		}

		/// <summary>
		///     A player's bow, crossbow or thrown shot, in display units and unrounded, before the crit and the defender's
		///     shield rose (<see cref="LandedRangedDamage" />).
		/// </summary>
		/// <remarks>
		///     The constants and their evidence are on the fields. A weapon whose RDB damage was not imported falls back
		///     to the level-scaled spell placeholder, which is not measured.
		/// </remarks>
		/// <param name="rollPercent">0..100, across +/-<see cref="RangedRollSpreadPercent" />% of the hit; 50 is the average.</param>
		/// <param name="dexterity">The shooter's display Dexterity (<c>WorldEntity.AttributeScore</c>).</param>
		/// <param name="combatRating">The shooter's summed Combat Rating.</param>
		/// <param name="targetLevel">The defender's level; 0 (unknown) reads as the shooter's own, so no gap term.</param>
		public static double ResolveRangedDamage(int? weaponMinDamage, int? weaponMaxDamage, ushort shooterLevel, int rollPercent = 50, uint dexterity = 0, uint combatRating = 0,
			uint targetLevel = 0)
		{
			var level = Math.Max((ushort)1, shooterLevel);
			if (weaponMinDamage is not { } min || weaponMaxDamage is not ({ } max and > 0))
				return ResolveSpellDamage(0, level);

			var weapon = (min + (double)max) / 2 / WeaponDamageScale;
			var average = (RangedWeaponPercent * weapon + RangedDexterityPercent * (double)dexterity + RangedCombatRatingPercent * (double)combatRating) / 100;
			var roll = 1 + RangedRollSpreadPercent / 100.0 * (Math.Clamp(rollPercent, 0, 100) - 50) / 50;
			return average * roll * RangedGapFactor(level, targetLevel == 0 ? level : targetLevel);
		}

		/// <summary>The level-gap factor on a player's shot: a slope at targets below the shooter, a cliff at targets above.</summary>
		public static double RangedGapFactor(uint shooterLevel, uint targetLevel)
		{
			var gap = (long)Math.Max(1u, shooterLevel) - Math.Max(1u, targetLevel);
			return gap switch
			{
				>= 0 => 1 + MeleeGapPercentPerLevel / 100.0 * Math.Min(gap, MeleeGapMaxLevels),
				>= -RangedGapFullLevels => 1,
				-RangedGapFullLevels - 1 => RangedGapSixAboveFactor,
				_ => RangedGapFarAboveFactor
			};
		}

		/// <summary>Whether a shot crits, given the shooter's Critical Rating and a 0..9999 roll.</summary>
		public static bool IsRangedCriticalHit(uint criticalRating, int rollHundredths)
		{
			return rollHundredths < Math.Min(MaxCritChancePercent * 100, RangedBaseCritChanceHundredths + RangedCritChanceHundredthsPerRating * criticalRating);
		}

		/// <summary>What a ranged critical adds, as a share of the neutral hit.</summary>
		public static double RangedCritBonus(uint criticalDamageRating)
		{
			return RangedBaseCritBonus + RangedCritBonusPerRating * criticalDamageRating;
		}

		/// <summary>
		///     The number a landed shot states: the neutral hit with the rose's step and the crit's bonus added together,
		///     plus a combo finisher's spell damage through the rose alone. Never below 1.
		/// </summary>
		/// <param name="critBonus"><see cref="RangedCritBonus" /> on a critical, zero otherwise.</param>
		public static uint LandedRangedDamage(double neutralDamage, double critBonus, int finisherDamage, uint defenderRose, ShieldArc arc, bool pvp)
		{
			var rose = CombatShieldRose.DamageMultiplier(defenderRose, arc, pvp);
			var landed = neutralDamage * (rose + critBonus) + Math.Max(0, finisherDamage) * rose;
			return (uint)Math.Max(1, Math.Round(landed, MidpointRounding.AwayFromZero));
		}

		/// <summary>
		///     A player's bare-handed punch (behaviour 0x11, empty main hand), in display units, before the defender's
		///     shield rose (<see cref="CombatShieldRose.ApplyArcMitigation" />).
		/// </summary>
		/// <remarks>
		///     <para>
		///         Read off <see cref="UnarmedAnchors" /> and interpolated linearly between them; level 0 reads as 1 and a
		///         level past the last anchor takes the last anchor's value.
		///     </para>
		///     <para>
		///         Each anchor is the punch with the rose taken out. At one puncher level every captured punch is one
		///         number times a rose step: x1.2 into an unguarded arc (result outcome 0x16), x1.0 into one shield, x0.67
		///         into two and x0.34 into three - the client's PvE shield table, so the anchor is the one-shield hit,
		///         which the unguarded hit / 1.2 reproduces to within 0.02 and the two lower steps confirm. The most common value
		///         is not the anchor: at level 80 that is the two-shield step. Outcome 0x8 hits (x0.25 on top of the
		///         rose step) and 0x1 hits (+3) are separate effects and are excluded too.
		///     </para>
		///     <para>
		///         Each anchor is the puncher's hit on the nearest-level victim captured: a victim a level higher takes
		///         about 2% less at levels 2-3. Levels between anchors are interpolated, not measured, and class and
		///         level are confounded: levels 1-5 are melee classes, 52 and 80 casters, and at level 3 the ranger's
		///         6.38 sits 25% under the barbarian's 8.46.
		///     </para>
		/// </remarks>
		public static int ResolveUnarmedDamage(ushort level)
		{
			var lvl = Math.Max((ushort)1, level);
			var hundredths = UnarmedAnchors[^1].Hundredths;
			if (lvl <= UnarmedAnchors[0].Level)
				hundredths = UnarmedAnchors[0].Hundredths;
			else
				for (var i = 1; i < UnarmedAnchors.Length; i++)
				{
					if (lvl > UnarmedAnchors[i].Level)
						continue;

					var (l0, h0) = UnarmedAnchors[i - 1];
					var (l1, h1) = UnarmedAnchors[i];
					hundredths = h0 + (h1 - h0) * (lvl - l0) / (double)(l1 - l0);
					break;
				}

			return Math.Max(1, (int)Math.Round(hundredths / 100.0, MidpointRounding.AwayFromZero));
		}

		/// <summary>
		///     The rose-neutral punch by puncher level, in hundredths (the wire's x100). Captured in
		///     multiclass_login_unarmed-punches_level1-80: level 1-3 barbarian on Scavenger Lackey (1), Ehtuu-Agh (2) and the Poachers (2);
		///     level 5 Dark Templar on a Panther (6); level 52 Tempest of Set on Bandits (20-21); level 80 Herald of Xotli
		///     on a Dune Scorpion (72).
		/// </summary>
		internal static readonly (int Level, double Hundredths)[] UnarmedAnchors = [(1, 198), (2, 653), (3, 846), (5, 1031), (52, 4915), (80, 8509)];

		// Damage an NPC's swing deals to a player, measured from retail. Every captured floating number is a
		// DamageResultIIR, and joining it to the attacker's spawn level gives the curve directly (`--report
		// npc-damage`). The physical-school medians, which is what NPC melee is - no captured NPC swing uses a
		// magical school:
		//
		//     level 1   91..133   (486 hits)      level 4   628   (46)
		//     level 2  163..268   (153)           level 5  481..567 (357)
		//     level 3  264..282   (256)           level 6   613   (19)
		//
		// i.e. very close to 100 per level on the beach, which is also ~1.5% of a same-level player's health pool.
		//
		// This is the line, not the curve: above the beach the full hit grows faster than the level (1.5x the line by
		// level 9, 2.0x by 30, 2.8x from 78 - see LevelBandPercent), and a mob below its victim hits for a sliding
		// share of it (LevelGapPercent). Two level-75 templates against a level-80 player land 0.96-0.98 x line, which
		// is the 2.0x band at the gap-5 half, confirmed against the client's own combat log for the same fight
		// (67-92 displayed, wire x100).
		//
		// Ranged mobs on the beach sit near 0.2 of it even at gap 0 (`Poacher Marksman` 0.17, `Bat Pict Archer` 0.21);
		// see RangedPercentAt.
		public const uint NpcAttackDamagePerLevel = 100;

		/// <summary>
		///     An archer's blow at melee range as a percentage of its own shot.
		/// </summary>
		/// <remarks>
		///     Plain blows against plain shots of one creature type on one target in one capture, so level and armour drop
		///     out: 128 such pairings with three or more of each, over 30 types. The median type's blow is 73% of its shot,
		///     fists and weapons alike. [V2]
		/// </remarks>
		public const uint SidearmDamagePercent = 73;

		/// <summary>
		///     The damage an NPC's swing deals to a player, in display units.
		/// </summary>
		/// <remarks>
		///     <para>
		///         <see cref="NpcAttackDamagePerLevel" /> is in wire units and everything this damage lands in is in
		///         display units, so the conversion here is mandatory: <c>NpcHpAnchors</c> starts at 63 for level 1,
		///         <c>NpcSpawn.Health</c> is 63 where the same row's wire <c>Life</c> is 6300,
		///         <see cref="ResolveMeleeDamage" /> already divides by <see cref="WeaponDamageScale" />, and a player's
		///         MaxHealth is the /100 vitals value. Left on the wire scale, a level-1 mob swings 100 into a 63-point
		///         pool and a level-3 swings 300 into a level-1 player's 88 - every hit lethal on contact.
		///     </para>
		///     <para>
		///         The conversion reads the scale off the stat (<c>CharacterStatId.HealthMax.GetScale()</c>) rather than
		///         a second hand-written 100, because this damage is spent against a health pool and must move if that
		///         scale ever does. The measured curve is deliberately left in wire units: its whole evidence base is in
		///         wire numbers, so rewriting it would make every citation on it unreadable. Floored at 1 so a level-1
		///         swing still does something.
		///     </para>
		///     <para>
		///         Sanity, in display units: level 1 deals 1 against a level-1 player's ~88 pool, 1.1% a hit, which is the
		///         ~1.5% of a same-level player's pool the measurement states.
		///     </para>
		/// </remarks>
		/// <param name="npcLevel">The attacker's level, which sets the base curve.</param>
		/// <param name="targetLevel">
		///     Who is being hit: retail's level-gap penalty is applied against this, so pass the defender's level. A
		///     caller measuring the bare per-level curve passes <paramref name="npcLevel" /> for both, which is the
		///     un-penalised case by construction.
		/// </param>
		/// <param name="ranged">Whether the mob shoots rather than swings (<c>NpcWeapon.IsRanged</c>); see RangedPercentAt.</param>
		/// <param name="sidearm">Whether a mob that shoots strikes this one with its sidearm; see <see cref="SidearmDamagePercent" />.</param>
		public static uint ResolveNpcAttackDamage(uint npcLevel, uint targetLevel, bool ranged = false, bool sidearm = false)
		{
			var wire = NpcAttackDamageWire(npcLevel, targetLevel, ranged) * (sidearm ? SidearmDamagePercent : 100u) / 100;
			return Math.Max(1u, wire / CharacterStatId.HealthMax.GetScale());
		}

		/// <summary>
		///     The same curve before the display conversion, i.e. in the units the captures are in.
		/// </summary>
		/// <remarks>
		///     Anything scoring captured damage against the model must use this overload, not
		///     <see cref="ResolveNpcAttackDamage" />: captured damage is a wire number, so comparing it against the
		///     display-unit result is silently off by a factor of 100 and still looks like evidence.
		///     <c>--report npc-damage</c> is the caller this exists for.
		/// </remarks>
		public static uint NpcAttackDamageWire(uint npcLevel, uint targetLevel, bool ranged = false)
		{
			var scale = LevelGapPercent(npcLevel, targetLevel) * (ranged ? RangedPercentAt(npcLevel) : 100u) / 100 * LevelBandPercent(npcLevel) / 100;
			return Math.Max(1u, npcLevel) * NpcAttackDamagePerLevel * scale / 100;
		}

		// The full hit (a mob at or above its victim's level) over the per-level line, by the mob's level. The line is
		// right only on the beach: retail's hit grows faster than the level from there on.
		//
		// Measured with `--report npc-hit-levels`, which takes the victim's level at the moment of each hit, every
		// melee, unarmed and ranged hit on a player at gap 5 or less, divided by the gap slope below so the near-gap
		// hits count as full ones:
		//
		//     levels    full hit x line          hits
		//       1-7     0.83 .. 1.43 (~1.0)     1,803
		//       8       1.40                      119
		//       9-21    1.20 .. 1.81 (~1.5)     8,000+
		//      22-30    1.78 .. 2.14 (~2.0)     2,128
		//      75       1.92 (0.96 at gap 5)       78
		//      78-82    2.81 .. 3.11            ~290      (79's 3.92 is the MiniBoss pair, not modelled)
		//
		// The anchors below follow it, linear between them, and were tuned against every (mob level, victim level) bucket
		// at levels 6-40 with 10 or more hits: 1.5 / 2.0 leaves no overall bias, where 1.7 at 9-21 overshot the
		// same-level fights (level 15: 25 against retail's 17.6, level 20: 34 against 23.6). Archetypes still spread
		// about +-22% around it. 31-74 carry almost no captured hits (31: 23 hits, 42: two)
		// and are held at the 30 and 75 value they agree on. The top band belongs to the level band, not to a creature
		// rank: `Wharf Rat Thug`, `Boros` and `Ravenous Crocodile Follower` are untitled (`NpcStatCore.NpcType = 4`)
		// and hit like the MiniBosses beside them.
		private static uint LevelBandPercent(uint npcLevel)
		{
			if (npcLevel >= TopBandFirstLevel)
				return TopBandDamagePercent;

			var (lowLevel, lowPercent) = LevelBandAnchors[0];
			if (npcLevel <= lowLevel)
				return lowPercent;

			foreach (var (level, percent) in LevelBandAnchors)
			{
				if (npcLevel <= level)
					return (uint)(lowPercent + ((long)percent - lowPercent) * (npcLevel - lowLevel) / (level - lowLevel));

				(lowLevel, lowPercent) = (level, percent);
			}

			return lowPercent;
		}

		// (level, full hit as a percent of the line). The beach holds the line; it rises to 1.5x by the jungle, 2.0x by
		// level 30, and stays there to 77.
		private static readonly (uint Level, uint Percent)[] LevelBandAnchors = [(7, 100), (9, 150), (21, 150), (30, 200), (77, 200)];

		// The first level of the top band: 77 has seven captured hits (2.76), too few to move the knee off 78.
		private const uint TopBandFirstLevel = 78;

		// The top band's factor, from the untitled rows (2.72 / 2.74 / 2.80 / 3.00 over 82 hits).
		private const uint TopBandDamagePercent = 280;

		// A ranged mob on the beach deals about a fifth of what a melee mob of the same level does; above the beach a
		// ranged mob hits like a melee one.
		//
		// The beach factor was measured by joining `--report npc-damage`'s BY ATTACKER rows to each attacker's
		// main-hand weapon class (`Items.SearchCategory`, the client's own catalog value rather than a name match). Its
		// weight is three bow templates, all level 2-4: `Poacher Marksman` 8758 at 0.17 (31 hits), `Poacher Marksman`
		// 13961 at 0.18 (18) and `Bat Pict Archer` 937 at 0.21 (70).
		//
		// Above level 5 the factor is gone. `--report npc-hit-levels` (the victim's level taken at the moment of each
		// hit), bow-holding attackers against the same `level * 100` line:
		//
		//     levels   gap      templates  hits   median x line
		//       1-5    <= 0             4   393   0.18
		//      6-20    <= 0            17   256   1.96
		//      6-20    1-5             15   421   1.52        (melee, same band: 1.26)
		//     21-40    1-5              5   226   1.88        (melee, same band: 1.64)
		//
		// The boundary sits between the beach and the first jungle archers: `Panther Pict Archer` and `Red Hand Sentry`
		// at level 6 land 0.98 and 0.59, `Bat Pict Hunter` 1.37-1.96 from level 11. Applied everywhere, the beach factor
		// turned every archer in the game into a 1-point hit - a level-10 shot is 190 wire, 1.9 displayed.
		private static uint RangedPercentAt(uint npcLevel)
		{
			return npcLevel <= BeachLastLevel ? BeachRangedPercent : 100u;
		}

		// The last level the beach's weak archers occupy.
		private const uint BeachLastLevel = 5;

		// The beach archers' share of a melee hit, from the 119 well-sampled hits above.
		private const uint BeachRangedPercent = 19;

		// Retail's level-gap penalty: a mob below its victim hits for less, and the drop is a slope that turns into a
		// floor - half at a five-level gap, a fifth at six, ~6% from seven down. Returned as a percent so the arithmetic
		// above stays integral. A mob above the player is not amplified: gaps -1 to -3 measure 1.68-1.80 x line against
		// 1.40 at gap 0, which the level band already covers.
		//
		// Measured with `--report npc-hit-levels` (the victim's level at the moment of each hit) as each template's
		// hits at a gap against the same template and level at gap 0 or below, levels 6-40:
		//
		//     gap        1     2     3     4     5     6     7     8+
		//     x own    0.90  0.95  0.69  0.61  0.50  0.16  0.04  0.05      (727 / 281 / 418 / 530 / 286 / 131 / 54 / 186 hits)
		//
		// The high end agrees once the level band is in: three level-75 templates at gap 5 against a level-80 player
		// land 0.96-0.99 x line, which is 2.0 x 0.5; template 15441 at gap 6 lands 0.42 (2.0 x 0.2); gaps 7-21 at
		// levels 59-73 land 0.10-0.14 (2.0 x 0.06). The single strongest piece is that template's own ladder against
		// one level-80 player, by its own level: 729 at 70, 732 at 71, 938 at 73, 3125 at 74, 7402 at 75.
		//
		// This is a measured table, not a recovered rule: retail decides the penalty server-side and the client's tweak
		// table (RDB 1000516) carries no level-difference constant - only TWK_TargetPerLevelArmor/Protection and
		// TWK_Consequence_XPGainDecayRate.
		//
		// Two archetypes sit off this table: beach archers far below it (`Poacher Marksman` 0.17 at gap 0, modelled as
		// `RangedPercentAt`), and a pair of true outliers far above it - `Black Ring Assassin` at 45x (`Normalset` 13,
		// 3.15M health) and `Gaud Guardsman` at 24x (`Normalset` 32, 30.5M health, a city guard). Both carry a large
		// `Normalset` and a health pool two orders up, the shape a skull-tier creature has; neither is modelled.
		public static uint LevelGapPercent(uint npcLevel, uint targetLevel)
		{
			var gap = (long)targetLevel - Math.Max(1u, npcLevel);
			if (gap <= 0)
				return 100;

			return gap < GapPercents.Length ? GapPercents[gap] : FarBelowPercent;
		}

		// Percent of the full hit by gap, 1 through 6 (index 0 unused). Gap 2 takes gap 1's 90: its 0.95 is the smaller
		// sample, and the hit does not grow with the gap.
		private static readonly uint[] GapPercents = [100, 90, 90, 70, 60, 50, 20];

		// The floor, from gap 7 down: 0.04-0.05 x own at levels 6-40, 0.10-0.14 x line (2.0 x 0.06) at levels 59-73.
		private const uint FarBelowPercent = 6;

		/// <summary>
		///     Spell damage: the spell's own stated hit where it has one, plus the caster's aggregated Magic Damage
		///     rating added flat like retail's spell-damage bonus, all scaled by the caster's feat boost for this
		///     spell's line.
		/// </summary>
		/// <remarks>
		///     <para>
		///         <paramref name="spellHit" /> is the per-spell power in display units: the magnitude the spell's own
		///         template states on health, rolled within its stated range at the caster's level. `Ice Strike (Rank 6)`
		///         states -16300..-18950 on stat 27, which is the <i>163-189.5 points of Health</i> the client's own
		///         tooltip renders, so the number is the client's rather than a curve fitted to it.
		///         <c>SpellPoolEffects</c> resolves it - level band, then the ramp inside the band; 2,149 spells carry one.
		///     </para>
		///     <para>
		///         Zero means the spell states no hit, and the flat <c>20 + level*5</c> placeholder answers then. That is
		///         still most casts in practice - an ability with no template row, an NPC cast - so the placeholder is
		///         narrow rather than absent: a spell that states nothing must not fall to 0 damage.
		///     </para>
		///     <para>
		///         <paramref name="spellLinePercentHundredths" /> is the caster's feat boost for this spell's line;
		///         3500 = +35%, what `Decomposition` rank 5 grants every rank of Flesh to Worms. It scales the whole
		///         result, Magic Damage included, because the client's own wording is "Increase to damage or healing on
		///         &lt;spell&gt;" rather than a bonus to one term. Applied last, so the percent is over the finished number.
		///     </para>
		/// </remarks>
		public static int ResolveSpellDamage(uint spellId, ushort casterLevel, uint magicDamage = 0, int spellLinePercentHundredths = 0, int spellHit = 0)
		{
			var level = casterLevel == 0
				? (ushort)1
				: casterLevel;
			var b = spellHit > 0
				? spellHit
				: 20 + level * 5;

			return ApplyPercentBonus(b + (int)magicDamage, spellLinePercentHundredths);
		}

		/// <summary>
		///     A percent bonus stored x100, applied over a finished damage number.
		/// </summary>
		/// <remarks>
		///     Shared by the spell-line feat boost and the combo feat bonuses so the two cannot drift on rounding or on
		///     the floor rule. A debuff-shaped negative can only ever take the hit to 1, never to 0 or below: a boosted
		///     attack that stops dealing damage would read as a miss.
		/// </remarks>
		public static int ApplyPercentBonus(int damage, int percentHundredths)
		{
			return percentHundredths == 0
				? damage
				: Math.Max(1, (int)((long)damage * (PercentScale + percentHundredths) / PercentScale));
		}

		// A percent modifier is stored x100 (3500 = 35.00%), so 100% is 10000.
		private const int PercentScale = 10000;

		// The client's TKW_MagicalDpsAbilityModifier tweak (RDB 1000516; the client's own misspelling of TWK_), in
		// per-mille so the arithmetic stays integral: 0.6 x the caster's scaling attribute is added to their Magic
		// Damage. Recovered from the client rather than fitted - its magic-damage accessor FUN_01118ce0 reads the tweak
		// into XMM0, multiplies by the attribute score and truncates:
		//
		//     MOVSS XMM0, [0x02d24370]     ; the tweak's value (the Tweak_c object at 0x2d24368 + 8)
		//     CALL  0x007184d0             ; attribute score -> XMM0
		//     MULSS XMM0, [ESP+0xc]        ; x tweak
		//     MULSS XMM0, [0x01f24468]     ; x 100 (the wire's hundredths)
		//     CVTTSS2SI EBX, XMM0          ; truncate, not round
		//
		// so `magicDamage = schoolStat + trunc(attribute x 0.6) + flatGearMagicDamage` in display units.
		// See docs/rdb/spell-scaling.md.
		private const uint MagicalDpsAbilityModifierPerMille = 600;

		// Which attribute a caster's magic damage scales off. The client picks it by class, not by spell
		// (FUN_01118ce0): Wisdom for every caster except Necromancer (0x29), Herald of Xotli (0x2B) and Demonologist
		// (0x2C), which use Intelligence.
		//
		// The RDB confirms this independently. Spell property field 847 (Spell.ScalingAttribute) names an attribute per
		// spell, and grouping the 716 records that carry one by their spell line's class reproduces the rule exactly:
		// Necromancer 153, Herald 41 and Demonologist 126 records on Intelligence; Priest of Mitra 32, Tempest of Set
		// 48 and Dark Templar 3 on Wisdom, and the Conqueror's 5 on Strength - a non-caster taking the physical branch.
		//
		// `spellScalingAttribute` is that field and it overrides the class rule, which is the only reason it exists
		// since the class rule already covers every spell. 0, the overwhelming majority of templates, means no
		// override; a Demonologist's six Wisdom-scaled spells are what it is for.
		public static CharacterStatId MagicDamageAttribute(ConanClass casterClass, uint spellScalingAttribute = 0)
		{
			if (spellScalingAttribute != 0)
				return (CharacterStatId)spellScalingAttribute;

			return casterClass is ConanClass.Necromancer or ConanClass.HeraldOfXotli or ConanClass.Demonologist
				? CharacterStatId.Intelligence
				: CharacterStatId.Wisdom;
		}

		/// <summary>
		///     A caster's Magic Damage in display units: the flat rating their worn gear grants, plus the
		///     attribute-scaled term the client adds on top (<see cref="MagicDamageAttribute" /> x 0.6). This is the
		///     value that goes into <see cref="ResolveSpellDamage" />'s <c>magicDamage</c>.
		/// </summary>
		public static uint ResolveMagicDamage(uint gearMagicDamage, ConanClass casterClass, VitalAttributes attributes, uint spellScalingAttribute = 0)
		{
			var score = MagicDamageAttribute(casterClass, spellScalingAttribute) switch
			{
				CharacterStatId.Strength => attributes.Strength,
				CharacterStatId.Constitution => attributes.Constitution,
				CharacterStatId.Intelligence => attributes.Intelligence,
				CharacterStatId.Wisdom => attributes.Wisdom,
				CharacterStatId.Dexterity => attributes.Dexterity,
				_ => 0u
			};

			// Truncating, like the client's CVTTSS2SI - not rounding.
			return gearMagicDamage + score * MagicalDpsAbilityModifierPerMille / 1000;
		}

		// The mana a cast costs, from retail's own formula. The client reads the spell's RDB field 132
		// (Spell.ManaCost, carried raw) in two modes, both of which land in the wire's hundredths and are divided by
		// 100 for display:
		//
		//   percent mode  cost = manaMax * field / 100      Ice Strike 9 -> 9% of the pool
		//   flat mode     cost = field                      Dark Knowledge (Rank 4) 42200 -> 422 mana
		//
		// Which mode is in force is stated by the record, not inferred: bit 2 of the spell record's flags word,
		// imported into Spell.ManaCostIsPercent, is the same bit the client reads at `spell + 0xC8`.
		//
		// A cost of 0 means free, which is retail's reading rather than a gap papered over: the client's property
		// accessor returns 0 for a record with no field 132, and 3,783 of the 5,496 records that do carry it carry a
		// literal 0. A level-scaled fallback would charge mana for the buffs and toggles retail hands out for nothing.
		public static uint ResolveSpellManaCost(ushort spellManaCostField, uint casterMaxMana, bool isPercent) =>
			isPercent
				? (uint)((long)casterMaxMana * spellManaCostField / 100)
				: (uint)(spellManaCostField / 100); // wire hundredths -> the pool's own display units

		private static int Mitigate(int rawDamage, uint rating, uint halfPoint)
		{
			if (rawDamage <= 0 || rating == 0)
				return rawDamage;

			var mitigated = (double)rawDamage * halfPoint / (rating + halfPoint);
			return Math.Max(1, (int)Math.Round(mitigated, MidpointRounding.AwayFromZero));
		}
	}
}
