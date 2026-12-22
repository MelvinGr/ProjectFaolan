using System.Collections.Generic;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     What a raid boss, or the creature that carries its loot, leaves in its bag: the items retail's bag held, in
	///     place of the map's random pool.
	/// </summary>
	/// <remarks>
	///     Each list is the one bag captured off that creature, slot order kept and a repeated item repeated, so the kill
	///     drops that bag. One kill each is all the captures hold, so nothing here says how retail varies a boss's bag
	///     from kill to kill. The items are in the <c>Items</c> table. The Avatar's first Treasures (22782) and the
	///     Yothians' and Whisperer's own deaths left no bag in reach of the capture, and are not here.
	///     [V2: the level 80 Slithering Chaos capture and the three-part Palace of Cetriss capture, each bag paired with
	///     its kill by <c>NpcKillLootExtractor</c>.]
	/// </remarks>
	public static class BossLoot
	{
		private static readonly Dictionary<uint, uint[]> ByTemplate = new()
		{
			// The Slithering Chaos (map 3078).
			[22783] = [4868490, 5064259, 5064325, 5064264], // The Avatar's Treasures, the second
			[22784] = [4868490, 5064250, 5064245, 5064229], // The Avatar's Treasures, the last
			// The Palace of Cetriss (map 3082).
			[22235] = [5055053, 5055082, 5054928, 5054926], // Desert Raider Sagaris, for the Yothians and The Whisperer
			[22212] = [5055041, 5055061, 5054929, 5054926], // Emerald Leviathan
			[22213] = [4503165, 5052862, 5055079, 5054928, 5054926], // Igneous
			[22270] = [5054928, 5054926, 5055040, 5054961, 5055694, 5055700, 5054920], // The Emerald Lotus
			[22216] = [5054924, 5054925, 5054923, 5054929, 5055050, 5055078, 5055707, 5055699, 5055707], // Cetriss
			[22217] = [5054929, 5054926, 5054922, 5054925, 5055713, 5055720, 5052864, 5052957] // Ethram-Fal
		};

		/// <summary>The bag a creature of <paramref name="templateId" /> leaves, or null for one that rolls the map's pool.</summary>
		public static IReadOnlyList<uint>? For(uint templateId)
		{
			return ByTemplate.GetValueOrDefault(templateId);
		}
	}
}
