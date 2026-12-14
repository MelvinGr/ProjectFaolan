using System;
using System.Threading;
using System.Threading.Tasks;

namespace Faolan.Core.Crypt
{
	/// <summary>
	///     Bounds how many <see cref="PasswordHashing" /> derivations a process runs at once, and how many logins may wait
	///     for one. <see cref="TryRunAsync{T}" /> refuses a login that finds the gate full as busy;
	///     <see cref="RunAsync{T}" /> waits for a slot however long it takes.
	/// </summary>
	/// <remarks>
	///     <para>
	///         A PBKDF2 derivation at <see cref="PasswordHashing" />'s iteration count holds one core for tens of
	///         milliseconds. With no bound, a burst of logins (or a flood of guesses spread over enough names and
	///         addresses to stay under <c>LoginThrottle</c>) runs as many derivations as there are pool threads and
	///         starves everything else in the process, the world tick included. The gate keeps half the cores free for
	///         that work, and the waiting limit keeps a flood from piling up requests that would time out anyway.
	///     </para>
	///     <para>
	///         A busy refusal is not a failed login: callers do not count it against <c>LoginThrottle</c>, since the
	///         password was never checked.
	///     </para>
	///     <para>
	///         The game client's login uses <see cref="RunAsync{T}" />, because retail's <c>DispatchAckAuthenticate</c>
	///         is never seen with a busy or system-error reason: every captured failure carries <c>InvalidLogin</c>, and
	///         that would tell the player their password is wrong. A waiting login holds no thread, only an async
	///         semaphore wait, so the slot count alone keeps the process responsive. The gate is per process: Faolan.Web
	///         runs as its own process with its own <see cref="Shared" /> gate, so game logins never take its slots.
	///     </para>
	/// </remarks>
	public sealed class PasswordHashGate
	{
		/// <summary>Logins that may wait for a free slot, beyond those already hashing.</summary>
		public const int DefaultMaxWaiting = 32;

		/// <summary>Derivations that run at once: half the cores, at least one.</summary>
		public static readonly int DefaultMaxConcurrent = Math.Max(1, Environment.ProcessorCount / 2);

		/// <summary>How long a login waits for a slot before it is refused as busy.</summary>
		public static readonly TimeSpan DefaultMaxWait = TimeSpan.FromSeconds(5);

		private readonly int _maxPending;
		private readonly TimeSpan _maxWait;
		private readonly SemaphoreSlim _slots;
		private int _pending;

		public PasswordHashGate(int maxConcurrent, int maxWaiting, TimeSpan maxWait)
		{
			ArgumentOutOfRangeException.ThrowIfLessThan(maxConcurrent, 1);
			ArgumentOutOfRangeException.ThrowIfNegative(maxWaiting);

			_slots = new SemaphoreSlim(maxConcurrent, maxConcurrent);
			_maxPending = maxConcurrent + maxWaiting;
			_maxWait = maxWait;
		}

		/// <summary>The one gate the process's logins share.</summary>
		public static PasswordHashGate Shared { get; } = new(DefaultMaxConcurrent, DefaultMaxWaiting, DefaultMaxWait);

		/// <summary>Logins hashing or waiting to.</summary>
		public int Pending => Volatile.Read(ref _pending);

		/// <summary>
		///     Runs <paramref name="hash" /> once a slot is free, waiting with no limit on how many wait or for how long;
		///     only <paramref name="ct" /> ends the wait.
		/// </summary>
		public async Task<T> RunAsync<T>(Func<Task<T>> hash, CancellationToken ct = default)
		{
			ArgumentNullException.ThrowIfNull(hash);

			Interlocked.Increment(ref _pending);
			try
			{
				await _slots.WaitAsync(ct).ConfigureAwait(false);
				try
				{
					return await hash().ConfigureAwait(false);
				}
				finally
				{
					_slots.Release();
				}
			}
			finally
			{
				Interlocked.Decrement(ref _pending);
			}
		}

		/// <summary>
		///     Runs <paramref name="hash" /> once a slot is free. Returns <c>false</c> without running it when the gate
		///     already holds as many logins as it may, or no slot frees up within the wait. The slot is held until the
		///     returned task completes, so an asynchronous caller (Identity's <c>UserManager</c>) is bounded the same way.
		/// </summary>
		public async Task<(bool Ran, T Result)> TryRunAsync<T>(Func<Task<T>> hash, CancellationToken ct = default)
		{
			ArgumentNullException.ThrowIfNull(hash);

			if (Interlocked.Increment(ref _pending) > _maxPending)
			{
				Interlocked.Decrement(ref _pending);
				return (false, default!);
			}

			try
			{
				if (!await _slots.WaitAsync(_maxWait, ct).ConfigureAwait(false))
					return (false, default!);

				try
				{
					return (true, await hash().ConfigureAwait(false));
				}
				finally
				{
					_slots.Release();
				}
			}
			finally
			{
				Interlocked.Decrement(ref _pending);
			}
		}
	}
}
