using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations.Schema;

namespace Faolan.Core.Database.Tables
{
	/// <summary>
	///     One creature a mount can seat its rider on, as the mount's ride buff states it: a
	///     <c>SummonMount</c> GameAction (53244) element of the summon's "Mounted" buff record (RDB 1040005).
	/// </summary>
	/// <remarks>
	///     <para>
	///         This, not <see cref="Mount.CreatureId" /> (RDB field 186), is the creature the server puts in the
	///         <c>Mount</c> stat. Field 186 agrees with it on 127 of the 155 mounts and names something else on 28: a
	///         sibling creature or not a creature at all (the eight Zath mounts' field 186 is the spider's mesh file, 5063383, on
	///         which the client sticks at "Mounting" for good). The buff names a <c>monsterdata</c> record (RDB
	///         1010201) every time.
	///     </para>
	///     <para>
	///         Most mounts have one row and no condition. Five pick by riding rank: their buff carries four
	///         <c>SummonMount</c> elements gated on the Basic Riding feats with <c>HasFeat</c> (93) and
	///         <c>HasNotFeat</c> (103), so Blood of Zath seats an untrained rider on 5069280 and one past 299902 on
	///         <c>Spider_Mount_Red_exoticspeed</c> (5069221). Those two operators, alone or ANDed, are
	///         the only conditions the shipped buffs use; the importer refuses any other.
	///     </para>
	/// </remarks>
	[PrimaryKey(nameof(MountId), nameof(Sequence))]
	public class MountCreature
	{
		public uint MountId { get; set; }

		[ForeignKey(nameof(MountId))]
		public virtual Mount Mount { get; set; } = null!;

		/// <summary>The element's order within the buff: the first row whose condition holds is the creature.</summary>
		public uint Sequence { get; set; }

		/// <summary>The <c>monsterdata</c> record (RDB 1010201) the rider is seated on - the <c>Mount</c> stat's value.</summary>
		public uint CreatureId { get; set; }

		/// <summary>
		///     The creature's size in percent - the element's <c>GameAction_SizeScale</c> (key 201), sent as the
		///     <c>MountMonsterScale</c> stat beside <c>Mount</c>. 100 on horses, 160 on bears, 170 on wolves, 200 on
		///     spiders and scorpions; a bear seated at 100 renders the size of a pony.
		/// </summary>
		public uint Scale { get; set; }

		/// <summary>A feat the rider must hold (<c>HasFeat</c>), or null for none.</summary>
		public uint? RequiredFeatId { get; set; }

		/// <summary>A feat the rider must not hold (<c>HasNotFeat</c>), or null for none.</summary>
		public uint? ExcludedFeatId { get; set; }
	}
}
