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
	///         Delia's "You took something from Raboz." (2304) likewise leaves once the West Wall Guard step (10215) is
	///         completed, where a 13-15 barbarian capture's next greeting offers the shirts hand-in instead (frame 77026);
	///         a requirement row holds it back until that step is taken. Her shirts hand-in (2307) does the same for the
	///         next step (10216). Padraig's "Is there something you need, Padraig?" (10414) leaves with The Innkeeper's
	///         Rage (12945) held in either state, one row per state: his greetings are stored ungated, and retail never
	///         offers it again after the grant (a 10-13 barbarian capture, frame 86081). Redrik's "I have a note from
	///         Turach." and the Buccaneer's ore crate line leave once their Legendary Turach step (10163, 10289) is done.
	///         The beach Blacksmith's "Greetings to you, as well. How are you?" leaves once Dead Men's Tools (14020) is
	///         completed: it opens that quest's pitch, and his one captured variant replaces it with the next turn-in, so
	///         <c>ConversationService.SpentOffers</c> has no pure subset to drop it by.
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
