using System;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Combat;

namespace Faolan.GameServer.Combat
{
	/// <summary>
	///     How an NPC's attack is stated on the wire: the behaviour it performs and the <c>bcc_action_id</c> that names
	///     the swing animation for each of the five directions.
	/// </summary>
	/// <remarks>
	///     <para>
	///         The action id is the animation, and the client plays only an id from a family the creature can perform.
	///         Every family is exactly five ids, one per direction, with no exceptions (1-10 barbarian capture, every
	///         plain NPC swing: action id against the hit result's direction code). An id from another body's family
	///         plays nothing, so an ape sent a humanoid's two-handed overhead stands still while the hit lands.
	///     </para>
	///     <para>
	///         Which family is the weapon's for an armed NPC and the body's for an unarmed one: a beast (ape, panther)
	///         and an unarmed humanoid (Slave of Acheron, Flesheater) swing different <c>CombatUnarmed</c> families.
	///     </para>
	/// </remarks>
	/// <param name="Behavior">The attack behaviour: <c>CombatMelee</c>, <c>CombatUnarmed</c> or <c>CombatRanged</c>.</param>
	/// <param name="Actions">
	///     The action id per <see cref="SwingDirection" />, in enum order: upper left, upper right, overhead, lower
	///     left, lower right.
	/// </param>
	public sealed record NpcSwing(BehaviorId Behavior, uint[] Actions)
	{
		// Each table is in SwingDirection order (UL, UR, Overhead, LL, LR), read off the capture's direction codes
		// 0xC9..0xCD on the 1-10 barbarian capture's plain NPC swings.
		public static readonly NpcSwing TwoHandEdge = new(BehaviorId.CombatMelee, [41906, 41907, 41908, 41909, 41910]);
		public static readonly NpcSwing TwoHandBlunt = new(BehaviorId.CombatMelee, [48878, 48877, 48876, 48875, 48874]);
		public static readonly NpcSwing Dagger = new(BehaviorId.CombatMelee, [49732, 49730, 49728, 49733, 49731]);
		public static readonly NpcSwing DualOneHand = new(BehaviorId.CombatMelee, [43809, 43807, 43805, 43810, 43808]);
		public static readonly NpcSwing Polearm = new(BehaviorId.CombatMelee, [41813, 41815, 41814, 41811, 41812]);
		public static readonly NpcSwing UnarmedHumanoid = new(BehaviorId.CombatUnarmed, [195858, 195856, 195857, 195861, 195860]);
		public static readonly NpcSwing UnarmedBeast = new(BehaviorId.CombatUnarmed, [215362, 215363, 215359, 215360, 215358]);
		public static readonly NpcSwing Ranged = new(BehaviorId.CombatRanged, [77815, 77814, 77817, 77813, 77816]);

		/// <summary>
		///     The swing for a humanoid weapon whose family this capture does not pin down (a one-hander alone or with a
		///     shield). It is the two-handed blunt family, the one every melee mob sent before families were modelled.
		/// </summary>
		public static readonly NpcSwing ArmedFallback = TwoHandBlunt;

		/// <summary>The action id for a swing from <paramref name="direction" />.</summary>
		public uint ActionFor(SwingDirection direction)
		{
			return Enum.IsDefined(direction)
				? Actions[(int)direction]
				: throw new ArgumentOutOfRangeException(nameof(direction), direction, "unknown swing direction");
		}
	}
}
