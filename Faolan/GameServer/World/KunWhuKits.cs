using System.Collections.Generic;
using System.Numerics;
using Faolan.Core.Enums;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     Kun Whu (16305) in his Abyss (map 6312), his guards, and the fiends of the room: the six captured pulls, the
	///     last of them the kill.
	/// </summary>
	/// <remarks>
	///     <para>
	///         At 70, 50 and 25 percent of his health he raises a Shield of the Underworld, in one of four colours, none
	///         twice in a fight. It takes every hit; he neither swings nor casts behind it but to Call Forth The Underworld, which
	///         brings one fiend at the first shield and a pair from the second on. Only a player back from under the room
	///         ends it (<see cref="KunWhuSacrifice" />). Two Tortured Souls join him before the second shield, one of
	///         which gives him back a twentieth of his health every 25.1 s until it is killed.
	///     </para>
	///     <para>
	///         A cast's clock is the median of the captured pulls. Enslaving Torment leaves its debuff but charms nobody: how
	///         retail drives a charmed player is not decoded. [V2: a level 80 necromancer capture, map 6312.]
	///     </para>
	/// </remarks>
	internal static class KunWhuKits
	{
		public const uint KunWhuTemplate = 16305;

		private static readonly uint[] PortalFiends = [16405, 16406, 16407];

		private static readonly Vector3[] PortalSpots = [new(281f, 58.4f, 277f), new(282f, 58.4f, 276f)];

		/// <summary>
		///     Unholy Empowerment at his target: 5 s in, then every 12.4 s. It leaves Underworld Ruin, which takes 2 percent
		///     of the player's health every 5 s for 30 s, and 2 more for each that lands on one still running, up to 10.
		/// </summary>
		public static readonly CreatureCastAttack UnholyEmpowerment = new(52738, 4046200, 15f, 300, 5)
		{
			Damage = 0, IntervalSeconds = 12.4, FirstSeconds = 5,
			Debuff = new CastDebuff([4046208, 4046209, 4046210, 4046211, 4046215], 3000) { TickSeconds = 5, TickPercents = [2, 4, 6, 8, 10], School = DamageSchool.Unholy }
		};

		/// <summary>Enslaving Torment at a random player: 6 s in, then every 50 s.</summary>
		public static readonly CreatureCastAttack EnslavingTorment = new(52738, 4049150, 20f, 200, 45)
			{ Damage = 0, IntervalSeconds = 50, FirstSeconds = 6.2, AtRandomPlayer = true, Debuff = new CastDebuff([4049150], 1500) };

		/// <summary>The pit's hurt: 925 each 2 s on whoever stands within 3 of it.</summary>
		private static readonly CreatureKit Pit = new(true, true, 0, [])
		{
			Aura = new CreatureCastAttack(177217, 4053476, 0f, 0, 0) { Area = 3f, HitSpellId = 4053477, Damage = 925, School = DamageSchool.Unholy, IntervalSeconds = 2.0, FirstSeconds = 2.0 }
		};

		/// <summary>Pit of the Underworld: 12 s in, then every 39.6 s. It opens where a player stands, for 25 s.</summary>
		public static readonly CreatureCastAttack PitOfTheUnderworld = new(52738, 4053474, 0f, 200, 30)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 39.6, FirstSeconds = 12, Summon = new CastSummon(16304, CastSummonPlace.Players, 25.0) };

		/// <summary>Death of Qian on everyone within 8 of him: 8.3 s in, then every 41 s.</summary>
		public static readonly CreatureCastAttack DeathOfQian = new(52738, 4047203, 0f, 500, 30)
			{ OnSelf = true, Area = 8f, HitSpellId = 4047202, Damage = 3162, School = DamageSchool.Unholy, IntervalSeconds = 41, FirstSeconds = 8.3 };

		/// <summary>Shield of the Underworld, at 70, 50 and 25 percent: one of the four colours each time.</summary>
		public static readonly CreatureCastAttack ShieldOfTheUnderworld = new(52738, 4049004, 0f, 150, 5000)
		{
			OnSelf = true, Damage = 0, HealthSteps = [70, 49.2, 24.8], MaxCasts = 3, IntervalSeconds = 1.5, BuffCentiseconds = 600000, Shields = true,
			Variants = [4049004, 4049005, 4049006, 4048991]
		};

		/// <summary>Call Forth The Underworld behind his first shield: 1.5 s after it rises, then every 44 s, a fiend each.</summary>
		public static readonly CreatureCastAttack CallForthOne = new(52738, 4048198, 0f, 400, 40)
		{
			OnSelf = true, Damage = 0, WhileShielded = true, IntervalSeconds = 44, After = [new CastAfter(4049004, 3.0)],
			Summon = new CastSummon(16405, CastSummonPlace.Spots, 600) { Spots = [PortalSpots[0]], OneOf = PortalFiends }
		};

		/// <summary>The same behind the later shields, two fiends of one type each.</summary>
		public static readonly CreatureCastAttack CallForthTwo = CallForthOne with
			{ Summon = new CastSummon(16405, CastSummonPlace.Spots, 600) { Spots = PortalSpots, Count = 2, OneOf = PortalFiends } };

		/// <summary>The Tortured Souls' Commune Life on themselves: as they arrive, then every 11.6 s.</summary>
		public static readonly CreatureCastAttack CommuneLife = new(177217, 4254480, 500f, 0, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 11.6 };

		/// <summary>One soul's Commune Life with Kun Whu, every 25.1 s: a twentieth of his health back to him.</summary>
		public static readonly CreatureCastAttack CommuneWithKunWhu = new(177217, 4049128, 500f, 100, 0)
			{ AtBoss = true, Damage = 0, IntervalSeconds = 25.1, HealsBossPercent = 5, HitSpellId = 4549000 };

		/// <summary>The other's Spirit Shield, every 43.6 s.</summary>
		public static readonly CreatureCastAttack SpiritShield = new(177217, 4254352, 5000f, 350, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 43.6 };

		/// <summary>The auras the four fiends put on as they appear.</summary>
		public static readonly CreatureCastAttack PoisonDemon = Appearing(4054490), FireDemon = Appearing(4054481), FrostDemon = Appearing(4054488), UnholyDemon = Appearing(4054491);

		/// <summary>The Choleric Fiend's Venomous Touch: 11.5 s in, then every 14 s.</summary>
		public static readonly CreatureCastAttack VenomousTouch = new(66765, 4048565, 6f, 200, 12)
			{ Debuff = new CastDebuff([4048600], 400), Damage = 359, School = DamageSchool.Poison, IntervalSeconds = 14, FirstSeconds = 11.5 };

		/// <summary>The Sanguine Fiend's Lesser Demon Breath: 13.7 s in, then every 10.2 s.</summary>
		public static readonly CreatureCastAttack LesserDemonBreath = new(66765, 4049240, 0f, 220, 8)
			{ OnSelf = true, Area = 6f, HitSpellId = 4049242, Debuff = new CastDebuff([4049242], 250), Damage = 752, School = DamageSchool.Fire, IntervalSeconds = 10.2, FirstSeconds = 13.7 };

		/// <summary>The Phlegmatic Fiend's Chill Blast: 12.6 s in, then as its recast allows.</summary>
		public static readonly CreatureCastAttack ChillBlast = new(66765, 4048569, 0f, 150, 20)
			{ OnSelf = true, Area = 5f, HitSpellId = 4049259, Debuff = new CastDebuff([4048571], 700) { With = [4049259] }, Damage = 1367, School = DamageSchool.Cold, IntervalSeconds = 21.5, FirstSeconds = 12.6 };

		/// <summary>The Melancholic Fiend's Demon Breath: 8.1 s in, then as its recast allows. Its Unholy half is not carried.</summary>
		public static readonly CreatureCastAttack DemonBreath = new(66765, 4049308, 0f, 300, 20)
			{ OnSelf = true, Area = 8f, HitSpellId = 4049307, Damage = 2222, School = DamageSchool.Fire, IntervalSeconds = 23, FirstSeconds = 8.1 };

		/// <summary>His guards' Banish round their target: a second in, then as its recast allows.</summary>
		public static readonly CreatureCastAttack Banish = new(52738, 4266320, 14f, 200, 12)
			{ Area = 3f, HitSpellId = 4266321, Damage = 787, School = DamageSchool.Fire, IntervalSeconds = 14, FirstSeconds = 0.7 };

		/// <summary>Their Flame Jet: 6.2 s in, then every 11 s.</summary>
		public static readonly CreatureCastAttack FlameJet = new(52738, 4266322, 3.5f, 300, 8)
			{ Area = 5f, HitSpellId = 4266323, Damage = 2471, School = DamageSchool.Fire, IntervalSeconds = 11, FirstSeconds = 6.2 };

		public static readonly CreatureCastAttack[] Casts =
		[
			UnholyEmpowerment, EnslavingTorment, PitOfTheUnderworld, DeathOfQian, ShieldOfTheUnderworld, CallForthOne, CallForthTwo, CommuneLife, CommuneWithKunWhu, SpiritShield,
			PoisonDemon, FireDemon, FrostDemon, UnholyDemon, VenomousTouch, LesserDemonBreath, ChillBlast, DemonBreath, Banish, FlameJet
		];

		public static readonly KeyValuePair<uint, CreatureKit>[] Kits =
		[.. new Dictionary<uint, CreatureKit>
		{
			[KunWhuTemplate] = new(false, false, 0, [ShieldOfTheUnderworld, UnholyEmpowerment, EnslavingTorment, PitOfTheUnderworld, DeathOfQian, CallForthOne])
			{
				Phases = [new CreatureKitPhase(0, [ShieldOfTheUnderworld, UnholyEmpowerment, EnslavingTorment, PitOfTheUnderworld, DeathOfQian, CallForthTwo]) { BelowHealthPercent = 55 }],
				Script = new BossScript(null, [], DeathSpawns: [new BossDeathSpawn(19256, new Vector3(261.4f, 62.6f, 257.2f), Quaternion.Identity, 11)])
				{
					HealthSpawns =
					[
						new BossHealthSpawn(16417, new Vector3(247.8f, 68f, 270.5f), Quaternion.Identity, 53.5) { Fights = true },
						new BossHealthSpawn(16306, new Vector3(274.8f, 68f, 243.6f), Quaternion.Identity, 53.5) { Fights = true }
					]
				}
			},
			// The two Tortured Souls, who stand where they appear and never strike.
			[16306] = new(true, true, 0, [CommuneLife, CommuneWithKunWhu]) { HoldRange = 100f },
			[16417] = new(true, true, 0, [CommuneLife, SpiritShield]) { HoldRange = 100f },
			[16304] = Pit,
			[16416] = new(true, true, 0, []), // the Invisible Shapeshifter that holds the blade
			[19256] = new(true, true, 0, []), // the Trial Treasures, a chest the party breaks open
			[16302] = new(false, false, 0, [UnholyDemon, DemonBreath]), // Melancholic Fiend
			[16405] = new(false, false, 0, [PoisonDemon, VenomousTouch]), // Choleric Fiend
			[16406] = new(false, false, 0, [FireDemon, LesserDemonBreath]), // Sanguine Fiend
			[16407] = new(false, false, 0, [FrostDemon, ChillBlast]), // Phlegmatic Fiend
			[16303] = new(false, false, 0, [Banish, FlameJet]) // Guard
		}];

		private static CreatureCastAttack Appearing(uint spell)
		{
			return new CreatureCastAttack(66779, spell, 1000f, 0, 0) { OnSelf = true, Damage = 0, MaxCasts = 1 };
		}
	}
}
