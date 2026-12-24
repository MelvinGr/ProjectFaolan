using System.Collections.Generic;
using System.Numerics;
using Faolan.Core.Enums;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     The boss fights of Thoth-Amon's Stronghold and its upper floor (3032 and 3042).
	/// </summary>
	/// <remarks>
	///     Every cast here was captured beginning and landing, and keeps the action, lead, cast time and target of its
	///     record. Its clock is the median over the captured fights, or the health it waits for when the fights agree on
	///     that instead; a cast that came at a different time in each fight is left out. A boss that never swung in the
	///     captures, or at most twice in all its fights, is a pure caster. A cast deals damage only where its hits
	///     were captured on everyone it reaches: one that hit fewer players than its radius holds, or that no hit was
	///     captured for, states 0. The scripts are empty where only the casts are known, and put a boss back on its
	///     opener after a wipe. [V2: the captured raids of the maps named above.]
	/// </remarks>
	internal static class StrongholdKits
	{
		/// <summary>Arbanus's Blood Draw, at the target: 16.0 s in, then every 39.5 s, in 5 of 5 captured fights.</summary>
		public static readonly CreatureCastAttack ArbanusBloodDraw = new(52738, 4189077, 80f, 750, 0)
			{ Damage = 0, IntervalSeconds = 39.5, FirstSeconds = 16.0 };

		/// <summary>Arbanus's Unholy Word: 33.8 s in, then every 56.4 s, in 5 of 5 captured fights.</summary>
		public static readonly CreatureCastAttack ArbanusUnholyWord = new(52738, 4261484, 150f, 300, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 56.4, FirstSeconds = 33.8 };

		/// <summary>Arbanus's Grim Bane, at the target: 6.9 s after his line at 49.6% health, in 5 of 5 captured fights. He casts it one to three times more at no steady time, which are left out.</summary>
		public static readonly CreatureCastAttack ArbanusGrimBane = new(52738, 4189297, 100f, 0, 0)
			{ Damage = 0, FirstSeconds = 6.9, MaxCasts = 1 };

		/// <summary>Hathor-Ka's Consume: as the fight opens, then every 69.9 s, in 6 of 6 captured fights.</summary>
		public static readonly CreatureCastAttack HathorKaConsume = new(177217, 4206340, 30f, 0, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 69.9, FreshActionId = 52738, FreshAfterSeconds = double.MaxValue };

		/// <summary>Hathor-Ka's Pestilent Bolt, at the target: as the fight opens, then every 2.5 s, in 6 of 6 captured fights. Hits for a median 3,122.</summary>
		public static readonly CreatureCastAttack HathorKaPestilentBolt = new(177217, 4205647, 30f, 250, 36000)
			{ Damage = 3122, School = DamageSchool.Poison, IntervalSeconds = 2.5 };

		/// <summary>Hathor-Ka's Miasma, at the target: 7.6 s in, 4 at a time 2.0 s apart, every 70.3 s, in 6 of 6 captured fights.</summary>
		public static readonly CreatureCastAttack HathorKaMiasma = new(177217, 4205648, 100f, 200, 0)
			{ Damage = 0, IntervalSeconds = 2.0, FirstSeconds = 7.6, BurstCount = 4, BurstEverySeconds = 70.3 };

		/// <summary>Hathor-Ka's Virulent Spark: 33.5 s in, then every 69.3 s, in 6 of 6 captured fights. Hits for a median 1,075 within 50 (4286036).</summary>
		public static readonly CreatureCastAttack HathorKaVirulentSpark = new(177217, 4207046, 0f, 350, 0)
			{ OnSelf = true, Area = 50f, HitSpellId = 4286036, Damage = 1075, School = DamageSchool.Poison, IntervalSeconds = 69.3, FirstSeconds = 33.5 };

		/// <summary>Daimone's Generic Raid Boss Immunity: as the fight opens, once, in 7 of 7 captured fights.</summary>
		public static readonly CreatureCastAttack DaimoneImmunity = new(177217, 4189187, 0f, 1, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1 };

		/// <summary>Daimone's Fury: as the fight opens, once, in 7 of 7 captured fights.</summary>
		public static readonly CreatureCastAttack DaimoneFury = new(177217, 4349380, 0f, 0, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1 };

		/// <summary>Daimone's Stagger: 2.9 s in, then every 26.2 s, in 7 of 7 captured fights. Hits for a median 972 within 5 (4260418).</summary>
		public static readonly CreatureCastAttack DaimoneStagger = new(52738, 4260402, 5f, 0, 25)
			{ OnSelf = true, Area = 5f, HitSpellId = 4260418, Damage = 972, School = DamageSchool.Slashing, IntervalSeconds = 26.2, FirstSeconds = 2.9 };

		/// <summary>Ixion's Brilliance: as the fight opens, then every 15.5 s, in 6 of 6 captured fights.</summary>
		public static readonly CreatureCastAttack IxionBrilliance = new(52738, 4349345, 20f, 300, 12)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 15.5 };

		/// <summary>Ixion's Generic Raid Boss Immunity: 3.0 s in, once, in 4 of 6 captured fights.</summary>
		public static readonly CreatureCastAttack IxionImmunity = new(52738, 4189187, 0f, 1, 0)
			{ OnSelf = true, Damage = 0, FirstSeconds = 3.0, MaxCasts = 1 };

		/// <summary>Ixion's Fury: 3.0 s in, once, in 4 of 6 captured fights.</summary>
		public static readonly CreatureCastAttack IxionFury = new(52738, 4349380, 0f, 0, 0)
			{ OnSelf = true, Damage = 0, FirstSeconds = 3.0, MaxCasts = 1 };

		/// <summary>Kharon's Generic Raid Boss Immunity: as the fight opens, once, in 7 of 7 captured fights.</summary>
		public static readonly CreatureCastAttack KharonImmunity = new(177217, 4189187, 0f, 1, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1 };

		/// <summary>Kharon's Incinerate, at the target: 2.6 s in, then every 11.2 s, in 7 of 7 captured fights.</summary>
		public static readonly CreatureCastAttack KharonIncinerate = new(52738, 4259933, 40f, 300, 8)
			{ Damage = 0, IntervalSeconds = 11.2, FirstSeconds = 2.6 };

		/// <summary>Kharon's Living Firestorm, at the target: 29.2 s in, then every 29.4 s, in 7 of 7 captured fights.</summary>
		public static readonly CreatureCastAttack KharonLivingFirestorm = new(52738, 4265936, 150f, 300, 0)
			{ Damage = 0, IntervalSeconds = 29.4, FirstSeconds = 29.2 };

		/// <summary>Master Gyas's Impel: 17.9 s in, then every 21.3 s, in 6 of 6 captured fights.</summary>
		public static readonly CreatureCastAttack GyasImpel = new(52738, 4185441, 0f, 300, 17.5)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 21.3, FirstSeconds = 17.9 };

		/// <summary>Master Gyas's Generic Raid Boss Immunity: as the fight opens, once, in 6 of 6 captured fights.</summary>
		public static readonly CreatureCastAttack GyasImmunity = new(52738, 4189187, 0f, 1, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1 };

		/// <summary>Master Gyas's Impel: at 48.4% health, then every 21.9 s, in 4 of 4 captured fights.</summary>
		public static readonly CreatureCastAttack GyasSecondFormImpel = new(66765, 4185441, 0f, 300, 17.5)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 21.9, BelowHealthPercent = 48.4 };

		/// <summary>Master Gyas's Generic Raid Boss Immunity: 0.2 s in, once, in 4 of 4 captured fights.</summary>
		public static readonly CreatureCastAttack GyasSecondFormImmunity = new(66765, 4189187, 0f, 1, 0)
			{ OnSelf = true, Damage = 0, FirstSeconds = 0.2, MaxCasts = 1 };

		/// <summary>Master Gyas's Snare Protection: 0.2 s in, once, in 4 of 4 captured fights.</summary>
		public static readonly CreatureCastAttack GyasSecondFormSnareProtection = new(66765, 4311626, 0f, 0, 0)
			{ OnSelf = true, Damage = 0, FirstSeconds = 0.2, MaxCasts = 1 };

		/// <summary>Master Gyas's Whirlwind: 8.5 s in, then every 14.2 s, in 4 of 4 captured fights.</summary>
		public static readonly CreatureCastAttack GyasSecondFormWhirlwind = new(66765, 4264325, 80f, 310, 36000)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 14.2, FirstSeconds = 8.5 };

		/// <summary>Master Gyas's Heedless: 38.2 s in, then every 44.2 s, in 4 of 4 captured fights.</summary>
		public static readonly CreatureCastAttack GyasSecondFormHeedless = new(66765, 4279554, 0f, 200, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 44.2, FirstSeconds = 38.2 };

		/// <summary>Master Gyas's Execute, at the target: 40.8 s in, then every 43.6 s, in 4 of 4 captured fights.</summary>
		public static readonly CreatureCastAttack GyasSecondFormExecute = new(66765, 4264171, 150f, 200, 0)
			{ Damage = 0, IntervalSeconds = 43.6, FirstSeconds = 40.8 };

		/// <summary>The Keeper of Artifacts's Glacier: 1.5 s in, then every 27.9 s, in 6 of 6 captured fights.</summary>
		public static readonly CreatureCastAttack KeeperGlacier = new(52738, 4227178, 100f, 0, 27)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 27.9, FirstSeconds = 1.5 };

		/// <summary>The Keeper of Artifacts's Glacier: 1.5 s in, then every 27.9 s, in 6 of 6 captured fights.</summary>
		public static readonly CreatureCastAttack KeeperGlacier2 = new(86514, 4228643, 0f, 500, 0, 1)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 27.9, FirstSeconds = 1.5 };

		/// <summary>The Keeper of Artifacts's Animate Artifact: 40.7 s in, then every 47.1 s, in 6 of 6 captured fights.</summary>
		public static readonly CreatureCastAttack KeeperAnimateArtifact = new(52738, 4228226, 0f, 300, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 47.1, FirstSeconds = 40.7 };

		/// <summary>Favored of Louhi's Spiritual Attunement: as the fight opens, once, in 5 of 5 captured fights.</summary>
		public static readonly CreatureCastAttack FavoredSpiritualAttunement = new(52738, 4225863, 20f, 0, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1 };

		/// <summary>Favored of Louhi's Halo: 0.1 s in, then every 27.2 s, in 5 of 5 captured fights. Hits for a median 3,164 within 20 (4268297).</summary>
		public static readonly CreatureCastAttack FavoredHalo = new(52738, 4220628, 30f, 300, 23)
			{ OnSelf = true, Area = 20f, HitSpellId = 4268297, Damage = 3164, School = DamageSchool.Holy, IntervalSeconds = 27.2, FirstSeconds = 0.1 };

		/// <summary>Favored of Louhi's Holy Arc: 3.1 s in, then every 23.6 s, in 5 of 5 captured fights.</summary>
		public static readonly CreatureCastAttack FavoredHolyArc = new(52738, 4220433, 40f, 250, 20)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 23.6, FirstSeconds = 3.1 };

		/// <summary>Favored of Louhi's Smite, at the target: 5.6 s in, then every 1.8 s, in 5 of 5 captured fights. Hits for a median 2,513.</summary>
		public static readonly CreatureCastAttack FavoredSmite = new(52738, 4220334, 100f, 180, 0)
			{ Damage = 2513, School = DamageSchool.Holy, IntervalSeconds = 1.8, FirstSeconds = 5.6 };

		/// <summary>Hollow Knight's Singing Sword: as the fight opens, once, in 3 of 4 captured fights.</summary>
		public static readonly CreatureCastAttack HollowKnightSingingSword = new(52738, 4307888, 150f, 0, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1 };

		/// <summary>Hollow Knight's Shatter: 1.5 s after every fifth Demolish, on 36 of 42 captured casts; the other six came after one to four.</summary>
		public static readonly CreatureCastAttack HollowKnightShatter = new(52738, 4229292, 100f, 100, 0)
			{ OnSelf = true, Damage = 0, After = [new CastAfter(4229165, 1.5, 5)] };

		/// <summary>Hollow Knight's Target, at the target: 3.0 s in, then 1.5 s after each Demolish and 4.0 s after each Shatter, in 4 of 4 captured fights.</summary>
		public static readonly CreatureCastAttack HollowKnightTarget = new(52738, 4701577, 500f, 10, 0)
			{ Damage = 0, FirstSeconds = 3.0, After = [new CastAfter(4229292, 4.0), new CastAfter(4229165, 1.5)] };

		/// <summary>Hollow Knight's Demolish: once after each Target, as soon as he has walked within its 5 of his target, 0.1 to 10 s later, in 4 of 4 captured fights.</summary>
		public static readonly CreatureCastAttack HollowKnightDemolish = new(52738, 4229165, 5f, 150, 0)
			{ OnSelf = true, LandsOnTarget = true, Damage = 0, After = [new CastAfter(4701577, 0.1)] };

		/// <summary>Slave of the Ring's Demonic Sweep: as the fight opens, then every 34.4 s, in 8 of 8 captured fights.</summary>
		public static readonly CreatureCastAttack SlaveOfDemonicSweep = new(66765, 4257329, 3f, 180, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 34.4 };

		/// <summary>Slave of the Ring's Rage: 28.4 s in, then every 23.6 s, in 8 of 8 captured fights.</summary>
		public static readonly CreatureCastAttack SlaveOfRage = new(66765, 4278865, 10f, 150, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 23.6, FirstSeconds = 28.4 };

		/// <summary>Phylactery's Unholy Retribution: as the fight opens, once, in 15 of 15 captured fights.</summary>
		public static readonly CreatureCastAttack PhylacteryUnholyRetribution = new(66779, 4220667, 100f, 0, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1 };

		/// <summary>Phylactery's Soul Flay: as the fight opens, then every 1.5 s, in 15 of 15 captured fights.</summary>
		public static readonly CreatureCastAttack PhylacterySoulFlay = new(66779, 4281841, 40f, 150, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 1.5 };

		/// <summary>Thoth-Amon's Generic Raid Boss Immunity plus Taunt: as the fight opens, once, in 17 of 17 captured fights.</summary>
		public static readonly CreatureCastAttack ThothAmonImmunityAndTaunt = new(52738, 4189186, 0f, 1, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1, BuffCentiseconds = 1_444_000 };

		/// <summary>Thoth-Amon's Soul Channel, on himself while he waits for a fight: 6.0 s, on 2,901 captured casts; a pull calls it off.</summary>
		public static readonly CreatureCastAttack ThothAmonSoulChannel = new(177217, 4267507, 0f, 600, 0) { OnSelf = true, Damage = 0 };

		/// <summary>Thoth-Amon's Generic Raid Boss Immunity plus Taunt as he appears, on another animation than the pull's, in 12 of 12 captured respawns.</summary>
		public static readonly CreatureCastAttack ThothAmonIdleImmunityAndTaunt = new(177217, 4189186, 0f, 1, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1, BuffCentiseconds = 1_444_000 };

		/// <summary>
		///     Thoth-Amon's wait: his immunity as he appears, the first Soul Channel 1.0 s later, and from then on a channel,
		///     a turn 1.0 s after it and the next channel 1.0 s after that, 8.0 s in all.
		/// </summary>
		/// <remarks>
		///     He turns to 90, 270 and 0 degrees in that order, starting over each life, in 26 of the 27 sightings that show him
		///     turn; in the other he turned to 180 every time. The rotations are the captured floats.
		/// </remarks>
		public static readonly IdleRoutine ThothAmonWait = new(ThothAmonIdleImmunityAndTaunt, new Quaternion(-0f, 1f, 0f, 0f), new Quaternion(0f, 0.9999997f, 0f, -1.0747463e-06f), ThothAmonSoulChannel, 1.0, 1.0, 1.0,
			[new Quaternion(0f, 0.7071918f, 0f, 0.7070218f), new Quaternion(0f, -0.7071918f, 0f, 0.7070217f), new Quaternion(0f, -0.0008564426f, 0f, 0.99999964f)],
			"thoth_thothamon_spellweaving_base_idleversion", 35);

		/// <summary>Thoth-Amon's Set, at the target: 0.1 s in, then every 47.2 s until 74.9% health, in 17 of 17 captured fights.</summary>
		public static readonly CreatureCastAttack ThothAmonSet = new(52738, 4285939, 150f, 500, 41)
			{ Damage = 0, IntervalSeconds = 47.2, FirstSeconds = 0.1 };

		/// <summary>Thoth-Amon's Set once the Slave of the Ring is out: 19.1 s after King Conan arrives, then every 47.2 s, in 8 of 8 captured fights.</summary>
		public static readonly CreatureCastAttack ThothAmonLaterSet = new(52738, 4285939, 150f, 500, 41)
			{ Damage = 0, IntervalSeconds = 47.2, FirstSeconds = 19.1 };

		/// <summary>Thoth-Amon's Ethereal Lash, at the target: 5.0 s after each Set, as it completes, then every 14.1 s until the next, on 180 of 180 captured casts.</summary>
		public static readonly CreatureCastAttack ThothAmonEtherealLash = new(52738, 4281278, 100f, 200, 11)
			{ Damage = 0, IntervalSeconds = 14.1, After = [new CastAfter(4285939, 5.0)] };

		/// <summary>Thoth-Amon's Sacrilege, at the target: 7.1 s in, then every 2.0 s until 74.9% health, in 17 of 17 captured fights. Hits for a median 3,861.</summary>
		public static readonly CreatureCastAttack ThothAmonSacrilege = new(52738, 4249845, 350f, 200, 0)
			{ Damage = 3861, School = DamageSchool.Holy, IntervalSeconds = 2.0, FirstSeconds = 7.1 };

		/// <summary>Thoth-Amon's Sacrilege once the Slave of the Ring is out: 26.1 s after King Conan arrives, then every 2.0 s, in 6 of 8 captured fights, and from 31 s in the two where he cast Set twice. Hits for a median 3,861.</summary>
		public static readonly CreatureCastAttack ThothAmonLaterSacrilege = new(52738, 4249845, 350f, 200, 0)
			{ Damage = 3861, School = DamageSchool.Holy, IntervalSeconds = 2.0, FirstSeconds = 26.1 };

		/// <summary>Thoth-Amon's Begone: at 74.9% health, once, in 15 of 17 captured fights; at 75.6% and 80.4% in the other two.</summary>
		public static readonly CreatureCastAttack ThothAmonBegone = new(52738, 4248134, 100f, 0, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1 };

		/// <summary>Thoth-Amon's Aegis: with Begone, once, in 17 of 17 captured fights.</summary>
		public static readonly CreatureCastAttack ThothAmonAegis = new(52738, 4259407, 100f, 0, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1 };

		/// <summary>Thoth-Amon's Mark of Acheron, at the target: 0.1 s after Begone, then every 67.7 s until 61.0% health, in 16 of 17 captured fights.</summary>
		public static readonly CreatureCastAttack ThothAmonMarkOfAcheron = new(52738, 4249140, 100f, 500, 0)
			{ Damage = 0, IntervalSeconds = 67.7, FirstSeconds = 0.1 };

		/// <summary>Thoth-Amon's Precognition of Doom: 11.0 s after King Conan arrives, then every 49.2 s, in 8 of 8 captured fights.</summary>
		public static readonly CreatureCastAttack ThothAmonPrecognitionOfDoom = new(52738, 4307478, 150f, 300, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 49.2, FirstSeconds = 11.0 };

		/// <summary>Thoth-Amon's Shadow Surge, at the target: 3.0 s after each Precognition of Doom, on 35 of 35 captured ones.</summary>
		public static readonly CreatureCastAttack ThothAmonShadowSurge = new(52738, 4285905, 150f, 500, 0)
			{ Damage = 0, After = [new CastAfter(4307478, 3.0)] };

		/// <summary>Thoth-Amon's Shadow Surge, at the target: 8.0 s after each Precognition of Doom, on 31 of 35 captured ones. Hits for a median 1,543 within 8 (4285623).</summary>
		public static readonly CreatureCastAttack ThothAmonShadowSurge2 = new(52738, 4285618, 150f, 0, 0)
			{ Area = 8f, HitSpellId = 4285623, Damage = 1543, School = DamageSchool.Unholy, After = [new CastAfter(4307478, 8.0)] };

		/// <summary>Havoc's Blast Wave: as the fight opens, then every 12.0 s, in 11 of 11 captured fights.</summary>
		public static readonly CreatureCastAttack HavocBlastWave = new(66765, 4308757, 10f, 700, 5)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 12.0 };

		/// <summary>Every cast in this file, for <see cref="CreatureKits.AllCasts" />.</summary>
		public static readonly CreatureCastAttack[] Casts =
		[
			ArbanusBloodDraw, ArbanusUnholyWord, ArbanusGrimBane, HathorKaConsume, HathorKaPestilentBolt, HathorKaMiasma, HathorKaVirulentSpark, DaimoneImmunity, DaimoneFury,
			DaimoneStagger, IxionBrilliance, IxionImmunity, IxionFury, KharonImmunity, KharonIncinerate, KharonLivingFirestorm, GyasImpel, GyasImmunity,
			GyasSecondFormImpel, GyasSecondFormImmunity, GyasSecondFormSnareProtection, GyasSecondFormWhirlwind, GyasSecondFormHeedless, GyasSecondFormExecute,
			KeeperGlacier, KeeperGlacier2, KeeperAnimateArtifact, FavoredSpiritualAttunement, FavoredHalo, FavoredHolyArc, FavoredSmite, HollowKnightSingingSword,
			HollowKnightShatter, HollowKnightTarget, HollowKnightDemolish, SlaveOfDemonicSweep, SlaveOfRage, PhylacteryUnholyRetribution, PhylacterySoulFlay, ThothAmonImmunityAndTaunt, ThothAmonSet,
			ThothAmonLaterSet, ThothAmonEtherealLash, ThothAmonSacrilege, ThothAmonLaterSacrilege, ThothAmonBegone, ThothAmonAegis, ThothAmonMarkOfAcheron, ThothAmonPrecognitionOfDoom,
			ThothAmonShadowSurge, ThothAmonShadowSurge2, ThothAmonSoulChannel, ThothAmonIdleImmunityAndTaunt, HavocBlastWave
		];

		/// <summary>The kits by template, for <see cref="CreatureKits.For" />.</summary>
		public static readonly KeyValuePair<uint, CreatureKit>[] Kits = [.. new Dictionary<uint, CreatureKit>
		{
			// Arbanus: melee and 3 casts, Grim Bane from 49.6% health. He speaks on the pull, and again by 49.6% health in 5 of 5 captured fights.
			[17206] = new(false, false, 0, [ArbanusBloodDraw, ArbanusUnholyWord])
			{
				Phases = [new CreatureKitPhase(0, [ArbanusBloodDraw, ArbanusUnholyWord, ArbanusGrimBane]) { BelowHealthPercent = 49.6 }],
				Script = new BossScript(1, []) { Voice = BossVoice.StockphraseBare, HealthLines = [new BossHealthLine(2, 49.6)] }
			},
			// Hathor-Ka: no melee, 4 casts. She speaks on the pull and as she dies.
			[8234] = new(false, true, 0, [HathorKaConsume, HathorKaPestilentBolt, HathorKaMiasma, HathorKaVirulentSpark])
			{
				Script = new BossScript(1, []) { Voice = BossVoice.StockphraseBare, DeathLine = 2 }
			},
			// Daimone: melee and 3 casts. He speaks as Ixion arrives (Kharon's script), in 6 of 6 captured fights.
			[10167] = new(false, false, 0, [DaimoneImmunity, DaimoneFury, DaimoneStagger])
			{
				Script = new BossScript(null, []) { Voice = BossVoice.StockphraseBare }
			},
			// Ixion: melee and 3 casts. He speaks 4.3 to 4.6 s after he arrives, 0.2 s of it before his pull, in 6 of 6 captured fights.
			[10169] = new(false, false, 0, [IxionBrilliance, IxionImmunity, IxionFury])
			{
				Script = new BossScript(null, [new BossLine(3, 4.2)]) { Voice = BossVoice.StockphraseBare }
			},
			// Kharon: no melee, 3 casts. Its line comes 2.5 to 2.6 s in, in 7 of 7 captured fights. At 50.1% of
			// its health Ixion arrives, and Daimone greets him, in 6 of the 6 captured fights that got there.
			[10168] = new(false, true, 0, [KharonImmunity, KharonIncinerate, KharonLivingFirestorm])
			{
				Script = new BossScript(null, [new BossLine(3, 2.5)])
				{
					Voice = BossVoice.StockphraseBare,
					HealthSpawns = [new BossHealthSpawn(10169, new Vector3(275.4f, 194.88f, 299.59f), new Quaternion(0f, 0.9991f, 0f, -0.0414f), 50.1) { Herald = new BossHerald(10167, 1) }]
				}
			},
			// Master Gyas: melee and 2 casts. At 49.2% health he gives way to his second form (10165).
			[18114] = new(false, false, 0, [GyasImpel, GyasImmunity])
			{
				Script = new BossScript(null, []) { NextForm = new BossNextForm(10165, new Vector3(374.05f, 212.8f, 160.84f), new Quaternion(0f, 0.0398f, 0f, 0.9992f), 49.2) }
			},
			// Master Gyas: melee and 6 casts.
			[10165] = new(false, false, 0, [GyasSecondFormImpel, GyasSecondFormImmunity, GyasSecondFormSnareProtection, GyasSecondFormWhirlwind, GyasSecondFormHeedless, GyasSecondFormExecute])
			{
				Script = new BossScript(null, [])
			},
			// The Keeper of Artifacts: melee and 3 casts. It speaks on the pull.
			[8237] = new(false, false, 0, [KeeperGlacier, KeeperGlacier2, KeeperAnimateArtifact])
			{
				// His way in opens again on a wipe, but on his own death it stays shut until the Hollow Knight falls.
				Script = new BossScript(2, []) { Voice = BossVoice.StockphraseBare, Doors = new BossDoors(["keeper_door_1"], ["keeper_door_1"], []) }
			},
			// Favored of Louhi: no melee, 4 casts.
			[8235] = new(false, true, 0, [FavoredSpiritualAttunement, FavoredHalo, FavoredHolyArc, FavoredSmite])
			{
				Script = new BossScript(null, []) { Doors = new BossDoors(["white_hand_door_1"], ["white_hand_door_1"], ["white_hand_door_1", "white_hand_door_2"]) }
			},
			// Hollow Knight: no melee, 4 casts. It marks a target, walks up to it and strikes, over and over, and shatters after
			// every fifth strike. It speaks on the pull, and at 9.7 to 10.1% health in 4 of 4 captured fights.
			[17784] = new(false, true, 0, [HollowKnightSingingSword, HollowKnightShatter, HollowKnightTarget, HollowKnightDemolish])
			{
				HoldRange = 5f,
				Script = new BossScript(1, []) { Voice = BossVoice.StockphraseBare, HealthLines = [new BossHealthLine(3, 10.1)], Doors = new BossDoors([], ["keeper_door_1"], ["keeper_door_1", "keeper_door_2"]) }
			},
			// Slave of the Ring: melee and 2 casts.
			[17675] = new(false, false, 0, [SlaveOfDemonicSweep, SlaveOfRage])
			{
				Script = new BossScript(null, [])
			},
			// Phylactery: it never moves or swings, and has 2 casts.
			[10244] = new(true, true, 0, [PhylacteryUnholyRetribution, PhylacterySoulFlay])
			{
				Script = new BossScript(null, [])
			},
			// Thoth-Amon: no melee, 11 casts in three sets. He speaks on the pull. At 74.9% health he stops attacking and marks
			// his foes for Acheron; at 61.0% King Conan arrives, the Slave of the Ring 7.0 s after him, and Thoth-Amon takes up
			// his attacks again, in 8 of the 8 captured fights that got there.
			[8181] = new(false, true, 0, [ThothAmonImmunityAndTaunt, ThothAmonSet, ThothAmonEtherealLash, ThothAmonSacrilege])
			{
				Idle = ThothAmonWait,
				SpawnAction = 41413, // on 12 of 12 captured respawns
				Phases =
				[
					new CreatureKitPhase(0, [ThothAmonBegone, ThothAmonAegis, ThothAmonMarkOfAcheron]) { BelowHealthPercent = 74.9 },
					new CreatureKitPhase(0, [ThothAmonPrecognitionOfDoom, ThothAmonShadowSurge, ThothAmonShadowSurge2, ThothAmonLaterSet, ThothAmonEtherealLash, ThothAmonLaterSacrilege]) { BelowHealthPercent = 61.0 }
				],
				Script = new BossScript(15, [])
				{
					Voice = BossVoice.StockphraseBare,
					Doors = new BossDoors(["thoth_door_1"], ["thoth_door_1"], ["thoth_door_1"]),
					HealthSpawns =
					[
						new BossHealthSpawn(17679, new Vector3(152.98f, 289.6f, 349.63f), new Quaternion(0f, 0.0074f, 0f, 1f), 61.0),
						new BossHealthSpawn(17675, new Vector3(148.36f, 289.6f, 410.86f), new Quaternion(0f, 0.7217f, 0f, 0.6922f), 61.0, 7.0)
					]
				}
			},
			// Havoc: melee and 1 cast.
			[18135] = new(false, false, 0, [HavocBlastWave])
			{
				Script = new BossScript(null, [])
			}
		}];
	}
}
