using System.Collections.Generic;
using System.Linq;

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

		/// <summary>From one begin to the earliest next begin of the same spell: the cast time, then the recast.</summary>
		public double CycleSeconds => CastSeconds + RecastSeconds;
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
		/// <summary>How far its longest-reaching cast goes, or 0 for a kit with none.</summary>
		public float CastRange => Casts.Count == 0 ? 0f : Casts.Max(c => c.Range);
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

		/// <summary>Every cast attack in the catalog, for the test that holds them to the spell rows.</summary>
		public static IReadOnlyList<CreatureCastAttack> AllCasts { get; } =
			[PoisonSpit, Flamestrike, Flameburst, LightningStrike, VitalShock, Rebuke, Smite, FrostSpike, Electrocute];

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
			[4887] = new(false, false, MixedCastGapSeconds, [Electrocute])
		};

		/// <summary>
		///     The types that exist only as a kit's summons. A stored placement of one is a capture of the summon, not a
		///     creature standing in the world, and the zone load skips it.
		/// </summary>
		public static IEnumerable<uint> SummonedTemplateIds => ByTemplate.Values.Select(k => k.Summon?.TemplateId).OfType<uint>().Distinct();

		/// <summary>The kit for a template, or null for a creature with nothing beyond its stat core.</summary>
		public static CreatureKit? For(uint templateId)
		{
			return ByTemplate.GetValueOrDefault(templateId);
		}
	}
}
