using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Core.Database.Tables
{
	/// <summary>
	///     One proc a buff carries while it runs - Blood Rage's "the barbarian's rate of health regeneration and maximum
	///     health have a chance of being increased by their attacks". The buff hangs an extra spell off its carrier's
	///     attacks, to fire on a trigger.
	/// </summary>
	/// <remarks>
	///     <para>
	///         GameAction 53213 <c>AddProc</c> <c>[88 self, 236 target, 117 trigger, 73 flags, 237 procs per minute,
	///         66 getting]</c> in the spell record's element list - the buff form of <see cref="FeatProc" />, which
	///         hangs the same shape off a combo or a spell line instead. The key names and the trigger and rate units
	///         are the ones <see cref="FeatProc" /> documents.
	///     </para>
	///     <para>
	///         A buff often states one proc several times under feat conditions, each at its own rate: Blood Rage
	///         (1093373) carries six, 15 procs per minute without feat 122400 and one more per feat rank up to 20.
	///         <see cref="RequiredFeatId" /> and <see cref="ExcludedFeatId" /> are those conditions
	///         (<c>HasFeat</c> 93 and <c>HasNotFeat</c> 103 on the element's criteria). An element whose criteria test
	///         anything else is not imported.
	///     </para>
	/// </remarks>
	[PrimaryKey(nameof(SpellId), nameof(Sequence))]
	public class SpellProc
	{
		/// <summary>The buff that carries the proc (<see cref="Spell.Id" />, the base id).</summary>
		public uint SpellId { get; set; }

		[ForeignKey(nameof(SpellId))]
		public virtual Spell Spell { get; set; } = null!;

		/// <summary>Position among the spell's <c>AddProc</c> elements, in record order.</summary>
		public int Sequence { get; set; }

		/// <summary>The spell the proc casts on the carrier - key 88. Null when it only affects the target.</summary>
		public uint? SelfSpellId { get; set; }

		/// <summary>The spell the proc casts on the target - key 236. Null when it only affects the carrier.</summary>
		public uint? TargetSpellId { get; set; }

		/// <summary>Key 117, a <see cref="Faolan.Core.Enums.FeatProcTrigger" /> value, stored raw.</summary>
		public uint Trigger { get; set; }

		/// <summary>Key 73, carried and not interpreted.</summary>
		public uint Flags { get; set; }

		/// <summary>Key 237, procs per minute.</summary>
		public int ProcsPerMinute { get; set; }

		/// <summary>Key 66: the <c>AddProcGetting…</c> twin, which fires on the carrier being hit rather than hitting.</summary>
		public bool Getting { get; set; }

		/// <summary>The wire feat id (<c>CharacterFeats.FeatId</c>) the carrier must have trained, or null.</summary>
		public uint? RequiredFeatId { get; set; }

		/// <summary>The wire feat id the carrier must not have trained, or null.</summary>
		public uint? ExcludedFeatId { get; set; }
	}
}
