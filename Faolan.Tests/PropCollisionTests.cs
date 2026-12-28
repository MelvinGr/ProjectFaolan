using System;
using System.IO;
using System.Numerics;
using System.Text;
using Faolan.Core.Rdb.Assets;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>Placed objects' collision (<see cref="PropCollision" />): read, placed, and added to a map's own stream.</summary>
	public class PropCollisionTests
	{
		private static readonly Vector3[] Deck = [new(-1, 0, -1), new(-1, 0, 1), new(1, 0, -1), new(1, 0, 1), new(1, 0, -1), new(-1, 0, 1)];

		[Fact]
		public void ARecord_ReadsItsTriangles_PastTheTree()
		{
			Assert.True(PropCollision.TryParse(Record(3, Deck), out var corners));
			Assert.Equal(Deck, corners);
			Assert.False(PropCollision.TryParse(Record(3, Deck).AsSpan(1), out _));
			Assert.False(PropCollision.TryParse(Record(3, Deck).AsSpan(..^1), out _));
		}

		[Theory]
		[InlineData(1)]
		[InlineData(60)] // past 256 corners the stream's index is two bytes wide
		public void APlacedDeck_IsAFloor_BesideTheMapsOwnGeometry(int copies)
		{
			var corners = new Vector3[Deck.Length * copies];
			for (var i = 0; i < corners.Length; i++)
				corners[i] = Deck[i % Deck.Length];
			var stream = PropCollision.Append("NXUSTREAM"u8.ToArray(), "ground", PropCollision.Place(Deck, 5, Quaternion.Identity, new Vector3(0, 1, 0)));
			var quarterTurn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);

			stream = PropCollision.Append(stream, "deck", PropCollision.Place(corners, 2, quarterTurn, new Vector3(100, 94, 50)));

			Assert.True(RdbCollisionMesh.TryParse(stream, out var mesh));
			Assert.Equal(2 + 2 * copies, mesh.TriangleCount);
			Assert.Equal(94f, mesh.FloorAt(101.5f, 48.5f, 90, 95)!.Value, 3);
			Assert.Null(mesh.FloorAt(103f, 50f, 90, 95));
			Assert.Equal(1f, mesh.FloorAt(4f, -4f, 0, 2)!.Value, 3);
		}

		private static byte[] Record(uint nodes, Vector3[] corners)
		{
			using var buffer = new MemoryStream();
			using var w = new BinaryWriter(buffer);
			w.Write(Encoding.ASCII.GetBytes("KDv2"));
			w.Write(nodes);
			w.Write(new byte[nodes * 16]);
			for (var i = 0; i < corners.Length; i++)
			{
				w.Write(corners[i].X);
				w.Write(corners[i].Y);
				w.Write(corners[i].Z);
				if (i % 3 == 2)
					w.Write(612u);
			}

			return buffer.ToArray();
		}
	}
}
