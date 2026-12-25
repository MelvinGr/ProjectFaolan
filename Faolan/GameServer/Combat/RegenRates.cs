using System;
using Faolan.Core.Enums;
using Faolan.GameServer.World;

namespace Faolan.GameServer.Combat
{
	/// <summary>
	///     The vitals regen rates, per second, in display units: the out-of-combat ones, and the in-combat ("Natural")
	///     ones that replace them during a fight (<see cref="For" />).
	///     <para>
	///         These are not tuned guesses. Each coefficient is a named constant out of the client's own tweak table (RDB
	///         1000516, <c>docs/rdb/client-tweak-table.md</c>) and every result is confirmed byte-for-byte against retail's
	///         own <c>RegenIIR</c> (0x28D0AC99) deltas in the corpus, which carry the rate ×100 - so the corpus pins these
	///         formulas to two decimals, with no rounding slack:
	///     </para>
	///     <list type="table">
	///         <item>
	///             <term>NecroL80 (L80 Necromancer, Con 375 / Str 70)</term>
	///             <description>0.15 × 445 + 20 = 86.75 → captured hp delta <c>8675</c></description>
	///         </item>
	///         <item>
	///             <term>DemoL80 (L80 Demonologist, Con 345 / Str 70)</term>
	///             <description>0.15 × 415 + 20 = 82.25 → captured <c>20353</c> = 8225 + the same 12128 buff term NecroL80's
	///                 <c>20803</c> = 8675 + 12128 carries, so its base is 8225</description>
	///         </item>
	///         <item>
	///             <term>AssassinL23 (L23 Assassin, Con 56 / Str 20 / Dex 79)</term>
	///             <description>health 0.15 × 76 + 20 = 31.40 → <c>3140</c>; stamina 0.15 × 155 + 10 = 33.25 → <c>3325</c>;
	///                 mana 0.38 × (Int 39 + Wis 26) + 0 = 24.70 → <c>2470</c></description>
	///         </item>
	///         <item>
	///             <term>Hakotep (L24 Herald of Xotli, Int 118 / Wis 33, class mana base 20.00)</term>
	///             <description>mana 0.38 × 151 + 20 = 77.38 → captured <c>7738</c> - the second, independent
	///                 confirmation of the mana branch, and the one that pins its base as class data rather than 0</description>
	///         </item>
	///     </list>
	///     <para>
	///         The rate is per second: the median <c>RegenIIR</c> inter-arrival across all 1502 captured packets is 1.00 s
	///         (min 0.77, and the gaps above that are pools already full, not a slower cadence). The character sheet's
	///         "Non Combat Health Regen" row is the same number - it reads the stat and prints <c>value / 100</c> with an
	///         integer divide (client <c>FUN_016d9cb0</c> case 0x116), which is what pins the constants exactly: 86.75 and
	///         82.25 both display as their floor, so a rounding reading of the sheet gives the wrong constant (19.5) and
	///         the truncating one gives 20.
	///     </para>
	///     <para>
	///         The client computes the sheet's row the same way, from its own copy of the same tweaks (verified live:
	///         <c>FUN_0111a520</c> for health / <c>FUN_0111a6e0</c> for stamina read <c>0x02D244A0</c>/<c>B0</c> and
	///         <c>E0</c>/<c>F0</c>/<c>500</c>, all 0.15 in the running process). Its form is
	///         <c>stat(0x116) + Σ mod × (attr − 10) × 0.1 × 100</c>: the pool's regen stat's own value, plus an attribute
	///         "trickledown" on top (hence the sheet's <c>HealthOOCRegenTrickledown</c> tooltip). With attributes at the
	///         ×10 wire scale that is exactly the formulas above, because the wire scale is <c>display × 10 + 10</c> - the
	///         client seeds every attribute to 10 before applying anything, so its <c>(raw − 10) × 0.1</c> is just a
	///         conversion back to display units. And <c>stat(0x116)</c> is the flat term: the client seeds stat 278 to
	///         <b>2000</b> and 279 to <b>1000</b>, i.e. display 20.00 and 10.00. So neither the modifiers nor the flat
	///         terms are fitted - the server's formula and the client's display are the same computation.
	///     </para>
	///     <para>
	///         The rates need the character's total attribute scores, which the client computes locally: retail sends
	///         Strength, Constitution and the rest as a flat 10 in the snapshot stat sheet, so the class/level
	///         attribute base is neither on the wire nor in any of the client's 10005xx data tables. It comes from the
	///         RDB's per-class, per-level class-feat templates (<c>ClassAttributeBaseModule</c>) and reaches this
	///         through <c>WorldEntity.AttributeScore</c>.
	///     </para>
	/// </summary>
	public static class RegenRates
	{
		// TWK_OOCHealthRegenConModifier / TWK_OOCHealthRegenStrModifier, and the same 0.15 on all three
		// TWK_OOCStaminaRegen{Con,Str,Dex}Modifier. The client reads these too, to compute the character sheet's row -
		// see the class remark on how its form reduces to this one.
		public const double OutOfCombatAttributeModifier = 0.15;

		// TWK_OOCManaRegenIntModifier / TWK_OOCManaRegenWisModifier.
		public const double OutOfCombatManaAttributeModifier = 0.38;

		// TWK_NaturalStaminaRegen{Str,Dex,Con}Modifier and TWK_NaturalManaRegen{Int,Wis}Modifier: the in-combat twins. There
		// is no health one.
		public const double NaturalStaminaAttributeModifier = 0.05;
		public const double NaturalManaAttributeModifier = 0.07;

		/// <summary>
		///     How long after the last hit dealt or taken a character stays on the in-combat rates. In the captures of
		///     characters without a health-regen buff, the first full-rate tick comes a median 5.0 s after that hit.
		/// </summary>
		public const double CombatSeconds = 5.0;

		// The flat term each pool adds on top of its attribute sum. It is not in the tweak table - there is no
		// TWK_*RegenBase - but is the pool's regen stat's own seeded value, which the client adds the attribute
		// "trickledown" onto (see the class remark). Read straight off the client: stat 278 seeds to 2000 and 279 to
		// 1000 in the x100 wire scale, i.e. the display 20.00 / 10.00 below, and identical across all four characters
		// observed - including a Necromancer with no stamina pool at all.
		public const double HealthFlatRate = 20.0; // stat 278 seeds to 2000
		public const double StaminaFlatRate = 10.0; // stat 279 seeds to 1000

		// Mana has no universal flat term: unlike health and stamina its base is class data, the class's own value for
		// stat 280 (Non Combat Mana Regen). Observed as never written at all for a level 23 Assassin (so 0), 2000 for a
		// level 24 Herald of Xotli, and 2200 for both level 80 mage classes - a 2000 seed plus 200 from their class
		// template. Callers pass it; 0 is the no-mana-base default rather than a claim that every class has none.
		//
		// Each of those figures has a source. The 2000 is the auto-trained `Mage` feat (Necromancer, Herald of Xotli,
		// Demonologist) and its `Priest` twin, which the client trains off its featclass table at level 1 and never
		// puts on the wire; the 200 is the class progression template, already in ClassAttributeBases. The Assassin's
		// class trains neither. `WorldEntity.NonCombatManaRegenBase` is the sum, and the simulation passes it here.
		public const double ManaFlatRate = 0.0;

		// The ceiling the attribute-plus-flat sum is held under, as a share of the character's max health per second.
		//
		// Measured off the corpus: retail's own-handle `RegenIIR` ticks at a median 1.01 s and carries a median 3.90%
		// of the character's max health per second - p25 3.07%, p75 4.63%. That share is the rule rather than a
		// coincidence of one pool size: the captured pools span 17.2x (13,800 to 237,100 wire) and the share-of-pool
		// reading is the tighter of the two (CV 0.49 against 0.75 for a flat HP/s), which is what makes it
		// identifiable at all.
		//
		// It is a cap rather than a replacement, because the formula below is already right where retail was captured.
		// Every capture is a level 23-80 character, and there the attribute term dominates: a level-80 Necromancer
		// computes 106 HP/s against the 92 HP/s the corpus measures, 4.5% of its 2,371 pool, just under this ceiling.
		//
		// What it bites is the low-level band, which no capture covers. `HealthFlatRate` is a flat 20 HP/s read off the
		// client's own stat 278, and a flat term does not scale down: on a level-4's 202-point pool it alone is 10% of
		// the bar per second - a full bar in 9 s - against the 3.9% that holds across every captured character. Capping
		// at the observed p75 leaves the verified band untouched and pulls the unverified one into the measured range,
		// which is the conservative direction where the evidence stops short of the level in play.
		public const double HealthRegenMaxFractionPerSecond = 0.0463;

		/// <summary>
		///     Health out of combat: Constitution + Strength.
		/// </summary>
		public static double HealthPerSecond(uint constitution, uint strength, uint maxHealth = 0)
		{
			var rate = OutOfCombatAttributeModifier * (constitution + strength) + HealthFlatRate;

			return maxHealth == 0
				? rate // no pool stated, so there is nothing to take a share of
				: Math.Min(rate, maxHealth * HealthRegenMaxFractionPerSecond);
		}

		/// <summary>
		///     Stamina out of combat: Constitution + Strength + Dexterity.
		/// </summary>
		public static double StaminaPerSecond(uint constitution, uint strength, uint dexterity)
		{
			return OutOfCombatAttributeModifier * (constitution + strength + dexterity) + StaminaFlatRate;
		}

		/// <summary>
		///     Mana out of combat: Intelligence + Wisdom, at the higher 0.38 modifier, plus the class's mana-regen base in display
		///     units - the class's stat 280, which the simulation supplies from
		///     <c>WorldEntity.NonCombatManaRegenBase</c>. See <see cref="ManaFlatRate" />.
		/// </summary>
		public static double ManaPerSecond(uint intelligence, uint wisdom, double classManaBase = ManaFlatRate)
		{
			return OutOfCombatManaAttributeModifier * (intelligence + wisdom) + classManaBase;
		}

		/// <summary>Stamina in combat: the attribute sum at the natural modifier, with no flat term.</summary>
		public static double NaturalStaminaPerSecond(uint constitution, uint strength, uint dexterity)
		{
			return NaturalStaminaAttributeModifier * (constitution + strength + dexterity);
		}

		/// <summary>Mana in combat: the attribute sum at the natural modifier, without the class base.</summary>
		public static double NaturalManaPerSecond(uint intelligence, uint wisdom)
		{
			return NaturalManaAttributeModifier * (intelligence + wisdom);
		}

		/// <summary>
		///     The three pools' rates for a player, in or out of combat.
		/// </summary>
		/// <remarks>
		///     The Natural Health/Mana/Stamina Regen that gear and buffs grant belongs to the in-combat rate alone. A level
		///     13 barbarian goes from 6.55 stamina a second in combat to 26.35 out of it: the second is the plain
		///     out-of-combat rate for 109 attribute points, and the first is those points at 0.05 plus 1.10 that the second
		///     does not carry. Health has no attribute term in combat, so only a grant moves it, which is how the
		///     barbarian's Blood Rage ranks heal mid-fight (2.66, 5.31 and 7.97 a second up to level 20).
		/// </remarks>
		public static (double Health, double Mana, double Stamina) For(WorldEntity entity, uint maxHealth, bool inCombat)
		{
			uint strength = entity.AttributeScore(CharacterStatId.Strength),
				constitution = entity.AttributeScore(CharacterStatId.Constitution),
				dexterity = entity.AttributeScore(CharacterStatId.Dexterity),
				intelligence = entity.AttributeScore(CharacterStatId.Intelligence),
				wisdom = entity.AttributeScore(CharacterStatId.Wisdom);

			return inCombat
				? (entity.NaturalHealthRegen,
					NaturalManaPerSecond(intelligence, wisdom) + entity.NaturalManaRegen,
					NaturalStaminaPerSecond(constitution, strength, dexterity) + entity.NaturalStaminaRegen)
				: (HealthPerSecond(constitution, strength, maxHealth),
					ManaPerSecond(intelligence, wisdom, entity.NonCombatManaRegenBase),
					StaminaPerSecond(constitution, strength, dexterity));
		}

		/// <summary>
		///     The whole points a rate yields over <paramref name="elapsedSeconds" />, keeping the fraction in
		///     <paramref name="carry" /> for the next tick: in combat a low-level rate is around one point a second, where
		///     rounding each tick would be off by half.
		/// </summary>
		public static uint Gain(double perSecond, double elapsedSeconds, ref double carry)
		{
			if (perSecond <= 0 || elapsedSeconds <= 0)
				return 0;

			carry += perSecond * elapsedSeconds;
			var whole = Math.Floor(carry + 1e-9);
			carry = Math.Max(0, carry - whole);
			return (uint)whole;
		}

		/// <summary>
		///     A per-second display rate turned into the whole display points gained over
		///     <paramref name="elapsedSeconds" />. Never negative.
		/// </summary>
		/// <remarks>
		///     The wire scale is x100, so a fractional rate is not lost: the caller multiplies by 100 for the RegenIIR
		///     delta.
		/// </remarks>
		public static uint Gain(double perSecond, double elapsedSeconds)
		{
			return perSecond <= 0 || elapsedSeconds <= 0
				? 0u
				: (uint)Math.Max(0, (int)Math.Round(perSecond * elapsedSeconds));
		}
	}
}
