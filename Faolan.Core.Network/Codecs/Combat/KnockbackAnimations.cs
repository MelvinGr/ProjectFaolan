using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Protobuf;

namespace Faolan.Core.Network.Codecs.Combat
{
	/// <summary>
	///     The two <see cref="BehaviorControlCenterIIR" /> records that animate a knockback victim, as value factories: the
	///     stagger that plays while the forced-move MoveTask slides it, and the recovery that stands it back up.
	/// </summary>
	/// <remarks>
	///     <para>
	///         Both ride the <see cref="BehaviorId.Transition" /> slot at sequence 0x0004 with args
	///         <c>{f1 = action, f3 = the victim's command counter, f5 = 8, f6 = 0, [f12 = activation]}</c> and a five-word
	///         tail. Retail sends the stagger in the same instant as the forced move (641 humanoid, 145 creature-rig and 81
	///         quadruped records across the corpus), and the recovery ~0.35 s later (p10 0.31 s, p90 0.41 s over 640
	///         NPC knockbacks). Without the stagger the client slides a standing model, and the victim seems to warp.
	///     </para>
	///     <para>
	///         The action ids belong to the victim's skeleton, since the client plays an action only from a family the
	///         skeleton has; the server picks them per body (<c>NpcBodies.KnockbackActions</c>). The tails differ in one
	///         word, the stagger's lead, which is 4 on the creature rig and 0 on the other two.
	///     </para>
	/// </remarks>
	public static class KnockbackAnimations
	{
		/// <summary>The args flags word both records carry.</summary>
		private const uint Flags = 8;

		/// <summary>
		///     The stagger: <c>[u32 lead][u32 4][u32 0x18][u32 0][u32 0]</c>. Byte-exact against the 15-17 barbarian
		///     capture frame 4020 (Violent Pirate 0x1abeb, action 41938, counter 22).
		/// </summary>
		public static BehaviorControlCenterIIR Stagger(uint victim, uint actionId, uint counter, uint lead, uint? activation = null)
		{
			using var tail = new FaolanStream();
			tail.WriteUInt32(lead).WriteUInt32(4).WriteUInt32(0x18).WriteUInt32(0).WriteUInt32(0);
			return Record(victim, actionId, counter, activation, tail.ToArray());
		}

		/// <summary>
		///     The recovery: <c>[u32 4][u32 4][u32 0][u32 0x18][u32 0]</c>, the same on every body. Byte-exact against the
		///     15-17 barbarian capture frame 4025 (Violent Pirate 0x1abeb, action 41376, counter 23, activation 317).
		/// </summary>
		public static BehaviorControlCenterIIR Recover(uint victim, uint actionId, uint counter, uint? activation)
		{
			using var tail = new FaolanStream();
			tail.WriteUInt32(4).WriteUInt32(4).WriteUInt32(0).WriteUInt32(0x18).WriteUInt32(0);
			return Record(victim, actionId, counter, activation, tail.ToArray());
		}

		private static BehaviorControlCenterIIR Record(uint victim, uint actionId, uint counter, uint? activation, byte[] tail)
		{
			var message = new CommandMessage
			{
				BccActionId = actionId,
				CommandqueueServerId = counter,
				Flags = Flags,
				ExecutionStatus = 0
			};
			if (activation is { } a)
				message.ActivationTime = a;

			return new BehaviorControlCenterIIR(victim, BehaviorAnimations.SeqBegin, (uint)BehaviorId.Transition, message.ToProtobuf(), tail);
		}
	}
}
