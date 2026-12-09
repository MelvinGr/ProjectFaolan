using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Faolan.Core.Database.Tables;

namespace Faolan.GameServer.Combat
{
	/// <summary>
	///     Provisional loot rules: a kill has a chance to drop a loot bag, which is a world object spawned at the death
	///     spot that expires after a timeout.
	/// </summary>
	/// <remarks>
	///     The random drop's chance and contents are not modelled from captured data, so that part is a coin flip; the
	///     quest items a creature carries are (<see cref="RollQuestDrops" />).
	///     The roll is passed in, which keeps the decision pure and testable.
	/// </remarks>
	public static class LootResolver
	{
		/// <summary>Chance a kill drops a loot bag.</summary>
		public const double DefaultDropChance = 0.5;

		/// <summary>
		///     Coins a dropped bag carries (tin, the wallet wire unit), scaled by the NPC's level.
		/// </summary>
		/// <remarks>
		///     The retail beach bags consistently granted 2 tin per loot - the +2 steps in the 0x2005 wallet captures,
		///     against level 2-5 NPCs. Higher-level values are extrapolated rather than measured. Pure: the caller
		///     supplies the roll.
		/// </remarks>
		public static uint RollCash(double roll, uint npcLevel)
		{
			var max = 1 + npcLevel; // level 2 -> 1..3 tin, centred near the observed 2
			return (uint)(1 + roll * max);
		}

		/// <summary>
		///     The quest items a kill adds to its bag: each of the NPC type's captured quest drops the killer still needs
		///     drops with its measured chance (<see cref="NpcQuestDrop.Drops" /> over <see cref="NpcQuestDrop.Kills" />),
		///     as one to <see cref="NpcQuestDrop.MaxPerBag" /> copies, a bag slot each.
		/// </summary>
		/// <remarks>
		///     Retail drops a quest item only for a looter who still needs it, and then on nearly every kill: 177 of the
		///     187 kills made while the goal was open across the captures (<c>--report quest-drops</c>), with the
		///     crocodiles' second item (8 of 16) the one low rate, and two Crocodile Skins in about half the bags that held
		///     one. The rolls are passed in, which keeps the rule testable.
		/// </remarks>
		/// <param name="drops">The NPC type's captured quest drops.</param>
		/// <param name="needs">Whether the killer still needs an item (<c>QuestProgressionService.NeedsQuestItem</c>).</param>
		/// <param name="roll">A source of rolls in [0,1).</param>
		public static async Task<List<uint>> RollQuestDrops(IEnumerable<NpcQuestDrop> drops, Func<uint, Task<bool>> needs, Func<double> roll)
		{
			var items = new List<uint>();
			foreach (var drop in drops)
			{
				if (drop.Kills == 0 || !await needs(drop.ItemTemplateId) || roll() >= (double)drop.Drops / drop.Kills)
					continue;

				var copies = 1 + (int)(roll() * Math.Max(1u, drop.MaxPerBag));
				for (var i = 0; i < copies; i++)
					items.Add(drop.ItemTemplateId);
			}

			return items;
		}

		/// <summary>True when <paramref name="roll" />, expected in [0,1), is under the drop chance.</summary>
		public static bool RollsDrop(double roll, double dropChance = DefaultDropChance)
		{
			return roll < dropChance;
		}
	}
}
