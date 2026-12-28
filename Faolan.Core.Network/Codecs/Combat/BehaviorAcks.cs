using System;
using System.Collections.Generic;
using System.Linq;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Constants;
using Faolan.Core.Protobuf;

namespace Faolan.Core.Network.Codecs.Combat
{
	/// <summary>
	///     The echo-ack forms of <see cref="BehaviorControlCenterIIR" />, as value factories: retail acks a client behaviour
	///     request by echoing it back with field 3 (the phase) spliced in and a 12-byte pad, or an equip identity block.
	/// </summary>
	/// <remarks>
	///     Not a codec: the whole family is "take the client's own record and send it back changed", so the input is a
	///     parsed request rather than loose fields, and <see cref="BehaviorControlCenterCodec" /> is both the reader and the
	///     writer. Byte-exact in BehaviorAckTests / BehaviorPhaseFieldTests; CombatService owns the FSM and the send.
	/// </remarks>
	public static class BehaviorAcks
	{
		/// <summary>
		///     The behaviours whose echoed tail takes 12 zero bytes of padding. Pairing each c2s request with its s2c ack
		///     across every login capture, only the two hand-weapon attack commands pad an echoed tail: Combat:Melee (0x0F,
		///     +12 in 85 acks) and Combat:Unarmed (0x11, +12 in 3). Every other behaviour echoes the tail unchanged - +0
		///     across 25 acks for Transition (0x01), 87 for Magic:Attack (0x04), 174 for UseCharacter (0x16, talk), 66 for
		///     UseDynel (0x12, the bench-sit), 15 for ObjectInteraction (0x2A, the sit animation) and 13 for Equip/Mount
		///     (0x09/0x0A). The much larger 0x0F deltas (53, 94, ...) belong to the separate result-block ack for a targeted
		///     hit, not to this echo path.
		/// </summary>
		/// <remarks>
		///     Padding a behaviour that does not take a pad makes the ack 8-12 bytes too long and the client rejects the
		///     record outright: it parses to the end of what it expects, reads the leftovers as a fresh IIR and finds a type
		///     hash of 0 ("Entry with hash 0 was not found ... datasize left in stream=8, raw=70").
		///     <para>
		///         Combat:Melee, :Ranged and :Unarmed share one tail family, but this list stays at the measured two: the
		///         corpus holds no padded Combat:Ranged (0x10) echo to justify adding it.
		///     </para>
		///     <para>
		///         A replaced tail (<c>tailOverride</c>) is a different shape and always pads: the equip/unequip acks build a
		///         bespoke identity-block tail whose captured form ends in those 12 zero bytes (BehaviorAckTests, behaviour
		///         0x09). The pad follows the tail's provenance - echoed or replaced - not the behaviour id alone.
		///     </para>
		/// </remarks>
		private static readonly uint[] PaddedTailBehaviors = [(uint)BehaviorId.CombatMelee, (uint)BehaviorId.CombatUnarmed];

		/// <summary>The shortest request this can read: the header through the args length, with empty args.</summary>
		private const int MinimumRequestLength = 26;

		/// <summary>
		///     The cast-interrupt abort. When the client cancels an in-flight cast (CastSpell state 2, sent when the player
		///     moves mid-cast, ground-target AoE included), retail answers with a single state 0x0007 record that drops the
		///     cast bar, cancels the animation and pops the client's "Interrupted" floating text - there is no separate
		///     feedback packet, the client generates that from this record.
		/// </summary>
		/// <remarks>
		///     Byte-exact against NecroL80_..._cast-interupt (idx988 begin + idx1006 cancel -> idx1013): the begin's args
		///     with the phase field spliced in after field 2, carried at wire seq 0x0007, with the cancel's tail (which holds
		///     the client's interrupt marker) and its trailing c2s direction byte cleared to 0x00. Only the args are
		///     begin-specific and are held on the session as PendingCastArgs; the behaviour id and tail come from the cancel
		///     packet in hand, and the behaviour id is the same either way.
		/// </remarks>
		public static BehaviorControlCenterIIR CastInterruptAbort(byte[] beginArgs, byte[] cancelPayload, uint instance, uint phase)
		{
			var cancel = ParseRequest(cancelPayload);

			var tail = cancel.Tail.ToArray(); // a fresh copy - safe to mutate
			if (tail.Length > 0)
				tail[^1] = 0x00; // s2c direction byte (the c2s cancel carried 0x01)

			return new BehaviorControlCenterIIR(instance, AbortSeq, cancel.BehaviorId, InsertBehaviorPhaseField(beginArgs, phase), tail);
		}

		/// <summary>
		///     The abort for an object action the client cancels - a quest pickup's gather, which the client drops the
		///     moment the player moves and reports as ObjectInteraction phase 0x0002.
		/// </summary>
		/// <remarks>
		///     Retail's answer is the cancel itself, carried at seq 0x0007 with the client's <c>anim_random</c> (field 4)
		///     dropped and its tail, the gather's own, echoed unchanged. Byte-exact against both captured pairs in a 5-10
		///     bear shaman capture (6345 -&gt; 6352, 97338 -&gt; 97343). The args round-trip through
		///     <see cref="CommandMessage" />, which writes them back in field order, as the client sent them.
		/// </remarks>
		public static BehaviorControlCenterIIR ObjectActionCancelAbort(byte[] cancelPayload, uint instance)
		{
			var cancel = ParseRequest(cancelPayload);
			var message = cancel.Args.FromProtobuf<CommandMessage>();
			message.ResetAnimRandom();

			return new BehaviorControlCenterIIR(instance, AbortSeq, cancel.BehaviorId, message.ToProtobuf(), cancel.Tail.ToArray());
		}

		/// <summary>
		///     The same abort for a cast the server opened rather than the client - today only Rest.
		/// </summary>
		/// <remarks>
		///     This needs its own entry point because <see cref="InsertBehaviorPhaseField" /> assumes the begin came from the
		///     client: a c2s cast's <paramref name="beginArgs" /> already carry field 2 (the client's command id), so the
		///     splice only has to add field 3. A server-built begin (BehaviorAnimations.RestCast) carries field 3 - its phase
		///     - and no field 2 at all, so splicing would overwrite the phase with the command id, giving
		///     <c>08c0e80a 18c1843d 2808...</c> where retail sends <c>08c0e80a 10c5843d 1808 2808...</c>; the client will not
		///     pair that with the begin and the cast bar stays up.
		///     <para>
		///         Here the begin's own phase is kept and the cancel's command id goes to field 2, which is retail's frame 927
		///         in NecroL80_..._cast-general-abilities (begin 867 seq 0x0004 -> cancel 921 seq 0x0002 -> this). Round-tripping
		///         through <see cref="CommandMessage" /> is safe for these args specifically because this side built them from
		///         one, so there is no captured byte layout to preserve.
		///     </para>
		/// </remarks>
		public static BehaviorControlCenterIIR ServerCastInterruptAbort(byte[] beginArgs, byte[] cancelPayload, uint instance, uint clientCommandId)
		{
			var cancel = ParseRequest(cancelPayload);

			var tail = cancel.Tail.ToArray();
			if (tail.Length > 0)
				tail[^1] = 0x00;

			var message = beginArgs.FromProtobuf<CommandMessage>();
			message.CommandqueueClientId = clientCommandId;

			return new BehaviorControlCenterIIR(instance, AbortSeq, cancel.BehaviorId, message.ToProtobuf(), tail);
		}

		/// <summary>
		///     The completion answer to a combo finisher's report (the client's form-0x0002 <c>Combat:Melee</c> record),
		///     for a report that arrives once the finisher's <c>activation_time</c> has run: seq 0x000F, the report's args
		///     with <c>flags</c> (field 5) 10 -> 14 and a fresh <c>anim_random</c> (field 4), and the finisher's ack tail.
		/// </summary>
		/// <remarks>
		///     <para>
		///         The report is not a new swing: it is the client handing back the finisher's ack with
		///         <c>anim_random</c> added, and the client waits for the answer to close the command. Left unanswered, or
		///         answered as a swing (seq 3, which the client logs as "Control.IIR - Unknown Action Command: 3"), the
		///         command never leaves its queue, which fills ("Control - CommandQueue is full") and stops sending swings
		///         for seconds.
		///     </para>
		///     <para>
		///         Which answer retail sends is decided by time, not by whether the finisher landed: across the 86 reports
		///         in the local barbarian and bear shaman captures, every report that reached the server before the
		///         finisher's own <c>activation_time</c> (its request's field 12) had run since that request got
		///         <see cref="ComboReportAbort" /> (32), and every later one got a completion (54), with no exception
		///         in either direction. This form is 52 of the 54; the other 2 are <see cref="ExpiredReportEcho" />, the
		///         answer once the <c>recharge_time</c> has run as well. Byte-exact on the args against a Vicious Strike I completion
		///         (1-10 barbarian, 05:42:34.547 report / 34.628 answer).
		///     </para>
		///     <para>
		///         Retail's answer tail is the ack's, except that above selector 1 (middle word 1) the extra word carries
		///         the selector itself. This server's acks are always selector 1, so the ack's tail is re-sent as is.
		///     </para>
		///     <para>
		///         A landed unarmed swing reports the same way (<c>Combat:Unarmed</c>, 1-5 ranger fr6966 -> fr6971), and its
		///         answer is the same completion under its own behaviour id, except that the unarmed report carries no
		///         <c>anim_random</c> and neither does retail's answer. So <c>anim_random</c> is refreshed only on a report
		///         that carries one.
		///     </para>
		///     <para>
		///         A shot reports the same way (<c>Combat:Ranged</c>) and the same rule decides its answer: of the 65
		///         ranged reports in the corpus whose request is captured too, all 57 that came up to 1.11 s after the
		///         request got the abort and all 8 from 1.20 s on this completion, on shots whose <c>activation_time</c> is
		///         1.14 s. The tail is the begin's in all 65, and a plain shot's report carries no <c>anim_random</c>. A bow
		///         combo's report is answered alike: in the 1-12 ranger capture 6 early ones got the abort, 9 later ones
		///         this completion and the 2 latest the echo.
		///     </para>
		/// </remarks>
		/// <param name="ackTail">The tail of the ack this server sent for the finisher.</param>
		/// <param name="commandNumber">See <see cref="ComboReportAbort" />.</param>
		public static BehaviorControlCenterIIR ComboCompletionAck(byte[] rawPayload, uint instance, uint animRandom, byte[] ackTail, uint commandNumber = 0)
		{
			return ComboReportAnswer(rawPayload, instance, animRandom, ackTail, CompletionSeq, CompletedFlag, commandNumber);
		}

		/// <summary>
		///     The abort answer to a combo finisher's report, for a report that arrives before the finisher's
		///     <c>activation_time</c> has run since its request (see <see cref="ComboCompletionAck" /> for the rule): seq
		///     0x0007, the report's args with a fresh <c>anim_random</c> and nothing else changed, and the finisher's ack
		///     tail.
		/// </summary>
		/// <remarks>
		///     Retail sends it to landed finishers as well as to ones with no result, so it says "the finisher ended early",
		///     not "it missed". The swing it ends deals nothing: of 10 aborted finishers whose victim still lived, none dealt
		///     its damage at the impact, where 45 of 58 completed ones did (eight barbarian, ranger and assassin captures). Byte-exact on the args and the tail against a Vicious Strike I abort (1-10 barbarian,
		///     05:54:21.403 request with activation_time 130, 21.665 report, 21.743 abort). Above selector 1 retail's abort
		///     tail carries selector - 1 in the extra word; this server's acks are always selector 1.
		/// </remarks>
		/// <param name="ackTail">The tail of the ack this server sent for the finisher.</param>
		/// <param name="commandNumber">
		///     The number of the begin the report belongs to, written when the report states none: a client that reports
		///     before a shot's begin reached it does not know it yet, and retail's answer carries it all the same (10 of 10
		///     such ranged reports). 0 leaves the report's args as they are.
		/// </param>
		public static BehaviorControlCenterIIR ComboReportAbort(byte[] rawPayload, uint instance, uint animRandom, byte[] ackTail, uint commandNumber = 0)
		{
			return ComboReportAnswer(rawPayload, instance, animRandom, ackTail, AbortSeq, 0, commandNumber);
		}

		/// <summary>
		///     The answer to a report on a command that has expired, its <c>activation_time</c> and <c>recharge_time</c>
		///     both run since its request: seq 0x000F, the report's args unchanged, and the report's own tail with an empty
		///     result in place of the ack's.
		/// </summary>
		/// <remarks>
		///     Two Piercing Shot I reports in the 1-12 ranger capture got it, 2.00 s and 2.03 s after requests whose two times
		///     add up to 2.03 s; the 9 answered with <see cref="ComboCompletionAck" /> came by 1.97 s. The corpus
		///     holds 26 on melee finishers, 24 of them within 0.07 s of that sum. The client reports as the command ends, so both
		///     forms occur right at the limit, and no completion is captured more than 0.03 s past it.
		/// </remarks>
		public static BehaviorControlCenterIIR ExpiredReportEcho(byte[] rawPayload, uint instance)
		{
			var request = ParseRequest(rawPayload);
			return new BehaviorControlCenterIIR(instance, CompletionSeq, request.BehaviorId, request.Args, [.. request.Tail, .. new byte[EmptyResultLength]]);
		}

		private static BehaviorControlCenterIIR ComboReportAnswer(byte[] rawPayload, uint instance, uint animRandom, byte[] ackTail, ushort seq, uint addFlags,
			uint commandNumber)
		{
			ArgumentNullException.ThrowIfNull(ackTail);

			var request = ParseRequest(rawPayload);
			var args = request.Args.FromProtobuf<CommandMessage>();
			if (args.ShouldSerializeAnimRandom())
				args.AnimRandom = animRandom;
			if (commandNumber != 0 && !args.ShouldSerializeCommandqueueServerId())
				args.CommandqueueServerId = commandNumber;
			args.Flags |= addFlags;

			return new BehaviorControlCenterIIR(instance, seq, request.BehaviorId, args.ToProtobuf(), ackTail);
		}

		/// <summary>
		///     The echo-ack: echoes the request with field 3 (the phase) spliced in, padding the tail only for the behaviours
		///     that take a pad. <paramref name="tailOverride" /> replaces the echoed tail wholesale.
		/// </summary>
		public static BehaviorControlCenterIIR EchoAck(byte[] rawPayload, uint instance, uint phase, byte[]? tailOverride = null)
		{
			return Ack(ParseRequest(rawPayload), instance, phase, tailOverride, null);
		}

		/// <summary>
		///     The abort echo: the request echoed under its command number like <see cref="EchoAck" />, carried at seq 0x0007.
		/// </summary>
		/// <remarks>
		///     Retail answers a talk click (UseCharacter on an NPC) with the begin and this abort back to back, ahead of the
		///     dialogue window, then commits the client's seq-0x0002 follow-up (play2 capture frames 298 -> 300 begin, abort
		///     -> 304 -> 307 commit). Left unanswered, the client keeps the interaction pending and re-sends it later, which
		///     re-opens the conversation wherever the player has walked to.
		/// </remarks>
		public static BehaviorControlCenterIIR AbortEcho(byte[] rawPayload, uint instance, uint phase)
		{
			return Ack(ParseRequest(rawPayload), instance, phase, null, AbortSeq);
		}

		/// <summary>
		///     The channel-complete ack: the same echo emitted as form 0x000A instead of following the request's own seq
		///     progression. It closes the cast bar at the end of a server-timed channel - a spell cast, and both directions of
		///     the mount toggle.
		/// </summary>
		/// <remarks>
		///     The form is stated outright rather than reached by patching the request's carrier bytes. A record whose seq is
		///     one of the phases that ends at the seq word (BehaviorControlCenterCodec's CommandPhases) may carry no behaviour
		///     id, args or tail behind it, so a patched carrier yields a body no grammar accepts and the codec throws instead
		///     of sending an ack, leaving the cast bar at 100% for ever.
		/// </remarks>
		public static BehaviorControlCenterIIR ChannelCompleteAck(byte[] rawPayload, uint instance, uint phase)
		{
			return Ack(ParseRequest(rawPayload), instance, phase, null, ChannelCompleteSeq);
		}

		/// <summary>
		///     The shared body of the two above: echo the request's behaviour and args under <paramref name="instance" />,
		///     splice the phase in, and pad the tail for the behaviours that take a pad. A null <paramref name="seq" /> means
		///     the request's own progression (<see cref="AckSeq" />).
		/// </summary>
		private static BehaviorControlCenterIIR Ack(BehaviorControlCenterIIR request, uint instance, uint phase, byte[]? tailOverride, ushort? seq)
		{
			var tail = tailOverride ?? request.Tail;
			if (tailOverride != null || PaddedTailBehaviors.Contains(request.BehaviorId))
				tail = [..tail, ..new byte[12]];

			return new BehaviorControlCenterIIR(instance, seq ?? AckSeq(request.Seq), request.BehaviorId, InsertBehaviorPhaseField(request.Args, phase), tail);
		}

		/// <summary>
		///     The targeted-hit ack: the echo-ack's header and args, with the echoed tail replaced by the result block naming
		///     the victim and the damage. It is what makes the client play the hit-react on the entity the block names, so an
		///     air swing must use <see cref="EchoAck" /> instead - naming the player here makes them visibly bleed when
		///     swinging at nothing. An air swing is a real captured shape: 130 of the 3687 captured attack tails carry zero
		///     targets and zero results.
		/// </summary>
		/// <remarks>
		///     Two deliberate differences from <see cref="EchoAck" />, both matching the wire: the seq is
		///     <c>requestSeq + 1</c> rather than <see cref="AckSeq" /> (every captured normal-attack request carries 0x0003,
		///     so the two agree in traffic), and the behaviour id is Combat:Melee rather than the request's own.
		///     <para>
		///         <paramref name="direction" /> is the zone the player swung from and is not optional in retail: all 515
		///         captured player-actor swings state a direction in their result record, including the 107 that name no
		///         direction ability (a combo step carries its direction in the catalog, not on the wire). Without it every
		///         swing reads as "Overhead".
		///     </para>
		///     <para>
		///         <paramref name="comboStep" /> marks a landed step of a multi-step combo, and puts
		///         <c>combo_attack_hits = 1</c> (CommandMessage field 9) into the echoed args. Retail does this on every
		///         such step, opener and finisher alike: across the three local barbarian captures it is set on 1,204 of
		///         the 1,222 landed acks of the two-step combos (Cunning Strike, Vicious Strike, Sweep, Butcher, Stunning
		///         Punch, Cyclone of Steel, Whirlwind), on none of the 127 landed acks of the single-step Slam and on none
		///         of the 379 landed plain swings. An ack without it tells the client the step reached nobody, and the client re-sends the
		///         finisher and holds the Overhead key (Cunning Strike's finisher) for the combo's reuse time.
		///     </para>
		/// </remarks>
		/// <param name="destructible">
		///     The victim is a breakable world object rather than a character: its result names class
		///     <see cref="EntityClass.Destructible" /> and carries <see cref="DestructibleResult" />'s words.
		/// </param>
		/// <param name="splash">
		///     The swing's secondary victims, each with its own damage on the wire scale, nearest first. They follow the
		///     primary's result in the same order, and the block's target list names them; see <see cref="SplashHit" />.
		/// </param>
		/// <param name="fatality">
		///     The finisher a fatality on this swing plays, or null for an ordinary hit; see <see cref="FatalityMark" />.
		/// </param>
		/// <param name="behavior">
		///     The attack command being answered: <see cref="BehaviorId.CombatMelee" />, or
		///     <see cref="BehaviorId.CombatUnarmed" />, whose landed swing retail answers with the same block under its own
		///     id (1-5 ranger fr6949).
		/// </param>
		/// <param name="directionAbility">
		///     Middle word 5, the direction ability the request named, echoed; zero leaves it unnamed. A fatal ack names
		///     its swing's direction ability whatever is passed here (<see cref="DirectionAbility" />).
		/// </param>
		/// <param name="absorbed">What the victim's shield took, on the wire scale (<see cref="HitResult.Trailer0" />).</param>
		/// <param name="finisher">
		///     The swing is a combo's finisher: every result - the selected victim's and each cleave secondary's - carries
		///     <see cref="FinisherOutcome" />, as both of retail's Sweep finisher results do (1-10 barbarian fr5193).
		/// </param>
		public static BehaviorControlCenterIIR HitResultAck(byte[] rawPayload, uint instance, uint phase, uint victimHandle, uint damage, SwingDirection direction,
			bool comboStep = false, bool destructible = false, IReadOnlyList<SplashHit>? splash = null, FatalityMark? fatality = null,
			BehaviorId behavior = BehaviorId.CombatMelee, uint directionAbility = 0, bool finisher = false, uint? school = null, uint absorbed = 0)
		{
			var request = ParseRequest(rawPayload);
			var args = request.Args.FromProtobuf<CommandMessage>();
			args.CommandqueueServerId = phase;
			if (comboStep)
				args.ComboAttackHits = 1;

			// The executed victim's result is marked; the cleave's bystanders in the same ack are not (see ExecutedLead).
			var primary = destructible
				? DestructibleResult(victimHandle, damage, direction)
				: fatality is not null
					? ExecutedResult(victimHandle, damage, direction)
					: behavior == BehaviorId.CombatUnarmed
						? new HitResult(victimHandle, damage, SwingDirectionCode(direction), K2: UnarmedResultK2)
						: new HitResult(victimHandle, damage, SwingDirectionCode(direction), Outcome: finisher ? FinisherOutcome : 0);
			if (school is { } k2 && !destructible)
				primary = primary with { K2 = k2 };
			primary = primary with { Trailer0 = absorbed };
			splash ??= [];
			List<HitResult> results =
			[
				primary, .. splash.Select(s => new HitResult(s.VictimHandle, s.Damage, SwingDirectionCode(direction), Outcome: finisher ? FinisherOutcome : 0, Trailer0: s.Absorbed) is var h
				                               && school is { } sk ? h with { K2 = sk } : h)
			];

			var block = HitResultBlock([.. splash.Select(s => s.VictimHandle)], results, fatality: fatality,
				directionAbility: fatality is null ? directionAbility : DirectionAbility(direction),
				comboEcho: comboStep ? RequestMiddle(request.Tail) : null);
			return new BehaviorControlCenterIIR(instance, (ushort)(request.Seq + 1), (uint)behavior, args.ToProtobuf(), block);
		}

		/// <summary>
		///     One record of a player's bow or crossbow shot (Combat:Ranged, behaviour 0x10): the begin, sent at once, or
		///     the complete, sent when the shot's activation time has run. Both carry the same body; only the seq differs.
		/// </summary>
		/// <remarks>
		///     <para>
		///         Retail answers every player shot with this pair, and the client holds the draw until the complete
		///         arrives: a shot answered with the begin alone leaves the ranger frozen mid-draw. In 1-5 ranger fr18724
		///         to fr18733 the request, the begin (+0.08 s) and the complete (+0.79 s, the request's activation_time of
		///         81 centiseconds) differ only in seq; all 21 captured player shots have the same shape.
		///     </para>
		///     <para>
		///         The block echoes the request's middle words - the charge (word 0) and the direction ability (word 5)
		///         - where the melee ack writes its own; a combo shot adds bit 5 to word 2, as a combo swing does. A shot
		///         with no victim (<paramref name="victimHandle" /> 0) carries an empty result list but is still a pair
		///         (fr18830/fr18840), so a refused shot also releases the client.
		///     </para>
		///     <para>
		///         The result's <see cref="HitResult.K1" /> follows the direction: 0xC9 -> 2, 0xCA -> 1, 0xCB -> 3 on all 40
		///         of the capture's ranged results (<see cref="DirectionK1" />).
		///     </para>
		/// </remarks>
		/// <param name="seq">
		///     <see cref="BehaviorAnimations.RangedBeginSeq" /> or <see cref="BehaviorAnimations.RangedCompleteSeq" />.
		/// </param>
		/// <param name="animRandom">
		///     A combo shot's complete carries anim_random (field 4): all three captured player combo completes do
		///     (fr18670, fr18971, fr19181) and no plain one. Null leaves it out.
		/// </param>
		/// <param name="destructible">The victim is a breakable world object, whose result has its own class and states the shot's school.</param>
		/// <param name="absorbed">What the victim's shield took, on the wire scale (<see cref="HitResult.Trailer0" />).</param>
		public static BehaviorControlCenterIIR RangedHitAck(byte[] rawPayload, uint instance, uint phase, ushort seq, uint victimHandle, uint damage, SwingDirection direction,
			bool combo, uint? animRandom = null, bool destructible = false, uint absorbed = 0)
		{
			var request = ParseRequest(rawPayload);
			var args = request.Args.FromProtobuf<CommandMessage>();
			args.CommandqueueServerId = phase;
			if (animRandom is { } random)
				args.AnimRandom = random;
			// A shot that reaches nobody echoes the args without the target the client named (fr18829 -> fr18830).
			if (victimHandle == 0)
				args.Target = null;

			var middle = RequestMiddle(request.Tail) ?? (uint[])MiddleWords.Clone();
			if (combo)
				middle[FlagsIndex(middle.Length)] |= ComboStepFlags;

			HitResult[] results = victimHandle == 0
				? []
				: [destructible
					? DestructibleResult(victimHandle, damage, direction) with { K2 = (uint)DamageSchool.Piercing }
					: new HitResult(victimHandle, damage, SwingDirectionCode(direction), DirectionK1(direction), Outcome: combo ? FinisherOutcome : 0, Trailer0: absorbed)];
			var block = AttackResultBlockCodec.Build(new AttackResultBlock([], middle, results, true));
			return new BehaviorControlCenterIIR(instance, seq, (uint)BehaviorId.CombatRanged, args.ToProtobuf(), block);
		}

		/// <summary>
		///     The result word after the outcome, as the direction it states: 0xC9 Upper Left -> 2, 0xCA Upper Right -> 1,
		///     0xCB Overhead -> 3.
		/// </summary>
		/// <remarks>
		///     All 40 ranged results in 1-5 ranger follow it, and 1,522 of the 1,611 directional melee results across 1-5
		///     ranger, 1-10 barbarian and 15-17 barbarian do. No captured result states a lower direction; those take their side's value [V0: inferred].
		/// </remarks>
		internal static uint DirectionK1(SwingDirection direction)
		{
			return direction switch
			{
				SwingDirection.UpperLeft or SwingDirection.LowerLeft => 2,
				SwingDirection.UpperRight or SwingDirection.LowerRight => 1,
				_ => 3
			};
		}

		/// <summary>
		///     The middle words of a swing request's tail (<c>[u32 count][count x (class, handle)][words 0..5+]</c>) as the
		///     ack's eight or nine (the selector in word 1 decides), zero past what the request states; null when the tail
		///     carries none or a selector no captured ack uses.
		/// </summary>
		internal static uint[]? RequestMiddle(ReadOnlySpan<byte> tail)
		{
			if (tail.Length < sizeof(uint))
				return null;

			var count = tail.ReadU32Be(0);
			var at = sizeof(uint) + (long)count * 8;
			if (count > 64 || tail.Length < at + 6 * sizeof(uint))
				return null;

			// Word 1 is the selector, and it sets the form: 1 is the eight-word middle, 2 through 10 the nine-word one, a
			// word longer ahead of the flags. A request states every word up to its ability (word 5, or 6 in the
			// nine-word form; retail's Sweep finisher request ends there); the last two are the server's.
			var selector = tail.ReadU32Be((int)at + sizeof(uint));
			var length = selector switch
			{
				1 => 8,
				>= 2 and <= AttackResultBlockCodec.MaxNineWordSelector => 9,
				_ => 0
			};
			if (length == 0)
				return null;

			var words = new uint[length];
			for (var i = 0; i < words.Length && at + (i + 1) * sizeof(uint) <= tail.Length; i++)
				words[i] = tail.ReadU32Be((int)at + i * sizeof(uint));
			return words;
		}

		/// <summary>
		///     The index of the flags word in a middle of <paramref name="length" /> words: word 2 in the eight-word form,
		///     word 3 in the nine-word one. Every later word moves with it - the direction ability, the fatality pair.
		/// </summary>
		/// <remarks>
		///     Retail's acks fix it: a combo step's ack is its request's middle with 0x20 on that word and nothing else
		///     changed, on 4,349 eight-word acks (word 2) and 2,023 nine-word ones (word 3), and a fatality's 0x30 and its
		///     finisher pair sit on words 3, 7 and 8 of the 165 nine-word fatal acks.
		/// </remarks>
		private static int FlagsIndex(int length)
		{
			return 2 + (length - MiddleWords.Length);
		}

		/// <summary>
		///     The K2 word of an unarmed swing's result. Every one of the 5,678 results in the corpus's
		///     <c>Combat:Unarmed</c> acks carries 3 there, player and NPC alike, and none carries the melee default of 2
		///     (1-5 ranger fr6949: K1 = 3, K2 = 3). K1 is left at its default: K1 = 1 with K2 = 3 is a captured pairing
		///     (1,346 results).
		/// </summary>
		private const uint UnarmedResultK2 = 3;

		/// <summary>
		///     One secondary victim of a swing: the entity the cleave reached and what it took, on the wire scale.
		/// </summary>
		/// <remarks>
		///     Retail's multi-victim ack puts the selected target's result first and each secondary's after it, and the
		///     block's target list names exactly the secondaries, in the same order (1,624 of the 1,770 player swings that
		///     carry a target list; the selected target is never in it). A secondary's result states the swing's own
		///     direction code (1-10 barbarian fr48666: three results, all 0xCA).
		/// </remarks>
		public readonly record struct SplashHit(uint VictimHandle, uint Damage, uint Absorbed = 0);

		/// <summary>
		///     The two words that turn a killing swing's ack into a fatality: middle word 6 is the record id of the
		///     client's <c>&lt;fatalitygroup&gt;</c> (RDB 1010219) and word 7 the 1-based position of the finisher in it.
		///     The client plays that entry's paired attacker/victim animations.
		/// </summary>
		/// <remarks>
		///     Every one of the 41 melee fatalities in the three local barbarian captures carries both (group ids
		///     3964217-3964232, positions 1-3), and no ordinary swing does: across about 2,000 player acks word 6 is
		///     zero everywhere else. All 41 also set bits 4 and 5 of word 2 (<c>0x30</c>), which <see cref="FatalityFlags" />
		///     sends. Retail's ack goes out in one frame with the killer's Fatality self-buff 3385319 and a LookAtIIR
		///     clearing the killer's selection, ahead of it (1-10 barbarian fr6544, 13-15 barbarian fr14388).
		/// </remarks>
		public readonly record struct FatalityMark(uint GroupId, uint Index);

		/// <summary>
		///     Word 2 on a combo step's ack: bit 5, set on 1,020 of retail's 1,282 landed combo steps and on 517 of its 1,389
		///     finishers (<c>--report combo-rose</c>), never on a plain swing. The client reads it into
		///     <c>AttackCommandBase_c</c>+0x1A1 (0x1151170).
		/// </summary>
		private const uint ComboStepFlags = 0x20;

		/// <summary>Word 2 on a fatal ack: bits 4 and 5, set on all 41 captured fatal acks.</summary>
		private const uint FatalityFlags = 0x30;

		/// <summary>
		///     The result block that closes a targeted-hit ack - 81 bytes in the one-target, one-result form:
		///     <code>
		///     [u32 targetCount][targetCount x (u32 class, u32 handle)]   the entities the swing reached
		///     [8 x u32]                                                  see MiddleWords
		///     [u32 resultCount][resultCount x 41-byte HitResult]         one per entity actually affected
		///     </code>
		/// </summary>
		/// <remarks>
		///     Verified over the corpus: this accounts for all 3687 captured s2c attack tails (Combat:Melee / :Ranged /
		///     :Unarmed), with Combat:Ranged adding one trailing 0x00 - which is why its tails read one byte longer than
		///     Melee's.
		///     <para>
		///         The middle is eight words usually and nine sometimes, selected by its own second word: 1 gives eight (3659
		///         tails), 2 or 3 give nine (28). A mis-sized middle puts the result count one word out and the length then
		///         fits nothing.
		///     </para>
		///     <para>
		///         The two counts move together in most captures (one extra target produces one extra result), which makes the
		///         lengths look like a single 49-byte stride. 49 is 8 + 41, not one record; do not model it as one.
		///     </para>
		///     <para>
		///         <c>Victim</c> is the entity that plays the hit-react and blood, never the attacker's own handle.
		///     </para>
		///     <para>
		///         <c>ResultType</c> is the swing's direction, not an opaque result code. Cross-tabulated over every captured
		///         tail that also names a direction ability in middle word 5 it is a perfect function of it, with no
		///         exceptions: Abilities 769094 "Upper Left Attack" -> 0xC9 (159 of 159), 769095 "Upper Right Attack" -> 0xCA
		///         (87 of 87), 769099 "Overhead Attack" -> 0xCB (253 of 253). The corpus also carries 0xCC and 0xCD on swings
		///         that name no direction ability; the exe pins 0xCC to Abilities 769096 "Lower Left Attack" and 0xCD to
		///         769097 "Lower Right Attack", so the alphabet is the full five-zone rose and
		///         <see cref="SwingDirectionCode" /> writes all five. The 0xCB default therefore means Overhead, and covers
		///         only the undirected callers: every other sender passes the direction it actually drew.
		///     </para>
		/// </remarks>
		internal static byte[] HitResultBlock(uint victimHandle, uint damage, byte resultType = 0xCB, uint resultK1 = 1, uint resultK2 = 2, bool ranged = false)
		{
			return HitResultBlock([], [new HitResult(victimHandle, damage, resultType, resultK1, resultK2)], ranged);
		}

		/// <summary>
		///     The words between the target list and the result count, in the eight-word form we send. Decoded against the
		///     client's reader (FUN_0084d5f0 reads the target list then words 0-1, FUN_01151170 the rest), so each word is
		///     named for the Command slot it lands in and for what 3,313 captured tails put there:
		///     <code>
		///     0    Command+0x164  a float, 0.02..0.93 over 322 distinct values, zero on 2,899 - the swing's charge
		///     1    Command+0x144  the selector: 1 (x3285), 2 (x19), 3 (x9); above 1 inserts one extra word (-> +0x148)
		///     2                   a bitfield: bit 4 -> +0x1A0, bit 5 -> +0x1A1, bit 6 -> +0x198; the corpus sets no
		///                         other bit (0x00 x2692, 0x20 x602, 0x30 x18, 0x70 x1)
		///     3    Command+0x19C  zero on 3,312 of 3,313; one sighting of 0x6BE
		///     4    Command+0x44   0xC9/0xCA/0xCB on 292 tails - the same alphabet as the result type, but independent
		///                         of it and of word 5 (all nine combinations occur), and never on a lower-arc swing
		///     5    Command+0xD0   the swing's direction as an Abilities id: 769094 Upper Left, 769095 Upper Right,
		///                         769099 Overhead. Zero on an NPC's swing, which has no ability to name.
		///     6/7  Command+0x188 / +0x18C  one pair behind a presence test (vtable slot 0x9C) and a pair getter
		///                         (slot 0xA0): the fatality's group record id and finisher position, zero on every
		///                         other swing (<see cref="FatalityMark" />)
		///     </code>
		/// </summary>
		/// <remarks>
		///     Words 3 and 4 are never read by the client. The class is AttackCommandMelee_c (RTTI off the vtable that
		///     holds the reader); across all 68 of its virtual slots and every register-relative access in its own and its
		///     base's address band those two are stored, echoed back onto the c2s wire and copied, but consumed by nothing.
		///     The 6/7 pair is reached only through slot 0xA0, which Command_c and 34 sibling commands answer with (0, 0)
		///     and only the five Attack commands answer with the field; no call through that slot sits in the combat
		///     module, so its reader is elsewhere. What the pair carries is settled by the captures, not the reader: it is
		///     the fatality's finisher (<see cref="FatalityMark" />).
		///     <para>
		///         Word 1 is the selector, and it changes the block's own length: 1 is this eight-word form, 2 through 10
		///         the nine-word one, which has one more word ahead of the flags. A combo step's ack takes its request's
		///         (<see cref="RequestMiddle" />).
		///     </para>
		/// </remarks>
		private static readonly uint[] MiddleWords = [0, 1, 0, 0, 0, 0, 0, 0];

		// The middle word that names the swing's direction ability (Command+0xD0).
		private const int DirectionAbilityWord = 5;

		/// <summary>
		///     Builds the block. Combat:Ranged closes it with one extra 0x00 - not a field, but the only difference between a
		///     ranged and a melee tail of the same shape: 82 bytes against 81 with one result, 41 against 40 with none.
		/// </summary>
		/// <param name="directionAbility">Middle word 5: the swing's direction as an Abilities id, or zero to leave it unnamed.</param>
		/// <param name="comboEcho">
		///     A combo step's request middle words (<see cref="RequestMiddle" />): retail's combo ack echoes the request's
		///     middle and sets bit 5 of its flags word (<see cref="ComboStepFlags" />) - word 2 of the eight-word form, word 3
		///     of the nine-word one, which it keeps whole, selector included, because a client answered with any other
		///     selector drops the ack and never applies the hit.
		/// </param>
		internal static byte[] HitResultBlock(IReadOnlyList<uint> targets, IReadOnlyList<HitResult> results, bool ranged = false, FatalityMark? fatality = null,
			uint directionAbility = 0, uint[]? comboEcho = null, bool comboStep = false)
		{
			ArgumentNullException.ThrowIfNull(targets);
			ArgumentNullException.ThrowIfNull(results);

			// A nine-word echo keeps its form even on a fatality: the selector is the request's, and an ack that states a
			// different one is dropped by the client. An eight-word fatal ack starts from the plain words, as retail's 17 do.
			var nineWord = comboEcho is { Length: 9 };
			var middle = (uint[])MiddleWords.Clone();
			if (nineWord)
				middle = (uint[])comboEcho!.Clone();
			var flags = FlagsIndex(middle.Length);
			if (directionAbility != 0 || !nineWord)
				middle[flags + 3] = directionAbility;
			if (comboEcho is { Length: 8 } && fatality is null)
			{
				middle[0] = comboEcho[0];
				middle[2] = comboEcho[2];
				middle[4] = comboEcho[4];
				if (directionAbility == 0)
					middle[DirectionAbilityWord] = comboEcho[DirectionAbilityWord];
			}
			if ((comboEcho != null || comboStep) && fatality is null)
				middle[flags] |= ComboStepFlags;
			if (fatality is { } mark)
			{
				middle[flags] = FatalityFlags;
				middle[flags + 4] = mark.GroupId;
				middle[flags + 5] = mark.Index;
			}

			return AttackResultBlockCodec.Build(new AttackResultBlock([.. targets.Select(t => new AttackTarget(EntityClass.Character, t))], middle, results, ranged));
		}

		/// <summary>
		///     The wire code for the zone a swing came in on: <see cref="SwingDirection" /> rebased from 0 to 0xC9. That is
		///     the client's own arithmetic - FUN_005e3b30 is the same switch over the same order - and the first three members
		///     are pinned to their Abilities rows by the corpus. The evidence for the enum's order lives on
		///     <see cref="SwingDirection" />.
		/// </summary>
		public static byte SwingDirectionCode(SwingDirection direction)
		{
			return Enum.IsDefined(direction)
				? (byte)(FirstDirectionCode + (int)direction)
				: throw new ArgumentOutOfRangeException(nameof(direction), direction, "unknown swing direction");
		}

		private const byte FirstDirectionCode = 0xC9;

		/// <summary>
		///     The Abilities id naming a swing direction, as middle word 5 carries it: 769094 Upper Left, 769095 Upper
		///     Right, 769099 Overhead, 769096 Lower Left, 769097 Lower Right.
		/// </summary>
		/// <remarks>
		///     A fatal ack always names it: all 17 eight-word fatal acks across the local captures carry the ability of the
		///     direction their result record states (1-10 barbarian fr16619 0xC9 with 769094, fr80342 0xCB with 769099).
		/// </remarks>
		public static uint DirectionAbility(SwingDirection direction)
		{
			return direction switch
			{
				SwingDirection.UpperLeft => 769094,
				SwingDirection.UpperRight => 769095,
				SwingDirection.Overhead => 769099,
				SwingDirection.LowerLeft => 769096,
				SwingDirection.LowerRight => 769097,
				_ => throw new ArgumentOutOfRangeException(nameof(direction), direction, "unknown swing direction")
			};
		}

		/// <summary>One 41-byte result record: who was hit, for how much, and the still-undecoded result codes.</summary>
		/// <param name="Lead">
		///     The word ahead of the marker byte: zero on every ordinary swing's result, and <see cref="ExecutedLead" /> on a
		///     fatality's executed victim. Undecoded beyond that.
		/// </param>
		/// <param name="Outcome">
		///     The word after the direction: how the hit met the defence (retail carries 0, 3, 6, 7, 8, 9, 10, 21 or 22
		///     there). Undecoded; this server sends zero, and <see cref="ExecutedOutcome" /> on a fatality's executed victim.
		/// </param>
		/// <param name="Marker">
		///     The byte ahead of the direction word: 0x06 on most captured results and 0x08 on some (242 results across
		///     two local barbarian captures, 13-15 fr4644 among them). Undecoded; every result we build sends 0x06.
		/// </param>
		/// <param name="Trailer0">
		///     The first of the result's two closing words: zero on most results, a small value on some (0x258 is the
		///     common one, on melee, ranged and unarmed alike). On a swing at one of Yah Chieng's mirages it is what the
		///     mirage's shield took, in wire units, with zero for the damage [V2: a level 80 raid capture, map 6421]. The other
		///     shielded bosses' results state zero in both. Every other result we build sends zero.
		/// </param>
		/// <param name="Trailer1">The second closing word. Undecoded; every result we build sends zero.</param>
		public readonly record struct HitResult(uint VictimHandle, uint Damage, uint ResultType = 0xCB, uint K1 = 1, uint K2 = 2, uint Lead = 0, uint Outcome = 0,
			uint VictimClass = EntityClass.Character, byte Marker = 0x06, uint Trailer0 = 0, uint Trailer1 = 0);

		/// <summary>
		///     A swing's result on a breakable world object: the object's own class, and <c>(0, 1)</c> where a
		///     character's result carries <c>(1, 2)</c> around the damage.
		/// </summary>
		/// <remarks>
		///     Every one of the ten player swings on a Pict Hut and the two on the mausoleum wall in the local
		///     captures has this shape (18-20 barbarian frames 75668 and 75704: class 0xC879, damage 6721 then 5902 on
		///     a hut of 10000 health, the second swing breaking it). No DamageResultIIR follows: the attacker sees no
		///     floating number on an object.
		/// </remarks>
		internal static HitResult DestructibleResult(uint victimHandle, uint damage, SwingDirection direction)
		{
			return new HitResult(victimHandle, damage, SwingDirectionCode(direction), K1: 0, K2: 1, VictimClass: EntityClass.Destructible);
		}

		/// <summary>
		///     The lead word of the executed victim's result: 0x01000000 on the first result of 17 of the 21 eight-word
		///     fatal acks across the local captures, and on that result in every one of the 17 that carries it - the
		///     four without it are the second and third results of cleaving fatal acks, the bystanders. No ordinary swing
		///     sets it (0 on all 6,215 ordinary results).
		/// </summary>
		private const uint ExecutedLead = 0x01000000;

		/// <summary>
		///     The outcome word of the executed victim's result: 6 on all 17 (1-10 barbarian fr16619 and fr80342). Ordinary
		///     swings carry 0, 3, 6, 7, 8, 9, 10, 21 or 22 there.
		/// </summary>
		private const uint ExecutedOutcome = 6;

		/// <summary>
		///     The outcome word of a combo finisher's result: 7. The word is the client's damage category (the 0..0x16 switch
		///     its combat feedback runs over the result), and a finisher's number is shown from it: the client applies no
		///     DamageResultIIR whose source is a live character (<c>DamageResultIIR_c::Apply</c>, 0x148bf20), so the
		///     player's own hit numbers come from the ack. Sent as 0, a finisher shows its combo name with no number.
		/// </summary>
		/// <remarks>
		///     Retail's 1,389 finisher results (<c>--report combo-rose</c>) carry 7 on 834 and 6 on 401, the rest 3, 8 or 10,
		///     and never 0 or 22 - the two words a plain swing and a combo's earlier steps carry most.
		/// </remarks>
		public const uint FinisherOutcome = 7;

		/// <summary>The executed victim's result on a fatal ack: its direction, plus the lead and outcome marking it.</summary>
		internal static HitResult ExecutedResult(uint victimHandle, uint damage, uint resultType, uint k1 = 1, uint k2 = 2)
		{
			return new HitResult(victimHandle, damage, resultType, k1, k2, ExecutedLead, ExecutedOutcome);
		}

		/// <inheritdoc cref="ExecutedResult(uint, uint, uint, uint, uint)" />
		internal static HitResult ExecutedResult(uint victimHandle, uint damage, SwingDirection direction)
		{
			return ExecutedResult(victimHandle, damage, SwingDirectionCode(direction));
		}

		/// <summary>
		///     The equip/unequip (Interact 0x09) ack: the echo-ack with the tail's zero padding replaced by an identity block
		///     - the first 28 tail bytes echoed, then the moved item's Key1..4 quad twice plus the null filler twice (equip),
		///     or the null filler six times (unequip). Byte-exact against the capture; see BehaviorAckTests.
		/// </summary>
		public static BehaviorControlCenterIIR EquipMoveAck(byte[] rawPayload, uint instance, uint phase, Item item)
		{
			var requestTail = ParseRequest(rawPayload).Tail;

			using var tail = new FaolanStream();
			tail.WriteArray(requestTail[..Math.Min(28, requestTail.Length)]);
			if (item != null)
			{
				for (var i = 0; i < 2; i++)
					tail.WriteUInt32(item.Key.Key1).WriteUInt32(item.Key.Key2).WriteUInt32(item.Key.Key3).WriteUInt32(item.Key.Key4);

				tail.WriteArray(NullIdentity.Bytes).WriteArray(NullIdentity.Bytes);
			}
			else
			{
				for (var i = 0; i < 6; i++)
					tail.WriteArray(NullIdentity.Bytes);
			}

			return EchoAck(rawPayload, instance, phase, tail.ToArray());
		}

		/// <summary>
		///     Sets field 3 (the behaviour phase) on the request args, matching retail's ack, which returns the request args
		///     with the phase added.
		/// </summary>
		/// <remarks>
		///     The args are a <see cref="CommandMessage" />, so this is a deserialize / set / re-serialize rather than a byte
		///     splice: protobuf-net emits fields in ascending number order, so the phase lands where retail puts it for every
		///     input. The captured swing-1 request/ack pair pins it; see BehaviorPhaseFieldTests. CommandMessage is
		///     IExtensible, so any field the schema does not model survives the round-trip.
		/// </remarks>
		public static byte[] InsertBehaviorPhaseField(byte[] args, uint phase)
		{
			var message = args.FromProtobuf<CommandMessage>();
			message.CommandqueueServerId = phase;
			return message.ToProtobuf();
		}

		/// <summary>
		///     Decoupled relay: acks the raw behaviour request for <paramref name="instance" /> under the command number its
		///     own ack carries, so the viewers see the same command the actor does. Returns null when the payload is too
		///     short to be a request at all - the guard lives here because the relaying call sites do not length-check the
		///     packet themselves.
		/// </summary>
		public static BehaviorControlCenterIIR? Relay(uint instance, byte[] rawPayload, uint commandNumber)
		{
			if (rawPayload.Length < MinimumRequestLength)
				return null;

			return EchoAck(rawPayload, instance, commandNumber);
		}

		/// <summary>The wire seq of the cast-interrupt abort.</summary>
		private const ushort AbortSeq = 0x0007;

		/// <summary>The wire seq of the combo completion; see <see cref="ComboCompletionAck" />.</summary>
		private const ushort CompletionSeq = 0x000F;

		// The bytes a record with no hit result has after the request's own tail.
		private const int EmptyResultLength = 12;

		/// <summary>The <c>flags</c> bit the completion sets: 10 on the report, 14 on 52 of retail's 54 completions.</summary>
		private const uint CompletedFlag = 0x4;

		/// <summary>
		///     The wire seq of the channel-complete ack - retail's completion BCC (ice-strike idx481/534), the record that
		///     closes the cast bar. Not the form-4 begin, and not derived from the request's seq; see
		///     <see cref="ChannelCompleteAck" />.
		/// </summary>
		private const ushort ChannelCompleteSeq = 0x000A;

		/// <summary>
		///     The ack's seq for a given request seq.
		/// </summary>
		/// <remarks>
		///     Across every login capture the client only ever sends seq 0x0003 or 0x0002. Retail answers 0x0003 with 0x0004
		///     (739 cases), and 0x0002 with 0x000F / 0x0007 / 0x0004 / 0x0005 / 0x000A depending on context - never with
		///     0x0003. 0x0004 accounts for 49158 of all s2c BCC seqs while 0x0003 appears three times in the whole corpus, so
		///     a plain <c>seq + 1</c> on a 0x0002 request emits a value the client does not know and logs as
		///     "Control.IIR - Unknown Action Command: 3" (a warning, not a rejection - the record parses, the client just
		///     cannot act on it).
		///     <para>
		///         Which 0x0002 reply is right per context is not settled: pairing a request with the next s2c record for the
		///         same actor and behaviour gives a mix for every behaviour (0x16 is mostly 0x000F but also
		///         0x0005/0x0007/0x0004), which is too loose to derive a rule from. 0x0004 is the safe default - the dominant
		///         ack, a legitimate reply to a 0x0002 request in the captures, and what the proven 0x0003 case produces.
		///     </para>
		///     <para>
		///         The bench-sit records do not come through here: BehaviorAnimations.BenchSitState states its seqs outright.
		///     </para>
		/// </remarks>
		private static ushort AckSeq(ushort requestSeq)
		{
			// Retail's sit capture states the rule for both two-phase behaviours - the sit's 0x12 and the standup's
			// 0x01 - as a matched pair each time:
			//   c2s seq 0x0003 -> s2c 0x0004      (pkt 6805 -> 6807, 6829 -> 6837)
			//   c2s seq 0x0002 -> s2c 0x000F      (pkt 6811 -> 6813, 6830 -> 6838)
			// 0x0002 is the client confirming and 0x000F the commit, not seq + 1. The corpus-wide counts agree: 0x0002
			// requests are answered with 0x000F far more than anything else (70 of 118).
			return requestSeq switch
			{
				0x0002 => 0x000F,
				_      => (ushort)(requestSeq + 1)
			};
		}

		/// <summary>
		///     Parses a c2s behaviour request as it arrives on the listener: the carrier payload, i.e. [u32 bodyLen] followed
		///     by the record itself. Stripping the length and handing the rest to the codec keeps the ack path on the one
		///     reader for this message instead of re-deriving its field offsets.
		/// </summary>
		private static BehaviorControlCenterIIR ParseRequest(byte[] rawPayload)
		{
			return BehaviorControlCenterCodec.Parse(rawPayload.AsSpan(sizeof(uint)));
		}
	}
}
