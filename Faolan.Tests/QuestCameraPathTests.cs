using System;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Progression;
using Faolan.GameServer.World;
using Xunit;

namespace Faolan.Tests
{
	// The Naglfar crane's camera path (QuestCameraPathCatalog) against retail: the crane's action animation and the
	// script start, from a level 10-13 capture (player 0x0131b54f, crane 0x0000aab0, frames 90424 and 90426).
	public class QuestCameraPathTests
	{
		[Fact]
		public void TheCraneAnimation_IsRetailsBody()
		{
			const string captured = "00000019e7f4f8f80000c8780000aab000000000010006616374696f6e";
			var body = SimpleDynelVisualChangeCodec.Build(SimpleDynelVisualChanges.PlayActionAnim(0xC878, 0x0000AAB0, "action"));
			Assert.Equal(captured[8..], Convert.ToHexStringLower(body));
		}

		[Fact]
		public void TheCameraScript_IsRetailsBody()
		{
			const string captured =
				"0000009cf508f4c10000c3500131b54f00000007e20000d00c0000000000000004000000000000000100000000000000010000000900006eeb006043616d657261506174684e616d653d4e61676c66617244726f7043726174653b43616d657261506174684475726174696f6e3d383b4d6573736167654e616d653d506c617943616d657261506174683b496e7374616e74547269676765723d310000000000";
			var path = Assert.Single(QuestCameraPathCatalog.Paths);
			Assert.Equal(captured[8..], Convert.ToHexStringLower(WorldObjectService.BuildCameraPathScript(0x0131B54F, path)));
		}

		// The goal is the path's, not its marker's: retail players stood 14 units from it for seconds without it firing.
		[Fact]
		public void TheCraneGoal_IsOwnedByItsPath()
		{
			Assert.Equal(406u, QuestCameraPathCatalog.ForWorldObject(487035433)?.GoalId);
			Assert.NotNull(QuestCameraPathCatalog.ForGoal(406));
		}
	}
}
