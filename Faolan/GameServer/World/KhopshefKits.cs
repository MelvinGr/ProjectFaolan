using System.Collections.Generic;
using System.Numerics;
using Faolan.Core.Enums;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     The fights of Khopshef Province and the houses under it: the Pyramid of the Ancients (map 3024), the Treasury
	///     of the Ancients (3022), Bubshur House (3025), and the province's own champions (3020).
	/// </summary>
	/// <remarks>
	///     Every cast here was captured beginning, and keeps the action, lead, cast time and target of its record. Its
	///     clock is the captured one, a median where there are several fights; one captured beginning once in a fight is
	///     made once. A cast states damage only where the captured player was near the creature's level; in Bubshur House
	///     and among the province's lower champions they were far above it, and the hit is what the creature's level
	///     gives. A creature captured never swinging is a pure caster.
	///     [V2: three captures of a barbarian, level 36 to 39.]
	/// </remarks>
	internal static class KhopshefKits
	{
		private static readonly Vector3[] SoulSpots = [new(56f, 19f, 400f), new(95f, 19f, 400f)];

		private static readonly Vector3[] SplinterSpots = [new(239f, 14f, 305f), new(245f, 14f, 305f)];

		/// <summary>Lord Atum-Keket's Essence of Frost, one of the four he casts back to back.</summary>
		public static readonly CreatureCastAttack AtumFrost = new(66765, 3847007, 30f, 250, 0)
			{ Damage = 98, School = DamageSchool.Cold };

		/// <summary>Lord Atum-Keket's Essence of Fire, one of the four he casts back to back.</summary>
		public static readonly CreatureCastAttack AtumFire = new(66765, 3847006, 30f, 250, 0)
			{ Damage = 97, School = DamageSchool.Fire, FirstSeconds = 2.9 };

		/// <summary>Lord Atum-Keket's Essence of Piety, one of the four he casts back to back.</summary>
		public static readonly CreatureCastAttack AtumPiety = new(66765, 3847005, 30f, 250, 0)
			{ Damage = 97, School = DamageSchool.Holy, FirstSeconds = 5.8 };

		/// <summary>Lord Atum-Keket's Essence of Corruption, one of the four he casts back to back.</summary>
		public static readonly CreatureCastAttack AtumCorruption = new(66765, 3847004, 30f, 250, 0)
			{ Damage = 98, School = DamageSchool.Unholy, FirstSeconds = 8.7 };

		/// <summary>The Oracle of Derketo's Flamestrike, back to back.</summary>
		public static readonly CreatureCastAttack OracleFlamestrike = new(52738, 3150386, 17f, 250, 0)
			{ Damage = 76, School = DamageSchool.Fire };

		/// <summary>The Oracle's Flameburst, as often as its recast allows.</summary>
		public static readonly CreatureCastAttack OracleFlameburst = new(52738, 3150402, 17f, 100, 6)
			{ Damage = 19, School = DamageSchool.Fire, IntervalSeconds = 8.6, FirstSeconds = 2.5 };

		/// <summary>An Oracle Manifestation's Damage Spike: as the fight opens, then every 23.5 s.</summary>
		public static readonly CreatureCastAttack ManifestationSpike = new(52738, 3888448, 0f, 0, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 23.5 };

		/// <summary>The Corruption manifestation's Essence of Corruption, back to back.</summary>
		public static readonly CreatureCastAttack CorruptionEssence = new(52738, 3847004, 30f, 250, 0)
			{ Damage = 150, School = DamageSchool.Unholy };

		/// <summary>Its Ghostly Rain round it: 8.1 s in, then every 22 s.</summary>
		public static readonly CreatureCastAttack CorruptionBurst = new(52738, 210331, 6f, 250, 10)
			{ OnSelf = true, Area = 6f, HitSpellId = 210325, Damage = 113, School = DamageSchool.Holy, IntervalSeconds = 22.0, FirstSeconds = 8.1 };

		/// <summary>Its Cursed: 20 s in, then every 30 s. It takes 45 as it lands and 18 every 2 s.</summary>
		public static readonly CreatureCastAttack CorruptionCurse = new(52738, 210215, 17f, 10, 30)
			{ Damage = 45, School = DamageSchool.Unholy, Debuff = new CastDebuff([210215], 1000) { TickSeconds = 2.0, TickDamage = 18, School = DamageSchool.Unholy }, IntervalSeconds = 30.1, FirstSeconds = 20.0 };

		/// <summary>The Piety manifestation's Essence of Piety, back to back.</summary>
		public static readonly CreatureCastAttack PietyEssence = new(52738, 3847005, 30f, 250, 0)
			{ Damage = 151, School = DamageSchool.Holy };

		/// <summary>Its Righteousness round it: 8.1 s in, then every 22 s.</summary>
		public static readonly CreatureCastAttack PietyBurst = new(52738, 210329, 6f, 250, 10)
			{ OnSelf = true, Area = 6f, HitSpellId = 210325, Damage = 113, School = DamageSchool.Holy, IntervalSeconds = 22.0, FirstSeconds = 8.1 };

		/// <summary>Its Repenting: 20 s in, then every 30 s. It takes 45 as it lands and 18 every 2 s.</summary>
		public static readonly CreatureCastAttack PietyCurse = new(52738, 210212, 17f, 10, 30)
			{ Damage = 45, School = DamageSchool.Holy, Debuff = new CastDebuff([210212], 1000) { TickSeconds = 2.0, TickDamage = 18, School = DamageSchool.Holy }, IntervalSeconds = 30.1, FirstSeconds = 20.0 };

		/// <summary>The Fire manifestation's Essence of Fire, back to back.</summary>
		public static readonly CreatureCastAttack FireEssence = new(52738, 3847006, 30f, 250, 0)
			{ Damage = 150, School = DamageSchool.Fire };

		/// <summary>Its Flame Wave round it: 8.1 s in, then every 22 s.</summary>
		public static readonly CreatureCastAttack FireBurst = new(52738, 210225, 6f, 250, 10)
			{ OnSelf = true, Area = 6f, HitSpellId = 210226, Damage = 113, School = DamageSchool.Fire, IntervalSeconds = 22.0, FirstSeconds = 8.1 };

		/// <summary>The Frost manifestation's Essence of Frost, back to back.</summary>
		public static readonly CreatureCastAttack FrostEssence = new(52738, 3847007, 30f, 250, 0)
			{ Damage = 150, School = DamageSchool.Cold };

		/// <summary>Its Frost Wave round it: 8.1 s in, then every 22 s.</summary>
		public static readonly CreatureCastAttack FrostBurst = new(52738, 210439, 6f, 250, 10)
			{ OnSelf = true, Area = 6f, HitSpellId = 210328, Damage = 90, School = DamageSchool.Cold, IntervalSeconds = 22.0, FirstSeconds = 8.1 };

		/// <summary>Its Freezing: 20 s in, then every 30 s. It takes 45 as it lands and 18 every 2 s.</summary>
		public static readonly CreatureCastAttack FrostCurse = new(52738, 210210, 17f, 10, 30)
			{ Damage = 45, School = DamageSchool.Cold, Debuff = new CastDebuff([210210], 1000) { TickSeconds = 2.0, TickDamage = 18, School = DamageSchool.Cold }, IntervalSeconds = 30.1, FirstSeconds = 20.0 };

		/// <summary>Thak's Knockback: 6.2 s in, once.</summary>
		public static readonly CreatureCastAttack ThakKnockback = new(66765, 354478, 0f, 0, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1, FirstSeconds = 6.2 };

		/// <summary>The Cult Spellmaster's Disintegration of everyone in the room: 1.5 s in, then every 24.3 s.</summary>
		public static readonly CreatureCastAttack SpellmasterDisintegration = new(52738, 3847000, 30f, 800, 0)
			{ OnSelf = true, Area = 100f, HitSpellId = 3850913, Damage = 128, School = DamageSchool.Fire, IntervalSeconds = 24.3, FirstSeconds = 1.5 };

		/// <summary>The Cult Swordmaster's Knockback: 1.5 s in, then every 22.9 s.</summary>
		public static readonly CreatureCastAttack SwordmasterKnockback = new(52738, 229902, 5f, 250, 0)
			{ Damage = 0, IntervalSeconds = 22.9, FirstSeconds = 1.5 };

		/// <summary>His Manifestation of the Destroyer: 29.3 s in, then every 24.7 s.</summary>
		public static readonly CreatureCastAttack SwordmasterManifestation = new(52738, 3844292, 0f, 100, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 24.7, FirstSeconds = 29.3 };

		/// <summary>The Master Torturer's Dread Fury: 7.9 s in, once.</summary>
		public static readonly CreatureCastAttack TorturerDreadFury = new(52738, 3156288, 0f, 200, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1, FirstSeconds = 7.9 };

		/// <summary>An Emerald Guardian's Improved Shield: 1.1 s in, then every 17.5 s.</summary>
		public static readonly CreatureCastAttack GuardianShield = new(52738, 210733, 0f, 0, 60)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 17.5, FirstSeconds = 1.1 };

		/// <summary>Its Knockback: 7.6 s in, once.</summary>
		public static readonly CreatureCastAttack GuardianKnockback = new(52738, 229902, 5f, 250, 0)
			{ Damage = 0, MaxCasts = 1, FirstSeconds = 7.6 };

		/// <summary>The Cult Lifebringer's Lightning Strike, in turn with Vital Shock.</summary>
		public static readonly CreatureCastAttack LifebringerLightningStrike = new(52738, 3155409, 25f, 250, 0)
			{ Damage = 100, School = DamageSchool.Electrical };

		/// <summary>Its Vital Shock.</summary>
		public static readonly CreatureCastAttack LifebringerVitalShock = new(52738, 4063233, 17f, 250, 0)
			{ Damage = 94, School = DamageSchool.Electrical };

		/// <summary>The Cult Boltcaller's Shockstrike, back to back.</summary>
		public static readonly CreatureCastAttack BoltcallerShockstrike = new(52738, 3148072, 25f, 250, 0)
			{ Damage = 100, School = DamageSchool.Electrical };

		/// <summary>Its Shock, as often as its recast allows.</summary>
		public static readonly CreatureCastAttack BoltcallerShock = new(52738, 3148074, 17f, 100, 6)
			{ Damage = 25, School = DamageSchool.Electrical, IntervalSeconds = 8.6, FirstSeconds = 2.5 };

		/// <summary>The Archaic Queen Statue's Vital Shock, in turn with Lightning Strike.</summary>
		public static readonly CreatureCastAttack QueenVitalShock = new(52738, 4063233, 17f, 250, 0)
			{ Damage = 117, School = DamageSchool.Electrical };

		/// <summary>Her Lightning Strike.</summary>
		public static readonly CreatureCastAttack QueenLightningStrike = new(52738, 3155409, 25f, 250, 0)
			{ Damage = 125, School = DamageSchool.Electrical };

		/// <summary>Her Continous Life Force: 26.5 s in, once.</summary>
		public static readonly CreatureCastAttack QueenLifeForce = new(52738, 209436, 10f, 200, 18)
			{ OnSelf = true, Damage = 0, MaxCasts = 1, FirstSeconds = 26.5 };

		/// <summary>Her Ghostly Rain: 31.8 s in, then every 10.6 s.</summary>
		public static readonly CreatureCastAttack QueenGhostlyRain = new(52738, 210331, 6f, 250, 10)
			{ OnSelf = true, Area = 6f, HitSpellId = 210325, Damage = 117, School = DamageSchool.Holy, IntervalSeconds = 10.6, FirstSeconds = 31.8 };

		/// <summary>An Archaic Statue's Flamestrike, back to back.</summary>
		public static readonly CreatureCastAttack StatueFlamestrike = new(52738, 3150386, 17f, 250, 0)
			{ Damage = 101, School = DamageSchool.Fire };

		/// <summary>Its Flameburst, as often as its recast allows.</summary>
		public static readonly CreatureCastAttack StatueFlameburst = new(52738, 3150402, 17f, 100, 6)
			{ Damage = 25, School = DamageSchool.Fire, IntervalSeconds = 8.6, FirstSeconds = 2.5 };

		/// <summary>The other Archaic Statue's Lightning Strike, in turn with Vital Shock.</summary>
		public static readonly CreatureCastAttack StatueLightningStrike = new(52738, 3155409, 25f, 250, 0)
			{ Damage = 101, School = DamageSchool.Electrical };

		/// <summary>Its Vital Shock.</summary>
		public static readonly CreatureCastAttack StatueVitalShock = new(52738, 4063233, 17f, 250, 0)
			{ Damage = 95, School = DamageSchool.Electrical };

		/// <summary>Akhita's Rooted: 2.1 s in, then every 17.2 s.</summary>
		public static readonly CreatureCastAttack AkhitaRooted = new(66765, 210897, 15f, 0, 20)
			{ Damage = 0, Debuff = new CastDebuff([210897], 300), IntervalSeconds = 17.2, FirstSeconds = 2.1 };

		/// <summary>Akhiban's Repenting: 1.7 s in, then every 23.1 s.</summary>
		public static readonly CreatureCastAttack AkhibanRepenting = new(66765, 210212, 17f, 10, 30)
			{ School = DamageSchool.Holy, Debuff = new CastDebuff([210212], 1000), IntervalSeconds = 23.1, FirstSeconds = 1.7 };

		/// <summary>Menkafri's Ignite: 7.8 s in, once.</summary>
		public static readonly CreatureCastAttack MenkafriIgnite = new(66765, 207160, 17f, 350, 4)
			{ School = DamageSchool.Fire, MaxCasts = 1, FirstSeconds = 7.8 };

		/// <summary>Shepses' Knockback: 15 s in, once.</summary>
		public static readonly CreatureCastAttack ShepsesKnockback = new(66765, 229902, 5f, 250, 0)
			{ Damage = 0, MaxCasts = 1, FirstSeconds = 15 };

		/// <summary>The Ancient Rhino Elder's Knockback: 12.5 s in, once.</summary>
		public static readonly CreatureCastAttack RhinoElderKnockback = new(66765, 229902, 5f, 250, 0)
			{ Damage = 0, MaxCasts = 1, FirstSeconds = 12.5 };

		/// <summary>The Ancient Rhino's Knockback: 12.7 s in, then every 33 s.</summary>
		public static readonly CreatureCastAttack RhinoKnockback = new(66765, 229902, 5f, 250, 0)
			{ Damage = 0, IntervalSeconds = 33.0, FirstSeconds = 12.7 };

		/// <summary>The Ancient White Lion's Snared: 17 s in, once.</summary>
		public static readonly CreatureCastAttack LionSnared = new(230513, 210929, 17f, 0, 25)
			{ Damage = 0, Debuff = new CastDebuff([210929], 1200), MaxCasts = 1, FirstSeconds = 17 };

		/// <summary>The Grizzled Hyenas' Rooted: a second in, once.</summary>
		public static readonly CreatureCastAttack HyenaRooted = new(230513, 210898, 15f, 0, 20)
			{ Damage = 0, Debuff = new CastDebuff([210898], 600), MaxCasts = 1, FirstSeconds = 1 };

		/// <summary>The Exiled Bandit Chief's Shocked: 1.2 s in, then every 41.2 s.</summary>
		public static readonly CreatureCastAttack ExiledChiefShocked = new(52738, 210217, 17f, 10, 30)
			{ Damage = 28, School = DamageSchool.Electrical, Debuff = new CastDebuff([210217], 800) { TickSeconds = 2.0, TickDamage = 11, School = DamageSchool.Electrical }, IntervalSeconds = 41.2, FirstSeconds = 1.2 };

		/// <summary>The Black Pass Chief's Snared: 2.2 s in, once.</summary>
		public static readonly CreatureCastAttack BlackPassChiefSnared = new(52738, 210931, 17f, 0, 25)
			{ Damage = 0, Debuff = new CastDebuff([210931], 600), MaxCasts = 1, FirstSeconds = 2.2 };

		/// <summary>The Mantis Champion's Knockback: 15.3 s in, once.</summary>
		public static readonly CreatureCastAttack MantisKnockback = new(66765, 229902, 5f, 250, 0)
			{ Damage = 0, MaxCasts = 1, FirstSeconds = 15.3 };

		/// <summary>Sektep's Improved Shield: 1.3 s in, once.</summary>
		public static readonly CreatureCastAttack SektepShield = new(52738, 210733, 0f, 0, 60)
			{ OnSelf = true, Damage = 0, MaxCasts = 1, FirstSeconds = 1.3 };

		/// <summary>The Arax Queen's Snared: 12.7 s in, once.</summary>
		public static readonly CreatureCastAttack AraxQueenSnared = new(66765, 210933, 17f, 0, 25)
			{ Damage = 0, Debuff = new CastDebuff([210933], 1200), MaxCasts = 1, FirstSeconds = 12.7 };

		/// <summary>The Sandclaw and Ancient Scorpions' Disease Cloud: as the fight opens, then every 32.5 s.</summary>
		public static readonly CreatureCastAttack ScorpionDiseaseCloud = new(66765, 210452, 15f, 250, 10)
			{ OnSelf = true, Area = 15f, HitSpellId = 210443, School = DamageSchool.Poison, IntervalSeconds = 32.5 };

		/// <summary>The Ancient Scorpion's Knockback: 13.6 s in, once.</summary>
		public static readonly CreatureCastAttack ScorpionKnockback = new(66765, 229902, 5f, 250, 0)
			{ Damage = 0, MaxCasts = 1, FirstSeconds = 13.6 };

		/// <summary>The Ancient Dune Cobra's Mana Drain: 8.4 s in, then every 26.2 s.</summary>
		public static readonly CreatureCastAttack CobraManaDrain = new(66765, 210141, 17f, 10, 0)
			{ Damage = 0, Debuff = new CastDebuff([210141], 1600), IntervalSeconds = 26.2, FirstSeconds = 8.4 };

		/// <summary>Captain Sylfest's Knockback: 1.5 s in, once.</summary>
		public static readonly CreatureCastAttack SylfestKnockback = new(52738, 229902, 5f, 250, 0)
			{ Damage = 0, MaxCasts = 1, FirstSeconds = 1.5 };

		/// <summary>The Mountain Brigand Chief's Improved Defense: 1.1 s in, once.</summary>
		public static readonly CreatureCastAttack BrigandChiefDefense = new(52738, 210526, 17f, 0, 30)
			{ OnSelf = true, Damage = 0, MaxCasts = 1, FirstSeconds = 1.1 };

		/// <summary>His Ignite: 12.9 s in, once.</summary>
		public static readonly CreatureCastAttack BrigandChiefIgnite = new(52738, 207189, 17f, 150, 4)
			{ School = DamageSchool.Fire, MaxCasts = 1, FirstSeconds = 12.9 };

		/// <summary>Krellos' Aura: Fire Weave: 2.6 s in, once.</summary>
		public static readonly CreatureCastAttack KrellosFireWeave = new(52738, 3419938, 0f, 200, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1, FirstSeconds = 2.6 };

		/// <summary>Min-tep's Dread Fury: 3.3 s in, once.</summary>
		public static readonly CreatureCastAttack MinTepDreadFury = new(52738, 3156288, 0f, 200, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1, FirstSeconds = 3.3 };

		/// <summary>The bandit mages' Poison Strike: as the fight opens, then every 10.3 s.</summary>
		public static readonly CreatureCastAttack MageFirstPoisonStrike = new(52738, 208712, 17f, 250, 4)
			{ School = DamageSchool.Poison, IntervalSeconds = 10.3 };

		/// <summary>Their quick one: 7 s in, once.</summary>
		public static readonly CreatureCastAttack MageQuickPoisonStrike = new(52738, 208690, 17f, 150, 4)
			{ School = DamageSchool.Poison, MaxCasts = 1, FirstSeconds = 7 };

		/// <summary>Their slow one: 14.8 s in, once.</summary>
		public static readonly CreatureCastAttack MageSlowPoisonStrike = new(52738, 208701, 17f, 350, 4)
			{ School = DamageSchool.Poison, MaxCasts = 1, FirstSeconds = 14.8 };

		/// <summary>The bandit priests' Continous Life Force on themselves: as the fight opens, then every 21.8 s.</summary>
		public static readonly CreatureCastAttack PriestLifeForce = new(52738, 209457, 10f, 200, 18)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 21.8 };

		/// <summary>Their Life Force: 16.6 s in, once.</summary>
		public static readonly CreatureCastAttack PriestMendingLifeForce = new(52738, 209419, 10f, 250, 18)
			{ OnSelf = true, Damage = 0, MaxCasts = 1, FirstSeconds = 16.6 };

		public static readonly CreatureCastAttack[] Casts =
		[
			AtumFrost, AtumFire, AtumPiety, AtumCorruption, OracleFlamestrike,
			OracleFlameburst, ManifestationSpike, CorruptionEssence, CorruptionBurst, CorruptionCurse,
			PietyEssence, PietyBurst, PietyCurse, FireEssence, FireBurst,
			FrostEssence, FrostBurst, FrostCurse, ThakKnockback, SpellmasterDisintegration,
			SwordmasterKnockback, SwordmasterManifestation, TorturerDreadFury, GuardianShield, GuardianKnockback,
			LifebringerLightningStrike, LifebringerVitalShock, BoltcallerShockstrike, BoltcallerShock, QueenVitalShock,
			QueenLightningStrike, QueenLifeForce, QueenGhostlyRain, StatueFlamestrike, StatueFlameburst,
			StatueLightningStrike, StatueVitalShock, AkhitaRooted, AkhibanRepenting, MenkafriIgnite,
			ShepsesKnockback, RhinoElderKnockback, RhinoKnockback, LionSnared, HyenaRooted,
			ExiledChiefShocked, BlackPassChiefSnared, MantisKnockback, SektepShield, AraxQueenSnared,
			ScorpionDiseaseCloud, ScorpionKnockback, CobraManaDrain, SylfestKnockback, BrigandChiefDefense,
			BrigandChiefIgnite, KrellosFireWeave, MinTepDreadFury, MageFirstPoisonStrike, MageQuickPoisonStrike,
			MageSlowPoisonStrike, PriestLifeForce, PriestMendingLifeForce
		];

		public static readonly KeyValuePair<uint, CreatureKit>[] Kits =
		[.. new Dictionary<uint, CreatureKit>
		{
			// Lord Atum-Keket. He never swings: Frost opens, Fire follows, then the four in turn. Two Regurgitated Souls join him every 48 s.
			[12512] = new(false, true, 0, [AtumFrost, AtumFire, AtumPiety, AtumCorruption])
			{
				Script = new BossScript(null, [], new BossWave([14933, 14933], SoulSpots, false, 40.3, 48.6))
			},
			// The Oracle of Derketo on her throne. She never swings. Lord Atum-Keket, the demon of "The Oracle and the Demon", appears where she
			// stood a second after she dies [V2: a level 37-39 barbarian capture, map 3024, frames 120184 and 120197].
			[14680] = new(false, true, 0, [OracleFlamestrike, OracleFlameburst])
			{
				Script = new BossScript(null, [], DeathSpawns: [new BossDeathSpawn(12512, new Vector3(74.93f, 18.53f, 404.53f), Quaternion.Identity, 1)])
			},
			// The Oracle Manifestation of Corruption. It never swings.
			[14676] = new(false, true, 0, [ManifestationSpike, CorruptionBurst, CorruptionCurse, CorruptionEssence])
			{
				Script = new BossScript(null, [])
			},
			// The Oracle Manifestation of Piety. It never swings.
			[14677] = new(false, true, 0, [ManifestationSpike, PietyBurst, PietyCurse, PietyEssence])
			{
				Script = new BossScript(null, [])
			},
			// The Oracle Manifestation of Fire. It never swings.
			[14678] = new(false, true, 0, [ManifestationSpike, FireBurst, PietyCurse, FireEssence])
			{
				Script = new BossScript(null, [])
			},
			// The Oracle Manifestation of Frost. It never swings.
			[14679] = new(false, true, 0, [ManifestationSpike, FrostBurst, FrostCurse, FrostEssence])
			{
				Script = new BossScript(null, [])
			},
			// Thak.
			[14681] = new(false, false, 0, [ThakKnockback])
			{
				Script = new BossScript(null, [])
			},
			// The Cult Spellmaster.
			[12492] = new(false, false, 0, [SpellmasterDisintegration])
			{
				Script = new BossScript(null, [])
			},
			// The Cult Swordmaster.
			[12493] = new(false, false, 0, [SwordmasterKnockback, SwordmasterManifestation])
			{
				Script = new BossScript(null, [])
			},
			// The Master Torturer.
			[12483] = new(false, false, 0, [TorturerDreadFury])
			{
				Script = new BossScript(null, [])
			},
			// The Emerald Guardians.
			[12484] = new(false, false, 0, [GuardianShield, GuardianKnockback])
			{
				Script = new BossScript(null, [])
			},
			// The Emerald Guardians.
			[12485] = new(false, false, 0, [GuardianShield, GuardianKnockback])
			{
				Script = new BossScript(null, [])
			},
			// The Cult Lifebringer. It never swings.
			[12510] = new(false, true, 0, [LifebringerLightningStrike, LifebringerVitalShock]),
			// The Cult Boltcaller. It never swings.
			[12507] = new(false, true, 0, [BoltcallerShockstrike, BoltcallerShock]),
			// The Archaic Queen Statue. She never swings, and two Splinters of Hatred join her 2.9 s after her first cast.
			[14704] = new(false, true, 0, [QueenVitalShock, QueenLightningStrike, QueenLifeForce, QueenGhostlyRain])
			{
				Script = new BossScript(null, [], new BossWave([14705, 14705], SplinterSpots, false, 2.9, 1000) { MaxWaves = 1 })
			},
			// The Archaic Statue of fire. It never swings.
			[14703] = new(false, true, 0, [StatueFlamestrike, StatueFlameburst]),
			// The Archaic Statue of lightning. It never swings.
			[14698] = new(false, true, 0, [StatueLightningStrike, StatueVitalShock]),
			// Akhita.
			[9990] = new(false, false, 0, [AkhitaRooted])
			{
				Script = new BossScript(null, [])
			},
			// Akhiban.
			[9989] = new(false, false, 0, [AkhibanRepenting])
			{
				Script = new BossScript(null, [])
			},
			// Menkafri.
			[9988] = new(false, false, 0, [MenkafriIgnite])
			{
				Script = new BossScript(null, [])
			},
			// Shepses.
			[9987] = new(false, false, 0, [ShepsesKnockback])
			{
				Script = new BossScript(null, [])
			},
			// The Ancient Rhino Elder.
			[12114] = new(false, false, 0, [RhinoElderKnockback]),
			// The Ancient Rhino.
			[12113] = new(false, false, 0, [RhinoKnockback]),
			// The Ancient White Lion.
			[12110] = new(false, false, 0, [LionSnared]),
			// The Grizzled Alpha Hyena and the Grizzled Hyena.
			[12108] = new(false, false, 0, [HyenaRooted]),
			// The Grizzled Alpha Hyena and the Grizzled Hyena.
			[12107] = new(false, false, 0, [HyenaRooted]),
			// The Exiled Bandit Chief.
			[12119] = new(false, false, 0, [ExiledChiefShocked]),
			// The Black Pass Chief.
			[12118] = new(false, false, 0, [BlackPassChiefSnared]),
			// The Mantis Champion.
			[12112] = new(false, false, 0, [MantisKnockback]),
			// Sektep.
			[10410] = new(false, false, 0, [SektepShield]),
			// The Arax Queen.
			[9838] = new(false, false, 0, [AraxQueenSnared]),
			// The Sandclaw Scorpion.
			[12072] = new(false, false, 0, [ScorpionDiseaseCloud]),
			// The Ancient Scorpion.
			[12111] = new(false, false, 0, [ScorpionDiseaseCloud, ScorpionKnockback]),
			// The Ancient Dune Cobra.
			[12106] = new(false, false, 0, [CobraManaDrain]),
			// Captain Sylfest.
			[9927] = new(false, false, 0, [SylfestKnockback]),
			// The Mountain Brigand Chief.
			[12116] = new(false, false, 0, [BrigandChiefDefense, BrigandChiefIgnite]),
			// Krellos.
			[14726] = new(false, false, 0, [KrellosFireWeave]),
			// Min-tep.
			[14725] = new(false, false, 0, [MinTepDreadFury]),
			// The Exiled Bandit, Black Pass, Mountain Brigand and River Raider Mages, whose four fights are read as one kit.
			[11705] = new(false, false, 0, [MageFirstPoisonStrike, MageQuickPoisonStrike, MageSlowPoisonStrike]),
			// The Exiled Bandit, Black Pass, Mountain Brigand and River Raider Mages, whose four fights are read as one kit.
			[11696] = new(false, false, 0, [MageFirstPoisonStrike, MageQuickPoisonStrike, MageSlowPoisonStrike]),
			// The Exiled Bandit, Black Pass, Mountain Brigand and River Raider Mages, whose four fights are read as one kit.
			[9849] = new(false, false, 0, [MageFirstPoisonStrike, MageQuickPoisonStrike, MageSlowPoisonStrike]),
			// The Exiled Bandit, Black Pass, Mountain Brigand and River Raider Mages, whose four fights are read as one kit.
			[10242] = new(false, false, 0, [MageFirstPoisonStrike, MageQuickPoisonStrike, MageSlowPoisonStrike]),
			// The Black Pass, Mountain Brigand and Razor Ravine Priests, read as one kit the same way.
			[11697] = new(false, false, 0, [PriestLifeForce, PriestMendingLifeForce]),
			// The Black Pass, Mountain Brigand and Razor Ravine Priests, read as one kit the same way.
			[11683] = new(false, false, 0, [PriestLifeForce, PriestMendingLifeForce]),
			// The Black Pass, Mountain Brigand and Razor Ravine Priests, read as one kit the same way.
			[11689] = new(false, false, 0, [PriestLifeForce, PriestMendingLifeForce])
		}];
	}
}
