using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Faolan.Core.Enums;
using Faolan.Core.Progression;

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
	/// <param name="Lead">
	///     The tail's lead word (<c>BehaviorAnimations.NpcMagicAttack</c>), read off each cast's captured begin: 45 on
	///     most NPC casts, 0 on the Avatar's and on the Chamber's buffs and summons (Generosity of Yun, Projecting Image,
	///     Aid of Yag). [V0: what it encodes is not decoded.]
	/// </param>
	public sealed record CreatureCastAttack(uint ActionId, uint SpellBaseId, float Range, ushort ActivationCentiseconds, double RecastSeconds, uint Lead = 45)
	{
		public double CastSeconds => ActivationCentiseconds / 100.0;

		/// <summary>
		///     From one begin to the earliest next begin of the same spell: the measured <see cref="IntervalSeconds" />
		///     when the capture gives one, else the cast time, then the recast.
		/// </summary>
		public double CycleSeconds => IntervalSeconds ?? CastSeconds + RecastSeconds;

		/// <summary>
		///     The animation a cast opens on, in place of <see cref="ActionId" />: its first begin of a fight, and a begin
		///     that comes more than <see cref="FreshAfterSeconds" /> after its last one. Null for a cast that always
		///     carries <see cref="ActionId" />.
		/// </summary>
		public uint? FreshActionId { get; init; }

		/// <summary>The line of its <see cref="BossScript" />'s voice the caster speaks as the cast completes, or null.</summary>
		public byte? Line { get; init; }

		/// <summary>The gap since its last begin past which a cast opens on <see cref="FreshActionId" /> again.</summary>
		public double FreshAfterSeconds { get; init; }

		/// <summary>The animation one begin carries: <see cref="FreshActionId" /> on a fresh begin, else <see cref="ActionId" />.</summary>
		/// <param name="castsMade">How many begins of it the caster has made this fight, this one not counted.</param>
		/// <param name="sinceLastBegin">Seconds since its last begin; ignored on the first.</param>
		public uint ActionFor(int castsMade, double sinceLastBegin)
		{
			return FreshActionId is { } fresh && (castsMade == 0 || sinceLastBegin > FreshAfterSeconds) ? fresh : ActionId;
		}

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

		/// <summary>
		///     A cast <see cref="OnSelf" /> whose effect lands on its target rather than round the caster: retail's begin
		///     names the caster, and what it sends - an orb, a pool, a void - comes down on the player it is fighting.
		///     Retail carries that effect on a creature of its own; here it is the one hit, on the target or the
		///     <see cref="Area" /> round it.
		/// </summary>
		public bool LandsOnTarget { get; init; }

		/// <summary>
		///     The spot on the ground the cast names in place of anyone. Set together with <see cref="OnSelf" />, since it
		///     needs no reach to a target; retail sends no complete for one.
		/// </summary>
		public Vector3? AtSpot { get; init; }

		/// <summary>An area round the caster that only reaches who stands behind it, away from the player it fights: a tail swipe.</summary>
		public bool Behind { get; init; }

		/// <summary>The spell the health record names, when the hit is the cast's effect spell rather than the cast itself.</summary>
		public uint? HitSpellId { get; init; }

		/// <summary>
		///     The health one hit takes, in display units: the median the captures show landing on a level 80 player.
		///     0 for a cast that deals none. Null keeps the melee-scaled interim the captured creature casts use.
		/// </summary>
		public int? Damage { get; init; }

		/// <summary>How long the buff it puts on its caster runs, for a cast that is one (<see cref="SelfBuff" />); 0 for any other.</summary>
		public uint BuffCentiseconds { get; init; }

		/// <summary>
		///     What that buff does to every living player round its holder while it runs, with no cast of its own: a hit each
		///     <see cref="IntervalSeconds" /> within <see cref="Area" />, counted from the landing. Null for a buff that does nothing.
		/// </summary>
		public CreatureCastAttack? BuffPulse { get; init; }

		/// <summary>The share of their full mana and stamina it takes from each player it lands on, in percent.</summary>
		/// <remarks>[V2: Malefic Leech, 105 hits on 6 players, each a tenth of that player's full pool.]</remarks>
		public int DrainPercent { get; init; }

		/// <summary>The school the health record states.</summary>
		public DamageSchool School { get; init; } = DamageSchool.Generic;

		/// <summary>The measured median between two begins of this spell by one caster, when it differs from cast plus recast.</summary>
		public double? IntervalSeconds { get; init; }

		/// <summary>How long after the pull its first begin comes: the cooldown it starts a fight on.</summary>
		public double FirstSeconds { get; init; }

		/// <summary>
		///     The health it waits for: its first begin comes once the caster is at or below this percent of its health,
		///     however long that takes. The value is the highest health the captured fights show at that begin. Null for
		///     a cast that opens on the clock.
		/// </summary>
		public double? BelowHealthPercent { get; init; }

		/// <summary>
		///     The health each of its casts waits for in turn, in percent, the first cast's first: a cast retail makes
		///     again at each of several thresholds. Each value is the highest health the captured fights show at that begin.
		///     Empty for a cast that waits on <see cref="BelowHealthPercent" /> alone.
		/// </summary>
		public IReadOnlyList<double> HealthSteps { get; init; } = [];

		/// <summary>
		///     The casts of the same creature that set this one going: each begin of one puts this cast on that delay,
		///     whatever was left of its own. Empty for a cast that runs on the fight's clock.
		/// </summary>
		/// <remarks>
		///     Such a cast has no opener unless it states <see cref="FirstSeconds" />, and after its begin it waits for the
		///     next one that sets it going unless it states <see cref="IntervalSeconds" />.
		/// </remarks>
		public IReadOnlyList<CastAfter> After { get; init; } = [];

		/// <summary>
		///     It goes out once at every living player within <see cref="Range" />, all in one instant, each with its own
		///     begin, complete and hit. For an instant cast only.
		/// </summary>
		public bool EachPlayer { get; init; }

		/// <summary>A cast with no interval, trigger, limit or health of its own: the one a caster fills its gaps with.</summary>
		public bool IsFiller => this is { IntervalSeconds: null, After.Count: 0, MaxCasts: null, BelowHealthPercent: null, HealthSteps.Count: 0 };

		/// <summary>The cooldown the cast starts a fight, or a later cast set, on.</summary>
		public double OpeningCooldown => After.Count > 0 && FirstSeconds <= 0 ? double.PositiveInfinity : FirstSeconds;

		/// <summary>The highest health its next begin may come at, in percent, after <paramref name="made" /> of them; null for any.</summary>
		public double? HealthGate(int made)
		{
			return made < HealthSteps.Count ? HealthSteps[made] : BelowHealthPercent;
		}

		/// <summary>
		///     How many times one life casts it, when retail stops: an opener cast once, or a pair at the start of a fight
		///     that never comes back. Null for a cast that repeats for as long as the fight lasts.
		/// </summary>
		public int? MaxCasts { get; init; }

		/// <summary>
		///     Casts that come in bursts: <see cref="BurstCount" /> of them <see cref="IntervalSeconds" /> apart, the
		///     next burst opening <see cref="BurstEverySeconds" /> after the last one opened. 0 for a cast that repeats
		///     evenly.
		/// </summary>
		public int BurstCount { get; init; }

		/// <summary>From the first cast of one burst to the first of the next; see <see cref="BurstCount" />.</summary>
		public double BurstEverySeconds { get; init; }

		/// <summary>The most players an aura lands on at once, nearest first; null for every player in its radius.</summary>
		public int? MaxTargets { get; init; }

		/// <summary>The creature the cast leaves behind when it lands, or null.</summary>
		public CastSummon? Summon { get; init; }

		/// <summary>What the cast leaves as it lands besides <see cref="Summon" />, for one that calls two types at once.</summary>
		public CastSummon? AlsoSummon { get; init; }

		/// <summary>The melee finisher the cast marks its target for, or null for a cast that is its own hit.</summary>
		public CastExecution? Execution { get; init; }

		/// <summary>
		///     What lands on every living player round the caster while this cast is channelled, with no cast of its own: the
		///     health record of <see cref="HitSpellId" /> each <see cref="IntervalSeconds" />, within <see cref="Area" />,
		///     counted from the begin; with no area it lands on the cast's target alone. Null for a cast that does nothing until it lands.
		/// </summary>
		public CreatureCastAttack? ChannelPulse { get; init; }

		/// <summary>
		///     The instant cast on itself a landed cast ends its caster's life with, or null: the rite the Caravan
		///     Raider's Hideout bosses give themselves up to. The kill is the player's it was fighting.
		/// </summary>
		public CreatureCastAttack? EndsWith { get; init; }

		/// <summary>
		///     How long the captured channels ran before they broke, for a channel that seldom runs its whole length: each
		///     cast is called off after one of these, drawn at random. Empty for a cast that runs to its end.
		/// </summary>
		public IReadOnlyList<double> BreaksAfterSeconds { get; init; } = [];

		/// <summary>The effect a landed cast leaves on each player it reaches, or null.</summary>
		public CastDebuff? Debuff { get; init; }

		/// <summary>Aimed at the boss this creature came in for, whoever it is fighting itself.</summary>
		public bool AtBoss { get; init; }

		/// <summary>It is aimed at a random living player within its range rather than at the one the caster is fighting.</summary>
		public bool AtRandomPlayer { get; init; }

		/// <summary>
		///     The spells one of which each cast is, drawn at random and none twice in a fight. Empty for a cast that is
		///     always its own spell.
		/// </summary>
		public IReadOnlyList<uint> Variants { get; init; } = [];

		/// <summary>
		///     The buff it puts on its caster takes every hit: until something ends it the caster loses no health, does not
		///     swing, and makes only the casts that are <see cref="WhileShielded" />.
		/// </summary>
		public bool Shields { get; init; }

		/// <summary>It is cast only while the caster's shield is up.</summary>
		public bool WhileShielded { get; init; }

		/// <summary>The share of its health a landed cast gives back to the boss the caster came in for, in percent.</summary>
		public double HealsBossPercent { get; init; }

		/// <summary>The cooldown the cast goes on after its <paramref name="made" />-th begin.</summary>
		public double CooldownAfter(int made)
		{
			if (After.Count > 0 && IntervalSeconds == null)
				return double.PositiveInfinity;

			return BurstCount > 0 && made % BurstCount == 0 ? BurstEverySeconds - (BurstCount - 1) * CycleSeconds : CycleSeconds;
		}
	}

	/// <summary>
	///     What sets a cast going (<see cref="CreatureCastAttack.After" />): its creature's cast of
	///     <paramref name="SpellBaseId" />.
	/// </summary>
	/// <param name="SpellBaseId">The spell whose begin sets it going.</param>
	/// <param name="Seconds">From that begin to this cast's.</param>
	/// <param name="Every">Only every this many begins of it do: 1 for each one.</param>
	public sealed record CastAfter(uint SpellBaseId, double Seconds, int Every = 1)
	{
		/// <summary>The begin of the spell that is the first to count: 2 for a cast an opener does not bring on.</summary>
		public int From { get; init; } = 1;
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
		public float CastRange => HoldRange ?? Casts.Where(c => !c.OnSelf).Select(c => c.Range).DefaultIfEmpty(0f).Max();

		/// <summary>
		///     How near a creature that never swings (<see cref="StandOff" />) goes to its target, when that is not its
		///     longest cast's range: one that walks up to its target to cast. Null for one that keeps its distance.
		/// </summary>
		public float? HoldRange { get; init; }

		/// <summary>Whether one of its casts, in any phase, leaves an effect of its own (<see cref="CreatureCastAttack.Debuff" />).</summary>
		public bool LeavesEffects => AllCasts.Any(c => c.Debuff != null);

		/// <summary>Whether one of its casts leaves <paramref name="spell" />.</summary>
		public bool Leaves(uint spell)
		{
			return AllCasts.Any(c => c.Debuff is { } debuff && (debuff.Stages.Contains(spell) || debuff.With.Contains(spell)));
		}

		private IEnumerable<CreatureCastAttack> AllCasts => Phases.Aggregate(Casts.AsEnumerable(), (all, phase) => all.Concat(phase.Casts));

		/// <summary>
		///     A timed cast that waited for a filler to land is due again a whole interval after it was due, not after it
		///     began, so its rounds do not slip, and it goes before a filler whenever both are ready. [V2: the Demigod of Acheron's rounds hold 31.5 s with a Hell Barbs before
		///     every timed cast.]
		/// </summary>
		public bool KeepsClock { get; init; }

		/// <summary>The cast time of its longest <see cref="CreatureCastAttack.IsFiller">filler</see>.</summary>
		public double LongestFillerSeconds => Casts.Concat(Phases.SelectMany(p => p.Casts))
			.Where(c => c.IsFiller)
			.Select(c => c.CastSeconds).DefaultIfEmpty(0).Max();

		/// <summary>What it does while it waits for a fight, or null for a creature that only stands or wanders.</summary>
		public IdleRoutine? Idle { get; init; }

		/// <summary>The <see cref="BehaviorId.BccAction" /> it plays as it respawns, the first behaviour of that life, or null for none.</summary>
		public uint? SpawnAction { get; init; }

		/// <summary>The raid boss's script - its lines and add waves - or null for every other creature.</summary>
		public BossScript? Script { get; init; }

		/// <summary>
		///     It goes half a second after its last cast lands, once every cast has reached its
		///     <see cref="CreatureCastAttack.MaxCasts" />: a creature that exists to make one hit, as The Whisperer's orbs.
		/// </summary>
		public bool SpentAfterCasts { get; init; }

		/// <summary>Nothing hurts it: it stands as behind a shield of its own (<see cref="WorldEntity.Shielded" />) with no buff to say so.</summary>
		public bool Untouchable { get; init; }

		/// <summary>Each spell its shield takes is stated with what the shield took of it. No other shielded creature states anything.</summary>
		public bool StatesAbsorbed { get; init; }

		/// <summary>The most any one hit takes from it, in display units, however hard it is struck; null for every other creature.</summary>
		public uint? MostPerHit { get; init; }

		/// <summary>The health one of its swings takes, in display units and after armour, when its level does not say it. Null for the level's own.</summary>
		public int? SwingDamage { get; init; }

		/// <summary>How hard it swings against another creature of its level, in percent and before armour: for one that comes in numbers.</summary>
		public int SwingPercent { get; init; } = 100;

		/// <summary>What its swings leave on the player they land on, or null.</summary>
		public SwingEffect? SwingLeaves { get; init; }

		/// <summary>Whoever strikes it is noted in <see cref="WorldEntity.Strikers" />, for the script that answers them.</summary>
		public bool NotesStrikers { get; init; }

		/// <summary>It follows its target from behind its shield, though it strikes no one, where any other creature stands still.</summary>
		public bool MovesShielded { get; init; }

		/// <summary>How far from its spawn it can be led when its fight takes it further than any other creature's <see cref="WorldState.NpcLeashRange" />.</summary>
		public float? Leash { get; init; }

		/// <summary>The buff it arrives with, stated by its spawn record.</summary>
		public ArrivalBuff? Wears { get; init; }

		/// <summary>
		///     What the creature does to every living player round it, with no cast to see: each
		///     <see cref="CreatureCastAttack.IntervalSeconds" /> the health record of <see cref="CreatureCastAttack.HitSpellId" />
		///     (else its spell) lands on each player within <see cref="CreatureCastAttack.Area" />, from
		///     <see cref="CreatureCastAttack.FirstSeconds" /> after the pull, or after it appears for a creature left by a
		///     cast. Null for a creature with none.
		/// </summary>
		public CreatureCastAttack? Aura { get; init; }

		/// <summary>
		///     The cast sets a raid boss moves on to as its fight goes on, in order; empty for a creature whose
		///     <see cref="Casts" /> serve the whole fight.
		/// </summary>
		public IReadOnlyList<CreatureKitPhase> Phases { get; init; } = [];

		/// <summary>The casts of phase <paramref name="phase" />: 0 is the opening <see cref="Casts" />, n the n-th of <see cref="Phases" />.</summary>
		public IReadOnlyList<CreatureCastAttack> CastsIn(int phase)
		{
			return phase == 0 ? Casts : Phases[phase - 1].Casts;
		}

		/// <summary>
		///     How many of <see cref="Phases" /> a fight <paramref name="fightSeconds" /> old, its boss at
		///     <paramref name="healthPercent" /> of its health, has reached.
		/// </summary>
		public int PhaseAt(double fightSeconds, double healthPercent)
		{
			return Phases.TakeWhile(p => p.AtSeconds <= fightSeconds && !(p.BelowHealthPercent < healthPercent)).Count();
		}
	}

	/// <summary>
	///     An effect a creature's swing leaves on a player, and the immunity that comes with it: while that runs, no swing
	///     leaves the effect again.
	/// </summary>
	public sealed record SwingEffect(uint SpellBaseId, uint DurationCentiseconds, uint ImmunitySpellBaseId, uint ImmunityCentiseconds);

	/// <summary>
	///     What a landed cast leaves on a player: a timed debuff that may take health as it runs.
	/// </summary>
	/// <param name="Stages">
	///     The debuff's spells, one for each time it lands on a player still carrying it: each replaces the one before, and
	///     the last repeats. One spell for a debuff that does not build up.
	/// </param>
	/// <param name="DurationCentiseconds">How long each runs.</param>
	public sealed record CastDebuff(IReadOnlyList<uint> Stages, uint DurationCentiseconds)
	{
		/// <summary>Other effects that land beside the first, for as long and taking nothing.</summary>
		public IReadOnlyList<uint> With { get; init; } = [];

		/// <summary>How often it takes health.</summary>
		public double TickSeconds { get; init; }

		/// <summary>The health a tick takes, in display units; 0 for one that takes none or takes a share.</summary>
		public int TickDamage { get; init; }

		/// <summary>The share of the player's full health a tick takes at each stage, in percent; empty for a flat one.</summary>
		public IReadOnlyList<double> TickPercents { get; init; } = [];

		/// <summary>The school a tick's health record states.</summary>
		public DamageSchool School { get; init; } = DamageSchool.Generic;

		/// <summary>The health one tick takes at <paramref name="stage" /> from a player with <paramref name="maxHealth" />.</summary>
		public int TickOf(int stage, uint maxHealth)
		{
			return TickPercents.Count > 0 ? (int)(maxHealth * TickPercents[stage] / 100) : TickDamage;
		}
	}

	/// <summary>Where a <see cref="CastSummon" /> puts the creature it leaves.</summary>
	public enum CastSummonPlace
	{
		/// <summary>Where the caster stands.</summary>
		Caster,

		/// <summary>Where the player it is fighting stands.</summary>
		Target,

		/// <summary>Where <see cref="CastSummon.Count" /> players near the caster stand, a different one each.</summary>
		Players,

		/// <summary>At the summon's spots in turn, one cast to the next.</summary>
		Spots,

		/// <summary>At the <see cref="CastSummon.Count" /> of the summon's spots nearest the caster.</summary>
		NearestSpots
	}

	/// <summary>
	///     A cast that marks its target for a melee finisher rather than hurting it: the mark lands as a debuff from the
	///     caster, the finisher's swing begins at once, and the finisher strikes once the caster is in reach of its
	///     target, no sooner than <paramref name="EarliestSeconds" /> after the mark. A mark that runs out first ends
	///     with no strike.
	/// </summary>
	/// <param name="ComboId">The finisher's combo, on its swing.</param>
	/// <param name="SwingActionId">The swing's animation.</param>
	/// <param name="MarkCentiseconds">How long the mark's debuff lasts.</param>
	/// <param name="EarliestSeconds">The least time from the mark to the strike.</param>
	/// <param name="Damage">The health the strike takes, in display units.</param>
	/// <param name="School">The school its damage record states.</param>
	/// <param name="FatalitySpellId">The buff the caster puts on itself as a strike kills.</param>
	/// <param name="FatalityCentiseconds">How long that buff lasts.</param>
	/// <param name="FatalityGroupId">The fatality group (RDB 1010219) a killing swing draws its finisher from.</param>
	public sealed record CastExecution(uint ComboId, uint SwingActionId, uint MarkCentiseconds, double EarliestSeconds, int Damage, DamageSchool School,
		uint FatalitySpellId, uint FatalityCentiseconds, uint FatalityGroupId)
	{
		/// <summary>
		///     The recharge and activation a killing swing states for each of the group's finishers, in group order: the
		///     swing draws one of them, and its position in this list is the finisher's position in the group.
		/// </summary>
		public IReadOnlyList<FinisherTiming> FatalTimings { get; init; } = [];

		/// <summary>The recharge and activation of the swing on a target the hit will not kill.</summary>
		public FinisherTiming SurvivedTiming { get; init; }
	}

	/// <summary>The recharge (args field 11) and activation (field 12) a finisher's swing states.</summary>
	public readonly record struct FinisherTiming(uint Recharge, uint Activation);

	/// <summary>
	///     A creature a cast leaves behind when it lands - a pool, a breath lane, a void - that stands for
	///     <paramref name="LifetimeSeconds" /> and then fades. Its own kit (<see cref="CreatureKit.Aura" />, its casts) is
	///     what hurts. It belongs to the caster: a wipe takes it away with the caster's other adds.
	/// </summary>
	public sealed record CastSummon(uint TemplateId, CastSummonPlace Place, double LifetimeSeconds)
	{
		/// <summary>The spots it appears at in turn, for <see cref="CastSummonPlace.Spots" />.</summary>
		public IReadOnlyList<Vector3> Spots { get; init; } = [];

		/// <summary>It waits where it appears for a player to come near, rather than joining its caster's fight.</summary>
		public bool Waits { get; init; }

		/// <summary>
		///     The types one of which each cast brings, drawn at random. They also stand in the room on their own, so none
		///     counts as a type that exists only as a summon. Empty for a summon of one type.
		/// </summary>
		public IReadOnlyList<uint> OneOf { get; init; } = [];

		/// <summary>How many one cast leaves: at that many players, or at that many spots in turn.</summary>
		public int Count { get; init; } = 1;

		/// <summary>
		///     The kit the creature runs when it is not its type's own: one type the caster sends out as more than one
		///     thing, such as The Whisperer's acid and flame orbs (both type 22232). Null for the type's kit.
		/// </summary>
		public CreatureKit? Kit { get; init; }

		/// <summary>
		///     A channelled cast that leaves a set every this many seconds while it is cast, counted from its begin,
		///     rather than one set when it lands; 0 for a cast that leaves its set on landing.
		/// </summary>
		public double EverySeconds { get; init; }

		/// <summary>
		///     The first set comes with the cast's begin rather than an interval into it or on its landing, and every set
		///     of one cast leaves together, the lifetime after that begin.
		/// </summary>
		public bool FromBegin { get; init; }
	}

	/// <summary>A buff a creature arrives with (<see cref="CreatureKit.Wears" />).</summary>
	public sealed record ArrivalBuff(uint SpellBaseId, uint DurationCentiseconds)
	{
		/// <summary>It takes every hit on its holder (<see cref="CreatureCastAttack.Shields" />).</summary>
		public bool Shields { get; init; }
	}

	/// <summary>
	///     A raid boss's later cast set: from <paramref name="AtSeconds" /> after the pull its casts are these. A cast the
	///     set shares with the one before keeps its clock; one new to it starts on its own
	///     <see cref="CreatureCastAttack.FirstSeconds" />, counted from the switch.
	/// </summary>
	public sealed record CreatureKitPhase(double AtSeconds, IReadOnlyList<CreatureCastAttack> Casts)
	{
		/// <summary>The health, in percent, the boss must also be down to, or null for a set that comes on the clock alone.</summary>
		public double? BelowHealthPercent { get; init; }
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

		/// <summary>Lu Zhi's Justice of Yun (4857534): chained, 3 s apart, a median 5,737 holy.</summary>
		public static readonly CreatureCastAttack JusticeOfYun = new(HumanoidCastAction, 4857534, 10f, 300, 0)
			{ Damage = 5737, School = DamageSchool.Holy, FirstSeconds = 1.8 };

		/// <summary>Lu Zhi's Watchful Eye of Yun (4857536), a buff on himself: at the pull, then about every 28 s.</summary>
		public static readonly CreatureCastAttack WatchfulEyeOfYun = new(HumanoidCastAction, 4857536, 10f, 100, 20.0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 28.0, FirstSeconds = 0.7 };

		/// <summary>Lu Zhi's Generosity of Yun (4857535), on himself: from 33 s in, about every 23 s.</summary>
		public static readonly CreatureCastAttack GenerosityOfYun = new(HumanoidCastAction, 4857535, 10f, 300, 0, 0)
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
		public static readonly CreatureCastAttack ProjectingImage = new(HumanoidCastAction, 4922882, 0f, 300, 0, 0)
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
		public static readonly CreatureCastAttack AidOfYag = new(HumanoidCastAction, 4924717, 18f, 400, 20.0, 0)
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

		/// <summary>The cast animation the T6 raid bosses' Magic:Attack begins carry: the Avatar of Yig, the Yothians, The Whisperer, Igneous, Ethram-Fal.</summary>
		public const uint RaidCreatureCastAction = 230513;

		// The Slithering Chaos (map 3078). Every value below is read off one level 80 capture of a full clear, the way
		// the Chamber's are: spell, animation, cast time and lead from the Magic:Attack begin, IntervalSeconds the median
		// between one caster's begins, FirstSeconds the first begin after its pull, Damage the median health record on a
		// player, the area from how many players one cast's records name at once. The Avatar's casts at a target lead
		// with 270 and its casts on itself with 0. [V2: a level 80 Slithering Chaos capture, map 3078.]

		/// <summary>The Avatar of Yig's swing, a cast at its target (4928683: range 1.5, cast 1.5 s): back to back, a median 2,468.</summary>
		public static readonly CreatureCastAttack AvatarAttack = new(RaidCreatureCastAction, 4928683, 1.5f, 150, 0, 270)
			{ Damage = 2468, School = DamageSchool.Crushing, IntervalSeconds = 1.5 };

		/// <summary>The Avatar's Smite (4928684: range 100, cast 3 s): a median 3,335 in its first form (19.1 s apart, from 2 s in).</summary>
		public static readonly CreatureCastAttack AvatarSmite = new(RaidCreatureCastAction, 4928684, 100f, 300, 0, 270)
			{ Damage = 3335, School = DamageSchool.Electrical, IntervalSeconds = 19.1, FirstSeconds = 2.2 };

		/// <summary>
		///     The Avatar's Abject Darkness (4928687), on itself: it drops a void on the player it is fighting (an Avatar
		///     of Yig type 21307, <see cref="AvatarVoid" />) that stands 47.6 s. 20.6 s apart from 11 s in, in its first
		///     form.
		/// </summary>
		public static readonly CreatureCastAttack AbjectDarkness = new(RaidCreatureCastAction, 4928687, 0f, 0, 20.0, 0)
		{
			OnSelf = true, LandsOnTarget = true, Damage = 0, IntervalSeconds = 20.6, FirstSeconds = 11.3,
			Summon = new CastSummon(21307, CastSummonPlace.Target, 47.6)
		};

		/// <summary>The Avatar's Eradicate (4928708: cast 5 s), on itself: 26.6 s apart from 17 s in; no health record names it.</summary>
		public static readonly CreatureCastAttack Eradicate = new(RaidCreatureCastAction, 4928708, 20f, 500, 20.0, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 26.6, FirstSeconds = 17.3 };

		/// <summary>The Avatar's Primacy (4928764), on itself: 30.1 s apart from 8 s in; no health record names its effect.</summary>
		public static readonly CreatureCastAttack Primacy = new(RaidCreatureCastAction, 4928764, 20f, 250, 25.0, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 30.1, FirstSeconds = 8.1 };

		/// <summary>The Avatar's Undertow (4938416: cast 4 s), on itself, 15 s in; no health record names it.</summary>
		public static readonly CreatureCastAttack Undertow = new(RaidCreatureCastAction, 4938416, 0f, 400, 30.0, 0)
			{ OnSelf = true, Damage = 0, FirstSeconds = 15.1 };

		/// <summary>The Avatar's Spines of Set (4928905), on itself, 30 s in; no health record names its effect.</summary>
		public static readonly CreatureCastAttack SpinesOfSet = new(RaidCreatureCastAction, 4928905, 20f, 250, 25.0, 0)
			{ OnSelf = true, Damage = 0, FirstSeconds = 29.7 };

		/// <summary>
		///     The Avatar's Resplendent Beam (4928820: range 100, cast 10 s), at a player: 23.8 s apart from 47 s in; its
		///     effect (4928821) names up to five players in one second, a median 829.
		/// </summary>
		public static readonly CreatureCastAttack ResplendentBeam = new(RaidCreatureCastAction, 4928820, 100f, 1000, 15.0)
			{ Area = 5f, HitSpellId = 4928821, Damage = 829, IntervalSeconds = 23.8, FirstSeconds = 47.4 };

		/// <summary>
		///     The second Avatar's swing once its fight moves on (5064640: the same range 1.5 and cast 1.5 s as
		///     <see cref="AvatarAttack" />): back to back from the switch, a median 2,468.
		/// </summary>
		public static readonly CreatureCastAttack AvatarLaterAttack = AvatarAttack with { SpellBaseId = 5064640 };

		/// <summary>The second Avatar's later Undertow (5065082: cast 4 s), on itself, 1.5 s after the switch.</summary>
		public static readonly CreatureCastAttack LaterUndertow = Undertow with { SpellBaseId = 5065082, FirstSeconds = 1.5 };

		/// <summary>The second Avatar's later Primacy (5065077), on itself, 14.6 s after the switch.</summary>
		public static readonly CreatureCastAttack LaterPrimacy = Primacy with { SpellBaseId = 5065077, FirstSeconds = 14.6 };

		/// <summary>The second Avatar's later Spines of Set (5065078), on itself, 29.3 s after the switch.</summary>
		public static readonly CreatureCastAttack LaterSpinesOfSet = SpinesOfSet with { SpellBaseId = 5065078, FirstSeconds = 29.3 };

		/// <summary>The Avatar's last form's swing (5064683: range 1.5, cast 1.5 s): back to back, a median 2,380.</summary>
		public static readonly CreatureCastAttack AvatarFinalAttack = new(RaidCreatureCastAction, 5064683, 1.5f, 150, 0, 270)
			{ Damage = 2380, School = DamageSchool.Crushing, IntervalSeconds = 1.5 };

		/// <summary>The last form's Smite (5064684): 5.5 s apart from 10 s in; all ten of its health records carry 0.</summary>
		public static readonly CreatureCastAttack AvatarFinalSmite = new(RaidCreatureCastAction, 5064684, 100f, 300, 0, 270)
			{ Damage = 0, IntervalSeconds = 5.5, FirstSeconds = 10.2 };

		/// <summary>The last form's Primacy (4928994), on itself: 71.6 s apart from 6 s in.</summary>
		public static readonly CreatureCastAttack FinalPrimacy = new(RaidCreatureCastAction, 4928994, 20f, 250, 35.0, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 71.6, FirstSeconds = 6.1 };

		/// <summary>The last form's Spines of Set (4928995), on itself: 70.8 s apart from 16 s in.</summary>
		public static readonly CreatureCastAttack FinalSpinesOfSet = new(RaidCreatureCastAction, 4928995, 20f, 250, 35.0, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 70.8, FirstSeconds = 16.2 };

		/// <summary>The last form's Rapture (4928993: cast 5 s), on itself: 70.8 s apart from 25 s in; no health record names its effect.</summary>
		public static readonly CreatureCastAttack Rapture = new(RaidCreatureCastAction, 4928993, 20f, 500, 35.0, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 70.8, FirstSeconds = 24.8 };

		/// <summary>The last form's second Abject Darkness (4930583: cast 1 s), on itself: 72.1 s apart from 35 s in.</summary>
		public static readonly CreatureCastAttack AbjectDarknessBurst = new(RaidCreatureCastAction, 4930583, 0f, 100, 0, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 72.1, FirstSeconds = 35.0 };

		/// <summary>
		///     The last form's Baptism by Fire (4930609), at a player: 15.3 s apart from 39 s in. It leaves a Bombardment
		///     (an Avatar of Yig type 22776, <see cref="AvatarBombardment" />) where the player stood, whose burn lands
		///     4.5 s later.
		/// </summary>
		public static readonly CreatureCastAttack BaptismByFire = new(RaidCreatureCastAction, 4930609, 20f, 0, 15.0)
			{ Damage = 0, IntervalSeconds = 15.3, FirstSeconds = 38.6, Summon = new CastSummon(22776, CastSummonPlace.Target, 13.1) };

		/// <summary>
		///     The last form's The Horror of Yig (5064685: range 8, cast 1.5 s, AreaRadius 10), at its target: back to
		///     back from 39 s in; its effect (5064848) names up to five players at once, a median 540.
		/// </summary>
		public static readonly CreatureCastAttack HorrorOfYig = new(RaidCreatureCastAction, 5064685, 8f, 150, 0, 270)
			{ Area = 10f, HitSpellId = 5064848, Damage = 540, School = DamageSchool.Electrical, IntervalSeconds = 1.5, FirstSeconds = 38.7 };

		/// <summary>The Apostles of Yig's Castigate (4932901: range 14, cast 3 s): 9.5 s apart, a median 3,425 holy.</summary>
		public static readonly CreatureCastAttack Castigate = new(CreatureCastAction, 4932901, 14f, 300, 3.0)
			{ Damage = 3425, School = DamageSchool.Holy, IntervalSeconds = 9.5 };

		/// <summary>The Disciples of Yig's Censure (4932897: range 10, cast 2 s): 7.3 s apart, a median 4,354 fire.</summary>
		public static readonly CreatureCastAttack Censure = new(CreatureCastAction, 4932897, 10f, 200, 1.5)
			{ Damage = 4354, School = DamageSchool.Fire, IntervalSeconds = 7.3 };

		/// <summary>
		///     The Zealots of Yig's Tempest (4932898: cast 3.5 s, AreaRadius 5), on itself: 7.4 s apart; its effect
		///     (4932899) a median 3,843 on up to three players.
		/// </summary>
		public static readonly CreatureCastAttack Tempest = new(CreatureCastAction, 4932898, 10f, 350, 8.0)
			{ OnSelf = true, Area = 5f, HitSpellId = 4932899, Damage = 3843, School = DamageSchool.Crushing, IntervalSeconds = 7.4 };

		// The Palace of Cetriss (map 3082), read the same way off one level 80 clear captured in three parts. Every cast
		// here leads with 45. [V2: a level 80 Palace of Cetriss capture in three parts, map 3082.]

		/// <summary>
		///     The Acid-Hide Yothian's Shed Skin (5051665: cast 3 s), on itself: 21.7 s apart from 12 s in. It leaves an
		///     Acid Pool where it stands (an Acid-Hide Yothian type 22230, <see cref="AcidPool" />) for 27.9 s.
		/// </summary>
		public static readonly CreatureCastAttack AcidShedSkin = new(RaidCreatureCastAction, 5051665, 6f, 300, 17.5)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 21.7, FirstSeconds = 11.7, Summon = new CastSummon(22230, CastSummonPlace.Caster, 27.9) };

		/// <summary>The Char-Hide Yothian's Shed Skin (5051666): the same, leaving a Fire Pool (type 22228, <see cref="FirePool" />) for 29.3 s.</summary>
		public static readonly CreatureCastAttack FireShedSkin = new(RaidCreatureCastAction, 5051666, 6f, 300, 17.5)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 21.7, FirstSeconds = 11.4, Summon = new CastSummon(22228, CastSummonPlace.Caster, 29.3) };

		/// <summary>
		///     The Acid-Hide Yothian's Acid Breath (5051661: range 6, cast 2 s), on itself: three 13.4 s apart, a burst
		///     every 153 s from 133 s in. Each leaves a breath lane (an Acid-Hide Yothian type 22231) at x 332 on the
		///     north side of the hall, then the south, in turn.
		/// </summary>
		public static readonly CreatureCastAttack AcidBreath = new(RaidCreatureCastAction, 5051661, 6f, 200, 0)
		{
			OnSelf = true, Damage = 0, IntervalSeconds = 13.4, FirstSeconds = 132.7, BurstCount = 3, BurstEverySeconds = 153.0,
			Summon = new CastSummon(22231, CastSummonPlace.Spots, 9.1) { Spots = [new Vector3(332f, 87.3f, 173f), new Vector3(332f, 87.3f, 145f)] }
		};

		/// <summary>The Char-Hide Yothian's Fire Breath (5051662): the same, its lanes (type 22229) at x 352, south first.</summary>
		public static readonly CreatureCastAttack FireBreath = new(RaidCreatureCastAction, 5051662, 6f, 200, 0)
		{
			OnSelf = true, Damage = 0, IntervalSeconds = 13.4, FirstSeconds = 131.4, BurstCount = 3, BurstEverySeconds = 153.0,
			Summon = new CastSummon(22229, CastSummonPlace.Spots, 8.8) { Spots = [new Vector3(352f, 87.3f, 145f), new Vector3(352f, 87.3f, 173f)] }
		};

		/// <summary>
		///     An acid orb's burst (5051609: AreaRadius 6), on the creature cast's sibling animation 66779: instant, once,
		///     on reaching its player; its effect (5051613) a median 1,750 poison on everyone within 6. The orb's begin,
		///     complete and health records all name the orb, never The Whisperer (40 bursts, 46 hits).
		/// </summary>
		/// <remarks>
		///     Retail's orb appears beside The Whisperer, flies at a player, stops and bursts, then dies half a second
		///     later. The flight took 5 to 38 s for the middle half of the 112 captured orbs (a median 11 to 14 s by
		///     kind): it follows a player who runs. [V2: the level 80 Slithering Chaos capture set, orb 0x62db1
		///     spawning at frame 143756 and bursting at 145616.]
		/// </remarks>
		public static readonly CreatureCastAttack AcidOrbBurst = new(66779, 5051609, 0f, 0, 0)
			{ OnSelf = true, Area = 6f, HitSpellId = 5051613, Damage = 1750, School = DamageSchool.Poison, MaxCasts = 1 };

		/// <summary>A flame orb's burst (5051614, AreaRadius 6): the same, its effect (5051618) a median 2,590 fire.</summary>
		public static readonly CreatureCastAttack FlameOrbBurst = AcidOrbBurst with { SpellBaseId = 5051614, HitSpellId = 5051618, Damage = 2590, School = DamageSchool.Fire };

		/// <summary>A chaos orb's burst (5051619, AreaRadius 6): the same, its effect (5051620) a median 2,147.</summary>
		public static readonly CreatureCastAttack ChaosOrbBurst = AcidOrbBurst with { SpellBaseId = 5051619, HitSpellId = 5051620, Damage = 2147, School = DamageSchool.Crushing };

		/// <summary>
		///     An orb The Whisperer sends out: it appears where The Whisperer stands, goes after its player and bursts once
		///     within reach, then goes (<see cref="CreatureKit.SpentAfterCasts" />). An orb that has not reached anyone
		///     goes after 40 s, past three in four of the captured flights.
		/// </summary>
		private static CastSummon Orb(uint templateId, CreatureCastAttack burst)
		{
			return new CastSummon(templateId, CastSummonPlace.Caster, 40.0) { Kit = new CreatureKit(false, true, 0, [burst]) { SpentAfterCasts = true } };
		}

		/// <summary>The Whisperer's Charge Orbs (5051678: cast 2.84 s), on itself: 7.5 s apart from 10 s in; 2 health records over 53 casts.</summary>
		public static readonly CreatureCastAttack ChargeOrbs = new(RaidCreatureCastAction, 5051678, 0f, 284, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 7.5, FirstSeconds = 10.1 };

		/// <summary>
		///     The Whisperer's Acid Laced Orb (5051599: cast 1.5 s), on itself: 14.5 s apart from 13 s in. It sends out an
		///     orb (type 22232, <see cref="AcidOrbBurst" />) that goes after its player and bursts on reaching them.
		/// </summary>
		public static readonly CreatureCastAttack AcidLacedOrb = new(RaidCreatureCastAction, 5051599, 10f, 150, 10.0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 14.5, FirstSeconds = 13.1, Summon = Orb(22232, AcidOrbBurst) };

		/// <summary>The Whisperer's Flame Laced Orb (5051600): 14.4 s apart from 23 s in; its orb is type 22232 too (<see cref="FlameOrbBurst" />).</summary>
		public static readonly CreatureCastAttack FlameLacedOrb = new(RaidCreatureCastAction, 5051600, 10f, 150, 10.0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 14.4, FirstSeconds = 23.3, Summon = Orb(22232, FlameOrbBurst) };

		/// <summary>The Whisperer's Chaos Laced Orb (5051601): 7.6 s apart from 132 s in; its orb is type 22234 (<see cref="ChaosOrbBurst" />).</summary>
		public static readonly CreatureCastAttack ChaosLacedOrb = new(RaidCreatureCastAction, 5051601, 10f, 150, 5.0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 7.6, FirstSeconds = 132.1, Summon = Orb(22234, ChaosOrbBurst) };

		/// <summary>The Whisperer's Whispers from Yuggoth (5051603: cast 5 s), on itself: 45.3 s apart from 26 s in; no health record names it.</summary>
		public static readonly CreatureCastAttack WhispersFromYuggoth = new(RaidCreatureCastAction, 5051603, 0f, 500, 40.0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 45.3, FirstSeconds = 25.6 };

		/// <summary>The Whisperer's Bad Omens (4989030: range 20, cast 2 s), at a player, back to back from 596 s in: a median 2,805 unholy.</summary>
		public static readonly CreatureCastAttack BadOmens = new(RaidCreatureCastAction, 4989030, 20f, 200, 0)
			{ Damage = 2805, School = DamageSchool.Unholy, IntervalSeconds = 2.0, FirstSeconds = 596.2 };

		/// <summary>
		///     The Emerald Leviathan's The Light Fantastic (5051985: cast 2 s), on itself: at the pull, then 43.6 s apart.
		///     It leaves an emitter where the Leviathan stands (type 22253, <see cref="LightFantasticEmitter" />) for 33.8 s.
		/// </summary>
		public static readonly CreatureCastAttack TheLightFantastic = new(RaidCreatureCastAction, 5051985, 0f, 200, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 43.6, FirstSeconds = 0.1, Summon = new CastSummon(22253, CastSummonPlace.Caster, 33.8) };

		/// <summary>
		///     The Leviathan's The Color of Magic (5052013: cast 8 s), on itself: 43.8 s apart from 20 s in. It drops beams
		///     on players (type 22254, <see cref="ColorOfMagicBeam" />), two to four a cast in the capture, three here.
		/// </summary>
		public static readonly CreatureCastAttack TheColorOfMagic = new(RaidCreatureCastAction, 5052013, 0f, 800, 35.0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 43.8, FirstSeconds = 20.4, Summon = new CastSummon(22254, CastSummonPlace.Players, 8.1) { Count = 3 } };

		/// <summary>
		///     The Leviathan's Bioengineering (5052072: cast 1 s), on itself: 21.9 s apart from 35 s in. It grows spores
		///     (type 22257, <see cref="BioModifiedSpore" />) at the room's four spore beds, two a cast in turn.
		/// </summary>
		public static readonly CreatureCastAttack Bioengineering = new(RaidCreatureCastAction, 5052072, 0f, 100, 20.0)
			{
				OnSelf = true, Damage = 0, IntervalSeconds = 21.9, FirstSeconds = 34.9,
				Summon = new CastSummon(22257, CastSummonPlace.Spots, 21.3)
				{
					Count = 2,
					Spots = [new Vector3(179f, 129.9f, 177f), new Vector3(172f, 129.9f, 148f), new Vector3(130f, 129.9f, 177f), new Vector3(128f, 129.9f, 146f)]
				}
			};

		/// <summary>
		///     The Leviathan's Alchemy (5052078: cast 3 s), on itself: 44 s apart from 73 s in. It leaves an Emerald
		///     Leviathan where it stands (type 22258, <see cref="AlchemicalLeviathan" />) for 136.5 s.
		/// </summary>
		public static readonly CreatureCastAttack Alchemy = new(RaidCreatureCastAction, 5052078, 4f, 300, 35.0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 44.0, FirstSeconds = 73.5, Summon = new CastSummon(22258, CastSummonPlace.Caster, 136.5) };

		/// <summary>
		///     Igneous's Burning Sands (5052210: AreaRadius 100), on itself: 32 s apart from 16 s in; its effect (5052211)
		///     a median 681 fire on up to 23 players at once.
		/// </summary>
		public static readonly CreatureCastAttack BurningSands = new(RaidCreatureCastAction, 5052210, 200f, 100, 30.0)
			{ OnSelf = true, Area = 100f, HitSpellId = 5052211, Damage = 681, School = DamageSchool.Fire, IntervalSeconds = 32.0, FirstSeconds = 16.3 };

		/// <summary>Lady Zelandra's Total Domination (5052275: cast 1.93 s), on herself, once, at the pull.</summary>
		public static readonly CreatureCastAttack TotalDomination = new(HumanoidCastAction, 5052275, 10f, 193, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1 };

		/// <summary>Lady Zelandra's Grip of Bel (5052277: range 30, cast 1.6 s): 23.9 s apart from 3 s in; no health record names it.</summary>
		public static readonly CreatureCastAttack GripOfBel = new(HumanoidCastAction, 5052277, 30f, 160, 0)
			{ Damage = 0, IntervalSeconds = 23.9, FirstSeconds = 3.2 };

		/// <summary>
		///     Lady Zelandra's Flames of Bel (5052278: range 30, cast 10.5 s), at a player: 23.5 s apart from 5.5 s in; its
		///     effect (5052414) a median 2,586 fire.
		/// </summary>
		public static readonly CreatureCastAttack FlamesOfBel = new(HumanoidCastAction, 5052278, 30f, 1050, 0)
			{ HitSpellId = 5052414, Damage = 2586, School = DamageSchool.Fire, IntervalSeconds = 23.5, FirstSeconds = 5.5 };

		/// <summary>Lady Zelandra's Derketo's Ruin (5052279: range 50, cast 4.5 s): 49.6 s apart from 16 s in; no health record names it.</summary>
		public static readonly CreatureCastAttack DerketosRuin = new(HumanoidCastAction, 5052279, 50f, 450, 0)
			{ Damage = 0, IntervalSeconds = 49.6, FirstSeconds = 16.1 };

		/// <summary>Lady Zelandra's Phase (5052317: cast 3.04 s), on herself: 47.9 s apart from 35 s in.</summary>
		public static readonly CreatureCastAttack ZelandraPhase = new(HumanoidCastAction, 5052317, 10f, 304, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 47.9, FirstSeconds = 34.6 };

		/// <summary>
		///     Lady Zelandra's Rupture (5052286: cast 12.5 s, AreaRadius 200), on herself: 52 s apart from 38 s in; its
		///     effect (5052287) lands on all 24 players, a median 2,236 unholy.
		/// </summary>
		public static readonly CreatureCastAttack Rupture = new(HumanoidCastAction, 5052286, 200f, 1250, 0)
			{ OnSelf = true, Area = 200f, HitSpellId = 5052287, Damage = 2236, School = DamageSchool.Unholy, IntervalSeconds = 52.0, FirstSeconds = 37.6 };

		/// <summary>
		///     Heng Shih's Hammer and Anvil (5052343: range 3.5, cast 8 s, AreaRadius 6), on himself: 33.9 s apart from 20 s
		///     in; its Anvil (5052351) a median 4,400 crushing.
		/// </summary>
		public static readonly CreatureCastAttack HammerAndAnvil = new(HumanoidCastAction, 5052343, 3.5f, 800, 20.0)
			{ OnSelf = true, Area = 6f, HitSpellId = 5052351, Damage = 4400, School = DamageSchool.Crushing, IntervalSeconds = 33.9, FirstSeconds = 20.1 };

		/// <summary>
		///     Neesa's Shuriken Blades (5052356: cast 5 s), on herself: 30.8 s apart from 11 s in. It leaves whirling blades
		///     where her target stands (a Neesa type 22273, <see cref="NeesaBlades" />) for 75.9 s.
		/// </summary>
		public static readonly CreatureCastAttack ShurikenBlades = new(HumanoidCastAction, 5052356, 0f, 500, 25.0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 30.8, FirstSeconds = 10.6, Summon = new CastSummon(22273, CastSummonPlace.Target, 75.9) };

		/// <summary>
		///     Neesa's Shadow Visage (5052353: cast 2 s), on herself: at the pull, then 28 s apart. Its begins carry 52738,
		///     and 177217 on the first of each fight and after a longer gap (8 and 4 of 12; the two later 177217 begins
		///     came 40 and 45 s after the last).
		///     It sends a shadow of her to her target (a Neesa type 22272, <see cref="NeesaShadow" />) that strikes once.
		/// </summary>
		public static readonly CreatureCastAttack ShadowVisage = new(HumanoidCastAction, 5052353, 0f, 200, 25.0)
			{ FreshActionId = 177217, FreshAfterSeconds = 35.0, OnSelf = true, Damage = 0, IntervalSeconds = 28.0, Summon = new CastSummon(22272, CastSummonPlace.Target, 14.1) };

		/// <summary>Cetriss's Call of the Infinite (5052697: cast 2.5 s), on himself: 2 s in, then 100 s apart.</summary>
		public static readonly CreatureCastAttack CallOfTheInfinite = new(HumanoidCastAction, 5052697, 200f, 250, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 100.0, FirstSeconds = 2.0 };

		/// <summary>Cetriss's Dark Spear (5052659: range 22, cast 2 s), at a player: back to back from 7 s in, a median 1,457 unholy.</summary>
		public static readonly CreatureCastAttack DarkSpear = new(HumanoidCastAction, 5052659, 22f, 200, 0)
			{ Damage = 1457, School = DamageSchool.Unholy, IntervalSeconds = 2.0, FirstSeconds = 6.7 };

		/// <summary>Cetriss's Lost Souls (5052737: cast 2.5 s), on himself: 50.9 s apart from 27 s in.</summary>
		public static readonly CreatureCastAttack LostSouls = new(HumanoidCastAction, 5052737, 200f, 250, 30.0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 50.9, FirstSeconds = 27.0 };

		/// <summary>Cetriss's Manifestation of Infinity (5052690), on himself: 107.9 s apart from 60 s in.</summary>
		public static readonly CreatureCastAttack ManifestationOfInfinity = new(HumanoidCastAction, 5052690, 200f, 0, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 107.9, FirstSeconds = 59.8 };

		/// <summary>
		///     Ethram-Fal's Viscous Seed (5054492: cast 2.5 s, AreaRadius 50), on himself: at the pull, then 39.4 s apart;
		///     its effect (5054495) a median 3,625 poison on up to 21 players.
		/// </summary>
		public static readonly CreatureCastAttack ViscousSeed = new(RaidCreatureCastAction, 5054492, 100f, 250, 45.0)
			{ OnSelf = true, Area = 50f, HitSpellId = 5054495, Damage = 3625, School = DamageSchool.Poison, IntervalSeconds = 39.4 };

		/// <summary>Ethram-Fal's swing, a cast at his target (5054767: range 20, cast 2.17 s): back to back from 5 s in, a median 3,149.</summary>
		public static readonly CreatureCastAttack EthramFalAttack = new(RaidCreatureCastAction, 5054767, 20f, 217, 0)
			{ Damage = 3149, School = DamageSchool.Crushing, IntervalSeconds = 2.2, FirstSeconds = 4.8 };

		/// <summary>
		///     Ethram-Fal's Affliction (5054122: cast 6 s, AreaRadius 200), on himself: 39.3 s apart from 11 s in; its
		///     effect (5054139) a median 2,854 unholy on up to 17 players.
		/// </summary>
		public static readonly CreatureCastAttack Affliction = new(RaidCreatureCastAction, 5054122, 200f, 600, 30.0)
			{ OnSelf = true, Area = 200f, HitSpellId = 5054139, Damage = 2854, School = DamageSchool.Unholy, IntervalSeconds = 39.3, FirstSeconds = 11.4 };

		/// <summary>
		///     Ethram-Fal's Living Lotus (5054457: cast 2.5 s), on himself: 40 s apart from 20 s in. It grows Lotus Spores
		///     (type 22297, <see cref="LotusSpore" />) at the two beds east of the lotus, for 37.2 s.
		/// </summary>
		public static readonly CreatureCastAttack LivingLotus = new(RaidCreatureCastAction, 5054457, 10f, 250, 35.0)
			{
				OnSelf = true, Damage = 0, IntervalSeconds = 40.0, FirstSeconds = 19.6,
				Summon = new CastSummon(22297, CastSummonPlace.Spots, 37.2) { Count = 2, Spots = [new Vector3(277f, 81f, 267f), new Vector3(277f, 81f, 285f)] }
			};

		/// <summary>
		///     Ethram-Fal's Lotus Regression (5054461: range 100, cast 2 s), at a player: 39.4 s apart from 33 s in. A
		///     mortar (an Emerald Lotus type 22348, <see cref="LotusMortar" />) comes down where the player stood.
		/// </summary>
		public static readonly CreatureCastAttack LotusRegression = new(RaidCreatureCastAction, 5054461, 100f, 200, 30.0)
			{ Damage = 0, IntervalSeconds = 39.4, FirstSeconds = 33.1, Summon = new CastSummon(22348, CastSummonPlace.Target, 5.2) };

		/// <summary>
		///     Ethram-Fal's Syphon (5054597: cast 15.5 s, AreaRadius 200), on himself, once a fight, 102 to 133 s in; its
		///     effect (5054598) ticks on all 24 players, a median 542 poison. Only its first tick is dealt.
		/// </summary>
		public static readonly CreatureCastAttack Syphon = new(RaidCreatureCastAction, 5054597, 10f, 1550, 0)
			{ OnSelf = true, Area = 200f, HitSpellId = 5054598, Damage = 542, School = DamageSchool.Poison, FirstSeconds = 101.7, MaxCasts = 1 };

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
		///     Mithrelle: a caster that never swings; "{stock_118}" on the pull. Her Ice Storm (4887784) is left out: retail
		///     aims it at a marker it puts down half a second before each cast (an untyped creature at (813.5, 149.5,
		///     682.9)), which this server cannot spawn. Four Summoned Chill Crawlers (21034) come
		///     3 s after each Summon Worms, 51.5 s apart. Lu Zhi (20933) appears at (836.1, 148.6, 526.7) in the frame
		///     after her death, and is never in the room before it.
		/// </summary>
		private static readonly CreatureKit Mithrelle = new(false, true, 0, [SummonWorms, HypothermicTouch])
		{
			Script = new BossScript(18, [], new BossWave([21034, 21034, 21034, 21034], ChillCrawlerSpots, false, 3.0, 51.5),
				DeathSpawns: [new BossDeathSpawn(20933, new Vector3(836.1f, 148.6f, 526.7f), new Quaternion(0.0343f, -0.0254f, -0.0266f, 0.9987f))])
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

		/// <summary>
		///     The finisher that follows Executioner's Mark: the boss's melee swing with combo_npc_blackone_execute
		///     (4991771, on its swing animation 41907) begins as the mark lands [V2: frame 6125], and strikes once the boss
		///     is on its target: a melee hit (<c>DamageResultIIR</c>, slashing), with no health record naming a spell. On a
		///     target the hit will kill the swing is a fatal one, naming one of the nine finishers of the 2H-Sword group
		///     (3964232) with that finisher's own timing; on any other it is the combo's plain step. As
		///     it kills, the boss puts Fatality (5070797) on itself for 10 cs and the mark ends [V2: frame 6229; on the
		///     captured player, the level 80 Assassin's 20260811 capture, frame 19345].
		/// </summary>
		/// <remarks>
		///     Over the 67 strikes the White Sands captures show within a mark's 10 s, the strike comes 1.0 to 10.7 s
		///     after the mark (median 3.7 s, the walk to the target), and the 59 on players deal a median 33,124
		///     (15,638 to 105,233). Of the 114 captured swings, 104 are fatal: every one names the group, all nine
		///     positions occur, and each position always carries the same recharge and activation. The other 10 set the
		///     combo-step flag (0x20), carry no fatality and all state 29 and 175; 5 of them carry outcome 7, the rest 3, 5
		///     or 0x15. All 114 carry flags 8, result type 0xCA and closing word 1; 105 are on animation 41907 and 9 on
		///     96406.
		/// </remarks>
		public static readonly CastExecution ExecutionersFinisher = new(4991771, 41907, 1000, 1.0, 33124, DamageSchool.Slashing, 5070797, 10, 3964232)
		{
			FatalTimings = [new(88, 393), new(160, 357), new(92, 98), new(262, 352), new(124, 284), new(344, 174), new(157, 305), new(239, 368), new(120, 196)],
			SurvivedTiming = new FinisherTiming(29, 175)
		};

		/// <summary>
		///     Executioner's Mark (4991790), the Black One Executioner's execution: a 2.5 s cast at its target, 40.4 s
		///     after it arrives and then in bursts of three 12.4 s apart, each burst 93 s after the last [V2: the White
		///     Sands world boss capture, frame 5975]. It opens on its other animation (177217), on the first Prisoner.
		///     The cast deals nothing: it lands a 10 s debuff from the boss on its target [V2: frame 6123], and the boss's
		///     melee finisher does the killing (<see cref="ExecutionersFinisher" />).
		/// </summary>
		/// <remarks>
		///     The 40.4 s is the walk from its spot to the Prisoners; the bursts then land exactly 93 s apart (338.5 s,
		///     431.6 s, 524.7 s and 617.5 s in the capture). Its first burst takes the two Prisoners, 9.8 s apart in the
		///     capture, and then a player. This boss's casts are timed from its arrival, when it takes on the first
		///     Prisoner.
		/// </remarks>
		public static readonly CreatureCastAttack ExecutionersMark = new(52738, 4991790, 100f, 250, 0)
		{
			FreshActionId = 177217, FreshAfterSeconds = double.PositiveInfinity, Damage = 0, Execution = ExecutionersFinisher,
			FirstSeconds = 40.4, BurstCount = 3, IntervalSeconds = 12.4, BurstEverySeconds = 93.0
		};

		/// <summary>
		///     Executioner's Mask (4991773): a 2.2 s cast on itself 2.2 s before each later burst of marks, 131.3 s after
		///     it arrives and every 93 s [V2: the White Sands world boss capture, frame 19979].
		/// </summary>
		public static readonly CreatureCastAttack ExecutionersMask = new(52738, 4991773, 10f, 220, 90) { OnSelf = true, FirstSeconds = 131.3, IntervalSeconds = 93.0 };

		/// <summary>
		///     The Executioner's Lightning Storm (4991791): a 3 s cast at a player within 100 m, 72.2 s after it arrives
		///     and a median 23.5 s apart, that leaves a storm (21558) where the player stands for its 90.5 s
		///     [V2: the White Sands world boss capture, frame 8169]. The cast itself deals nothing.
		/// </summary>
		public static readonly CreatureCastAttack ExecutionerLightningStorm = new(52738, 4991791, 100f, 300, 30)
		{
			FirstSeconds = 72.2, IntervalSeconds = 23.5, Summon = new CastSummon(21558, CastSummonPlace.Target, 90.5)
		};

		/// <summary>A storm's Indestructible (4051896), instant on itself as it appears [V2: the White Sands world boss capture, frame 8653].</summary>
		public static readonly CreatureCastAttack StormIndestructible = new(66779, 4051896, 100f, 0, 0) { OnSelf = true, MaxCasts = 1 };

		/// <summary>A storm's Lightning Storm (4991792), instant on itself right after [V2: the White Sands world boss capture, frame 8655].</summary>
		public static readonly CreatureCastAttack StormLightning = new(66779, 4991792, 0f, 0, 0) { OnSelf = true, MaxCasts = 1 };

		/// <summary>
		///     The Black One Executioner, August's world boss of White Sands (<see cref="WorldBossEvents.BlackOneExecutioner" />):
		///     it executes its Prisoners, then fights in melee between its marks, masks and storms.
		/// </summary>
		private static readonly CreatureKit BlackOneExecutioner = new(false, false, 0, [ExecutionersMark, ExecutionersMask, ExecutionerLightningStorm]);

		/// <summary>
		///     A Lightning Storm (21558): it stands where it landed, Indestructible, and strikes every player within 3 m
		///     every 2 s from 2.2 s after it appears, a median 990 electrical (4991793) on the level 80 Assassin. The 3 m
		///     and the 90.5 s it lasts are the spell's own (4991792); every captured storm dies 91 to 107 s after it
		///     appears.
		/// </summary>
		private static readonly CreatureKit ExecutionerStorm = Hazard(Pulse(4991792, 4991793, 3f, 990, DamageSchool.Electrical, 2.0, 2.2)) with
			{ Casts = [StormIndestructible, StormLightning] };

		/// <summary>
		///     The Zealot of Yig standing at (297.2, 177.9, 304.6) in the Slithering Chaos: Tempest, and the Avatar of Yig's
		///     first form (21306) appears at (287.3, 177.9, 305.6) when it dies - 6 s after, in the capture; that Avatar is
		///     never in the room before it.
		/// </summary>
		private static readonly CreatureKit HallZealot = new(false, false, 0, [Tempest])
		{
			Script = new BossScript(null, [],
				DeathSpawns: [new BossDeathSpawn(21306, new Vector3(287.31f, 177.9f, 305.59f), new Quaternion(0f, -0.334f, 0f, -0.9426f), 6)])
		};

		/// <summary>
		///     The Avatar of Yig's first form (21306): its swing is a cast, with Smite, the voids and Eradicate. The Avatar's
		///     Treasures (22782) appear where it falls, in the frame of its death.
		/// </summary>
		private static readonly CreatureKit AvatarFirstForm = new(false, false, 0,
			[AvatarSmite, AvatarAttack with { FirstSeconds = 5.3 }, AbjectDarkness, Eradicate])
		{
			Script = new BossScript(null, [],
				DeathSpawns: [new BossDeathSpawn(22782, new Vector3(287.31f, 177.9f, 305.59f), new Quaternion(0f, -0.334f, 0f, -0.9426f))])
		};

		/// <summary>The second Avatar's voids: 23.2 s apart from 6.5 s in, through both its cast sets.</summary>
		private static readonly CreatureCastAttack SecondFormVoids = AbjectDarkness with { IntervalSeconds = 23.2, FirstSeconds = 6.5 };

		/// <summary>
		///     The Avatar of Yig standing at (364.9, 173.8, 201.0) from the start (21311). Its Treasures (22783) appear at
		///     (360.2, 174.5, 198.1) in the frame of its death, and its last form (21319) at (405.8, 173.9, 261.2), 11 s
		///     after in the capture.
		///     <para>
		///         54.1 s into its fight its swing, Undertow, Primacy and Spines of Set move to a second set of spells with
		///         the same reach and timing, and it casts no more Smites; the voids and the beam go on as they were. Its
		///         health reaches no client, so the capture can place the switch only in time, 62 % of the way through an
		///         86.6 s fight, and the switch here is on the fight's clock.
		///     </para>
		/// </summary>
		private static readonly CreatureKit AvatarSecondForm = new(false, false, 0,
		[
			AvatarAttack, SecondFormVoids, Primacy, Undertow, SpinesOfSet, AvatarSmite with { Damage = 4238, IntervalSeconds = 8.7, FirstSeconds = 33.7 },
			ResplendentBeam
		])
		{
			Phases = [new CreatureKitPhase(54.1, [AvatarLaterAttack, SecondFormVoids, LaterPrimacy, LaterUndertow, LaterSpinesOfSet, ResplendentBeam])],
			Script = new BossScript(null, [],
				DeathSpawns:
				[
					new BossDeathSpawn(22783, new Vector3(360.2f, 174.53f, 198.1f), new Quaternion(-0.0335f, -0.626f, 0.0093f, -0.7791f)),
					new BossDeathSpawn(21319, new Vector3(405.8f, 173.9f, 261.2f), new Quaternion(0f, 0.7071f, 0f, -0.7071f), 11)
				])
		};

		/// <summary>The Avatar of Yig's last form (21319), the raid's end: its Treasures (22784) appear where it falls.</summary>
		private static readonly CreatureKit AvatarLastForm = new(false, false, 0,
		[
			AvatarFinalAttack, AbjectDarkness with { IntervalSeconds = 29.8, FirstSeconds = 3.0, Summon = new CastSummon(21310, CastSummonPlace.Target, 67.7) },
			FinalPrimacy, AvatarFinalSmite,
			FinalSpinesOfSet, Rapture, AbjectDarknessBurst, BaptismByFire, HorrorOfYig
		])
		{
			Script = new BossScript(null, [],
				DeathSpawns: [new BossDeathSpawn(22784, new Vector3(402.1f, 174.51f, 261.05f), new Quaternion(0f, 0.7071f, 0f, -0.7071f))])
		};

		/// <summary>
		///     Lady Zelandra, fought with Heng Shih and Neesa: "npc_specific_stock_10" on the pull. Retail ends the fight
		///     short of the three's deaths; the raid then kills The Emerald Lotus for the loot.
		/// </summary>
		private static readonly CreatureKit Zelandra = new(false, false, 0,
			[TotalDomination, GripOfBel, FlamesOfBel, DerketosRuin, ZelandraPhase, Rupture])
		{
			Script = new BossScript(10, []) { Voice = BossVoice.NpcSpecific }
		};

		/// <summary>
		///     The Avatar's Treasures: a chest the raid kills for its loot. It neither moves nor strikes back; retail's
		///     takes 4.6 million health of the raid's blows and locks on to one of them.
		/// </summary>
		private static readonly CreatureKit TreasureChest = new(true, true, 0, []);

		/// <summary>
		///     The Emerald Lotus at (251.6, 52.4, 399.6) (22270), which the raid kills once the courtyard's three are
		///     beaten: it holds their loot, and Cetriss (22216) comes after it, at (334.4, 95.4, 206.5) - 97 s after its
		///     death in the capture, once the Aquilonian Envoy has spoken.
		/// </summary>
		private static readonly CreatureKit CourtyardLotus = new(true, true, 0, [])
		{
			Script = new BossScript(null, [], DeathSpawns: [new BossDeathSpawn(22216, new Vector3(334.37f, 95.37f, 206.53f), Quaternion.Identity, 97)])
		};

		/// <summary>
		///     The Whisperer: its orbs, and the Desert Raider Sagaris (22235), who carries the Yothians' loot, comes in at
		///     (309.1, 87.9, 179.9) 1.3 s after its death.
		///     <para>
		///         Before the pull it says "npc_specific_stock_02" to each player who comes near: 21 players heard it 5.5 to
		///         8.4 s (a median 7.2 s) after first coming within 50 units, and two heard it again on coming back. 279.4 s
		///         into its fight it says "npc_specific_stock_01" to the room.
		///     </para>
		/// </summary>
		private static readonly CreatureKit Whisperer = new(false, false, 0, [ChargeOrbs, AcidLacedOrb, FlameLacedOrb, WhispersFromYuggoth, ChaosLacedOrb, BadOmens])
		{
			Script = new BossScript(null, [new BossLine(1, 279.4)],
				DeathSpawns: [new BossDeathSpawn(22235, new Vector3(309.14f, 87.88f, 179.88f), new Quaternion(0f, 0.6934f, 0f, 0.7206f))])
			{
				Voice = BossVoice.NpcSpecific, Approach = new BossApproach(2, 50f, 7.2, 60f)
			}
		};

		/// <summary>
		///     Cetriss: a caster that never swings, with Dark Spear back to back. Ethram-Fal (22217) appears at
		///     (252.1, 81.8, 303.9) in the frame after his death.
		///     <para>
		///         The Faceless God casters stacked at (334.4, 101.7, 205.0) do much of retail's hurting, and are left
		///         out: 24 of them cast Writhing Chaos (5052585, its hits 5052586) at players, and one casts the Surges of
		///         Chaos (5052648) and Madness (5052657). They are hidden creatures with no placement in our data, and the
		///         hits name them, so Cetriss cannot carry them.
		///         From the pull the hall brings Faceless God wails (22280) in bursts of five 10 s apart every 105 s, and the
		///         two Faceless Forms (22285 at (329, 95, 205), 22284 at (340, 95, 205)), each twice 33 s apart every 260 s,
		///         whose 13 s cast kills unless the raid kills the form first. [V2: the Palace capture's third part, the
		///         Aquilonian Envoy's handle turning into Cetriss and pulled at 1542.0.]
		///     </para>
		/// </summary>
		private static readonly CreatureKit Cetriss = new(false, true, 0, [CallOfTheInfinite, DarkSpear, LostSouls, ManifestationOfInfinity])
		{
			Script = new BossScript(null, [],
				DeathSpawns: [new BossDeathSpawn(22217, new Vector3(252.09f, 81.83f, 303.88f), new Quaternion(0f, 0.9968f, 0f, 0.0793f))])
			{
				Hazards =
				[
					new BossWave([22280],
						[
							new Vector3(325f, 94f, 223f), new Vector3(350f, 94f, 231f), new Vector3(316f, 95f, 235f), new Vector3(330f, 94f, 240f),
							new Vector3(348f, 94f, 234f), new Vector3(328f, 94f, 221f)
						], true, 27.0, 10.0) { LifetimeSeconds = 37.3, BurstCount = 5, BurstEverySeconds = 105.0 },
					new BossWave([22285], [new Vector3(329f, 95f, 205f)], false, 30.0, 33.0) { LifetimeSeconds = 16.6, BurstCount = 2, BurstEverySeconds = 260.0 },
					new BossWave([22284], [new Vector3(340f, 95f, 205f)], false, 136.0, 33.0) { LifetimeSeconds = 16.6, BurstCount = 2, BurstEverySeconds = 260.0 }
				]
			}
		};


		// The raids' helpers: the creatures a boss's cast or the fight's clock brings in, whose own aura or cast does
		// the hurting. Each aura is read off its helper type's health records in the four T6 captures: the spell those
		// records name, the median hit, the median gap between two hits on one player (the pulse), the first hit after
		// the helper appears, and the spell's AreaRadius (else the spread of the players one pulse names). A helper that
		// lands once has a pulse longer than its life. [V2: the level 80 Slithering Chaos capture and the three-part
		// Palace of Cetriss capture.]

		/// <summary>A helper that stands where it was put and never swings: its aura or its casts are all it does.</summary>
		private static CreatureKit Hazard(CreatureCastAttack aura)
		{
			return new CreatureKit(true, true, 0, []) { Aura = aura };
		}

		/// <summary>An aura: <paramref name="hitSpell" />'s health record, <paramref name="damage" /> each pulse.</summary>
		private static CreatureCastAttack Pulse(uint spell, uint hitSpell, float area, int damage, DamageSchool school, double intervalSeconds, double firstSeconds)
		{
			return new CreatureCastAttack(RaidCreatureCastAction, spell, 0f, 0, 0)
				{ Area = area, HitSpellId = hitSpell, Damage = damage, School = school, IntervalSeconds = intervalSeconds, FirstSeconds = firstSeconds };
		}

		/// <summary>The Avatar's void (21307): 0.5 s pulses of Abject Darkness (4928686) within 3, a median 441 unholy.</summary>
		private static readonly CreatureKit AvatarVoid = Hazard(Pulse(4928685, 4928686, 3f, 441, DamageSchool.Unholy, 0.5, 2.0));

		/// <summary>The last form's void (21310): the same pulse, a median 1,022 unholy (4928891).</summary>
		private static readonly CreatureKit AvatarLastVoid = Hazard(Pulse(4928890, 4928891, 3f, 1022, DamageSchool.Unholy, 0.5, 2.0));

		/// <summary>A Bombardment (22776): Baptism by Fire (4930610) within 3, 4.5 s after it lands, 12,523 fire.</summary>
		private static readonly CreatureKit AvatarBombardment = Hazard(Pulse(5064738, 4930610, 3f, 12523, DamageSchool.Fire, 30.0, 4.5));

		/// <summary>An Acid Pool (22230): 0.5 s pulses (5051625) within 7, a median 2,213 poison.</summary>
		private static readonly CreatureKit AcidPool = Hazard(Pulse(5051624, 5051625, 7f, 2213, DamageSchool.Poison, 0.5, 0.7));

		/// <summary>A Fire Pool (22228): 0.5 s pulses (5051628) within 7, a median 1,747 fire.</summary>
		private static readonly CreatureKit FirePool = Hazard(Pulse(5051627, 5051628, 7f, 1747, DamageSchool.Fire, 0.5, 0.8));

		/// <summary>An acid breath lane (22231): Acid Breath (5051786) within 15, 7.8 s after it appears, a median 2,331 poison.</summary>
		private static readonly CreatureKit AcidBreathLane = Hazard(Pulse(5051664, 5051786, 15f, 2331, DamageSchool.Poison, 30.0, 7.8));

		/// <summary>A fire breath lane (22229): Fire Breath (5051785) within 15, 7.8 s after it appears, a median 4,460 fire.</summary>
		private static readonly CreatureKit FireBreathLane = Hazard(Pulse(5051663, 5051785, 15f, 4460, DamageSchool.Fire, 30.0, 7.8));

		/// <summary>
		///     The Light Fantastic's emitter (22253): Emerald Light (5051998) every 6 s, a median 709 poison on the 8 players
		///     nearest it (7.5 a pulse in the capture).
		/// </summary>
		private static readonly CreatureKit LightFantasticEmitter = Hazard(Pulse(5051996, 5051998, 200f, 709, DamageSchool.Poison, 6.0, 1.2) with { MaxTargets = 8 });

		/// <summary>A Color of Magic beam (22254): Emerald Light (5052021) within 4, 8 s after it lands, a median 4,665 poison.</summary>
		private static readonly CreatureKit ColorOfMagicBeam = Hazard(Pulse(5052014, 5052021, 4f, 4665, DamageSchool.Poison, 30.0, 8.0));

		/// <summary>A Bio-Modified Lotus Spore (22257): Lotus Miasma (5052115) each second within 5, a median 306 poison.</summary>
		private static readonly CreatureKit BioModifiedSpore = Hazard(Pulse(5052074, 5052115, 5f, 306, DamageSchool.Poison, 1.0, 4.4));

		/// <summary>The Alchemy's Emerald Leviathan (22258): Lotus Miasma (5052115) each second within 5, a median 595 poison.</summary>
		private static readonly CreatureKit AlchemicalLeviathan = Hazard(Pulse(5052079, 5052115, 5f, 595, DamageSchool.Poison, 1.0, 0.3));

		/// <summary>Igneous's rock rising at the north wall (22263): Born from the Dragon's Spine (5052184) within 3, a median 1,971 crushing.</summary>
		private static readonly CreatureKit RisingRockNorth = Hazard(Pulse(5052237, 5052184, 3f, 1971, DamageSchool.Crushing, 5.0, 1.0));

		/// <summary>The rock rising in the middle (22264): the same, a median 1,579.</summary>
		private static readonly CreatureKit RisingRockMiddle = Hazard(Pulse(5052237, 5052184, 3f, 1579, DamageSchool.Crushing, 5.0, 1.0));

		/// <summary>The rock rising at the south wall (22265): the same, a median 1,420.</summary>
		private static readonly CreatureKit RisingRockSouth = Hazard(Pulse(5052237, 5052184, 3f, 1420, DamageSchool.Crushing, 5.0, 1.0));

		/// <summary>A Stone Spear (22266): 0.8 s pulses (5052203) within 2, a median 1,645 crushing.</summary>
		private static readonly CreatureKit StoneSpear = Hazard(Pulse(5052203, 5052203, 2f, 1645, DamageSchool.Crushing, 0.8, 1.0));

		/// <summary>A Brittle Back sand storm (22267): Sand Storm (5052207) each second within 5, a median 2,450 fire.</summary>
		private static readonly CreatureKit SandStorm = Hazard(Pulse(5052207, 5052207, 5f, 2450, DamageSchool.Fire, 1.0, 1.2));

		/// <summary>A Faceless God's wail (22280): Wail of Chaos (5052580) each second within 3, a median 768 unholy.</summary>
		private static readonly CreatureKit FacelessWail = Hazard(Pulse(5052579, 5052580, 3f, 768, DamageSchool.Unholy, 1.0, 5.3));

		/// <summary>
		///     A Faceless Form's Consuming Madness (5052742: range 40, cast 13 s), at a player: it kills, unless the raid
		///     kills the form first. 2.3 s after it appears, then 14 s apart.
		/// </summary>
		public static readonly CreatureCastAttack ConsumingMadness = new(HumanoidCastAction, 5052742, 40f, 1300, 0)
			{ Damage = 4482972, School = DamageSchool.Generic, IntervalSeconds = 14.0, FirstSeconds = 2.3 };

		/// <summary>The other Faceless Form's Consuming Chaos (5052741): the same, 3.1 s after it appears, then 12.6 s apart.</summary>
		public static readonly CreatureCastAttack ConsumingChaos = new(HumanoidCastAction, 5052741, 40f, 1300, 0)
			{ Damage = 4482972, School = DamageSchool.Generic, IntervalSeconds = 12.6, FirstSeconds = 3.1 };

		/// <summary>Neesa's blades (22273): Shuriken Blades (5052358) each 0.5 s within 3, a median 3,743 piercing.</summary>
		private static readonly CreatureKit NeesaBlades = Hazard(Pulse(5052358, 5052358, 3f, 3743, DamageSchool.Piercing, 0.5, 14.2));

		/// <summary>
		///     Neesa's shadow's Shadow Strikes (5052354: cast 3 s, AreaRadius 5), on itself, once, 0.9 s after it appears:
		///     its effect (5052355) a median 3,324 unholy.
		/// </summary>
		public static readonly CreatureCastAttack ShadowStrikes = new(HumanoidCastAction, 5052354, 0f, 300, 0)
			{ OnSelf = true, Area = 5f, HitSpellId = 5052355, Damage = 3324, School = DamageSchool.Unholy, FirstSeconds = 0.9, MaxCasts = 1 };

		/// <summary>Neesa's shadow (22272): it strikes once round itself.</summary>
		private static readonly CreatureKit NeesaShadow = new(true, true, 0, [ShadowStrikes]);

		/// <summary>A Lotus Spore (22297): Lotus Miasma (5052115) each second within 5, a median 329 poison.</summary>
		private static readonly CreatureKit LotusSpore = Hazard(Pulse(5052074, 5052115, 5f, 329, DamageSchool.Poison, 1.0, 15.8));

		/// <summary>A lotus mortar (22348): Mortar (5054565) within 5, 3.2 s after it lands, a median 3,549 poison.</summary>
		private static readonly CreatureKit LotusMortar = Hazard(Pulse(5054563, 5054565, 5f, 3549, DamageSchool.Poison, 30.0, 3.2));

		/// <summary>
		///     A Corroding Spore Cloud (22292) at the edge of Ethram-Fal's hall: its effect (5054571) every 3.9 s within 4, a
		///     median 2,722 poison, from 10.7 s after it appears.
		/// </summary>
		private static readonly CreatureKit CorrodingSporeCloud = Hazard(Pulse(5054571, 5054571, 4f, 2722, DamageSchool.Poison, 3.9, 10.7));

		/// <summary>
		///     Igneous (22213), with the room's clock: rocks rising in pairs at three points of the two side walls every
		///     28 s from 25 s in; Stone Spears in two diamonds of four every 26.7 s from 161 s; Brittle Back sand storms in
		///     pairs at the south wall every 27.4 s from 37 s, six times; then from 287 s Visceratus (22268) and two more
		///     sand storms, three times 27 s apart, the next three 166 s after the first. [V2: the Palace capture's
		///     second part, Igneous pulled at 272.7.]
		/// </summary>
		private static readonly CreatureKit Igneous = new(false, false, 0, [BurningSands])
		{
			Script = new BossScript(null, [])
			{
				Hazards =
				[
					new BossWave([22263, 22263, 22264, 22264, 22265, 22265],
						[
							new Vector3(424f, 60f, 348f), new Vector3(384f, 60f, 351f), new Vector3(422f, 60f, 380f), new Vector3(390f, 60f, 380f),
							new Vector3(421f, 60f, 322f), new Vector3(388f, 60f, 322f)
						], false, 25.3, 28.0) { LifetimeSeconds = 15.0 },
					new BossWave([22266, 22266, 22266, 22266, 22266, 22266, 22266, 22266],
						[
							new Vector3(430f, 60f, 314f), new Vector3(433f, 60f, 311f), new Vector3(430f, 60f, 308f), new Vector3(427f, 60f, 311f),
							new Vector3(376f, 60f, 313f), new Vector3(379f, 60f, 310f), new Vector3(376f, 60f, 307f), new Vector3(373f, 60f, 310f)
						], false, 161.3, 26.7) { LifetimeSeconds = 2.6 },
					new BossWave([22267, 22267], [new Vector3(386f, 60f, 394f), new Vector3(420f, 60f, 394f)], false, 37.3, 27.4)
						{ LifetimeSeconds = 102.4, MaxWaves = 6 },
					new BossWave([22268, 22268, 22267, 22267], [new Vector3(386f, 60f, 394f), new Vector3(418f, 60f, 393f), new Vector3(378f, 60f, 394f), new Vector3(426f, 60f, 393f)],
						false, 287.3, 27.0) { BurstCount = 3, BurstEverySeconds = 166.0 }
				]
			}
		};

		/// <summary>
		///     Ethram-Fal (22217), with Corroding Spore Clouds (22292) at the six beds along the hall's south edge every
		///     14.3 s from 11 s in, each for 15.3 s. [V2: the Palace capture's third part, Ethram-Fal pulled at 2640.9.]
		/// </summary>
		private static readonly CreatureKit EthramFal = new(false, false, 0, [ViscousSeed, EthramFalAttack, Affliction, LivingLotus, LotusRegression, Syphon])
		{
			Script = new BossScript(null, [])
			{
				Hazards =
				[
					new BossWave([22292, 22292, 22292, 22292, 22292, 22292],
						[
							new Vector3(272f, 82f, 319f), new Vector3(280f, 82f, 322f), new Vector3(224f, 82f, 320f), new Vector3(265f, 82f, 321f),
							new Vector3(231f, 82f, 320f), new Vector3(236f, 82f, 326f)
						], false, 11.1, 14.3) { LifetimeSeconds = 15.3 }
				]
			}
		};

		// The level 80 dungeons, read the same way off the captured clears: the Sepulcher of the Wyrm (map 3077), from
		// two runs that killed or pulled each boss, and the Caravan Raider's Hideout (map 3033), from two runs of the
		// Hideout. Each first time is from the boss's first cast or swing, each interval the median between its begins;
		// a cast seen once in every fight is cast once. [V2: the level 80 Sepulcher of the Wyrm captures, map 3077, and
		// the level 80 Caravan Raider's Hideout capture, map 3033.]

		/// <summary>
		///     Jarl-Kosh's Poisonous Helicoid (4927142: range 100, cast 2 s), at a player, back to back: his attack, since
		///     he never swings. A median 2,026 poison.
		/// </summary>
		public static readonly CreatureCastAttack PoisonousHelicoid = new(HumanoidCastAction, 4927142, 100f, 200, 0)
			{ Damage = 2026, School = DamageSchool.Poison };

		/// <summary>
		///     Jarl-Kosh's Poisonous Barrage (4927133: cast 2.5 s, AreaRadius 50), on himself, at the pull: its effect
		///     (4927136) a median 1,834 poison round him.
		/// </summary>
		public static readonly CreatureCastAttack PoisonousBarrageOpener = new(HumanoidCastAction, 4927133, 20f, 250, 20.0)
			{ OnSelf = true, Area = 50f, HitSpellId = 4927136, Damage = 1834, School = DamageSchool.Poison, MaxCasts = 1 };

		/// <summary>The same Poisonous Barrage once the Lotus Powder is in him: 22.5 s apart from 36.8 s in.</summary>
		public static readonly CreatureCastAttack PoisonousBarrage = PoisonousBarrageOpener with { MaxCasts = null, IntervalSeconds = 22.5, FirstSeconds = 36.8 };

		/// <summary>
		///     Jarl-Kosh's Corruptive Blitz (4927143: cast 15.5 s), on himself, 10.5 s in, once in all four fights
		///     captured (the longest 83 s). Every 2.5 s of the channel a lotus copy of him (type 21284,
		///     <see cref="LotusCopy" />) rises where each of six players stands, six sets in all, each for 8.4 s.
		/// </summary>
		public static readonly CreatureCastAttack CorruptiveBlitz = new(HumanoidCastAction, 4927143, 20f, 1550, 60.0)
			{ OnSelf = true, Damage = 0, FirstSeconds = 10.5, MaxCasts = 1, Summon = new CastSummon(21284, CastSummonPlace.Players, 8.4) { Count = 6, EverySeconds = 2.5 } };

		/// <summary>
		///     Jarl-Kosh's Consume Lotus Powder (4927122: cast 2.2 s), on himself, once, 34.6 s in. It cuts off the
		///     Catalyze channel (4927383) he opens 6 s before it, whose 1.5 s pulses of 4927382 are left unscripted.
		/// </summary>
		public static readonly CreatureCastAttack ConsumeLotusPowder = new(HumanoidCastAction, 4927122, 10f, 220, 0)
			{ OnSelf = true, Damage = 0, FirstSeconds = 34.6, MaxCasts = 1 };

		/// <summary>
		///     The Osseous Abomination's Ground Slam (4927173: cast 3 s), on itself: 27.7 s apart from 7.5 s in; no health
		///     record names it. Its tail leads with 0, not 45.
		/// </summary>
		public static readonly CreatureCastAttack GroundSlam = new(RaidCreatureCastAction, 4927173, 4f, 300, 20.0, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 27.7, FirstSeconds = 7.5 };

		/// <summary>
		///     The Abomination's Cave-in (4927175: range 4, cast 2.5 s, AreaRadius 3), at a player: 26.9 s apart from 11.3 s
		///     in, its effect (4927177) a median 5,580 crushing. It leaves rubble where the player stood (a Cave-in, type
		///     21180, <see cref="CaveInRubble" />) for the rest of the fight: one hurt a player 60 s after it fell.
		/// </summary>
		public static readonly CreatureCastAttack CaveIn = new(RaidCreatureCastAction, 4927175, 4f, 250, 20.0)
		{
			Area = 3f, HitSpellId = 4927177, Damage = 5580, School = DamageSchool.Crushing, IntervalSeconds = 26.9, FirstSeconds = 11.3,
			Summon = new CastSummon(21180, CastSummonPlace.Target, 300.0)
		};

		/// <summary>
		///     The Abomination's Violent Swipe (4927171: cast 2 s, AreaRadius 5), on itself: 17.9 s apart from 13.8 s in,
		///     its effect (4927172) a median 3,983 crushing.
		/// </summary>
		public static readonly CreatureCastAttack ViolentSwipe = new(RaidCreatureCastAction, 4927171, 4f, 200, 15.0)
			{ OnSelf = true, Area = 5f, HitSpellId = 4927172, Damage = 3983, School = DamageSchool.Crushing, IntervalSeconds = 17.9, FirstSeconds = 13.8 };

		/// <summary>
		///     The Abomination's Seeing Red (4927179: range 100, cast 3 s), at a player, once it has fought 66.5 s: 7.2 s
		///     apart. It marks the player (Marked, 4938134-8) and winds the Abomination up (Seeing Red I-V); no health
		///     record names it.
		/// </summary>
		public static readonly CreatureCastAttack SeeingRed = new(RaidCreatureCastAction, 4927179, 100f, 300, 0)
			{ Damage = 0, IntervalSeconds = 7.2 };

		/// <summary>
		///     The Pulverize V (4927202: cast 1.5 s, AreaRadius 50) each Seeing Red ends in, 5.5 s after it: its effect
		///     (4927204) a median 5,790 crushing on every player round the Abomination. Its tail leads with 0.
		/// </summary>
		public static readonly CreatureCastAttack PulverizeV = new(RaidCreatureCastAction, 4927202, 2f, 150, 0, 0)
			{ OnSelf = true, Area = 50f, HitSpellId = 4927204, Damage = 5790, School = DamageSchool.Crushing, IntervalSeconds = 7.2, FirstSeconds = 5.5 };

		/// <summary>
		///     The Custodian of Yoth's Censure Outsider (4927305: range 100, cast 2.5 s), at a player: 10.7 s apart from the
		///     pull, a median 2,964 piercing.
		/// </summary>
		public static readonly CreatureCastAttack CensureOutsider = new(CreatureCastAction, 4927305, 100f, 250, 7.0)
			{ Damage = 2964, School = DamageSchool.Piercing, IntervalSeconds = 10.7 };

		/// <summary>The Supernal Custodian's Censure Outsider: 10.5 s apart from the pull, a median 1,754 piercing.</summary>
		public static readonly CreatureCastAttack SupernalCensureOutsider = CensureOutsider with { Damage = 1754, IntervalSeconds = 10.5 };

		/// <summary>The Supernal Custodian's Conjure Yoth-Gate (4927266: cast 2 s), on itself: 62.8 s apart from 10.9 s in.</summary>
		public static readonly CreatureCastAttack ConjureYothGate = new(CreatureCastAction, 4927266, 4f, 200, 60.0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 62.8, FirstSeconds = 10.9 };

		/// <summary>The Supernal Custodian's Assemble Support (4935111: cast 1.5 s), on itself, once, 28.1 s in.</summary>
		public static readonly CreatureCastAttack AssembleSupport = new(CreatureCastAction, 4935111, 4f, 150, 80.0)
			{ OnSelf = true, Damage = 0, FirstSeconds = 28.1, MaxCasts = 1 };

		/// <summary>The Supernal Custodian's Reunion (4932880: cast 2 s), on itself, once, 100.3 s in.</summary>
		public static readonly CreatureCastAttack Reunion = new(CreatureCastAction, 4932880, 4f, 200, 0)
			{ OnSelf = true, Damage = 0, FirstSeconds = 100.3, MaxCasts = 1 };

		/// <summary>
		///     A Forsaken Child of Yig's Chide (4927306: range 100, cast 2 s), at a player: 2.4 s apart from 1.6 s after it
		///     engages, between swings, a median 170 piercing.
		/// </summary>
		public static readonly CreatureCastAttack Chide = new(RaidCreatureCastAction, 4927306, 100f, 200, 0)
			{ Damage = 170, School = DamageSchool.Piercing, IntervalSeconds = 2.4, FirstSeconds = 1.6 };

		/// <summary>A Forlorn Child of Yig's Chide: a median 311 piercing, from 3.4 s after it engages.</summary>
		public static readonly CreatureCastAttack ForlornChide = Chide with { Damage = 311, FirstSeconds = 3.4 };

		/// <summary>Medjian the Unholy's Abyssal Frost Bolt (4266520: range 20, cast 2.5 s), at a player, back to back: a median 2,019 cold.</summary>
		public static readonly CreatureCastAttack AbyssalFrostBolt = new(HumanoidCastAction, 4266520, 20f, 250, 0)
			{ Damage = 2019, School = DamageSchool.Cold };

		/// <summary>
		///     Medjian's Frost Void (4928986: cast 5 s, AreaRadius 6), on himself: 32.5 s apart from 5.9 s in. The void
		///     comes down on his target, its effect (4231676) a median 2,340 cold.
		/// </summary>
		public static readonly CreatureCastAttack FrostVoid = new(HumanoidCastAction, 4928986, 20f, 500, 25.0)
		{
			OnSelf = true, LandsOnTarget = true, Area = 6f, HitSpellId = 4231676, Damage = 2340, School = DamageSchool.Cold, IntervalSeconds = 32.5,
			FirstSeconds = 5.9
		};

		/// <summary>Medjian's Forgotten Soul (4928088: cast 1.75 s), on himself, once, 17.4 s in.</summary>
		public static readonly CreatureCastAttack ForgottenSoul = new(HumanoidCastAction, 4928088, 0f, 175, 30.0)
			{ OnSelf = true, Damage = 0, FirstSeconds = 17.4, MaxCasts = 1 };

		/// <summary>Medjian's Soul Binder (4928091: range 100, cast 1 s), at a player, once, 19.1 s in; no health record names it.</summary>
		public static readonly CreatureCastAttack SoulBinder = new(HumanoidCastAction, 4928091, 100f, 100, 0)
			{ Damage = 0, FirstSeconds = 19.1, MaxCasts = 1 };

		/// <summary>Vral the Wrathful's Ritualist's Shield (4928131: cast 1.8 s), on himself: at the pull, then 26.1 s apart.</summary>
		public static readonly CreatureCastAttack RitualistsShield = new(HumanoidCastAction, 4928131, 0f, 180, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 26.1 };

		/// <summary>
		///     Vral's Bleeding Wounds (4928128: range 25, cast 2.2 s), at a player: 24.9 s apart from 6.2 s in. It bleeds
		///     the player (4820917), a median 40 slashing a tick.
		/// </summary>
		public static readonly CreatureCastAttack VralBleedingWounds = new(HumanoidCastAction, 4928128, 25f, 220, 15.0)
			{ HitSpellId = 4820917, Damage = 40, School = DamageSchool.Slashing, IntervalSeconds = 24.9, FirstSeconds = 6.2 };

		/// <summary>Vral's Invocation (4928172: cast 2.25 s), on himself: 48.3 s apart from 8.4 s in. It lights the Ritual Flames (21145).</summary>
		public static readonly CreatureCastAttack Invocation = new(HumanoidCastAction, 4928172, 0f, 225, 35.0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 48.3, FirstSeconds = 8.4 };

		/// <summary>Vral's Reign in Blood (4928130: cast 12 s), on himself: 24 s apart from 11.7 s in; no health record names it.</summary>
		public static readonly CreatureCastAttack ReignInBlood = new(HumanoidCastAction, 4928130, 0f, 1200, 0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 24.0, FirstSeconds = 11.7 };

		/// <summary>
		///     Vral's Bloody Tongue (4928124: range 4.5, cast 2.2 s, AreaRadius 5), on himself, once, 33.2 s in: its effect
		///     (4928126) a median 1,009 slashing round him.
		/// </summary>
		public static readonly CreatureCastAttack BloodyTongue = new(HumanoidCastAction, 4928124, 4.5f, 220, 15.0)
			{ OnSelf = true, Area = 5f, HitSpellId = 4928126, Damage = 1_009, School = DamageSchool.Slashing, FirstSeconds = 33.2, MaxCasts = 1 };

		/// <summary>Jathred the Life-Drinker's Drain the Blood (4820915: range 4.5, cast 2 s), at a player: 26 s apart from 4.9 s in.</summary>
		public static readonly CreatureCastAttack DrainTheBlood = new(HumanoidCastAction, 4820915, 4.5f, 200, 16.0)
			{ Damage = 0, IntervalSeconds = 26.0, FirstSeconds = 4.9 };

		/// <summary>
		///     Jathred's Mark of the Life-Drinker (4832559: range 30, cast 1.5 s), at a player: 25.6 s apart from 21.6 s in,
		///     its Essence of the Life-Drinker (4832558) a median 362.
		/// </summary>
		public static readonly CreatureCastAttack MarkOfTheLifeDrinker = new(HumanoidCastAction, 4832559, 30f, 150, 0)
			{ HitSpellId = 4832558, Damage = 362, IntervalSeconds = 25.6, FirstSeconds = 21.6 };

		/// <summary>Jathred's Essence of the Life-Drinker (4832557: cast 4 s), on himself, once, 17.6 s in.</summary>
		public static readonly CreatureCastAttack EssenceOfTheLifeDrinker = new(HumanoidCastAction, 4832557, 0f, 400, 0)
			{ OnSelf = true, Damage = 0, FirstSeconds = 17.6, MaxCasts = 1 };

		/// <summary>Sethik Bloodblade's Incapacitate Foe (4934778: range 3, cast 2 s), on himself: 24.9 s apart from 4.9 s in; it snares.</summary>
		public static readonly CreatureCastAttack IncapacitateFoe = new(HumanoidCastAction, 4934778, 3f, 200, 22.0)
			{ OnSelf = true, Damage = 0, IntervalSeconds = 24.9, FirstSeconds = 4.9 };

		/// <summary>Sethik's Capture (4826762: range 15, cast 1.8 s), at a player: 33 s apart from 7 s in; no health record names it.</summary>
		public static readonly CreatureCastAttack Capture = new(HumanoidCastAction, 4826762, 15f, 180, 30.0)
			{ Damage = 0, IntervalSeconds = 33.0, FirstSeconds = 7.0 };

		/// <summary>Sethik's Blood Ward (4821484: cast 1.8 s), on himself, once, 15.5 s in.</summary>
		public static readonly CreatureCastAttack BloodWard = new(HumanoidCastAction, 4821484, 0f, 180, 30.0)
			{ OnSelf = true, Damage = 0, FirstSeconds = 15.5, MaxCasts = 1 };

		/// <summary>
		///     Sethik's Blood for the Blood God (4826764: cast 20 s, AreaRadius 30), on himself, once he is down to 10% of
		///     his health. All five rites captured in normal mode began at 1.2 to 8.7% and were cut short by the kill; the
		///     four epic ones, the same spells, began at 8.1 to 9.8% and ran whole. It pulses a median 489 unholy, and its
		///     landing kills him (<see cref="EpicDungeonKits.RitesDeath" />).
		/// </summary>
		public static readonly CreatureCastAttack BloodForTheBloodGod = EpicDungeonKits.EpicSethikRite with { ChannelPulse = EpicDungeonKits.RitePulse(489) };

		/// <summary>Medjian's own Blood for the Blood God (4928082), the same rite.</summary>
		public static readonly CreatureCastAttack MedjiansRite = EpicDungeonKits.EpicMedjianRite with { ChannelPulse = EpicDungeonKits.RitePulse(489) };

		/// <summary>Jathred's own Blood for the Blood God (4832563), the same rite.</summary>
		public static readonly CreatureCastAttack JathredsRite = EpicDungeonKits.EpicJathredRite with { ChannelPulse = EpicDungeonKits.RitePulse(489) };

		/// <summary>
		///     Jarl-Kosh the Lotus-Haunted (21086), a caster that never swings. Catalyze is left out: see
		///     <see cref="ConsumeLotusPowder" />. [V2: the Sepulcher captures, four fights of 56-83 s, the kill pulled at
		///     frame 35369.]
		/// </summary>
		private static readonly CreatureKit JarlKosh = new(false, true, 0, [PoisonousBarrageOpener, PoisonousBarrage, CorruptiveBlitz, ConsumeLotusPowder, PoisonousHelicoid]);

		/// <summary>
		///     A lotus copy of Jarl-Kosh (21284): Paralytic Toxin I (4927164) each second within 4 from 2.2 s after it rises,
		///     a median 259 poison; retail stacks it to V on a player who stays.
		/// </summary>
		private static readonly CreatureKit LotusCopy = Hazard(Pulse(4927452, 4927164, 4f, 259, DamageSchool.Poison, 1.0, 2.2));

		/// <summary>
		///     The Osseous Abomination (21087): melee and three casts, then from 66.5 s Seeing Red and the Pulverize it ends
		///     in. [V2: the Sepulcher captures, the kill pulled at frame 57778.]
		/// </summary>
		private static readonly CreatureKit OsseousAbomination = new(false, false, 0, [GroundSlam, CaveIn, ViolentSwipe])
			{ Phases = [new CreatureKitPhase(66.5, [SeeingRed, PulverizeV])], Script = new BossScript(null, []) };

		/// <summary>The rubble a Cave-in leaves (21180): Aftermath (4927178) each second within 3, a median 1,996 crushing.</summary>
		private static readonly CreatureKit CaveInRubble = Hazard(Pulse(4927176, 4927178, 3f, 1996, DamageSchool.Crushing, 1.0, 1.2));

		/// <summary>
		///     The Supernal Custodian of Yoth (21167): melee and Censure Outsider, with Forsaken Children of Yig (21090)
		///     coming in pairs at the room's two side doors every 20.2 s from 3 s in, and one at the Yoth-Gate every 20 s
		///     from 12.9 s. In two pairs of six retail sends a Forlorn Child (21091) in place of one. [V2: the Sepulcher
		///     captures, the Custodian pulled at frames 77983 and 49496.]
		/// </summary>
		private static readonly CreatureKit SupernalCustodian = new(false, false, 0, [SupernalCensureOutsider, ConjureYothGate, AssembleSupport, Reunion])
		{
			Script = new BossScript(null, [],
				new BossWave([21090, 21090], [new Vector3(411.3f, 173.9f, 273.4f), new Vector3(411.4f, 173.9f, 248.6f)], false, 3.0, 20.2))
			{
				Hazards = [new BossWave([21090], [new Vector3(417.5f, 173.9f, 261.1f)], false, 12.9, 20.0)]
			}
		};

		/// <summary>Medjian the Unholy (12127): Frost Bolts back to back, between which he seldom swings.</summary>
		private static readonly CreatureKit Medjian = new(false, false, 0, [FrostVoid, ForgottenSoul, SoulBinder, MedjiansRite, AbyssalFrostBolt]);

		/// <summary>Vral the Wrathful (12126): melee and five casts.</summary>
		private static readonly CreatureKit Vral = new(false, false, 0, [RitualistsShield, VralBleedingWounds, Invocation, ReignInBlood, BloodyTongue]);

		/// <summary>
		///     Jathred the Life-Drinker (12128): melee, three casts and his rite. His Sanguinary Revival came at a different
		///     time in each of the two fights captured, so it is left out.
		/// </summary>
		private static readonly CreatureKit Jathred = new(false, false, 0, [DrainTheBlood, EssenceOfTheLifeDrinker, MarkOfTheLifeDrinker, JathredsRite]);

		/// <summary>Sethik Bloodblade (10230): melee and four casts.</summary>
		private static readonly CreatureKit Sethik = new(false, false, 0, [IncapacitateFoe, Capture, BloodWard, BloodForTheBloodGod]);

		/// <summary>Every cast attack in the catalog, for the test that holds them to the spell rows.</summary>
		public static IReadOnlyList<CreatureCastAttack> AllCasts { get; } =
		[
			PoisonSpit, Flamestrike, Flameburst, LightningStrike, VitalShock, Rebuke, Smite, FrostSpike, Electrocute,
			SlaversBackhand, HopelessReality, Skullsplitter, Kneebreaker, TacticDefense, TacticProvoke, TacticFrenzy, SummonWorms,
			HypothermicTouch, JusticeOfYun, WatchfulEyeOfYun, GenerosityOfYun, DreamsOfYun, WrathOfTheEntity, ProjectingImage,
			AcquiringTargets, EntityPhotonBeam, KnockoutCleave, TotalKnockout, Vaporize, SilenceOfTheVoid, HolyRadiance, AidOfYag,
			PredatoryTorment, FuneralFlamesOpener, FuneralFlames, DarkFlames, Shockwave, Fireball,
			PoisonousHelicoid, PoisonousBarrageOpener, PoisonousBarrage, CorruptiveBlitz, ConsumeLotusPowder, GroundSlam, CaveIn, ViolentSwipe, SeeingRed,
			PulverizeV, CensureOutsider, SupernalCensureOutsider, ConjureYothGate, AssembleSupport, Reunion, Chide, ForlornChide, AbyssalFrostBolt, FrostVoid,
			ForgottenSoul, SoulBinder, RitualistsShield, VralBleedingWounds, Invocation, ReignInBlood, BloodyTongue, DrainTheBlood, MarkOfTheLifeDrinker,
			EssenceOfTheLifeDrinker, IncapacitateFoe, Capture, BloodWard, BloodForTheBloodGod, MedjiansRite, JathredsRite,
			AvatarAttack, AvatarSmite, AbjectDarkness, Eradicate, Primacy, Undertow, SpinesOfSet, ResplendentBeam, AvatarLaterAttack,
			LaterUndertow, LaterPrimacy, LaterSpinesOfSet, AvatarFinalAttack,
			AvatarFinalSmite, FinalPrimacy, FinalSpinesOfSet, Rapture, AbjectDarknessBurst, BaptismByFire, HorrorOfYig, Castigate, Censure,
			Tempest, AcidShedSkin, FireShedSkin, ChargeOrbs, AcidLacedOrb, FlameLacedOrb, ChaosLacedOrb, WhispersFromYuggoth, BadOmens,
			TheLightFantastic, TheColorOfMagic, Bioengineering, Alchemy, BurningSands, TotalDomination, GripOfBel, FlamesOfBel, DerketosRuin,
			ZelandraPhase, Rupture, HammerAndAnvil, ShurikenBlades, ShadowVisage, CallOfTheInfinite, DarkSpear, LostSouls,
			ManifestationOfInfinity, ViscousSeed, EthramFalAttack, Affliction, LivingLotus, LotusRegression, Syphon, AcidBreath, FireBreath,
			ConsumingMadness, ConsumingChaos, ShadowStrikes, AcidOrbBurst, FlameOrbBurst, ChaosOrbBurst,
			ExecutionersMark, ExecutionersMask, ExecutionerLightningStorm, StormIndestructible, StormLightning,
			.. CryptAndLairKits.Casts, .. BlackRingCitadelKits.Casts, .. StrongholdKits.Casts, .. JadeCitadelKits.Casts,
			.. FirstSealKits.Casts, .. IronTowerAndOutdoorKits.Casts, .. EpicDungeonKits.Casts, .. NamedBossKits.Casts,
			.. KhopshefKits.Casts, .. KunWhuKits.Casts, .. JadeCitadelInnerKits.Casts, .. BlackCastleKits.Casts, .. ConarchNightKits.Casts
		];

		private static readonly Dictionary<uint, CreatureKit> ByTemplate = new(new[]
			{ CryptAndLairKits.Kits, BlackRingCitadelKits.Kits, StrongholdKits.Kits, JadeCitadelKits.Kits, FirstSealKits.Kits, IronTowerAndOutdoorKits.Kits, EpicDungeonKits.Kits, NamedBossKits.Kits, KhopshefKits.Kits, KunWhuKits.Kits, JadeCitadelInnerKits.Kits, BlackCastleKits.Kits, ConarchNightKits.Kits }.SelectMany(k => k))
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
			// The pirates of the Uncharted Island, eight at a time: 536 hits on a level 40 player took 14.9 to 28.4, 19.5 on
			// average, through armour that took 6 to 7% off a swing. A level 41 creature's own hit there is 82.
			[UnchartedIslandCatalog.Pirate] = new(false, false, 0, []) { SwingPercent = 25 },
			[20930] = Saddur,
			[20931] = Strom,
			[20929] = Mithrelle,
			[20933] = LuZhi,
			[20915] = Entity,
			[21042] = new(false, false, 0, [TotalKnockout, KnockoutCleave]), // Apotheosis of Yag: melee and two cleaves
			[21043] = new(false, false, 0, [SilenceOfTheVoid, Vaporize]), // Xenomaster of Yag: melee, a bolt and a nova
			[21044] = new(false, false, 0, [AidOfYag, HolyRadiance]), // Vivifier of Yag: melee and a holy burst
			[21034] = new(false, false, 0, [PredatoryTorment]), // Summoned Chill Crawler
			[21508] = BlackDragon,
			[21549] = BlackOneExecutioner,
			[21558] = ExecutionerStorm,
			// The Slithering Chaos (map 3078).
			[22781] = HallZealot,
			[22778] = new(false, false, 0, [Tempest]), // Zealot of Yig
			[21179] = new(false, false, 0, [Tempest]), // Zealot of Yig
			[22779] = new(false, false, 0, [Castigate]), // Apostle of Yig
			[22785] = new(false, false, 0, [Castigate]), // Apostle of Yig
			[21176] = new(false, false, 0, [Castigate]), // Apostle of Yig
			[22780] = new(false, false, 0, [Censure]), // Disciple of Yig
			[21178] = new(false, false, 0, [Censure]), // Disciple of Yig
			[21306] = AvatarFirstForm,
			[21307] = AvatarVoid,
			[21310] = AvatarLastVoid,
			[22776] = AvatarBombardment,
			[21311] = AvatarSecondForm,
			[21319] = AvatarLastForm,
			// The Palace of Cetriss (map 3082).
			[22210] = new(false, false, 0, [AcidShedSkin, AcidBreath]) // Acid-Hide Yothian: its Acidic Meltdown each second round it
				{ Aura = Pulse(5051633, 5051633, 10f, 156, DamageSchool.Poison, 1.0, 1.0) },
			[22209] = new(false, false, 0, [FireShedSkin, FireBreath]) // Char-Hide Yothian: its Charred each second round it
				{ Aura = Pulse(5051640, 5051640, 10f, 148, DamageSchool.Fire, 1.0, 1.0) },
			[22230] = AcidPool,
			[22228] = FirePool,
			[22231] = AcidBreathLane,
			[22229] = FireBreathLane,
			[22211] = Whisperer,
			[22212] = new(false, false, 0, [TheLightFantastic, TheColorOfMagic, Bioengineering, Alchemy]), // Emerald Leviathan
			[22253] = LightFantasticEmitter,
			[22254] = ColorOfMagicBeam,
			[22257] = BioModifiedSpore,
			[22258] = AlchemicalLeviathan,
			[22213] = Igneous,
			[22263] = RisingRockNorth,
			[22264] = RisingRockMiddle,
			[22265] = RisingRockSouth,
			[22266] = StoneSpear,
			[22267] = SandStorm,
			[21862] = Zelandra,
			[21861] = new(false, false, 0, [HammerAndAnvil]), // Heng Shih
			[21863] = new(false, false, 0, [ShadowVisage, ShurikenBlades]), // Neesa
			[22273] = NeesaBlades,
			[22272] = NeesaShadow,
			[22270] = CourtyardLotus,
			[22782] = TreasureChest, // The Avatar's Treasures
			[22783] = TreasureChest,
			[22784] = TreasureChest,
			[22216] = Cetriss,
			[22280] = FacelessWail,
			[22285] = new(true, true, 0, [ConsumingMadness]), // Faceless Form
			[22284] = new(true, true, 0, [ConsumingChaos]), // Faceless Form
			[22217] = EthramFal,
			[22297] = LotusSpore,
			[22348] = LotusMortar,
			[22292] = CorrodingSporeCloud,
			// The Sepulcher of the Wyrm (map 3077).
			[21086] = JarlKosh,
			[21284] = LotusCopy,
			[21087] = OsseousAbomination,
			[21180] = CaveInRubble,
			[21088] = new(false, false, 0, [CensureOutsider]), // Custodian of Yoth: melee and Censure Outsider
			[21167] = SupernalCustodian,
			[21090] = new(false, false, 0, [Chide]), // Forsaken Child of Yig
			[21091] = new(false, false, 0, [ForlornChide]), // Forlorn Child of Yig
			// The Caravan Raider's Hideout (map 3033).
			[12127] = Medjian,
			[12126] = Vral,
			[12128] = Jathred,
			[10230] = Sethik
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
			.SelectMany(k => new[] { k.Summon?.TemplateId }.Concat(k.Script?.DeathSpawns?.Select(d => (uint?)d.TemplateId) ?? [])
				.Append(k.Script?.NextForm?.TemplateId)
				.Concat(k.Script?.HealthSpawns.Select(s => (uint?)s.TemplateId) ?? [])
				.Concat(k.Script?.Wave?.TemplateIds.Select(t => (uint?)t) ?? [])
				.Concat(k.Script?.Hazards.SelectMany(h => h.TemplateIds).Select(t => (uint?)t) ?? [])
				.Concat(k.Casts.Concat(k.Phases.SelectMany(p => p.Casts)).Select(c => c.Summon is { OneOf.Count: 0 } summon ? summon.TemplateId : (uint?)null)))
			.OfType<uint>()
			.Distinct();

		/// <summary>The kit for a template, or null for a creature with nothing beyond its stat core.</summary>
		public static CreatureKit? For(uint templateId)
		{
			return ByTemplate.GetValueOrDefault(templateId);
		}
	}
}
