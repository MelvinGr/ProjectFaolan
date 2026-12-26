using System.Collections.Generic;
using System.Numerics;
using Faolan.Core.Enums;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     The fights of named bosses of the open zones and small dungeons, each with one or a few casts of its own.
	/// </summary>
	/// <remarks>
	///     Every cast here was captured beginning and landing, and keeps the action, lead, cast time and target of its
	///     record. Its clock is the median over the captured fights, the health it waits for, or the cast it follows; one
	///     that kept to none of these is left out. A boss that swung at most twice in its captured fights is a pure caster. A cast
	///     states damage only where its hits were captured. [V2: the captured fights of the creatures named here.]
	/// </remarks>
	internal static class NamedBossKits
	{
		/// <summary>The spots of the tomb Nadjen's copies appear at: each cast takes the five nearest him.</summary>
		private static readonly Vector3[] DefilerSpots =
		[
			new(193.7f, 26.8f, 281.1f), new(196.7f, 25.3f, 281.1f), new(201.9f, 23.5f, 281.9f), new(202.2f, 23.6f, 276.9f), new(202.7f, 23.6f, 273.1f),
			new(205.9f, 23.6f, 277f), new(206.5f, 23.5f, 280.9f), new(207.4f, 23.5f, 285.8f), new(210.1f, 23.5f, 280.7f), new(210.2f, 23.6f, 277f),
			new(214f, 23.6f, 281.5f), new(214.1f, 23.5f, 259.5f), new(217.3f, 23.5f, 265.8f), new(217.7f, 23.5f, 252f), new(218.2f, 23.5f, 262f),
			new(218.7f, 23.5f, 249.2f), new(220.2f, 23.5f, 267.4f), new(221.2f, 23.5f, 251.4f), new(223f, 23.5f, 265.2f), new(224.6f, 23.5f, 250.1f),
			new(225.6f, 23.5f, 268.2f), new(227.4f, 23.6f, 272f), new(227.6f, 23.5f, 252.5f), new(229.2f, 23.5f, 257f), new(229.7f, 23.5f, 264.5f),
			new(230.1f, 23.5f, 248.9f), new(230.3f, 23.5f, 260.3f), new(230.4f, 23.5f, 269.2f), new(231.2f, 23.5f, 273.7f), new(231.4f, 23.5f, 254.2f),
			new(233f, 23.5f, 266.3f)
		];

		/// <summary>Blood Draw's drain on its target, at 2.5 and 5.0 s of the channel.</summary>
		private static readonly CreatureCastAttack BloodDrawPulse = new(52738, 5022719, 15f, 0, 0)
			{ Damage = 370, School = DamageSchool.Piercing, IntervalSeconds = 2.5 };

		/// <summary>The Indestructible of Gvael's rain of arrows, as it appears.</summary>
		public static readonly CreatureCastAttack RainIndestructible = new(66779, 4051896, 100f, 0, 0)
			{ OnSelf = true, Damage = 0, FirstSeconds = 0.2, MaxCasts = 1 };

		/// <summary>The Rain of Arrows (5029005) it casts with it.</summary>
		public static readonly CreatureCastAttack RainFalling = new(66779, 5029005, 0f, 0, 0)
			{ OnSelf = true, Damage = 0, FirstSeconds = 0.2, MaxCasts = 1 };

		/// <summary>A helper that stands where it was put and never swings.</summary>
		private static CreatureKit Helper(CreatureCastAttack aura, params CreatureCastAttack[] casts)
		{
			return new CreatureKit(true, true, 0, casts) { Aura = aura };
		}

		/// <summary>Nadjen the Defiler's Undying Service: as the fight opens, then every 32.2 s.</summary>
		public static readonly CreatureCastAttack NadjenUndyingService = new(52738, 5055941, 0f, 150, 30)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 32.2 };

		/// <summary>Nadjen the Defiler's Skeletal Shards: 11.3 s in, then every 12.2 s.</summary>
		public static readonly CreatureCastAttack NadjenSkeletalShards = new(52738, 5055218, 0f, 300, 0)
		{
			OnSelf = true, Damage = 0, IntervalSeconds = 12.2, FirstSeconds = 11.3,
			Summon = new CastSummon(22371, CastSummonPlace.NearestSpots, 10.0) { Spots = DefilerSpots, Count = 5, FromBegin = true }
		};

		/// <summary>Nadjen the Defiler's Timeworn Horrors: 36.3 s in, then every 57.2 s.</summary>
		public static readonly CreatureCastAttack NadjenTimewornHorrors = new(52738, 5055234, 0f, 500, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 57.2, FirstSeconds = 36.3 };

		/// <summary>Sofie Many Encounters' Web Spray: 8.5 s in, then every 23.7 s.</summary>
		public static readonly CreatureCastAttack SofieWebSpray = new(66765, 4229363, 3f, 300, 20)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 23.7, FirstSeconds = 8.5 };

		/// <summary>Sofie Many Encounters' Devour, at the target: 12.2 s in, then every 23.4 s.</summary>
		public static readonly CreatureCastAttack SofieDevour = new(66765, 4230068, 2f, 550, 15)
			{ Damage = 0, IntervalSeconds = 23.4, FirstSeconds = 12.2 };

		/// <summary>Gvael the Trespasser's Leg Shot, at the target: as the fight opens, then every 22.2 s. Hits for a median 53.</summary>
		public static readonly CreatureCastAttack GvaelLegShot = new(52738, 4056426, 30f, 150, 20)
			{ Damage = 53, School = DamageSchool.Piercing, IntervalSeconds = 22.2 };

		/// <summary>Gvael the Trespasser's Rain of Arrows, at the target: 5.4 s in, then every 18.4 s.</summary>
		public static readonly CreatureCastAttack GvaelRainOfArrows = new(52738, 5029004, 20f, 148, 16)
			{ Damage = 0, IntervalSeconds = 18.4, FirstSeconds = 5.4, Summon = new CastSummon(21947, CastSummonPlace.Target, 7.7) };

		/// <summary>The Vanir Shaman of the Wild Lands' Lightning Strike, at the target: back to back between his other casts.</summary>
		public static readonly CreatureCastAttack VanirShamanLightningStrike = new(52738, 3155409, 25f, 250, 0)
			{ School = DamageSchool.Electrical };

		/// <summary>The Vanir Shaman of the Wild Lands' Corrupted Claws: 2.8 s in, then every 13.3 s.</summary>
		public static readonly CreatureCastAttack VanirShamanCorruptedClaws = new(52738, 3155784, 0f, 200, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 13.3, FirstSeconds = 2.8 };

		/// <summary>The Vanir Shaman of the Wild Lands' Vital Shock, at the target: back to back between his other casts.</summary>
		public static readonly CreatureCastAttack VanirShamanVitalShock = new(52738, 4063233, 17f, 250, 0)
			{ School = DamageSchool.Electrical };

		/// <summary>Audun Nightstalker's Continous Life Force: 1.7 s in, then every 29.9 s.</summary>
		public static readonly CreatureCastAttack AudunContinousLifeForce = new(52738, 209436, 10f, 200, 18)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 29.9, FirstSeconds = 1.7 };

		/// <summary>Audun Nightstalker's Magic Shield: 7.1 s in, then every 29.9 s.</summary>
		public static readonly CreatureCastAttack AudunMagicShield = new(52738, 3888507, 0f, 0, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 29.9, FirstSeconds = 7.1 };

		/// <summary>Audun Nightstalker's Melee Shield: 18.3 s in, then every 29.8 s.</summary>
		public static readonly CreatureCastAttack AudunMeleeShield = new(52738, 3888770, 0f, 0, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 29.8, FirstSeconds = 18.3 };

		/// <summary>The Ymirish Wolfrunner's Shockblast, at the target: back to back between his other casts.</summary>
		public static readonly CreatureCastAttack WolfrunnerShockblast = new(52738, 3148110, 17f, 300, 0)
			{ HitSpellId = 3148111, School = DamageSchool.Electrical };

		/// <summary>The Ymirish Houndmaster's Expose Weakness, at the target: 3.3 s in, then every 18.4 s.</summary>
		public static readonly CreatureCastAttack HoundmasterExposeWeakness = new(52738, 252025, 17f, 10, 0)
			{ Damage = 0, IntervalSeconds = 18.4, FirstSeconds = 3.3 };

		/// <summary>Jorgrimm's Ice Barrier: 1.3 s in, once.</summary>
		public static readonly CreatureCastAttack JorgrimmIceBarrier = new(52738, 212901, 0f, 10, 0)
			{ OnSelf = true, Damage = 0, FirstSeconds = 1.3, MaxCasts = 1 };

		/// <summary>Saddur's Rooted, at the target: 12.3 s in, once.</summary>
		public static readonly CreatureCastAttack SaddurRooted = new(52738, 210898, 15f, 0, 20)
			{ Damage = 0, FirstSeconds = 12.3, MaxCasts = 1 };

		/// <summary>The Bat Demon's Knockback, at the target: as the fight opens, once.</summary>
		public static readonly CreatureCastAttack BatDemonKnockback = new(66765, 229902, 5f, 250, 0)
			{ Damage = 0, MaxCasts = 1 };

		/// <summary>The Bat Demon's Stamina Drain, at the target: 12.5 s in, once.</summary>
		public static readonly CreatureCastAttack BatDemonStaminaDrain = new(66765, 210131, 17f, 10, 30)
			{ Damage = 0, FirstSeconds = 12.5, MaxCasts = 1 };

		/// <summary>The Red Hand High Priest's Repenting, at the target: 3.3 s in, once. Hits for a median 22.</summary>
		public static readonly CreatureCastAttack HighPriestRepenting = new(52738, 3952246, 17f, 10, 0)
			{ Damage = 22, School = DamageSchool.Holy, FirstSeconds = 3.3, MaxCasts = 1 };

		/// <summary>
		///     The Prime Apostle of Set's Blood Draw, at the target: as the fight opens, then every 8.5 s. It drains 370
		///     piercing each 2.5 s of the channel.
		/// </summary>
		public static readonly CreatureCastAttack PrimeApostleBloodDraw = new(52738, 5022719, 15f, 750, 0)
			{ Damage = 0, IntervalSeconds = 8.5, ChannelPulse = BloodDrawPulse };

		/// <summary>Hong Gildong's Pestilential Blast, at the target: back to back between his other casts. Hits for a median 293.</summary>
		public static readonly CreatureCastAttack HongGildongPestilentialBlast = new(52738, 3154428, 17f, 250, 0)
			{ Damage = 293, School = DamageSchool.Unholy };

		/// <summary>Hong Gildong's Vital Shock, at the target: back to back between his other casts. Hits for a median 264.</summary>
		public static readonly CreatureCastAttack HongGildongVitalShock = new(52738, 4063233, 17f, 250, 0)
			{ Damage = 264, School = DamageSchool.Electrical };

		/// <summary>Hong Gildong's Lightning Strike, at the target: back to back between his other casts. Hits for a median 288.</summary>
		public static readonly CreatureCastAttack HongGildongLightningStrike = new(52738, 3155409, 25f, 250, 0)
			{ Damage = 288, School = DamageSchool.Electrical };

		/// <summary>Every cast in this file, for <see cref="CreatureKits.AllCasts" />.</summary>
		public static readonly CreatureCastAttack[] Casts =
		[
			NadjenUndyingService, NadjenSkeletalShards, NadjenTimewornHorrors, SofieWebSpray, SofieDevour, GvaelLegShot, GvaelRainOfArrows,
			VanirShamanLightningStrike, VanirShamanCorruptedClaws, VanirShamanVitalShock, AudunContinousLifeForce, AudunMagicShield, AudunMeleeShield,
			WolfrunnerShockblast, HoundmasterExposeWeakness, JorgrimmIceBarrier, SaddurRooted, BatDemonKnockback, BatDemonStaminaDrain,
			HighPriestRepenting, PrimeApostleBloodDraw, HongGildongPestilentialBlast, HongGildongVitalShock, HongGildongLightningStrike,
			RainIndestructible, RainFalling
		];

		/// <summary>The kits by template, for <see cref="CreatureKits.For" />.</summary>
		public static readonly KeyValuePair<uint, CreatureKit>[] Kits = [.. new Dictionary<uint, CreatureKit>
		{
			// Nadjen the Defiler.
			[22368] = new(false, false, 0, [NadjenUndyingService, NadjenSkeletalShards, NadjenTimewornHorrors])
			{
				Script = new BossScript(null, [])
			},
			// Sofie Many Encounters.
			[22040] = new(false, false, 0, [SofieWebSpray, SofieDevour])
			{
				Script = new BossScript(null, [])
			},
			// Gvael the Trespasser.
			[21962] = new(false, false, 0, [GvaelLegShot, GvaelRainOfArrows])
			{
				Script = new BossScript(null, [])
			},
			// The Vanir Shaman of the Wild Lands. He casts back to back. His bolts were all absorbed in the capture, so they
			// deal what his level gives.
			[587] = new(false, true, 0, [VanirShamanLightningStrike, VanirShamanCorruptedClaws, VanirShamanVitalShock])
			{
				Script = new BossScript(null, [])
			},
			// Audun Nightstalker.
			[13257] = new(false, false, 0, [AudunContinousLifeForce, AudunMagicShield, AudunMeleeShield])
			{
				Script = new BossScript(null, [])
			},
			// The Ymirish Wolfrunner. He casts back to back; the bolt was absorbed in the capture, so it deals what his level
			// gives.
			[9660] = new(false, true, 0, [WolfrunnerShockblast])
			{
				Script = new BossScript(null, [])
			},
			// The Ymirish Houndmaster.
			[9658] = new(false, false, 0, [HoundmasterExposeWeakness])
			{
				Script = new BossScript(null, [])
			},
			// Jorgrimm.
			[12336] = new(false, false, 0, [JorgrimmIceBarrier])
			{
				Script = new BossScript(null, [])
			},
			// Saddur.
			[9500] = new(false, false, 0, [SaddurRooted])
			{
				Script = new BossScript(null, [])
			},
			// The Bat Demon.
			[13952] = new(false, false, 0, [BatDemonKnockback, BatDemonStaminaDrain])
			{
				Script = new BossScript(null, [])
			},
			// The Red Hand High Priest. His Righteousness came at a different time in every fight, and is left out.
			[13065] = new(false, false, 0, [HighPriestRepenting])
			{
				Script = new BossScript(null, [])
			},
			// The Prime Apostle of Set.
			[21914] = new(false, true, 0, [PrimeApostleBloodDraw])
			{
				Script = new BossScript(null, [])
			},
			// Hong Gildong. He casts back to back, each bolt in its turn.
			[18983] = new(false, true, 0, [HongGildongPestilentialBlast, HongGildongVitalShock, HongGildongLightningStrike])
			{
				Script = new BossScript(null, [])
			},
			// The rain Gvael's arrows leave: Rain of Arrows (5029006) each 2 s within 3, from 2.2 s after it appears, a median 247 piercing.
			[21947] = Helper(new CreatureCastAttack(66765, 5029005, 0f, 0, 0) { Area = 3f, HitSpellId = 5029006, Damage = 247, School = DamageSchool.Piercing, IntervalSeconds = 2.0, FirstSeconds = 2.2 },
				RainIndestructible, RainFalling)
		}];
	}
}
