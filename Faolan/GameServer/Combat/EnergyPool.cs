using System;

namespace Faolan.GameServer.Combat
{
	/// <summary>
	///     The arithmetic of the energy pool between two steps of the mirror loop: how far sprint drains it, when regen
	///     resumes, and which steps put <see cref="Faolan.Core.Enums.CharacterStatId.Energy" /> on the wire.
	/// </summary>
	/// <remarks>
	///     <para>
	///         The client runs its own copy of this pool and draws the sprint bar from it, and the bar fades out only
	///         when the client's pool is back at the max. The only thing the server owes the client is the push that
	///         keeps the two copies in step, so the push rule is the part that matters: retail pushes the instant the
	///         pool leaves the max (13979-13985 within ~20 ms of <c>DispatchSetIsSprinting 01</c>, every sprint from a
	///         full bar in the 1-10 and 10-13 barbarian captures), again every ~5 s while it moves (13980 -> 9204 at
	///         5.02 s), the instant it empties (Energy 0 in the same frame run as the refusal) and the instant it is
	///         full again (14000), then nothing. A client that is never told the pool left the max treats it as full
	///         and fades the bar as soon as the sprint key is let go.
	///     </para>
	///     <para>
	///         The rates are read off those pushes: 13980 -> 9204 over 5.02 s of continuous sprint and 13979 -> 9186
	///         over 5.01 s is ~950/s of drain; 9596 -> 14000 over 6.70 s and 9616 -> 14000 over 6.69 s, with the
	///         full-pool push landing the moment it fills, is ~655/s of regen. Regen waits
	///         <see cref="RegenDelaySeconds" /> after a sprint ends, and that is when retail clears the delay on the
	///         wire: <c>DispatchSyncRegenDelayed 00</c> follows every <c>DispatchSetIsSprinting 00</c> by 1.00 s, even
	///         when the sprint has been resumed in between (110.38 stop, 110.93 resume, 111.41 clear).
	///     </para>
	///     <para>
	///         Between those pushes retail mirrors the pool on <c>EnergyIIR</c>
	///         (<see cref="Faolan.Core.Network.Codecs.Combat.EnergyCodec" />): one with every sprint start or stop, one
	///         with every regen-delay clear, and one each second while the pool moves (1-10 barbarian: 13029, 12069 a
	///         second apart into a sprint, 11650 -> 12389 -> 13037 -> 13699 through the refill, then the 14000 push).
	///         <see cref="EnergyStep.Mirror" /> is that record, never on a step that already pushes.
	///     </para>
	/// </remarks>
	internal sealed class EnergyPool
	{
		public const double DrainPerSecond = 950;
		public const double RegenPerSecond = 655;
		public const double RegenDelaySeconds = 1.0;
		public const double PushIntervalSeconds = 5.0;
		public const double MirrorIntervalSeconds = 1.0;

		// Summed tick lengths drift off the round seconds above (ten 0.1 s steps are not exactly 1.0).
		private const double Epsilon = 1e-9;

		// The fraction of a point a rate has earned but not yet moved, so a short tick loses nothing. Reset when the
		// pool switches between draining and regenerating, or stops at either end.
		private double _carry;
		private bool _carryDrains;

		private uint _last;
		private uint _pushed;
		private double _sincePush;
		private uint _sent;
		private double _sinceSent;
		private double? _regenDelayLeft;
		private bool _wasSprinting;

		/// <param name="energy">The pool when the loop starts; the client's own copy starts at the max.</param>
		public EnergyPool(uint energy)
		{
			_last = energy;
			_pushed = energy;
			_sent = energy;
		}

		/// <summary>
		///     Advances the pool by <paramref name="seconds" />.
		/// </summary>
		/// <param name="energy">
		///     The pool as the session holds it now. It may differ from what the last step returned, because the rest
		///     channel and the spellweave move it too, and those changes count towards the push rule.
		/// </param>
		public EnergyStep Step(double seconds, bool sprinting, uint energy, uint max)
		{
			var sprintChanged = _wasSprinting != sprinting;
			if (_wasSprinting && !sprinting)
				_regenDelayLeft = RegenDelaySeconds;
			_wasSprinting = sprinting;

			// The delay counts down whether or not a new sprint has begun, because retail's clear does.
			var regenSeconds = seconds;
			var clearRegenDelay = false;
			if (_regenDelayLeft is { } left)
			{
				left -= seconds;
				if (left <= Epsilon)
				{
					_regenDelayLeft = null;
					clearRegenDelay = true;
					regenSeconds = Math.Max(0, -left);
				}
				else
				{
					_regenDelayLeft = left;
					regenSeconds = 0;
				}
			}

			if (sprinting)
				energy -= Take(DrainPerSecond * seconds, true, energy);
			else if (energy < max)
				energy += Take(RegenPerSecond * regenSeconds, false, max - energy);
			else
				_carry = 0;

			_sincePush += seconds;
			var push = energy != _pushed && (energy == max || energy == 0 || _last == max || _sincePush >= PushIntervalSeconds - Epsilon);
			if (push)
			{
				_pushed = energy;
				_sincePush = 0;
			}

			_sinceSent += seconds;
			var mirror = !push && (sprintChanged || clearRegenDelay || (energy != _sent && _sinceSent >= MirrorIntervalSeconds - Epsilon));
			if (push || mirror)
			{
				_sent = energy;
				_sinceSent = 0;
			}

			_last = energy;

			return new EnergyStep(energy, push, clearRegenDelay, mirror);
		}

		private uint Take(double earned, bool drains, uint room)
		{
			if (_carryDrains != drains)
			{
				_carryDrains = drains;
				_carry = 0;
			}

			_carry += earned;
			var whole = (uint)Math.Min(Math.Floor(_carry), room);
			_carry -= whole;
			if (whole == room)
				_carry = 0;

			return whole;
		}
	}

	/// <param name="Energy">The pool after the step.</param>
	/// <param name="Push">Put the pool on the wire as <see cref="Faolan.Core.Enums.CharacterStatId.Energy" />.</param>
	/// <param name="ClearRegenDelay">Send <c>DispatchSyncRegenDelayed 00</c>: the post-sprint regen delay just ran out.</param>
	/// <param name="Mirror">Put the pool on the wire as an <c>EnergyIIR</c>: the in-between record of a moving pool.</param>
	internal readonly record struct EnergyStep(uint Energy, bool Push, bool ClearRegenDelay, bool Mirror);
}
