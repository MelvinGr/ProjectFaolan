using System.Collections.Generic;
using System.Numerics;
using Faolan.Core.Enums;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     The Obsidian Basilisk in the courtyard (map 6420) and the fights inside the Jade Citadel (map 6421): the Imp in
	///     its garden, the four seasons of the Zodiac, and Yah Chieng.
	/// </summary>
	/// <remarks>
	///     Each clock is that of the one captured kill of each [V2: a level 80 raid capture, maps 6420 and 6421]. What a
	///     cast cannot carry is run beside it: <see cref="BasiliskBallistas" />, <see cref="ImpGarden" />,
	///     <see cref="ZodiacSeasons" /> and <see cref="YahChiengMirages" />. The effects that drain mana and stamina go
	///     out as retail sends them and take nothing.
	/// </remarks>
	internal static class JadeCitadelInnerKits
	{
		public const uint Basilisk = 18641, BloodPool = 18647, AcidPool = 18651, BallistaBolt = 18652;
		public const uint Imp = 19565, Flesheater = 19566, Lotus = 19572, WhiteLotus = 19577;
		public const uint Watcher = 19633, Harvest = 19638, Swelter = 19635, Arctic = 19637, Thaw = 19636;
		public const uint Spring = 20832, Summer = 20833, Autumn = 20834, Winter = 20835;
		public const uint YahChieng = 19682, Mirage = 19683, BoneGolem = 19684, BladeDancer = 21021, PactCircle = 19711;

		// The raid leads these bosses across their rooms, 57 from their spawn at the furthest. [V0: how far one follows]
		private const float LongLeash = 90f;

		// The Hexes' own recast is ten hours, and he casts them back to back all the same.
		private const double HexRecast = 36000;

		// ---- The Obsidian Basilisk ----

		public static readonly CreatureCastAttack BasiliskOpener = new(230513, 4472525, 0f, 0, 0) { OnSelf = true, Damage = 0, MaxCasts = 1 };

		/// <summary>Final Blow at its target. Its five begins keep no clock; 35 s is their mean.</summary>
		public static readonly CreatureCastAttack BasiliskFinalBlow = new(230513, 3908266, 200f, 100, 0)
			{ Damage = 1844, School = DamageSchool.Crushing, IntervalSeconds = 35, FirstSeconds = 7.7 };

		/// <summary>
		///     Petrifying Gaze on everyone round it. Petrify's record says an hour; the captured players carried it for
		///     half a second to two and a half.
		/// </summary>
		public static readonly CreatureCastAttack PetrifyingGaze = new(230513, 4379678, 30f, 300, 25)
			{ OnSelf = true, Area = 30f, Damage = 0, IntervalSeconds = 29, FirstSeconds = 10.5, Debuff = new CastDebuff([4380058], 250) };

		public static readonly CreatureCastAttack TailSwipe = new(230513, 4378545, 10f, 150, 10)
			{ OnSelf = true, Area = 10f, Behind = true, HitSpellId = 4378673, Damage = 4302, School = DamageSchool.Crushing, IntervalSeconds = 12, FirstSeconds = 19 };

		/// <summary>Shimmering Armor Shield at 74, 50 and 24 percent: only a ballista ends it early (<see cref="BasiliskBallistas" />).</summary>
		public static readonly CreatureCastAttack ShimmeringArmorShield = new(230513, 4380771, 20f, 0, 0)
			{ OnSelf = true, Damage = 0, HealthSteps = [74, 50, 24], MaxCasts = 3, IntervalSeconds = 1.5, BuffCentiseconds = 12000, Shields = true };

		/// <summary>Stomp on the whole courtyard, from behind the shield: as it rises, then every 16 s.</summary>
		public static readonly CreatureCastAttack Stomp = new(230513, 4378803, 8f, 200, 0)
		{
			OnSelf = true, Area = 60f, WhileShielded = true, HitSpellId = 4378804, Damage = 5453, School = DamageSchool.Crushing, IntervalSeconds = 16,
			After = [new CastAfter(4380771, 0)]
		};

		public static readonly CreatureCastAttack BasiliskPhaseThree = new(230513, 4383425, 20f, 0, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1, BuffCentiseconds = 360000 };

		private static readonly CreatureKit AcidPoolKit = new(true, true, 0, [])
		{
			Aura = new CreatureCastAttack(66779, 4383191, 0f, 0, 0) { Area = 4f, Damage = 374, School = DamageSchool.Generic, IntervalSeconds = 1, FirstSeconds = 1 }
		};

		/// <summary>Acid Spit from 8 percent, leaving a pool where it lands. Cast once before the kill: the recast is a guess. [V0]</summary>
		public static readonly CreatureCastAttack AcidSpit = new(230513, 4383428, 80f, 300, 0)
		{
			OnSelf = true, LandsOnTarget = true, Area = 4f, HitSpellId = 4484924, Damage = 1445, School = DamageSchool.Poison, IntervalSeconds = 12, FirstSeconds = 3.1,
			Summon = new CastSummon(AcidPool, CastSummonPlace.Target, 20.5) { Waits = true, Kit = AcidPoolKit }
		};

		/// <summary>Acid Bite from 8 percent, likewise cast once. [V0: the recast]</summary>
		public static readonly CreatureCastAttack AcidBite = new(230513, 4383121, 10f, 150, 20)
			{ Damage = 1561, School = DamageSchool.Poison, IntervalSeconds = 12, FirstSeconds = 6.1, Debuff = new CastDebuff([4383121], 2000) };

		/// <summary>A ballista's Stunning Bolt, on itself as it appears.</summary>
		public static readonly CreatureCastAttack StunningBolt = new(66779, 4380596, 10f, 0, 0) { OnSelf = true, Damage = 0, MaxCasts = 1, BuffCentiseconds = 200 };

		// ---- Yah Chieng's Personal Guard: five casts between twenty of them, so no clock shows ----

		public static readonly CreatureCastAttack DarkenedSoul = new(52738, 4283942, 5f, 150, 12)
			{ OnSelf = true, Damage = 0, FirstSeconds = 4, IntervalSeconds = 30, BuffCentiseconds = 1200 };

		public static readonly CreatureCastAttack RuptureArmor = new(52738, 4283940, 5f, 200, 16) { Damage = 0, FirstSeconds = 8, IntervalSeconds = 40 };

		public static readonly CreatureCastAttack GloryOfTheGodEmperor = new(52738, 4283944, 5.5f, 200, 2)
			{ OnSelf = true, Damage = 0, FirstSeconds = 12, IntervalSeconds = 60, BuffCentiseconds = 3000 };

		// ---- The Imp's garden ----

		/// <summary>Botanic Growth, which the garden calls for after its third, fifth and seventh Seeding.</summary>
		public static readonly CreatureCastAttack BotanicGrowth = new(230513, 4840885, 10f, 0, 0)
			{ OnSelf = true, Damage = 0, FirstSeconds = double.PositiveInfinity, IntervalSeconds = double.PositiveInfinity };

		/// <summary>The Imp's Final Blow: 14 to 48 s after each growth.</summary>
		public static readonly CreatureCastAttack ImpFinalBlow = new(230513, 3908266, 200f, 100, 0)
			{ Damage = 1461, School = DamageSchool.Crushing, After = [new CastAfter(4840885, 20)] };

		public static readonly CreatureCastAttack FlesheaterCone = new(66765, 4675663, 0f, 0, 0) { OnSelf = true, Damage = 0, MaxCasts = 1 };

		/// <summary>A garden Flesheater's Slaver, back to back.</summary>
		public static readonly CreatureCastAttack Slaver = new(66765, 4683002, 10f, 120, 0, 0)
			{ Damage = 598, School = DamageSchool.Crushing, IntervalSeconds = 2.21 };

		// ---- The Zodiac ----

		private static readonly CreatureCastAttack MeteorFall = new(66765, 4856983, 0f, 0, 0) { Damage = 299, School = DamageSchool.Holy, IntervalSeconds = 1 };

		public static readonly CreatureCastAttack HarvestMeteor = Meteor(66765, 4877364), SwelterMeteor = Meteor(230513, 4877363),
			ArcticMeteor = Meteor(230513, 4842761), ThawMeteor = Meteor(230513, 4877362);

		public static readonly CreatureCastAttack HarvestStormMark = StormMark(66765), StormMarker = StormMark(230513);

		/// <summary>
		///     The four storms. Every captured one was broken off by the season's counter (<see cref="ZodiacSeasons" />), so
		///     what one does that runs its course is unknown, and here it does nothing. [V0]
		/// </summary>
		public static readonly CreatureCastAttack PermeatingWinds = Storm(66765, 4842751), HungeringFlames = Storm(230513, 4842749),
			Hailstorm = Storm(230513, 4842750), ElectricStorm = Storm(230513, 4842748);

		public static readonly CreatureCastAttack HarvestOpener = new(66765, 4842705, 0f, 0, 0) { OnSelf = true, Damage = 0, MaxCasts = 1 };
		public static readonly CreatureCastAttack ThawOpener = new(230513, 4842703, 0f, 0, 0) { OnSelf = true, Damage = 0, MaxCasts = 1 };

		public static readonly CreatureCastAttack SwelterFinalBlow = new(230513, 3908266, 200f, 100, 0)
			{ Damage = 1784, School = DamageSchool.Crushing, IntervalSeconds = 2, FirstSeconds = 6, MaxCasts = 2 };

		/// <summary>
		///     Yah Chieng's channels from the dais, two a season, on everyone in the room: health for Heat Wave, Snowstorm
		///     and Spring Storm, and an effect for the rest.
		/// </summary>
		public static readonly CreatureCastAttack Sickness = Leaves(4704426, 2, 3, new CastDebuff([4704427], 250)),
			Withering = Leaves(4704870, 1, 3, new CastDebuff([4704872], 500)),
			HeatWave = Hurts(4704389, 4704390, 758, DamageSchool.Fire),
			Glare = Leaves(4704790, 1, null, new CastDebuff([4704791], 500)),
			Frost = Leaves(4704893, 1, null, new CastDebuff([4704895, 4704933, 4704934, 4704931, 4704932], 500)),
			Snowstorm = Hurts(4704430, 4704431, 790, DamageSchool.Cold),
			SpringStorm = Hurts(4704368, 4704369, 785, DamageSchool.Electrical),
			Tempest = Leaves(4704786, 1, null, new CastDebuff([4704787], 200));

		// ---- Yah Chieng ----

		/// <summary>He leaves the room to his mirages, at 79, 64, 48 and 34 percent; the last of them broken brings him back.</summary>
		public static readonly CreatureCastAttack Vanish = new(230513, 4882982, 200f, 150, 0, 0)
			{ OnSelf = true, Damage = 0, HealthSteps = [79, 64, 48, 34], MaxCasts = 4, IntervalSeconds = 1.5, BuffCentiseconds = 360000, Shields = true };

		public static readonly CreatureCastAttack Hex = new(230513, 4704792, 200f, 150, HexRecast) { Damage = 2247, School = DamageSchool.Holy, IntervalSeconds = 1.5 };

		public static readonly CreatureCastAttack MetalAura = Aura(4701881), BoneAura = Aura(4701879), JadeAura = Aura(4701880) with { Line = 13 },
			BloodAura = Aura(4701877) with { Line = 12 }, FireAura = Aura(4701878) with { Line = 16 };

		public static readonly CreatureCastAttack MetalHex = AuraHex(4704825, 3054, DamageSchool.Cold), BoneHex = AuraHex(4704822, 2040, DamageSchool.Unholy),
			JadeHex = AuraHex(4704824, 2367, DamageSchool.Electrical), BloodHex = AuraHex(4704809, 1389, DamageSchool.Unholy), FireHex = AuraHex(4704821, 2588, DamageSchool.Fire);

		/// <summary>Blade Dance, from the Bone Aura on: blades where he stands for 12.3 s. [V0: how far they reach]</summary>
		public static readonly CreatureCastAttack BladeDance = new(230513, 4704879, 20f, 200, 40)
		{
			OnSelf = true, Damage = 0, IntervalSeconds = 43, FirstSeconds = 10,
			Summon = new CastSummon(BladeDancer, CastSummonPlace.Caster, 12.3)
			{
				Waits = true,
				Kit = new CreatureKit(true, true, 0, [])
				{
					Aura = new CreatureCastAttack(230513, 4704892, 0f, 0, 0)
						{ Area = 5f, Damage = 1952, School = DamageSchool.Piercing, IntervalSeconds = 1, FirstSeconds = 1, Debuff = new CastDebuff([4923010, 4923011, 4923012], 30000) }
				}
			}
		};

		/// <summary>Mortal Affliction, from the Jade Aura on: a blow round his target and the wound it leaves.</summary>
		public static readonly CreatureCastAttack MortalAffliction = new(230513, 4701861, 300f, 250, 30)
		{
			Area = 10f, HitSpellId = 4701870, Damage = 2236, School = DamageSchool.Slashing, IntervalSeconds = 33.4, FirstSeconds = 3.3,
			Debuff = new CastDebuff([4701862], 950) { TickSeconds = 2, TickDamage = 1296, School = DamageSchool.Generic }
		};

		/// <summary>Devouring Pact, from the Blood Aura on: three circles on the floor for 20.3 s. [V0: how far they reach]</summary>
		public static readonly CreatureCastAttack DevouringPact = new(230513, 4704796, 80f, 400, 35)
		{
			OnSelf = true, Damage = 0, IntervalSeconds = 43, FirstSeconds = 6,
			Summon = new CastSummon(PactCircle, CastSummonPlace.Spots, 20.3)
			{
				Waits = true, Count = 3,
				Spots =
				[
					new(352.3f, 194.2f, 143.3f), new(299.9f, 194.2f, 104.8f), new(374.1f, 194.2f, 80.4f), new(365.7f, 194.2f, 130.0f), new(330.5f, 194.2f, 66.7f), new(324.0f, 194.2f, 75.7f),
					new(378.6f, 194.2f, 105.9f), new(304.8f, 194.2f, 124.7f), new(325.3f, 194.2f, 65.9f), new(369.9f, 194.2f, 112.4f), new(375.6f, 194.2f, 93.0f), new(317.2f, 194.2f, 71.5f)
				],
				Kit = new CreatureKit(true, true, 0, [])
				{
					Aura = new CreatureCastAttack(230513, 4704930, 0f, 0, 0) { Area = 3f, Damage = 2085, School = DamageSchool.Unholy, IntervalSeconds = 0.5, FirstSeconds = 0.5 }
				}
			}
		};

		public static readonly CreatureCastAttack MirageHex = new(230510, 4704792, 200f, 150, HexRecast) { WhileShielded = true, IntervalSeconds = 1.5, Damage = 1757, School = DamageSchool.Holy };

		public static readonly CreatureCastAttack CorruptedClaws = new(66765, 4701860, 8f, 100, 10)
			{ Damage = 0, IntervalSeconds = 10, FirstSeconds = 2, Debuff = new CastDebuff([4704447, 4704446, 4704445], 2000) };

		/// <summary>The golems' Nowhere to Run, seen twice from ten of them. [V0: the clock]</summary>
		public static readonly CreatureCastAttack NowhereToRun = new(66765, 4838964, 200f, 50, 0)
		{
			Damage = 0, FirstSeconds = 25, MaxCasts = 1, AtRandomPlayer = true,
			Debuff = new CastDebuff([4838966], 850) { TickSeconds = 2, TickDamage = 988, School = DamageSchool.Piercing }
		};

		public static readonly CreatureCastAttack[] Casts =
		[
			BasiliskOpener, BasiliskFinalBlow, PetrifyingGaze, TailSwipe, ShimmeringArmorShield, Stomp, BasiliskPhaseThree, AcidSpit, AcidBite, StunningBolt,
			DarkenedSoul, RuptureArmor, GloryOfTheGodEmperor, BotanicGrowth, ImpFinalBlow, FlesheaterCone, Slaver,
			HarvestMeteor, SwelterMeteor, ArcticMeteor, ThawMeteor, HarvestStormMark, StormMarker, PermeatingWinds, HungeringFlames, Hailstorm, ElectricStorm,
			HarvestOpener, ThawOpener, SwelterFinalBlow, Sickness, Withering, HeatWave, Glare, Frost, Snowstorm, SpringStorm, Tempest,
			Vanish, Hex, MetalAura, BoneAura, JadeAura, BloodAura, FireAura, MetalHex, BoneHex, JadeHex, BloodHex, FireHex, BladeDance, MortalAffliction, DevouringPact,
			MirageHex, CorruptedClaws, NowhereToRun
		];

		private static readonly string[] GardenBackDoors = ["g1_backdoor", "g2_backdoor"];
		private static readonly string[] MazeDoor = ["6421_jade_maze_door"];

		private static readonly CreatureKit Inert = new(true, true, 0, []);

		public static readonly KeyValuePair<uint, CreatureKit>[] Kits =
		[.. new Dictionary<uint, CreatureKit>
		{
			[Basilisk] = new(false, false, 0, [BasiliskOpener, BasiliskFinalBlow, PetrifyingGaze, TailSwipe, ShimmeringArmorShield, Stomp])
			{
				MovesShielded = true, Leash = LongLeash, // the ballistas strike 50 from where it stands
				Phases =
				[
					new CreatureKitPhase(0, [BasiliskPhaseThree, BasiliskFinalBlow, PetrifyingGaze, TailSwipe, ShimmeringArmorShield, Stomp, AcidSpit, AcidBite]) { BelowHealthPercent = 8 }
				],
				Script = new BossScript(null, [])
			},
			// Tainted Blood drains the mana and stamina of whoever stands in a pool of it.
			[BloodPool] = new(true, true, 0, [])
				{ Aura = new CreatureCastAttack(66779, 4383111, 0f, 0, 0) { Area = 5f, Damage = 0, IntervalSeconds = 2, FirstSeconds = 0.5, Debuff = new CastDebuff([4383111], 1850) } },
			[AcidPool] = AcidPoolKit,
			[BallistaBolt] = new(true, true, 0, [StunningBolt]),
			[21028] = new(false, false, 0, [DarkenedSoul, RuptureArmor, GloryOfTheGodEmperor]),

			[Imp] = new(false, false, 0, [BotanicGrowth, ImpFinalBlow])
			{
				Leash = LongLeash,
				Script = new BossScript(null, [], DeathSpawns: [new BossDeathSpawn(21048, new Vector3(165.5f, 149.9f, 345.6f), Quaternion.Identity, 0.85)])
					{ Doors = new BossDoors(GardenBackDoors, GardenBackDoors, [.. GardenBackDoors, "garden_middledoor", "g1_frontdoor", "g2_frontdoor"]) }
			},
			[Flesheater] = new(true, true, 0, [FlesheaterCone, Slaver]),
			[Lotus] = Inert,
			[WhiteLotus] = new(true, true, 0, [])
			{
				Untouchable = true, Wears = new ArrivalBuff(4680170, 1000),
				Aura = new CreatureCastAttack(177217, 4680171, 0f, 0, 0) { Area = 6f, Damage = 0, IntervalSeconds = 3, FirstSeconds = 3.3, Debuff = new CastDebuff([4680171], 550) }
			},
			[19580] = new(true, true, 0, []) { Untouchable = true }, // the pods, which carry a player across (ImpGarden)
			[21048] = Inert, // the Imp's Cache and the Cache of the Astrologer, chests the raid breaks open
			[21027] = Inert,

			[Watcher] = new(true, true, 0, []) { Untouchable = true, HoldRange = 100f, Script = new BossScript(null, []) { Voice = BossVoice.StockphraseBare, Approach = new BossApproach(8, 63f, 0, 100f) } },
			[Harvest] = new(false, false, 0, [HarvestOpener, HarvestMeteor, HarvestStormMark, PermeatingWinds]) { Leash = LongLeash },
			[Swelter] = new(false, false, 0, [SwelterFinalBlow, SwelterMeteor, StormMarker, HungeringFlames]) { Leash = LongLeash },
			[Arctic] = new(false, false, 0, [ArcticMeteor, StormMarker, Hailstorm]) { Leash = LongLeash },
			[Thaw] = new(false, false, 0, [ThawOpener, ThawMeteor, StormMarker, ElectricStorm]) { Leash = LongLeash },
			[Spring] = Symbol(4842695),
			[Summer] = Symbol(4842696),
			[Autumn] = Symbol(4842697),
			[Winter] = Symbol(4842698),

			[YahChieng] = new(true, true, 0, [Vanish, Hex])
			{
				KeepsClock = true,
				Phases =
				[
					new CreatureKitPhase(12.3, [Vanish, MetalAura, MetalHex]),
					new CreatureKitPhase(0, [Vanish, BoneAura, BladeDance, BoneHex]) { BelowHealthPercent = 79 },
					new CreatureKitPhase(0, [Vanish, JadeAura, MortalAffliction, BladeDance, JadeHex]) { BelowHealthPercent = 64 },
					new CreatureKitPhase(0, [Vanish, BloodAura, MortalAffliction, DevouringPact, BladeDance, BloodHex]) { BelowHealthPercent = 48 },
					new CreatureKitPhase(0, [Vanish, FireAura, MortalAffliction, DevouringPact, BladeDance, FireHex]) { BelowHealthPercent = 34 }
				],
				Script = new BossScript(15, [], new BossWave([BoneGolem, BoneGolem], [new(337.9f, 194.2f, 114.0f), new(336.6f, 194.2f, 98.5f)], false, 53.1, 80, 14) { LifetimeSeconds = 34.5 })
					{ Doors = new BossDoors(MazeDoor, MazeDoor, MazeDoor) }
			},
			[Mirage] = new(true, true, 0, [MirageHex]) { Wears = new ArrivalBuff(4699228, 12000) { Shields = true }, StatesAbsorbed = true },
			// Self Destruct: what is still standing 34.25 s after it came takes the room with it.
			[BoneGolem] = new(false, false, 0, [CorruptedClaws, NowhereToRun])
			{
				Wears = new ArrivalBuff(4878145, 3425),
				Aura = new CreatureCastAttack(66765, 4923428, 0f, 0, 0) { Area = 100f, Damage = 4475, School = DamageSchool.Fire, IntervalSeconds = 1000, FirstSeconds = 34.25 }
			}
		}];

		// The one spot of the floor all eight of his captured channels name.
		private static Vector3 DaisFloor => new(104.421196f, 185.29958f, 105.67961f);

		private static CreatureCastAttack Meteor(uint action, uint spell)
		{
			return new CreatureCastAttack(action, spell, 100f, 550, 25) { Damage = 0, IntervalSeconds = 31, FirstSeconds = 16, ChannelPulse = MeteorFall };
		}

		private static CreatureCastAttack StormMark(uint action)
		{
			return new CreatureCastAttack(action, 4842726, 0f, 0, 0) { OnSelf = true, Damage = 0, IntervalSeconds = 20.5, FirstSeconds = 26.9 };
		}

		private static CreatureCastAttack Storm(uint action, uint spell)
		{
			return new CreatureCastAttack(action, spell, 0f, 400, 0) { OnSelf = true, Damage = 0, IntervalSeconds = 20.5, FirstSeconds = 27 };
		}

		private static CreatureKit Symbol(uint wears)
		{
			return new CreatureKit(true, true, 0, []) { Untouchable = true, Wears = new ArrivalBuff(wears, 3000) };
		}

		private static CreatureCastAttack Channel(uint spell)
		{
			return new CreatureCastAttack(230510, spell, 200f, 5000, 0) { OnSelf = true, AtSpot = DaisFloor, WhileShielded = true, Damage = 0, MaxCasts = 1 };
		}

		private static CreatureCastAttack Hurts(uint spell, uint hit, int damage, DamageSchool school)
		{
			return Channel(spell) with { ChannelPulse = new CreatureCastAttack(230510, hit, 0f, 0, 0) { Area = 100f, Damage = damage, School = school, IntervalSeconds = 2 } };
		}

		private static CreatureCastAttack Leaves(uint spell, double every, int? pulses, CastDebuff effect)
		{
			return Channel(spell) with { ChannelPulse = new CreatureCastAttack(230510, effect.Stages[0], 0f, 0, 0) { Area = 100f, Damage = 0, IntervalSeconds = every, MaxCasts = pulses, Debuff = effect } };
		}

		private static CreatureCastAttack Aura(uint spell)
		{
			return new CreatureCastAttack(230513, spell, 20f, 300, 0) { OnSelf = true, Damage = 0, MaxCasts = 1, BuffCentiseconds = 36000 };
		}

		private static CreatureCastAttack AuraHex(uint spell, int damage, DamageSchool school)
		{
			return new CreatureCastAttack(230513, spell, 500f, 150, HexRecast) { Damage = damage, School = school, IntervalSeconds = 1.5 };
		}
	}
}
