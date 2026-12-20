using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Core.Database.Tables
{
	/// <summary>
	///     An option an NPC offers only to a player who has taken a given quest (holds it active or has completed it),
	///     whatever greeting carries it.
	/// </summary>
	/// <remarks>
	///     <para>
	///         A stored greeting is one captured menu, and the quests the capturing player held were recorded as its gates
	///         whether or not they had anything to do with it, so a gate alone cannot say which of them unlocks an offer.
	///         Where the captures show the unlock some other way it is written here. Idogbe offers "Hurt by the blockade,
	///         friend?" (option 19655, the quest Evil Deeds of Evil Men, 14792) only once Traces of the Past (10607) is
	///         taken: in a 5-10 bear shaman capture his marker goes silver at the Gutting the Beasts grant and gold again
	///         only just before 14792 is granted (frames 73686, 74305, 107542), while menus carrying the offer were stored
	///         under unrelated gates too. Laranga offers his city quests (Bushwhacking, Stalkers in the
	///         Wild, The Unwritten Law) only once Tina has his letter (<see cref="AfterFirstGoal" />); his greetings recorded
	///         after it are otherwise borrowed for a player who has not delivered it. Turach, outside the gate, holds his
	///         ("That is a fine weapon.", The Wine Cellar) until Laranga lets the player in, which is when The Barmaid (10287)
	///         is granted in all three captures that reach the gate: every capture walks straight from his stonebrick hand-in
	///         to Laranga. So does Ninus, whom every capture meets past the gate. Night Tina's
	///         "Arias never made it to the harbor." waits for Spirited Away (11177), granted as the Arias scene completes
	///         Paranoia, and her "Nadini sent me to talk to you." for the rogue's Awakening I (11317), which Nadini grants
	///         when she sends the player to her. Her "You need something, Tina?" waits for Gaining Strength II (14395),
	///         granted as the volcano escape (Escaping Lava, 12796) completes Letter to the King II, and her "Arias sent a
	///         letter to King Conan." for A Letter to the King (12702) past its goal, Redrik taking the letter. The Guard (10286)
	///         cannot mark the gate: it is
	///         held active from Turach's hand-in to Laranga.
	///     </para>
	///     <para>
	///         Several rows for one option are alternatives: any one met shows it. Authored from the captures rather than
	///         harvested, so a conversations re-import leaves it alone. Served by <c>ConversationService.BlockedOptions</c>.
	///     </para>
	/// </remarks>
	[PrimaryKey(nameof(NpcTemplateId), nameof(OptionId), nameof(QuestId))]
	public class ConversationOptionRequirement
	{
		public uint NpcTemplateId { get; set; }

		[ForeignKey(nameof(NpcTemplateId))]
		public virtual NpcTemplate NpcTemplate { get; set; } = null!;

		/// <summary>The option's LDB string id, as a screen's ContentKey lists it (<c>50001:N</c>).</summary>
		public uint OptionId { get; set; }

		/// <summary>The quest the player must have taken, in either state.</summary>
		public uint QuestId { get; set; }

		/// <summary>
		///     The quest must also be past its first goal: that goal met, or the quest completed. Laranga offers his city
		///     quests only once The Barmaid's (10287) first goal, handing Tina his letter (400), is met: no capture talks to
		///     him between the gate and the letter, and the 5-10 bear shaman capture shows them while the quest's second goal,
		///     asking Tina about Nadini, is still open (frame 44684).
		/// </summary>
		public bool AfterFirstGoal { get; set; }

		[ForeignKey(nameof(QuestId))]
		public virtual QuestDefinition Quest { get; set; } = null!;
	}
}
