using System.Collections.Generic;
using System.Numerics;
using Faolan.Core.Enums;

namespace Faolan.GameServer.World
{
	/// <summary>The fights of the Black Castle (map 3001).</summary>
	/// <remarks>
	///     <para>
	///         Every cast was captured beginning and keeps its record; its clock is the captured one. The damage is what a
	///         level 41 group took, seven to nine levels above the creatures. The radius of each area is a guess. [V0]
	///         [V2: two captures of a level 41 barbarian's group, map 3001; Remuses was fought three times there and never killed.]
	///     </para>
	///     <para>
	///         Remuses' protection and the mantises it wakes are <see cref="RemusesMantises" />, and the Protector the Eyes
	///         of Set call is <see cref="EyesOfSet" />. Fenyang only swings, and what
	///         his swings leave on their target is not carried, nor is the Mutation's Hellish Inferno: neither is a cast.
	///     </para>
	/// </remarks>
	internal static class BlackCastleKits
	{
		public const uint Remuses = 9967, EnthralledMantis = 14758;

		private static readonly Vector3[] HarbingerSpots = [new(310.9f, 48.1f, 340.3f), new(306.0f, 48.1f, 335.4f), new(301.2f, 48.1f, 339.0f), new(302.0f, 48.1f, 343.2f), new(306.5f, 48.1f, 345.4f)];

		/// <summary>The Ravenous Defiler's Cursed: 11.5 s in, then every 19.8 s. It takes 141 as it lands and 45 every 2 s.</summary>
		public static readonly CreatureCastAttack DefilerCursed = new(66765, 210215, 17f, 10, 30)
			{ Damage = 141, School = DamageSchool.Unholy, Debuff = new CastDebuff([210215], 1000) { TickSeconds = 2.0, TickDamage = 45, School = DamageSchool.Unholy }, IntervalSeconds = 19.8, FirstSeconds = 11.5 };

		/// <summary>Its Ghostly Rain on everyone round it: 14.8 s in, then every 20.4 s. Retail begins it again 5.3 s after each and breaks that one off.</summary>
		public static readonly CreatureCastAttack DefilerRain = new(66765, 210450, 15f, 250, 10)
			{ OnSelf = true, Area = 8f, HitSpellId = 210444, Damage = 248, School = DamageSchool.Unholy, IntervalSeconds = 20.4, FirstSeconds = 14.8 };

		/// <summary>The Malefic Mutation's Malefic Leech: 12.4 s in, then every 31.1 s. While it lasts, 5.5 s, it takes a tenth of the mana and stamina of everyone round it each second.</summary>
		public static readonly CreatureCastAttack MutationLeech = new(66765, 3815832, 0f, 300, 0)
			{ OnSelf = true, Damage = 0, BuffCentiseconds = 550, BuffPulse = new CreatureCastAttack(66765, 3815833, 0f, 0, 0) { Area = 10f, Damage = 0, DrainPercent = 10, IntervalSeconds = 1.0 }, IntervalSeconds = 31.1, FirstSeconds = 12.4 };

		/// <summary>The Creature of Havoc's Blasphemous Ruin on its target and whoever stands by them, in turn with Pestilential Blast.</summary>
		public static readonly CreatureCastAttack HavocRuin = new(52738, 3154661, 17f, 300, 0)
			{ Area = 5f, HitSpellId = 3154660, Damage = 643, School = DamageSchool.Unholy };

		/// <summary>Its Pestilential Blast.</summary>
		public static readonly CreatureCastAttack HavocBlast = new(52738, 3154428, 17f, 250, 0)
			{ Damage = 424, School = DamageSchool.Unholy, FirstSeconds = 7.2 };

		/// <summary>Its Unimaginable Terror on everyone round it, 3 s of fear: 10.7 s in, then every 37.3 s.</summary>
		public static readonly CreatureCastAttack HavocTerror = new(52738, 3154724, 0f, 200, 35)
			{ OnSelf = true, Area = 10f, HitSpellId = 3156529, Damage = 24, School = DamageSchool.Unholy, Debuff = new CastDebuff([3156529], 300), IntervalSeconds = 37.3, FirstSeconds = 10.7 };

		/// <summary>Its Flesh to Worms: 13.1 s in, then every 27.3 s.</summary>
		public static readonly CreatureCastAttack HavocWorms = new(52738, 3154429, 25f, 300, 20)
			{ Damage = 250, School = DamageSchool.Electrical, Debuff = new CastDebuff([3154429], 1200), IntervalSeconds = 27.3, FirstSeconds = 13.1 };

		/// <summary>Grimask's Shockblast on his target and whoever stands by them, in turn with Shockstrike.</summary>
		public static readonly CreatureCastAttack GrimaskShockblast = new(52738, 3148110, 17f, 300, 0)
			{ Area = 5f, HitSpellId = 3148111, Damage = 667, School = DamageSchool.Electrical, FirstSeconds = 6.5 };

		/// <summary>His Shockstrike.</summary>
		public static readonly CreatureCastAttack GrimaskShockstrike = new(52738, 3148072, 25f, 250, 0)
			{ Damage = 416, School = DamageSchool.Electrical, FirstSeconds = 1.5 };

		/// <summary>His Shock: as the fight opens, then every 22.3 s.</summary>
		public static readonly CreatureCastAttack GrimaskShock = new(52738, 3148074, 17f, 100, 6)
			{ Damage = 89, School = DamageSchool.Electrical, IntervalSeconds = 22.3 };

		/// <summary>His Knockback: 12.5 s in, then every 22 s. It leaves its immunity for 20 s.</summary>
		public static readonly CreatureCastAttack GrimaskKnockback = new(52738, 229902, 5f, 250, 0)
			{ Damage = 0, Debuff = new CastDebuff([4784832], 2000), IntervalSeconds = 22.0, FirstSeconds = 12.5 };

		/// <summary>The Lightning Strike he follows each Knockback with, 3.4 s on.</summary>
		public static readonly CreatureCastAttack GrimaskLightningStrike = new(52738, 1126270, 17f, 250, 0)
			{ After = [new CastAfter(229902, 3.4)], Area = 6f, HitSpellId = 210446, Damage = 266, School = DamageSchool.Electrical };

		/// <summary>Remuses' Flamestrike at a random player, about two to each Inferno.</summary>
		public static readonly CreatureCastAttack RemusesFlamestrike = new(52738, 3821057, 100f, 250, 0, 0)
			{ AtRandomPlayer = true, Damage = 557, School = DamageSchool.Fire, FirstSeconds = 1.1 };

		/// <summary>His Inferno, on the ground round his dais. None of the 23 captured landed on anyone, so its hit is what his level gives.</summary>
		public static readonly CreatureCastAttack RemusesInferno = new(52738, 3821056, 100f, 300, 0, 0)
			{ AtRandomPlayer = true, AreaCenter = new Vector3(135.7f, 41.0f, 300.5f), Area = 5f, School = DamageSchool.Fire, IntervalSeconds = 10.6, FirstSeconds = 4.6 };

		/// <summary>The stun the Mutation lays on everyone round it with no cast: 4.8 s in, then every 45 s.</summary>
		private static readonly CreatureCastAttack MutationStun = new(66765, 211638, 0f, 0, 0)
			{ Area = 10f, Damage = 0, Debuff = new CastDebuff([211638], 200), IntervalSeconds = 45.0, FirstSeconds = 4.8 };

		public static readonly CreatureCastAttack[] Casts =
		[
			DefilerCursed, DefilerRain, MutationLeech, HavocRuin, HavocBlast,
			HavocTerror, HavocWorms, GrimaskShockblast, GrimaskShockstrike, GrimaskShock,
			GrimaskKnockback, GrimaskLightningStrike, RemusesFlamestrike, RemusesInferno
		];

		public static readonly KeyValuePair<uint, CreatureKit>[] Kits =
		[.. new Dictionary<uint, CreatureKit>
		{
			[14674] = new(false, false, 0, [DefilerCursed, DefilerRain]) { Script = new BossScript(null, []) }, // Ravenous Defiler
			[14673] = new(false, false, 0, [MutationLeech]) { Aura = MutationStun, Script = new BossScript(null, []) }, // Malefic Mutation
			// The Creature of Havoc never swings. Five Harbingers of Havoc join it every 37.2 s.
			[14746] = new(false, true, 0, [HavocTerror, HavocWorms, HavocRuin, HavocBlast])
			{
				KeepsClock = true,
				Script = new BossScript(null, [], new BossWave([14819, 14819, 14819, 14819, 14819], HarbingerSpots, false, 10.6, 37.2))
			},
			// Grimask never swings.
			[14668] = new(false, true, 0, [GrimaskKnockback, GrimaskLightningStrike, GrimaskShock, GrimaskShockstrike, GrimaskShockblast]) { KeepsClock = true, Script = new BossScript(null, []) },
			[EyesOfSet.Protector] = EyesOfSet.Kit,
			// Remuses never swings and never leaves his dais.
			[Remuses] = new(true, true, 3.5, [RemusesInferno, RemusesFlamestrike]) { Script = new BossScript(null, []) }
		}];
	}
}
