using System;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.World;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     A door opened by use plays <c>object_open</c>, drops its collision <see cref="Zone.DoorCollisionDropSeconds" />
	///     later and closes itself <see cref="Zone.DoorOpenSeconds" /> after the open, as retail's do.
	/// </summary>
	public class DoorCloseTests
	{
		private const uint MapId = 4020;
		private const uint WestGateHandle = 0x4283;
		private const uint WestGateKdtree = 0x2EEB6;

		private static LiveWorldObject WestGate(uint kdtree = WestGateKdtree)
		{
			return new LiveWorldObject(WestGateHandle, new WorldObject
			{
				Name = "West Gate", MapId = MapId, SubOpcode = (uint)IirTypes.SimpleDynelFullUpdateIIR, Kdtree = kdtree, ObjectId = kdtree,
				PositionX = 100, PositionY = 10, PositionZ = 100, RotationW = 1, GeometryName = "object_closed"
			});
		}

		[Fact]
		public void AnOpenDoor_ClosesAfterItsOpenTime()
		{
			var zone = new Zone(MapId);
			var gate = WestGate();
			zone.MarkOpen(gate);

			Assert.Empty(zone.TickOpenDoors(Zone.DoorOpenSeconds - 0.5));
			Assert.Equal([gate], zone.TickOpenDoors(1.0));
			Assert.Empty(zone.TickOpenDoors(Zone.DoorOpenSeconds)); // closed once, not again
		}

		[Fact]
		public void OpeningAnOpenDoor_RestartsItsCountdown()
		{
			var zone = new Zone(MapId);
			var gate = WestGate();
			zone.MarkOpen(gate);
			Assert.Empty(zone.TickOpenDoors(Zone.DoorOpenSeconds - 1));

			zone.MarkOpen(gate);

			Assert.Empty(zone.TickOpenDoors(Zone.DoorOpenSeconds - 1)); // would have closed without the restart
			Assert.Single(zone.TickOpenDoors(2));
		}

		[Fact]
		public void TheCollision_DropsAfterTheOpenAnimation_Once()
		{
			var zone = new Zone(MapId);
			var gate = WestGate();
			zone.MarkOpen(gate);

			Assert.Empty(zone.TickDoorCollisionDrops(Zone.DoorCollisionDropSeconds - 0.1));
			Assert.Equal([gate], zone.TickDoorCollisionDrops(0.2));
			Assert.Empty(zone.TickDoorCollisionDrops(1));
		}

		[Fact]
		public void ADoorWithNoCollision_HasNoDropToMake()
		{
			var zone = new Zone(MapId);
			zone.MarkOpen(WestGate(kdtree: 0));

			Assert.Empty(zone.TickDoorCollisionDrops(1));
		}

		// Retail's open of the City of Tortage West Gate: object_open, then the kd-tree 0 about 0.44 s later; and its
		// close, one frame: object_closed, then the collision restored to the gate's own kd-tree.
		[Fact]
		public async Task OpenThenClose_SendRetailsRecords_InRetailsOrder()
		{
			var (sim, viewer, gate) = Scene(WestGate());
			var objects = new WorldObjectService(sim, null!, TestWorld.Broadcaster(sim), Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
			var zone = sim.World.ZoneForEntity(sim.PlayerWorldEntity(viewer)!);

			Assert.True(await objects.OpenWorldObject(viewer, WestGateHandle));
			Assert.Equal([Anim("object_open")], Records(viewer));

			foreach (var door in zone.TickDoorCollisionDrops(Zone.DoorCollisionDropSeconds))
				await WorldObjectService.DropDoorCollision(zone, door);
			Assert.Equal([Anim("object_open"), Kd(0)], Records(viewer));

			await WorldObjectService.CloseDoor(zone, gate);
			Assert.Equal([Anim("object_open"), Kd(0), Anim("object_closed"), Kd(WestGateKdtree)], Records(viewer));
			Assert.Equal("e7f4f8f80000c878000042830000000000000d6f626a6563745f636c6f736564", Anim("object_closed"));
			Assert.Equal("e7f4f8f80000c8780000428300000000050002eeb6", Kd(WestGateKdtree));
			Assert.False(gate.Opened);
			Assert.False(gate.CollisionDropped);
		}

		// Retail sends no kd-tree record on any open or close of an object with no collision of its own.
		[Fact]
		public async Task ADoorWithNoCollision_OpensAndClosesByAnimationAlone()
		{
			var (sim, viewer, gate) = Scene(WestGate(kdtree: 0));
			var objects = new WorldObjectService(sim, null!, TestWorld.Broadcaster(sim), Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
			var zone = sim.World.ZoneForEntity(sim.PlayerWorldEntity(viewer)!);

			await objects.OpenWorldObject(viewer, WestGateHandle);
			await WorldObjectService.DropDoorCollision(zone, gate);
			await WorldObjectService.CloseDoor(zone, gate);

			Assert.Equal([Anim("object_open"), Anim("object_closed")], Records(viewer));
		}

		// The Acheronian Ruins Strong Gate swings through a transition and stays open far longer than the common door:
		// its row states both (`WorldObject.OpeningSeconds` / `OpenSeconds`).
		private static LiveWorldObject StrongGate()
		{
			return new LiveWorldObject(WestGateHandle, new WorldObject
			{
				Name = "Strong Gate", MapId = MapId, SubOpcode = (uint)IirTypes.SimpleDynelFullUpdateIIR, Kdtree = StrongGateKdtree,
				ObjectId = StrongGateKdtree, PositionX = 100, PositionY = 10, PositionZ = 100, RotationW = 1, GeometryName = "object_closed",
				OpeningSeconds = 1.0f, OpenSeconds = 955f
			});
		}

		private const uint StrongGateKdtree = 213195;

		[Fact]
		public void ADoorWithItsOwnOpenTime_ClosesOnIt()
		{
			var zone = new Zone(MapId);
			var gate = StrongGate();
			zone.MarkOpen(gate);

			Assert.Empty(zone.TickOpenDoors(Zone.DoorOpenSeconds + 1)); // the common door would be shut by now
			Assert.Empty(zone.TickOpenDoors(955 - Zone.DoorOpenSeconds - 2));
			Assert.Equal([gate], zone.TickOpenDoors(2));
		}

		// Retail's use of the Strong Gate, in one frame: kd-tree 0, then object_opening; object_open 1.0 s later (level
		// 21-22 barbarian capture frames 41010 and 41066).
		[Fact]
		public async Task ATransitionDoor_DropsItsCollisionAndSwingsOpen_InRetailsOrder()
		{
			var (sim, viewer, gate) = Scene(StrongGate());
			var objects = new WorldObjectService(sim, null!, TestWorld.Broadcaster(sim), Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
			var zone = sim.World.ZoneForEntity(sim.PlayerWorldEntity(viewer)!);

			Assert.True(await objects.OpenWorldObject(viewer, WestGateHandle));
			Assert.Equal([Kd(0), Anim("object_opening")], Records(viewer));
			Assert.True(gate.CollisionDropped);
			// Retail's record of frame 41010 with this gate's handle in place of 0x3b0a.
			Assert.Equal("e7f4f8f80000c878000042830000000000000e6f626a6563745f6f70656e696e67", Anim("object_opening"));

			Assert.Empty(zone.TickDoorCollisionDrops(0.9));
			foreach (var door in zone.TickDoorCollisionDrops(0.2))
				await WorldObjectService.DropDoorCollision(zone, door);
			Assert.Equal([Kd(0), Anim("object_opening"), Anim("object_open")], Records(viewer));

			await WorldObjectService.CloseDoor(zone, gate);
			Assert.Equal([Kd(0), Anim("object_opening"), Anim("object_open"), Anim("object_closed"), Kd(StrongGateKdtree)], Records(viewer));
		}

		// A use of a transition door already standing open does not swing it again: it only restarts the countdown.
		[Fact]
		public async Task UsingAnOpenTransitionDoor_DoesNotSwingItAgain()
		{
			var (sim, viewer, _) = Scene(StrongGate());
			var objects = new WorldObjectService(sim, null!, TestWorld.Broadcaster(sim), Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);

			await objects.OpenWorldObject(viewer, WestGateHandle);
			await objects.OpenWorldObject(viewer, WestGateHandle);

			Assert.Equal([Kd(0), Anim("object_opening"), Anim("object_open")], Records(viewer));
		}

		// Retail's open West Gate spawns state collision 0 and object_open with field 12 still set; one sent before the
		// drop still states the gate's collision. Closed, the spawn is the row's own look. The row is the seeded 4020 gate.
		[Fact]
		public async Task ASpawnOfAnOpenDoor_StatesTheOpenLook()
		{
			await using var ctx = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var row = await ctx.WorldObjects.Include(o => o.Words).SingleAsync(o => o.Name == "West Gate" && o.MapId == MapId, TestContext.Current.CancellationToken);
			var gate = new LiveWorldObject(WestGateHandle, row);
			Assert.Equal((WestGateKdtree, "object_closed", true), Spawned(gate));

			gate.Opened = true;
			Assert.Equal((WestGateKdtree, "object_open", true), Spawned(gate));

			gate.CollisionDropped = true;
			Assert.Equal((0u, "object_open", true), Spawned(gate));
		}

		private static (uint Kdtree, string? Anim, bool IsClosed) Spawned(LiveWorldObject door)
		{
			var body = WorldObjectCodec.Build(door.Row, door.Handle, isClosed: door.IsClosed, look: door.Look);
			ReadOnlySpan<byte> record = body; // the record alone: the carrier's length belongs to the sender
			Assert.True(WorldObjectColumns.TryReadIdentity(record, out var identity));
			var lifted = new WorldObject { SubOpcode = door.SubOpcode };
			Assert.True(WorldObjectColumns.TryLiftColumns(lifted, record));
			return (identity.ShouldSerializeKdtree() ? identity.Kdtree : 0, lifted.GeometryName, identity.ShouldSerializeIsClosed() && identity.IsClosed);
		}

		private static (WorldSimulation, RecordingNetworkClient, LiveWorldObject) Scene(LiveWorldObject gate)
		{
			var sim = TestWorld.Simulation();
			var client = new RecordingNetworkClient(0x0131B54F);
			client.Session.WorldEntered = true;
			var entity = new WorldEntity(0x0131B54F, MapId, true, "Viewer", client);
			sim.Players[client] = entity;
			sim.World.Place(entity, MapId, new Vector3(103, 10, 100), Quaternion.Identity);
			sim.World.ZoneForEntity(entity).WorldObjects = [gate];
			return (sim, client, gate);
		}

		private static string Anim(string name)
		{
			return Hex(SimpleDynelVisualChangeCodec.Build(SimpleDynelVisualChanges.SetBaseAnim(TypeTag, WestGateHandle, name)));
		}

		private static string Kd(uint kdtree)
		{
			return Hex(SimpleDynelVisualChangeCodec.Build(SimpleDynelVisualChanges.SetKdTree(TypeTag, WestGateHandle, kdtree)));
		}

		private static uint TypeTag => WorldObjectColumns.TypeTagForClass((uint)IirTypes.SimpleDynelFullUpdateIIR);

		// Each door record sent to the viewer, as the hex of its body from the IIR type on.
		private static string[] Records(RecordingNetworkClient client)
		{
			return [.. client.Sent.Select(p => Convert.ToHexStringLower(p)).Select(h => h[h.IndexOf("e7f4f8f8", StringComparison.Ordinal)..])];
		}

		private static string Hex(byte[] body)
		{
			var hex = Convert.ToHexStringLower(body);
			return hex[hex.IndexOf("e7f4f8f8", StringComparison.Ordinal)..]; // with or without the length prefix
		}
	}
}
