using System.Collections.Generic;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network.Server.CsPlayerAgent;
using Faolan.GameServer.World;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     The group-loot arbitration rules: which slots are rolled, who wins a roll, and who may take a slot. The
	///     need-beats-greed order and the quality split are read off the corpus (bag 0x12dd; 24/24 rolled slots quality
	///     2 or better, 17/17 free ones quality 1).
	/// </summary>
	public class GroupLootRulesTests
	{
		private static readonly GroupLootRules NeedGreed = new(1, [1, 2, 3], 0, 2);

		[Fact]
		public void Need_BeatsAHigherGreed()
		{
			var votes = new Dictionary<uint, NeedGreedVote> { [1] = new(false, false, 99), [2] = new(false, true, 3), [3] = new(true, false, 0) };

			Assert.Equal(2u, GroupLootService.Winner(votes));
		}

		[Fact]
		public void HigherRoll_WinsWithinNeed()
		{
			var votes = new Dictionary<uint, NeedGreedVote> { [1] = new(false, true, 40), [2] = new(false, true, 80) };

			Assert.Equal(2u, GroupLootService.Winner(votes));
		}

		[Fact]
		public void AllPassed_HasNoWinner()
		{
			var votes = new Dictionary<uint, NeedGreedVote> { [1] = new(true, false, 0), [2] = new(true, false, 0) };

			Assert.Null(GroupLootService.Winner(votes));
		}

		[Fact]
		public void Reserved_FollowsTheQualityThreshold()
		{
			Assert.False(GroupLootService.IsReserved(new Item { Quality = (ItemQuality)1 }, NeedGreed));
			Assert.True(GroupLootService.IsReserved(new Item { Quality = (ItemQuality)2 }, NeedGreed));
			Assert.True(GroupLootService.IsReserved(new Item(), NeedGreed));
			Assert.False(GroupLootService.IsReserved(new Item { Type = ItemType.Quest, Quality = (ItemQuality)4 }, NeedGreed));
		}

		[Fact]
		public void OpenRolledSlot_IsNobodys_UntilItSettles()
		{
			var group = new GroupLootBag(NeedGreed, [1, 2]);
			group.Reserved[0] = new ReservedSlot();

			Assert.False(group.CanTake(1, 0));
			Assert.True(group.CanTake(1, 1)); // a free slot is any member's
			Assert.False(group.CanTake(9, 1)); // but not an outsider's

			group.Reserved[0].Owner = 2;
			Assert.True(group.CanTake(2, 0));
			Assert.False(group.CanTake(1, 0));

			group.Closed = true;
			Assert.True(group.CanTake(9, 0)); // the hold is over
		}

		// No capture shows another mode, so a group that picks one still rolls: the mode never changes the split.
		[Fact]
		public void AnyLootMode_StillRollsTheReservedSlots()
		{
			var group = new GroupLootBag(NeedGreed with { LootMode = 2 }, [1, 2]);
			group.Reserved[0] = new ReservedSlot();

			Assert.False(group.CanTake(1, 0));
			Assert.True(group.CanTake(2, 1));
		}
	}
}
