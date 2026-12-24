using System.Collections.Generic;
using Faolan.Core.Enums;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     The boss fights of the Iron Tower (2029), the Blessed Caves (3026) and Khemi (3011).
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
	internal static class IronTowerAndOutdoorKits
	{
		/// <summary>Vulferam's Anti-static Bubble: 7.3 s in, then every 10.5 s, in 1 of 1 captured fight.</summary>
		public static readonly CreatureCastAttack VulferamAntiStaticBubble = new(52738, 4256365, 5f, 250, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 10.5, FirstSeconds = 7.3 };

		/// <summary>Roswalda's Area Attack: 1.4 s in, then every 2.5 s, in 1 of 1 captured fight.</summary>
		public static readonly CreatureCastAttack RoswaldaAreaAttack = new(52738, 3800439, 0f, 0, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 2.5, FirstSeconds = 1.4 };

		/// <summary>Disciple of Desumo's Holy Repulse: 6.1 s in, once, in 4 of 5 captured fights.</summary>
		public static readonly CreatureCastAttack DiscipleHolyRepulse = new(52738, 4250867, 0f, 150, 0)
			{ OnSelf = true, Damage = 0, FirstSeconds = 6.1, MaxCasts = 1 };

		/// <summary>Disciple of Desumo's Holy Vulnerability, at the target: 3.4 s in, once, in 4 of 5 captured fights.</summary>
		public static readonly CreatureCastAttack DiscipleHolyVulnerability = new(52738, 3475097, 10f, 0, 0)
			{ Damage = 0, FirstSeconds = 3.4, MaxCasts = 1 };

		/// <summary>Blood Defiler Guardian's Hatred Unleashed: 18.1 s in, then every 51.6 s, in 2 of 2 captured fights.</summary>
		public static readonly CreatureCastAttack BloodDefilerGuardianHatredUnleashed = new(66765, 4789675, 200f, 400, 10)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 51.6, FirstSeconds = 18.1 };

		/// <summary>Blood Defiler Guardian's Myth of the Defiler: 23.4 s in, then every 52.3 s, in 2 of 2 captured fights.</summary>
		public static readonly CreatureCastAttack BloodDefilerGuardianMythOfTheDefiler = new(66765, 4789696, 10f, 100, 0, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 52.3, FirstSeconds = 23.4 };

		/// <summary>Black Ring Arch Mage's Sting of Set, at the target: as the fight opens, then every 3.0 s, in 1 of 1 captured fight. Hits for a median 100.</summary>
		public static readonly CreatureCastAttack BlackRingArchMageStingOfSet = new(52738, 4789665, 100f, 200, 0)
			{ Damage = 100, School = DamageSchool.Poison, IntervalSeconds = 3.0 };

		/// <summary>High Priest Thut-Shotan's Thut-Shotan: as the fight opens, once, in 8 of 8 captured fights.</summary>
		public static readonly CreatureCastAttack ThutShotan = new(52738, 5027456, 0f, 0, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1 };

		/// <summary>High Priest Thut-Shotan's Aid: 3.7 s in, then every 21.0 s, in 8 of 8 captured fights.</summary>
		public static readonly CreatureCastAttack ThutShotanAid = new(52738, 5027453, 0f, 0, 18)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 21.0, FirstSeconds = 3.7 };

		/// <summary>High Priest Thut-Shotan's Lightning Storm, at the target: 13.7 s in, then every 35.3 s, in 8 of 8 captured fights.</summary>
		public static readonly CreatureCastAttack ThutShotanLightningStorm = new(52738, 4991791, 100f, 300, 30)
			{ Damage = 0, IntervalSeconds = 35.3, FirstSeconds = 13.7 };

		/// <summary>Every cast in this file, for <see cref="CreatureKits.AllCasts" />.</summary>
		public static readonly CreatureCastAttack[] Casts =
		[
			VulferamAntiStaticBubble, RoswaldaAreaAttack, DiscipleHolyRepulse, DiscipleHolyVulnerability, BloodDefilerGuardianHatredUnleashed,
			BloodDefilerGuardianMythOfTheDefiler, BlackRingArchMageStingOfSet, ThutShotan, ThutShotanAid, ThutShotanLightningStorm
		];

		/// <summary>The kits by template, for <see cref="CreatureKits.For" />.</summary>
		public static readonly KeyValuePair<uint, CreatureKit>[] Kits = [.. new Dictionary<uint, CreatureKit>
		{
			// Vulferam: melee and 1 cast.
			[17486] = new(false, false, 0, [VulferamAntiStaticBubble])
			{
				Script = new BossScript(null, [])
			},
			// Roswalda: melee and 1 cast.
			[15799] = new(false, false, 0, [RoswaldaAreaAttack])
			{
				Script = new BossScript(null, [])
			},
			// Disciple of Desumo: no melee, 2 casts.
			[15791] = new(false, true, 0, [DiscipleHolyRepulse, DiscipleHolyVulnerability])
			{
				Script = new BossScript(null, [])
			},
			// Blood Defiler Guardian: melee and 2 casts.
			[20439] = new(false, false, 0, [BloodDefilerGuardianHatredUnleashed, BloodDefilerGuardianMythOfTheDefiler])
			{
				Script = new BossScript(null, [])
			},
			// Black Ring Arch Mage: no melee, 1 cast.
			[20430] = new(false, true, 0, [BlackRingArchMageStingOfSet])
			{
				Script = new BossScript(null, [])
			},
			// High Priest Thut-Shotan: melee and 3 casts.
			[21902] = new(false, false, 0, [ThutShotan, ThutShotanAid, ThutShotanLightningStorm])
			{
				Script = new BossScript(null, [])
			}
		}];
	}
}
