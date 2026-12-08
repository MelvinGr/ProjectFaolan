using System.Numerics;
using Faolan.GameServer.World;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     An escortee hidden by her completed escort quest stays with a viewer who already holds her: her escort
	///     completes on the gate use, before her farewell window opens, and despawning her then leaves the dialogue camera
	///     framing a dynel the client no longer has. Retail removes her only at her scripted exit.
	/// </summary>
	public sealed class EscorteeVisibilityTests
	{
		private const uint EscortQuestId = 12407;

		[Fact]
		public void CompletedEscort_HidesHer_FromAViewerWhoDoesNotHoldHer()
		{
			var (casilda, player) = Scene();

			Assert.False(casilda.IsVisibleTo(player));
		}

		[Fact]
		public void CompletedEscort_KeepsHer_ForAViewerWhoAlreadyHoldsHer()
		{
			var (casilda, player) = Scene();
			player.Knowledge.Known.Add(casilda.Handle);

			Assert.True(casilda.IsVisibleTo(player));
		}

		private static (WorldEntity Casilda, WorldEntity Player) Scene()
		{
			var casilda = WorldEntity.ForNpc(0x28, 4000, Vector3.Zero, Quaternion.Identity, "Casilda", null, 9411);
			casilda.HideWhenQuestCompletedId = EscortQuestId;
			casilda.GateQuestIds = [];

			var player = new WorldEntity(0x02000006, 4000, true, "P", null!);
			player.Knowledge.CompletedQuestIds.Add(EscortQuestId);
			return (casilda, player);
		}
	}
}
