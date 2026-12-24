using System.Collections.Generic;
using System.Numerics;
using Faolan.Core.Enums;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     The boss fights of the single-boss raids: Kyllikki's Crypt (1022), Yakhmar's Cave (1052) and The Dragon's Lair (1084).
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
	internal static class CryptAndLairKits
	{
		/// <summary>Where Kyllikki's Spellguards appear, in the order both captured fights bring them in.</summary>
		private static readonly Vector3[] GuardSpots =
			[new(226.65f, 4.42f, 333.36f), new(227.43f, 4.35f, 335.44f), new(227.3f, 4.37f, 339.85f), new(226.7f, 4.41f, 341.87f)];

		/// <summary>Champion of the Honorguard's Sadism (1): at 39.2% health, once, in 2 of 2 captured fights.</summary>
		public static readonly CreatureCastAttack ChampionOfSadism1 = new(52738, 3813060, 0f, 0, 0, 0)
			{ OnSelf = true, Damage = 0, BelowHealthPercent = 39.2, MaxCasts = 1 };

		/// <summary>Champion of the Honorguard's Sadism (2): at 29.9% health, once, in 2 of 2 captured fights.</summary>
		public static readonly CreatureCastAttack ChampionOfSadism2 = new(52738, 3813061, 0f, 0, 0, 0)
			{ OnSelf = true, Damage = 0, BelowHealthPercent = 29.9, MaxCasts = 1 };

		/// <summary>Champion of the Honorguard's Sadism (3): at 19.9% health, once, in 2 of 2 captured fights.</summary>
		public static readonly CreatureCastAttack ChampionOfSadism3 = new(52738, 3813062, 0f, 0, 0, 0)
			{ OnSelf = true, Damage = 0, BelowHealthPercent = 19.9, MaxCasts = 1 };

		/// <summary>Champion of the Honorguard's Sadism (4): at 9.6% health, once, in 2 of 2 captured fights.</summary>
		public static readonly CreatureCastAttack ChampionOfSadism4 = new(52738, 3813063, 0f, 0, 0, 0)
			{ OnSelf = true, Damage = 0, BelowHealthPercent = 9.6, MaxCasts = 1 };

		/// <summary>Kyllikki's Frost Javelin, at the target: 2.5 s in, then every 2.3 s, in 2 of 2 captured fights. Hits for a median 798.</summary>
		public static readonly CreatureCastAttack KyllikkiFrostJavelin = new(52738, 3420330, 80f, 100, 0)
			{ Damage = 798, School = DamageSchool.Cold, IntervalSeconds = 2.3, FirstSeconds = 2.5 };

		/// <summary>Kyllikki's Spray of Snowballs: 20.0 s in, then every 20.0 s, in 2 of 2 captured fights. Hits for a median 852 within 15 (3162001).</summary>
		public static readonly CreatureCastAttack KyllikkiSprayOfSnowballs = new(52738, 3162000, 60f, 200, 0)
			{ OnSelf = true, Area = 15f, HitSpellId = 3162001, Damage = 852, School = DamageSchool.Cold, IntervalSeconds = 20.0, FirstSeconds = 20.0 };

		/// <summary>Kyllikki's Kyllikki, at the target: 62.2 s in, once, in 2 of 2 captured fights.</summary>
		public static readonly CreatureCastAttack Kyllikki = new(52738, 3667160, 80f, 100, 0)
			{ Damage = 0, FirstSeconds = 62.2, MaxCasts = 1 };

		/// <summary>Yakhmar's Blizzard, at the target: 0.5 s in, then every 41.1 s, in 2 of 2 captured fights.</summary>
		public static readonly CreatureCastAttack YakhmarBlizzard = new(66765, 3799693, 100f, 0, 0)
			{ Damage = 0, IntervalSeconds = 41.1, FirstSeconds = 0.5 };

		/// <summary>Yakhmar's Piercing Gaze: 26.3 s in, then every 25.7 s, in 2 of 2 captured fights.</summary>
		public static readonly CreatureCastAttack YakhmarPiercingGaze = new(66765, 202305, 30f, 100, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 25.7, FirstSeconds = 26.3 };

		/// <summary>Yakhmar's Yakhmar Shake: 96.1 s in, once, in 2 of 2 captured fights.</summary>
		public static readonly CreatureCastAttack YakhmarShake = new(66765, 202321, 20f, 100, 0)
			{ OnSelf = true, Damage = 0, FirstSeconds = 96.1, MaxCasts = 1 };

		/// <summary>Vistrix's Vistrix Profanity, at the target: 12.9 s in, then every 17.6 s, in 1 of 1 captured fight.</summary>
		public static readonly CreatureCastAttack VistrixProfanity = new(66765, 213126, 30f, 50, 0)
			{ Damage = 0, IntervalSeconds = 17.6, FirstSeconds = 12.9 };

		/// <summary>Vistrix's Talon Sweep, at the target: 26.2 s in, then every 27.7 s, in 1 of 1 captured fight. Hits for a median 347.</summary>
		public static readonly CreatureCastAttack VistrixTalonSweep = new(66765, 213688, 20f, 0, 0)
			{ Damage = 347, School = DamageSchool.Crushing, IntervalSeconds = 27.7, FirstSeconds = 26.2 };

		/// <summary>Every cast in this file, for <see cref="CreatureKits.AllCasts" />.</summary>
		public static readonly CreatureCastAttack[] Casts =
		[
			ChampionOfSadism1, ChampionOfSadism2, ChampionOfSadism3, ChampionOfSadism4, KyllikkiFrostJavelin, KyllikkiSprayOfSnowballs, Kyllikki, YakhmarBlizzard,
			YakhmarPiercingGaze, YakhmarShake, VistrixProfanity, VistrixTalonSweep
		];

		/// <summary>The kits by template, for <see cref="CreatureKits.For" />.</summary>
		public static readonly KeyValuePair<uint, CreatureKit>[] Kits = [.. new Dictionary<uint, CreatureKit>
		{
			// Champion of the Honorguard: melee and 4 casts.
			[14121] = new(false, false, 0, [ChampionOfSadism1, ChampionOfSadism2, ChampionOfSadism3, ChampionOfSadism4])
			{
				Script = new BossScript(null, [])
			},
			// Kyllikki: melee and 3 casts. Four White Hand Spellguards come in one after another from 62.2 s.
			[224] = new(false, false, 0, [KyllikkiFrostJavelin, KyllikkiSprayOfSnowballs, Kyllikki])
			{
				Script = new BossScript(null, [], new BossWave([14581], GuardSpots, true, 62.2, 1.2) { MaxWaves = 4 })
			},
			// Yakhmar: melee and 3 casts.
			[574] = new(false, false, 0, [YakhmarBlizzard, YakhmarPiercingGaze, YakhmarShake])
			{
				Script = new BossScript(null, [])
			},
			// Vistrix: melee and 2 casts.
			[9741] = new(false, false, 0, [VistrixProfanity, VistrixTalonSweep])
			{
				Script = new BossScript(null, [])
			}
		}];
	}
}
