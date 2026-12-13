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
