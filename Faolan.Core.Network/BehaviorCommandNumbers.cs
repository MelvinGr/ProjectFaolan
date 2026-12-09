using System.Collections.Generic;

namespace Faolan.Core.Network
{
	/// <summary>
	///     The player's <c>commandqueue_server_id</c> (CommandMessage field 3): one counter per actor, owned by the server,
	///     that numbers every behaviour command on that actor - the acks of the client's requests and the records the
	///     server starts itself.
	/// </summary>
	/// <remarks>
	///     <para>
	///         Retail's numbering, over the player's own records in eleven local captures: each ack of a new client
	///         request takes the next value (+1 on the actor's previous record on 8,730 of 9,214 acks), and so does a
	///         record the server starts (seq 0x0010 and 0x0005). The ack does not echo the client's own command id
	///         (field 2): the two agree on 228 of 6,708 acks. A record that closes a command - the abort (0x0007), the
	///         completion (0x000F), the channel end (0x000A) - repeats the number of the command it closes, and the
	///         client hands the number back in its follow-up reports (1,024 of 1,069 seq-0x0002 reports carry it).
	///     </para>
	///     <para>
	///         One counter for both kinds is the point: numbering the acks off the client's id while server-started
	///         records count on their own lets the two collide on one number while both commands are open.
	///     </para>
	///     <para>
	///         A client command is numbered once, when it is first acked or relayed, and keeps that number for the
	///         records that follow it, so <see cref="ForClientCommand" /> is idempotent per client id. The map holds
	///         only the most recent commands: a closer arrives within seconds of its ack.
	///     </para>
	/// </remarks>
	public sealed class BehaviorCommandNumbers
	{
		/// <summary>How many client commands keep their number for a closer to find.</summary>
		private const int Remembered = 64;

		private readonly object _lock = new();

		private readonly Dictionary<uint, uint> _byClientCommand = [];

		private readonly Queue<uint> _order = new();

		/// <summary>
		///     The last number issued. Retail's first number in a session is 1: the first field-3 value of the player's own
		///     records is 1 in 218 of 228 captured sessions, 2 in the other 8.
		/// </summary>
		private uint _last;

		/// <summary>The next number, for a record the server starts on the actor.</summary>
		public uint Next()
		{
			lock (_lock)
				return ++_last;
		}

		/// <summary>
		///     Whether the client's command <paramref name="clientCommandId" /> still has its number here, so that
		///     <see cref="ForClientCommand" /> returns that number rather than a fresh one. A command that has fallen out of
		///     the <see cref="Remembered" /> most recent ones has not.
		/// </summary>
		public bool Remembers(uint clientCommandId)
		{
			lock (_lock)
				return _byClientCommand.ContainsKey(clientCommandId);
		}

		/// <summary>
		///     The number of the client's command <paramref name="clientCommandId" />: the one it was given, or the next
		///     one when this is its first record. A request with no client id (0) always takes the next number.
		/// </summary>
		public uint ForClientCommand(uint clientCommandId)
		{
			lock (_lock)
			{
				if (clientCommandId == 0)
					return ++_last;

				if (_byClientCommand.TryGetValue(clientCommandId, out var number))
					return number;

				number = ++_last;
				_byClientCommand[clientCommandId] = number;
				_order.Enqueue(clientCommandId);
				if (_order.Count > Remembered)
					_byClientCommand.Remove(_order.Dequeue());

				return number;
			}
		}
	}
}
