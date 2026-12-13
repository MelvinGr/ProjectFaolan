using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace Faolan.GameServer.Session
{
	/// <summary>
	///     Keeps a superseded session of a character from saving over the session that replaced it, and keeps a new login
	///     from loading a character while the session it replaces is still saving.
	/// </summary>
	/// <remarks>
	///     A disconnect drops the connection from the registry first and saves afterwards, on the zone's loop. In that gap
	///     a new login of the same character passes the duplicate check. Without this fence it loads the row before the
	///     logout save lands. The old save could also land after the new session has written newer state, such as a
	///     teleport destination. Two mechanisms close the gap:
	///     <list type="bullet">
	///         <item>
	///             A login waits for the character's pending teardown (<see cref="WaitForTeardownAsync" />) before it
	///             loads, so it reads what the old session saved on the way out.
	///         </item>
	///         <item>
	///             Each session that binds the character claims a new generation (<see cref="ClaimAsync" />). A save runs
	///             through <see cref="RunIfCurrentAsync" />, which refuses it once a later session has claimed. The check
	///             and the write share one per-character gate with the claim, so a claim waits out a save already
	///             writing, and no save starts between a claim and the load that follows it.
	///         </item>
	///     </list>
	///     The fence lives in this realm host's process. A character belongs to one realm, so its sessions all land here.
	/// </remarks>
	public sealed class CharacterSessionFence
	{
		private readonly ConcurrentDictionary<uint, Entry> _entries = new();

		private Entry For(uint characterId)
		{
			return _entries.GetOrAdd(characterId, static _ => new Entry());
		}

		/// <summary>The generation the character's live session holds; 0 before any session has claimed one.</summary>
		public long CurrentGeneration(uint characterId)
		{
			return _entries.TryGetValue(characterId, out var entry) ? Interlocked.Read(ref entry.Generation) : 0;
		}

		/// <summary>
		///     Whether a connection holding <paramref name="generation" /> is one that never claimed the character while
		///     another session has: a hello refused after the character was bound, such as a dropped duplicate login.
		/// </summary>
		/// <remarks>
		///     Such a connection's disconnect must not run the character-wide cleanup (trade, team, apprenticeships),
		///     which belongs to the live session. A superseded session (an older generation) is not covered here: the
		///     outgoing side of a teleport is one, and its cleanup is unchanged.
		/// </remarks>
		public bool IsForeignTo(uint characterId, long generation)
		{
			return generation == 0 && CurrentGeneration(characterId) != 0;
		}

		/// <summary>
		///     Makes the calling session the character's current one and returns its generation. Every session claimed
		///     before it is superseded from here on. Waits for a save that is already writing.
		/// </summary>
		public async Task<long> ClaimAsync(uint characterId)
		{
			var entry = For(characterId);
			await entry.Gate.WaitAsync();
			try
			{
				return Interlocked.Increment(ref entry.Generation);
			}
			finally
			{
				entry.Gate.Release();
			}
		}

		/// <summary>
		///     Runs <paramref name="write" /> if <paramref name="generation" /> is still the character's current one, and
		///     returns whether it ran. Generation 0 (a session that never claimed, such as a test double) is not fenced.
		/// </summary>
		public async Task<bool> RunIfCurrentAsync(uint characterId, long generation, Func<Task> write)
		{
			var entry = For(characterId);
			await entry.Gate.WaitAsync();
			try
			{
				if (generation != 0 && generation != Interlocked.Read(ref entry.Generation))
					return false;

				await write();
				return true;
			}
			finally
			{
				entry.Gate.Release();
			}
		}

		/// <summary>
		///     Starts the teardown of a connection bound to the character, deciding once whether that connection owns the
		///     character's cleanup. Called before the connection leaves the registry, so a login that no longer finds the
		///     old connection always finds its teardown.
		/// </summary>
		/// <returns>
		///     The lease to pass to <see cref="EndTeardown" />, or null for a connection that is foreign to the character
		///     (<see cref="IsForeignTo" />): it marks nothing and must skip the character-wide cleanup.
		/// </returns>
		/// <remarks>
		///     The decision is taken here and nowhere else, because <see cref="IsForeignTo" /> can change while the teardown
		///     runs: a login that claims meanwhile turns an unclaimed connection foreign. Asking again at the end would then
		///     skip the end of a teardown that was begun, and leave every later login of the character waiting out the
		///     full timeout.
		/// </remarks>
		public TeardownLease? BeginTeardown(uint characterId, long generation)
		{
			if (IsForeignTo(characterId, generation))
				return null;

			var entry = For(characterId);
			lock (entry)
			{
				if (entry.PendingTeardowns++ == 0)
					entry.TeardownDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			}

			return new TeardownLease(characterId, entry);
		}

		/// <summary>
		///     Marks the teardown <paramref name="lease" /> began as finished. A second end of the same lease does nothing,
		///     so it can never release another connection's pending teardown.
		/// </summary>
		public static void EndTeardown(TeardownLease lease)
		{
			if (Interlocked.Exchange(ref lease.Ended, 1) != 0)
				return;

			var entry = lease.Entry;
			TaskCompletionSource? done = null;
			lock (entry)
			{
				if (--entry.PendingTeardowns == 0)
				{
					done = entry.TeardownDone;
					entry.TeardownDone = null;
				}
			}

			done?.TrySetResult();
		}

		/// <summary>
		///     Waits until no teardown of the character is pending, or until <paramref name="timeout" /> passes. Returns
		///     false on a timeout; the generation fence still refuses the late save then.
		/// </summary>
		public async Task<bool> WaitForTeardownAsync(uint characterId, TimeSpan timeout)
		{
			if (!_entries.TryGetValue(characterId, out var entry))
				return true;

			Task? pending;
			lock (entry)
			{
				pending = entry.TeardownDone?.Task;
			}

			if (pending == null)
				return true;

			return await Task.WhenAny(pending, Task.Delay(timeout)) == pending;
		}

		/// <summary>
		///     One begun teardown of a connection that owns its character's cleanup (<see cref="BeginTeardown" />). The
		///     connection's whole teardown reads <see cref="CharacterId" /> from here rather than asking again.
		/// </summary>
		public sealed class TeardownLease
		{
			internal readonly Entry Entry;
			internal int Ended;

			internal TeardownLease(uint characterId, Entry entry)
			{
				CharacterId = characterId;
				Entry = entry;
			}

			/// <summary>The character whose cleanup this teardown runs.</summary>
			public uint CharacterId { get; }
		}

		internal sealed class Entry
		{
			public readonly SemaphoreSlim Gate = new(1, 1);
			public long Generation;
			public int PendingTeardowns;
			public TaskCompletionSource? TeardownDone;
		}
	}
}
