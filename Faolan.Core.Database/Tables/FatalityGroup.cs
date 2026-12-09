using System.Collections.Generic;
using System.ComponentModel.DataAnnotations.Schema;
using Faolan.Core.Database.Attributes;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Core.Database.Tables
{
	/// <summary>
	///     One of the client's <c>&lt;fatalitygroup&gt;</c> records (RDB 1010219): the weapons it is for and the
	///     finishers it can play.
	/// </summary>
	/// <remarks>
	///     <para>
	///         Imported by the <c>rdb-fatalities</c> module. A melee fatality's ack names a group by this id and a
	///         finisher by its 1-based <see cref="FatalityFinisher.Position" /> (<c>BehaviorAcks.FatalityMark</c>), so
	///         the id is the client's own and never generated.
	///     </para>
	///     <para>
	///         <see cref="Criteria" /> and <see cref="OffhandCriteria" /> are the weapon-class numbers
	///         <see cref="Combo.Criteria" /> also uses. 2H swords and 2H axes share 28, so both groups match a 2H edge.
	///     </para>
	/// </remarks>
	[PrimaryKey(nameof(Id))]
	public class FatalityGroup
	{
		/// <summary>The record id in RDB 1010219, as the fatal ack's middle word 6 carries it.</summary>
		[DatabaseGenerated(DatabaseGeneratedOption.None)]
		public uint Id { get; set; }

		/// <summary>The record's <c>name</c>, e.g. <c>Fatalitygroup_1H-Sword_and_1H-Blunt</c>.</summary>
		public string Name { get; set; } = "";

		/// <summary>The main-hand weapon class (<c>criteria</c>). Null on the one stealth group that states none.</summary>
		public uint? Criteria { get; set; }

		/// <summary>The off-hand weapon class (<c>offhandcriteria</c>), or null for a main-hand-only group.</summary>
		public uint? OffhandCriteria { get; set; }

		/// <summary>Whether an ordinary melee kill may draw this group; see <see cref="FatalityGroupKind" />.</summary>
		[ConstrainToEnumValues]
		public FatalityGroupKind Kind { get; set; }

		public virtual ICollection<FatalityFinisher> Finishers { get; set; } = [];
	}

	/// <summary>
	///     What a <see cref="FatalityGroup" /> is for. The importer classifies it from the record's name and
	///     criteria. Only <see cref="Generic" /> groups are drawn by the weapon-based choice; the others need
	///     a trigger the server does not model (stealth, a class feat, a scripted encounter, the Khitai expansion's
	///     level-80 variants).
	/// </summary>
	public enum FatalityGroupKind : byte
	{
		/// <summary>The groups the weapon-based choice draws from: <c>Fatalitygroup_1H-Sword</c>, <c>..._2H-Axe</c>, ....</summary>
		Generic = 0,

		/// <summary><c>Fatalitygroup_stealth_*</c>.</summary>
		Stealth = 1,

		/// <summary><c>*-Exclusive*</c>: the Conqueror and Herald of Xotli groups.</summary>
		ClassExclusive = 2,

		/// <summary><c>*_Khitai</c>: one level-80 finisher per weapon pairing.</summary>
		Khitai = 3,

		/// <summary>Criteria 53: the encounter-scripted specials (the Iron Tower executioner, Conan and Thoth-Amon, ...).</summary>
		Scripted = 4
	}

	/// <summary>
	///     One <c>&lt;fatality&gt;</c> entry of a <see cref="FatalityGroup" />: the paired animations it plays, the
	///     level it unlocks at, and how long it holds its victim.
	/// </summary>
	/// <remarks>
	///     <para>
	///         The entries are listed in ascending <see cref="MinLevel" />, so the ones a character qualifies for are a
	///         prefix of the group.
	///     </para>
	///     <para>
	///         <see cref="MaleSeconds" /> and <see cref="FemaleSeconds" /> are the execution's length: the killer's
	///         <see cref="SelfTargetAnimation" /> clip on the killer's skeleton, its <c>duration</c> divided by its
	///         <c>speedscale</c> (RDB 1010511:1). Retail puts that length in the victim's attach task
	///         (<c>MoveTaskNodes.ExecutionAttach</c>): every one of the 65 attach records in the three barbarian
	///         captures carries exactly this value for the female skeleton, 2.109091 (2.32 / 1.1) and 4.166667
	///         (5.0 / 1.2) included.
	///     </para>
	/// </remarks>
	[PrimaryKey(nameof(GroupId), nameof(Position))]
	public class FatalityFinisher
	{
		public uint GroupId { get; set; }

		[ForeignKey(nameof(GroupId))]
		public virtual FatalityGroup Group { get; set; } = null!;

		/// <summary>The entry's 1-based position in its group, as the fatal ack's middle word 7 carries it.</summary>
		public uint Position { get; set; }

		/// <summary>The entry's <c>name</c>, e.g. <c>01_weapon_1he_decap</c>.</summary>
		public string Name { get; set; } = "";

		/// <summary>The lowest character level that can play it (<c>minlevel</c>).</summary>
		public uint MinLevel { get; set; }

		/// <summary>The killer's animation (<c>selftargetanimation</c>).</summary>
		public string SelfTargetAnimation { get; set; } = "";

		/// <summary>The victim's animation (<c>targetanimation</c>).</summary>
		public string TargetAnimation { get; set; } = "";

		/// <summary>
		///     The execution's length for a male killer, in seconds. Null where the male skeleton has no such clip,
		///     which only a non-<see cref="FatalityGroupKind.Generic" /> group may have.
		/// </summary>
		public float? MaleSeconds { get; set; }

		/// <summary>The execution's length for a female killer, in seconds; see <see cref="MaleSeconds" />.</summary>
		public float? FemaleSeconds { get; set; }
	}
}
