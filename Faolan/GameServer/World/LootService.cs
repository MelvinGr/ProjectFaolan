using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.Economy;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Network.Protocol;
using Faolan.GameServer.Economy;
using Faolan.GameServer.Quest;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     The loot-window interaction flow: loot-all, single drag, cash, and close.
	/// </summary>
	/// <remarks>
	///     The client's four requests, decoded in <c>protocol_loot_interaction</c>:
	///     <code>
	///     TryLootAll   [loot typetag 0xC87A][bag handle]                 -> grant every bag item, then fade
	///     CloseLootBag [typetag][bag handle]                             -> drop the window without taking
	///     TryLootCash  [typetag][bag handle]                             -> credit the bag's coins to the wallet
	///     TryLootItem  [typetag][bag handle][display index]              -> grant the one dragged item
	///     </code>
	///     <para>
	///         <see cref="LootBroadcaster" /> owns the loot lifecycle - the corpse drop, the bag's fade and close, and
	///         (as its <c>Bags</c>) what each bag holds - while this service is the orchestration on top: it pulls items
	///         off the bag and grants them through the <see cref="IEconomyOutbound" /> port.
	///     </para>
	///     <para>
	///         The client does not add the item locally from the bag, so the server-side item grant is what actually
	///         delivers it; a persist-only take leaves the item un-takeable in the window.
	///     </para>
	/// </remarks>
	public sealed class LootService
	{
		private readonly ICharacterInventoryRepository _database;
		private readonly GroupLootService _groupLoot;
		private readonly IEconomyOutbound _outbound;
		private readonly ILogger _logger;
		private readonly QuestProgressionService _questProgression;
		private readonly LootBroadcaster _loot;

		public LootService(LootBroadcaster loot, GroupLootService groupLoot, IEconomyOutbound outbound, ICharacterInventoryRepository database, QuestProgressionService questProgression,
			ILogger logger)
		{
			_loot = loot;
			_groupLoot = groupLoot;
			_outbound = outbound;
			_database = database;
			_questProgression = questProgression;
			_logger = logger;
		}

		/// <summary>
		///     Grants one looted item, returning it to the bag when the grant fails - a full backpack, or an item the
		///     snapshot cannot build.
		/// </summary>
		/// <remarks>
		///     The bag hands each item over exactly once, so the caller must act on the result: discarding it destroys
		///     the loot and reports the take as a success.
		/// </remarks>
		/// <returns>Whether the player actually received the item.</returns>
		private async Task<bool> GrantLootedItem(INetworkClient client, uint bagHandle, uint itemTemplateId, int position, int? preferredSlot = null)
		{
			if (await _outbound.GrantItemToBackpack(client, itemTemplateId, preferredSlot: preferredSlot) != null)
				return true;

			_loot.Bags.ReturnBagItem(client, bagHandle, itemTemplateId, position);
			return false;
		}

		/// <summary>
		///     A take left items in the bag because the backpack is full: show the client's own "Your inventory is full!"
		///     line and leave the window open.
		/// </summary>
		/// <remarks>
		///     Retail answers a refused Take All with <see cref="Feedbacks.InventoryFull" />, then an empty
		///     LootRemoveItems, and never closes the window: it still shows what did not fit, and every further click is
		///     answered the same way (34 of 34 refusals in the level 18-20 barbarian capture; one bag 28 times, 27 of
		///     them in a row at frames 100458-100576). A take that grants part of the bag gets the feedback after the
		///     grant and before a removal naming only the granted slot (the level 10-13 barbarian capture, frames
		///     48090-48094). A refused drag is not captured; it gets the same answer, with an empty removal.
		/// </remarks>
		private static Task RefuseForFullBackpack(INetworkClient client)
		{
			return WorldIir.Send(client, FeedbackCodec.Build(Feedbacks.InventoryFull(client.Session.Character.Id)));
		}

		/// <summary>
		///     A player used a loot bag: take out the quest items they no longer need, then open the window.
		/// </summary>
		/// <remarks>
		///     A quest item is shown only to a looter who still needs it. A bag that dropped while the goal was open keeps
		///     its quest item until it is opened, and if the goal was met in the meantime - the seventh Sparkling Blue
		///     Stone came out of another bag - retail removes the item from the window just before it opens, in the same
		///     frame as the UseDynel ack: LootRemoveItems naming its slot, then NewCurrentLooter and DispatchOpenLootBag.
		///     A bag that held nothing else opens empty, and the loot-all that follows is answered with an empty
		///     LootRemoveItems and the usual close-and-fade (<see cref="LootBroadcaster.AfterLootTake" />). Measured on a
		///     15-17 barbarian capture: bag 0x2800 (frames 33925-33957, opened after quest 13029 "Sparkling Blue Stones"
		///     was satisfied at 33793) and bag 0x283b (63532-63542).
		/// </remarks>
		/// <returns>False for a non-loot or unknown object, so the caller can surface the gap.</returns>
		public async Task<bool> OpenLootBag(INetworkClient client, uint objectHandle)
		{
			// A group's bag is shared, so one member's quest log does not get to take another's quest item out of it.
			if (client.Session.Character is { } character && !_loot.Bags.IsGroupBag(client, objectHandle))
			{
				var unneeded = new List<uint>();
				foreach (var (position, itemTemplateId) in await _loot.Bags.QuestItemsInBag(client, objectHandle))
				{
					if (!await _questProgression.NeedsQuestItem(character.Id, itemTemplateId))
						unneeded.Add((uint)position);
				}

				if (unneeded.Count > 0)
				{
					_loot.Bags.DiscardBagItems(client, objectHandle, unneeded.Select(p => (int)p));
					await LootBroadcaster.RemoveFromWindow(client, objectHandle, [.. unneeded]);
					_logger.LogInformation("Loot: {Player} no longer needs the quest item(s) at slot(s) {Slots} of bag 0x{Bag:X8}; removed before the window opens.", character.Name,
						string.Join(",", unneeded), objectHandle);
				}
			}

			return await _loot.OpenLootBag(client, objectHandle);
		}

		/// <summary>c2s DoNeedGreedRollForItem - a Need or Greed press on a group bag's roll popup.</summary>
		public Task HandleNeedGreedRoll(INetworkClient client, FaolanStream body)
		{
			return _groupLoot.HandleRoll(client, NeedGreedChoiceCodec.Parse(body.ReadRemainingArray()));
		}

		/// <summary>c2s PassNeedGreedForItem - a Pass press on a group bag's roll popup.</summary>
		public Task HandleNeedGreedPass(INetworkClient client, FaolanStream body)
		{
			return _groupLoot.HandlePass(client, PassNeedGreedCodec.Parse(body.ReadRemainingArray()));
		}

		/// <summary>The client closed the loot window without taking everything.</summary>
		public async Task HandleCloseLootBag(INetworkClient client, Rpc packet, FaolanStream body)
		{
			body.ReadUInt32(); // loot typetag (0xC87A)
			var bagHandle = body.ReadUInt32();
			await _loot.CloseLootBag(client, bagHandle);
		}

		/// <summary>
		///     The loot-all click: grants every item the bag carries into the backpack, persisting and pushing each one.
		/// </summary>
		/// <remarks>
		///     The bag hands its items over exactly once - <c>TakeBagItems</c> clears them - and coins ride
		///     <see cref="HandleLootCash" /> instead.
		/// </remarks>
		public async Task HandleLootAll(INetworkClient client, Rpc packet, FaolanStream body)
		{
			body.ReadUInt32(); // loot typetag (0xC87A)
			var bagHandle = body.ReadUInt32();

			// Read the bag's source NPC before taking: loot-all empties and consumes the bag, and the loot-quest goal
			// needs the source.
			var source = _loot.Bags.BagSource(client, bagHandle);

			var items = _loot.Bags.TakeBagItems(client, bagHandle);
			var granted = new List<uint>(items.Count);
			foreach (var (position, itemTemplateId) in items)
			{
				if (!await GrantLootedItem(client, bagHandle, itemTemplateId, position))
					continue;

				granted.Add((uint)position);

				// A loot goal is satisfied by receiving its quest item, so it advances per granted item rather than
				// once per loot-all. A bag without that item in it, or a take that bounced off a full backpack,
				// advances nothing.
				await _questProgression.AdvanceLootGoals(client, source.Name!, itemTemplateId, source.TemplateId);
			}

			if (items.Count > 0)
			{
				// Count what the player received, not what the bag handed over: the two differ when the backpack fills
				// up mid-loot, and the returned items keep the bag open, since AfterLootTake fades it only once it is
				// truly empty.
				_logger.LogInformation("Loot: granted {Granted} of {Count} item(s) from bag 0x{Bag:X8} to {Player}.", granted.Count, items.Count, bagHandle, client.Session.Character?.Name);
			}

			// The refusal goes out before the confirm, as retail orders them.
			if (granted.Count < items.Count)
				await RefuseForFullBackpack(client);

			// Confirm the take in one message listing every slot the player received; retail's loot-all names them all,
			// the contiguous run [0..n-1]. A slot whose item bounced off a full backpack is left out, since naming it
			// clears it from the window while the bag still holds it, so a take that granted nothing confirms an empty
			// list. A bag emptied this way is consumed and faded; one that still holds items stays open.
			await _loot.AfterLootTake(client, bagHandle, [.. granted]);
		}

		/// <summary>Credits the bag's coins to the player's wallet.</summary>
		/// <remarks>
		///     Coins auto-loot when the window opens: this is the client's first word about a bag, sent before the
		///     player takes anything, so it is not an action the player can decline. Across the corpus 67 of 70 bags
		///     open with it, and the canonical sequence is TryLootCash -> TryLootAll -> CloseLootBag (63 bags) or
		///     TryLootCash -> TryLootItem -> CloseLootBag (4). The server simply credits what the client asks for. It is
		///     also why no bag holds coins alone: it would already be empty when its window opened, so
		///     <c>LootBroadcaster.DropCorpseLoot</c> rolls coins only into a bag that holds an item.
		/// </remarks>
		public async Task HandleLootCash(INetworkClient client, Rpc packet, FaolanStream body)
		{
			body.ReadUInt32(); // loot typetag (0xC87A)
			var bagHandle = body.ReadUInt32();

			var character = client.Session.Character;
			var cash = _loot.Bags.TakeLootCash(client, bagHandle);
			if (cash > 0 && character != null)
			{
				character.Money += cash;
				await _database.SetCharacterMoney(character.Id, character.Money);
				await _outbound.SendUpdateCash(client, character.Money, UpdateCashReason.Gain);
				// Retail follows the balance update with the bag-window removal of the money row.
				await LootBroadcaster.AfterLootCash(client, bagHandle, cash);
				_logger.LogInformation("Loot: {Player} looted {Cash} tin from bag 0x{Bag:X8} (wallet {Balance}).", character.Name, cash, bagHandle, character.Money);
			}
			else
				_logger.LogDebug("TryLootCash for bag 0x{Bag:X8}: no coins to grant.", bagHandle);
		}

		/// <summary>A single drag of one item out of the loot window.</summary>
		/// <remarks>
		///     The client's own signature is
		///     <c>TryLootItem(const ID32&amp; i_cLootBagID, int i_nItemPos, const ID32&amp; i_cCharID, int
		///     i_nDesiredPosition)</c> (docs/re/aoc-client-rpc-methods.json). <c>i_nItemPos</c> runs over the bag's
		///     display indices while <c>i_nDesiredPosition</c> is the backpack slot the player dropped the item on; the
		///     two captured multi-loot sequences show the latter tracking the player's own filling backpack
		///     (0,1,2,...,5,6). The desired slot is honoured as a request only: an occupied or out-of-range slot falls
		///     back to the first free one, because a drag onto a full slot must put the item somewhere rather than
		///     failing or overwriting what is there.
		/// </remarks>
		public async Task HandleLootItem(INetworkClient client, Rpc packet, FaolanStream body)
		{
			body.ReadUInt32(); // loot typetag (0xC87A)
			var bagHandle = body.ReadUInt32();
			var itemIndex = body.ReadUInt32(); // i_nItemPos - which item (display index) the player dragged
			body.ReadUInt32(); // EntityClass.Character (0xC350)
			var looterHandle = body.ReadUInt32(); // i_cCharID - the looter; we key off the session instead
			var desiredPosition = body.ReadUInt32();

			_logger.LogDebug("TryLootItem: bag {Bag:X8} index {Index} -> looter {Looter:X8} desired slot {Slot}.", bagHandle, itemIndex, looterHandle, desiredPosition);

			var source = _loot.Bags.BagSource(client, bagHandle);
			var item = _loot.Bags.TakeBagItem(client, bagHandle, (int)itemIndex);
			if (item != null && !await GrantLootedItem(client, bagHandle, item.Value, (int)itemIndex, (int)desiredPosition))
			{
				// The item went back to its slot, so the window keeps showing it: the removal names no slot.
				await RefuseForFullBackpack(client);
				await _loot.AfterLootTake(client, bagHandle);
				return;
			}

			if (item != null)
				await _questProgression.AdvanceLootGoals(client, source.Name!, item.Value, source.TemplateId); // The goal wants this one item

			// Confirm the take: tell the client to remove the dragged slot from the open window. AfterLootTake consumes
			// and fades the bag only once it is fully emptied, so a partial drag leaves it open with the rest.
			await _loot.AfterLootTake(client, bagHandle, itemIndex);
		}
	}
}
