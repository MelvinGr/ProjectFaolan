using System;
using System.Linq;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Quest;
using Xunit;

namespace Faolan.Tests
{
	// The quest reward exchange: the window a completing quest opens, the client's answer, and the confirm.
	//
	// Oracles: xxx_mage-necromancer_login_play3, quest 10928 "The Trainer of Mages" (Destiny 05 Mage), whose three
	// options the maintainer confirmed in-client and whose pick is answered with a DispatchAddItem for the template at
	// that index; and the 1-10 barbarian capture, whose seven offers are what show the grammar carries two lists - the
	// granted items, then the options - because 10928 grants nothing.
	public class QuestRewardCodecTests
	{
		// Frame 2864: the offer, three options.
		private const string CapturedOffer =
			"8bb2799c0000c35001317cf80100002ab0000000000000000300006c0700006c07000000000000000500000000684e0be9beb853fe041347d7660cdf13684e0be9beb853fe041347d7660cdf13b290805c29e627cab290805c29e627ca00000001002ffe77002ffe770000000000000005000000001fb3f7475b6f12973dcb757f7fbc62b51fb3f7475b6f12973dcb757f7fbc62b5b290805c29e627cab290805c29e627ca000000010033cc770033cc770000000000000005000000004735febcdcb11519ded73456fac62d214735febcdcb11519ded73456fac62d21b290805c29e627cab290805c29e627ca000000010000000100000000000000000000000100000001";

		// Frame 2910: the pick. Frame 2911: the confirm, no options.
		private const string CapturedSelection = "80138d7b0000c35001317cf80100002ab000000002";

		private const string CapturedConfirm =
			"8bb2799c0000c35001317cf80100002ab000000000000000000000000000000000000000000000000200000000";

		[Fact]
		public void ParseOffer_ReadsTheThreeOptionsAndRoundTrips()
		{
			var captured = Convert.FromHexString(CapturedOffer);

			var parsed = QuestRewardNotifyCodec.Parse(captured);

			Assert.Equal(10928u, parsed.QuestId);
			Assert.Empty(parsed.Granted);
			Assert.Equal(3, parsed.Options.Count);

			// Acolyte's Dagger / Longsword / Staff - the three the client showed.
			Assert.Equal([27655u, 3145335u, 3394679u], parsed.Options.Select(o => o.ItemTemplateId));

			// The batch guid is one value shared by the whole response, the way a claim list's is.
			Assert.Single(parsed.Options.Select(o => Convert.ToHexStringLower(o.BatchGuid)).Distinct());

			Assert.All(parsed.Options, o => Assert.Equal(5ul, o.Level));
			Assert.Equal(Convert.ToHexStringLower(captured), Convert.ToHexStringLower(QuestRewardNotifyCodec.Build(parsed)));
		}

		// What pins the entry layout is not a plausible-looking alignment but the keys: each option's 16 bytes are the
		// item's real ProtoDecryptionKey, so they must equal the shipped Items rows exactly or the client would render
		// the option as "No name". A layout that were off by a field would not reproduce three of these.
		[Theory]
		[InlineData(0, 27655u, "684e0be9beb853fe041347d7660cdf13")] // Acolyte's Dagger
		[InlineData(1, 3145335u, "1fb3f7475b6f12973dcb757f7fbc62b5")] // Acolyte's Longsword
		[InlineData(2, 3394679u, "4735febcdcb11519ded73456fac62d21")] // Acolyte's Staff
		public void ParseOffer_EachOptionCarriesItsItemsDecryptionKey(int index, uint template, string key)
		{
			var option = QuestRewardNotifyCodec.Parse(Convert.FromHexString(CapturedOffer)).Options[index];

			Assert.Equal(template, option.ItemTemplateId);
			Assert.Equal(key, Convert.ToHexStringLower(option.DecryptionKey));
		}

		[Fact]
		public void ParseSelection_ReadsTheChosenIndexAndRoundTrips()
		{
			var captured = Convert.FromHexString(CapturedSelection);

			var parsed = QuestRewardSelectionCodec.Parse(captured);

			Assert.Equal(10928u, parsed.QuestId);
			Assert.Equal(2u, parsed.Index);
			Assert.Equal(Convert.ToHexStringLower(captured), Convert.ToHexStringLower(QuestRewardSelectionCodec.Build(parsed)));
		}

		// The index is 0-based: the capture's pick of 2 was answered with the third option's template.
		[Fact]
		public void TheSelectedIndexAddressesTheOfferedListZeroBased()
		{
			var offer = QuestRewardNotifyCodec.Parse(Convert.FromHexString(CapturedOffer));
			var pick = QuestRewardSelectionCodec.Parse(Convert.FromHexString(CapturedSelection));

			// 3394679 = "Acolyte's Staff", the template the following DispatchAddItem granted.
			Assert.Equal(3394679u, offer.Options[(int)pick.Index].ItemTemplateId);
		}

		// The confirm is the same grammar with both lists empty - which is what makes one codec correct for both.
		[Fact]
		public void ParseConfirm_IsTheSameGrammarWithNoOptions()
		{
			var captured = Convert.FromHexString(CapturedConfirm);

			var parsed = QuestRewardNotifyCodec.Parse(captured);

			Assert.Equal(10928u, parsed.QuestId);
			Assert.Empty(parsed.Granted);
			Assert.Empty(parsed.Options);
			Assert.Equal(Convert.ToHexStringLower(captured), Convert.ToHexStringLower(QuestRewardNotifyCodec.Build(parsed)));
		}

		// 1-10 barbarian f34225, quest 11317: grants "Basic Arrow Quiver" (137657) and offers three more.
		private const string CapturedGrantAndOffer =
			"8bb2799c0000c3500131b54f0100002c3500000001000219b9000219b900000000000000050000000078f03d7d1c56e90c9c87792a6c0df08678f03d7d1c56e90c9c87792a6c0df086b290805c29e627cab290805c29e627ca0000000100000003000abcce000abcce00000000000000050000000014fd6655aa88ed7452b5df203878ce4214fd6655aa88ed7452b5df203878ce42b290805c29e627cab290805c29e627ca00000001003008cd003008cd00000000000000050000000096d984fbeafb2d95ebe196e4476b89aa96d984fbeafb2d95ebe196e4476b89aab290805c29e627cab290805c29e627ca00000001000abccd000abccd000000000000000500000000df1f48cac87604739bf144822e6d0152df1f48cac87604739bf144822e6d0152b290805c29e627cab290805c29e627ca000000010000000200000000000000000000000100000001";

		// f34266: the pick of index 1. f34268: the confirm, carrying 2 in the word the index would echo.
		private const string CapturedSelectionOfOne = "80138d7b0000c3500131b54f0100002c3500000001";

		private const string CapturedConfirmAfterOne =
			"8bb2799c0000c3500131b54f0100002c3500000000000000000000000000000000000000000000000200000000";

		// f46707, quest 14030: grants five "Rat-in-a-Trap" (163134) and offers nothing to choose.
		private const string CapturedGrantOnly =
			"8bb2799c0000c3500131b54f01000036ce0000000100027d3e00027d3e0000000000000005000000007f11ef18d7f93d2d2f12b420969e2fe67f11ef18d7f93d2d2f12b420969e2fe6b290805c29e627cab290805c29e627ca00000005000000000000000100000000000000000000000100000001";

		// The word after the quest id is the granted list's count, not a constant 0: here it is 1, and one granted
		// element follows before the option count.
		[Fact]
		public void ParseOffer_ReadsTheGrantedListBeforeTheOptions()
		{
			var captured = Convert.FromHexString(CapturedGrantAndOffer);

			var parsed = QuestRewardNotifyCodec.Parse(captured);

			Assert.Equal(11317u, parsed.QuestId);
			Assert.Equal([137657u], parsed.Granted.Select(g => g.ItemTemplateId));
			Assert.Equal([703694u, 3147981u, 703693u], parsed.Options.Select(o => o.ItemTemplateId));
			Assert.Equal(Convert.ToHexStringLower(captured), Convert.ToHexStringLower(QuestRewardNotifyCodec.Build(parsed)));
		}

		// A quest that only grants still opens the window: the option list is empty and the granted one is not. The
		// element's last word is the quantity - the 5 this quest's journal record states for the item.
		[Fact]
		public void ParseOffer_AGrantOnlyOfferCarriesTheQuantity()
		{
			var captured = Convert.FromHexString(CapturedGrantOnly);

			var parsed = QuestRewardNotifyCodec.Parse(captured);

			Assert.Equal(14030u, parsed.QuestId);
			var granted = Assert.Single(parsed.Granted);
			Assert.Equal(163134u, granted.ItemTemplateId);
			Assert.Equal(5u, granted.Quantity);
			Assert.Empty(parsed.Options);
			Assert.Equal(Convert.ToHexStringLower(captured), Convert.ToHexStringLower(QuestRewardNotifyCodec.Build(parsed)));
		}

		// The confirm's fourth trailing word is 2 after a pick of 1 as after a pick of 2, so it is not the index: the
		// confirm the server builds is the captured one whatever was picked.
		[Fact]
		public void TheConfirm_IsTheSameWhateverWasPicked()
		{
			var pick = QuestRewardSelectionCodec.Parse(Convert.FromHexString(CapturedSelectionOfOne));
			Assert.Equal(1u, pick.Index);

			var confirm = Convert.FromHexString(CapturedConfirmAfterOne);
			Assert.Equal(Convert.ToHexStringLower(confirm), Convert.ToHexStringLower(QuestRewardNotifyCodec.Build(QuestRewardNotifies.Confirm(0x0131b54f, 11317))));
			Assert.Equal(QuestRewardNotifies.ConfirmTrailing, QuestRewardNotifyCodec.Parse(Convert.FromHexString(CapturedConfirm)).Trailing);
		}

		// A full backpack, a level 10-13 barbarian capture, quest 12944 ("Report back to Litharia", grants Aged
		// Bloodbelly Ale x3). Frame 64356: the offer made with no room. Frame 64450: the pick refused and the reward held.
		// Frame 64687: the re-offer RequestNextQuestPendingReward drew once a slot was free, identical but for t3.
		private const string CapturedNoRoomOffer =
			"8bb2799c0000c3500131b54f0100003290000000010002c1010002c101000000000000000a000000000335274ace4f8467c36bbf5fec5967ef0335274ace4f8467c36bbf5fec5967efb290805c29e627cab290805c29e627ca00000003000000000000000100000000000000000000000300000001";

		private const string CapturedHeldConfirm = "8bb2799c0000c3500131b54f010000329000000000000000000000000100000000000000000000000000000001";

		private const string CapturedReOffer =
			"8bb2799c0000c3500131b54f0100003290000000010002c1010002c101000000000000000a000000000335274ace4f8467c36bbf5fec5967ef0335274ace4f8467c36bbf5fec5967efb290805c29e627cab290805c29e627ca00000003000000000000000100000000000000000000000100000001";

		[Fact]
		public void AFullBackpack_MarksTheOfferAndHoldsThePick()
		{
			var noRoom = QuestRewardNotifyCodec.Parse(Convert.FromHexString(CapturedNoRoomOffer));
			Assert.Equal(12944u, noRoom.QuestId);
			var ale = Assert.Single(noRoom.Granted);
			Assert.Equal(180481u, ale.ItemTemplateId);
			Assert.Equal(3u, ale.Quantity);
			Assert.Equal(QuestRewardNotifies.OfferNoRoomTrailing, noRoom.Trailing);

			Assert.Equal(CapturedNoRoomOffer,
				Convert.ToHexStringLower(QuestRewardNotifyCodec.Build(QuestRewardNotifies.Offer(0x0131b54f, 12944, noRoom.Granted, noRoom.Options, bagHasRoom: false))));
			Assert.Equal(CapturedReOffer,
				Convert.ToHexStringLower(QuestRewardNotifyCodec.Build(QuestRewardNotifies.Offer(0x0131b54f, 12944, noRoom.Granted, noRoom.Options))));

			var held = QuestRewardNotifyCodec.Parse(Convert.FromHexString(CapturedHeldConfirm));
			Assert.Equal(QuestRewardNotifies.HeldTrailing, held.Trailing);
			Assert.Equal(CapturedHeldConfirm, Convert.ToHexStringLower(QuestRewardNotifyCodec.Build(QuestRewardNotifies.Held(0x0131b54f, 12944))));
		}

		[Fact]
		public void Parse_RejectsATruncatedBody()
		{
			var truncated = Convert.FromHexString(CapturedOffer)[..40];

			Assert.Throws<CodecParseException>(() => QuestRewardNotifyCodec.Parse(truncated));
		}
	}
}
