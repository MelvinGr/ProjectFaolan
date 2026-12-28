using System.Collections.Generic;
using System.Numerics;

namespace Faolan.Core.Progression
{
	/// <summary>
	///     Quest goals retail solves when the player reaches a spot that no client trigger volume covers, measured from
	///     the captures: the server's own region script, which the client data does not ship. Each spot is a short upright
	///     cylinder (<see cref="SceneTrigger" />), so a goal on a roof does not fire from the street or a ladder below it.
	/// </summary>
	/// <remarks>
	///     The goal's own row does not say how it is solved - these goals are untyped in the catalog - so a spot here is
	///     the whole trigger. A goal with a cutscene carries its spot on the scene instead
	///     (<see cref="QuestCutscene.Trigger" />), because its spot asks Play/Skip rather than solving.
	/// </remarks>
	public static class QuestReachSpots
	{
		private static readonly Dictionary<uint, (uint MapId, SceneTrigger Spot)> Spots = new()
		{
			// The Awakening I (11179) "Climb to the Rooftops", night Tortage. Retail solved it (f72241) 137 ms after the
			// third position the capture's player sent on the roof at the ladder's top, (964.76, 178.10, 636.32); the
			// ladder's own positions below it, the last 2 units under the roof (f72178), were not credited.
			[1766] = (4022, new SceneTrigger(new Vector3(964.76f, 178.10f, 636.32f), 3f, 1f)),
			// Goal 14158 (quest 19431), map 3010: a level 80 assassin capture's last position before the tick (f51705). The
			// extent is not measured; it is the rooftop spot's.
			[14158] = (3010, new SceneTrigger(new Vector3(1013f, 173.9f, 1116f), 3f, 1f)),

			// O' Brother, Where Art Thou? (14160) "Find Menamon", the Pyramid of the Ancients' torture chamber. The goal is
			// typed, but a Cult Bloodletter is posted on its pin (170, 135), which would leave it to that creature's
			// dialogue. Retail solved it (f110570) right after the position (169.91, 9.58, 136.67) (f110569).
			[6697] = (3024, new SceneTrigger(new Vector3(169.91f, 9.58f, 136.67f), 3f, 2f))
		};

		/// <summary>The measured spot for <paramref name="goalId" />, or null when the goal has none.</summary>
		public static (uint MapId, SceneTrigger Spot)? ForGoal(uint goalId)
		{
			return Spots.TryGetValue(goalId, out var spot) ? spot : null;
		}
	}
}
