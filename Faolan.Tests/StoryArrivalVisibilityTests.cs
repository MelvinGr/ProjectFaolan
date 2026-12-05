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
	}
}
