using System;
using Faolan.Core.Network.Codecs.Team;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Network.Constants;
using Faolan.Core.Protobuf;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     Byte-exact gates for the group-loot need/greed messages, pinned to retail bodies: bag 0x0798 from
	///     Bshamcap_priest-bearshaman_login_level5-10_a (fr52066), bag 0x12dd/0x12df from its _b half (fr152957-154276,
	///     a two-member group), and bag 0x1112 from xxx_rogue-assassin_login_level80_20260808-1612_a (fr39101-48559, a
	///     six-member group).
	/// </summary>
	public class GroupLootCodecTests
	{
		private const string PopupOneSlot =
			"0000c87a00000798000007e200000000000000820a05087310980f100a18002275080012710898fdc989b7ec8aec201204080010011204081a10011204082e10021a530a140dcc342223153e3113571d65f8648625f00f69cf12140dcc342223153e3113571d65f8648625f00f69cf1a140dcc342223153e3113571d65f8648625f00f69cf25697f38002d697f38003805455330444a";

		private const string PopupTwoOfThree =
			"0000c87a000012df00000bd30000000100000002000001700a05087310df25100a180022750800127108babed789b7ec8aec201204080010011204081a10011204082e10031a530a140d29900b46159825cb3a1d03c55c7225c92403c912140d29900b46159825cb3a1d03c55c7225c92403c91a140d29900b46159825cb3a1d03c55c7225c92403c925a4c53b002da4c53b00380a454830314f22750801127108bbbed789b7ec8aec201204080010011204081a10011204082e10031a530a140d0eff7b851576e861d91d0853e348254807bdf612140d0eff7b851576e861d91d0853e348254807bdf61a140d0eff7b851576e861d91d0853e348254807bdf6252bcb38002d2bcb3800380c45305a4b4722750802127108bcbed789b7ec8aec201204080010011204081a10011204082e10031a530a140df34a5c7a152d9c4a8e1d038d3a732518ffb33012140df34a5c7a152d9c4a8e1d038d3a732518ffb3301a140df34a5c7a152d9c4a8e1d038d3a732518ffb3302531ae2f002d31ae2f00380a454f4d3337";

		[Theory, InlineData(PopupOneSlot, 0x0798u, new uint[] { 0 }, 1), InlineData(PopupTwoOfThree, 0x12dfu, new uint[] { 1, 2 }, 3)]
		public void NeedGreedPopup_MatchesCapture(string hex, uint bag, uint[] rolled, int bagItems)
		{
			var popup = NeedGreedRollCodec.Parse(Convert.FromHexString(hex));

			Assert.Equal(bag, popup.BagHandle);
			Assert.Equal(rolled, popup.ItemPositions);
			// The fallback is the whole bag, rolled and free slots alike, under the bag's own inventory id.
			Assert.Equal(bagItems, popup.FallbackItems.Items.Count);
			Assert.Equal(bag, popup.FallbackItems.InventoryId.Instance);
			Assert.Equal(hex, Convert.ToHexStringLower(NeedGreedRollCodec.Build(popup)));
		}

		[Fact]
		public void CancelRoll_MatchesCapture()
		{
			Assert.Equal("0000c87a00001112", Convert.ToHexStringLower(LootBagIdCodec.Build(0x1112)));
		}

		[Theory, InlineData("0000c87a000012dd0000000001", 0u, true), InlineData("0000c87a000012dd0000000300", 3u, false)]
		public void NeedGreedChoice_MatchesCapture(string hex, uint pos, bool need)
		{
			Assert.Equal(new DoNeedGreedRollForItem(0x12dd, pos, need), NeedGreedChoiceCodec.Parse(Convert.FromHexString(hex)));
			Assert.Equal(hex, Convert.ToHexStringLower(NeedGreedChoiceCodec.Build(new DoNeedGreedRollForItem(0x12dd, pos, need))));
		}

		[Fact]
		public void Pass_MatchesCapture()
		{
			Assert.Equal(new PassNeedGreedForItem(0x1112, 4), PassNeedGreedCodec.Parse(Convert.FromHexString("0000c87a0000111200000004")));
			Assert.Equal("0000c87a0000111200000004", Convert.ToHexStringLower(PassNeedGreedCodec.Build(new PassNeedGreedForItem(0x1112, 4))));
		}

		// A Need press (01 01), a Greed press on an item the roller could not need (00 00), a pass, the winner and the
		// all-passed outcome - every operation and both bool shapes the client distinguishes.
		[Fact]
		public void NeedGreedUpdate_MatchesCapture()
		{
			Assert.Equal("8acd1ac80000c87a000012dd000000c350021670de0000000000000007010100000002",
				Convert.ToHexStringLower(LootCharNeedGreedUpdateCodec.Build(NeedGreedUpdates.Rolled(0x12dd, 0x021670de, 0, 7, true, true))));
			Assert.Equal("8acd1ac80000c87a000012dd000000c350021670de000000010000001f000000000002",
				Convert.ToHexStringLower(LootCharNeedGreedUpdateCodec.Build(NeedGreedUpdates.Rolled(0x12dd, 0x021670de, 1, 0x1f, false, false))));
			Assert.Equal("8acd1ac80000c87a00001112000000c350012e7a150000000400000000000000000001",
				Convert.ToHexStringLower(LootCharNeedGreedUpdateCodec.Build(NeedGreedUpdates.Passed(0x1112, 0x012e7a15, 4))));
			Assert.Equal("8acd1ac80000c87a000012dd000000c350021670de0000000000000000000000000000",
				Convert.ToHexStringLower(LootCharNeedGreedUpdateCodec.Build(NeedGreedUpdates.Won(0x12dd, 0x021670de, 0))));
			Assert.Equal("8acd1ac80000c87a000011120000000000000000000000000300000000000000000000",
				Convert.ToHexStringLower(LootCharNeedGreedUpdateCodec.Build(NeedGreedUpdates.Won(0x1112, 0, 3))));
		}

		[Fact]
		public void NeedGreedUpdate_Parses()
		{
			var update = LootCharNeedGreedUpdateCodec.Parse(Convert.FromHexString("8acd1ac80000c87a00001112000000c350013012650000000400000051010100000002"));

			Assert.Equal(NeedGreedUpdateKind.Roll, update.Kind);
			Assert.Equal(0x01301265u, update.Character.Id);
			Assert.Equal(4u, update.ItemPos);
			Assert.Equal(0x51u, update.Roll);
			Assert.True(update.Need);
		}

		// Slot 4 won, slot 0 won, slot 3 all-passed and gone from the table (fr40725); and a table whose rolls are
		// still open but one (fr154074).
		[Theory, InlineData("e9eb96940000c87a000011120000000002000000000000c350012d8317000000040000c35001301265"),
			InlineData("e9eb96940000c87a000012dd0000000004000000000000000000000000000000010000000000000000000000020000000000000000000000030000c350021670dd")]
		public void SpecialLootUpdate_RoundTripsCapture(string hex)
		{
			Assert.Equal(hex, Convert.ToHexStringLower(LootSpecialLootUpdateCodec.Build(LootSpecialLootUpdateCodec.Parse(Convert.FromHexString(hex)))));
		}

		[Fact]
		public void SpecialLootUpdate_MatchesCapture()
		{
			var table = new LootSpecialLootUpdateIIR(0x1112, [new SpecialLootOwner(0, EntityIds.Character(0x012d8317)), new SpecialLootOwner(4, EntityIds.Character(0x01301265))]);

			Assert.Equal("e9eb96940000c87a000011120000000002000000000000c350012d8317000000040000c35001301265", Convert.ToHexStringLower(LootSpecialLootUpdateCodec.Build(table)));
		}

		// A group bag's record names the team as its owner (ProtoLootBagIIR field 3), right after the empty current
		// looter and before the empty dropper and allowed looter: bag 0x1112, team 0x005202F5 (frame 38985).
		[Fact]
		public void GroupBagOwner_MatchesCapture()
		{
			var contents = LootContainerTemplate.NewContents(0x38CB, new ProtoInventoryGame { InventoryId = new ProtoID32 { Type = 0x73, Instance = 0x1112 } });
			contents.OwnerId = new ProtoID32 { Type = EntityClass.Team, Instance = 0x005202F5 };

			Assert.Contains("08cb711204080010001a0908a9bd0310f585c8022204080010002a04080010003800", Convert.ToHexStringLower(LootBagContentsCodec.Build(contents)));
		}

		// Bag 0x12dd drops for the group: the allowed looter is the team itself (class 0xDEA9), not one character.
		[Fact]
		public void AllowedGroup_MatchesCapture()
		{
			Assert.Equal("1e2e01390000c87a000012dd000000dea9000f1321", Convert.ToHexStringLower(NewLooterCodec.Build(NewLooters.AllowedGroup(0x12dd, 0x000f1321))));
		}
	}
}
