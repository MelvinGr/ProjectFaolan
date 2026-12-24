using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Core.Database.Tables
{
	/// <summary>
	///     One change a spell makes to the threat list of the creature it lands on - a taunt, a detaunt, a step up or down
	///     the list - as the client's spell record states it.
	/// </summary>
	/// <remarks>
	///     Key is the natural (SpellId, Sequence), Sequence being the element's position among the record's hate elements,
	///     so a re-harvest reproduces the same rows.
	/// </remarks>
	[PrimaryKey(nameof(SpellId), nameof(Sequence))]
	public class SpellHateEffect
	{
		public uint SpellId { get; set; }

		[ForeignKey(nameof(SpellId))]
		public virtual Spell Spell { get; set; } = null!;

		public uint Sequence { get; set; }

		/// <summary>
		///     The GameAction type that stated it (<c>HateValueAdd</c> 53100, <c>HateModify</c> 53102, ...), verbatim. It
		///     is what says how to read <see cref="Amount" />.
		/// </summary>
		public uint Kind { get; set; }

		/// <summary>
		///     Threat in the wire's hundredths on an add, percent on a modify, 0 on the kinds that only move the caster's
		///     place in the list.
		/// </summary>
		public int Amount { get; set; }

		/// <summary>Which kind of threat it changes, the client's own index. -1 is every kind.</summary>
		public int HateType { get; set; }
	}
}
