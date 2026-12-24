using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Enums;
using Faolan.Core.Network;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     What is in a loot bag, and taking things out of it: a loot bag is a world entity, so its contents live on
	///     that entity (<c>WorldEntity.LootItems</c> and <c>.CashTin</c>), and this owns the reads and writes against
	///     them plus the roll that decides what a fresh bag holds.
	/// </summary>
	/// <remarks>
	///     One of three corners of the loot path, which are different questions and only one of which touches the wire:
	///     <see cref="LootService" /> orchestrates the client's four loot opcodes (all, single, cash, close), this
	///     class owns the bag's contents, and <see cref="LootBroadcaster" /> spawns the bag, streams it, fades it and
	///     pushes the window updates.
	///     <para>
	///         Every method resolves the bag from the caller's own zone rather than trusting the handle. A handle is
	///         session-volatile and client-supplied, so a bag one player can see is not automatically one another
	///         player may empty; the zone lookup is what scopes it.
	///     </para>
	/// </remarks>
	public sealed class LootBagContents
	{
		private readonly ICatalogRepository _catalog;
		private readonly IWorldRepository _world;
		private readonly ILogger _logger;
		private readonly WorldSimulation _sim;

		public LootBagContents(WorldSimulation sim, ICatalogRepository catalog, IWorldRepository world, ILogger logger)
		{
			_sim = sim;
			_catalog = catalog;
			_world = world;
			_logger = logger;
		}

		/// <summary>
		///     The source NPC of a loot bag - a corpse bag reuses the dead NPC's entity and handle, so its name is the
		///     NPC's - which is the match key for a LootFromNpc quest goal, since the quest item itself is RDB content
		///     this server does not materialise.
		/// </summary>
		/// <returns>
		///     Both halves together: the template is what a resolved goal matches on, and the name is the fallback for
		///     one whose target has no template row. (null, 0) for a non-bag handle or a bag with no source.
		/// </returns>
		public (string? Name, uint TemplateId) BagSource(INetworkClient client, uint bagHandle)
		{
			var player = _sim.PlayerWorldEntity(client);
			if (player != null && _sim.World.ZoneForEntity(player).TryGet(bagHandle, out var bag) && bag.IsLootable)
				return (bag.LootSourceName, bag.LootSourceTemplateId); // the dead NPC's identity, NOT the bag's "Bag of loot"

			return (null, 0);
		}

		public uint? TakeBagItem(INetworkClient client, uint bagHandle, int index)
		{
			var player = _sim.PlayerWorldEntity(client);
			if (player == null || !_sim.World.ZoneForEntity(player).TryGet(bagHandle, out var bag) || !bag.IsLootable)
				return null;
			if (index < 0 || index >= bag.LootItems.Count || bag.LootItems[index] == 0)
				return null;

			if (bag.GroupLoot is { } group && !group.CanTake(player.Handle, index))
			{
				_logger.LogInformation("Loot: {Player} may not take slot {Index} of bag 0x{Handle:X8} - the group's rules hold it.", player.Name, index, bagHandle);
				return null;
			}

			var item = bag.LootItems[index];
			bag.LootItems[index] = 0; // looted-slot sentinel: survivors keep their stable position for the next drag
			_logger.LogInformation("Loot: {Player} loots item #{Index} (0x{Item:X}) from bag 0x{Handle:X8} ({Left} left).", player.Name, index, item, bagHandle, bag.LootItems.Count(i => i != 0));
			return item;
		}

		/// <summary>Takes every item still in the bag, each with the display position it occupies in the loot window.</summary>
		/// <remarks>
		///     Each taken slot is zeroed rather than the list cleared, so an item the caller cannot grant goes back to
		///     its own position through <see cref="ReturnBagItem" /> and the window's positions stay in step with the bag.
		/// </remarks>
		public IReadOnlyList<(int Position, uint Item)> TakeBagItems(INetworkClient client, uint bagHandle)
		{
			var player = _sim.PlayerWorldEntity(client);
			if (player == null || !_sim.World.ZoneForEntity(player).TryGet(bagHandle, out var bag) || !bag.IsLootable || bag.LootItems.All(i => i == 0))
				return [];

			// Take the still-present items, skipping already-drag-looted slots and, in a group's bag, the slots its rules
			// hold for a roll or for someone else: retail's loot-all on a need/greed bag takes only the free slots.
			var taken = bag.LootItems.Select((item, position) => (Position: position, Item: item))
				.Where(e => e.Item != 0 && (bag.GroupLoot?.CanTake(player.Handle, e.Position) ?? true))
				.ToArray();
			foreach (var (position, _) in taken)
				bag.LootItems[position] = 0;
			_logger.LogInformation("Loot: {Player} loots {Count} item(s) from bag 0x{Handle:X8}.", player.Name, taken.Length, bagHandle);
			return taken;
		}

		/// <summary>Whether the bag is a group's (GroupLootService): several members share its window.</summary>
		public bool IsGroupBag(INetworkClient client, uint bagHandle)
		{
			var player = _sim.PlayerWorldEntity(client);
			return player != null && _sim.World.ZoneForEntity(player).TryGet(bagHandle, out var bag) && bag.GroupLoot != null;
		}

		/// <summary>The quest-typed items still in the bag, each with its display position in the loot window.</summary>
		public async Task<IReadOnlyList<(int Position, uint Item)>> QuestItemsInBag(INetworkClient client, uint bagHandle)
		{
			var player = _sim.PlayerWorldEntity(client);
			if (player == null || !_sim.World.ZoneForEntity(player).TryGet(bagHandle, out var bag) || !bag.IsLootable || bag.LootItems.All(i => i == 0))
				return [];

			var present = bag.LootItems.Select((item, position) => (Position: position, Item: item)).Where(e => e.Item != 0).ToArray();
			var questIds = (await _catalog.GetItems(present.Select(e => e.Item).Distinct().ToArray()))
				.Where(i => i.Type == ItemType.Quest)
				.Select(i => i.Id)
				.ToHashSet();
			return present.Where(e => questIds.Contains(e.Item)).ToArray();
		}

		/// <summary>
		///     Removes items from the bag without granting them to anyone, leaving the looted-slot sentinel in each
		///     position as a take does.
		/// </summary>
		public void DiscardBagItems(INetworkClient client, uint bagHandle, IEnumerable<int> positions)
		{
			var player = _sim.PlayerWorldEntity(client);
			if (player == null || !_sim.World.ZoneForEntity(player).TryGet(bagHandle, out var bag) || !bag.IsLootable)
				return;

			foreach (var position in positions)
			{
				if (position >= 0 && position < bag.LootItems.Count)
					bag.LootItems[position] = 0;
			}
		}

		public void ReturnBagItem(INetworkClient client, uint bagHandle, uint itemTemplateId, int? position = null)
		{
			var player = _sim.PlayerWorldEntity(client);
			if (player == null || !_sim.World.ZoneForEntity(player).TryGet(bagHandle, out var bag))
				return;

			if (position is { } pos and >= 0 && pos < bag.LootItems.Count)
				bag.LootItems[pos] = itemTemplateId;
			else
				bag.LootItems.Add(itemTemplateId);

			_logger.LogWarning("Loot: item 0x{Item:X} could not be granted to {Player}; returned to bag 0x{Handle:X8}.", itemTemplateId, player.Name, bagHandle);
		}

		public uint TakeLootCash(INetworkClient client, uint bagHandle)
		{
			var player = _sim.PlayerWorldEntity(client);
			if (player == null || !_sim.World.ZoneForEntity(player).TryGet(bagHandle, out var bag) || !bag.IsLootable)
				return 0;

			var cash = bag.CashTin;
			bag.CashTin = 0;
			return cash;
		}

		/// <summary>
		///     A few random snapshot-buildable item templates for a loot bag, drawn from the map's loot pool, so what a
		///     corpse holds belongs to where it died.
		/// </summary>
		/// <remarks>
		///     A map with no captured loot pool rolls nothing: an item from the whole catalog would be gear from another
		///     zone and level band, which reads as a bug in play. Without items the kill drops no coins either, so it
		///     leaves no bag unless it carries a quest drop.
		/// </remarks>
		public async Task<List<uint>> RollLootItems(int count, uint mapId)
		{
			if (count <= 0)
				return [];

			return (await _world.GetMapLootSample(mapId, count)).Select(i => i.Id).ToList();
		}
	}
}
