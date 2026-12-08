using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using Faolan.Core.Cli;
using Faolan.Core.Rdb;
using Faolan.Core.Rdb.Assets;
using Xunit;

namespace Faolan.Tests
{
	// The RDB collision-mesh (type 1000012, an NxuStream PhysX scene) parser + segment raycast for tier-3
	// line-of-sight (building walls). These tests build synthetic streams - a bare wall quad, and the same quad placed
	// by an actor and a shape pose - and lock the parse, the placement and the segment-vs-triangle raycast.
	public class RdbCollisionMeshTests
	{
		[Fact]
		public void Parses_World_Triangles()
		{
			Assert.True(RdbCollisionMesh.TryParse(Wall(), out var mesh));
			Assert.Equal(2, mesh.TriangleCount);
		}

		[Fact]
		public void RealBeachCollision_PlacesEveryShape()
		{
			// Non-hermetic: only runs where the client RDB is present (Content:RdbDir - faolan.user.json, or
			// Content__RdbDir in the environment). Beach 4010 instances 666 meshes through 1,333 shapes; placed, and
			// without its bounded-area and river shapes, that is 292,158 triangles.
			//
			// It resolves through the shared configuration stack rather than reading one env var, because the key
			// is sectioned: `Content:RdbDir` is not a legal environment-variable name (the provider spells it
			// `Content__RdbDir`), so a raw GetEnvironmentVariable would find nothing and this would skip forever.
			var rdbDir = FaolanCommandLine.Build().ContentRdbDir;
			if (string.IsNullOrEmpty(rdbDir) || !File.Exists(Path.Combine(rdbDir, "le.idx")))
				return; // client RDB unavailable (CI) - skip

			using var rdb = new RdbReader(rdbDir);
			Assert.True(rdb.TryGet(RdbCollisionMesh.ResourceType, 4010, out var e));
			var body = rdb.ReadDecompressed(e);
			Assert.True(RdbCollisionMesh.TryParse(body, out var mesh));
			Assert.Equal(292158, mesh.TriangleCount);
		}

		[Fact]
		public void Segment_Beside_The_Wall_Is_Clear()
		{
			RdbCollisionMesh.TryParse(Wall(), out var mesh);
			Assert.False(mesh!.SegmentBlocked(new Vector3(0, 5, 50), new Vector3(20, 5, 50))); // Z=50 misses the quad
			Assert.False(mesh.SegmentBlocked(new Vector3(0, 50, 5), new Vector3(20, 50, 5))); // Y=50 above the quad
		}

		[Fact]
		public void Segment_That_Stops_Before_The_Wall_Is_Clear()
		{
			RdbCollisionMesh.TryParse(Wall(), out var mesh);
			// Both endpoints on the near side of X=10 - the wall is beyond the segment, so it must not block.
			Assert.False(mesh!.SegmentBlocked(new Vector3(0, 5, 5), new Vector3(9, 5, 5)));
		}

		[Fact]
		public void Segment_Through_The_Wall_Is_Blocked()
		{
			RdbCollisionMesh.TryParse(Wall(), out var mesh);
			Assert.True(mesh!.SegmentBlocked(new Vector3(0, 5, 5), new Vector3(20, 5, 5))); // crosses X=10 inside the quad
		}

		[Fact]
		public void Skips_A_Spurious_Magic_And_Still_Parses_The_Real_Mesh()
		{
			// A stray nxs\x01MESH in junk bytes (bad counts) must be skipped without derailing the real actor after it.
			var junk = new List<byte>();
			junk.AddRange([0x4E, 0x58, 0x53, 0x01, 0x4D, 0x45, 0x53, 0x48]);
			junk.AddRange(new byte[4]); // truncated - no valid nVerts/nTris reachable
			junk.AddRange(Wall());
			Assert.True(RdbCollisionMesh.TryParse(junk.ToArray(), out var mesh));
			Assert.Equal(2, mesh.TriangleCount);
		}

		[Fact]
		public void A_Scene_Places_Its_Mesh_By_The_Actor_And_Shape_Poses()
		{
			// The wall quad at X=10 in its own frame; the shape moves it 200 along X, the actor 100 along Z and a
			// quarter-turn about Y, as the Mausoleum's one shape moves its room 250 units from the origin.
			Assert.True(RdbCollisionMesh.TryParse(Scene("Statels", Translation(200, 0, 0), YawQuarterTurn(0, 0, 100)), out var mesh));
			Assert.Equal(2, mesh.TriangleCount);

			// Shape first: the quad spans X=210, Y[0,10], Z[0,10]. The actor's turn takes (x, z) to (z, -x), then up 100 Z:
			// a wall at Z = 100 - 210 = -110, spanning X[0,10].
			Assert.False(mesh.SegmentBlocked(new Vector3(0, 5, 5), new Vector3(20, 5, 5)), "the unplaced wall must not block");
			Assert.True(mesh.SegmentBlocked(new Vector3(5, 5, -100), new Vector3(5, 5, -120)));
			Assert.False(mesh.SegmentBlocked(new Vector3(50, 5, -100), new Vector3(50, 5, -120)));
		}

		[Theory]
		[InlineData("BoundedAreas")]
		[InlineData("Rivers")]
		public void A_See_Through_Group_Adds_No_Geometry(string group)
		{
			Assert.False(RdbCollisionMesh.TryParse(Scene(group, Translation(0, 0, 0), Translation(0, 0, 0)), out _));
		}

		// Row-major [R | t; 0 0 0 1], as the stream stores a pose.
		private static float[] Translation(float x, float y, float z)
		{
			return [1, 0, 0, x, 0, 1, 0, y, 0, 0, 1, z, 0, 0, 0, 1];
		}

		// A quarter-turn about Y taking (x, z) to (z, -x), then the translation.
		private static float[] YawQuarterTurn(float x, float y, float z)
		{
			return [0, 0, 1, x, 0, 1, 0, y, -1, 0, 0, z, 0, 0, 0, 1];
		}

		// An NxuStream with the wall quad as mesh "m1", instanced by one shape inside one actor of the given group.
		private static byte[] Scene(string group, float[] shapePose, float[] actorPose)
		{
			var mesh = Chunk(RdbCollisionMesh.TriangleMeshChunk, [..Str("m1"), ..new byte[8], ..Wall()]);
			var common = Chunk(RdbCollisionMesh.ShapeChunk, [..Str(""), ..new byte[4], ..Pose(shapePose)]);
			var shape = Chunk(RdbCollisionMesh.MeshShapeChunk, [..Str("m1"), ..common]);
			var actor = Chunk(RdbCollisionMesh.ActorChunk, [..Str("a0"), ..new byte[8], ..Str(group), ..Pose(actorPose), ..shape]);
			return [.."NXUSTREAM"u8, ..mesh, ..actor];
		}

		private static byte[] Chunk(uint type, byte[] payload)
		{
			return [..BitConverter.GetBytes(0x00ABCDEFu), ..BitConverter.GetBytes(type), ..BitConverter.GetBytes((uint)payload.Length), ..BitConverter.GetBytes(0x01234567u), ..payload];
		}

		private static byte[] Str(string value)
		{
			var bytes = System.Text.Encoding.ASCII.GetBytes(value);
			return value.Length == 0 ? BitConverter.GetBytes(0u) : [..BitConverter.GetBytes((uint)bytes.Length), ..bytes, 0];
		}

		private static byte[] Pose(float[] m)
		{
			var b = new List<byte>();
			foreach (var f in m)
				b.AddRange(BitConverter.GetBytes(f));
			return b.ToArray();
		}

		// One cooked-mesh actor: [nxs\x01MESH][20 header bytes][u32 nVerts][u32 nTris][verts vec3 f32][tris u8 (nVerts<=256)].
		internal static byte[] Actor(Vector3[] verts, (int, int, int)[] tris)
		{
			var b = new List<byte>();
			b.AddRange([0x4E, 0x58, 0x53, 0x01, 0x4D, 0x45, 0x53, 0x48]); // Nxs\x01 + mesh
			b.AddRange(new byte[20]); // ver/flags/3 header words (unused by us)
			b.AddRange(BitConverter.GetBytes((uint)verts.Length));
			b.AddRange(BitConverter.GetBytes((uint)tris.Length));
			foreach (var v in verts)
			{
				b.AddRange(BitConverter.GetBytes(v.X));
				b.AddRange(BitConverter.GetBytes(v.Y));
				b.AddRange(BitConverter.GetBytes(v.Z));
			}

			foreach (var (i, j, k) in tris)
			{
				b.Add((byte)i);
				b.Add((byte)j);
				b.Add((byte)k);
			}

			return b.ToArray();
		}

		// A vertical wall quad at X=10, spanning Y[0,10] Z[0,10], as two triangles.
		private static byte[] Wall()
		{
			var verts = new[] { new Vector3(10, 0, 0), new Vector3(10, 10, 0), new Vector3(10, 0, 10), new Vector3(10, 10, 10) };
			return Actor(verts, [(0, 1, 2), (1, 3, 2)]);
		}
	}
}
