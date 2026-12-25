using System.Collections.Frozen;
using System.Collections.Generic;

namespace Faolan.Core.Progression
{
	/// <summary>
	///     The quests a player starts by using a world object - a note, a list, a spear - rather than by talking to an
	///     NPC, keyed by the <c>WorldObjects</c> row.
	/// </summary>
	/// <remarks>
	///     Nothing on the object's spawn names the quest, so each pairing is read off a capture: the client's UseDynel on
	///     the object, the ack, then the QuestLogList and a QuestFullUpdate whose trailing byte
	///     (<c>QuestFullUpdateIIR.Announce</c>) is set, 0.6 to 4.1 s after the use. All four captured full updates with
	///     that byte follow such a use, and none of the 744 without it does. A new row needs a capture of its use.
	/// </remarks>
	public static class QuestStartObjectCatalog
	{
		/// <summary>The quest each world object starts.</summary>
		public static readonly FrozenDictionary<uint, uint> Quests = new Dictionary<uint, uint>
		{
			// Bloodied Spear, Conall's Valley (1010): a level 29 barbarian capture frames 69845-69871.
			[1133363430] = 12409,
			// Intriguing Note (3000): a level 33-34 barbarian capture frames 32869-32908.
			[3548101499] = 19439,
			// List of Names (3032): a level 80 herald of xotli capture frames 124450-124458.
			[3986107695] = 13787,
			// Smuggler Note, Tortage (4020): a level 14-19 necromancer capture frames 605338-605350.
			[2154009621] = 14635,
			// Gargoyle Torso (3034): a level 80 bear shaman capture, t122.
			[3913625712] = 13748,
			// Bottle, White Sands Isle (10800): a level 17-19 bear shaman capture, t1264.8.
			[3939114609] = 14888
		}.ToFrozenDictionary();

		/// <summary>The quest using world object <paramref name="worldObjectId" /> starts, or null.</summary>
		public static uint? ForWorldObject(uint worldObjectId) => Quests.TryGetValue(worldObjectId, out var questId) ? questId : null;
	}
}
