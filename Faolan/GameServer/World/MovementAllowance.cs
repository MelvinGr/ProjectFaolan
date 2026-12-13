using System;
using System.Numerics;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     One player's horizontal travel allowance: distance earned at <see cref="MaxSpeed" /> over wall-clock time, banked
	///     up to <see cref="BankSeconds" /> of it, and spent by each accepted move. A move that would overdraw it is refused.
	/// </summary>
	/// <remarks>
	///     <para>
	///         Retail checks movement itself and answers an impossible move with a <c>SetPosIIR</c> at the last good
	///         position instead of echoing it: a client that jumped 100 units in 60 ms got the SetPos 50 ms later, and its
	///         next move is back where it started. The allowance replays that against the corpus. Across every captured
	///         client move retail accepted or snapped back, it agrees on all but 26 of about 265,000, and those 26 are
	///         relocations retail made without a SetPos and a handful of runs averaging 35 u/s over several seconds.
	///     </para>
	///     <para>
	///         The speed is one cap for every gait. The client's own velocity clusters at about 3 (walk), 5 (run),
	///         8 (sprint) and 11 (mounted), but level-80 characters reach 14, 18, 20.5 and 26 with no ride buff on the
	///         connection, so whether the server thinks the player is mounted does not separate fast from slow; a lower
	///         on-foot cap would rubber-band them. 30 u/s clears the fastest sustained retail speed by about 15%.
	///     </para>
	///     <para>
	///         The bank absorbs moves that arrive bunched after a stall: two seconds of travel can land in one frame
	///         without a refusal. Height is not counted, because falls are physics, not locomotion.
	///     </para>
	///     <para>
	///         A position the server set itself starts the allowance afresh. Every server relocation - knockback, the
	///         execution move, death and respawn, a teleport - writes <c>WorldEntity.Position</c>, so a position that no
	///         longer matches the last accepted move is one the server chose, and measuring from it costs nothing.
	///     </para>
	/// </remarks>
	public sealed class MovementAllowance(TimeProvider? time = null)
	{
		/// <summary>The fastest horizontal speed earned, in world units a second.</summary>
		public const float MaxSpeed = 30f;

		/// <summary>The most travel that can be banked, in seconds at <see cref="MaxSpeed" />.</summary>
		public const float BankSeconds = 2f;

		private const float Bank = MaxSpeed * BankSeconds;

		private readonly TimeProvider _time = time ?? TimeProvider.System;
		private Vector3 _anchor;
		private float _banked;
		private bool _started;
		private long _stamp;

		/// <summary>
		///     Whether the player at <paramref name="current" /> may move to <paramref name="to" /> now; an allowed move is
		///     paid for and becomes the anchor the next one is measured from.
		/// </summary>
		/// <param name="current">The server's position for the player, which a relocation may have changed.</param>
		public bool TryMove(Vector3 current, Vector3 to)
		{
			var now = _time.GetTimestamp();
			if (!_started || current != _anchor)
			{
				_started = true;
				_anchor = current;
				_banked = Bank;
			}
			else
			{
				_banked = MathF.Min(Bank, _banked + MaxSpeed * (float)_time.GetElapsedTime(_stamp, now).TotalSeconds);
			}

			_stamp = now;
			var distance = MathF.Sqrt((to.X - current.X) * (to.X - current.X) + (to.Z - current.Z) * (to.Z - current.Z));
			if (!(distance <= _banked)) // NaN or infinite coordinates fail too
				return false;

			_banked -= distance;
			_anchor = to;
			return true;
		}
	}
}
