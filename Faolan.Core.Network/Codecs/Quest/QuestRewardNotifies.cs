using System.Collections.Generic;

namespace Faolan.Core.Network.Codecs.Quest
{
	/// <summary>
	///     The four captured forms of <see cref="QuestRewardNotifyIIR" />, which differ only in their lists and their
	///     trailing words (see <see cref="QuestRewardNotifyCodec" /> for what each word reads as).
	/// </summary>
	public static class QuestRewardNotifies
	{
		/// <summary>The trailing words of an offer the bag has room for (t0 is 1 on most captured offers).</summary>
		public static readonly uint[] OfferTrailing = [1, 0, 0, 1, 1];

		/// <summary>The trailing words of an offer made while the bag cannot take the reward.</summary>
		public static readonly uint[] OfferNoRoomTrailing = [1, 0, 0, 3, 1];

		/// <summary>The trailing words of the confirm that granted the reward, whichever option was picked.</summary>
		public static readonly uint[] ConfirmTrailing = [0, 0, 0, 2, 0];

		/// <summary>The trailing words of the confirm that refused a pick because the bag was full, keeping the reward owed.</summary>
		public static readonly uint[] HeldTrailing = [1, 0, 0, 0, 1];

		/// <summary>The reward window: what the quest grants and what the player picks from.</summary>
		public static QuestRewardNotifyIIR Offer(uint clientInstance, uint questId, IReadOnlyList<QuestRewardEntry> granted, IReadOnlyList<QuestRewardEntry> options,
			bool bagHasRoom = true)
		{
			return new QuestRewardNotifyIIR(clientInstance, 0x01, questId, granted, options, bagHasRoom ? OfferTrailing : OfferNoRoomTrailing);
		}

		/// <summary>The confirm that closes the window once the reward is paid, with both lists empty.</summary>
		public static QuestRewardNotifyIIR Confirm(uint clientInstance, uint questId)
		{
			return new QuestRewardNotifyIIR(clientInstance, 0x01, questId, [], [], ConfirmTrailing);
		}

		/// <summary>
		///     The answer to a pick the bag has no room for: nothing is paid, the client warns that the inventory is full
		///     and keeps the window up, and the reward stays owed until it is picked again or, after a cancel, claimed
		///     from the minimap (<c>RequestNextQuestPendingReward</c>).
		/// </summary>
		public static QuestRewardNotifyIIR Held(uint clientInstance, uint questId)
		{
			return new QuestRewardNotifyIIR(clientInstance, 0x01, questId, [], [], HeldTrailing);
		}
	}
}
