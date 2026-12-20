using System.ComponentModel.DataAnnotations.Schema;
using Faolan.Core.Enums;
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
	///         Mount abilities come this way too, from the riding feats a skill book trains (see
	///         <see cref="Item.TrainsFeatId" />): Basic Riding grants Cavalry Charge, Trample and Hind Leg Kick,
	///         Mammoth Abilities the mammoth's charge and sweep.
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

		/// <summary>
		///     The element's condition, when it has one: the grant applies only where the character's
		///     <see cref="CriterionStat" /> compares to <see cref="CriterionValue" /> by <see cref="CriterionOperator" />.
		///     Null on 1,705 of the 1,723 elements.
		/// </summary>
		/// <remarks>
		///     The client's criteria run (<c>docs/re/criteria-grammar.md</c>) is postfix, but every condition a
		///     <c>SpecialAbility</c> element carries is a single comparison, after an optional subject selector that
		///     pushes nothing: <c>Archetype</c> (stat 31) or <c>SpecializedClass</c> (stat 67), <c>Equal</c> (0) or
		///     <c>Unequal</c> (24). Basic Riding grants the rogue Quick Dismount where Archetype == 3 and the other one
		///     where Archetype != 3, which is what the captured Barbarian (a rogue) and Tempest of Set (a priest) each
		///     hold; Fury of the Slave grants Furious Inspiration where SpecializedClass == 22, the Conqueror, which is
		///     why only the captured Conqueror holds it.
		/// </remarks>
		public uint? CriterionStat { get; set; }

		/// <summary>The value <see cref="CriterionStat" /> is compared to.</summary>
		public uint? CriterionValue { get; set; }

		/// <summary>The comparison - a <c>CriteriaOperator</c>: 0 <c>Equal</c> or 24 <c>Unequal</c>.</summary>
		public uint? CriterionOperator { get; set; }

		/// <summary>The stat id of <see cref="CharacterStatId.Archetype" />, as a criterion names it.</summary>
		public const uint ArchetypeStat = (uint)CharacterStatId.Archetype;

		/// <summary>The stat id of <see cref="CharacterStatId.SpecializedClass" />, as a criterion names it.</summary>
		public const uint SpecializedClassStat = (uint)CharacterStatId.SpecializedClass;

		/// <summary>Whether this grant applies to a character of <paramref name="class" />.</summary>
		public bool AppliesTo(ConanClass @class)
		{
			return Applies(CriterionStat, CriterionValue, CriterionOperator, @class);
		}

		/// <summary>
		///     Evaluates one grant condition for a class. No condition applies to everyone; a condition on any stat but
		///     archetype or class, or with any operator but <c>Equal</c> and <c>Unequal</c>, applies to no one, since
		///     the importer stores no other kind.
		/// </summary>
		public static bool Applies(uint? stat, uint? value, uint? op, ConanClass @class)
		{
			if (stat == null)
				return true;

			uint actual;
			switch (stat.Value)
			{
				case ArchetypeStat:
					actual = (uint)ConanArchetypes.ArchetypeOf(@class);
					break;
				case SpecializedClassStat:
					actual = (uint)@class;
					break;
				default:
					return false;
			}

			return (CriteriaOperator?)op switch
			{
				CriteriaOperator.Equal => actual == value,
				CriteriaOperator.Unequal => actual != value,
				_ => false
			};
		}
	}
}
