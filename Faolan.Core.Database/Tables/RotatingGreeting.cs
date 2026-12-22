using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Faolan.Core.Database.Tables
{
	/// <summary>
	///     An NPC whose greeting line retail draws at random each time the player opens its window, independent of the
	///     options that follow.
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
	///         drawn from the lines of all its greetings. Authored from the captures, not harvested, so a conversations
	///         re-import keeps it.
	///     </para>
	///     <para>
	///         The evidence is <c>--report quest-conformance</c>'s greeting-draw census: a re-opened greeting whose line
	///         changes over the same menu, map and captured quest state, and comes back (A, B, A) in one session. An NPC
	///         is listed only when every line its greetings carry was seen drawn that way, because the draw takes any of
	///         them: Valeria, Rhiderch, Delia, Battlemaster Bronwith and Blaine draw too, but each carries a greeting line
	///         no capture caught in the draw, which may belong to a quest state.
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
