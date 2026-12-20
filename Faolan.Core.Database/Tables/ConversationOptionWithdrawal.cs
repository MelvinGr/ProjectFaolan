using System.ComponentModel.DataAnnotations.Schema;
using Faolan.Core.Database.Attributes;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Core.Database.Tables
{
	/// <summary>
	///     An option an NPC stops offering once the player has a quest in a given state, whatever greeting carries it.
	/// </summary>
	/// <remarks>
	///     <para>
	///         A stored greeting is one captured menu, and the options on it reflect the capturing player's state. Laranga
	///         offers "I'm looking for Nadini." (option 1061) on every greeting until the quest *Nadini* (10915) is
	///         completed and on none after it (a level 1-10 barbarian capture: present through frame 8916, 10915 completes
	///         at frame 33493, absent from every later menu). His greetings gated on later quests were captured from a
	///         player who had not finished 10915, so they carry the option; this row withdraws it from a player who has.
	///     </para>
	///     <para>
	///         The quest state is part of the key, so one option can leave with a quest held in either state: Padraig's
	///         "Is there something you need, Padraig?" (10414) leaves once The Innkeeper's Rage (12945) is granted, active
	///         or completed (a 10-13 barbarian capture never sees it again after the grant, frame 86081), as two rows.
	///     </para>
	///     <para>
	///         Authored from the captures rather than harvested, so a conversations re-import leaves it alone. Served by
	///         <c>ConversationService.UnavailableOffersFor</c>, which leaves a withdrawn option off the answer list.
	///     </para>
	/// </remarks>
	[PrimaryKey(nameof(NpcTemplateId), nameof(OptionId), nameof(QuestId), nameof(QuestState))]
	public class ConversationOptionWithdrawal
	{
		public uint NpcTemplateId { get; set; }

		[ForeignKey(nameof(NpcTemplateId))]
		public virtual NpcTemplate NpcTemplate { get; set; } = null!;

		/// <summary>The option's LDB string id, as a screen's ContentKey lists it (<c>50001:N</c>).</summary>
		public uint OptionId { get; set; }

		public uint QuestId { get; set; }

		[ForeignKey(nameof(QuestId))]
		public virtual QuestDefinition Quest { get; set; } = null!;

		/// <summary>The state of <see cref="QuestId" /> from which the option is withdrawn.</summary>
		[ConstrainToEnumValues]
		public QuestState QuestState { get; set; }
	}
}
