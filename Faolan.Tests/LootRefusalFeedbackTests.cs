using System;
using Faolan.Core.Network.Codecs.Combat;
using Xunit;

namespace Faolan.Tests
{
	// The answer retail gives a Take All the backpack has no room for: FeedbackIIR naming LDB 100/113319468,
	// "Your inventory is full!", with flag 2. Captured 34 times in the level 18-20 barbarian capture (first at frame
	// 100365), each body identical but for the character handle, which this test replaces.
	public class LootRefusalFeedbackTests
	{
		private const uint Handle = 0x021662C8;

		[Fact]
		public void InventoryFull_MatchesTheCapturedRefusal()
		{
			Assert.Equal("ba1fd2220000c350021662c801000000000000006406c11e2c02",
				Convert.ToHexStringLower(FeedbackCodec.Build(Feedbacks.InventoryFull(Handle))));
		}

		[Fact]
		public void InventoryFull_ParsesBackToTheClientString()
		{
			var parsed = FeedbackCodec.Parse(FeedbackCodec.Build(Feedbacks.InventoryFull(Handle)));

			Assert.Equal(Feedbacks.MessageCategory, parsed.Category);
			Assert.Equal(Feedbacks.InventoryFullStringId, parsed.StringId);
		}
	}
}
