using System;
using System.Linq;
using System.Numerics;
using Faolan.Core.Database;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.Core.Network.Codecs.World;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Faolan.Tests
{
	// An NPC streamed in while it walks is sent walking: the rest of its segment rides in the spawn record's move-task
	// slot, the way retail sends a moving NPC, rather than only in a MoveTaskIIR the client may take after it has
	// already built the dynel standing at the spawn point.
	public class SpawnMoveTaskTests
	{
		[Fact]
		public void WithMoveTask_FillsTheSlot_AndChangesNothingElse()
		{
			var options = TestDb.ReadOnly(TestPaths.FaolanDb);
			using var ctx = new DatabaseContext(options);
			var types = ctx
				.NpcTemplates.Include(n => n.StatCore)
				.Include(n => n.Equipment)
				.ThenInclude(e => e.Item)
				.Include(n => n.Morphs)
				.Where(n => n.StatCore != null && n.StatCore.IirHeader != null)
				.OrderBy(n => n.TemplateId)
				.Take(50)
				.AsNoTracking()
				.ToList();
			Assert.NotEmpty(types);

			var walk = MoveTaskNodes.Walk(new Vector3(1, 2, 3), new Vector3(7, 2, 3));
			foreach (var npc in types)
			{
				var body = NpcSpawnBuilder.BuildFromType(npc, 0x00ABCDEF, new Vector3(1, 2, 3), Quaternion.Identity, 0x00A0BEEF);
				Assert.Null(SimpleCharFullUpdateCodec.Parse(body).Post.MoveTask);

				var read = SimpleCharFullUpdateCodec.Parse(NpcSpawnBuilder.WithMoveTask(body, walk));
				Assert.NotNull(read.Post.MoveTask);
				Assert.Equal(MoveTaskCodec.Build(new MoveTaskIIR(1, Vector3.Zero, walk)),
					MoveTaskCodec.Build(new MoveTaskIIR(1, Vector3.Zero, read.Post.MoveTask!)));

				// Emptying the slot again reproduces the original bytes: the re-encode touched nothing else.
				read.Post.MoveTask = null;
				Assert.Equal(body, SimpleCharFullUpdateCodec.Build(read));
			}
		}

		// The last leg home closes with the turn, for the viewers who watched it set off and for one streaming the NPC in
		// halfway alike: `[mode 1, mode 2]`, the path anchored at its start, the rotate on the spawn's point and rotation.
		[Fact]
		public void WalkInFlight_OnTheLastLegHome_KeepsTheTurnToTheSpawnsFacing()
		{
			var home = new Vector3(20, 0, 0);
			var facing = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1.2f);
			var npc = WorldEntity.ForNpc(0x90001, 4010, new Vector3(10, 0, 0), Quaternion.Identity, "Mob", EntityVitals.FromMax(100, 0, 100));
			npc.SegmentEnd = home;
			npc.MoveTurn = facing;
			npc.MoveSpeed = 5f;
			npc.MoveSegmentSeconds = 2f; // even were one stated, this form never carries it

			var walk = NpcBroadcaster.WalkInFlight(npc);
			Assert.NotNull(walk);
			Assert.Equal([MoveTaskNodes.ModePath, MoveTaskNodes.ModeRotate], walk!.Children.Select(c => c.Mode));
			Assert.Equal(BitConverter.SingleToUInt32Bits(npc.Position.X), walk.Children[0].TrailerWords[4]);
			Assert.Equal(0x01, walk.Children[0].HeaderFlags); // no duration pair
			Assert.Equal(1, walk.Children[1].RotateTail);
			Assert.Equal(new[] { home.X, home.Y, home.Z, facing.X, facing.Y, facing.Z, facing.W }.Select(BitConverter.SingleToUInt32Bits), walk.Children[1].Vec7);
		}

		[Fact]
		public void WalkInFlight_IsTheRestOfTheSegment_FromWhereTheModelIs()
		{
			var npc = WorldEntity.ForNpc(0x90001, 4010, new Vector3(10, 0, 0), Quaternion.Identity, "Mob", EntityVitals.FromMax(100, 0, 100));
			Assert.Null(NpcBroadcaster.WalkInFlight(npc));

			npc.SegmentEnd = new Vector3(20, 0, 0);
			var walk = NpcBroadcaster.WalkInFlight(npc);
			Assert.NotNull(walk);
			Assert.Equal(MoveTaskCodec.Build(new MoveTaskIIR(1, npc.Position, MoveTaskNodes.Walk(new Vector3(10, 0, 0), new Vector3(20, 0, 0)))),
				MoveTaskCodec.Build(new MoveTaskIIR(1, npc.Position, walk!)));

			// Arrived (or as good as): nothing left to walk.
			npc.Position = new Vector3(19.99f, 0, 0);
			Assert.Null(NpcBroadcaster.WalkInFlight(npc));
		}
	}
}
