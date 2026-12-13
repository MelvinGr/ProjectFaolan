using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading.Tasks;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.Economy
{
	/// <summary>
	///     Player-to-player trade, decoded in docs/subsystems/teams-trade-friends.md from
	///     login_2-clients_group-trade-friend, where both clients are on tape so every message is seen from both sides.
	/// </summary>
	/// <remarks>
	///     Distinct from the vendor, bank and auction paths beside it, and from KnubotStartTrade, which opens an NPC
	///     vendor. A trade is live state, like a team and unlike a friend list: it cannot outlive either connection, so
	///     nothing here is persisted - only the outcome is, and only at the commit. The session is symmetric, two sides
	///     each with offered items, offered cash and an accept flag, which is what keeps the wire handlers to "record
	///     it on my side, tell the other side".
	/// </remarks>
	public sealed class TradeService
	{
		private readonly ConcurrentDictionary<uint, TradeSession> _byCharacter = [];
		private readonly ICharacterInventoryRepository _inventory;
		// The world connections, for the live characters whose wallets a trade moves. Both sides are connected for as
		// long as the trade lasts, since a disconnect abandons it.
		private readonly ConnectionRegistry _connections;
		private readonly ILogger _logger;
		private readonly ITradeOutbound _outbound;

		public TradeService(ICharacterInventoryRepository inventory, ConnectionRegistry connections, ILogger logger, ITradeOutbound outbound)
		{
			_inventory = inventory;
			_connections = connections;
			_logger = logger;
			_outbound = outbound;
		}

		// The pending request window, requester to target: set by the BCC behaviour 0x16 and consumed by StartTrade.
		private readonly ConcurrentDictionary<uint, uint> _pendingRequests = [];

		/// <summary>
		///     BCC behaviour 0x16 targeting another player: "I want to trade with you". The target is carried in the
		///     BCC's CommandMessage (field 10, a ProtoID32 whose instance is the target character id).
		/// </summary>
		/// <remarks>
		///     Retail answers the BCC with the usual hold-echo and sends DispatchRequestTrade to the target, carrying
		///     the requester's id.
		/// </remarks>
		public async Task Request(uint requesterId, uint targetId)
		{
			if (_byCharacter.ContainsKey(requesterId) || _byCharacter.ContainsKey(targetId))
			{
				_logger.LogInformation("Trade: {Requester:X8} -> {Target:X8} refused, one of them is already trading.", requesterId, targetId);
				return;
			}

			// The request has two c2s forms (the BCC and RequestTrade); one already pending is not shown to the target twice.
			if (_pendingRequests.TryGetValue(targetId, out var pending) && pending == requesterId)
				return;

			_pendingRequests[targetId] = requesterId;
			await _outbound.SendTradeRequest(targetId, requesterId);
			_logger.LogInformation("Trade: {Requester:X8} asked {Target:X8} to trade.", requesterId, targetId);
		}

		/// <summary>
		///     c2s StartTrade (0x2065): the target opens the window, which is what creates the session. Retail then
		///     sends DispatchStartTrade to both, each carrying the other party, so each client knows who it is trading
		///     with.
		/// </summary>
		public async Task Start(uint accepterId, uint partnerId)
		{
			// The requester is taken from the server's own pending map rather than from the body, so a forged
			// StartTrade cannot open a window on someone who never asked - the same rule the team accept follows.
			if (!_pendingRequests.TryRemove(accepterId, out var requesterId) || requesterId != partnerId)
			{
				_logger.LogWarning("Trade: StartTrade from {Character:X8} for {Partner:X8} with no matching request.", accepterId, partnerId);
				return;
			}

			var session = new TradeSession(requesterId, accepterId);
			_byCharacter[requesterId] = session;
			_byCharacter[accepterId] = session;

			await _outbound.SendTradeStarted(accepterId, requesterId);
			await _outbound.SendTradeStarted(requesterId, accepterId);
			_logger.LogInformation("Trade: {A:X8} <-> {B:X8} opened.", requesterId, accepterId);
		}

		/// <summary>
		///     c2s SetTradeCash (0x2067): what this player is putting on the table. Retail echoes it to the partner
		///     only, since the sender's own client already shows what was typed.
		/// </summary>
		public async Task SetCash(uint characterId, ulong tin)
		{
			if (!TryGetSide(characterId, out var session, out var side))
				return;

			// Clamp to what the player actually has, so the commit cannot be asked to move money that does not exist.
			// The client presumably refuses first, but that cannot be relied on.
			var character = _connections.ForCharacter(characterId)?.Session.Character;
			side.Cash = character == null
				? 0
				: System.Math.Min(tin, character.Money);

			var withdrawn = session.ResetAccepts(); // any change invalidates both accepts - otherwise one side could alter the offer after the other agreed
			await _outbound.SendPartnerCash(session.Other(characterId).CharacterId, side.Cash);
			await SendAcceptsWithdrawn(session, withdrawn);
		}

		/// <summary>
		///     c2s AddTradeItem (0x2068): one of the player's backpack slots goes on the table.
		/// </summary>
		/// <remarks>
		///     The reply carries the item snapshot, so the partner's window can render it: DispatchTradeAddedItem to
		///     the offerer and DispatchTradePartnerAddedItem to the partner, the same body under a different opcode per
		///     recipient. The offer is keyed by the destination position - the slot in the trade window - because that
		///     is what RemoveTradeItem and MoveTradeItemInternal address, and one bag slot could otherwise be offered
		///     into two window slots.
		/// </remarks>
		public async Task AddItem(uint characterId, uint itemPos, uint destPos)
		{
			if (!TryGetSide(characterId, out var session, out var side))
				return;

			var offer = await _inventory.GetCharacterItemSlot(characterId, ContainerKind.Bag, (int)itemPos);
			if (offer == null)
			{
				_logger.LogWarning("Trade: {Character:X8} offered empty bag slot {Slot}.", characterId, itemPos);
				return;
			}

			// The message carries no quantity, so the whole stack goes on the table.
			side.Items[destPos] = new OfferedItem(itemPos, offer, offer.Count);
			var withdrawn = session.ResetAccepts();

			var partnerId = session.Other(characterId).CharacterId;
			await _outbound.SendTradeItem(characterId, offer, destPos, offer.Count, true);
			await _outbound.SendTradeItem(partnerId, offer, destPos, offer.Count, false);
			await SendAcceptsWithdrawn(session, withdrawn);
		}

		/// <summary>
		///     c2s RemoveTradeItem (0x2069): take an item back off the table.
		/// </summary>
		/// <remarks>
		///     The mirror of the add - the same two s2c halves to the same two recipients, DispatchTradeRemovedItem to
		///     the owner and DispatchTradePartnerRemovedItem to the partner, carrying the window slot. Without them the
		///     partner's window goes on rendering an item that is no longer on the table.
		/// </remarks>
		public async Task RemoveItem(uint characterId, uint destPos)
		{
			if (!TryGetSide(characterId, out var session, out var side))
				return;

			if (!side.Items.Remove(destPos))
				return; // nothing there - say nothing rather than tell the partner to clear a slot that never had an item

			var withdrawn = session.ResetAccepts();

			var partnerId = session.Other(characterId).CharacterId;
			await _outbound.SendTradeItemRemoved(characterId, destPos, true);
			await _outbound.SendTradeItemRemoved(partnerId, destPos, false);
			await SendAcceptsWithdrawn(session, withdrawn);
		}

		/// <summary>
		///     c2s MoveTradeItemInternal (0x206A): the player drags an offered item to another slot of the trade
		///     window.
		/// </summary>
		/// <remarks>
		///     Pure bookkeeping - nothing leaves the offer, so the accepts are not reset - but the keys have to follow,
		///     or a later RemoveTradeItem addresses the wrong item.
		/// </remarks>
		public void MoveItem(uint characterId, uint fromPos, uint toPos)
		{
			if (!TryGetSide(characterId, out _, out var side) || !side.Items.TryGetValue(fromPos, out var moved))
				return;

			side.Items.Remove(fromPos);
			if (side.Items.TryGetValue(toPos, out var displaced))
				side.Items[fromPos] = displaced; // a swap, not an overwrite - the other item goes where this one came from

			side.Items[toPos] = moved;
		}

		/// <summary>
		///     c2s AcceptTrade (0x206B, empty): this player agrees to the table as it stands.
		/// </summary>
		/// <remarks>
		///     The first accept is acked to the accepter (the empty 0x206B) and announced to the partner
		///     (DispatchPartnerAcceptedTrade). The accept that completes the pair gets neither: retail goes straight to
		///     the empty 0x206D on both connections, followed by the TradeCompletedSuccessfully overlay
		///     [V2: login_2-clients_group-trade-friend.tshark.json fr1332 -> fr1335/fr1337].
		/// </remarks>
		public async Task Accept(uint characterId)
		{
			if (!TryGetSide(characterId, out var session, out var side))
				return;

			side.Accepted = true;
			if (session.Left.Accepted && session.Right.Accepted)
			{
				await Commit(session);
				return;
			}

			await _outbound.SendAcceptAck(characterId);
			await _outbound.SendPartnerAccepted(session.Other(characterId).CharacterId, characterId);
		}

		/// <summary>
		///     Both sides agreed: move everything, then tell both it is done.
		/// </summary>
		/// <remarks>
		///     <para>
		///         The database writes happen before the wire, so a failure cannot leave the clients believing in a
		///         trade that did not happen.
		///     </para>
		///     <para>
		///         Taking the session out of the table is the claim, and it comes first. Each player's packets run on
		///         their own connection, so two accepts that land together both see both flags set; only the one that
		///         removes the session commits, and an offer change or an abandon arriving during the exchange finds no
		///         trade to act on.
		///     </para>
		/// </remarks>
		private async Task Commit(TradeSession session)
		{
			if (!_byCharacter.TryRemove(new KeyValuePair<uint, TradeSession>(session.Left.CharacterId, session)))
				return;

			_byCharacter.TryRemove(new KeyValuePair<uint, TradeSession>(session.Right.CharacterId, session));

			await Exchange(session.Left, session.Right);
			await Exchange(session.Right, session.Left);

			foreach (var side in new[] { session.Left, session.Right })
				await _outbound.SendTradeCompleted(side.CharacterId);

			_logger.LogInformation("Trade: {A:X8} <-> {B:X8} committed ({AItems} + {ATin} tin for {BItems} + {BTin} tin).", session.Left.CharacterId, session.Right.CharacterId,
				session.Left.Items.Count, session.Left.Cash, session.Right.Items.Count, session.Right.Cash);
		}

		/// <summary>
		///     Hands one side's offer to the other.
		/// </summary>
		/// <remarks>
		///     <para>
		///         The delivery goes through the shared grant, which is what makes an item received in a trade advance
		///         a collect objective and push its own live add. The grant re-queries the receiver's rows per call,
		///         which is what lets a multi-item trade see the rows the previous iteration wrote.
		///     </para>
		///     <para>
		///         A trade hands the item over rather than minting one: <c>TransferItemToCharacter</c> moves the
		///         instance to the receiver, so the crafter, the stack and the socketed gems travel with it - and the
		///         offer window is built from that same instance, so it advertises exactly what the exchange
		///         delivers.
		///     </para>
		///     <para>
		///         There is no clear-the-source step: the move is the transfer, so there is no window in which the item
		///         exists twice, and a failed transfer - receiver offline, bag full - leaves it with the giver
		///         untouched. Dropping it on the floor would be worse than not trading it.
		///     </para>
		/// </remarks>
		private async Task Exchange(TradeSide from, TradeSide to)
		{
			foreach (var (_, offered) in from.Items)
			{
				if (await _outbound.TransferItemToCharacter(to.CharacterId, offered.Instance) == null)
				{
					_logger.LogWarning("Trade: {To:X8} could not receive {Item}; it stays with {From:X8}.", to.CharacterId, offered.Instance.Template.Name, from.CharacterId);
					continue;
				}

				// Tell the giver's client. Moving the row is not enough, because the client renders what it last knew,
				// so without this a traded-away item sits visibly in the giver's bag until relog. The receiver's side
				// is the transfer's own live add.
				await _outbound.SendItemRemoved(from.CharacterId, offered.ItemPos);
			}

			if (from.Cash == 0)
				return;

			// The live characters, not their rows: the session's wallet is the authoritative one, and every other money
			// path (loot, shop, quest reward, mail) adds to it and writes the result. Moving only the rows would leave
			// both wallets stale, and the next of those writes would put the pre-trade balance back - minting the money
			// on the giver's side and losing it on the receiver's.
			var giver = _connections.ForCharacter(from.CharacterId)?.Session.Character;
			var receiver = _connections.ForCharacter(to.CharacterId)?.Session.Character;
			if (giver == null || receiver == null)
			{
				_logger.LogWarning("Trade: {From:X8} -> {To:X8} cash not moved; one side is no longer connected.", from.CharacterId, to.CharacterId);
				return;
			}

			// Re-clamp at commit time: the offer was clamped when it was made, but the giver may have spent since.
			var moved = System.Math.Min(from.Cash, giver.Money);
			giver.Money -= moved;
			receiver.Money += moved;
			await _inventory.SetCharacterMoney(giver.Id, giver.Money);
			await _inventory.SetCharacterMoney(receiver.Id, receiver.Money);
			await _outbound.SendWalletUpdate(giver.Id, giver.Money);
			await _outbound.SendWalletUpdate(receiver.Id, receiver.Money);
		}

		/// <summary>
		///     Either side walking away - a cancel, a decline, a logout, a map change - ends the session for both.
		/// </summary>
		/// <param name="characterId">The player walking away.</param>
		/// <param name="stillConnected">
		///     Whether that player's connection is still up to be told: true for a cancel or decline, false for a
		///     disconnect.
		/// </param>
		/// <remarks>
		///     <para>
		///         Both windows are closed with DispatchAbortTrade, the client's <c>TradeAbort</c>. Retail sends it to a
		///         player whose partner cancelled [V2: xxx_rogue-ranger_login_level1_20260808-1650_b.tshark.json
		///         fr205913, an abort with no cancel from the recording client]. The canceller is told too: its own
		///         window stays open after Reject until the server answers, which in-client testing showed as a window
		///         that could not be closed.
		///     </para>
		///     <para>
		///         Nothing has moved at this point, since the exchange only happens on the double accept, so there is
		///         nothing to roll back.
		///     </para>
		/// </remarks>
		public async Task Abandon(uint characterId, bool stillConnected)
		{
			_pendingRequests.TryRemove(characterId, out _);
			// A request this player made and the target has not answered dies with them too, so a late StartTrade
			// cannot open a window on someone who has gone.
			foreach (var (target, requester) in _pendingRequests)
				if (requester == characterId)
					_pendingRequests.TryRemove(new KeyValuePair<uint, uint>(target, requester));

			if (!_byCharacter.TryRemove(characterId, out var session))
				return;

			var partnerId = session.Other(characterId).CharacterId;
			_byCharacter.TryRemove(partnerId, out _);
			_logger.LogInformation("Trade: {A:X8} <-> {B:X8} abandoned by {Who:X8}.", session.Left.CharacterId, session.Right.CharacterId, characterId);

			await _outbound.SendTradeAborted(partnerId);
			if (stillConnected)
				await _outbound.SendTradeAborted(characterId);
		}

		/// <summary>
		///     Tells both windows about each accept a change just cleared: the player who had accepted, and the partner
		///     who was shown that accept.
		/// </summary>
		/// <remarks>
		///     <para>
		///         The accepter gets DispatchClientNoLongerAcceptedTrade, right after the change, as retail sends it
		///         [V2: Bshamcap_priest-bearshaman_login_level5-10_a.tshark.json fr69994 -> fr69995]. Without it the
		///         client keeps showing its accept while the server waits for a new one.
		///     </para>
		///     <para>
		///         The partner gets DispatchPartnerNoLongerAcceptedTrade, which no capture shows retail sending. It is
		///         sent on purpose: without it the partner's window goes on showing an accept the server has already
		///         discarded, so a player reading that indicator can be misled about whether the other side still
		///         agrees to the table as it now stands. [V0: whether this message alone clears the partner's accept
		///         indicator in-client; its handler is only known to refresh the trade window]
		///     </para>
		/// </remarks>
		private async Task SendAcceptsWithdrawn(TradeSession session, IReadOnlyList<uint> withdrawn)
		{
			foreach (var characterId in withdrawn)
			{
				await _outbound.SendAcceptWithdrawn(characterId);
				await _outbound.SendPartnerAcceptWithdrawn(session.Other(characterId).CharacterId);
			}
		}

		public bool IsTrading(uint characterId)
		{
			return _byCharacter.ContainsKey(characterId);
		}

		private bool TryGetSide(uint characterId, out TradeSession session, out TradeSide side)
		{
			if (_byCharacter.TryGetValue(characterId, out session!))
			{
				side = session.SideOf(characterId);
				return true;
			}

			side = null!;
			_logger.LogWarning("Trade: {Character:X8} sent a trade message with no open session.", characterId);
			return false;
		}


		// ItemPos is the giver's bag slot; the dictionary key is the window slot it was offered into. The offer holds
		// the item instance rather than just its template, because the offer message names it by its own id and
		// restates its sockets, and the exchange moves this exact row to the receiver.
		private sealed record OfferedItem(uint ItemPos, ItemInstance Instance, uint Count);

		private sealed class TradeSide(uint characterId)
		{
			public uint CharacterId { get; } = characterId;
			public Dictionary<uint, OfferedItem> Items { get; } = [];
			public ulong Cash { get; set; }
			public bool Accepted { get; set; }
		}

		private sealed class TradeSession(uint left, uint right)
		{
			public TradeSide Left { get; } = new TradeSide(left);
			public TradeSide Right { get; } = new TradeSide(right);

			public TradeSide SideOf(uint characterId)
			{
				return Left.CharacterId == characterId
					? Left
					: Right;
			}

			public TradeSide Other(uint characterId)
			{
				return Left.CharacterId == characterId
					? Right
					: Left;
			}

			// Any change to either offer clears both accepts, so nobody can agree to one table and receive another.
			// Returns the sides that had accepted, whose clients must be told.
			public IReadOnlyList<uint> ResetAccepts()
			{
				var withdrawn = new List<uint>(2);
				foreach (var side in new[] { Left, Right })
				{
					if (side.Accepted)
						withdrawn.Add(side.CharacterId);
					side.Accepted = false;
				}

				return withdrawn;
			}
		}
	}
}
