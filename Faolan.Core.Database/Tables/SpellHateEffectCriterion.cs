using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Core.Database.Tables
{
	/// <summary>
	///     One condition on a <see cref="SpellHateEffect" /> - the `[id][value][operator]` triple the element carries, in
	///     wire order. The twin of <see cref="SpellAreaEffectCriterion" />, stored verbatim for the same reason.
	/// </summary>
	[PrimaryKey(nameof(SpellId), nameof(Sequence), nameof(Pos))]
	public class SpellHateEffectCriterion
	{
		public uint SpellId { get; set; }

		public uint Sequence { get; set; }

		[ForeignKey($"{nameof(SpellId)},{nameof(Sequence)}")]
		public virtual SpellHateEffect Effect { get; set; } = null!;

		/// <summary>The criterion's place in the run, which is a postfix expression: the order carries the meaning.</summary>
		public uint Pos { get; set; }

		public uint CriterionId { get; set; }

		public uint Value { get; set; }

		public uint Operator { get; set; }
	}
}
