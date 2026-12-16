using System.Collections.Generic;

namespace Faolan.Core.Network.Server.CsPlayerAgent
{
	/// <summary>
	///     The loot rules in force for a character's group: the team's own, or its raid's when the team is in one.
	/// </summary>
	/// <remarks>
	///     Every bag is split by need-before-greed whatever <paramref name="LootMode" /> says. Every captured
	///     <c>TeamSetLootOption</c> and roster carries mode 0 with need/greed on (29 of 29 requests), and that is the
	///     only flow the corpus shows; the client's other modes (round robin, the master looter) are uncaptured, so
	///     the server does not guess at them. [V0: group loot modes other than 0]
	/// </remarks>
	/// <param name="GroupId">The team (or raid) id; a team's is what a bag's allowed looter names as <c>(0xDEA9, id)</c>.</param>
	/// <param name="Members">Everyone in the group, the character included.</param>
	/// <param name="LootMode">The group's <c>TeamSetLootOption</c> mode, kept for the log; it does not change the split.</param>
	/// <param name="Threshold">The lowest item quality that is rolled; below it an item is anyone's.</param>
	public sealed record GroupLootRules(uint GroupId, IReadOnlyList<uint> Members, uint LootMode, uint Threshold);
}
