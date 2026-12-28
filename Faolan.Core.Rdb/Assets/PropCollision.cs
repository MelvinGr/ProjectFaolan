using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Numerics;
using System.Text;
using Faolan.Core.Extensions;

namespace Faolan.Core.Rdb.Assets
{
	/// <summary>
	///     The collision of one placed object (RDB type 1000028, <c>CollisionMesh2</c>), and its placement into a map's own
	///     collision stream (<see cref="RdbCollisionMesh" />).
	/// </summary>
	/// <remarks>
	///     The record is a kd-tree over a plain triangle list, little-endian:
	///     <code>
	///     ["KDv2"][u32 nodes][nodes * 16 bytes][triangles * ([3 * vec3 f32][u32 surface])]
	///     </code>
	///     Only the triangles are read; the tree is an index over them. An object's <c>WorldObject.Kdtree</c> names its record.
	///     The two pirate ships and their gangplanks at the Uncharted Island (6823), scaled, turned and moved as their rows
	///     say, put a floor within 0.01 of every spot a captured pirate stood on them: 37 spots, a level 40 barbarian's
	///     capture, frames 110343 to 116000.
	/// </remarks>
	public static class PropCollision
	{
		public const uint ResourceType = 1000028;

		private const int HeaderBytes = 8, NodeBytes = 16, TriangleBytes = 40;
		private const uint ChunkMagic = 0x00ABCDEF, ChunkMagic2 = 0x01234567;

		/// <summary>Reads the record's triangles, three corners each, in the object's own frame.</summary>
		public static bool TryParse(ReadOnlySpan<byte> body, [NotNullWhen(true)] out Vector3[]? corners)
		{
			corners = null;
			if (body.Length < HeaderBytes || !body[..4].SequenceEqual("KDv2"u8))
				return false;

			var at = HeaderBytes + (long)NodeBytes * body.ReadU32Le(4);
			if (at >= body.Length || (body.Length - at) % TriangleBytes != 0)
				return false;

			var read = new List<Vector3>();
			for (var triangle = (int)at; triangle < body.Length; triangle += TriangleBytes)
			for (var corner = 0; corner < 3; corner++)
			{
				var o = triangle + corner * 12;
				read.Add(new Vector3(body.ReadF32Le(o), body.ReadF32Le(o + 4), body.ReadF32Le(o + 8)));
			}

			corners = read.ToArray();
			return true;
		}

		/// <summary>The corners as they stand in the world.</summary>
		public static Vector3[] Place(IReadOnlyList<Vector3> corners, float scale, Quaternion rotation, Vector3 position)
		{
			ArgumentNullException.ThrowIfNull(corners);
			var placed = new Vector3[corners.Count];
			for (var i = 0; i < placed.Length; i++)
				placed[i] = Vector3.Transform(corners[i] * scale, rotation) + position;
			return placed;
		}

		/// <summary>
		///     Adds world-space triangles to a map's collision stream, as one more mesh and one more shape of its scene.
		/// </summary>
		/// <param name="stream">The map's own stream; one without shapes would stop being read as bare meshes, so it is refused.</param>
		/// <param name="name">The mesh's name, unlike any other in the stream.</param>
		public static byte[] Append(byte[] stream, string name, IReadOnlyList<Vector3> corners)
		{
			ArgumentNullException.ThrowIfNull(stream);
			ArgumentNullException.ThrowIfNull(corners);
			if (!stream.AsSpan().StartsWith("NXUSTREAM"u8))
				throw new ArgumentException("not an NXUSTREAM scene", nameof(stream));

			var mesh = Payload(w =>
			{
				WriteName(w, name);
				w.Write(new byte[8]);
				w.Write([0x4E, 0x58, 0x53, 0x01, 0x4D, 0x45, 0x53, 0x48]); // NXS\x01 + MESH
				w.Write(new byte[20]);
				w.Write((uint)corners.Count);
				w.Write((uint)corners.Count / 3);
				foreach (var c in corners)
				{
					w.Write(c.X);
					w.Write(c.Y);
					w.Write(c.Z);
				}

				// The index width follows the vertex count, as RdbCollisionMesh reads it.
				for (var i = 0; i < corners.Count; i++)
				{
					if (corners.Count <= 256)
						w.Write((byte)i);
					else if (corners.Count <= 65536)
						w.Write((ushort)i);
					else
						w.Write(i);
				}
			});
			var pose = Payload(w =>
			{
				w.Write(0u); // no name
				w.Write(0u);
				for (var i = 0; i < 16; i++)
					w.Write(i % 5 == 0 ? 1f : 0f);
			});
			var shape = Payload(w =>
			{
				WriteName(w, name);
				WriteChunk(w, RdbCollisionMesh.ShapeChunk, pose);
			});
			return Payload(w =>
			{
				w.Write(stream);
				WriteChunk(w, RdbCollisionMesh.TriangleMeshChunk, mesh);
				WriteChunk(w, RdbCollisionMesh.MeshShapeChunk, shape);
			});
		}

		private static byte[] Payload(Action<BinaryWriter> write)
		{
			using var buffer = new MemoryStream();
			using (var writer = new BinaryWriter(buffer))
				write(writer);
			return buffer.ToArray();
		}

		private static void WriteName(BinaryWriter w, string name)
		{
			w.Write((uint)name.Length);
			w.Write(Encoding.ASCII.GetBytes(name));
			w.Write((byte)0);
		}

		private static void WriteChunk(BinaryWriter w, uint type, byte[] payload)
		{
			w.Write(ChunkMagic);
			w.Write(type);
			w.Write((uint)payload.Length);
			w.Write(ChunkMagic2);
			w.Write(payload);
		}
	}
}
