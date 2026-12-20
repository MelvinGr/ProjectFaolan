using System.Collections.Generic;
using System.Linq;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;

namespace Faolan.GameServer.Quest
{
	/// <summary>
	///     How far above the player a quest giver still offers a quest in dialogue, and which quests that level test judges.
	/// </summary>
	/// <remarks>
	///     Measured over every quest a conversation granted in the shared corpus (<c>--report quest-offer-levels</c>):
	///     the chain-start quests with a captured line, outside a Destiny line, were granted at most
	///     <see cref="AbovePlayer" /> levels above the player (The Architect's Devilish Designs, 15012, level 37, offered
	///     on seven screens and granted at level 29; next furthest Donus's Staying Alive, 10346, level 21, at level 18),
	///     and no offer of one further up was ever shown. The band is the observed edge; the real cutoff lies somewhere
	///     above it. It is wider than the quest marker's (<see cref="QuestMarkerResolver.LitBandBelowPlayer" />), which is a
	///     separate measurement of a separate signal.
	///     <para>
	///         Three kinds of quest are never held back, because retail offers each of them far above the player:
	///     </para>
	///     <list type="bullet">
	///         <item>a chain step, whose offer is the story moving on (<see cref="QuestDefinition.ChainHeadQuestId" />);</item>
	///         <item>
	///             a Destiny quest: Rhiderch's Blood and Sweat (13225, level 30) is granted at level 22. It is the only quest
	///             of its line, so it heads its own chain, and only the line's name says it is part of the Destiny story;
	///         </item>
	///         <item>
	///             a quest whose line was never captured: the Pragmatic Priest of Set's Festival of Set quests (19431,
	///             level 80, and 19435, level 75) are granted at level 25, and nothing else known about them marks them as
	///             event quests.
	///         </item>
	///     </list>
	///     A quest of unknown level (0) is never held back either.
	/// </remarks>
	public static class QuestOfferBand
	{
		/// <summary>The most levels above the player retail was seen offering a quest this band judges.</summary>
		public const int AbovePlayer = 8;

		/// <summary>Whether a quest of <paramref name="questLevel" /> is further above the player than retail offers.</summary>
		public static bool Above(uint playerLevel, uint questLevel)
		{
			return questLevel > 0 && (int)questLevel - (int)playerLevel > AbovePlayer;
		}

		/// <summary>
		///     The level of each quest the band judges: one that starts its own chain and whose line is captured and is not a
		///     Destiny line. A quest left out is never held back.
		/// </summary>
		/// <param name="definitions">The quests to sort.</param>
		/// <param name="lines">Each quest's line membership, from <c>GetQuestLineMembership</c>.</param>
		public static Dictionary<uint, uint> JudgedLevels(IEnumerable<QuestDefinition> definitions, IReadOnlyDictionary<uint, QuestLineMembership?> lines)
		{
			return definitions
				.Where(d => d.ChainHeadQuestId == d.QuestId &&
				            lines.GetValueOrDefault(d.QuestId)?.LineName is { } line &&
				            !QuestMarkerResolver.IsDestinyLine(line))
				.ToDictionary(d => d.QuestId, d => d.Level);
		}
	}
}
