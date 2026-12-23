using System.Collections.Generic;
using System.Numerics;
using Faolan.Core.Enums;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     The boss fights of the Black Ring Citadel (3034, 3044 and 3045).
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
	internal static class BlackRingCitadelKits
	{
		/// <summary>The five spots Sabazios's serpents come up at.</summary>
		private static readonly Vector3[] VaultSpots =
			[new(304f, 167.92f, 380f), new(283.5f, 167.92f, 380f), new(283.5f, 167.92f, 446f), new(263f, 167.92f, 413f), new(304f, 167.92f, 446f)];

		/// <summary>The six spots the Shadow Imps come in at.</summary>
		private static readonly Vector3[] ImpSpots =
		[
			new(466.67f, 130.8f, 323.4f), new(453.84f, 130.8f, 338.8f), new(466.7f, 130.8f, 369.46f), new(510.2f, 130.8f, 354.1f), new(497.42f, 130.8f, 323.38f),
			new(497.45f, 130.8f, 369.48f)
		];

		/// <summary>Sabazios the Insane's Toxic Frailty, at the target: 12.0 s in, then every 13.9 s, in 2 of 2 captured fights.</summary>
		public static readonly CreatureCastAttack SabaziosToxicFrailty = new(52738, 402976, 30f, 0, 0)
			{ Damage = 0, IntervalSeconds = 13.9, FirstSeconds = 12.0 };

		/// <summary>Yaremka the Soul Eater's Eat Soul, at the target: 19.1 s in, then every 17.4 s, in 2 of 2 captured fights.</summary>
		public static readonly CreatureCastAttack YaremkaEatSoul = new(66765, 364433, 5f, 100, 0)
			{ Damage = 0, IntervalSeconds = 17.4, FirstSeconds = 19.1 };

		/// <summary>Yaremka the Soul Eater's Power Smash: 22.6 s in, then every 20.4 s, in 2 of 2 captured fights. Hits for a median 1,410 within 10 (4083374).</summary>
		public static readonly CreatureCastAttack YaremkaPowerSmash = new(66765, 569526, 10f, 100, 0)
			{ OnSelf = true, Area = 10f, HitSpellId = 4083374, Damage = 1410, School = DamageSchool.Crushing, IntervalSeconds = 20.4, FirstSeconds = 22.6 };

		/// <summary>Yaremka the Soul Eater's Pacify: 38.9 s in, then every 38.4 s, in 2 of 2 captured fights.</summary>
		public static readonly CreatureCastAttack YaremkaPacify = new(66765, 364436, 0f, 100, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 38.4, FirstSeconds = 38.9 };

		/// <summary>Blood-fused Black Ring Gargoyle's Bleeding Wound Proc: as the fight opens, once, in 2 of 2 captured fights.</summary>
		public static readonly CreatureCastAttack BloodFusedBlackRingGargoyleBleedingWoundProc = new(66765, 325870, 0f, 0, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1 };

		/// <summary>Blood-fused Black Ring Gargoyle's Forgotten, at the target: 23.1 s in, then every 21.9 s, in 2 of 2 captured fights.</summary>
		public static readonly CreatureCastAttack BloodFusedBlackRingGargoyleForgotten = new(66765, 3952517, 20f, 0, 0)
			{ Damage = 0, IntervalSeconds = 21.9, FirstSeconds = 23.1 };

		/// <summary>Blood-fused Black Ring Gargoyle's PBAOE Fear: 31.9 s in, then every 32.3 s, in 2 of 2 captured fights.</summary>
		public static readonly CreatureCastAttack BloodFusedBlackRingGargoylePBAOEFear = new(66765, 325862, 80f, 0, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 32.3, FirstSeconds = 31.9 };

		/// <summary>Excorant the Gargoyle Master's Excorant Immunity Shield: 0.5 s in, once, in 2 of 2 captured fights.</summary>
		public static readonly CreatureCastAttack ExcorantImmunityShield = new(52738, 566944, 0f, 0, 0)
			{ OnSelf = true, Damage = 0, FirstSeconds = 0.5, MaxCasts = 1 };

		/// <summary>Chatha the Demon Lord's Inferno: 13.7 s in, then every 20.5 s, in 1 of 1 captured fight.</summary>
		public static readonly CreatureCastAttack DemonLordChathaInferno = new(66765, 873753, 8f, 200, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 20.5, FirstSeconds = 13.7 };

		/// <summary>Chatha the Demon Lord's Power Smash: 19.8 s in, then every 20.8 s, in 1 of 1 captured fight. Hits for a median 1,600 within 10 (3872938).</summary>
		public static readonly CreatureCastAttack DemonLordChathaPowerSmash = new(66765, 3872937, 10f, 100, 0)
			{ OnSelf = true, Area = 10f, HitSpellId = 3872938, Damage = 1600, School = DamageSchool.Crushing, IntervalSeconds = 20.8, FirstSeconds = 19.8 };

		/// <summary>Chatha the Demon Lord's Savage Toss, at the target: 35.6 s in, then every 35.8 s, in 1 of 1 captured fight.</summary>
		public static readonly CreatureCastAttack DemonLordChathaSavageToss = new(66765, 3954535, 7f, 50, 0)
			{ Damage = 0, IntervalSeconds = 35.8, FirstSeconds = 35.6 };

		/// <summary>Chatha Commander of Demons's Lasting Burn, at the target: 10.6 s in, then every 12.7 s, in 1 of 1 captured fight.</summary>
		public static readonly CreatureCastAttack ChathaCommanderLastingBurn = new(52738, 873742, 30f, 200, 0)
			{ Damage = 0, IntervalSeconds = 12.7, FirstSeconds = 10.6 };

		/// <summary>Seruah's Astral Force, at the target: 25.7 s in, then every 16.6 s, in 1 of 1 captured fight.</summary>
		public static readonly CreatureCastAttack SeruahAstralForce = new(52738, 3952658, 100f, 100, 0)
			{ Damage = 0, IntervalSeconds = 16.6, FirstSeconds = 25.7 };

		/// <summary>Succubus's Frostwind: 4.8 s in, then every 18.4 s, in 1 of 1 captured fight. Hits for a median 751 within 5 (873800).</summary>
		public static readonly CreatureCastAttack SuccubusFrostwind = new(66765, 873801, 8f, 200, 0)
			{ OnSelf = true, Area = 5f, HitSpellId = 873800, Damage = 751, School = DamageSchool.Cold, IntervalSeconds = 18.4, FirstSeconds = 4.8 };

		/// <summary>Succubus's Charmed, at the target: 10.6 s in, then every 27.9 s, in 1 of 1 captured fight.</summary>
		public static readonly CreatureCastAttack SuccubusCharmed = new(66765, 318934, 17f, 100, 0)
			{ Damage = 0, IntervalSeconds = 27.9, FirstSeconds = 10.6 };

		/// <summary>Shadow Imp Lord's Overwhelming Darkness: as the fight opens, once, in 3 of 3 captured fights.</summary>
		public static readonly CreatureCastAttack ShadowImpLordOverwhelmingDarkness = new(66779, 4043135, 30f, 0, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1 };

		/// <summary>Shadow Imp Lord's Consume Shadows: as the fight opens, once, in 3 of 3 captured fights.</summary>
		public static readonly CreatureCastAttack ShadowImpLordConsumeShadows = new(66779, 3961949, 30f, 0, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1 };

		/// <summary>Leviathus's Punch Drunk, at the target: 8.8 s in, then every 21.6 s, in 3 of 3 captured fights.</summary>
		public static readonly CreatureCastAttack LeviathusPunchDrunk = new(66765, 873734, 100f, 0, 0)
			{ Damage = 0, IntervalSeconds = 21.6, FirstSeconds = 8.8 };

		/// <summary>Leviathus's Ignited, at the target: 15.3 s in, then every 20.1 s, in 3 of 3 captured fights.</summary>
		public static readonly CreatureCastAttack LeviathusIgnited = new(66765, 873736, 100f, 0, 0)
			{ Damage = 0, IntervalSeconds = 20.1, FirstSeconds = 15.3 };

		/// <summary>Leviathus's Shield of the Void: 17.0 s in, then every 38.8 s, in 3 of 3 captured fights.</summary>
		public static readonly CreatureCastAttack LeviathusShieldOfTheVoid = new(66765, 3968328, 17f, 0, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 38.8, FirstSeconds = 17.0 };

		/// <summary>Leviathus's Demonic Current, at every player at once: 8.3 s after each Shield of the Void, on 36 of 36 captured ones. Hits for a median 4,703.</summary>
		public static readonly CreatureCastAttack LeviathusDemonicCurrent = new(68733, 873732, 100f, 0, 0)
			{ EachPlayer = true, Damage = 4703, School = DamageSchool.Electrical, After = [new CastAfter(3968328, 8.3)] };

		/// <summary>Leviathus's Drained Soul, at the target: at 49.6%, 24.7% and 9.5% health, in 3 of 3 captured fights.</summary>
		public static readonly CreatureCastAttack LeviathusDrainedSoul = new(66765, 3963901, 100f, 0, 0)
			{ Damage = 0, HealthSteps = [49.6, 24.7, 9.5], MaxCasts = 3 };

		/// <summary>Leviathus's Flame Torrent, at the target: right after each Drained Soul, in 3 of 3 captured fights. Hits for a median 5,450.</summary>
		public static readonly CreatureCastAttack LeviathusFlameTorrent = new(66765, 3963904, 100f, 300, 0)
			{ Damage = 5450, School = DamageSchool.Fire, After = [new CastAfter(3963901, 0)], MaxCasts = 3 };

		/// <summary>Athyr-Bast the Shadow Master's Touch of Fifty Winters, at the target: 13.2 s in, then every 16.9 s, in 3 of 3 captured fights. Hits for a median 1,724.</summary>
		public static readonly CreatureCastAttack AthyrBastTouchOfFiftyWinters = new(52738, 813139, 10f, 0, 0)
			{ Damage = 1724, School = DamageSchool.Cold, IntervalSeconds = 16.9, FirstSeconds = 13.2 };

		/// <summary>Athyr-Bast the Shadow Master's Frozen: at 94.9% health, then every 15.7 s, in 3 of 3 captured fights.</summary>
		public static readonly CreatureCastAttack AthyrBastFrozen = new(52738, 813137, 10f, 0, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 15.7, BelowHealthPercent = 94.9 };

		/// <summary>Every cast in this file, for <see cref="CreatureKits.AllCasts" />.</summary>
		public static readonly CreatureCastAttack[] Casts =
		[
			SabaziosToxicFrailty, YaremkaEatSoul, YaremkaPowerSmash, YaremkaPacify, BloodFusedBlackRingGargoyleBleedingWoundProc,
			BloodFusedBlackRingGargoyleForgotten, BloodFusedBlackRingGargoylePBAOEFear, ExcorantImmunityShield, DemonLordChathaInferno, DemonLordChathaPowerSmash,
			DemonLordChathaSavageToss, ChathaCommanderLastingBurn, SeruahAstralForce, SuccubusFrostwind, SuccubusCharmed, ShadowImpLordOverwhelmingDarkness,
			ShadowImpLordConsumeShadows, LeviathusPunchDrunk, LeviathusIgnited, LeviathusShieldOfTheVoid, LeviathusDemonicCurrent, LeviathusDrainedSoul, LeviathusFlameTorrent,
			AthyrBastTouchOfFiftyWinters, AthyrBastFrozen
		];

		/// <summary>The kits by template, for <see cref="CreatureKits.For" />.</summary>
		public static readonly KeyValuePair<uint, CreatureKit>[] Kits = [.. new Dictionary<uint, CreatureKit>
		{
			// Sabazios the Insane: melee and 1 cast. Blood Vipers, Constrictors and Elapids come up at five spots of the room, each kind on its own clock.
			[11190] = new(false, false, 0, [SabaziosToxicFrailty])
			{
				Script = new BossScript(null, [])
				{
					Hazards =
					[
						new BossWave([11195], VaultSpots, false, 0.3, 2.1) { RandomSpot = true },
						new BossWave([11196], VaultSpots, false, 3.6, 7.1) { RandomSpot = true },
						new BossWave([11197], VaultSpots, false, 8.6, 12.1) { RandomSpot = true }
					]
				}
			},
			// Yaremka the Soul Eater: melee and 3 casts.
			[8220] = new(false, false, 0, [YaremkaEatSoul, YaremkaPowerSmash, YaremkaPacify])
			{
				Script = new BossScript(null, [])
			},
			// Blood-fused Black Ring Gargoyle: melee and 3 casts.
			[11181] = new(false, false, 0, [BloodFusedBlackRingGargoyleBleedingWoundProc, BloodFusedBlackRingGargoyleForgotten, BloodFusedBlackRingGargoylePBAOEFear])
			{
				Script = new BossScript(null, [])
			},
			// Excorant the Gargoyle Master: melee and 1 cast.
			[8221] = new(false, false, 0, [ExcorantImmunityShield])
			{
				Script = new BossScript(null, [])
			},
			// Chatha the Demon Lord: melee and 3 casts.
			[11182] = new(false, false, 0, [DemonLordChathaInferno, DemonLordChathaPowerSmash, DemonLordChathaSavageToss])
			{
				Script = new BossScript(null, [])
			},
			// Chatha Commander of Demons: melee and 1 cast. At 59.8% health he gives way to Chatha the Demon Lord (11182).
			[8218] = new(false, false, 0, [ChathaCommanderLastingBurn])
			{
				Script = new BossScript(null, []) { NextForm = new BossNextForm(11182, new Vector3(690.71f, 183.12f, 349f), new Quaternion(0f, 0.7071f, 0f, -0.7071f), 59.8) }
			},
			// Seruah: melee and 1 cast.
			[12023] = new(false, false, 0, [SeruahAstralForce])
			{
				Script = new BossScript(null, [])
			},
			// Succubus: melee and 2 casts.
			[11188] = new(false, false, 0, [SuccubusFrostwind, SuccubusCharmed])
			{
				Script = new BossScript(null, [])
			},
			// Shadow Imp Lord: melee and 2 casts. A Shadow Imp comes in every 3.1 s at one of six spots.
			[11194] = new(false, false, 0, [ShadowImpLordOverwhelmingDarkness, ShadowImpLordConsumeShadows])
			{
				Script = new BossScript(null, [], new BossWave([11193], ImpSpots, false, 3.8, 3.1) { RandomSpot = true })
			},
			// Leviathus: melee and 6 casts. His death brings in the Specter of Leviathus 4.9 s later.
			[11191] = new(false, false, 0, [LeviathusPunchDrunk, LeviathusIgnited, LeviathusShieldOfTheVoid, LeviathusDemonicCurrent, LeviathusDrainedSoul, LeviathusFlameTorrent])
			{
				Script = new BossScript(null, [], DeathSpawns: [new BossDeathSpawn(12241, new Vector3(585.88f, 142.32f, 368.15f), new Quaternion(0f, 0.7071f, 0f, -0.7071f), 4.9)])
			},
			// Athyr-Bast the Shadow Master: melee and 2 casts.
			[8219] = new(false, false, 0, [AthyrBastTouchOfFiftyWinters, AthyrBastFrozen])
			{
				Script = new BossScript(null, [])
			}
		}];
	}
}
