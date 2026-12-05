using System.Collections.Generic;
using System.Linq;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     A creature's own cast attack: the ability it casts at its target instead of swinging, from a fixed spot.
	/// </summary>
	/// <param name="ActionId">The <c>Magic:Attack</c> record's bcc_action_id, the cast animation.</param>
	/// <param name="SpellBaseId">The ability the cast and its health record name.</param>
	/// <param name="Range">How far the creature casts from, in world units.</param>
	/// <param name="ActivationCentiseconds">The cast time, stated on the wire in centiseconds: begin to complete.</param>
	/// <param name="RecoverySeconds">How long after a cast lands the next one begins.</param>
	/// <param name="Lead">The tail's lead word (<c>BehaviorAnimations.NpcMagicAttack</c>).</param>
	public sealed record CreatureCastAttack(uint ActionId, uint SpellBaseId, float Range, ushort ActivationCentiseconds, double RecoverySeconds, uint Lead)
	{
		public double CastSeconds => ActivationCentiseconds / 100.0;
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
	/// <param name="CastAttack">Its cast attack, or null for a creature that swings.</param>
	/// <param name="Summon">The minions it calls on engaging, or null.</param>
	public sealed record CreatureKit(bool Rooted, CreatureCastAttack? CastAttack, CreatureSummon? Summon);

	/// <summary>
	///     The creature kits read off retail captures, by NPC template id.
	/// </summary>
	/// <remarks>
	///     Nothing the importer harvests carries these. A rooted creature is one no capture ever moved, a cast attack is
	///     the <c>Magic:Attack</c> record pair and the health record naming its ability, and a summon is the spawn that
	///     lands in the same frame as the creature's first lock on a player.
	/// </remarks>
	public static class CreatureKits
	{
		/// <summary>
		///     The Flesheater's Poison Spit, from the 5-10 Bearshaman capture on map 4020 [V1: 5-10 Bearshaman
		///     frames 49249/49335]. Every Flesheater cast is action 66765 with a 2.5 s activation (begin at 1695.5,
		///     complete and the Poison Spit health record at 1698.0), and the next begins about 5 s after the last lands
		///     (1698.0 to 1702.9, 1705.4 to 1710.6, 1713.1 to 1718.6). The 20 m range is the spell's own.
		/// </summary>
		public static readonly CreatureCastAttack PoisonSpit = new(66765, 3187858, 20f, 250, 5.0, 45);

		/// <summary>
		///     Two Lesser Feeders (template 13921), about 15 units off, the moment a Flesheater locks onto a player. All
		///     20 captured Lesser Feeder spawns are these summons; the pairs land 14-16 units from their Flesheater and
		///     swing at once.
		/// </summary>
		public static readonly CreatureSummon LesserFeeders = new(13921, 2, 15f);

		/// <summary>
		///     The Flesheater: rooted at its spawn (no move record for any Flesheater handle in the corpus, only the
		///     StopIIR at its spawn), spitting poison, calling two Lesser Feeders. The three templates share the race,
		///     model and super family; 9503 is the one captured fighting.
		/// </summary>
		private static readonly CreatureKit Flesheater = new(true, PoisonSpit, LesserFeeders);

		private static readonly Dictionary<uint, CreatureKit> ByTemplate = new()
		{
			[9503] = Flesheater,
			[14688] = Flesheater,
			[15097] = Flesheater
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
