using System.Collections.Generic;

namespace Faolan.Core.Progression
{
	/// <summary>
	///     The client script group a playfield runs from the moment a player enters it, which retail starts with a
	///     <c>StartScriptGroupOnClient</c> in the world-entry stream, right after the <c>SyncCanSprint</c> that follows the
	///     CharInPlayIIR echo.
	/// </summary>
	/// <remarks>
	///     A quest scene that the client's own zone script plays needs this group running: Tortage Volcano's group is the
	///     <c>TheVolcanoControllScript</c> that For the King's Play answer hands to (<see cref="QuestCutsceneCatalog" />),
	///     and without it the client asks the question and then plays nothing. Group 222039 starts at both captured
	///     entries into map 4015, a level 1-10 barbarian capture (frame 78117) and a level 20-21 one (frame 90827), and
	///     at no other point of the corpus.
	/// </remarks>
	public static class MapEntryScriptGroups
	{
		private static readonly Dictionary<uint, uint> GroupByMap = new()
		{
			[4015] = 222039 // Tortage Volcano
		};

		/// <summary>The script group map <paramref name="mapId" /> starts on entry, or null.</summary>
		public static uint? ForMap(uint mapId)
		{
			return GroupByMap.TryGetValue(mapId, out var group)
				? group
				: null;
		}
	}
}
