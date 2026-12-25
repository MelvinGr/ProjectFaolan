using Faolan.Core.Network;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>Whose kill goals a creature's death advances (<see cref="CombatService.KillCreditedTo" />).</summary>
	public class GroupKillCreditTests
	{
		private static WorldEntity Player(uint handle, out INetworkClient client)
		{
			client = new RecordingNetworkClient(handle);
			return new WorldEntity(handle, 1000, true, $"Player {handle}", client);
		}

		[Fact]
		public void TeamMembersNearby_ShareTheKill_AndStrangersDoNot()
		{
			var nearby = new[] { Player(1, out var killer), Player(2, out var mate), Player(3, out _) };

			Assert.Equal([killer, mate], CombatService.KillCreditedTo(killer, [1, 2, 4], nearby));
		}

		[Fact]
		public void WithoutATeam_OnlyTheKillerIsCredited()
		{
			var nearby = new[] { Player(1, out var killer), Player(2, out _) };

			Assert.Equal([killer], CombatService.KillCreditedTo(killer, [], nearby));
		}
	}
}
