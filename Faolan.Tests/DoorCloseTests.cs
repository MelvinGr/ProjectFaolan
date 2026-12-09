using System;
using System.Threading.Tasks;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.World;
using Faolan.GameServer.World;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>A door opened by use closes itself <see cref="Zone.DoorOpenSeconds" /> later, as retail's do.</summary>
	public class DoorCloseTests
	{
		private const uint WestGateHandle = 0x4283;
		private const uint WestGateKdtree = 0x2EEB6;
		private static LiveWorldObject WestGate()
		{
			return new LiveWorldObject(WestGateHandle, new WorldObject { Name = "West Gate", MapId = 4020, SubOpcode = (uint)IirTypes.SimpleDynelFullUpdateIIR, Kdtree = WestGateKdtree });
		}

		[Fact]
		public void AnOpenDoor_ClosesAfterItsOpenTime()
		{
			var zone = new Zone(4020);
			var gate = WestGate();
			zone.MarkOpen(gate);

			Assert.Empty(zone.TickOpenDoors(Zone.DoorOpenSeconds - 0.5));
			Assert.Equal([gate], zone.TickOpenDoors(1.0));
			Assert.Empty(zone.TickOpenDoors(Zone.DoorOpenSeconds)); // closed once, not again
		}

		[Fact]
		public void OpeningAnOpenDoor_RestartsItsCountdown()
		{
			var zone = new Zone(4020);
			var gate = WestGate();
			zone.MarkOpen(gate);
			Assert.Empty(zone.TickOpenDoors(Zone.DoorOpenSeconds - 1));

			zone.MarkOpen(gate);

			Assert.Empty(zone.TickOpenDoors(Zone.DoorOpenSeconds - 1)); // would have closed without the restart
			Assert.Single(zone.TickOpenDoors(2));
		}

		// Retail's close of the City of Tortage West Gate, one frame: object_closed, then the collision restored to the
		// gate's own kd-tree.
		[Fact]
		public async Task TheClose_IsRetailsTwoRecords_AndMarksTheDoorClosed()
		{
			var gate = WestGate();
			gate.IsClosed = false;

			await WorldObjectService.CloseDoor(new Zone(4020), gate);

			Assert.True(gate.IsClosed);
			var typeTag = WorldObjectColumns.TypeTagForClass(gate.SubOpcode);
			Assert.Equal("e7f4f8f80000c878000042830000000000000d6f626a6563745f636c6f736564",
				Hex(SimpleDynelVisualChangeCodec.Build(SimpleDynelVisualChanges.SetBaseAnim(typeTag, WestGateHandle, "object_closed"))));
			Assert.Equal("e7f4f8f80000c8780000428300000000050002eeb6",
				Hex(SimpleDynelVisualChangeCodec.Build(SimpleDynelVisualChanges.SetKdTree(typeTag, WestGateHandle, WestGateKdtree))));
		}

		private static string Hex(byte[] body)
		{
			var hex = Convert.ToHexStringLower(body);
			return hex.StartsWith("e7f4f8f8", StringComparison.Ordinal) ? hex : hex[8..]; // with or without the length prefix
		}
	}
}
