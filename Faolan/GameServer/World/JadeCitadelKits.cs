using System.Collections.Generic;
using Faolan.Core.Enums;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     The boss fights of the Jade Citadel courtyard (6420).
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
	internal static class JadeCitadelKits
	{
		/// <summary>General Sheng's General Sheng Cooldown: as the fight opens, once, in 14 of 14 captured fights.</summary>
		public static readonly CreatureCastAttack ShengGeneralShengCooldown = new(52738, 4399796, 30f, 0, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1 };

		/// <summary>General Sheng's Command Aura: as the fight opens, once, in 14 of 14 captured fights.</summary>
		public static readonly CreatureCastAttack ShengCommandAura = new(52738, 4357634, 30f, 0, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1 };

		/// <summary>General Sheng's Aflame: as the fight opens, once, in 14 of 14 captured fights.</summary>
		public static readonly CreatureCastAttack ShengAflame = new(52738, 4414105, 40f, 0, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1 };

		/// <summary>General Sheng's Generic Raid Boss Immunity: as the fight opens, once, in 14 of 14 captured fights.</summary>
		public static readonly CreatureCastAttack ShengImmunity = new(52738, 4189187, 0f, 1, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1 };

		/// <summary>General Sheng's Speedup 30: 0.1 s in, once, in 14 of 14 captured fights.</summary>
		public static readonly CreatureCastAttack ShengSpeedup30 = new(52738, 4615651, 10f, 0, 0)
			{ OnSelf = true, Damage = 0, FirstSeconds = 0.1, MaxCasts = 1 };

		/// <summary>General Sheng's General Sheng Gain Archer: 5.0 s in, then every 1.3 s, in 13 of 14 captured fights.</summary>
		public static readonly CreatureCastAttack ShengGeneralShengGainArcher = new(52738, 4471459, 0f, 0, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 1.3, FirstSeconds = 5.0 };

		/// <summary>General Sheng's Cyclone: 22.7 s in, then every 39.1 s, in 14 of 14 captured fights.</summary>
		public static readonly CreatureCastAttack ShengCyclone = new(52738, 4359028, 30f, 400, 34)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 39.1, FirstSeconds = 22.7 };

		/// <summary>General Sheng's Sky Pierce: 30.7 s in, then every 60.8 s, in 14 of 14 captured fights. He speaks line 11 as it completes, on 44 of 46.</summary>
		public static readonly CreatureCastAttack ShengSkyPierce = new(52738, 4357847, 30f, 500, 55)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 60.8, FirstSeconds = 30.7, Line = 11 };

		/// <summary>General Sheng's Trailing Strikes, at the target: 45.9 s in, then every 48.6 s, in 14 of 14 captured fights.</summary>
		public static readonly CreatureCastAttack ShengTrailingStrikes = new(52738, 4359285, 30f, 200, 45)
			{ Damage = 0, IntervalSeconds = 48.6, FirstSeconds = 45.9 };

		/// <summary>Bannerman's Rally: 0.1 s in, then every 31.2 s, in 51 of 51 captured fights.</summary>
		public static readonly CreatureCastAttack BannermanRally = new(52738, 4377814, 30f, 50, 30)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 31.2, FirstSeconds = 0.1 };

		/// <summary>Yi Qin's Generic Raid Boss Immunity: as the fight opens, once, in 18 of 18 captured fights.</summary>
		public static readonly CreatureCastAttack YiQinImmunity = new(52738, 4189187, 0f, 1, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1 };

		/// <summary>Yi Qin's General Sheng Cooldown Archer: as the fight opens, once, in 18 of 18 captured fights.</summary>
		public static readonly CreatureCastAttack YiQinGeneralShengCooldownArcher = new(52738, 4472118, 30f, 0, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1 };

		/// <summary>Yi Qin's Speedup 30: as the fight opens, once, in 18 of 18 captured fights.</summary>
		public static readonly CreatureCastAttack YiQinSpeedup30 = new(52738, 4615651, 10f, 0, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1 };

		/// <summary>Yi Qin's Poison Arrow: 13.4 s in, then every 13.4 s, in 18 of 18 captured fights.</summary>
		public static readonly CreatureCastAttack YiQinPoisonArrow = new(52738, 4377637, 30f, 300, 10)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 13.4, FirstSeconds = 13.4 };

		/// <summary>Yi Qin's Volley, at the target: 16.5 s in, then every 21.7 s, in 18 of 18 captured fights. Hits for a median 4,338 within 35 (4377543).</summary>
		public static readonly CreatureCastAttack YiQinVolley = new(52738, 4377541, 40f, 300, 18)
			{ Area = 35f, HitSpellId = 4377543, Damage = 4338, School = DamageSchool.Piercing, IntervalSeconds = 21.7, FirstSeconds = 16.5 };

		/// <summary>Zhu Meng's Crest: 3.0 s in, then every 26.7 s, in 33 of 33 captured fights.</summary>
		public static readonly CreatureCastAttack ZhuMengCrest = new(52738, 4479809, 40f, 100, 16)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 26.7, FirstSeconds = 3.0 };

		/// <summary>Dai Gang's General Sheng Cooldown Pikeman: as the fight opens, once, in 16 of 21 captured fights.</summary>
		public static readonly CreatureCastAttack DaiGangGeneralShengCooldownPikeman = new(52738, 4472117, 30f, 0, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1 };

		/// <summary>Dai Gang's General Sheng Cooldown Monk: as the fight opens, once, in 16 of 21 captured fights.</summary>
		public static readonly CreatureCastAttack DaiGangGeneralShengCooldownMonk = new(52738, 4472115, 30f, 0, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1 };

		/// <summary>Dai Gang's General Sheng Cooldown Archer: 0.1 s in, once, in 16 of 21 captured fights.</summary>
		public static readonly CreatureCastAttack DaiGangGeneralShengCooldownArcher = new(52738, 4472118, 30f, 0, 0)
			{ OnSelf = true, Damage = 0, FirstSeconds = 0.1, MaxCasts = 1 };

		/// <summary>Dai Gang's Generic Raid Boss Immunity: 0.1 s in, once, in 16 of 21 captured fights.</summary>
		public static readonly CreatureCastAttack DaiGangImmunity = new(52738, 4189187, 0f, 1, 0)
			{ OnSelf = true, Damage = 0, FirstSeconds = 0.1, MaxCasts = 1 };

		/// <summary>Dai Gang's Speedup 30: 0.1 s in, once, in 16 of 21 captured fights.</summary>
		public static readonly CreatureCastAttack DaiGangSpeedup30 = new(52738, 4615651, 10f, 0, 0)
			{ OnSelf = true, Damage = 0, FirstSeconds = 0.1, MaxCasts = 1 };

		/// <summary>Sergeant's Generic Raid Boss Immunity: as the fight opens, once, in 108 of 108 captured fights.</summary>
		public static readonly CreatureCastAttack SergeantImmunity = new(52738, 4189187, 0f, 1, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1 };

		/// <summary>Sergeant's Speedup 30: as the fight opens, once, in 108 of 108 captured fights.</summary>
		public static readonly CreatureCastAttack SergeantSpeedup30 = new(52738, 4615651, 10f, 0, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1 };

		/// <summary>Archer's Generic Raid Boss Immunity: as the fight opens, once, in 69 of 69 captured fights.</summary>
		public static readonly CreatureCastAttack ArcherImmunity = new(52738, 4189187, 0f, 1, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1 };

		/// <summary>Archer's General Sheng Cooldown Archer: as the fight opens, once, in 69 of 69 captured fights.</summary>
		public static readonly CreatureCastAttack ArcherGeneralShengCooldownArcher = new(52738, 4472118, 30f, 0, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1 };

		/// <summary>Archer's Speedup 30: as the fight opens, once, in 69 of 69 captured fights.</summary>
		public static readonly CreatureCastAttack ArcherSpeedup30 = new(52738, 4615651, 10f, 0, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1 };

		/// <summary>Warfist's Generic Raid Boss Immunity: as the fight opens, once, in 162 of 163 captured fights.</summary>
		public static readonly CreatureCastAttack WarfistImmunity = new(52738, 4189187, 0f, 1, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1 };

		/// <summary>Warfist's Speedup 30: as the fight opens, once, in 162 of 163 captured fights.</summary>
		public static readonly CreatureCastAttack WarfistSpeedup30 = new(52738, 4615651, 10f, 0, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1 };

		/// <summary>Pikeman's Generic Raid Boss Immunity: as the fight opens, once, in 174 of 174 captured fights.</summary>
		public static readonly CreatureCastAttack PikemanImmunity = new(52738, 4189187, 0f, 1, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1 };

		/// <summary>Pikeman's Speedup 30: as the fight opens, once, in 174 of 174 captured fights.</summary>
		public static readonly CreatureCastAttack PikemanSpeedup30 = new(52738, 4615651, 10f, 0, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1 };

		/// <summary>Pikeman's Dazing Strike: 0.1 s in, then every 12.3 s, in 174 of 174 captured fights.</summary>
		public static readonly CreatureCastAttack PikemanDazingStrike = new(52738, 4373898, 30f, 150, 10)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 12.3, FirstSeconds = 0.1 };

		/// <summary>Every cast in this file, for <see cref="CreatureKits.AllCasts" />.</summary>
		public static readonly CreatureCastAttack[] Casts =
		[
			ShengGeneralShengCooldown, ShengCommandAura, ShengAflame, ShengImmunity, ShengSpeedup30, ShengGeneralShengGainArcher, ShengCyclone, ShengSkyPierce,
			ShengTrailingStrikes, BannermanRally, YiQinImmunity, YiQinGeneralShengCooldownArcher, YiQinSpeedup30, YiQinPoisonArrow, YiQinVolley, ZhuMengCrest,
			DaiGangGeneralShengCooldownPikeman, DaiGangGeneralShengCooldownMonk, DaiGangGeneralShengCooldownArcher, DaiGangImmunity, DaiGangSpeedup30,
			SergeantImmunity, SergeantSpeedup30, ArcherImmunity, ArcherGeneralShengCooldownArcher, ArcherSpeedup30, WarfistImmunity, WarfistSpeedup30,
			PikemanImmunity, PikemanSpeedup30, PikemanDazingStrike
		];

		/// <summary>The kits by template, for <see cref="CreatureKits.For" />.</summary>
		public static readonly KeyValuePair<uint, CreatureKit>[] Kits = [.. new Dictionary<uint, CreatureKit>
		{
			// General Sheng: melee and 9 casts.
			[18423] = new(false, false, 0, [ShengGeneralShengCooldown, ShengCommandAura, ShengAflame, ShengImmunity, ShengSpeedup30, ShengGeneralShengGainArcher, ShengCyclone, ShengSkyPierce, ShengTrailingStrikes])
			{
				Script = new BossScript(9, []) { Voice = BossVoice.StockphraseBare }
			},
			// Bannerman: melee and 1 cast.
			[18431] = new(false, false, 0, [BannermanRally])
			{
				Script = new BossScript(null, [])
			},
			// Yi Qin: melee and 5 casts.
			[18429] = new(false, false, 0, [YiQinImmunity, YiQinGeneralShengCooldownArcher, YiQinSpeedup30, YiQinPoisonArrow, YiQinVolley])
			{
				Script = new BossScript(null, [])
			},
			// Zhu Meng: melee and 1 cast.
			[18427] = new(false, false, 0, [ZhuMengCrest])
			{
				Script = new BossScript(null, [])
			},
			// Dai Gang: melee and 5 casts.
			[18425] = new(false, false, 0, [DaiGangGeneralShengCooldownPikeman, DaiGangGeneralShengCooldownMonk, DaiGangGeneralShengCooldownArcher, DaiGangImmunity, DaiGangSpeedup30])
			{
				Script = new BossScript(null, [])
			},
			// Sergeant: melee and 2 casts.
			[18434] = new(false, false, 0, [SergeantImmunity, SergeantSpeedup30])
			{
				Script = new BossScript(null, [])
			},
			// Archer: melee and 3 casts.
			[18430] = new(false, false, 0, [ArcherImmunity, ArcherGeneralShengCooldownArcher, ArcherSpeedup30])
			{
				Script = new BossScript(null, [])
			},
			// Warfist: melee and 2 casts.
			[18428] = new(false, false, 0, [WarfistImmunity, WarfistSpeedup30])
			{
				Script = new BossScript(null, [])
			},
			// Pikeman: melee and 3 casts.
			[18426] = new(false, false, 0, [PikemanImmunity, PikemanSpeedup30, PikemanDazingStrike])
			{
				Script = new BossScript(null, [])
			}
		}];
	}
}
