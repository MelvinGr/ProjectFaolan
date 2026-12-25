using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Core.Database.Tables
{
	/// <summary>
	///     An item an NPC hands over when the player picks a given answer, for a quest whose open goal is to obtain it.
	/// </summary>
	/// <remarks>
	///     <para>
	///         Donus gives his shirt (29219) for The Shirts off Their Backs (10591) as the player picks option 8968: a
	///         14-16 bear shaman capture has the DispatchAddItem and goal 3703's Satisfied together in frame 35109, ahead
	///         of his reply in frame 35117. An item handed over as a quest is accepted is not one of these; it follows
	///         from the quest's own delivery goal (<c>QuestProgress.HandedOverItems</c>).
	///     </para>
	///     <para>
	///         Authored from the captures rather than harvested, so a conversations re-import leaves it alone. Served by
	///         <c>QuestProgressionService.GiveAnswerItems</c>.
	///     </para>
	/// </remarks>
	[PrimaryKey(nameof(NpcTemplateId), nameof(OptionId), nameof(QuestId), nameof(ItemTemplateId))]
	public class ConversationOptionItem
	{
		public uint NpcTemplateId { get; set; }

		[ForeignKey(nameof(NpcTemplateId))]
		public virtual NpcTemplate NpcTemplate { get; set; } = null!;

		/// <summary>The option's LDB string id, as a screen's ContentKey lists it (<c>50001:N</c>).</summary>
		public uint OptionId { get; set; }

		/// <summary>The quest whose open collect goal asks for the item.</summary>
		public uint QuestId { get; set; }

		[ForeignKey(nameof(QuestId))]
		public virtual QuestDefinition Quest { get; set; } = null!;

		public uint ItemTemplateId { get; set; }

		[ForeignKey(nameof(ItemTemplateId))]
		public virtual Item ItemTemplate { get; set; } = null!;
	}
}
