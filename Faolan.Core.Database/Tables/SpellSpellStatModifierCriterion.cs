using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Core.Database.Tables
{
	/// <summary>
	///     One condition on a <see cref="SpellSpellStatModifier" /> - the element's `[id][value][operator]` triple, in
	///     wire order.
	/// </summary>
	/// <remarks>
	///     A passive states one modifier per feat rank and lets the criteria pick the trained one: <c>Ring of Fire</c>
	///     (4282304) carries five rows each for stats 447, 171 and 294, row n gated <c>93 HasFeat &lt;rank n&gt;,
	///     103 HasNotFeat &lt;rank n+1&gt;, 4 And</c> on wire feat ids 1100600..1100604. Without the run every rank's row
	///     would be folded together. Stored verbatim, the operators nothing evaluates included, like
	///     <see cref="SpellStatEffectCriterion" />.
	/// </remarks>
	[PrimaryKey(nameof(SpellId), nameof(Sequence), nameof(Pos))]
	public class SpellSpellStatModifierCriterion
	{
		public uint SpellId { get; set; }

		/// <summary>The modifier's ordinal within its record - <see cref="SpellSpellStatModifier.Sequence" />.</summary>
		public int Sequence { get; set; }

		[ForeignKey($"{nameof(SpellId)},{nameof(Sequence)}")]
		public virtual SpellSpellStatModifier Modifier { get; set; } = null!;

		/// <summary>This criterion's ordinal within the element's run, which is a postfix expression.</summary>
		public uint Pos { get; set; }

		/// <summary>The condition's subject - a stat id, 0 on the operators that take no operand.</summary>
		public uint CriterionId { get; set; }

		public uint Value { get; set; }

		/// <summary>The comparison, logic or subject-selector operator - <c>CriteriaOperator</c> where it is named.</summary>
		public uint Operator { get; set; }
	}
}
