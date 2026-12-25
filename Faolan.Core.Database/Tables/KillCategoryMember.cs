using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Core.Database.Tables
{
	/// <summary>
	///     An NPC type that counts for the kill objectives naming a creature category: the Pict Fighter and the Bat Pict
	///     Hunter both belong to 177870 "Picts", which "Kill Picts in the Acheronian Ruins" asks 30 of.
	/// </summary>
	/// <remarks>
	///     A category goal states only the category's id (<see cref="QuestGoalDefinition.TrailingRefId" /> in LDB category
	///     51100, <c>categorytree.description</c>), and neither an NPC's spawn record nor the client's data says which
	///     creatures the category holds. The members are therefore harvested by the importer's quest-kill-categories module
	///     from the captured kills retail sent the goal's tick for (<c>QuestKillCreditExtractor</c>). A shared name or race
	///     is not membership: a Demonic Pict brings no tick for "Picts", nor a Vanir Tamer for "Vanir Guards".
	/// </remarks>
	[PrimaryKey(nameof(CategoryId), nameof(NpcTemplateId))]
	public class KillCategoryMember
	{
		/// <summary>The category, as the goals reference it (<see cref="QuestGoalDefinition.TrailingRefId" />).</summary>
		public uint CategoryId { get; set; }

		/// <summary>The NPC type that counts for it.</summary>
		public uint NpcTemplateId { get; set; }

		[ForeignKey(nameof(NpcTemplateId))]
		public virtual NpcTemplate NpcTemplate { get; set; } = null!;

		/// <summary>The evidence: captured kills of this type that advanced a goal of the category.</summary>
		public uint Kills { get; set; }
	}
}
