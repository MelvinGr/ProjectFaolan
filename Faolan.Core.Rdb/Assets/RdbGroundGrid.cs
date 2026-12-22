using System;
using System.Diagnostics.CodeAnalysis;
using Faolan.Core.Extensions;

namespace Faolan.Core.Rdb.Assets
{
	/// <summary>
	///     The GHM1 ground height grid (RDB type 1066604, keyed by tilemap id): the bare terrain, with no props on it.
	/// </summary>
	/// <remarks>
	///     <para>
	///         The decompressed body is <c>"GHM1"[u32 nx][u32 nz][f32 scale]</c> followed by nx x nz little-endian u16
	///         samples, row = z, column = x. Sample (c, r) sits at world (c, r) x tilemapWidth / (nx - 1), so the grid
	///         spans the tilemap corner to corner (Kheshatta: 1537 x 1537 over 1536 m).
	///     </para>
	///     <para>
	///         Height is <c>u16 x scale / 256</c>. The header float is the scale: 3.0 on the 1536 m tilemaps (3030,
	///         4040) and 1.0 on Acheronian Ruins (4025, 512 m). Scored with no fitted parameter against the imported NPC
	///         spawns, the median error is 0.02 m on 3030, 0.04 m on 4040 (spawns of 4010/4020) and 0.05 m on 4025. A
	///         free least-squares fit lands on the same line (3030: 0.011715 per unit against 3/256 = 0.011719; 4025:
	///         0.003901 against 1/256 = 0.003906), with offsets under 0.7 m.
	///     </para>
	///     <para>
	///         It stands in for the 1066611 heightmap on a playfield that ships none: Acheronian Ruins has a collision
	///         mesh and this grid, but no 1066611 under its own id or its tilemap's. <see cref="TryToHeightmapBody" />
	///         re-encodes it in the 1066611 layout so <see cref="RdbHeightmap" /> and the terrain file take it as they
	///         are.
	///     </para>
	/// </remarks>
	public static class RdbGroundGrid
	{
		public const uint ResourceType = 1066604;

		private const uint Magic = 0x314D4847; // "GHM1" read as a little-endian u32

		private const int HeaderSize = 16;

		/// <summary>
		///     Re-encodes a decompressed GHM1 body as a 1066611 heightmap body: <c>[u32 1][u32 W][u32 H]</c> and W x H
		///     little-endian float32 heights, with W = nx - 1 and H = nz - 1.
		/// </summary>
		/// <remarks>
		///     The last column and row are dropped so that <see cref="RdbHeightmap" />'s cell size, tilemapWidth / W,
		///     equals the grid's sample spacing, tilemapWidth / (nx - 1): cell i is then sample i. The dropped samples
		///     are the far edge of the tilemap.
		/// </remarks>
		/// <returns>False when the body is not a well-formed GHM1 grid.</returns>
		public static bool TryToHeightmapBody(ReadOnlySpan<byte> ghm, [NotNullWhen(true)] out byte[]? heightmapBody)
		{
			heightmapBody = null;
			if (ghm.Length < HeaderSize || ghm.ReadU32Le(0) != Magic)
				return false;

			var nx = (int)ghm.ReadU32Le(4);
			var nz = (int)ghm.ReadU32Le(8);
			var scale = ghm.ReadF32Le(12);
			if (nx < 2 || nz < 2 || (long)nx * nz > 64_000_000 || !float.IsFinite(scale) || scale <= 0f)
				return false;

			// The body can run a few bytes past the samples (4025: 8), so only a short one is refused.
			if (HeaderSize + (long)nx * nz * 2 > ghm.Length)
				return false;

			int width = nx - 1, height = nz - 1;
			var body = new byte[12 + width * height * 4];
			body.WriteU32Le(0, 1);
			body.WriteU32Le(4, (uint)width);
			body.WriteU32Le(8, (uint)height);
			var perUnit = scale / 256f;
			for (var r = 0; r < height; r++)
			for (var c = 0; c < width; c++)
			{
				var sample = ghm.ReadU16Le(HeaderSize + (r * nx + c) * 2);
				body.WriteF32Le(12 + (r * width + c) * 4, sample * perUnit);
			}

			heightmapBody = body;
			return true;
		}
	}
}
