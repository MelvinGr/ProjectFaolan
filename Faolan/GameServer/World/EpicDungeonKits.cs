using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Faolan.Core.Enums;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     The boss fights of the epic Caravan Raider's Hideout (3043), the epic Scorpion Cave (3055) and the Halls of
	///     Eternal Frost (1081).
	/// </summary>
	/// <remarks>
	///     Every cast here was captured beginning and landing, and keeps the action, lead, cast time and target of its
	///     record. Its clock is the median over the captured fights, the health it waits for, or the cast it follows; one
	///     that kept to none of these is left out. A boss that swung at most twice in its captured fights is a pure caster. A cast
	///     states damage only where its hits were captured. [V2: the captured fights of the creatures named here.]
	/// </remarks>
	internal static class EpicDungeonKits
	{
		/// <summary>The rooms' soul spots Medjian's Soul Binders bring a Forgotten Soul to, in the order one fight filled them.</summary>
		private static readonly Vector3[] SoulSpots =
		[
			new(341.5f, 32.6f, 334.1f), new(326.5f, 32.8f, 344.4f), new(344.4f, 32.6f, 341.3f), new(344.4f, 32.6f, 341.3f), new(341.5f, 32.6f, 334.1f)
		];

		/// <summary>The same for the second Soul Binder of each pair.</summary>
		private static readonly Vector3[] LaterSoulSpots =
		[
			new(344.4f, 32.6f, 341.3f), new(330f, 32.8f, 330.5f), new(330f, 32.8f, 330.5f), new(344.4f, 32.6f, 341.3f), new(326.5f, 32.8f, 344.4f)
		];

		/// <summary>Where the Zealot's Cave Crawlers come up.</summary>
		private static readonly Vector3[] ZealotsBrood =
		[
			new(382.7f, 26.6f, 271.7f), new(380.4f, 26.7f, 270.2f), new(382f, 26.7f, 276.7f), new(386.6f, 26.6f, 275.2f), new(390f, 26.7f, 273.8f)
		];

		/// <summary>Where the Abomination's come up.</summary>
		private static readonly Vector3[] AbominationsBrood =
		[
			new(382.7f, 26.6f, 271.7f), new(380.4f, 26.7f, 270.2f), new(382f, 26.7f, 276.7f), new(385.9f, 26.6f, 274.4f), new(391.3f, 26.9f, 273.1f)
		];

		/// <summary>Where the Undead Guardians of the Soul's first Raiseth the Dead of a round rise.</summary>
		private static readonly Vector3[] FirstRise =
		[
			new(343.6f, 50f, 252.2f), new(339.2f, 50f, 257.2f), new(345.1f, 50f, 252.7f), new(346.1f, 50f, 253.6f), new(342.3f, 50f, 260.1f),
			new(339.1f, 50f, 256.4f)
		];

		/// <summary>Where the second's rise.</summary>
		private static readonly Vector3[] SecondRise =
		[
			new(339.3f, 50f, 257.3f), new(347.1f, 50f, 256.8f), new(342.4f, 50f, 252.2f), new(340.6f, 50f, 253.1f), new(339.4f, 50f, 254.7f),
			new(344.1f, 50f, 260.1f)
		];

		/// <summary>Where the second Spirit's rise.</summary>
		private static readonly Vector3[] SpiritsRise =
		[
			new(342f, 50.3f, 297.6f), new(341.6f, 50.3f, 299f), new(341.1f, 50.4f, 297.3f), new(340.7f, 50.5f, 298.3f), new(342.3f, 50.2f, 301.8f),
			new(341.9f, 50.3f, 296.1f), new(343.3f, 50.2f, 296.8f), new(344.9f, 50.3f, 298.7f), new(341.6f, 50.3f, 299.2f), new(341.9f, 50.3f, 297.8f),
			new(342.4f, 50.2f, 296.3f), new(344.5f, 50.3f, 299.7f)
		];

		/// <summary>
		///     How long the 23 captured Shatterfield channels ran before they broke: one, two or three of the spell's 3 s
		///     channel intervals, or 12.5 s. [V0: what breaks one]
		/// </summary>
		private static readonly double[] ShatterfieldBreaks = [3.0, 3.0, 3.0, 3.0, 3.0, 3.0, 3.0, 6.0, 6.0, 6.0, 6.0, 6.0, 6.0, 6.0, 6.0, 6.0, 6.0, 9.0, 9.0, 9.0, 12.5, 12.5, 12.5];

		/// <summary>Where the Demigod's Hell Walker Bloodletters (21539) come in, in order.</summary>
		private static readonly (Vector3 Position, Quaternion Rotation)[] BloodletterSpots =
		[
			(new(230.81f, 28.94f, 302.86f), new(0f, 0.9939f, 0f, 0.1106f)), (new(300.9f, 28.46f, 231.59f), new(0f, 0.7218f, 0f, -0.6921f)),
			(new(228.73f, 29.07f, 301f), new(0f, 0.9939f, 0f, 0.1106f)), (new(299.8f, 28.68f, 233.82f), new(0f, 0.7755f, 0f, -0.6314f)),
			(new(233.58f, 29.21f, 301.38f), new(0f, 0.9939f, 0f, 0.1106f)), (new(299.3f, 28.63f, 229.22f), new(0f, 0.6455f, 0f, -0.7638f))
		];

		/// <summary>Three waves of six from the Demigod's half health, 1.5 s between two arrivals and 24.2 s between two waves.</summary>
		private static readonly BossHealthSpawn[] Bloodletters =
			[.. Enumerable.Range(0, 18).Select(i => new BossHealthSpawn(21539, BloodletterSpots[i % 6].Position, BloodletterSpots[i % 6].Rotation, 50.0, 3.9 + i / 6 * 24.2 + i % 6 * 1.5))];

		/// <summary>What joins Jathred's fight from his Essence on, four times 25.2 s apart: a Stinger, a Bloodthirster and a Scourge.</summary>
		private static readonly BossHealthSpawn[] HellWalkers =
		[
			.. new[] { 4.0, 29.2, 54.4, 79.6 }.SelectMany(at => new BossHealthSpawn[]
			{
				new(10217, new Vector3(149.77f, 36.56f, 121.55f), new Quaternion(0f, 0.7343f, 0f, -0.6788f), 33.9, at),
				new(10246, new Vector3(130.36f, 28.73f, 145.58f), new Quaternion(0f, 0.9966f, 0f, 0.0819f), 33.9, at),
				new(21291, new Vector3(128.54f, 28.63f, 145.09f), new Quaternion(0f, 1f, 0f, -0.0087f), 33.9, at)
			})
		];

		/// <summary>The spell that ends each Hideout boss's life as his Blood for the Blood God lands.</summary>
		public static readonly CreatureCastAttack RitesDeath = new(52738, 4928943, 0f, 0, 0)
			{ OnSelf = true, Damage = 0 };

		/// <summary>
		///     The pulse of Blood for the Blood God (4826767) on everyone within 30, each 3 s of the channel, the spell's own
		///     radius and interval: six of them in a rite that runs its 20 s.
		/// </summary>
		internal static CreatureCastAttack RitePulse(int damage)
		{
			return new CreatureCastAttack(52738, 4826767, 0f, 0, 0) { OnSelf = true, Area = 30f, Damage = damage, School = DamageSchool.Unholy, IntervalSeconds = 3.0 };
		}

		/// <summary>A helper that stands where it was put and never swings.</summary>
		private static CreatureKit Helper(CreatureCastAttack aura, params CreatureCastAttack[] casts)
		{
			return new CreatureKit(true, true, 0, casts) { Aura = aura };
		}

		/// <summary>A Forgotten Soul's Indestructible, as it appears.</summary>
		public static readonly CreatureCastAttack SoulIndestructible = new(66779, 4051896, 100f, 0, 0)
			{ OnSelf = true, Damage = 0, FirstSeconds = 0.2, MaxCasts = 1 };

		/// <summary>The Forgotten Soul (4928092) it casts with it.</summary>
		public static readonly CreatureCastAttack SoulForgottenSoul = new(66779, 4928092, 0f, 0, 0)
			{ OnSelf = true, Damage = 0, FirstSeconds = 0.2, MaxCasts = 1 };

		/// <summary>Sethik Bloodblade's Incapacitate Foe: 3.9 s in, then every 25.0 s.</summary>
		public static readonly CreatureCastAttack EpicSethikIncapacitateFoe = new(52738, 4934778, 3f, 200, 22)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 25.0, FirstSeconds = 3.9 };

		/// <summary>Sethik Bloodblade's Capture, at the target: 5.9 s in, then every 32.1 s.</summary>
		public static readonly CreatureCastAttack EpicSethikCapture = new(52738, 4826762, 15f, 180, 30)
			{ Damage = 0, IntervalSeconds = 32.1, FirstSeconds = 5.9 };

		/// <summary>Sethik Bloodblade's Blood Ward: 15.8 s in, then every 32.4 s.</summary>
		public static readonly CreatureCastAttack EpicSethikBloodWard = new(52738, 4821484, 0f, 180, 30)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 32.4, FirstSeconds = 15.8 };

		/// <summary>Sethik Bloodblade's Order: To the Death: 43.2 s in, then every 26.3 s.</summary>
		public static readonly CreatureCastAttack EpicSethikOrderToTheDeath = new(52738, 4994522, 0f, 100, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 26.3, FirstSeconds = 43.2 };

		/// <summary>
		///     Sethik Bloodblade's Blood for the Blood God: at 10% of his health. The rite pulses 1,122 unholy on everyone
		///     within 30 each 3 s, and kills him as it lands.
		/// </summary>
		public static readonly CreatureCastAttack EpicSethikRite = new(52738, 4826764, 0f, 2000, 0)
			{ OnSelf = true, Damage = 0, BelowHealthPercent = 10.0, ChannelPulse = RitePulse(1122), EndsWith = RitesDeath };

		/// <summary>Medjian the Unholy's Frost Void: 11.3 s in, then every 33.6 s. Hits for a median 1,731 within 6 (4231676).</summary>
		public static readonly CreatureCastAttack EpicMedjianFrostVoid = new(52738, 4928986, 20f, 500, 25)
			{ OnSelf = true, Area = 6f, HitSpellId = 4231676, Damage = 1731, School = DamageSchool.Cold, IntervalSeconds = 33.6, FirstSeconds = 11.3, LandsOnTarget = true };

		/// <summary>Medjian the Unholy's Forgotten Soul: 18.6 s in, then every 34.6 s.</summary>
		public static readonly CreatureCastAttack EpicMedjianForgottenSoul = new(52738, 4928088, 0f, 175, 30)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 34.6, FirstSeconds = 18.6 };

		/// <summary>
		///     Medjian the Unholy's Soul Binder, at the target: 1.8 s after each Forgotten Soul. It brings a Forgotten Soul
		///     (21298) to one of the room's four soul spots.
		/// </summary>
		public static readonly CreatureCastAttack EpicMedjianSoulBinder = new(52738, 4928091, 100f, 100, 0)
			{ Damage = 0, After = [new CastAfter(4928088, 1.8)], Summon = new CastSummon(21298, CastSummonPlace.Spots, 8.8) { Spots = SoulSpots } };

		/// <summary>Medjian the Unholy's Soul Binder, at the target: the second of the pair, 1.0 s after the first.</summary>
		public static readonly CreatureCastAttack EpicMedjianSecondSoulBinder = new(52738, 4928091, 100f, 100, 0)
			{ Damage = 0, After = [new CastAfter(4928088, 2.8)], Summon = new CastSummon(21298, CastSummonPlace.Spots, 8.8) { Spots = LaterSoulSpots } };

		/// <summary>
		///     Medjian the Unholy's Abyssal Frost Bolt, at the target: back to back between his other casts. Hits for a median
		///     2,317.
		/// </summary>
		public static readonly CreatureCastAttack EpicMedjianAbyssalFrostBolt = new(52738, 4266520, 20f, 250, 0)
			{ Damage = 2317, School = DamageSchool.Cold };

		/// <summary>
		///     Medjian the Unholy's Blood for the Blood God: at 10% of his health. The rite pulses 1,164 unholy on everyone
		///     within 30 each 3 s, and kills him as it lands.
		/// </summary>
		public static readonly CreatureCastAttack EpicMedjianRite = new(52738, 4928082, 0f, 2000, 0)
			{ OnSelf = true, Damage = 0, BelowHealthPercent = 10.0, ChannelPulse = RitePulse(1164), EndsWith = RitesDeath };

		/// <summary>Jathred the Life-Drinker's Drain the Blood, at the target: 5.2 s in, then every 21.9 s.</summary>
		public static readonly CreatureCastAttack EpicJathredDrainTheBlood = new(52738, 4820915, 4.5f, 200, 16)
			{ Damage = 0, IntervalSeconds = 21.9, FirstSeconds = 5.2 };

		/// <summary>Jathred the Life-Drinker's Essence of the Life-Drinker: once, as he comes down to 33.9% health.</summary>
		public static readonly CreatureCastAttack EpicJathredEssence = new(52738, 4832557, 0f, 400, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1 };

		/// <summary>
		///     Jathred the Life-Drinker's Mark of the Life-Drinker, at the target: 4.0 s in, counted from the change, then every
		///     24.7 s.
		/// </summary>
		public static readonly CreatureCastAttack EpicJathredMark = new(52738, 4832559, 30f, 150, 0)
			{ Damage = 0, IntervalSeconds = 24.7, FirstSeconds = 4.0 };

		/// <summary>Jathred the Life-Drinker's Purge: 26.7 s in, counted from the change, then every 37.8 s.</summary>
		public static readonly CreatureCastAttack EpicJathredPurge = new(52738, 4935696, 0f, 25, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 37.8, FirstSeconds = 26.7 };

		/// <summary>
		///     Jathred the Life-Drinker's Blood for the Blood God: at 10% of his health. The rite pulses 1,032 unholy on
		///     everyone within 30 each 3 s, and kills him as it lands.
		/// </summary>
		public static readonly CreatureCastAttack EpicJathredRite = new(52738, 4832563, 0f, 2000, 0)
			{ OnSelf = true, Damage = 0, BelowHealthPercent = 10.0, ChannelPulse = RitePulse(1032), EndsWith = RitesDeath };

		/// <summary>Vral the Wrathful's Ritualist's Shield: at the pull, and 16.5 s after each Reign in Blood begins.</summary>
		public static readonly CreatureCastAttack EpicVralRitualistsShield = new(52738, 4928131, 0f, 180, 0)
			{ OnSelf = true, Damage = 0, FirstSeconds = 0.1, After = [new CastAfter(4928130, 16.5)] };

		/// <summary>Vral the Wrathful's Bleeding Wounds, at the target: 7.1 s in, then every 17.9 s. Hits for a median 387 (4820917).</summary>
		public static readonly CreatureCastAttack EpicVralBleedingWounds = new(52738, 4928128, 25f, 220, 15)
			{ HitSpellId = 4820917, Damage = 387, School = DamageSchool.Slashing, IntervalSeconds = 17.9, FirstSeconds = 7.1, After = [new CastAfter(4928130, 20.5)] };

		/// <summary>Vral the Wrathful's Invocation: 9.3 s in, then every 29.5 s.</summary>
		public static readonly CreatureCastAttack EpicVralInvocation = new(52738, 4928172, 0f, 225, 35)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 29.5, FirstSeconds = 9.3, After = [new CastAfter(4928130, 18.3)] };

		/// <summary>
		///     Vral the Wrathful's Reign in Blood: at 74.5%, 49.6% and 24.8% health. Blood (21181) wells up at six players as it
		///     begins and each 2.13 s of it, and all of it is gone 16.4 s after the begin.
		/// </summary>
		public static readonly CreatureCastAttack EpicVralReignInBlood = new(52738, 4928130, 0f, 1200, 0)
		{
			OnSelf = true, Damage = 0, HealthSteps = [74.5, 49.6, 24.8], MaxCasts = 3,
			Summon = new CastSummon(21181, CastSummonPlace.Players, 16.4) { Count = 6, EverySeconds = 2.13, FromBegin = true }
		};

		/// <summary>
		///     Vral the Wrathful's Blood for the Blood God: at 10% of his health. The rite pulses 1,847 unholy on everyone
		///     within 30 each 3 s, and kills him as it lands.
		/// </summary>
		public static readonly CreatureCastAttack EpicVralRite = new(52738, 4932903, 0f, 2000, 0)
			{ OnSelf = true, Damage = 0, BelowHealthPercent = 10.0, ChannelPulse = RitePulse(1847), EndsWith = RitesDeath };

		/// <summary>The Demigod of Acheron's Withering: as the fight opens, then every 31.5 s.</summary>
		public static readonly CreatureCastAttack DemigodWithering = new(66765, 4930528, 0f, 350, 20)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 31.5 };

		/// <summary>The Demigod of Acheron's Rain of the Abyss: 3.5 s in, then every 31.5 s.</summary>
		public static readonly CreatureCastAttack DemigodRainOfTheAbyss = new(66765, 4935368, 30f, 220, 25, 15)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 31.5, FirstSeconds = 3.5 };

		/// <summary>The Demigod of Acheron's Wail of the Darkest Dark: 14.0 s in, then every 31.5 s.</summary>
		public static readonly CreatureCastAttack DemigodWail = new(66765, 4930579, 0f, 0, 20)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 31.5, FirstSeconds = 14.0 };

		/// <summary>The Demigod of Acheron's Wail of the Darkest Dark: straight after each Wail.</summary>
		public static readonly CreatureCastAttack DemigodWailOfTheDarkestDark = new(66765, 4930580, 0f, 500, 0)
			{ OnSelf = true, Damage = 0, After = [new CastAfter(4930579, 0.0)] };

		/// <summary>The Demigod of Acheron's Tail Lash: 19.0 s in, then every 31.5 s.</summary>
		public static readonly CreatureCastAttack DemigodTailLash = new(66765, 4930542, 0f, 250, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 31.5, FirstSeconds = 19.0 };

		/// <summary>
		///     The Demigod of Acheron's Hell Barbs, at the target: back to back between his other casts, from 5.8 s in. Hits for
		///     a median 3,344.
		/// </summary>
		public static readonly CreatureCastAttack DemigodHellBarbs = new(66765, 4930522, 18f, 200, 0, 15)
			{ Damage = 3344, School = DamageSchool.Slashing, FirstSeconds = 5.8 };

		/// <summary>The Demigod of Acheron's Tail Lash: 7.4 s in, counted from the change, then every 30.9 s.</summary>
		public static readonly CreatureCastAttack DemigodLaterTailLash = new(66765, 4990970, 0f, 250, 25)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 30.9, FirstSeconds = 7.4 };

		/// <summary>The Demigod of Acheron's Seasons of the Abyss: 25.8 s in, counted from the change, then every 27.9 s.</summary>
		public static readonly CreatureCastAttack DemigodSeasonsOfTheAbyss = new(66765, 4990973, 4f, 800, 32)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 27.9, FirstSeconds = 25.8 };

		/// <summary>A Hell Walker Bloodletter's Drain the Blood, at the target: as the fight opens, then every 17.9 s.</summary>
		public static readonly CreatureCastAttack BloodletterDrainTheBlood = new(52738, 4820915, 4.5f, 200, 16)
			{ Damage = 0, IntervalSeconds = 17.9 };

		/// <summary>The Scorpion Archer Prince's Flailing Slash, at the target: 0.3 s in, then every 32.3 s. Hits for a median 679.</summary>
		public static readonly CreatureCastAttack ArcherPrinceFlailingSlash = new(66765, 4260865, 5f, 100, 25)
			{ Damage = 679, School = DamageSchool.Slashing, IntervalSeconds = 32.3, FirstSeconds = 0.3 };

		/// <summary>The Scorpion Archer Prince's Rancid Volley, at the target: 5.4 s in, then every 15.3 s. Hits for a median 655.</summary>
		public static readonly CreatureCastAttack ArcherPrinceRancidVolley = new(66765, 4857276, 22f, 100, 14)
			{ Damage = 655, School = DamageSchool.Piercing, IntervalSeconds = 15.3, FirstSeconds = 5.4 };

		/// <summary>The Scorpion Archer Prince's Berserker Toxin, at the target: 12.5 s in, then every 42.7 s.</summary>
		public static readonly CreatureCastAttack ArcherPrinceBerserkerToxin = new(66765, 4857291, 30f, 200, 40)
		{
			Damage = 0, IntervalSeconds = 42.7, FirstSeconds = 12.5,
			Summon = new CastSummon(21530, CastSummonPlace.Spots, 300.0) { Spots = [new Vector3(298.5f, 31.9f, 171f)] }
		};

		/// <summary>
		///     The Scorpion Archer Prince's Bow Shot, at the target: back to back between his other casts, from 1.3 s in. Hits
		///     for a median 679.
		/// </summary>
		public static readonly CreatureCastAttack ArcherPrinceBowShot = new(66765, 4857302, 20f, 100, 0)
			{ Damage = 679, School = DamageSchool.Piercing, FirstSeconds = 1.3 };

		/// <summary>The Scorpion Zealot's Abominable Evolution: as the fight opens, then every 37.7 s.</summary>
		public static readonly CreatureCastAttack ZealotAbominableEvolution = new(52738, 4926428, 0f, 360, 30)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 37.7 };

		/// <summary>The Scorpion Zealot's Brood Call: 21.5 s in, then every 33.8 s.</summary>
		public static readonly CreatureCastAttack ZealotBroodCall = new(52738, 4926422, 0f, 225, 30)
		{
			OnSelf = true, Damage = 0, IntervalSeconds = 33.8, FirstSeconds = 21.5,
			Summon = new CastSummon(11772, CastSummonPlace.Spots, 300.0) { Spots = ZealotsBrood, Count = 5 },
			AlsoSummon = new CastSummon(21529, CastSummonPlace.Spots, 300.0) { Spots = [new Vector3(386.4f, 26.7f, 268.7f), new Vector3(382.4f, 26.7f, 275f)], Count = 2 }
		};

		/// <summary>
		///     The Scorpion Zealot's Abominable Evolution: once, at 49.2% health: he becomes the Scorpion Abomination (21534) as
		///     it lands.
		/// </summary>
		public static readonly CreatureCastAttack ZealotFinalEvolution = new(52738, 4926430, 0f, 300, 0, 0)
			{ OnSelf = true, Damage = 0, BelowHealthPercent = 49.2, MaxCasts = 1 };

		/// <summary>
		///     The Scorpion Zealot's Sting of Set, at the target: back to back between his other casts, from 3.6 s in. Hits for
		///     a median 1,577.
		/// </summary>
		public static readonly CreatureCastAttack ZealotStingOfSet = new(52738, 4789665, 100f, 200, 0)
			{ Damage = 1577, School = DamageSchool.Poison, FirstSeconds = 3.6 };

		/// <summary>The Scorpion Abomination's Brood Call: as the fight opens, then every 32.9 s.</summary>
		public static readonly CreatureCastAttack AbominationBroodCall = new(66765, 4926423, 0f, 140, 30)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 32.9, Summon = new CastSummon(11772, CastSummonPlace.Spots, 300.0) { Spots = AbominationsBrood, Count = 5 } };

		/// <summary>The Scorpion Abomination's Scorpion's Sting: 5.5 s in, then every 22.6 s.</summary>
		public static readonly CreatureCastAttack AbominationScorpionsSting = new(66765, 4926426, 3f, 200, 20)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 22.6, FirstSeconds = 5.5 };

		/// <summary>The Scorpion Abomination's Dread Claw: 7.5 s in, then every 22.6 s. Hits for a median 3,376 within 5 (4926425).</summary>
		public static readonly CreatureCastAttack AbominationDreadClaw = new(66765, 4926424, 3f, 300, 0)
			{ OnSelf = true, Area = 5f, HitSpellId = 4926425, Damage = 3376, School = DamageSchool.Crushing, IntervalSeconds = 22.6, FirstSeconds = 7.5 };

		/// <summary>Constantius the Falcon's Deathly Resilience: as the fight opens, then every 41.2 s.</summary>
		public static readonly CreatureCastAttack ConstantiusDeathlyResilience = new(52738, 4239711, 0f, 150, 25)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 41.2 };

		/// <summary>
		///     Constantius the Falcon's Touch of the Grave, at the target: 7.6 s in, then 1.5 s after each later Deathly
		///     Resilience. Hits for a median 3,993.
		/// </summary>
		public static readonly CreatureCastAttack ConstantiusTouchOfTheGrave = new(52738, 4239789, 5f, 290, 15)
			{ Damage = 3993, School = DamageSchool.Cold, FirstSeconds = 7.6, After = [new CastAfter(4239711, 1.5) { From = 2 }] };

		/// <summary>
		///     Constantius the Falcon's Touch of the Grave, at the target: the second of the pair, 19.1 s after the first. Hits
		///     for a median 3,993.
		/// </summary>
		public static readonly CreatureCastAttack ConstantiusSecondTouch = new(52738, 4239789, 5f, 290, 15)
			{ Damage = 3993, School = DamageSchool.Cold, After = [new CastAfter(4239711, 20.6) { From = 2 }] };

		/// <summary>Constantius the Falcon's Float Away, at the target: 10.5 s in, then 4.4 s after each later Deathly Resilience.</summary>
		public static readonly CreatureCastAttack ConstantiusFloatAway = new(52738, 4843972, 35f, 400, 20)
			{ Damage = 0, FirstSeconds = 10.5, After = [new CastAfter(4239711, 4.4) { From = 2 }] };

		/// <summary>Constantius the Falcon's Strangling Grasp: 15.9 s in, then every 41.6 s.</summary>
		public static readonly CreatureCastAttack ConstantiusStranglingGrasp = new(52738, 566504, 30f, 100, 40)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 41.6, FirstSeconds = 15.9 };

		/// <summary>Constantius the Falcon's Constantine Revenge: 1.0 s after each Strangling Grasp.</summary>
		public static readonly CreatureCastAttack ConstantiusRevenge = new(52738, 566500, 25f, 500, 0)
			{ OnSelf = true, Damage = 0, After = [new CastAfter(566504, 1.0)] };

		/// <summary>Constantius the Falcon's Reckless: as each Constantine Revenge ends.</summary>
		public static readonly CreatureCastAttack ConstantiusReckless = new(52738, 4843998, 0f, 0, 0)
			{ OnSelf = true, Damage = 0, After = [new CastAfter(566500, 5.0)] };

		/// <summary>The Shah's Relentless Venom, at the target: 0.6 s in, then every 9.6 s. Hits for a median 1,160 (4857134).</summary>
		public static readonly CreatureCastAttack ShahRelentlessVenom = new(66765, 4857131, 6f, 150, 8)
			{ HitSpellId = 4857134, Damage = 1160, School = DamageSchool.Poison, IntervalSeconds = 9.6, FirstSeconds = 0.6 };

		/// <summary>The Shah's Giant Claw Crush, at the target: 2.1 s in, then every 17.1 s. Hits for a median 2,605.</summary>
		public static readonly CreatureCastAttack ShahGiantClawCrush = new(66765, 4260935, 6.5f, 200, 14)
			{ Damage = 2605, School = DamageSchool.Crushing, IntervalSeconds = 17.1, FirstSeconds = 2.1 };

		/// <summary>The Shah's Fend: 4.1 s in, then every 21.6 s.</summary>
		public static readonly CreatureCastAttack ShahFend = new(66765, 4239528, 0f, 150, 20)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 21.6, FirstSeconds = 4.1 };

		/// <summary>The Shah's Fade: back to back between his other casts, from 5.6 s in.</summary>
		public static readonly CreatureCastAttack ShahFade = new(66765, 4990870, 0f, 150, 0)
			{ OnSelf = true, Damage = 0, FirstSeconds = 5.6 };

		/// <summary>
		///     The Cave Crusher Tyrant's Giant Claw Crush, at the target: as the fight opens, then every 17.3 s. Hits for a
		///     median 2,605.
		/// </summary>
		public static readonly CreatureCastAttack TyrantGiantClawCrush = new(66765, 4260935, 6.5f, 200, 14)
			{ Damage = 2605, School = DamageSchool.Crushing, IntervalSeconds = 17.3 };

		/// <summary>The Soul of Un Nefer's Raiseth the Dead: as the fight opens, then every 36.0 s.</summary>
		public static readonly CreatureCastAttack SoulRaisethTheDead = new(52738, 4877845, 0f, 700, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 36.0, Summon = new CastSummon(21617, CastSummonPlace.Spots, 300.0) { Spots = FirstRise, Count = 3 } };

		/// <summary>The Soul of Un Nefer's Raiseth the Dead: 17.0 s in, then every 36.0 s.</summary>
		public static readonly CreatureCastAttack SoulSecondRaise = new(52738, 4877845, 0f, 700, 0)
		{
			OnSelf = true, Damage = 0, IntervalSeconds = 36.0, FirstSeconds = 17.0,
			Summon = new CastSummon(21617, CastSummonPlace.Spots, 300.0) { Spots = SecondRise, Count = 3 }
		};

		/// <summary>The Soul of Un Nefer's Raiseth the Dead: 29.0 s in, then every 36.0 s.</summary>
		public static readonly CreatureCastAttack SoulThirdRaise = new(52738, 4877845, 0f, 700, 0)
		{
			OnSelf = true, Damage = 0, IntervalSeconds = 36.0, FirstSeconds = 29.0,
			Summon = new CastSummon(21617, CastSummonPlace.Spots, 300.0) { Spots = [new Vector3(343.6f, 50f, 252.2f), new Vector3(347f, 50f, 255.2f), new Vector3(347.3f, 50f, 256.7f)], Count = 3 }
		};

		/// <summary>The Soul of Un Nefer's Soul Bind: 12.0 s in, then every 36.0 s.</summary>
		public static readonly CreatureCastAttack SoulSoulBind = new(52738, 4877858, 0f, 500, 30)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 36.0, FirstSeconds = 12.0 };

		/// <summary>The first Spirit of Un Nefer's Awakening: as the fight opens, then every 36.6 s.</summary>
		public static readonly CreatureCastAttack SpiritAwakening = new(52738, 4924343, 100f, 500, 30)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 36.6 };

		/// <summary>
		///     The first Spirit of Un Nefer's Unholy Lightning, at the target: back to back between his other casts, from 5.0 s
		///     in. Hits for a median 2,957.
		/// </summary>
		public static readonly CreatureCastAttack SpiritUnholyLightning = new(52738, 4877844, 20f, 350, 0)
			{ Damage = 2957, School = DamageSchool.Electrical, FirstSeconds = 5.0 };

		/// <summary>The second Spirit of Un Nefer's Raiseth the Dead: as the fight opens, then every 24.6 s.</summary>
		public static readonly CreatureCastAttack LaterSpiritRaisethTheDead = new(52738, 4924342, 0f, 700, 15)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 24.6, Summon = new CastSummon(21617, CastSummonPlace.Spots, 300.0) { Spots = SpiritsRise, Count = 6 } };

		/// <summary>
		///     The second Spirit of Un Nefer's Unholy Lightning, at the target: back to back between his other casts, from 7.0 s
		///     in. Hits for a median 3,128.
		/// </summary>
		public static readonly CreatureCastAttack LaterSpiritUnholyLightning = new(52738, 4877844, 20f, 350, 0)
			{ Damage = 3128, School = DamageSchool.Electrical, FirstSeconds = 7.0 };

		/// <summary>The Acheronian Warlord's Gift of Acheron: 0.2 s in, once.</summary>
		public static readonly CreatureCastAttack WarlordGiftOfAcheron = new(66765, 4819644, 0f, 200, 0)
			{ OnSelf = true, Damage = 0, FirstSeconds = 0.2, MaxCasts = 1 };

		/// <summary>The Acheronian Warlord's Shatterfield, at the target: 17.3 s in, then every 36.9 s.</summary>
		public static readonly CreatureCastAttack WarlordShatterfield = new(66765, 4932772, 100f, 0, 0)
			{ Damage = 0, IntervalSeconds = 36.9, FirstSeconds = 17.3 };

		/// <summary>
		///     The Acheronian Warlord's Shatterfield, at the target: straight after each Shatterfield. It broke off after 3, 6
		///     or 9 s in 20 of 23 casts.
		/// </summary>
		public static readonly CreatureCastAttack WarlordShatterfieldChannel = new(66765, 4819656, 100f, 1250, 30)
			{ Damage = 0, After = [new CastAfter(4932772, 0.1)], BreaksAfterSeconds = ShatterfieldBreaks };

		/// <summary>
		///     The Acheronian Warlord's Flames of Acheron: as each Shatterfield channel ends. Its fire (4819677) caught someone
		///     in 9 of 22 casts, too few to state.
		/// </summary>
		public static readonly CreatureCastAttack WarlordFlamesOfAcheron = new(66765, 4819661, 0f, 490, 0)
			{ OnSelf = true, Damage = 0, After = [new CastAfter(4819656, 0.1)] };

		/// <summary>The Acheronian Warlord's Cry of Acheron: as each Flames of Acheron ends.</summary>
		public static readonly CreatureCastAttack WarlordCryOfAcheron = new(66765, 4819646, 0f, 250, 22)
			{ OnSelf = true, Damage = 0, After = [new CastAfter(4819661, 4.9)] };

		/// <summary>Every cast in this file, for <see cref="CreatureKits.AllCasts" />.</summary>
		public static readonly CreatureCastAttack[] Casts =
		[
			EpicSethikIncapacitateFoe, EpicSethikCapture, EpicSethikBloodWard, EpicSethikOrderToTheDeath, EpicSethikRite, EpicMedjianFrostVoid,
			EpicMedjianForgottenSoul, EpicMedjianSoulBinder, EpicMedjianSecondSoulBinder, EpicMedjianAbyssalFrostBolt, EpicMedjianRite,
			EpicJathredDrainTheBlood, EpicJathredEssence, EpicJathredMark, EpicJathredPurge, EpicJathredRite, EpicVralRitualistsShield,
			EpicVralBleedingWounds, EpicVralInvocation, EpicVralReignInBlood, EpicVralRite, DemigodWithering, DemigodRainOfTheAbyss, DemigodWail,
			DemigodWailOfTheDarkestDark, DemigodTailLash, DemigodHellBarbs, DemigodLaterTailLash, DemigodSeasonsOfTheAbyss, BloodletterDrainTheBlood,
			ArcherPrinceFlailingSlash, ArcherPrinceRancidVolley, ArcherPrinceBerserkerToxin, ArcherPrinceBowShot, ZealotAbominableEvolution,
			ZealotBroodCall, ZealotFinalEvolution, ZealotStingOfSet, AbominationBroodCall, AbominationScorpionsSting, AbominationDreadClaw,
			ConstantiusDeathlyResilience, ConstantiusTouchOfTheGrave, ConstantiusSecondTouch, ConstantiusFloatAway, ConstantiusStranglingGrasp,
			ConstantiusRevenge, ConstantiusReckless, ShahRelentlessVenom, ShahGiantClawCrush, ShahFend, ShahFade, TyrantGiantClawCrush,
			SoulRaisethTheDead, SoulSecondRaise, SoulThirdRaise, SoulSoulBind, SpiritAwakening, SpiritUnholyLightning, LaterSpiritRaisethTheDead,
			LaterSpiritUnholyLightning, WarlordGiftOfAcheron, WarlordShatterfield, WarlordShatterfieldChannel, WarlordFlamesOfAcheron,
			WarlordCryOfAcheron, SoulIndestructible, SoulForgottenSoul, RitesDeath
		];

		/// <summary>The kits by template, for <see cref="CreatureKits.For" />.</summary>
		public static readonly KeyValuePair<uint, CreatureKit>[] Kits = [.. new Dictionary<uint, CreatureKit>
		{
			// Sethik Bloodblade. His Order: Kill came only twice, and is left out.
			[21285] = new(false, false, 0, [EpicSethikIncapacitateFoe, EpicSethikCapture, EpicSethikBloodWard, EpicSethikOrderToTheDeath, EpicSethikRite])
			{
				Script = new BossScript(null, [])
			},
			// Medjian the Unholy. He swings five times in three minutes.
			[21286] = new(false, false, 0, [EpicMedjianFrostVoid, EpicMedjianForgottenSoul, EpicMedjianSoulBinder, EpicMedjianSecondSoulBinder, EpicMedjianAbyssalFrostBolt, EpicMedjianRite])
			{
				Script = new BossScript(null, []),
				KeepsClock = true
			},
			// Jathred the Life-Drinker. From 33.9% health his casts change and the Hell Walkers come. His Sanguinary Revival
			// never came through whole, and is left out.
			[21287] = new(false, false, 0, [EpicJathredDrainTheBlood])
			{
				Script = new BossScript(null, []) { HealthSpawns = HellWalkers },
				Phases = [new CreatureKitPhase(0, [EpicJathredEssence, EpicJathredMark, EpicJathredPurge, EpicJathredRite]) { BelowHealthPercent = 33.9 }]
			},
			// Vral the Wrathful. His Bloody Tongue and Mark of Pain came at a different time in every fight, and are left out,
			// as is the health Reign in Blood gives him back.
			[21288] = new(false, false, 0, [EpicVralRitualistsShield, EpicVralBleedingWounds, EpicVralInvocation, EpicVralReignInBlood, EpicVralRite])
			{
				Script = new BossScript(null, [])
			},
			// The Demigod of Acheron. From half health his casts change and the Bloodletters come; his cache appears as he
			// dies. Seasons of the Abyss caught six players once and nobody the other time, so it states no damage. His later
			// Withering came at no steady time, and his Abyssal Revival was always broken off.
			[20524] = new(false, false, 0, [DemigodWithering, DemigodRainOfTheAbyss, DemigodWail, DemigodWailOfTheDarkestDark, DemigodTailLash, DemigodHellBarbs])
			{
				Script = new BossScript(null, [], DeathSpawns: [new BossDeathSpawn(21700, new Vector3(286.4f, 9.56f, 286.88f), new Quaternion(0f, 0.9323f, 0f, -0.3616f))]) { HealthSpawns = Bloodletters },
				Phases = [new CreatureKitPhase(0, [DemigodLaterTailLash, DemigodSeasonsOfTheAbyss]) { BelowHealthPercent = 50.0 }],
				KeepsClock = true
			},
			// A Hell Walker Bloodletter.
			[21539] = new(false, false, 0, [BloodletterDrainTheBlood])
			{
				Script = new BossScript(null, [])
			},
			// The Scorpion Archer Prince. Will of Selket was always broken off, and is left out.
			[21532] = new(false, true, 0, [ArcherPrinceFlailingSlash, ArcherPrinceRancidVolley, ArcherPrinceBerserkerToxin, ArcherPrinceBowShot])
			{
				Script = new BossScript(null, []),
				KeepsClock = true
			},
			// The Scorpion Zealot.
			[21533] = new(false, true, 0, [ZealotAbominableEvolution, ZealotBroodCall, ZealotFinalEvolution, ZealotStingOfSet])
			{
				Script = new BossScript(null, []) { NextForm = new BossNextForm(21534, new Vector3(360.87f, 29.76f, 274.75f), new Quaternion(0f, 0f, 0f, 1f), 49.2) { AfterSpellBaseId = 4926430 } },
				KeepsClock = true
			},
			// The Scorpion Abomination.
			[21534] = new(false, false, 0, [AbominationBroodCall, AbominationScorpionsSting, AbominationDreadClaw])
			{
				Script = new BossScript(null, [])
			},
			// Constantius the Falcon. He speaks as he is pulled. His Constantine Renewal was always broken off, and is left
			// out.
			[21535] = new(false, false, 0, [ConstantiusDeathlyResilience, ConstantiusTouchOfTheGrave, ConstantiusSecondTouch, ConstantiusFloatAway, ConstantiusStranglingGrasp, ConstantiusRevenge, ConstantiusReckless])
			{
				Script = new BossScript(1, [])
			},
			// The Shah. A Fade fills every gap.
			[21523] = new(false, true, 0, [ShahRelentlessVenom, ShahGiantClawCrush, ShahFend, ShahFade])
			{
				Script = new BossScript(null, []),
				KeepsClock = true
			},
			// The Cave Crusher Tyrant. He was seen to Fend only twice, so that is left out.
			[21526] = new(false, false, 0, [TyrantGiantClawCrush])
			{
				Script = new BossScript(null, [])
			},
			// The Soul of Un Nefer. His Awakening never landed in the capture, and is left out.
			[21152] = new(false, true, 0, [SoulRaisethTheDead, SoulSecondRaise, SoulThirdRaise, SoulSoulBind])
			{
				Script = new BossScript(null, [])
			},
			// The first Spirit of Un Nefer.
			[21153] = new(false, true, 0, [SpiritAwakening, SpiritUnholyLightning])
			{
				Script = new BossScript(null, []),
				KeepsClock = true
			},
			// The second Spirit of Un Nefer.
			[21154] = new(false, true, 0, [LaterSpiritRaisethTheDead, LaterSpiritUnholyLightning])
			{
				Script = new BossScript(null, []),
				KeepsClock = true
			},
			// The Acheronian Warlord.
			[21157] = new(false, false, 0, [WarlordGiftOfAcheron, WarlordShatterfield, WarlordShatterfieldChannel, WarlordFlamesOfAcheron, WarlordCryOfAcheron])
			{
				Script = new BossScript(null, [])
			},
			// A Forgotten Soul: Forgotten Soul (4928093) each half second within 7, from 7.2 s after it appears, a median 957 unholy.
			[21298] = Helper(new CreatureCastAttack(66765, 4928092, 0f, 0, 0) { Area = 7f, HitSpellId = 4928093, Damage = 957, School = DamageSchool.Unholy, IntervalSeconds = 0.5, FirstSeconds = 7.2 },
				SoulIndestructible, SoulForgottenSoul)
		}];
	}
}
