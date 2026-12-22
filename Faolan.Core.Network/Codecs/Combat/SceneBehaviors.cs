using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Constants;
using Faolan.Core.Protobuf;

namespace Faolan.Core.Network.Codecs.Combat
{
	/// <summary>
	///     The behaviour records a scripted quest scene drives its actors with, as value factories for
	///     <see cref="BehaviorControlCenterCodec" />: an emote held until it is cut off, the abort that cuts it, a
	///     transition with its bound tail, and a creature's unarmed swing at another NPC.
	/// </summary>
	/// <remarks>
	///     Every shape is Kira's Crypt's (quest 10223), a level 21-22 barbarian capture, frames 63750-63861, and is
	///     golden-tested against those bodies. What the records' undecoded words mean is stated where they are taken as
	///     parameters; the factories only fix the words every captured record of the shape carries.
	/// </remarks>
	public static class SceneBehaviors
	{
		/// <summary>The flags an emote begin, a transition and a swing carry.</summary>
		private const uint BeginFlags = 0x18;

		/// <summary>The flags an emote abort carries.</summary>
		private const uint AbortFlags = 0x1C;

		/// <summary>
		///     An emote that plays until it is aborted: the begin without the activation time an ambient emote states
		///     (<see cref="BehaviorAnimations.AmbientEmote" />). Raboz's 42095 and 44659 (frames 63793, 63824).
		/// </summary>
		public static BehaviorControlCenterIIR EmoteHeld(uint actor, uint animationId, uint phase)
		{
			return BehaviorAnimations.Registration(actor, (uint)BehaviorId.Emote, animationId, phase, BeginFlags, 0);
		}

		/// <summary>
		///     The abort of a held emote, at wire seq 0x0007 with the begin's own phase. <paramref name="animRandom" /> is
		///     field 4, which the abort carries and the begin does not; its meaning is not decoded (frame 63860 carries
		///     1032284393).
		/// </summary>
		public static BehaviorControlCenterIIR EmoteAbort(uint actor, uint animationId, uint phase, uint animRandom)
		{
			return BehaviorAnimations.Registration(actor, (uint)BehaviorId.Emote, animationId, phase, AbortFlags, 0, field4: animRandom, form: BehaviorAnimations.SeqAbort);
		}

		/// <summary>
		///     A transition in slot 1 with its 20-byte bound tail (<c>[boundA][boundB][12 x 00]</c>) and, when given, its
		///     activation time. The player's 71477 as the camera takes over (bound 1/0x48, 10 cs, frame 63778) and
		///     Glath-Gorleg's 16878 as he arrives at Raboz (bound 4/1, frame 63836). The bound words are not decoded.
		/// </summary>
		public static BehaviorControlCenterIIR Transition(uint actor, uint behaviorId, uint phase, uint? activationTime, uint boundA, uint boundB)
		{
			return BehaviorAnimations.Registration(actor, (uint)BehaviorId.Transition, behaviorId, phase, BeginFlags, 0, field12: activationTime, boundA: boundA, boundB: boundB);
		}

		/// <summary>
		///     A creature's unarmed swing at another NPC that does no damage: the Combat:Unarmed record of an NPC swing
		///     (<see cref="BehaviorAnimations.NpcAttackAck(uint, uint, uint, uint, uint, uint, uint, uint, byte, uint, uint, uint)" />)
		///     aimed at <paramref name="victim" />, with the result record the scene states. Glath-Gorleg's 195856 on Raboz
		///     (frame 63837) carries damage 0 and result codes 0xCA / 3 / 3 / 22, and no DamageResult follows it.
		/// </summary>
		public static BehaviorControlCenterIIR UnarmedSwing(uint attacker, uint victim, uint swingId, uint counter, uint rechargeTime, uint activationTime, BehaviorAcks.HitResult result)
		{
			var args = new CommandMessage
			{
				BccActionId = swingId,
				CommandqueueServerId = counter,
				Flags = BeginFlags,
				ExecutionStatus = 0,
				Target = new ProtoID32 { Type = EntityClass.Character, Instance = victim },
				RechargeTime = rechargeTime,
				ActivationTime = activationTime
			}.ToProtobuf();

			return new BehaviorControlCenterIIR(attacker, BehaviorAnimations.NpcMeleeAckSeq, (uint)BehaviorId.CombatUnarmed, args, BehaviorAcks.HitResultBlock([], [result]));
		}
	}
}
