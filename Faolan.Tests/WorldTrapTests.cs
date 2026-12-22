using System;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Progression;
using Faolan.GameServer.Combat;
using Faolan.GameServer.Scripting;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     The Black Pyramid's decapitation trap, against the capture that shows it kill the slave and then the player
	///     who sprinted into it 12.6 s later (frames 56730-56779).
	/// </summary>
	public class WorldTrapTests
	{
		private const uint Player = 0x0131B54F;
		private const uint PlayerHealthPool = 246872; // the hit at frame 56734 is five times this
		private const uint TrapHandle = 0x92E4;

		// The player's move that sprung it (frame 56730, 4.68 units out), the sprinting move before it (frame 56702,
		// 6.37 out), and the ordinary-speed run straight across it later (frames 63658 and 63694, either side of the coin).
		private static readonly Vector3 FiringMove = new(54.14f, 10.72f, 121.5f);
		private static readonly Vector3 SprintBefore = new(53.99f, 10.72f, 119.81f);
		private static readonly Vector3 RunAcross = new(53.96f, 10.72f, 122.16f);

		private static WorldTrap Trap => WorldTrapCatalog.Decapitation;

		// The player's hit, frame 56734: the slave's own, on the player with the player's pool.
		[Fact]
		public void ThePlayersHit_IsRetailsBodies()
		{
			Assert.Equal(
			[
				"e9f241840000c3500131b54f000000000000000000000000000000000a0000001b00000002ffed2a48000000000000c3500131b54f0000000100000000003caee400000021000000000000000000000000",
				"f508f4c10000c3500131b54f00000007e20000cf3b00000000000000040000000000000001000000000000000100000009003caee40000000000"
			], WorldTrapService.BuildHit(Player, PlayerHealthPool, Trap.SpellId).Select(Convert.ToHexStringLower));
		}

		// The radius lies between the two sprinting moves: the one that brought the hit and the one before it that did not.
		// The ordinary-speed run is inside it too; what spared that player was not sprinting.
		[Fact]
		public void TheTrigger_HoldsTheFiringMove_ButNotTheSprintBeforeIt()
		{
			Assert.Equal([Trap], WorldTrapCatalog.At(3027, FiringMove));
			Assert.Empty(WorldTrapCatalog.At(3027, SprintBefore));
			Assert.Equal([Trap], WorldTrapCatalog.At(3027, RunAcross));
			Assert.Empty(WorldTrapCatalog.At(4010, FiringMove)); // another map
		}

		[Fact]
		public async Task ASprintIntoTheTrap_KillsThePlayer_AndFlashesTheTrap()
		{
			var (traps, client, player) = World(FiringMove);
			client.Session.IsSprinting = true;

			await traps.OnPlayerMoved(client, player, FiringMove);

			Assert.True(player.Vitals!.IsDead);
			var sent = client.SentHex();
			foreach (var record in WorldTrapService.BuildHit(Player, PlayerHealthPool, Trap.SpellId))
				Assert.Contains(Convert.ToHexStringLower(record), sent);
			Assert.Contains(Convert.ToHexStringLower(QuestGoalSceneService.BuildObjectEffect(0xC878, TrapHandle, Trap.EffectId, Trap.Attractor)), sent);
		}

		[Fact]
		public async Task RunningAcrossTheTrap_DoesNothing()
		{
			var (traps, client, player) = World(RunAcross);

			await traps.OnPlayerMoved(client, player, RunAcross);

			Assert.False(player.Vitals!.IsDead);
			Assert.Empty(client.Sent);
		}

		[Fact]
		public async Task ASprintOutsideItsReach_DoesNothing()
		{
			var (traps, client, player) = World(SprintBefore);
			client.Session.IsSprinting = true;

			await traps.OnPlayerMoved(client, player, SprintBefore);

			Assert.False(player.Vitals!.IsDead);
			Assert.Empty(client.Sent);
		}

		[Fact]
		public async Task GodMode_IsNotSprung()
		{
			var (traps, client, player) = World(FiringMove);
			client.Session.IsSprinting = true;
			player.GodMode = true;

			await traps.OnPlayerMoved(client, player, FiringMove);

			Assert.False(player.Vitals!.IsDead);
			Assert.Empty(client.Sent);
		}

		// Sprung, the trap waits out its flash before it fires again: a second player sprinting in behind the first lives.
		[Fact]
		public async Task TheTrap_DoesNotFireAgainWhileItsFlashPlays()
		{
			var (traps, client, player) = World(FiringMove);
			client.Session.IsSprinting = true;
			var (secondClient, second) = Place(traps.Sim, 0x0131B550, FiringMove);
			secondClient.Session.IsSprinting = true;

			await traps.Service.OnPlayerMoved(client, player, FiringMove);
			await traps.Service.OnPlayerMoved(secondClient, second, FiringMove);

			Assert.True(player.Vitals!.IsDead);
			Assert.False(second.Vitals!.IsDead);
		}

		private static (Traps Traps, RecordingNetworkClient Client, WorldEntity Player) World(Vector3 at)
		{
			var sim = TestWorld.Simulation();
			var (client, player) = Place(sim, Player, at);
			sim.World.ZoneForEntity(player).WorldObjects =
			[
				new LiveWorldObject(TrapHandle, new WorldObject
				{
					Id = Trap.WorldObjectId, Name = "XX Coin", MapId = Trap.MapId, SubOpcode = (uint)IirTypes.SimpleDynelFullUpdateIIR,
					PositionX = Trap.Trigger.Center.X, PositionY = Trap.Trigger.Center.Y, PositionZ = Trap.Trigger.Center.Z, RotationW = 1
				})
			];
			return (new Traps(sim, new WorldTrapService(sim, NullLogger.Instance)), client, player);
		}

		private static (RecordingNetworkClient Client, WorldEntity Player) Place(WorldSimulation sim, uint handle, Vector3 at)
		{
			var client = new RecordingNetworkClient(handle) { Session = { WorldEntered = true } };
			var entity = new WorldEntity(handle, Trap.MapId, true, $"P{handle:x8}", client) { Vitals = EntityVitals.FromMax(PlayerHealthPool, 0, PlayerHealthPool) };
			sim.Players[client] = entity;
			sim.World.Place(entity, Trap.MapId, at, Quaternion.Identity);
			return (client, entity);
		}

		private sealed record Traps(WorldSimulation Sim, WorldTrapService Service)
		{
			public Task OnPlayerMoved(RecordingNetworkClient client, WorldEntity player, Vector3 at) => Service.OnPlayerMoved(client, player, at);
		}
	}
}
