using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Faolan.Core.Database.Tables
{
	/// <summary>
	///     An NPC whose greeting line and farewell line retail draws at random, each time its window opens or closes,
	///     independent of the options around them.
	/// </summary>
	/// <remarks>
	///     <para>
	///         A stored greeting is one captured screen, so it keeps the one line the capture caught with its menu. Laranga
	///         greets with one of five lines ("Hail, I am Wall-Captain Laranga.", "Welcome to the city of Tortage!...",
	///         "Greetings, friend.", "Another day on Tortage...", "And what brings you to this part of the island?") on any
	///         menu, and a level 1-10 barbarian capture shows Welcome, Greetings, then Welcome again in one session: a
	///         draw, not the first-meeting/repeat counter most NPCs follow (<see cref="ConversationEntry.RepeatGreeting" />).
	///     </para>
	///     <para>
	///         For an NPC listed here <c>ConversationService.RotateGreetingLine</c> swaps the opening screen's line for one
	///         drawn from the lines of all its greetings, and <c>ConversationService.PickFarewell</c> answers "Goodbye" with
	///         any of its farewells. Authored from the captures, not harvested, so a conversations re-import keeps it.
	///     </para>
	///     <para>
	///         An NPC is listed when the captures hold two or more of its one-line greetings or farewells. Of 591 greetings
	///         re-opened in one capture with the same map, menu and quest state, 442 change line; an even draw over each
	///         NPC's lines predicts 425. Not listed: an NPC whose lines follow the quest state instead (Casilda 9411, whose
	///         greetings are the steps of her escort).
	///     </para>
	/// </remarks>
	public class RotatingGreeting
	{
		[Key]
		[DatabaseGenerated(DatabaseGeneratedOption.None)]
		public uint NpcTemplateId { get; set; }

		[ForeignKey(nameof(NpcTemplateId))]
		public virtual NpcTemplate NpcTemplate { get; set; } = null!;
	}
}
