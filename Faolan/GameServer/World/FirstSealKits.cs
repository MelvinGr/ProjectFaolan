using System.Collections.Generic;
using Faolan.Core.Enums;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     The boss fights of the Palace of Cetriss: the stone guardians of 3082 and The First Seal (33082).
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
	internal static class FirstSealKits
	{
		/// <summary>Brittle Back's Sand Storm: 18.1 s in, then every 27.4 s, in 1 of 1 captured fight.</summary>
		public static readonly CreatureCastAttack BrittleBackSandStorm = new(230513, 5052204, 200f, 100, 25)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 27.4, FirstSeconds = 18.1 };

		/// <summary>Stone Coat's Stone Spear: 30.1 s in, then every 27.2 s, in 1 of 1 captured fight.</summary>
		public static readonly CreatureCastAttack StoneCoatStoneSpear = new(230513, 5052199, 200f, 100, 25)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 27.2, FirstSeconds = 30.1 };

		/// <summary>Emerald Leviathan's The Light Fantastic: 25.0 s in, then every 44.1 s, in 1 of 1 captured fight.</summary>
		public static readonly CreatureCastAttack EmeraldLeviathanTheLightFantastic = new(230513, 5051985, 0f, 200, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 44.1, FirstSeconds = 25.0, Summon = new CastSummon(22253, CastSummonPlace.Caster, 33.8) };

		/// <summary>Emerald Leviathan's The Color of Magic: 17.0 s in, then every 43.8 s, in 1 of 1 captured fight.</summary>
		public static readonly CreatureCastAttack EmeraldLeviathanTheColorOfMagic = new(230513, 5052013, 0f, 800, 35)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 43.8, FirstSeconds = 17.0 };

		/// <summary>Emerald Leviathan's Bioengineering: 31.6 s in, then every 22.4 s, in 1 of 1 captured fight.</summary>
		public static readonly CreatureCastAttack EmeraldLeviathanBioengineering = new(230513, 5052072, 0f, 100, 20)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 22.4, FirstSeconds = 31.6 };

		/// <summary>Emerald Leviathan's Alchemy: 70.2 s in, then every 44.8 s, in 1 of 1 captured fight.</summary>
		public static readonly CreatureCastAttack EmeraldLeviathanAlchemy = new(230513, 5052078, 4f, 300, 35)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 44.8, FirstSeconds = 70.2, Summon = new CastSummon(22258, CastSummonPlace.Caster, 136.5) };

		/// <summary>Acid-Hide Yothian's XX Yothians: as the fight opens, then every 60.8 s, in 1 of 1 captured fight.</summary>
		public static readonly CreatureCastAttack AcidHideYothianXXYothians = new(230513, 5051667, 0f, 0, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 60.8 };

		/// <summary>Acid-Hide Yothian's Shed Skin: 10.8 s in, then every 21.5 s, in 1 of 1 captured fight.</summary>
		public static readonly CreatureCastAttack AcidHideYothianShedSkin = new(230513, 5051665, 6f, 300, 17.5)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 21.5, FirstSeconds = 10.8 };

		/// <summary>Acid-Hide Yothian's Acid Breath: 32.3 s in, then every 13.3 s, in 1 of 1 captured fight.</summary>
		public static readonly CreatureCastAttack AcidHideYothianAcidBreath = new(230513, 5051661, 6f, 200, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 13.3, FirstSeconds = 32.3 };

		/// <summary>Char-Hide Yothian's Shed Skin: 11.6 s in, then every 22.0 s, in 4 of 4 captured fights.</summary>
		public static readonly CreatureCastAttack CharHideYothianShedSkin = new(230513, 5051666, 6f, 300, 17.5)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 22.0, FirstSeconds = 11.6 };

		/// <summary>The Whisperer's XX Yothians: 2.4 s in, then every 63.4 s, in 1 of 1 captured fight.</summary>
		public static readonly CreatureCastAttack WhispererXXYothians = new(230513, 5051667, 0f, 0, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 63.4, FirstSeconds = 2.4 };

		/// <summary>The Whisperer's Charge Orbs: 12.4 s in, then every 59.0 s, in 1 of 1 captured fight. Hits for a median 3,296 within 6 (5051679).</summary>
		public static readonly CreatureCastAttack WhispererChargeOrbs = new(230513, 5051678, 0f, 284, 0)
			{ OnSelf = true, Area = 6f, HitSpellId = 5051679, Damage = 3296, School = DamageSchool.Generic, IntervalSeconds = 59.0, FirstSeconds = 12.4 };

		/// <summary>The Whisperer's Acid Laced Orb: 15.5 s in, then every 63.3 s, in 1 of 1 captured fight.</summary>
		public static readonly CreatureCastAttack WhispererAcidLacedOrb = new(230513, 5051599, 10f, 150, 10)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 63.3, FirstSeconds = 15.5 };

		/// <summary>The Whisperer's Veil of Whispers: 25.5 s in, then every 62.0 s, in 1 of 1 captured fight.</summary>
		public static readonly CreatureCastAttack WhispererVeilOfWhispers = new(230513, 5051681, 0f, 50, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 62.0, FirstSeconds = 25.5 };

		/// <summary>The Whisperer's Chaos Laced Orb: 33.5 s in, then every 7.6 s, in 1 of 1 captured fight.</summary>
		public static readonly CreatureCastAttack WhispererChaosLacedOrb = new(230513, 5051601, 10f, 150, 5)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 7.6, FirstSeconds = 33.5 };

		/// <summary>Serpent Man Mind Flayer's Serpent's Fury, at the target: as the fight opens, then every 2.6 s, in 2 of 2 captured fights. Hits for a median 1,103.</summary>
		public static readonly CreatureCastAttack SerpentManMindFlayerSerpentsFury = new(230513, 4971637, 37.5f, 250, 0)
			{ Damage = 1103, School = DamageSchool.Poison, IntervalSeconds = 2.6 };

		/// <summary>Serpent Man Mind Flayer's Mind Flay, at the target: 6.6 s in, once, in 2 of 2 captured fights. Hits for a median 554 within 4 (4989035).</summary>
		public static readonly CreatureCastAttack SerpentManMindFlayerMindFlay = new(230513, 4989034, 22f, 300, 25)
			{ Area = 4f, HitSpellId = 4989035, Damage = 554, School = DamageSchool.Electrical, FirstSeconds = 6.6, MaxCasts = 1 };

		/// <summary>Every cast in this file, for <see cref="CreatureKits.AllCasts" />.</summary>
		public static readonly CreatureCastAttack[] Casts =
		[
			BrittleBackSandStorm, StoneCoatStoneSpear, EmeraldLeviathanTheLightFantastic, EmeraldLeviathanTheColorOfMagic, EmeraldLeviathanBioengineering,
			EmeraldLeviathanAlchemy, AcidHideYothianXXYothians, AcidHideYothianShedSkin, AcidHideYothianAcidBreath, CharHideYothianShedSkin, WhispererXXYothians,
			WhispererChargeOrbs, WhispererAcidLacedOrb, WhispererVeilOfWhispers, WhispererChaosLacedOrb, SerpentManMindFlayerSerpentsFury,
			SerpentManMindFlayerMindFlay
		];

		/// <summary>The kits by template, for <see cref="CreatureKits.For" />.</summary>
		public static readonly KeyValuePair<uint, CreatureKit>[] Kits = [.. new Dictionary<uint, CreatureKit>
		{
			// Brittle Back: melee and 1 cast.
			[22215] = new(false, false, 0, [BrittleBackSandStorm])
			{
				Script = new BossScript(null, [])
			},
			// Stone Coat: melee and 1 cast.
			[22214] = new(false, false, 0, [StoneCoatStoneSpear])
			{
				Script = new BossScript(null, [])
			},
			// Emerald Leviathan: melee and 4 casts.
			[22693] = new(false, false, 0, [EmeraldLeviathanTheLightFantastic, EmeraldLeviathanTheColorOfMagic, EmeraldLeviathanBioengineering, EmeraldLeviathanAlchemy])
			{
				Script = new BossScript(null, [])
			},
			// Acid-Hide Yothian: melee and 3 casts.
			[22687] = new(false, false, 0, [AcidHideYothianXXYothians, AcidHideYothianShedSkin, AcidHideYothianAcidBreath])
			{
				Script = new BossScript(null, [])
			},
			// Char-Hide Yothian: melee and 1 cast.
			[22686] = new(false, false, 0, [CharHideYothianShedSkin])
			{
				Script = new BossScript(null, [])
			},
			// The Whisperer: no melee, 5 casts.
			[22685] = new(false, true, 0, [WhispererXXYothians, WhispererChargeOrbs, WhispererAcidLacedOrb, WhispererVeilOfWhispers, WhispererChaosLacedOrb])
			{
				Script = new BossScript(null, [])
			},
			// Serpent Man Mind Flayer: no melee, 2 casts.
			[22689] = new(false, true, 0, [SerpentManMindFlayerSerpentsFury, SerpentManMindFlayerMindFlay])
			{
				Script = new BossScript(null, [])
			}
		}];
	}
}
