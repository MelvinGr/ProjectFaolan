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

		/// <summary>Hollow Knight's Shatter: at 95.6% health, then every 23.5 s, in 4 of 4 captured fights.</summary>
		public static readonly CreatureCastAttack HollowKnightShatter = new(52738, 4229292, 100f, 100, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 23.5, BelowHealthPercent = 95.6 };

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
			{ OnSelf = true, Damage = 0, MaxCasts = 1 };

		/// <summary>Thoth-Amon's Set, at the target: 0.1 s in, then every 47.2 s, in 17 of 17 captured fights.</summary>
		public static readonly CreatureCastAttack ThothAmonSet = new(52738, 4285939, 150f, 500, 41)
			{ Damage = 0, IntervalSeconds = 47.2, FirstSeconds = 0.1 };

		/// <summary>Thoth-Amon's Sacrilege, at the target: 7.1 s in, then every 2.0 s, in 17 of 17 captured fights. Hits for a median 3,861.</summary>
		public static readonly CreatureCastAttack ThothAmonSacrilege = new(52738, 4249845, 350f, 200, 0)
			{ Damage = 3861, School = DamageSchool.Holy, IntervalSeconds = 2.0, FirstSeconds = 7.1 };

		/// <summary>Thoth-Amon's Begone: 84.5 s in, once, in 17 of 17 captured fights.</summary>
		public static readonly CreatureCastAttack ThothAmonBegone = new(52738, 4248134, 100f, 0, 0)
			{ OnSelf = true, Damage = 0, FirstSeconds = 84.5, MaxCasts = 1 };

		/// <summary>Thoth-Amon's Aegis: 84.5 s in, once, in 17 of 17 captured fights.</summary>
		public static readonly CreatureCastAttack ThothAmonAegis = new(52738, 4259407, 100f, 0, 0)
			{ OnSelf = true, Damage = 0, FirstSeconds = 84.5, MaxCasts = 1 };

		/// <summary>Thoth-Amon's Mark of Acheron, at the target: at 75.6% health, then every 67.7 s, in 16 of 17 captured fights.</summary>
		public static readonly CreatureCastAttack ThothAmonMarkOfAcheron = new(52738, 4249140, 100f, 500, 0)
			{ Damage = 0, IntervalSeconds = 67.7, BelowHealthPercent = 75.6 };

		/// <summary>Thoth-Amon's Raise Corpse: 107.7 s in, then every 66.8 s, in 17 of 17 captured fights.</summary>
		public static readonly CreatureCastAttack ThothAmonRaiseCorpse = new(52738, 4254606, 0f, 500, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 66.8, FirstSeconds = 107.7 };

		/// <summary>Thoth-Amon's Generic Raid Boss Immunity: at 76.4% health, once, in 14 of 17 captured fights.</summary>
		public static readonly CreatureCastAttack ThothAmonImmunity = new(52738, 4189187, 0f, 1, 0)
			{ OnSelf = true, Damage = 0, BelowHealthPercent = 76.4, MaxCasts = 1 };

		/// <summary>Thoth-Amon's Precognition of Doom: at 61.0% health, then every 49.2 s, in 8 of 17 captured fights.</summary>
		public static readonly CreatureCastAttack ThothAmonPrecognitionOfDoom = new(52738, 4307478, 150f, 300, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 49.2, BelowHealthPercent = 61.0 };

		/// <summary>Thoth-Amon's Shadow Surge, at the target: at 61.0% health, then every 49.2 s, in 8 of 17 captured fights.</summary>
		public static readonly CreatureCastAttack ThothAmonShadowSurge = new(52738, 4285905, 150f, 500, 0)
			{ Damage = 0, IntervalSeconds = 49.2, BelowHealthPercent = 61.0 };

		/// <summary>Thoth-Amon's Shadow Surge, at the target: at 61.0% health, then every 49.2 s, in 8 of 17 captured fights. Hits for a median 1,543 within 8 (4285623).</summary>
		public static readonly CreatureCastAttack ThothAmonShadowSurge2 = new(52738, 4285618, 150f, 0, 0)
			{ Area = 8f, HitSpellId = 4285623, Damage = 1543, School = DamageSchool.Unholy, IntervalSeconds = 49.2, BelowHealthPercent = 61.0 };

		/// <summary>Havoc's Blast Wave: as the fight opens, then every 12.0 s, in 11 of 11 captured fights.</summary>
		public static readonly CreatureCastAttack HavocBlastWave = new(66765, 4308757, 10f, 700, 5)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 12.0 };

		/// <summary>Every cast in this file, for <see cref="CreatureKits.AllCasts" />.</summary>
		public static readonly CreatureCastAttack[] Casts =
		[
			ArbanusBloodDraw, ArbanusUnholyWord, HathorKaConsume, HathorKaPestilentBolt, HathorKaMiasma, HathorKaVirulentSpark, DaimoneImmunity, DaimoneFury,
			DaimoneStagger, IxionBrilliance, IxionImmunity, IxionFury, KharonImmunity, KharonIncinerate, KharonLivingFirestorm, GyasImpel, GyasImmunity,
			GyasSecondFormImpel, GyasSecondFormImmunity, GyasSecondFormSnareProtection, GyasSecondFormWhirlwind, GyasSecondFormHeedless, GyasSecondFormExecute,
			KeeperGlacier, KeeperGlacier2, KeeperAnimateArtifact, FavoredSpiritualAttunement, FavoredHalo, FavoredHolyArc, FavoredSmite, HollowKnightSingingSword,
			HollowKnightShatter, SlaveOfDemonicSweep, SlaveOfRage, PhylacteryUnholyRetribution, PhylacterySoulFlay, ThothAmonImmunityAndTaunt, ThothAmonSet,
			ThothAmonSacrilege, ThothAmonBegone, ThothAmonAegis, ThothAmonMarkOfAcheron, ThothAmonRaiseCorpse, ThothAmonImmunity, ThothAmonPrecognitionOfDoom,
			ThothAmonShadowSurge, ThothAmonShadowSurge2, HavocBlastWave
		];

		/// <summary>The kits by template, for <see cref="CreatureKits.For" />.</summary>
		public static readonly KeyValuePair<uint, CreatureKit>[] Kits = [.. new Dictionary<uint, CreatureKit>
		{
			// Arbanus: melee and 2 casts. He speaks on the pull, and again by 49.6% health in 5 of 5 captured fights.
			[17206] = new(false, false, 0, [ArbanusBloodDraw, ArbanusUnholyWord])
			{
				Script = new BossScript(1, []) { Voice = BossVoice.StockphraseBare, HealthLines = [new BossHealthLine(2, 49.6)] }
			},
			// Hathor-Ka: no melee, 4 casts. She speaks on the pull and as she dies.
			[8234] = new(false, true, 0, [HathorKaConsume, HathorKaPestilentBolt, HathorKaMiasma, HathorKaVirulentSpark])
			{
				Script = new BossScript(1, []) { Voice = BossVoice.StockphraseBare, DeathLine = 2 }
			},
			// Daimone: melee and 3 casts.
			[10167] = new(false, false, 0, [DaimoneImmunity, DaimoneFury, DaimoneStagger])
			{
				Script = new BossScript(null, [])
			},
			// Ixion: melee and 3 casts.
			[10169] = new(false, false, 0, [IxionBrilliance, IxionImmunity, IxionFury])
			{
				Script = new BossScript(null, [])
			},
			// Kharon: no melee, 3 casts. Its line comes 2.5 to 2.6 s in, in 7 of 7 captured fights.
			[10168] = new(false, true, 0, [KharonImmunity, KharonIncinerate, KharonLivingFirestorm])
			{
				Script = new BossScript(null, [new BossLine(3, 2.5)]) { Voice = BossVoice.StockphraseBare }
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
				Script = new BossScript(2, []) { Voice = BossVoice.StockphraseBare }
			},
			// Favored of Louhi: no melee, 4 casts.
			[8235] = new(false, true, 0, [FavoredSpiritualAttunement, FavoredHalo, FavoredHolyArc, FavoredSmite])
			{
				Script = new BossScript(null, [])
			},
			// Hollow Knight: no melee, 2 casts. It speaks on the pull, and at 9.7 to 10.1% health in 4 of 4 captured fights.
			[17784] = new(false, true, 0, [HollowKnightSingingSword, HollowKnightShatter])
			{
				Script = new BossScript(1, []) { Voice = BossVoice.StockphraseBare, HealthLines = [new BossHealthLine(3, 10.1)] }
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
			// Thoth-Amon: no melee, 11 casts. He speaks on the pull.
			[8181] = new(false, true, 0, [ThothAmonImmunityAndTaunt, ThothAmonSet, ThothAmonSacrilege, ThothAmonBegone, ThothAmonAegis, ThothAmonMarkOfAcheron, ThothAmonRaiseCorpse, ThothAmonImmunity, ThothAmonPrecognitionOfDoom, ThothAmonShadowSurge, ThothAmonShadowSurge2])
			{
				Script = new BossScript(15, []) { Voice = BossVoice.StockphraseBare }
			},
			// Havoc: melee and 1 cast.
			[18135] = new(false, false, 0, [HavocBlastWave])
			{
				Script = new BossScript(null, [])
			}
		}];
	}
}
