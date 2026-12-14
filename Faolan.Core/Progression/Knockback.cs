using System;
using System.Numerics;

namespace Faolan.Core.Progression
{
	/// <summary>
	///     Knockback: the server shoving an entity along a segment it did not ask to walk. Pure geometry plus
	///     resistance, so it is testable without a world.
	/// </summary>
	/// <remarks>
	///     <para>
	///         The wire side is decoded and byte-exact (<c>MoveTaskNodes.ForcedMove</c>, mode 0x05, plus the stagger and
	///         recovery behaviour records in <c>KnockbackAnimations</c>); <c>KnockbackService</c> sends it. The corpus holds
	///         918 forced moves, and the distance is a property of the victim: an NPC slides 1.80 (611 of the 636 that
	///         move at all; 25 slide 0.60 and 236 more stagger in place), a player 3.00 (33 of 48, from NPC and PvP
	///         attackers alike; the rest scatter between 0.4 and 5.2). The push runs along the attacker-to-victim ray, not the attacker's facing: in
	///         [V2: NecroL80_mage-necromancer_login_gameplay_annotated_3.tshark.json frame 7790, annotated "got
	///         knockedback"] the attacker-to-victim distance goes 3.255 to 6.255, exactly the displacement.
	///     </para>
	///     <para>
	///         <see cref="ResistanceDivisor" /> is an invention and is flagged as such. The stat
	///         <c>KnockbackResistance</c> (0x040D, LDB 1037) exists and is obviously meant to reduce this, but no captured
	///         victim's value is known, so no scaling curve can be derived from the corpus at all. A linear falloff is the
	///         least surprising shape; it is here so the stat is read rather than ignored, and it should be replaced the
	///         moment a knockback is captured against two characters with different resistances. Until then, do not
	///         quote it as decoded.
	///     </para>
	/// </remarks>
	public static class Knockback
	{
		/// <summary>
		///     The spell retail applies to the victim at the instant of the knockback - the database names it
		///     "Knockback immunity". Applying it is capture-backed; what it guards (presumably chained knockbacks
		///     inside its window) is not.
		/// </summary>
		public const uint ImmunitySpellId = 4784832;

		/// <summary>How far a player victim slides: the modal 3.00 (33 of the 48 captured player knockbacks).</summary>
		public const float PlayerDistance = 3.0f;

		/// <summary>How far an NPC victim slides: 1.80 on 611 of the 636 captured NPC knockbacks that move it.</summary>
		public const float NpcDistance = 1.8f;

		/// <summary>
		///     How long the slide runs: the forced move's duration word (1.0 on all 918 captured forced moves). An NPC victim
		///     stays down longer than this: its body's <c>KnockbackActionSet.DownSeconds</c>.
		/// </summary>
		public const float SlideSeconds = 1.0f;

		/// <summary>
		///     When the victim's recovery animation follows the stagger: the median over the captured NPC knockbacks (p10 0.31,
		///     p90 0.41 s).
		/// </summary>
		public const double RecoverSeconds = 0.35;

		/// <summary>
		///     When the SetPosIIR pins a player victim at the destination: 1.68 and 1.77 s after the forced move in the two
		///     captures that hold one. An NPC victim gets no SetPos at all.
		/// </summary>
		public const double PlayerPinSeconds = 1.7;

		/// <summary>
		///     "Successful Knockback" (0x10B1A6), the marker retail applies to the attacker as a self-buff with every knockback
		///     it lands (15-17 barbarian frame 4020, one per victim of a Clobber).
		/// </summary>
		public const uint SuccessfulKnockbackSpellId = 0x10B1A6;

		/// <summary>
		///     [V0] Resistance at which the distance is halved. Invented - see the remarks on <see cref="Knockback" />.
		///     Chosen large enough that a character with no resistance stat is unaffected.
		/// </summary>
		public const float ResistanceDivisor = 1000f;

		/// <summary>
		///     Where <paramref name="target" /> ends up when knocked back by something at <paramref name="source" />.
		///     The push is horizontal - the Y of the result is the target's own, because the caller is expected to
		///     ground-snap it (a knockback that ignores terrain drops players through the floor or into a wall).
		/// </summary>
		/// <param name="resistance">The victim's <c>KnockbackResistance</c> at wire scale; 0 = none.</param>
		public static Vector3 Resolve(Vector3 source, Vector3 target, float distance = PlayerDistance, uint resistance = 0)
		{
			var scaled = distance * ResistanceScale(resistance);
			if (scaled <= 0f)
				return target;

			// Horizontal only: the Y component is deliberately dropped before normalising, so a knockback from an
			// attacker standing above or below does not launch the victim vertically.
			var away = new Vector3(target.X - source.X, 0f, target.Z - source.Z);
			var length = away.Length();

			// Degenerate: attacker and victim on the same spot. There is no "away" to push along, so nothing happens -
			// which is better than picking an arbitrary direction and teleporting the victim somewhere surprising.
			if (length < 1e-4f)
				return target;

			away /= length;
			return new Vector3(target.X + away.X * scaled, target.Y, target.Z + away.Z * scaled);
		}

        /// <summary>
        ///     The fraction of the nominal distance a victim with this resistance actually travels, in [0, 1].
        /// </summary>
        public static float ResistanceScale(uint resistance)
		{
			if (resistance == 0)
				return 1f;

			return Math.Clamp(ResistanceDivisor / (ResistanceDivisor + resistance), 0f, 1f);
		}
	}
}
