using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Economy;
using Faolan.Core.Network.Codecs.Quest;
using Faolan.GameServer.Quest;
using Faolan.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	// The quest reward exchange, server side. The codec is gated byte-exact against the capture in
	// QuestRewardCodecTests; what this gates is the policy around it - who may claim, how often, and what the offer is
	// built from.
	//
	// The idempotence case is the point. The quest completes exactly once, but the grant is driven by
	// QuestRewardSelectionIIR - an ordinary c2s packet naming its own quest id - so nothing stops a client sending it
	// twice or naming a quest it finished long ago. The reward is closed by the recorded answer, not by the completion.
	public class QuestRewardServiceTests : IDisposable
	{
		private const uint CharacterId = 4242;
		private const uint QuestId = 10928; // "The Trainer of Mages" - the captured offer
		private const uint Dagger = 27655;
		private const uint Longsword = 3145335;
		private const uint Staff = 3394679;
		private const uint RatTrap = 163134; // granted x5 by quest 14030 in the 1-10 barbarian capture

		private readonly List<string> _databases = [];

		public void Dispose()
		{
			foreach (var path in _databases)
				TestDb.Delete(path);

			GC.SuppressFinalize(this);
		}

		[Fact]
		public async Task ACompletedQuestWithOptions_OffersThemInOrder()
		{
			var (service, client, outbound, _) = await Harness();

			await service.OfferOnCompletion(client, QuestId);

			var offer = Assert.Single(outbound.Offers);
			Assert.Equal(QuestId, offer.QuestId);
			Assert.Equal([Dagger, Longsword, Staff], offer.Options.ConvertAll(o => o.ItemTemplateId));

			// Each option must carry the item's real ProtoDecryptionKey - the client decrypts the template from its own
			// RDB with it, and a zero key renders the row as "No name".
			Assert.All(offer.Options, o => Assert.NotEqual(new byte[QuestRewardEntry.KeyLength], o.DecryptionKey));
		}

		[Fact]
		public async Task PickingAnOption_GrantsThatItemAndConfirms()
		{
			var (service, client, outbound, economy) = await Harness();

			Assert.True(await service.TryGrant(client, QuestId, 2));

			Assert.Equal([Staff], economy.Granted); // index 2 = the third option
			Assert.Equal([QuestId], outbound.Confirms);
		}

		// The window lists what the quest grants apart from what the player picks from, and a granted row is never
		// offered as a choice - the harvested set holds both kinds under one quest.
		[Fact]
		public async Task AQuestThatGrantsAndOffers_ListsTheGrantedItemsApart()
		{
			var (service, client, outbound, _) = await Harness(granted: true);

			await service.OfferOnCompletion(client, QuestId);

			var offer = Assert.Single(outbound.Offers);
			var granted = Assert.Single(offer.Granted);
			Assert.Equal(RatTrap, granted.ItemTemplateId);
			Assert.Equal(5u, granted.Quantity);
			Assert.Equal([Dagger, Longsword, Staff], offer.Options.ConvertAll(o => o.ItemTemplateId));
		}

		// Retail hands the granted items over with the answer, before the pick and in the same burst as the confirm.
		[Fact]
		public async Task Answering_GrantsTheGrantedItemsThenThePick()
		{
			var (service, client, outbound, economy) = await Harness(granted: true);

			Assert.True(await service.TryGrant(client, QuestId, 1));

			Assert.Equal([RatTrap, Longsword], economy.Granted);
			Assert.Equal([5u, 1u], economy.Counts);
			Assert.Equal([QuestId], outbound.Confirms);
		}

		// A quest that grants and offers nothing to choose still opens the window, and the client answers it with 0
		// (quests 14030, 14023 and 10360 in the 1-10 barbarian capture).
		[Fact]
		public async Task AGrantedOnlyQuest_OpensTheWindowAndTakesIndexZero()
		{
			var (service, client, outbound, economy) = await Harness(granted: true, withOptions: false);

			await service.OfferOnCompletion(client, QuestId);
			var offer = Assert.Single(outbound.Offers);
			Assert.Equal([RatTrap], offer.Granted.ConvertAll(g => g.ItemTemplateId));
			Assert.Empty(offer.Options);

			Assert.False(await service.TryGrant(client, QuestId, 1));
			Assert.True(await service.TryGrant(client, QuestId, 0));
			Assert.Equal([RatTrap], economy.Granted);
		}

		// The items wait for the window: completion pays only what the quest record states in experience and money.
		[Fact]
		public async Task Completing_GrantsNoItemBeforeTheWindowIsAnswered()
		{
			var (service, client, _, economy) = await Harness(granted: true);

			await service.GrantCompletionRewards(client, QuestId);

			Assert.Empty(economy.Granted);
		}

		// The guard the whole design turns on: the selection is replayable, so a second one must grant nothing.
		[Fact]
		public async Task ASecondSelection_GrantsNothingMore()
		{
			var (service, client, outbound, economy) = await Harness();

			Assert.True(await service.TryGrant(client, QuestId, 0));
			Assert.False(await service.TryGrant(client, QuestId, 1)); // replayed, and for a different option
			Assert.False(await service.TryGrant(client, QuestId, 0)); // replayed verbatim

			Assert.Equal([Dagger], economy.Granted);
			Assert.Single(outbound.Confirms);
		}

		// A client may name any quest id; only one it actually completed may be claimed.
		[Fact]
		public async Task AQuestTheCharacterHasNotCompleted_IsRefused()
		{
			var (service, client, _, economy) = await Harness(completed: false);

			Assert.False(await service.TryGrant(client, QuestId, 0));

			Assert.Empty(economy.Granted);
		}

		[Fact]
		public async Task AnIndexOutsideTheOffer_IsRefused()
		{
			var (service, client, _, economy) = await Harness();

			Assert.False(await service.TryGrant(client, QuestId, 7));

			Assert.Empty(economy.Granted);
		}

		// A quest with no options offers nothing - the ordinary case for almost every quest in the game.
		[Fact]
		public async Task AQuestWithNoOptions_OffersNothing()
		{
			var (service, client, outbound, _) = await Harness();

			await service.OfferOnCompletion(client, 12371);

			Assert.Empty(outbound.Offers);
		}

		// The XP the completion paid, recorded through the delegate seam - the whole reason that seam is a Func and
		// not a LevelUpService, which would need a WorldSimulation behind it to say the same thing.
		private readonly List<uint> _xpAwards = [];

		// A quest pays the experience and money its own record states - which are the numbers the client's
		// journal advertised on its `XP:` and `Money:` lines, established in-client. Anything else would
		// be a divergence the player can see on the panel they took the quest from.
		[Fact]
		public async Task CompletingAQuestThatStatesRewards_PaysBoth()
		{
			var (service, client, _, economy) = await Harness(xpReward: 5553, moneyReward: 111200, withOptions: false);
			client.Session.Character.Money = 400;

			await service.GrantCompletionRewards(client, QuestId);

			Assert.Equal([5553u], _xpAwards);

			// Tin in the column, tin on the wire, and an absolute balance rather than a delta - so 400 + 111200.
			var cash = Assert.Single(economy.CashUpdates);
			Assert.Equal((111600ul, UpdateCashReason.Gain), cash);
			Assert.Equal(111600ul, client.Session.Character.Money);
		}

		// And nothing is invented where the record is silent, which is almost every quest: 21 of 5049 carry a money
		// reward. Retail pays experience on quests whose every reward slot is zero, but the magnitude is unmeasurable
		// from what we hold (`CharacterStatId.Exp` is on no stat record in the whole corpus), so a formula
		// here would be a guess shipped into five thousand quests. Paying nothing is the honest answer until a
		// capture says otherwise, and this is what holds that line.
		[Fact]
		public async Task CompletingAQuestThatStatesNoReward_PaysNothing()
		{
			var (service, client, _, economy) = await Harness();
			client.Session.Character.Money = 400;

			await service.GrantCompletionRewards(client, QuestId);

			Assert.Empty(_xpAwards);
			Assert.Empty(economy.CashUpdates);
			Assert.Equal(400ul, client.Session.Character.Money);
		}

		// The two halves are independent - a quest may pay experience only, which is the commoner shape of the pair
		// (the money carriers are a subset of the xp carriers).
		[Fact]
		public async Task AQuestThatPaysExperienceOnly_SendsNoWalletUpdate()
		{
			var (service, client, _, economy) = await Harness(xpReward: 715, withOptions: false);

			await service.GrantCompletionRewards(client, QuestId);

			Assert.Equal([715u], _xpAwards);
			Assert.Empty(economy.CashUpdates);
		}

		// A quest with a reward window pays its experience and money with the answer rather than at completion: retail's
		// wallet moves with the pick (quest 12875 +140, 12261 +52) and a held reward's with its claim (13012 +132, with
		// its level-up), a level 10-13 barbarian capture.
		[Fact]
		public async Task AQuestWithARewardWindow_PaysItsExperienceAndMoneyWithThePick()
		{
			var (service, client, _, economy) = await Harness(xpReward: 900, moneyReward: 132);
			client.Session.Character.Money = 400;

			await service.GrantCompletionRewards(client, QuestId);
			Assert.Empty(_xpAwards);
			Assert.Empty(economy.CashUpdates);

			Assert.True(await service.TryGrant(client, QuestId, 0));
			Assert.Equal([900u], _xpAwards);
			Assert.Equal((532ul, UpdateCashReason.Gain), Assert.Single(economy.CashUpdates));
		}

		// A full backpack holds the whole reward - items, experience and money - and the minimap claim
		// (RequestNextQuestPendingReward) re-offers it once there is room. A level 10-13 barbarian capture, quests 13012
		// and 12944.
		[Fact]
		public async Task AFullBackpack_HoldsTheRewardUntilItIsClaimed()
		{
			var (service, client, outbound, economy) = await Harness(xpReward: 900, moneyReward: 132);
			economy.HasRoom = false;

			await service.OfferOnCompletion(client, QuestId);
			Assert.False(Assert.Single(outbound.Offers).BagHasRoom);

			// Every pick while the bag is full is held, as often as the player retries.
			Assert.False(await service.TryGrant(client, QuestId, 0));
			Assert.False(await service.TryGrant(client, QuestId, 1));
			Assert.Equal([QuestId, QuestId], outbound.Helds);
			Assert.Empty(outbound.Confirms);
			Assert.Empty(economy.Granted);
			Assert.Empty(_xpAwards);
			Assert.Empty(economy.CashUpdates);

			economy.HasRoom = true;
			Assert.Equal(QuestId, await service.OfferNextPending(client));
			Assert.True(outbound.Offers[^1].BagHasRoom);

			Assert.True(await service.TryGrant(client, QuestId, 2));
			Assert.Equal([Staff], economy.Granted);
			Assert.Equal([900u], _xpAwards);
			Assert.Equal([QuestId], outbound.Confirms);

			// Nothing is owed once it is paid.
			Assert.Null(await service.OfferNextPending(client));
		}

		private async Task<(QuestRewardService Service, INetworkClient Client, RecordingRewardOutbound Outbound, RecordingEconomy Economy)> Harness(bool completed = true,
			uint xpReward = 0, ulong moneyReward = 0, bool granted = false, bool withOptions = true)
		{
			var (options, path) = TestDb.NewSeededDatabase(CharacterId);
			_databases.Add(path);

			await using (var ctx = new DatabaseContext(options))
			{
				ctx.QuestLines.Add(new QuestLine { QuestLineId = 386 });
				ctx.QuestDefinitions.Add(new QuestDefinition
				{
					QuestId = QuestId, QuestLineId = 386, Name = "The Trainer of Mages",
					XpReward = xpReward, MoneyReward = moneyReward
				});
				ctx.QuestDefinitions.Add(new QuestDefinition { QuestId = 12371, QuestLineId = 386, Name = "The Quarry" });

				// The three captured options, with the real keys the shipped Items rows carry.
				AddItem(ctx, Dagger, "Acolyte's Dagger", 0x684E0BE9, 0xBEB853FE, 0x041347D7, 0x660CDF13);
				AddItem(ctx, Longsword, "Acolyte's Longsword", 0x1FB3F747, 0x5B6F1297, 0x3DCB757F, 0x7FBC62B5);
				AddItem(ctx, Staff, "Acolyte's Staff", 0x4735FEBC, 0xDCB11519, 0xDED73456, 0xFAC62D21);

				for (var pos = 0u; withOptions && pos < 3; pos++)
				{
					ctx.QuestRewardOptions.Add(new QuestRewardOption
					{
						QuestId = QuestId, Pos = pos, Level = 5,
						ItemTemplateId = pos switch { 0 => Dagger, 1 => Longsword, _ => Staff }
					});
				}

				// A granted row numbered after the options, the way the harvest stores it.
				if (granted)
				{
					AddItem(ctx, RatTrap, "Rat-in-a-Trap", 0x7F11EF18, 0xD7F93D2D, 0x2F12B420, 0x969E2FE6);
					ctx.QuestRewardOptions.Add(new QuestRewardOption
					{
						QuestId = QuestId, Pos = withOptions ? 3u : 0u, Level = 5, ItemTemplateId = RatTrap, Optional = false, Quantity = 5
					});
				}

				ctx.CharacterQuests.Add(new CharacterQuest
				{
					CharacterId = CharacterId, QuestId = QuestId,
					State = completed ? QuestState.Completed : QuestState.Active
				});
				await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
			}

			var database = new DatabaseRepository(new Factory(options));
			var outbound = new RecordingRewardOutbound();
			var economy = new RecordingEconomy();
			return (new QuestRewardService(database, outbound, economy, (_, xp) =>
			{
				_xpAwards.Add(xp);
				return Task.CompletedTask;
			}, NullLogger.Instance), new RecordingNetworkClient(CharacterId), outbound, economy);
		}

		private static void AddItem(DatabaseContext ctx, uint id, string name, uint k1, uint k2, uint k3, uint k4)
		{
			ctx.Items.Add(new Item
			{
				Id = id, Name = name, Level = 5,
				Key = new Faolan.Core.Protobuf.ProtoDecryptionKey { Key1 = k1, Key2 = k2, Key3 = k3, Key4 = k4 }
			});
		}

		// Records only what these gates read: the offers and confirms that went out.
		private sealed class RecordingRewardOutbound : NoOpQuestOutbound
		{
			public List<(uint QuestId, List<QuestRewardEntry> Granted, List<QuestRewardEntry> Options, bool BagHasRoom)> Offers { get; } = [];
			public List<uint> Confirms { get; } = [];
			public List<uint> Helds { get; } = [];

			public override Task SendQuestRewardOffer(INetworkClient client, uint questId, IReadOnlyList<QuestRewardEntry> granted, IReadOnlyList<QuestRewardEntry> options,
				bool bagHasRoom)
			{
				Offers.Add((questId, [.. granted], [.. options], bagHasRoom));
				return Task.CompletedTask;
			}

			public override Task SendQuestRewardHeld(INetworkClient client, uint questId)
			{
				Helds.Add(questId);
				return Task.CompletedTask;
			}

			public override Task SendQuestRewardConfirm(INetworkClient client, uint questId)
			{
				Confirms.Add(questId);
				return Task.CompletedTask;
			}
		}

		// Records which templates actually reached the backpack - the difference between "confirmed" and "granted" -
		// and the wallet pushes, which is how the money award is observed.
		private sealed class RecordingEconomy : NoOpEconomyOutbound
		{
			public List<uint> Granted { get; } = [];
			public List<uint> Counts { get; } = [];
			public List<(ulong BalanceTin, UpdateCashReason Reason)> CashUpdates { get; } = [];

			// Whether the backpack takes the reward; a test flips it to play out a full bag.
			public bool HasRoom { get; set; } = true;

			public override Task<bool> HasRoomFor(INetworkClient client, IReadOnlyList<(uint TemplateId, uint Count)> items)
			{
				return Task.FromResult(HasRoom);
			}

			public override Task<int?> GrantItemToBackpack(INetworkClient client, uint itemTemplateId, uint count = 1, int? preferredSlot = null, string? creatorName = null)
			{
				Granted.Add(itemTemplateId);
				Counts.Add(count);
				return Task.FromResult<int?>(Granted.Count);
			}

			public override Task SendUpdateCash(INetworkClient client, ulong balanceTin, UpdateCashReason reason)
			{
				CashUpdates.Add((balanceTin, reason));
				return Task.CompletedTask;
			}
		}

		private sealed class Factory(DbContextOptions<DatabaseContext> options) : IDbContextFactory<DatabaseContext>
		{
			public DatabaseContext CreateDbContext()
			{
				return new DatabaseContext(options);
			}
		}
	}
}
