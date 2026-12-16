using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Constants;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.Team;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Network.Constants;
using Faolan.Core.Network.Protocol;
using Faolan.Core.Network.Server.CsPlayerAgent;
using Faolan.Core.Protobuf;
using Faolan.GameServer.Economy;
using Faolan.GameServer.Wire;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     Group loot: who in a team may take what from a bag one of them earned, settled by need-before-greed rolls.
	/// </summary>
	/// <remarks>
	///     The captured flow (docs/subsystems/group-loot.md), every message golden-tested in GroupLootCodecTests:
	///     <list type="number">
	///         <item>The bag drops with the team as its allowed looter (<c>NewAllowedLooterIIR (0xDEA9, team)</c>).</item>
	///         <item>The first member to open it sets off the roll: every member taking part gets
	///         <c>DispatchDoNeedGreedRollForItemsInLootBag</c> naming the slots at or above the loot threshold, with the
	///         whole bag as the popup's item list. The slots below the threshold are free and the opener's loot-all takes
	///         them.</item>
	///         <item>Each Need, Greed or Pass is echoed to every member as a <c>LootCharNeedGreedUpdateIIR</c> carrying the
	///         roll (1-100).</item>
	///         <item>The vote that completes a slot is followed by the winner line (or "all passed"), the bag's reserved
	///         table (<c>LootSpecialLootUpdateIIR</c>) and the slot leaving every window (<c>LootRemoveItemsIIR</c>); the
	///         winner gets the item straight into their backpack. A slot everybody passed leaves the table and becomes
	///         free loot. Need beats Greed, then the higher roll wins.</item>
	///         <item>90 s after the drop the group's hold ends: <c>NewAllowedLooterIIR</c> cleared and
	///         <c>DispatchCancelNeedGreedRollForItemsInLootBag</c>, and whatever is left is anyone's.</item>
	///     </list>
	///     Every loot mode runs this flow: it is the only one the corpus shows, and the client's other modes (round
	///     robin, the master looter) are not captured. [V0: group loot modes other than 0]
	/// </remarks>
	public sealed class GroupLootService
	{
		/// <summary>How long a group holds its bag: retail cancels the rolls and clears the allowed looter 90.0 s after the drop.</summary>
		public static readonly TimeSpan GroupHold = TimeSpan.FromSeconds(90);

		private static readonly ProtoEndpoint CharAgentSender = Endpoints.Endpoint(RpcInterfaces.GameCharAgentType, 0x58);

		private readonly ICsPlayerAgentDispatcher _csPlayerAgent;
		private readonly IEconomyOutbound _economy;
		private readonly WorldBroadcaster _broadcaster;
		private readonly ILogger _logger;
		private readonly WorldSimulation _sim;

		public GroupLootService(WorldSimulation sim, WorldBroadcaster broadcaster, IEconomyOutbound economy, ICsPlayerAgentDispatcher csPlayerAgent, ILogger logger)
		{
			_sim = sim;
			_broadcaster = broadcaster;
			_economy = economy;
			_csPlayerAgent = csPlayerAgent;
			_logger = logger;
		}

		/// <summary>
		///     Puts a freshly dropped bag under its earner's group rules, or leaves it solo. Called before the bag is
		///     streamed, so its allowed looter goes out right the first time.
		/// </summary>
		/// <param name="items">The bag's items in display order, as the window lists them.</param>
		/// <returns>The group's claim, or null for a solo earner (or one alone in range).</returns>
		public GroupLootBag? Attach(WorldEntity bag, IReadOnlyList<Item> items, uint earnerId)
		{
			if (earnerId == 0 || _csPlayerAgent.LootRulesOf(earnerId) is not { } rules)
				return null;

			// The members near the drop take part; one far away (or in another zone) cannot see the bag to open or vote.
			var nearby = _sim.World.ZoneForEntity(bag).PlayersInRange(bag.Position, WorldSimulation.PlayerInterestRange).Select(p => p.Handle).ToHashSet();
			var eligible = rules.Members.Where(nearby.Contains).ToList();
			if (!eligible.Contains(earnerId))
				eligible.Add(earnerId);

			if (eligible.Count < 2)
				return null; // a group of one splits nothing, and retail names the bag's earner alone

			var group = new GroupLootBag(rules, eligible);
			for (var pos = 0; pos < items.Count; pos++)
			{
				if (items[pos].Quality == null && items[pos].Type != ItemType.Quest)
					_logger.LogWarning("Loot: item {Item} ({Name}) in bag 0x{Bag:X8} has no catalog quality; its slot is rolled as if at the threshold.", items[pos].Id, items[pos].Name, bag.Handle);

				if (IsReserved(items[pos], rules))
					group.Reserved[pos] = new ReservedSlot();
			}

			bag.GroupLoot = group;

			// Retail's hold ends 90 s after the drop, and RunInZoneOf drops the work once the bag has gone.
			Task.RunAfter(GroupHold, () => _sim.RunInZoneOf(bag, () => EndHold(bag)), _logger);

			_logger.LogInformation("Loot: bag 0x{Bag:X8} belongs to group 0x{Group:X8} (mode {Mode}, threshold {Threshold}): {Count} member(s) take part, slot(s) {Slots} reserved.",
				bag.Handle, rules.GroupId, rules.LootMode, rules.Threshold, eligible.Count, string.Join(",", group.Reserved.Keys));
			return group;
		}

		/// <summary>
		///     A slot falls under the group's rules when its item is at or above the threshold: across the corpus every
		///     rolled slot is quality 2 or better and every free one quality 1, under threshold 2. A quest item never is:
		///     it is shown only to a looter who needs it. An item whose quality the catalog does not know is treated as
		///     at the threshold (25 of the 27 such captured slots were rolled).
		/// </summary>
		public static bool IsReserved(Item item, GroupLootRules rules)
		{
			if (item.Type == ItemType.Quest)
				return false;

			return item.Quality is not { } quality || (uint)quality >= rules.Threshold;
		}

		/// <summary>The allowed-looter grant a viewer gets as the bag streams in.</summary>
		public static NewLooterIIR AllowedLooter(WorldEntity bag, uint fallbackHandle)
		{
			if (bag.GroupLoot is { Closed: false } group)
				return NewLooters.AllowedGroup(bag.Handle, group.Rules.GroupId);

			return NewLooters.Allowed(bag.Handle, bag.AllowedLooterHandle != 0
				? bag.AllowedLooterHandle
				: fallbackHandle);
		}

		/// <summary>Whether <paramref name="player" /> may open the bag at all.</summary>
		/// <remarks>
		///     Outside the group the bag is closed to everybody until the hold ends, since retail names the team as its
		///     allowed looter; every member taking part may open it. What retail answers a refused open is not captured: the window just does not open.
		///     [V0: retail's answer to opening another group's bag]
		/// </remarks>
		public static bool CanOpen(WorldEntity bag, WorldEntity player)
		{
			if (bag.GroupLoot is not { Closed: false } group)
				return true;

			return group.IsEligible(player.Handle);
		}

		/// <summary>
		///     The group half of opening a bag, sent ahead of the window: the allowed looter again, and on the first open
		///     the need/greed popup to every member taking part (retail's order at bag 0x12dd, fr154036: NewAllowedLooter,
		///     the popup, NewCurrentLooter, DispatchOpenLootBag).
		/// </summary>
		public async Task BeforeWindowOpens(INetworkClient client, WorldEntity bag, WorldEntity player)
		{
			if (bag.GroupLoot is not { Closed: false } group)
				return;

			await WorldIir.Send(client, NewLooterCodec.Build(AllowedLooter(bag, player.Handle)));

			if (group.RollsAnnounced)
				return;

			var open = group.Reserved.Where(s => s.Value.Owner == 0 && s.Key < bag.LootItems.Count && bag.LootItems[s.Key] != 0).Select(s => (uint)s.Key).ToList();
			if (open.Count == 0)
				return;

			group.RollsAnnounced = true;
			var popup = NeedGreedRollCodec.Build(new DoNeedGreedRollForItemsInLootBag(bag.Handle, open, BagInventory(bag)));
			foreach (var member in MembersInRange(bag, group))
				await SendToCharInterface(member.Client!, GameCharInterfaceMethods.DispatchDoNeedGreedRollForItemsInLootBag, popup);

			_logger.LogInformation("Loot: need/greed on bag 0x{Bag:X8} slot(s) {Slots}, opened by {Player}.", bag.Handle, string.Join(",", open), player.Name);
		}

		/// <summary>c2s DoNeedGreedRollForItem: a Need or Greed press.</summary>
		public Task HandleRoll(INetworkClient client, DoNeedGreedRollForItem request)
		{
			// Retail clears the roll line's canNeed on about a third of captured rolls, and the corpus does not say on
			// what: the same character gets both values on the same item at the same level. The server sends the
			// majority form, canNeed = 1, and so honours every Need press. The flag only changes the chat line: a roll
			// with it clear still wins on its number. [V0: what retail's canNeed flag keys on]
			return Vote(client, request.BagHandle, (int)request.ItemPos, new NeedGreedVote(false, request.Need, (uint)Random.Shared.Next(1, 101)));
		}

		/// <summary>c2s PassNeedGreedForItem: a Pass press.</summary>
		public Task HandlePass(INetworkClient client, PassNeedGreedForItem request)
		{
			return Vote(client, request.BagHandle, (int)request.ItemPos, new NeedGreedVote(true, false, 0));
		}

		private async Task Vote(INetworkClient client, uint bagHandle, int position, NeedGreedVote vote)
		{
			if (!TryGroupBag(client, bagHandle, out var player, out var bag, out var group) || !group.IsEligible(player.Handle)
			    || !group.Reserved.TryGetValue(position, out var slot) || slot.Owner != 0 || !slot.Votes.TryAdd(player.Handle, vote))
			{
				_logger.LogInformation("Loot: need/greed vote on bag 0x{Bag:X8} slot {Slot} ignored (not a member, not an open slot, or already voted).", bagHandle, position);
				return;
			}

			var line = vote.Pass
				? NeedGreedUpdates.Passed(bag.Handle, player.Handle, (uint)position)
				: NeedGreedUpdates.Rolled(bag.Handle, player.Handle, (uint)position, vote.Roll, vote.Need, true);
			await ToMembers(bag, group, LootCharNeedGreedUpdateCodec.Build(line));

			_logger.LogInformation("Loot: {Player} {Choice} on bag 0x{Bag:X8} slot {Slot}{Roll}.", player.Name, vote.Pass ? "passed" : vote.Need ? "rolled Need" : "rolled Greed", bag.Handle, position,
				vote.Pass ? "" : $" ({vote.Roll})");

			if (group.Eligible.All(slot.Votes.ContainsKey))
				await Settle(bag, group, position, slot);
		}

		/// <summary>
		///     Every member has answered a slot: announce the outcome, publish the reserved table, and hand the item over.
		/// </summary>
		private async Task Settle(WorldEntity bag, GroupLootBag group, int position, ReservedSlot slot)
		{
			var winner = Winner(slot.Votes);

			await ToMembers(bag, group, LootCharNeedGreedUpdateCodec.Build(NeedGreedUpdates.Won(bag.Handle, winner ?? 0, (uint)position)));

			if (winner is not { } winnerId)
			{
				// Everybody passed: the slot leaves the group's table and is anyone's.
				group.Reserved.Remove(position);
				await ToMembers(bag, group, LootSpecialLootUpdateCodec.Build(ReservedTable(bag, group)));
				_logger.LogInformation("Loot: everyone passed on bag 0x{Bag:X8} slot {Slot}; it is free loot.", bag.Handle, position);
				return;
			}

			slot.Owner = winnerId;
			await ToMembers(bag, group, LootSpecialLootUpdateCodec.Build(ReservedTable(bag, group)));
			_logger.LogInformation("Loot: {Winner:X8} won bag 0x{Bag:X8} slot {Slot}.", winnerId, bag.Handle, position);
			await HandOver(bag, group, position, winnerId);
		}

		/// <summary>Need beats Greed, then the higher roll; a tie goes to whoever rolled first.</summary>
		public static uint? Winner(IReadOnlyDictionary<uint, NeedGreedVote> votes)
		{
			return votes.Where(v => !v.Value.Pass).OrderByDescending(v => v.Value.Need).ThenByDescending(v => v.Value.Roll).Select(v => (uint?)v.Key).FirstOrDefault();
		}

		/// <summary>
		///     Gives a settled slot to its owner: straight into the backpack, then out of every member's window - the
		///     order retail sends for bag 0x12dd slot 1 (fr154267: DispatchAddItem, then LootRemoveItems). An owner out of
		///     range or with a full backpack keeps the slot reserved and takes it from the bag themselves.
		/// </summary>
		private async Task HandOver(WorldEntity bag, GroupLootBag group, int position, uint ownerId)
		{
			if (position >= bag.LootItems.Count || bag.LootItems[position] == 0)
				return;

			var item = bag.LootItems[position];

			var owner = MembersInRange(bag, group).FirstOrDefault(m => m.Handle == ownerId);
			if (owner?.Client == null)
			{
				_logger.LogInformation("Loot: {Owner:X8} is out of range of bag 0x{Bag:X8}; slot {Slot} stays theirs to take.", ownerId, bag.Handle, position);
				return;
			}

			bag.LootItems[position] = 0;
			if (await _economy.GrantItemToBackpack(owner.Client, item) == null)
			{
				bag.LootItems[position] = item;
				await WorldIir.Send(owner.Client, FeedbackCodec.Build(Feedbacks.InventoryFull(owner.Handle)));
				return;
			}

			await ToMembers(bag, group, LootRemoveItemsCodec.Build(bag.Handle, (uint)position));
			await TearDownIfEmpty(bag);
		}

		/// <summary>
		///     The other members see a take: the taker as the bag's current looter, the slots leaving, and the current
		///     looter cleared - the bracket retail sends a member who is not looting.
		///     [V2: xxx_rogue-assassin_login_level80_20260808-1612_a.tshark.json frame 57423, bag 0x1126]
		/// </summary>
		public async Task MirrorTake(WorldEntity bag, uint takerHandle, IReadOnlyList<uint> positions)
		{
			if (bag.GroupLoot is not { } group || positions.Count == 0)
				return;

			var taking = NewLooterCodec.Build(NewLooters.Current(bag.Handle, takerHandle));
			var removed = LootRemoveItemsCodec.Build(bag.Handle, [.. positions]);
			var done = NewLooterCodec.Build(NewLooters.Current(bag.Handle, 0));
			foreach (var member in MembersInRange(bag, group).Where(m => m.Handle != takerHandle))
			{
				await WorldIir.Send(member.Client!, taking);
				await WorldIir.Send(member.Client!, removed);
				await WorldIir.Send(member.Client!, done);
			}
		}

		// --- the end of the group's hold --------------------------------------------------------------------------

		/// <summary>
		///     The hold is over: clear the allowed looter and cancel the rolls for everyone taking part, as retail does
		///     90.0 s after the drop, and leave what is left to whoever takes it.
		/// </summary>
		public async Task EndHold(WorldEntity bag)
		{
			if (bag.GroupLoot is not { Closed: false } group)
				return;

			group.Closed = true;
			bag.AllowedLooterHandle = 0;
			foreach (var member in MembersInRange(bag, group))
			{
				await WorldIir.Send(member.Client!, NewLooterCodec.Build(NewLooters.Allowed(bag.Handle, 0)));
				if (group.RollsAnnounced)
					await SendToCharInterface(member.Client!, GameCharInterfaceMethods.DispatchCancelNeedGreedRollForItemsInLootBag, LootBagIdCodec.Build(bag.Handle));
			}

			_logger.LogInformation("Loot: group 0x{Group:X8}'s hold on bag 0x{Bag:X8} is over; what is left is anyone's.", group.Rules.GroupId, bag.Handle);
		}

		// --- helpers ------------------------------------------------------------------------------------------------

		private bool TryGroupBag(INetworkClient client, uint bagHandle, out WorldEntity player, out WorldEntity bag, out GroupLootBag group)
		{
			player = null!;
			bag = null!;
			group = null!;
			if (_sim.PlayerWorldEntity(client) is not { } found || !_sim.World.ZoneForEntity(found).TryGet(bagHandle, out var foundBag) || !foundBag.IsLootable
			    || foundBag.GroupLoot is not { Closed: false } foundGroup)
				return false;

			(player, bag, group) = (found, foundBag, foundGroup);
			return true;
		}

		private IEnumerable<WorldEntity> MembersInRange(WorldEntity bag, GroupLootBag group)
		{
			return _sim.World.ZoneForEntity(bag).PlayersInRange(bag.Position, WorldSimulation.PlayerInterestRange).Where(p => p.Client != null && group.IsEligible(p.Handle));
		}

		private async Task ToMembers(WorldEntity bag, GroupLootBag group, byte[] iir)
		{
			foreach (var member in MembersInRange(bag, group))
				await WorldIir.Send(member.Client!, iir);
		}

		private static Task SendToCharInterface(INetworkClient client, GameCharInterfaceMethods method, byte[] body)
		{
			return client.SendAsync(new Rpc(CharAgentSender, client.Endpoint(RpcInterfaces.GameCharInterfaceType), method, body));
		}

		/// <summary>The reserved table as retail sends it: every slot still under the rules, the owner (0, 0) while undecided.</summary>
		private static LootSpecialLootUpdateIIR ReservedTable(WorldEntity bag, GroupLootBag group)
		{
			return new LootSpecialLootUpdateIIR(bag.Handle, [
				.. group.Reserved.Select(s => new SpecialLootOwner((uint)s.Key, s.Value.Owner == 0
					? new EntityId(0, 0)
					: EntityIds.Character(s.Value.Owner)))
			]);
		}

		/// <summary>The bag as it stands, for the popup: its own inventory, less the slots already taken.</summary>
		private static ProtoInventoryGame BagInventory(WorldEntity bag)
		{
			// A group bag's record is always one WithLootContents built; a popup listing an empty stand-in would show the
			// members a different bag from the one they opened, so a missing blob throws.
			if (!WorldObjectColumns.TryLocateContents(bag.SpawnBody, out var contents, out _) || contents.Inventory == null)
				throw new InvalidOperationException($"Group loot bag 0x{bag.Handle:X8} has no loot contents in its record.");

			var source = contents.Inventory;
			var inventory = new ProtoInventoryGame { InventoryId = source.InventoryId };
			if (source.ShouldSerializeMaxSize())
				inventory.MaxSize = source.MaxSize;
			if (source.ShouldSerializeDisabledSlotsCount())
				inventory.DisabledSlotsCount = source.DisabledSlotsCount;

			foreach (var entry in source.Items.Where(e => e.Pos < bag.LootItems.Count && bag.LootItems[(int)e.Pos] != 0))
				inventory.Items.Add(entry);

			return inventory;
		}

		/// <summary>A bag a roll emptied goes the way a looted-out bag does: faded for everyone and dropped.</summary>
		private async Task TearDownIfEmpty(WorldEntity bag)
		{
			if (bag.LootItems.Any(i => i != 0) || bag.CashTin > 0)
				return;

			await _broadcaster.BroadcastEntityFade(bag);
			_sim.World.ZoneForEntity(bag).Remove(bag.Handle);
			_logger.LogInformation("Loot: bag 0x{Bag:X8} emptied by its rolls; faded.", bag.Handle);
		}
	}
}
