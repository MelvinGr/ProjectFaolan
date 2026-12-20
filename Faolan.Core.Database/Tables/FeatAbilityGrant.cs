using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Core.Database.Tables
{
	/// <summary>
	///     A special ability a feat grants: "Ability - Haste" hands the Barbarian Haste. The ability analogue of
	///     <see cref="FeatSpellGrant" />.
	/// </summary>
	/// <remarks>
	///     GameAction kind 53182 (<c>SpecialAbility</c>, keys <c>[39 Value, 77 Hash, 84 Level, 174 Substate]</c>), whose
	///     key-77 <c>Hash</c> is the ability's four-character tag. A 0x2052 grant carries the same word as
	///     <see cref="Ability.Data0" />, which is the join: "Ability - Haste" carries <c>LJ82</c>, and the captured Haste
	///     grant carries <c>LJ82</c> in slot 147.
	///     <para>
	///         Keyed by the tag rather than <see cref="Ability.Id" /> because the RDB names the ability only by its tag,
	///         and the catalog knows a tag only once a grant of it has been captured. A row whose tag no ability carries
	///         yet grants nothing until one does.
	///     </para>
	///     <para>
	///         The same element on an auto-trained feat is how the class schedule grants an ability
	///         (<c>RdbFeatImporter.ClassAbilityLevels</c>, written to <see cref="ClassAbility" />); this table is what
	///         serves the feats a player trains.
	///     </para>
	/// </remarks>
	[PrimaryKey(nameof(FeatId), nameof(Sequence))]
	public class FeatAbilityGrant
	{
		/// <summary>The RDB feat template id, as <see cref="FeatSpellGrant.FeatId" />.</summary>
		public uint FeatId { get; set; }

		[ForeignKey(nameof(FeatId))]
		public virtual Feat Feat { get; set; } = null!;

		/// <summary>Position among the feat's ability grants, in the record's order.</summary>
		public int Sequence { get; set; }

		/// <summary>The ability's tag: <see cref="Ability.Data0" /> on the ability it grants.</summary>
		public uint AbilityTag { get; set; }
	}
}
