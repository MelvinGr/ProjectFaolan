using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Faolan.Core.Enums;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     One ability a creature casts at its target: a <c>Magic:Attack</c> begin, then the complete and the damage
	///     once the cast time has run.
	/// </summary>
	/// <param name="ActionId">
	///     The record's bcc_action_id, the cast animation. Every captured humanoid caster uses 52738 and every captured
	///     creature 66765.
	/// </param>
	/// <param name="SpellBaseId">The ability the cast and its health record name.</param>
	/// <param name="Range">How far it casts from, in world units: the spell's own <c>Range</c>.</param>
	/// <param name="ActivationCentiseconds">The cast time, begin to complete: the spell's <c>CastTime</c>, in centiseconds.</param>
	/// <param name="RecastSeconds">The spell's own recast, counted from the complete.</param>
	/// <param name="Lead">The tail's lead word (<c>BehaviorAnimations.NpcMagicAttack</c>): 45 on every captured NPC cast.</param>
	public sealed record CreatureCastAttack(uint ActionId, uint SpellBaseId, float Range, ushort ActivationCentiseconds, double RecastSeconds, uint Lead = 45)
	{
		public double CastSeconds => ActivationCentiseconds / 100.0;

		/// <summary>
		///     From one begin to the earliest next begin of the same spell: the measured <see cref="IntervalSeconds" />
		///     when the capture gives one, else the cast time, then the recast.
		/// </summary>
		public double CycleSeconds => IntervalSeconds ?? CastSeconds + RecastSeconds;

		/// <summary>
		///     Cast on the caster itself rather than at its target: the begin and complete name the caster, and it needs
		///     no range to the target. A tactic, a heal, a summon, or with <see cref="Area" /> a burst round the caster.
		/// </summary>
		public bool OnSelf { get; init; }

		/// <summary>
		///     The radius the hit lands in, in world units: every living player within it takes <see cref="Damage" />.
		///     0 for a hit on the target alone. Centred on <see cref="AreaCenter" /> when set, else the caster for a cast
		///     <see cref="OnSelf" />, else the target.
		/// </summary>
		public float Area { get; init; }

		/// <summary>A fixed point the area is centred on, for a cast aimed at a spot of the room rather than at anyone.</summary>
		public Vector3? AreaCenter { get; init; }

		/// <summary>The spell the health record names, when the hit is the cast's effect spell rather than the cast itself.</summary>
		public uint? HitSpellId { get; init; }

		/// <summary>
		///     The health one hit takes, in display units: the median the captures show landing on a level 80 player.
		///     0 for a cast that deals none. Null keeps the melee-scaled interim the captured creature casts use.
		/// </summary>
		public int? Damage { get; init; }

		/// <summary>The school the health record states.</summary>
		public DamageSchool School { get; init; } = DamageSchool.Generic;

		/// <summary>The measured median between two begins of this spell by one caster, when it differs from cast plus recast.</summary>
		public double? IntervalSeconds { get; init; }

		/// <summary>How long after the pull its first begin comes: the cooldown it starts a fight on.</summary>
		public double FirstSeconds { get; init; }

		/// <summary>
		///     How many times one life casts it, when retail stops: an opener cast once, or a pair at the start of a fight
		///     that never comes back. Null for a cast that repeats for as long as the fight lasts.
		/// </summary>
		public int? MaxCasts { get; init; }
	}

	/// <summary>
	///     The minions a creature calls up the first time it engages a player.
	/// </summary>
	/// <param name="TemplateId">The minions' type; they exist only as summons and have no placement.</param>
	/// <param name="Count">How many come.</param>
	/// <param name="Distance">How far from the summoner they appear, in world units.</param>
	public sealed record CreatureSummon(uint TemplateId, int Count, float Distance);

	/// <summary>
	///     What a creature type does in a fight that its stat core and equipment do not say.
	/// </summary>
	/// <param name="Rooted">It never moves: no chase, no wander, no walk home. It fights from its spawn.</param>
	/// <param name="StandOff">
	///     A pure caster: it holds at cast range and never swings. Without it a kit's casts mix with melee: the creature
	///     closes to contact, and casts whenever one is ready and the target is in its range.
	/// </param>
	/// <param name="CastGapSeconds">The least time between two cast begins of any spell, on top of each spell's own cycle.</param>
	/// <param name="Casts">Its abilities. The one longest overdue is cast first.</param>
	/// <param name="Summon">The minions it calls on engaging, or null.</param>
	public sealed record CreatureKit(bool Rooted, bool StandOff, double CastGapSeconds, IReadOnlyList<CreatureCastAttack> Casts, CreatureSummon? Summon = null)
	{
		/// <summary>How far its longest-reaching cast at a target goes, or 0 for a kit with none.</summary>
		public float CastRange => Casts.Where(c => !c.OnSelf).Select(c => c.Range).DefaultIfEmpty(0f).Max();

		/// <summary>The raid boss's script - its lines and add waves - or null for every other creature.</summary>
		public BossScript? Script { get; init; }
	}

	/// <summary>
	///     The creature kits read off retail captures, by NPC template id.
	/// </summary>
	/// <remarks>
	///     Nothing the importer harvests carries these. A rooted creature is one no capture ever moved. A cast attack is
	///     the <c>Magic:Attack</c> record pair from an NPC handle, the template resolved from the handle's most recent
	///     spawn. A summon is the spawn that lands in the same frame as the creature's first lock on a player. Range,
	///     cast time and recast are the spell's own catalog values (<c>CreatureCasterTests</c> holds them to the
	///     shipped <c>Spells</c> rows); only which creature casts what, with which animation, comes from the wire.
	///     <para>
	///         Every NPC <c>Magic:Attack</c> in the four captures is here except the ones that are not a hit: the
	///         Mercenary of Acheron, Poacher, Scavenger Lackey and Seasoned Trapper self-auras (a 20 s buff whose
	///         pulses name a second spell), the Bat Demon's Knockback, the Ape King's Repenting (a damage over time)
	///         and Saddur's Rooted (a hold).
	///     </para>
	/// </remarks>
	public static class CreatureKits
	{
		/// <summary>The cast animation every captured humanoid NPC cast carries (19 handles, nine types).</summary>
		public const uint HumanoidCastAction = 52738;

		/// <summary>The cast animation the captured creature casters carry: the Flesheater and the Bat Demon.</summary>
		public const uint CreatureCastAction = 66765;

		/// <summary>
		///     The Flesheater's Poison Spit (3187858: range 20, cast 2.5 s, recast 4 s) [V1: 5-10 Bearshaman
		///     frames 49249/49335]. Retail's begins are a median 7.2 s apart over 30 casts.
		/// </summary>
		public static readonly CreatureCastAttack PoisonSpit = new(CreatureCastAction, 3187858, 20f, 250, 4.0);

		/// <summary>Flamestrike (3150386: range 17, cast 2.5 s, no recast).</summary>
		public static readonly CreatureCastAttack Flamestrike = new(HumanoidCastAction, 3150386, 17f, 250, 0);

		/// <summary>Flameburst (3150402: range 17, cast 1 s, recast 6 s).</summary>
		public static readonly CreatureCastAttack Flameburst = new(HumanoidCastAction, 3150402, 17f, 100, 6.0);

		/// <summary>Lightning Strike (3155409: range 25, cast 2.5 s, no recast).</summary>
		public static readonly CreatureCastAttack LightningStrike = new(HumanoidCastAction, 3155409, 25f, 250, 0);

		/// <summary>Vital Shock (4063233: range 17, cast 2.5 s, no recast).</summary>
		public static readonly CreatureCastAttack VitalShock = new(HumanoidCastAction, 4063233, 17f, 250, 0);

		/// <summary>Rebuke (3155706: range 17, cast 2.5 s, no recast).</summary>
		public static readonly CreatureCastAttack Rebuke = new(HumanoidCastAction, 3155706, 17f, 250, 0);

		/// <summary>Smite (3155709: range 17, cast 2.5 s, recast 6 s).</summary>
		public static readonly CreatureCastAttack Smite = new(HumanoidCastAction, 3155709, 17f, 250, 6.0);

		/// <summary>Frost Spike (208646: range 17, cast 2.5 s, recast 4 s).</summary>
		public static readonly CreatureCastAttack FrostSpike = new(HumanoidCastAction, 208646, 17f, 250, 4.0);

		/// <summary>Electrocute (208694: range 17, cast 1.5 s, recast 4 s).</summary>
		public static readonly CreatureCastAttack Electrocute = new(HumanoidCastAction, 208694, 17f, 150, 4.0);

		/// <summary>
		///     Two Lesser Feeders (template 13921), about 15 units off, the moment a Flesheater locks onto a player. All
		///     20 captured Lesser Feeder spawns are these summons; the pairs land 14-16 units from their Flesheater and
		///     swing at once.
		/// </summary>
		public static readonly CreatureSummon LesserFeeders = new(13921, 2, 15f);

		/// <summary>
		///     A mixed caster's least gap between casts. The Head Poacher, the one mixed caster captured casting more than
		///     twice, begins an Electrocute a median 9.1 s after the last and swings in between (20 swings, 3 casts);
		///     Electrocute's own cycle is 5.5 s. [V0: the shamans' cadence is not measured, two to three casts each.]
		/// </summary>
		public const double MixedCastGapSeconds = 9.0;

		/// <summary>
		///     The Flesheater: rooted at its spawn (no move record for any Flesheater handle in the corpus, only the
		///     StopIIR at its spawn), spitting poison, calling two Lesser Feeders. The three templates share the race,
		///     model and super family; 9503 is the one captured fighting.
		/// </summary>
		private static readonly CreatureKit Flesheater = new(true, true, 0, [PoisonSpit], LesserFeeders);

		/// <summary>
		///     The fire casters: Darkwitch of Acheron, Slave of Acheron (9320) and Bat Pict Shaman Apprentice. All three
		///     chain Flamestrike back to back (begins a median 2.5 s apart, its cast time) with a Flameburst between, and
		///     none was captured swinging.
		/// </summary>
		private static readonly CreatureKit FireCaster = new(false, true, 0, [Flameburst, Flamestrike]);

		// Chamber of Lost Dreams (map 6427). Every value below is read off one level 80 raid capture, 24 players: the
		// cast's spell, animation and cast time from its Magic:Attack begin, OnSelf where the begin names the caster,
		// IntervalSeconds the median between one caster's begins of the spell, FirstSeconds the earliest begin after the
		// pull, Damage the median health record on a player (x100 wire / 100), and the area from how many players one
		// cast's records name in the same second against the spell's AreaRadius. Range, cast time and recast are the
		// spell rows' own (CreatureCasterTests holds them). [V2: a level 80 conqueror raid capture, map 6427.]

		/// <summary>Saddur's Slaver's Backhand (4857482): 8 begins 26.7 s apart, from 15 s in; no health record names it.</summary>
		public static readonly CreatureCastAttack SlaversBackhand = new(HumanoidCastAction, 4857482, 40f, 250, 10.0)
			{ Damage = 0, IntervalSeconds = 26.7, FirstSeconds = 15.0 };

		/// <summary>
		///     Saddur's Hopeless Reality (4857486, AreaRadius 30): a cast on himself, 89.6 s apart from 70 s in, whose
		///     Hopeless Reality Ruin (4857485) lands on up to 17 players at once for a median 676.
		/// </summary>
		public static readonly CreatureCastAttack HopelessReality = new(HumanoidCastAction, 4857486, 0f, 200, 0)
			{ OnSelf = true, Area = 30f, HitSpellId = 4857485, Damage = 676, School = DamageSchool.Crushing, IntervalSeconds = 89.6, FirstSeconds = 70.0 };

		/// <summary>Strom's Skullsplitter (4758277): 70 begins 6.7 s apart, from 3 s in, a median 3,645 on the tank.</summary>
		public static readonly CreatureCastAttack Skullsplitter = new(HumanoidCastAction, 4758277, 5f, 100, 5.0)
			{ Damage = 3645, School = DamageSchool.Slashing, IntervalSeconds = 6.7, FirstSeconds = 3.0 };

		/// <summary>Strom's Kneebreaker (4758276): 30 begins 17.5 s apart, from 2 s in, a median 3,495.</summary>
		public static readonly CreatureCastAttack Kneebreaker = new(HumanoidCastAction, 4758276, 5f, 100, 15.0)
			{ Damage = 3495, School = DamageSchool.Slashing, IntervalSeconds = 17.5, FirstSeconds = 2.0 };

		/// <summary>Strom's Tactic: Defense (4857488), the first of his three tactics: at the pull, then about every 85 s.</summary>
		public static readonly CreatureCastAttack TacticDefense = new(HumanoidCastAction, 4857488, 0f, 200, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 84.9, FirstSeconds = 0.0 };

		/// <summary>Strom's Tactic: Provoke (4857489): 28 s after Defense, then about every 89 s.</summary>
		public static readonly CreatureCastAttack TacticProvoke = new(HumanoidCastAction, 4857489, 0f, 200, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 89.0, FirstSeconds = 28.0 };

		/// <summary>Strom's Tactic: Frenzy (4857490): about a minute in, then about every 83 s.</summary>
		public static readonly CreatureCastAttack TacticFrenzy = new(HumanoidCastAction, 4857490, 0f, 200, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 83.4, FirstSeconds = 60.0 };

		/// <summary>Mithrelle's Summon Worms (4857498): at the pull and every 51.5 s, three seconds before her Chill Crawlers come.</summary>
		public static readonly CreatureCastAttack SummonWorms = new(HumanoidCastAction, 4857498, 10f, 300, 30.0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 51.5, FirstSeconds = 0.0 };

		/// <summary>Mithrelle's Hypothermic Touch (4857497): chained, 5.2 s apart, from 3 s in, a median 1,873 cold.</summary>
		public static readonly CreatureCastAttack HypothermicTouch = new(HumanoidCastAction, 4857497, 500f, 520, 0)
			{ Damage = 1873, School = DamageSchool.Cold, FirstSeconds = 3.0 };

		/// <summary>
		///     Mithrelle's Ice Storm (4887784, AreaRadius 40): a 15.5 s cast every 51.4 s from 35 s in, aimed at a marker
		///     she puts down at (814, 150, 683); its Ice Storm (4887783) lands a median 4,837 cold on those who stayed in it.
		/// </summary>
		public static readonly CreatureCastAttack IceStorm = new(HumanoidCastAction, 4887784, 100f, 1550, 0)
		{
			OnSelf = true, Area = 40f, AreaCenter = new Vector3(814f, 150f, 683f), HitSpellId = 4887783, Damage = 4837, School = DamageSchool.Cold,
			IntervalSeconds = 51.4, FirstSeconds = 35.0
		};

		/// <summary>Lu Zhi's Justice of Yun (4857534): chained, 3 s apart, a median 5,737 holy.</summary>
		public static readonly CreatureCastAttack JusticeOfYun = new(HumanoidCastAction, 4857534, 10f, 300, 0)
			{ Damage = 5737, School = DamageSchool.Holy, FirstSeconds = 1.8 };

		/// <summary>Lu Zhi's Watchful Eye of Yun (4857536), a buff on himself: at the pull, then about every 28 s.</summary>
		public static readonly CreatureCastAttack WatchfulEyeOfYun = new(HumanoidCastAction, 4857536, 10f, 100, 20.0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 28.0, FirstSeconds = 0.7 };

		/// <summary>Lu Zhi's Generosity of Yun (4857535), on himself: from 33 s in, about every 23 s.</summary>
		public static readonly CreatureCastAttack GenerosityOfYun = new(HumanoidCastAction, 4857535, 10f, 300, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 22.8, FirstSeconds = 33.0 };

		/// <summary>Lu Zhi's Dreams of Yun (4885346), at a player: from 71 s in, 48 s apart; no health record names it.</summary>
		public static readonly CreatureCastAttack DreamsOfYun = new(HumanoidCastAction, 4885346, 20f, 200, 45.0)
			{ Damage = 0, IntervalSeconds = 48.1, FirstSeconds = 71.0 };

		/// <summary>
		///     The Entity's Wrath of the Entity (4924388, AreaRadius 10): at a player, 5 s apart from 21 s in; its effect
		///     (4924387) lands on up to 18 players round that player for a median 924 fire.
		/// </summary>
		public static readonly CreatureCastAttack WrathOfTheEntity = new(HumanoidCastAction, 4924388, 100f, 300, 0)
			{ Area = 10f, HitSpellId = 4924387, Damage = 924, School = DamageSchool.Fire, IntervalSeconds = 5.0, FirstSeconds = 20.8 };

		/// <summary>The Entity's Projecting Image (4922882), on itself: from 17 s in, about every 67 s.</summary>
		public static readonly CreatureCastAttack ProjectingImage = new(HumanoidCastAction, 4922882, 0f, 300, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 66.7, FirstSeconds = 16.8 };

		/// <summary>The Entity's Acquiring Targets (4925285), on itself: from 38 s in, about every 57 s.</summary>
		public static readonly CreatureCastAttack AcquiringTargets = new(HumanoidCastAction, 4925285, 10f, 300, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 56.7, FirstSeconds = 37.9 };

		/// <summary>The Entity's Photon Beam (4924304), a 15.5 s cast on itself: from 41 s in, about every 56 s.</summary>
		public static readonly CreatureCastAttack EntityPhotonBeam = new(HumanoidCastAction, 4924304, 100f, 1550, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 55.8, FirstSeconds = 40.9 };

		/// <summary>
		///     The Apotheosis of Yag's Knockout Cleave (4923790, range 7): on itself, 11.5 s apart from 13 s in; its cleave
		///     (4923793) lands on up to 12 players in front of it for a median 4,303.
		/// </summary>
		public static readonly CreatureCastAttack KnockoutCleave = new(HumanoidCastAction, 4923790, 7f, 305, 7.0)
			{ OnSelf = true, Area = 7f, HitSpellId = 4923793, Damage = 4303, School = DamageSchool.Slashing, IntervalSeconds = 11.5, FirstSeconds = 13.3 };

		/// <summary>The Apotheosis of Yag's Total Knockout (4923795, range 4): on itself, 10 s apart from 10 s in; 457 on up to 11 (4923828).</summary>
		public static readonly CreatureCastAttack TotalKnockout = new(HumanoidCastAction, 4923795, 4f, 405, 5.0)
			{ OnSelf = true, Area = 4f, HitSpellId = 4923828, Damage = 457, School = DamageSchool.Slashing, IntervalSeconds = 10.1, FirstSeconds = 10.3 };

		/// <summary>The Xenomaster of Yag's Vaporize (4924222): at a player, 5.8 s apart from 16 s in, a median 3,862 fire.</summary>
		public static readonly CreatureCastAttack Vaporize = new(HumanoidCastAction, 4924222, 15f, 200, 3.0)
			{ Damage = 3862, School = DamageSchool.Fire, IntervalSeconds = 5.8, FirstSeconds = 15.7 };

		/// <summary>
		///     The Xenomaster of Yag's Silence of the Void (4926285, AreaRadius 20): on itself, 13 s apart from 17 s in; its
		///     effect (4924249) lands on up to 16 players for a median 2,680 cold.
		/// </summary>
		public static readonly CreatureCastAttack SilenceOfTheVoid = new(HumanoidCastAction, 4926285, 0f, 200, 10.0)
			{ OnSelf = true, Area = 20f, HitSpellId = 4924249, Damage = 2680, School = DamageSchool.Cold, IntervalSeconds = 13.0, FirstSeconds = 16.7 };

		/// <summary>
		///     The Vivifier of Yag's Holy Radiance (4924712, AreaRadius 10): on itself, 14 s apart from 12 s in; its effect
		///     (4924713) lands on up to 21 players for a median 4,605 holy.
		/// </summary>
		public static readonly CreatureCastAttack HolyRadiance = new(HumanoidCastAction, 4924712, 16f, 280, 10.0)
			{ OnSelf = true, Area = 10f, HitSpellId = 4924713, Damage = 4605, School = DamageSchool.Holy, IntervalSeconds = 14.0, FirstSeconds = 11.6 };

		/// <summary>The Vivifier of Yag's Aid of Yag (4924717), on itself: 25 s apart from 9 s in.</summary>
		public static readonly CreatureCastAttack AidOfYag = new(HumanoidCastAction, 4924717, 18f, 400, 20.0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 24.8, FirstSeconds = 9.0 };

		/// <summary>
		///     The Summoned Chill Crawler's Predatory Torment (4857503), the creature cast animation's sibling 66779: once
		///     each, as it comes up beside a player; a 60 s bleed whose ticks are a median 275 piercing. Only the first
		///     tick is dealt here.
		/// </summary>
		public static readonly CreatureCastAttack PredatoryTorment = new(66779, 4857503, 5f, 0, 0)
			{ Damage = 275, School = DamageSchool.Piercing, IntervalSeconds = 60.0 };

		/// <summary>
		///     The Black Dragon's opening Funeral Flames (4989739: cast 7 s, AreaRadius 25), on the creature cast's
		///     sibling animation 66779: once, 2 s after it appears [V2: the Tarantia world boss capture, frame 46660].
		///     Its effect (5028461) lands on everyone round it for a median 1,911 fire.
		/// </summary>
		public static readonly CreatureCastAttack FuneralFlamesOpener = new(66779, 4989739, 30f, 700, 30.0)
			{ OnSelf = true, Area = 25f, HitSpellId = 5028461, Damage = 1911, School = DamageSchool.Fire, FirstSeconds = 2.0, MaxCasts = 1 };

		/// <summary>
		///     The Black Dragon's Funeral Flames, after the opener: 15 more begins 42.8 s apart from 56 s in, each a
		///     median 1,911 fire on up to 14 players.
		/// </summary>
		public static readonly CreatureCastAttack FuneralFlames = new(CreatureCastAction, 4989739, 30f, 700, 30.0)
			{ OnSelf = true, Area = 25f, HitSpellId = 5028461, Damage = 1911, School = DamageSchool.Fire, IntervalSeconds = 42.8, FirstSeconds = 56.2 };

		/// <summary>
		///     The Black Dragon's Dark Flames (4989735: cast 3 s, AreaRadius 25): 16 begins 42.8 s apart from 36 s in; its
		///     effect (4989737) lands on up to 25 players round it for a median 3,175 fire.
		/// </summary>
		public static readonly CreatureCastAttack DarkFlames = new(CreatureCastAction, 4989735, 30f, 300, 30.0)
			{ OnSelf = true, Area = 25f, HitSpellId = 4989737, Damage = 3175, School = DamageSchool.Fire, IntervalSeconds = 42.8, FirstSeconds = 36.2 };

		/// <summary>
		///     The Black Dragon's Shockwave (4990160: cast 2.4 s, AreaRadius 40): 11 begins 63.9 s apart from 46 s in;
		///     its effect (4990161) lands on up to 16 players for a median 1,251 crushing. The 4 s effect (5028450) it
		///     also leaves on two of them is not applied.
		/// </summary>
		public static readonly CreatureCastAttack Shockwave = new(CreatureCastAction, 4990160, 30f, 240, 60.0)
			{ OnSelf = true, Area = 40f, HitSpellId = 4990161, Damage = 1251, School = DamageSchool.Crushing, IntervalSeconds = 63.9, FirstSeconds = 46.5 };

		/// <summary>
		///     The Black Dragon's Fireball (4989744: range 45, cast 4.2 s): a pair 5.1 s apart, 17 s after it appears and
		///     never again; the two hits were 7,050 and 4,491 fire.
		/// </summary>
		public static readonly CreatureCastAttack Fireball = new(CreatureCastAction, 4989744, 45f, 420, 0)
			{ Damage = 5771, School = DamageSchool.Fire, IntervalSeconds = 5.1, FirstSeconds = 17.1, MaxCasts = 2 };

		/// <summary>The Chill Crawlers' spots: four come with each Summon Worms, one at each.</summary>
		private static readonly Vector3[] ChillCrawlerSpots =
			[new(780f, 149f, 697f), new(800f, 148f, 688f), new(797f, 149f, 670f), new(776f, 149f, 672f)];

		/// <summary>The three spots a Yag wave appears at, in the order the waves take them.</summary>
		private static readonly Vector3[] YagSpots = [new(811f, 267f, 246f), new(795f, 267f, 193f), new(820f, 276f, 177f)];

		/// <summary>Saddur: melee and two casts; "{stock_121}" on the pull.</summary>
		private static readonly CreatureKit Saddur = new(false, false, 0, [HopelessReality, SlaversBackhand]) { Script = new BossScript(21, []) };

		/// <summary>
		///     Strom: melee, two strikes and three tactics; "{stock_120}" on the pull, "{stock_124}" 98 s in (the one fight
		///     captured that long).
		/// </summary>
		private static readonly CreatureKit Strom = new(false, false, 0, [TacticDefense, TacticProvoke, TacticFrenzy, Kneebreaker, Skullsplitter])
			{ Script = new BossScript(20, [new BossLine(24, 98.0)]) };

		/// <summary>
		///     Mithrelle: a caster that never swings; "{stock_118}" on the pull. Four Summoned Chill Crawlers (21034) come
		///     3 s after each Summon Worms, 51.5 s apart. Lu Zhi (20933) appears at (836.1, 148.6, 526.7) in the frame
		///     after her death, and is never in the room before it.
		/// </summary>
		private static readonly CreatureKit Mithrelle = new(false, true, 0, [SummonWorms, IceStorm, HypothermicTouch])
		{
			Script = new BossScript(18, [], new BossWave([21034, 21034, 21034, 21034], ChillCrawlerSpots, false, 3.0, 51.5),
				DeathSpawn: new BossDeathSpawn(20933, new Vector3(836.1f, 148.6f, 526.7f), new Quaternion(0.0343f, -0.0254f, -0.0266f, 0.9987f)))
		};

		/// <summary>
		///     Lu Zhi: "{stock_122}" on the pull. Never captured swinging: Justice of Yun is cast back to back from contact
		///     (range 10), which leaves no gap for a swing.
		/// </summary>
		private static readonly CreatureKit LuZhi = new(false, false, 0, [WatchfulEyeOfYun, GenerosityOfYun, DreamsOfYun, JusticeOfYun])
			{ Script = new BossScript(22, []) };

		/// <summary>
		///     The Entity: a caster that never moves or swings; "{stock_123}" on the pull. An Apotheosis, a Xenomaster and a
		///     Vivifier of Yag come 1 s in and every 124.5 s, each wave at the next of three spots, with "{stock_127}";
		///     "{stock_129}" when the raid is beaten. Its second phase (the Mental Projections, the Photon Beam pair) is
		///     not scripted.
		/// </summary>
		private static readonly CreatureKit Entity = new(true, true, 0, [ProjectingImage, AcquiringTargets, EntityPhotonBeam, WrathOfTheEntity])
			{ Script = new BossScript(23, [], new BossWave([21042, 21043, 21044], YagSpots, true, 1.0, 124.5, 27), 29) };

		/// <summary>
		///     The Black Dragon, the Tarantia Noble District world boss: it fights where it lands, swinging at whoever is
		///     on it and casting its flames round itself (<see cref="WorldBossEvents.BlackDragon" />).
		/// </summary>
		private static readonly CreatureKit BlackDragon = new(true, false, 0, [FuneralFlamesOpener, Fireball, DarkFlames, Shockwave, FuneralFlames]);

		/// <summary>Every cast attack in the catalog, for the test that holds them to the spell rows.</summary>
		public static IReadOnlyList<CreatureCastAttack> AllCasts { get; } =
		[
			PoisonSpit, Flamestrike, Flameburst, LightningStrike, VitalShock, Rebuke, Smite, FrostSpike, Electrocute,
			SlaversBackhand, HopelessReality, Skullsplitter, Kneebreaker, TacticDefense, TacticProvoke, TacticFrenzy, SummonWorms,
			HypothermicTouch, IceStorm, JusticeOfYun, WatchfulEyeOfYun, GenerosityOfYun, DreamsOfYun, WrathOfTheEntity, ProjectingImage,
			AcquiringTargets, EntityPhotonBeam, KnockoutCleave, TotalKnockout, Vaporize, SilenceOfTheVoid, HolyRadiance, AidOfYag,
			PredatoryTorment, FuneralFlamesOpener, FuneralFlames, DarkFlames, Shockwave, Fireball
		];

		private static readonly Dictionary<uint, CreatureKit> ByTemplate = new()
		{
			[9503] = Flesheater,
			[14688] = Flesheater,
			[15097] = Flesheater,
			[14400] = FireCaster, // Darkwitch of Acheron: 15 casts on 3 handles
			[9320] = FireCaster, // Slave of Acheron: 16 casts on 5 handles
			[14390] = FireCaster, // Bat Pict Shaman Apprentice: 16 casts on 3 handles
			// Heretic of Acheron: 8 Lightning Strike and 3 Vital Shock on 2 handles, back to back, no swing.
			[14399] = new(false, true, 0, [LightningStrike, VitalShock]),
			// Panther Pict Shaman: Rebuke and Smite, with 4 swings.
			[8381] = new(false, false, MixedCastGapSeconds, [Smite, Rebuke]),
			// Bat Pict Shaman: one Frost Spike, with 4 swings.
			[14051] = new(false, false, MixedCastGapSeconds, [FrostSpike]),
			// Head Poacher: 3 Electrocutes and 20 swings.
			[4887] = new(false, false, MixedCastGapSeconds, [Electrocute]),
			[20930] = Saddur,
			[20931] = Strom,
			[20929] = Mithrelle,
			[20933] = LuZhi,
			[20915] = Entity,
			[21042] = new(false, false, 0, [TotalKnockout, KnockoutCleave]), // Apotheosis of Yag: melee and two cleaves
			[21043] = new(false, false, 0, [SilenceOfTheVoid, Vaporize]), // Xenomaster of Yag: melee, a bolt and a nova
			[21044] = new(false, false, 0, [AidOfYag, HolyRadiance]), // Vivifier of Yag: melee and a holy burst
			[21034] = new(false, false, 0, [PredatoryTorment]), // Summoned Chill Crawler
			[21508] = BlackDragon
		};

		/// <summary>
		///     The types that exist only as a kit's summons. A stored placement of one is a capture of the summon, not a
		///     creature standing in the world, and the zone load skips it.
		/// </summary>
		/// <remarks>
		///     That is a kit's minions, a boss's wave adds, and the boss a boss's death brings in: none of them stands
		///     in the room until its fight puts it there.
		/// </remarks>
		public static IEnumerable<uint> SummonedTemplateIds => ByTemplate.Values
			.SelectMany(k => new[] { k.Summon?.TemplateId, k.Script?.DeathSpawn?.TemplateId }
				.Concat(k.Script?.Wave?.TemplateIds.Select(t => (uint?)t) ?? []))
			.OfType<uint>()
			.Distinct();

		/// <summary>The kit for a template, or null for a creature with nothing beyond its stat core.</summary>
		public static CreatureKit? For(uint templateId)
		{
			return ByTemplate.GetValueOrDefault(templateId);
		}
	}
}
