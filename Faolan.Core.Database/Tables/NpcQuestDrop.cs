using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Core.Database.Tables
{
	/// <summary>
	///     A quest-typed item an NPC type drops while the looter still needs it - the Sparkling Blue Stones the Panther
	///     Picts on White Sands carry for "Sparkling Blue Stones". Harvested by the importer's npc-quest-drops module from
	///     captured kills paired with the loot bag each one dropped (<c>NpcKillLootExtractor</c>).
	/// </summary>
	/// <remarks>
	///     The counts are the evidence the drop rate is taken from, measured only over the kills during which the goal was
	///     certainly open (from a capture's first drop of the item off this NPC type to its last): a quest item only
	///     drops while the looter needs it, so a kill outside that stretch says nothing about the rate.
	///     <c>--report quest-drops</c> prints them.
	/// </remarks>
	[PrimaryKey(nameof(NpcTemplateId), nameof(ItemTemplateId))]
	public class NpcQuestDrop
	{
		/// <summary>The NPC type that drops the item.</summary>
		public uint NpcTemplateId { get; set; }

		[ForeignKey(nameof(NpcTemplateId))]
		public virtual NpcTemplate NpcTemplate { get; set; } = null!;

		/// <summary>The quest item (an <see cref="Item" /> of type Quest).</summary>
		public uint ItemTemplateId { get; set; }

		[ForeignKey(nameof(ItemTemplateId))]
		public virtual Item Item { get; set; } = null!;

		/// <summary>Captured kills of this NPC type while the item was being collected.</summary>
		public uint Kills { get; set; }

		/// <summary>How many of those kills left a bag holding the item; the drop chance is Drops / Kills.</summary>
		public uint Drops { get; set; }

		/// <summary>The most copies of the item one captured bag held (each copy is its own bag slot).</summary>
		public uint MaxPerBag { get; set; }
	}
}
