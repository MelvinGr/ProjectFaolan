using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Extensions;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Economy;
using Faolan.Core.Network.Codecs.Quest;
using Faolan.GameServer.Economy;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.Quest
{
	// The quest reward exchange, server side.
	//
	//   completion -> QuestRewardNotifyIIR (the offer: the granted items, then the options)
	//   c2s        -> QuestRewardSelectionIIR (the index; 0 when there is nothing to choose)
	//   grant      -> the granted items, the chosen option, then QuestRewardNotifyIIR with both lists empty (the confirm)
	//
	// Retail runs this for every quest that rewards an item, not only for a choice: in the 1-10 barbarian capture
	// quests 14030, 14023 and 10360 offer granted items and nothing to pick, the client answers each with index 0, and
	// the items arrive only then, in the same burst as the confirm. Decoded first from xxx_mage-necromancer_login_play3
	// on quest 10928, where the pick was answered with a DispatchAddItem for the template at that index.
	//
	// The offer is sent for the quest that just completed. A player who ignores the window keeps a claimable reward:
	// `TryGrant` only requires the quest to be completed and unrewarded, exactly as the wire allows, because nothing
	// binds the client's answer to the moment of the offer.
	//
	// A full backpack holds the reward rather than losing it (a level 10-13 barbarian capture, quests 13012 and 12944):
	//
	//   completion -> the offer, marked "no room" (QuestRewardNotifies.OfferNoRoomTrailing)
	//   c2s        -> QuestRewardSelectionIIR, as often as the player retries
	//   refusal    -> the held confirm (QuestRewardNotifies.HeldTrailing): nothing paid; the client warns that the
	//                 inventory is full and keeps the window up for another pick
	//   (cancel)   -> nothing on the wire: cancelling the window, logging out or disconnecting leaves the reward owed,
	//                 and the client parks the claim on its minimap
	//   c2s        -> RequestNextQuestPendingReward, once the player has made room and clicks it
	//   re-offer   -> the same offer, now with room, and the exchange runs as above
	//
	// A quest with a reward window pays its experience and money with the answer, not at completion: quest 12875's +140
	// and 12261's +52 arrive with their picks, and 13012's +132 and its level-up only with the claim that finally took
	// its reward (frames 36774, 98739, 38464-38466).
	public sealed class QuestRewardService
	{
		private readonly IDatabaseRepository _database;
		private readonly IEconomyOutbound _economy;
		private readonly ILogger _logger;
		private readonly IQuestOutbound _outbound;

		// The XP side of a completion reward. `LevelUpService.ApplyXp` is the one owner of "experience in, levels out";
		// a quest award is a source of experience, not a second copy of the ding burst.
		//
		// A delegate seam rather than the service itself, because this is a single shared op - an interface earns its
		// keep once several ops travel together. Taking the class would also drag a whole WorldSimulation into every
		// test of the item reward.
		private readonly Func<INetworkClient, uint, Task> _applyXp;

		public QuestRewardService(IDatabaseRepository database, IQuestOutbound outbound, IEconomyOutbound economy, Func<INetworkClient, uint, Task> applyXp, ILogger logger)
		{
			_database = database;
			_outbound = outbound;
			_economy = economy;
			_applyXp = applyXp;
			_logger = logger;
		}

		/// <summary>
		///     A quest just reached Completed: pay the experience and money its own record states. No-op for the quest
		///     that states neither, which is almost all of them. Its items go through the reward window instead
		///     (<see cref="OfferOnCompletion" />).
		/// </summary>
		/// <remarks>
		///     What is paid is exactly what the client's own journal advertised. `XpReward` (Quest_c @+0x28) and
		///     `MoneyReward` (@+0x20) are the `XP:` and `Money:` lines of the quest's detail pane, established
		///     in-client by driving quest 13227's column to 5553, 0 and 7777 and reading the panel back. So this is not
		///     a modelled payout: it is the number the client showed the player when they took the quest, and paying
		///     anything else would be a divergence the player can see.
		///     <para />
		///     Nothing is invented where the record is silent. 21 of 5049 quests carry a money reward and a comparable
		///     few an XP one; the rest pay zero. That is knowingly short of retail - the captured Tortage chain carries
		///     0 in every reward slot and retail still paid experience - but the magnitude is unmeasurable from the
		///     corpus, and the reason is the wire rather than the sample: `CharacterStatId.Exp` appears in none of the
		///     20,213 stat records across 134 captures, so no observation isolates a quest's award
		///     (<c>--report quest-xp</c>). The two lower bounds the corpus can state are quest 10830 &gt;= 532 and
		///     10915 &gt;= 13. A formula fitted to that would be a guess shipped into 5,000 quests, so the silent
		///     quests stay silent until a capture or an in-client reading says otherwise. Open work tracked in
		///     Gitea #820.
		///     <para />
		///     The second decoded reward pair (`FieldF0`/`FieldF8`) is deliberately not paid. It is a money and xp pair
		///     of the same kind generated by the same formula, but the client never reads it - three functions touch
		///     those offsets: the constructor, the stream reader and the stream writer - so it advertises nothing to
		///     the player.
		/// </remarks>
		public async Task GrantCompletionRewards(INetworkClient client, uint questId)
		{
			var character = client.Session.Character;
			if (character == null)
				return;

			var def = await _database.GetQuestDefinition(questId);
			if (def == null)
				return;

			// A quest with a reward window is paid with the answer to it, items, experience and money together
			// (TryGrant), so a full bag holds all of it.
			if (!(await ResolveOffer(questId)).IsEmpty)
				return;

			await PayStatedRewards(client, character, def);
		}

		// The experience and money the quest's own record states. No-op for the quest that states neither.
		private async Task PayStatedRewards(INetworkClient client, Character character, QuestDefinition def)
		{
			if (def.XpReward == 0 && def.MoneyReward == 0)
				return;

			if (def.MoneyReward > 0)
			{
				// Stored raw as the wire carries it, which is already tin - the same unit the wallet column and
				// `SendUpdateCash` use - so there is no conversion here and there must not be one.
				character.Money += def.MoneyReward;
				await _database.SetCharacterMoney(character.Id, character.Money);
				await _economy.SendUpdateCash(client, character.Money, UpdateCashReason.Gain);
			}

			if (def.XpReward > 0)
				await _applyXp(client, def.XpReward);

			_logger.LogInformation("Quest {Quest} paid {Char}: {Xp} XP, {Money} tin.", def.QuestId, character.Name, def.XpReward, def.MoneyReward);
		}

		/// <summary>
		///     A quest just completed: if it rewards any item, open the reward window listing what it grants and what the
		///     player picks from. No-op for the quest that rewards no item, which is almost all of them.
		/// </summary>
		public async Task OfferOnCompletion(INetworkClient client, uint questId)
		{
			var character = client.Session.Character;
			if (character == null)
				return;

			var offer = await ResolveOffer(questId);
			if (offer.IsEmpty)
				return;

			await SendOffer(client, character, questId, offer);
		}

		/// <summary>
		///     The client asked for the next reward its player is still owed (<c>RequestNextQuestPendingReward</c>, the
		///     minimap claim): re-offers the earliest completed quest whose reward window was never answered.
		/// </summary>
		/// <returns>The quest re-offered, or null when nothing is owed.</returns>
		public async Task<uint?> OfferNextPending(INetworkClient client)
		{
			var character = client.Session.Character;
			if (character == null)
				return null;

			foreach (var quest in (await _database.GetCharacterQuests(character.Id, QuestState.Completed)).Where(q => q.RewardChosenPos == null).OrderBy(q => q.Id))
			{
				var offer = await ResolveOffer(quest.QuestId);
				if (offer.IsEmpty)
					continue;

				await SendOffer(client, character, quest.QuestId, offer);
				return quest.QuestId;
			}

			_logger.LogInformation("{Char} asked for a pending quest reward and is owed none.", character.Name);
			return null;
		}

		// The offer is marked "no room" when the backpack cannot take what it grants plus one option - which option is
		// the player's to pick, so any of them must fit.
		private async Task SendOffer(INetworkClient client, Character character, uint questId, RewardOffer offer)
		{
			var needed = offer.Granted.Select(g => g.Row).ToList();
			if (offer.Options.Count > 0)
				needed.Add(offer.Options.MaxBy(o => Math.Max(1u, o.Row.Quantity)).Row);
			var hasRoom = await _economy.HasRoomFor(client, needed.Select(r => (r.ItemTemplateId, Math.Max(1u, r.Quantity))).ToList());

			await _outbound.SendQuestRewardOffer(client, questId, offer.Granted.Select(g => g.Entry).ToList(), offer.Options.Select(o => o.Entry).ToList(), hasRoom);
			_logger.LogInformation("Quest {Quest} rewards {Char}: grants [{Granted}], offers [{Options}]{Room}.", questId, character.Name,
				string.Join(", ", offer.Granted.Select(g => g.Entry.ItemTemplateId)), string.Join(", ", offer.Options.Select(o => o.Entry.ItemTemplateId)),
				hasRoom ? "" : " - no room in the backpack");
		}

		/// <summary>
		///     The player answered the reward window for <paramref name="questId" /> with <paramref name="index" />. Grants
		///     the quest's granted items and the chosen option, pays the experience and money the quest states, then
		///     confirms. Returns false when the answer is refused - an unknown quest, one the character has not completed,
		///     one whose reward is already spent, an index outside the offer (0 is the only answer to a window with
		///     nothing to choose), or a backpack with no room for it, which holds the reward for a later claim.
		/// </summary>
		public async Task<bool> TryGrant(INetworkClient client, uint questId, uint index)
		{
			var character = client.Session.Character;
			if (character == null)
				return false;

			// The quest must be one this character actually completed. Without this any client could name any quest id.
			var quest = (await _database.GetCharacterQuests(character.Id)).FirstOrDefault(q => q.QuestId == questId);
			if (quest is not { State: QuestState.Completed })
			{
				_logger.LogInformation("Quest reward refused for {Char}: quest {Quest} is {State}.", character.Name, questId, quest?.State.ToString() ?? "not held");
				return false;
			}

			// Idempotence, not paranoia: the selection is an ordinary c2s packet and arrives whenever the client sends
			// it, so the answer is what closes the reward, not the completion.
			if (quest.RewardChosenPos != null)
			{
				_logger.LogInformation("Quest reward refused for {Char}: quest {Quest} was already rewarded (option {Pos}).", character.Name, questId, quest.RewardChosenPos);
				return false;
			}

			// The index addresses the list that was sent, so it is resolved exactly as the offer was: an option dropped
			// from the offer is dropped here too, and no later pick shifts onto the wrong item.
			var offer = await ResolveOffer(questId);
			var optionCount = offer.Options.Count;
			if (offer.IsEmpty || (optionCount == 0 ? index != 0 : index >= optionCount))
			{
				_logger.LogWarning("Quest reward refused for {Char}: index {Index} does not answer quest {Quest}'s window ({Granted} granted, {Options} option(s)).",
					character.Name, index, questId, offer.Granted.Count, optionCount);
				return false;
			}

			// Granted first, then the pick - the order retail's DispatchAddItems arrive in.
			var grants = offer.Granted.Select(g => g.Row).ToList();
			if (optionCount > 0)
				grants.Add(offer.Options[(int)index].Row);

			// All of it or none of it: a reward the backpack cannot take whole is held, unrecorded, and claimed later.
			if (!await _economy.HasRoomFor(client, grants.Select(r => (r.ItemTemplateId, Math.Max(1u, r.Quantity))).ToList()))
			{
				await _outbound.SendQuestRewardHeld(client, questId);
				_logger.LogInformation("Quest {Quest}: {Char}'s backpack has no room for the reward - held for a later claim.", questId, character.Name);
				return false;
			}

			// Recorded before the grant: if the item hand-off throws, the reward stays spent rather than becoming
			// re-claimable, which is the safe direction for a duplicate.
			await _database.SetCharacterQuestReward(character.Id, questId, index);
			_outbound.ForgetQuestMarkers(character.Id);

			var allGranted = true;
			foreach (var row in grants)
			{
				if (await _economy.GrantItemToBackpack(client, row.ItemTemplateId, Math.Max(1u, row.Quantity)) != null)
					continue;

				allGranted = false;
				_logger.LogWarning("Quest {Quest}: reward item {Item} x{Count} could not be granted to {Char} (no free slot?).", questId, row.ItemTemplateId, row.Quantity, character.Name);
			}

			// Then the wallet and the experience, in that order - retail's claim of 13012 sends its DispatchUpdateCash and
			// then its NewLevelIIR, both after the item and before the confirm.
			if (await _database.GetQuestDefinition(questId) is { } def)
				await PayStatedRewards(client, character, def);

			await _outbound.SendQuestRewardConfirm(client, questId);
			_logger.LogInformation("Quest {Quest}: {Char} answered the reward window with {Index} (items {Items}).", questId, character.Name, index,
				string.Join(", ", grants.Select(g => g.ItemTemplateId)));
			return allGranted;
		}

		// The reward window as it is sent: each reward row beside its wire entry, in list order, with the rows that cannot
		// be rendered left out. OfferOnCompletion and TryGrant both read it, so the index the client answers with means
		// the same thing to both.
		private async Task<RewardOffer> ResolveOffer(uint questId)
		{
			var granted = await Resolve(await _database.GetQuestGuaranteedRewards(questId));
			var options = await Resolve(await _database.GetQuestRewardOptions(questId));
			return new RewardOffer(granted, options);
		}

		// The client decrypts each item's template from its own RDB using the key this sends, so the key must be the
		// item's real ProtoDecryptionKey or the row renders as "No name" - the same rule the claim list documents. An
		// item with no key is dropped rather than sent nameless.
		private async Task<List<(QuestRewardOption Row, QuestRewardEntry Entry)>> Resolve(IReadOnlyList<QuestRewardOption> rows)
		{
			var resolved = new List<(QuestRewardOption, QuestRewardEntry)>(rows.Count);
			foreach (var row in rows)
			{
				var item = await _database.GetItem(row.ItemTemplateId);
				if (item == null)
				{
					_logger.LogWarning("Quest reward {Item} is not in Items - left out of the reward window.", row.ItemTemplateId);
					continue;
				}

				var key = ItemKeyBytes(item);
				if (key == null)
				{
					_logger.LogWarning("Quest reward {Item} has no ProtoDecryptionKey - left out rather than shown as \"No name\".", row.ItemTemplateId);
					continue;
				}

				resolved.Add((row, new QuestRewardEntry(item.Id, row.Level == 0 ? item.Level : row.Level, new byte[QuestRewardEntry.CodeLength], key,
					new byte[QuestRewardEntry.BatchGuidLength], Math.Max(1u, row.Quantity))));
			}

			return resolved;
		}

		// The item's ProtoDecryptionKey as the on-wire 16-byte token: Key1..4 big-endian, the same layout the claim
		// list ships. Null when the item carries no key: unlike a claim row, which stays valid and merely lists as
		// "No name", a reward the player cannot read is not worth offering, so the caller drops it instead.
		private static byte[]? ItemKeyBytes(Item item)
		{
			if (item.Key is not { } k || k.IsEmpty)
				return null;

			var key = new byte[QuestRewardEntry.KeyLength];
			key.WriteU32Be(0, k.Key1);
			key.WriteU32Be(4, k.Key2);
			key.WriteU32Be(8, k.Key3);
			key.WriteU32Be(12, k.Key4);
			return key;
		}

		private sealed record RewardOffer(
			IReadOnlyList<(QuestRewardOption Row, QuestRewardEntry Entry)> Granted,
			IReadOnlyList<(QuestRewardOption Row, QuestRewardEntry Entry)> Options)
		{
			public bool IsEmpty => Granted.Count == 0 && Options.Count == 0;
		}
	}
}
