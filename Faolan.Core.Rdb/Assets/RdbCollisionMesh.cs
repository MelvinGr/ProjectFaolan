using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Text;
using Faolan.Core.Extensions;

namespace Faolan.Core.Rdb.Assets
{
	/// <summary>
	///     The per-playfield collision geometry (RDB type 1000012, <c>NXUSTREAM</c>: NovodeX/Ageia PhysX cooked
	///     triangle meshes) decoded into world-space triangles for server-side line-of-sight against the buildings and
	///     walls the terrain heightmap cannot represent.
	/// </summary>
	/// <remarks>
	///     <para>
	///         The stream is PhysX's NxuStream binary scene dump: a tree of chunks, each
	///         <c>[u32 0x00ABCDEF][u32 type][u32 size][u32 0x01234567][size bytes]</c>, where a chunk's payload holds its
	///         own fields and then its child chunks. Strings are <c>[u32 length][bytes]</c> plus a NUL terminator when the
	///         length is non-zero. Four chunk types place the geometry:
	///     </para>
	///     <list type="bullet">
	///         <item><see cref="TriangleMeshChunk" /> (9): a cooked mesh, named by its first string (<c>"4ed39%0x1.000000p+0"</c>:
	///         a mesh id and its scale, already applied), wrapping one <c>NXS\x01MESH</c> blob
	///         <c>[NXS\x01][MESH][u32 ver][u32 flags][f32][u32][u32][u32 nVerts][u32 nTris][nVerts * vec3 f32][nTris * 3
	///         index]</c> and an Ice/RTree BVH, which is skipped in favour of the spatial grid built here. Index width
	///         follows the vertex count: one byte up to 256 vertices, then two, then four.</item>
	///         <item><see cref="ActorChunk" /> (0x2A): name, 8 bytes, group string, then the global pose.</item>
	///         <item><see cref="MeshShapeChunk" /> (0x27), inside an actor: the mesh's name, then a
	///         <see cref="ShapeChunk" /> (0x20) child holding name, 4 bytes, then the shape's local pose.</item>
	///     </list>
	///     <para>
	///         A pose is a row-major 4x4 <c>[R | t; 0 0 0 1]</c>, and a vertex lands at <c>actor * (shape * v)</c>.
	///         The meshes are in their own local frames and one mesh is instanced by many shapes (Tortage beach 4010:
	///         666 meshes, 1,333 shapes). The Mausoleum (4565) is one shape at (251.4, 4.5, 213.8): without its pose the
	///         room sits around the origin, 250 units from the dungeon. Across all 192 locally readable streams every
	///         actor pose and all but 7 of 196,037 shape poses are rigid. Read row-major, 25-28% of the large flat prop
	///         triangles on Tortage (4010, 4020) lie within 0.25 of the client's own surface heightmap (1066611, which
	///         has the props baked in); read transposed, 11-12% do.
	///     </para>
	///     <para>
	///         Actors in the <c>BoundedAreas</c> group (invisible movement blockers) and <c>Rivers</c> (water surfaces)
	///         are left out: neither hides what is behind it. A stream with no shape chunks is read as bare meshes in
	///         world space.
	///     </para>
	/// </remarks>
	public sealed class RdbCollisionMesh
	{
		public const uint ResourceType = 1000012;

		/// <summary>NxuStream chunk type of a cooked triangle mesh.</summary>
		public const uint TriangleMeshChunk = 9;

		/// <summary>NxuStream chunk type of a shape's common descriptor, which carries its local pose.</summary>
		public const uint ShapeChunk = 0x20;

		/// <summary>NxuStream chunk type of a triangle-mesh shape: the mesh it instances, plus its <see cref="ShapeChunk" />.</summary>
		public const uint MeshShapeChunk = 0x27;

		/// <summary>NxuStream chunk type of an actor: its group and global pose, around its shapes.</summary>
		public const uint ActorChunk = 0x2A;

		private const uint ChunkMagic = 0x00ABCDEF;
		private const uint ChunkMagic2 = 0x01234567;
		private const int ChunkHeader = 16;
		private const int PoseBytes = 16 * sizeof(float);
		// World units per spatial-grid cell in X/Z. Fine enough that the path planner's half-unit steps (NavGrid) each test
		// a town cell's handful of triangles rather than a 16u cell's thousands; a long sightline pays more lookups instead.
		private const float CellSize = 4f;

		/// <summary>Actor groups whose geometry does not hide what is behind it.</summary>
		private static readonly HashSet<string> SeeThroughGroups = ["BoundedAreas", "Rivers"];

		private static readonly byte[] MeshMagic = [0x4E, 0x58, 0x53, 0x01, 0x4D, 0x45, 0x53, 0x48]; // NXS\x01 + MESH
		private readonly Dictionary<long, List<int>> _grid; // Packed (cellX, cellZ) to the triangles overlapping it.

		private readonly float[] _verts; // flat x,y,z
		private readonly int[] _tris; // flat vertex indices (3 per triangle)

		public int TriangleCount => _tris.Length / 3;

		// Per triangle its bounding box, min x/y/z then max x/y/z: a segment that misses the box skips the exact test.
		private readonly float[] _bounds;

		private RdbCollisionMesh(float[] verts, int[] tris, Dictionary<long, List<int>> grid)
		{
			_verts = verts;
			_tris = tris;
			_grid = grid;
			_bounds = new float[tris.Length / 3 * 6];
			for (var t = 0; t < tris.Length / 3; t++)
			{
				var (aX, aY, aZ) = V(verts, tris[t * 3]);
				var (bX, bY, bZ) = V(verts, tris[t * 3 + 1]);
				var (cX, cY, cZ) = V(verts, tris[t * 3 + 2]);
				_bounds[t * 6] = MathF.Min(aX, MathF.Min(bX, cX));
				_bounds[t * 6 + 1] = MathF.Min(aY, MathF.Min(bY, cY));
				_bounds[t * 6 + 2] = MathF.Min(aZ, MathF.Min(bZ, cZ));
				_bounds[t * 6 + 3] = MathF.Max(aX, MathF.Max(bX, cX));
				_bounds[t * 6 + 4] = MathF.Max(aY, MathF.Max(bY, cY));
				_bounds[t * 6 + 5] = MathF.Max(aZ, MathF.Max(bZ, cZ));
			}
		}

		/// <summary>
		///     Whether collision geometry blocks the straight segment from <paramref name="a" /> to
		///     <paramref name="b" />, such as an NPC's eye to a player. Only the triangles in the grid cells the
		///     segment's X/Z footprint touches are tested.
		/// </summary>
		public bool SegmentBlocked(Vector3 a, Vector3 b)
		{
			var minGx = Cell(MathF.Min(a.X, b.X));
			var maxGx = Cell(MathF.Max(a.X, b.X));
			var minGz = Cell(MathF.Min(a.Z, b.Z));
			var maxGz = Cell(MathF.Max(a.Z, b.Z));

			var minX = MathF.Min(a.X, b.X);
			var maxX = MathF.Max(a.X, b.X);
			var minY = MathF.Min(a.Y, b.Y);
			var maxY = MathF.Max(a.Y, b.Y);
			var minZ = MathF.Min(a.Z, b.Z);
			var maxZ = MathF.Max(a.Z, b.Z);
			var dir = b - a;
			// A triangle overlapping several cells is listed in each, so only a segment spanning cells can meet one twice;
			// the path planner's half-unit steps almost never do, and skip the set it would otherwise allocate per call.
			var seen = minGx == maxGx && minGz == maxGz
				? null
				: new HashSet<int>();
			for (var gx = minGx; gx <= maxGx; gx++)
			for (var gz = minGz; gz <= maxGz; gz++)
			{
				if (!_grid.TryGetValue(Key(gx, gz), out var list))
					continue;

				foreach (var t in list)
				{
					// The box test first: a town cell holds thousands of triangles, and a short step overlaps few of them.
					var box = t * 6;
					if (_bounds[box] > maxX || _bounds[box + 3] < minX || _bounds[box + 1] > maxY || _bounds[box + 4] < minY
					    || _bounds[box + 2] > maxZ || _bounds[box + 5] < minZ)
						continue;

					if (seen != null && !seen.Add(t))
						continue;

					var (aX, aY, aZ) = V(_verts, _tris[t * 3]);
					var (bX, bY, bZ) = V(_verts, _tris[t * 3 + 1]);
					var (cX, cY, cZ) = V(_verts, _tris[t * 3 + 2]);
					if (SegmentHitsTriangle(a, dir, new Vector3(aX, aY, aZ), new Vector3(bX, bY, bZ), new Vector3(cX, cY, cZ)))
						return true;
				}
			}

			return false;
		}

		/// <summary>
		///     The highest floor at (<paramref name="x" />, <paramref name="z" />) between <paramref name="minY" /> and
		///     <paramref name="maxY" />: the top of a collision triangle under the point that is flat enough to stand on,
		///     such as a bridge deck, a jetty or a floor. Null when there is none in that band.
		/// </summary>
		/// <remarks>
		///     A triangle counts as a floor when its normal is within about 53 degrees of vertical
		///     (<see cref="FloorMinNormalY" />), so a wall under the point never does. A caller asking only whether
		///     anything solid is there passes a smaller <paramref name="minNormalY" />.
		/// </remarks>
		public float? FloorAt(float x, float z, float minY, float maxY, float minNormalY = FloorMinNormalY)
		{
			if (!_grid.TryGetValue(Key(Cell(x), Cell(z)), out var list))
				return null;

			float? best = null;
			foreach (var t in list)
			{
				var box = t * 6;
				if (_bounds[box] > x || _bounds[box + 3] < x || _bounds[box + 2] > z || _bounds[box + 5] < z
				    || _bounds[box + 1] > maxY || _bounds[box + 4] < minY)
					continue;

				var (aX, aY, aZ) = V(_verts, _tris[t * 3]);
				var (bX, bY, bZ) = V(_verts, _tris[t * 3 + 1]);
				var (cX, cY, cZ) = V(_verts, _tris[t * 3 + 2]);
				var normal = Vector3.Cross(new Vector3(bX - aX, bY - aY, bZ - aZ), new Vector3(cX - aX, cY - aY, cZ - aZ));
				var length = normal.Length();
				if (length < 1e-6f || MathF.Abs(normal.Y) / length < minNormalY)
					continue;

				// The point's barycentric coordinates in the X/Z projection, then the plane's height there.
				var det = (bZ - cZ) * (aX - cX) + (cX - bX) * (aZ - cZ);
				if (MathF.Abs(det) < 1e-9f)
					continue;

				var l1 = ((bZ - cZ) * (x - cX) + (cX - bX) * (z - cZ)) / det;
				var l2 = ((cZ - aZ) * (x - cX) + (aX - cX) * (z - cZ)) / det;
				var l3 = 1f - l1 - l2;
				if (l1 < -1e-4f || l2 < -1e-4f || l3 < -1e-4f)
					continue;

				var y = l1 * aY + l2 * bY + l3 * cY;
				if (y >= minY && y <= maxY && (best == null || y > best))
					best = y;
			}

			return best;
		}

		/// <summary>The least vertical component of a unit normal for a triangle to be a floor: about 53 degrees of slope.</summary>
		public const float FloorMinNormalY = 0.6f;

		/// <summary>
		///     Parses an NXUSTREAM (type 1000012) body into world triangles plus a 2D X/Z grid index.
		/// </summary>
		/// <returns>False only on an empty or unreadable stream, which is a map with no collision.</returns>
		public static bool TryParse(ReadOnlySpan<byte> body, [NotNullWhen(true)] out RdbCollisionMesh? mesh)
		{
			mesh = null;
			var verts = new List<float>();
			var tris = new List<int>();

			if (!TryPlaceScene(body, verts, tris))
				ReadBareMeshes(body, 0, body.Length, verts, tris);

			if (tris.Count == 0)
				return false;

			var vertArr = verts.ToArray();
			var triArr = tris.ToArray();
			mesh = new RdbCollisionMesh(vertArr, triArr, BuildGrid(vertArr, triArr));
			return true;
		}

		/// <summary>
		///     Places every triangle-mesh shape of an NxuStream scene into world space. False when the stream has no
		///     shapes at all, which leaves it to <see cref="ReadBareMeshes" />.
		/// </summary>
		private static bool TryPlaceScene(ReadOnlySpan<byte> body, List<float> verts, List<int> tris)
		{
			var chunks = ReadChunks(body);
			var meshes = new Dictionary<string, Chunk>();
			var shapeBase = new Dictionary<Chunk, Chunk>();
			foreach (var c in chunks)
			{
				if (c.Type == TriangleMeshChunk && TryReadString(body, c.Body, c.End, out var name, out _))
					meshes.TryAdd(name, c);
				else if (c.Type == ShapeChunk && c.Parent is { Type: MeshShapeChunk } owner)
					shapeBase.TryAdd(owner, c);
			}

			var anyShape = false;
			var local = new Dictionary<Chunk, (float[] Verts, int[] Tris)?>();
			foreach (var shape in chunks)
			{
				if (shape.Type != MeshShapeChunk)
					continue;

				anyShape = true;
				if (!TryReadString(body, shape.Body, shape.End, out var meshName, out _)
				    || !meshes.TryGetValue(meshName, out var meshChunk)
				    || !shapeBase.TryGetValue(shape, out var common)
				    || !TryReadString(body, common.Body, common.End, out _, out var poseAt)
				    || !TryReadPose(body, poseAt + 4, common.End, out var shapePose))
					continue;

				var actorPose = Matrix4x4.Identity;
				var actor = shape.Parent;
				while (actor != null && actor.Type != ActorChunk)
					actor = actor.Parent;
				if (actor != null)
				{
					if (!TryReadString(body, actor.Body, actor.End, out _, out var groupAt)
					    || !TryReadString(body, groupAt + 8, actor.End, out var group, out var actorPoseAt)
					    || !TryReadPose(body, actorPoseAt, actor.End, out actorPose))
						continue;
					if (SeeThroughGroups.Contains(group))
						continue;
				}

				if (!local.TryGetValue(meshChunk, out var geometry))
				{
					var v = new List<float>();
					var t = new List<int>();
					ReadBareMeshes(body, meshChunk.Body, meshChunk.End, v, t);
					local[meshChunk] = geometry = t.Count > 0 ? (v.ToArray(), t.ToArray()) : null;
				}

				if (geometry is not { } placed)
					continue;

				var (localVerts, localTris) = placed;

				var world = shapePose * actorPose;
				var baseVert = verts.Count / 3;
				for (var i = 0; i < localVerts.Length; i += 3)
				{
					var p = Vector3.Transform(new Vector3(localVerts[i], localVerts[i + 1], localVerts[i + 2]), world);
					verts.Add(p.X);
					verts.Add(p.Y);
					verts.Add(p.Z);
				}

				foreach (var index in localTris)
					tris.Add(baseVert + index);
			}

			return anyShape;
		}

		/// <summary>Every chunk header in the stream, in order, each with the innermost chunk enclosing it.</summary>
		private static List<Chunk> ReadChunks(ReadOnlySpan<byte> body)
		{
			Span<byte> magic = stackalloc byte[4];
			magic.WriteU32Le(0, ChunkMagic);
			var chunks = new List<Chunk>();
			var open = new Stack<Chunk>();
			for (var at = IndexOf(body, magic, 0); at >= 0; at = IndexOf(body, magic, at + 1))
			{
				if (at + ChunkHeader > body.Length || body.ReadU32Le(at + 12) != ChunkMagic2)
					continue;

				var end = (long)at + ChunkHeader + body.ReadU32Le(at + 8);
				if (end > body.Length)
					continue;

				while (open.Count > 0 && open.Peek().End <= at)
					open.Pop();

				var chunk = new Chunk(at, body.ReadU32Le(at + 4), (int)end, open.Count > 0 ? open.Peek() : null);
				chunks.Add(chunk);
				open.Push(chunk);
			}

			return chunks;
		}

		/// <summary>An NxuStream string: <c>[u32 length][bytes]</c>, plus a NUL when the length is non-zero.</summary>
		private static bool TryReadString(ReadOnlySpan<byte> body, int at, int end, out string value, out int next)
		{
			value = "";
			next = at;
			if (at < 0 || at + 4 > end)
				return false;

			var length = body.ReadU32Le(at);
			var after = (long)at + 4 + length + (length > 0 ? 1 : 0);
			if (after > end)
				return false;

			value = Encoding.ASCII.GetString(body.Slice(at + 4, (int)length));
			next = (int)after;
			return true;
		}

		/// <summary>
		///     A stored pose, row-major <c>[R | t; 0 0 0 1]</c>, as a <see cref="Matrix4x4" /> for
		///     <see cref="Vector3.Transform(Vector3, Matrix4x4)" /> (row vectors, so the stored matrix transposed).
		/// </summary>
		private static bool TryReadPose(ReadOnlySpan<byte> body, int at, int end, out Matrix4x4 pose)
		{
			pose = Matrix4x4.Identity;
			if (at < 0 || at + PoseBytes > end)
				return false;

			Span<float> f = stackalloc float[16];
			for (var i = 0; i < 16; i++)
				f[i] = body.ReadF32Le(at + i * 4);
			if (MathF.Abs(f[12]) > 1e-3f || MathF.Abs(f[13]) > 1e-3f || MathF.Abs(f[14]) > 1e-3f || MathF.Abs(f[15] - 1) > 1e-3f)
				return false;

			pose = new Matrix4x4(f[0], f[4], f[8], 0, f[1], f[5], f[9], 0, f[2], f[6], f[10], 0, f[3], f[7], f[11], 1);
			return true;
		}

		/// <summary>Every <c>NXS\x01MESH</c> blob between <paramref name="from" /> and <paramref name="to" />, untransformed.</summary>
		private static void ReadBareMeshes(ReadOnlySpan<byte> body, int from, int to, List<float> verts, List<int> tris)
		{
			var span = body[..to];
			var pos = from;
			while (true)
			{
				var at = IndexOf(span, MeshMagic, pos);
				if (at < 0)
					break;

				pos = at + MeshMagic.Length;
				TryReadMesh(span, at, verts, tris); // A spurious magic inside the BVH bytes fails; the next real header still parses.
			}
		}

		private static Dictionary<long, List<int>> BuildGrid(float[] verts, int[] tris)
		{
			var grid = new Dictionary<long, List<int>>();
			for (var t = 0; t < tris.Length / 3; t++)
			{
				var (aX, _, aZ) = V(verts, tris[t * 3]);
				var (bX, _, bZ) = V(verts, tris[t * 3 + 1]);
				var (cX, _, cZ) = V(verts, tris[t * 3 + 2]);
				var minGx = Cell(MathF.Min(aX, MathF.Min(bX, cX)));
				var maxGx = Cell(MathF.Max(aX, MathF.Max(bX, cX)));
				var minGz = Cell(MathF.Min(aZ, MathF.Min(bZ, cZ)));
				var maxGz = Cell(MathF.Max(aZ, MathF.Max(bZ, cZ)));
				for (var gx = minGx; gx <= maxGx; gx++)
				for (var gz = minGz; gz <= maxGz; gz++)
				{
					var key = Key(gx, gz);
					if (!grid.TryGetValue(key, out var list))
						grid[key] = list = [];
					list.Add(t);
				}
			}

			return grid;
		}

		private static int Cell(float world)
		{
			return (int)MathF.Floor(world / CellSize);
		}

		private static int IndexOf(ReadOnlySpan<byte> haystack, ReadOnlySpan<byte> needle, int start)
		{
			if (start < 0)
				start = 0;
			var idx = haystack[start..].IndexOf(needle);
			return idx < 0
				? -1
				: start + idx;
		}

		private static long Key(int gx, int gz)
		{
			return ((long)gx << 32) ^ (uint)gz;
		}

		/// <summary>
		///     Möller-Trumbore intersection, clamped to the segment: 0 &lt;= t &lt;= 1 along <paramref name="dir" />,
		///     which is b - a.
		/// </summary>
		private static bool SegmentHitsTriangle(Vector3 origin, Vector3 dir, Vector3 v0, Vector3 v1, Vector3 v2)
		{
			const float eps = 1e-6f;
			var edge1 = v1 - v0;
			var edge2 = v2 - v0;
			var pvec = Vector3.Cross(dir, edge2);
			var det = Vector3.Dot(edge1, pvec);
			if (det is > -eps and < eps)
				return false; // parallel

			var inv = 1f / det;
			var tvec = origin - v0;
			var u = Vector3.Dot(tvec, pvec) * inv;
			if (u is < 0f or > 1f)
				return false;

			var qvec = Vector3.Cross(tvec, edge1);
			var v = Vector3.Dot(dir, qvec) * inv;
			if (v < 0f || u + v > 1f)
				return false;

			var t = Vector3.Dot(edge2, qvec) * inv;
			return t is >= 0f and <= 1f; // within the segment
		}

		private static bool TryReadMesh(ReadOnlySpan<byte> body, int magicAt, List<float> verts, List<int> tris)
		{
			// nVerts / nTris sit 28 / 32 bytes past the NXS magic (ver, flags, and three header words in between).
			var vCountOff = magicAt + 28;
			if (vCountOff + 8 > body.Length)
				return false;

			var nVerts = (int)body.ReadU32Le(vCountOff);
			var nTris = (int)body.ReadU32Le(vCountOff + 4);
			if (nVerts <= 0 || nTris <= 0 || nVerts > 5_000_000 || nTris > 10_000_000)
				return false;

			var vStart = vCountOff + 8;
			var vBytes = (long)nVerts * 12;
			if (vStart + vBytes > body.Length)
				return false;

			var baseVert = verts.Count / 3;
			var vSpan = body.Slice(vStart, (int)vBytes);
			for (var i = 0; i < nVerts * 3; i++)
				verts.Add(vSpan.ReadF32Le(i * 4));

			// Index width = the smallest that indexes nVerts (matches the PhysX cooker).
			var width = nVerts <= 256
				? 1
				: nVerts <= 65536
					? 2
					: 4;
			var tStart = (int)(vStart + vBytes);
			var tBytes = (long)nTris * 3 * width;
			if (tStart + tBytes > body.Length)
			{
				verts.RemoveRange(baseVert * 3, nVerts * 3); // roll back the verts we added for this bad mesh
				return false;
			}

			for (var i = 0; i < nTris * 3; i++)
			{
				var o = tStart + i * width;
				var idx = width switch
				{
					1 => body[o],
					2 => body.ReadU16Le(o),
					_ => (int)body.ReadU32Le(o)
				};

				if (idx >= nVerts)
				{
					// wrong width guess for this mesh - roll back and skip it
					verts.RemoveRange(baseVert * 3, nVerts * 3);
					tris.RemoveRange(tris.Count - i, i);
					return false;
				}

				tris.Add(baseVert + idx);
			}

			return true;
		}

		private static (float X, float Y, float Z) V(float[] verts, int i)
		{
			return (verts[i * 3], verts[i * 3 + 1], verts[i * 3 + 2]);
		}

		/// <summary>One chunk header: a class, so the tree's nodes key dictionaries by identity.</summary>
		private sealed class Chunk(int offset, uint type, int end, Chunk? parent)
		{
			public uint Type => type;
			public int End => end;
			public Chunk? Parent => parent;
			public int Body => offset + ChunkHeader;
		}
	}
}
