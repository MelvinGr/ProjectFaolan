namespace Faolan.Core.Network.Codecs.Combat
{
	/// <summary>The captured forms of <see cref="FeedbackIIR" />, each one client string.</summary>
	public static class Feedbacks
	{
		/// <summary>The LDB category of the client's own message strings.</summary>
		public const uint MessageCategory = 100;

		/// <summary>LDB 100/113319468, "Your inventory is full!".</summary>
		public const uint InventoryFullStringId = 113319468;

		/// <summary>
		///     The answer to a loot take the backpack has no room for: "Your inventory is full!", flag 2. Retail sends
		///     it on every refused Take All, followed by an empty LootRemoveItems and no window close, so the window
		///     stays up and the next click is answered the same way (34 of 34 refusals in the level 18-20 barbarian
		///     capture, the first at frame 100365).
		/// </summary>
		public static FeedbackIIR InventoryFull(uint characterHandle)
		{
			return new FeedbackIIR(characterHandle, 0x01, 0, MessageCategory, InventoryFullStringId, 0x02);
		}
	}
}
