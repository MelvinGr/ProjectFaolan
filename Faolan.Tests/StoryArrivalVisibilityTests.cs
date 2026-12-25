using Faolan.GameServer.World;
using Xunit;

namespace Faolan.Tests
{
	// An NPC a quest brings into the world for good (WorldEntity.ShowFromQuestId): Si-Khu stands in the Thirsty Dog
	// from "Letter to the King I" (12562) on. Retail streams him to nobody before that quest and to everybody who has
	// started it, active or long since completed (a level 1-10 barbarian capture, frames 75048, 77996 and 86742).
	public class StoryArrivalVisibilityTests
	{
		private const uint LetterToTheKing = 12562;

		[Theory]
		[InlineData(false, false, false)]
		[InlineData(true, false, true)]
		[InlineData(false, true, true)]
		public void AStoryArrival_IsSeenOnlyOnceItsQuestIsStarted(bool active, bool completed, bool visible)
		{
			var siKhu = new WorldEntity(0x30, 4022, false, "Si-Khu", null!) { ShowFromQuestId = LetterToTheKing };
			var player = new WorldEntity(0x02000003, 4022, true, "Viewer", null!);
			if (active)
				player.Knowledge.ActiveQuestIds.Add(LetterToTheKing);
			if (completed)
				player.Knowledge.CompletedQuestIds.Add(LetterToTheKing);

			Assert.Equal(visible, siKhu.IsVisibleTo(player));
		}

		// Casilda waits in the night Thirsty Dog from "Blood of a Whore" (12795) until "For the King" (12564) is done: a
		// level 20-21 barbarian capture streams her on the visits during those two steps (frames 88400 and 90434) and not
		// on the visits before the first or after the second. The third case is the moment between the steps, which her
		// own dialogue causes: she must not vanish under its window.
		[Theory]
		[InlineData(new uint[0], new uint[0], false)]
		[InlineData(new uint[] { 12795 }, new uint[0], true)]
		[InlineData(new uint[0], new uint[] { 12795 }, true)]
		[InlineData(new uint[] { 12564 }, new uint[] { 12795 }, true)]
		[InlineData(new uint[] { 12796 }, new uint[] { 12795, 12564 }, false)]
		public void ASpanOfQuests_ShowsFromTheFirstsStartToTheLastsEnd(uint[] active, uint[] completed, bool visible)
		{
			var casilda = new WorldEntity(0x31, 4022, false, "Casilda", null!);
			casilda.StageForQuests(12795, 12564);
			var player = new WorldEntity(0x02000003, 4022, true, "Viewer", null!);
			player.Knowledge.ActiveQuestIds.UnionWith(active);
			player.Knowledge.CompletedQuestIds.UnionWith(completed);

			Assert.Equal(visible, casilda.IsVisibleTo(player));
		}
	}
}
