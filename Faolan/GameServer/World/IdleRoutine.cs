using System;
using System.Collections.Generic;
using System.Numerics;
using Faolan.Core;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.Core.Network.Codecs.World;
using Faolan.GameServer.Combat;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     What a creature does over and over while it waits for a fight (<see cref="CreatureKit.Idle" />): a cast on itself,
	///     then a turn on the spot. It opens with one cast of <paramref name="Opener" /> as the creature appears, and starts
	///     over from there once a fight has ended with it alive and home.
	/// </summary>
	/// <remarks>
	///     It hurts nobody and needs nobody near. A pull calls off the cast in flight and ends <paramref name="Particle" />.
	/// </remarks>
	/// <param name="Opener">The instant cast it makes once, first.</param>
	/// <param name="OpenerTurn">The way it turns after it.</param>
	/// <param name="OpenerFacing">The way it states it faces once that turn is done, which retail gives a rounding off <paramref name="OpenerTurn" />.</param>
	/// <param name="Cast">The cast it repeats.</param>
	/// <param name="FirstSeconds">From the opener to the first <paramref name="Cast" />.</param>
	/// <param name="TurnSeconds">From each cast's complete to the turn after it.</param>
	/// <param name="PauseSeconds">From that turn to the next cast.</param>
	/// <param name="Turns">The ways it turns after each cast, in order, over and over.</param>
	/// <param name="Particle">The effect that plays on it from the opener until the pull.</param>
	/// <param name="Attractor">Where on the creature the effect sits.</param>
	public sealed record IdleRoutine(CreatureCastAttack Opener, Quaternion OpenerTurn, Quaternion OpenerFacing, CreatureCastAttack Cast, double FirstSeconds, double TurnSeconds, double PauseSeconds,
		IReadOnlyList<Quaternion> Turns, string Particle, uint Attractor);

	/// <summary>One moment of an <see cref="IdleRoutine" />, queued by the tick and sent by <see cref="IdleRoutineRecords" />.</summary>
	public abstract record IdleStep
	{
		/// <summary>
		///     The opener with the <paramref name="Buff" /> it leaves, in place of an earlier one if <paramref name="Replaces" />,
		///     the turn after it from <paramref name="Facing" />, and the effect's start.
		/// </summary>
		public sealed record Open(uint Counter, Quaternion Facing, SelfBuff? Buff, bool Replaces) : IdleStep;

		/// <summary>The repeated cast begins.</summary>
		public sealed record Begin(uint Counter) : IdleStep;

		/// <summary>It completes.</summary>
		public sealed record Complete(uint Counter) : IdleStep;

		/// <summary>It turns on the spot, from one way to another.</summary>
		public sealed record Turn(Quaternion From, Quaternion To) : IdleStep;

		/// <summary>A fight began: the effect ends, and so does the cast in flight, if <paramref name="Counter" /> names one.</summary>
		public sealed record Interrupt(uint? Counter, Quaternion Facing) : IdleStep;
	}

	/// <summary>A creature's place in its <see cref="IdleRoutine" />, from its opener to the pull.</summary>
	public sealed class IdleRun
	{
		private enum Stage
		{
			Opening,
			Waiting,
			Casting,
			Turning
		}

		private Stage _stage = Stage.Opening;
		private double _seconds;
		private int _turns;
		private uint _counter;
		private Quaternion _turnedTo;

		/// <summary>
		///     The task it is on, as its spawn record states it to someone arriving now: bound to itself from a cast's begin
		///     to the turn after it, then that turn until the next begin. Null before the opener.
		/// </summary>
		public MoveTaskNode? TaskOf(WorldEntity creature)
		{
			ArgumentNullException.ThrowIfNull(creature);
			return _stage switch
			{
				Stage.Opening => null,
				Stage.Waiting => MoveTaskNodes.Rotate(creature.Position, _turnedTo),
				_ => MoveTaskNodes.FaceTarget(creature.Handle)
			};
		}

		/// <summary>Moves the routine on, queueing each step whose moment has come and turning the creature with it.</summary>
		public void Advance(IdleRoutine routine, WorldEntity creature, double deltaSeconds)
		{
			ArgumentNullException.ThrowIfNull(routine);
			ArgumentNullException.ThrowIfNull(creature);
			_seconds -= deltaSeconds;
			// A step late by part of a tick takes that part off the next wait, so the cycle keeps its length.
			while (_seconds <= 1e-9)
			{
				switch (_stage)
				{
					case Stage.Opening:
						// Retail's first cast of a life is its second behaviour.
						creature.AttackSwingCounter = Math.Max(creature.AttackSwingCounter, 1) + 1;
						var replaces = creature.SelfBuff != null;
						if (routine.Opener.BuffCentiseconds > 0)
							creature.SelfBuff = new SelfBuff(routine.Opener.SpellBaseId, routine.Opener.BuffCentiseconds, ServerUptimeClock.Milliseconds);
						creature.IdleSteps.Enqueue(new IdleStep.Open(creature.AttackSwingCounter, creature.Rotation, creature.SelfBuff, replaces));
						_turnedTo = routine.OpenerTurn;
						creature.Rotation = routine.OpenerFacing;
						_seconds = routine.FirstSeconds;
						_stage = Stage.Waiting;
						break;
					case Stage.Waiting:
						creature.IdleSteps.Enqueue(new IdleStep.Begin(_counter = ++creature.AttackSwingCounter));
						_seconds += routine.Cast.CastSeconds;
						_stage = Stage.Casting;
						break;
					case Stage.Casting:
						creature.IdleSteps.Enqueue(new IdleStep.Complete(_counter));
						_seconds += routine.TurnSeconds;
						_stage = Stage.Turning;
						break;
					default:
						var to = routine.Turns[_turns++ % routine.Turns.Count];
						creature.IdleSteps.Enqueue(new IdleStep.Turn(creature.Rotation, to));
						creature.Rotation = _turnedTo = to;
						_seconds += routine.PauseSeconds;
						_stage = Stage.Waiting;
						break;
				}
			}
		}

		/// <summary>The step that ends the routine where it stands.</summary>
		public IdleStep.Interrupt Interrupt(WorldEntity creature)
		{
			ArgumentNullException.ThrowIfNull(creature);
			return new IdleStep.Interrupt(_stage == Stage.Casting ? _counter : null, creature.Rotation);
		}
	}

	/// <summary>The records retail sends for each <see cref="IdleStep" />, in its order.</summary>
	/// <remarks>
	///     Every cast is preceded by the task that binds the creature's facing to itself, and every complete is followed by
	///     its mana. [V3: ThothAmonIdleTests.ACycle_GoesOutAsRetailSentIt]
	/// </remarks>
	public static class IdleRoutineRecords
	{
		/// <summary>e_Type_GC_GameAction_Interrupt (53194), sent with the effect's end as a fight begins.</summary>
		private const uint InterruptTypeId = 0xCFCA;

		// The Interrupt's seed word in every captured pull.
		private const uint InterruptSeed = 9;

		private const string ParticleExtension = ".particleeffect";

		public static IReadOnlyList<byte[]> For(WorldEntity creature, IdleRoutine routine, IdleStep step, Func<uint> nextInstance)
		{
			ArgumentNullException.ThrowIfNull(creature);
			ArgumentNullException.ThrowIfNull(routine);
			ArgumentNullException.ThrowIfNull(nextInstance);
			var self = creature.Handle;
			switch (step)
			{
				case IdleStep.Open open:
					return
					[
						LookAtCodec.Build(self, self), FaceItself(creature), Cast(routine.Opener, open.Counter, NpcCastPhase.Begin), Cast(routine.Opener, open.Counter, NpcCastPhase.Complete),
						.. open.Buff is { } buff ? NpcCombatService.SelfBuffRecords(creature, buff, open.Replaces) : [], StopCodec.Build(self, creature.Position, open.Facing), TurnTo(routine.OpenerTurn), Mana(), Particle(routine.Particle + ParticleExtension, false)
					];
				case IdleStep.Begin begin:
					return [FaceItself(creature), Cast(routine.Cast, begin.Counter, NpcCastPhase.Begin)];
				case IdleStep.Complete complete:
					return [Cast(routine.Cast, complete.Counter, NpcCastPhase.Complete), Mana()];
				case IdleStep.Turn turn:
					return [StopCodec.Build(self, creature.Position, turn.From), TurnTo(turn.To)];
				case IdleStep.Interrupt interrupt:
					List<byte[]> records = [Particle(routine.Particle, true)];
					if (interrupt.Counter is { } called)
						records.Add(Cast(routine.Cast, called, NpcCastPhase.Abort));
					records.Add(GameActionListCodec.Build(self, new GameActionData(InterruptTypeId, 0, 0, [0], InterruptSeed), true));
					records.Add(StopCodec.Build(self, creature.Position, interrupt.Facing));
					return records;
				default:
					throw new ArgumentOutOfRangeException(nameof(step), step, "unknown idle step");
			}

			byte[] Cast(CreatureCastAttack cast, uint counter, NpcCastPhase phase)
			{
				return CombatService.NpcCastAttackRecord(self, self, cast, counter, phase);
			}

			byte[] TurnTo(Quaternion facing)
			{
				return MoveTaskCodec.Build(new MoveTaskIIR(self, creature.Position, MoveTaskNodes.Rotate(creature.Position, facing)));
			}

			byte[] Mana()
			{
				return ManaRecord(creature);
			}

			byte[] Particle(string effect, bool ends)
			{
				return GameActionListCodec.Build(new GameActionListIIR(self, StartParticleEffectActionCodec.TypeId, nextInstance(),
					StartParticleEffectActionCodec.Build(new StartParticleEffectAction(effect, Vector3.Zero, routine.Attractor) { Ends = ends })));
			}
		}

		/// <summary>The creature's mana, which retail states after each of its casts completes.</summary>
		internal static byte[] ManaRecord(WorldEntity creature)
		{
			return StatUpdateCodec.Build(creature.Handle, new CharacterStatBlock().Set(CharacterStatId.ManaCurrent, creature.Vitals?.Mana ?? 0));
		}

		private static byte[] FaceItself(WorldEntity creature)
		{
			return MoveTaskCodec.Build(new MoveTaskIIR(creature.Handle, creature.Position, MoveTaskNodes.FaceTarget(creature.Handle)));
		}
	}
}
