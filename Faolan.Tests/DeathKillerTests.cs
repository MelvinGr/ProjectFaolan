using System.Numerics;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Xunit;

namespace Faolan.Tests
{
	// The kill record must never name the dying player: the client then shows the wave-respawn countdown instead of
	// the instant release, and nothing on this server ends that countdown. A player logging in dead has no attacker,
	// so the killer comes from what stands near the body - in the player's own instance, which on Tortage (a solo
	// map) is not the map's default one.
	public class DeathKillerTests
	{
		private const uint SoloMap = 4010;
		private const uint PrivateInstance = 0x51;
		private const uint PlayerHandle = 0x02000004;

		private static (PlayerDeathService Deaths, WorldState World, WorldEntity Player) DeadPlayer()
		{
			var parts = TestWorld.Build();
			var player = new WorldEntity(PlayerHandle, SoloMap, true, "Dead", null!);
			parts.World.Place(player, SoloMap, PrivateInstance, new Vector3(100, 0, 100), Quaternion.Identity);
			return (parts.Deaths, parts.World, player);
		}

		private static WorldEntity Npc(WorldState world, uint handle, float x, bool hostile)
		{
			var npc = WorldEntity.ForNpc(handle, SoloMap, Vector3.Zero, Quaternion.Identity, "Mob", EntityVitals.FromMax(100, 0, 100));
			npc.Hostile = hostile;
			world.Place(npc, SoloMap, PrivateInstance, new Vector3(x, 0, 100), Quaternion.Identity);
			return npc;
		}

		[Fact]
		public void LoggedInDead_InASoloInstance_TheNearestHostileThereIsTheKiller()
		{
			var (deaths, world, player) = DeadPlayer();
			Npc(world, 0x90001, 130, true);
			var near = Npc(world, 0x90002, 110, true);

			Assert.Equal(near.Handle, deaths.ResolveKiller(player, player.Position, PlayerHandle));
		}

		[Fact]
		public void WithNoHostileAbout_AnyNpcNearTheBody_RatherThanThePlayer()
		{
			var (deaths, world, player) = DeadPlayer();
			var vendor = Npc(world, 0x40, 105, false);

			Assert.Equal(vendor.Handle, deaths.ResolveKiller(player, player.Position, PlayerHandle));
		}

		[Fact]
		public void TheLastAttacker_StillComesFirst()
		{
			var (deaths, world, player) = DeadPlayer();
			Npc(world, 0x90002, 101, true);
			player.LastAttackerHandle = 0x90099; // since despawned: still not the player, so still instant

			Assert.Equal(0x90099u, deaths.ResolveKiller(player, player.Position, PlayerHandle));
		}
	}
}
