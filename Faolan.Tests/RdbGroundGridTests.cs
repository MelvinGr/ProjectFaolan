using System;
using Faolan.Core.Extensions;
using Faolan.Core.Rdb.Assets;
using Xunit;

namespace Faolan.Tests
{
	// The GHM1 ground grid (1066604) re-encoded as a 1066611 heightmap body. The height rule, u16 * scale / 256 with the
	// header float as the scale, is measured against the NPC spawns of 3030, 4040 and 4025 (RdbGroundGrid remarks);
	// these tests lock the re-encoding and the grid alignment it relies on.
	public class RdbGroundGridTests
	{
		[Fact]
		public void Height_Is_Sample_Times_Scale_Over_256_And_Cells_Line_Up_With_Samples()
		{
			// 5 x 4 samples over an 8-unit tilemap: spacing 8 / (5 - 1) = 2, sample (c, r) = r * 1000 + c * 256.
			var ghm = Build(5, 4, 3f, (c, r) => (ushort)(r * 1000 + c * 256), trailing: 8);
			Assert.True(RdbGroundGrid.TryToHeightmapBody(ghm, out var body));
			Assert.True(RdbHeightmap.TryParse(body, out var hm, 8f));

			Assert.Equal(4, hm.Width); // the far column and row are dropped
			Assert.Equal(3, hm.Height);
			Assert.Equal(2f, hm.CellSize); // = the sample spacing
			Assert.Equal(0f, hm.HeightAt(0, 0));
			Assert.Equal(3f, hm.HeightAt(2, 0)); // sample (1, 0) = 256 -> 256 * 3 / 256
			Assert.Equal((2000 + 3 * 256) * 3f / 256f, hm.HeightAt(6, 4)); // sample (3, 2)
			Assert.Null(hm.HeightAt(8, 0)); // the dropped far edge
		}

		[Theory]
		[InlineData("GHM2")]
		[InlineData("short")]
		[InlineData("zero-scale")]
		public void Rejects_Malformed_Bodies(string kind)
		{
			var ghm = kind switch
			{
				"GHM2" => Mutate(Build(3, 3, 1f, (_, _) => 1), b => b[3] = (byte)'2'),
				"short" => Build(3, 3, 1f, (_, _) => 1)[..^2],
				_ => Build(3, 3, 0f, (_, _) => 1)
			};
			Assert.False(RdbGroundGrid.TryToHeightmapBody(ghm, out _));
		}

		private static byte[] Build(int nx, int nz, float scale, Func<int, int, ushort> sample, int trailing = 0)
		{
			var b = new byte[16 + nx * nz * 2 + trailing];
			"GHM1"u8.CopyTo(b);
			b.WriteU32Le(4, (uint)nx);
			b.WriteU32Le(8, (uint)nz);
			b.WriteF32Le(12, scale);
			for (var r = 0; r < nz; r++)
			for (var c = 0; c < nx; c++)
				b.WriteU16Le(16 + (r * nx + c) * 2, sample(c, r));
			return b;
		}

		private static byte[] Mutate(byte[] b, Action<byte[]> change)
		{
			change(b);
			return b;
		}
	}
}
