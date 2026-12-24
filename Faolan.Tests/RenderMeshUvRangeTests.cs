using System;
using System.IO;
using Faolan.Core.Rdb.Assets;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     The INF0 texture-coordinate range, read as the client's FUN_00e51b40 reads it: versions 1 to 3 start with the
	///     same four floats, any other version is skipped whole.
	/// </summary>
	public class RenderMeshUvRangeTests
	{
		[Theory]
		[InlineData(2u)]
		[InlineData(3u)]
		public void Versions1To3_ReadTheFourFloats(uint version)
		{
			var t = RenderMeshReader.ReadUvTransform(Inf0(version, 0.995f, 0.467f, 0.002f, 0.471f));
			Assert.Equal(0.995f, t.ScaleU);
			Assert.Equal(0.467f, t.ScaleV);
		}

		[Fact]
		public void ALaterVersion_IsSkippedForTheDefault()
		{
			Assert.Equal(new RenderMeshReader.UvTransform(0.5f, 0.5f, 0.5f, 0.5f), RenderMeshReader.ReadUvTransform(Inf0(4, 0.995f, 0.467f, 0.002f, 0.471f)));
		}

		[Fact]
		public void NoChunk_IsTheDefault()
		{
			Assert.Equal(new RenderMeshReader.UvTransform(0.5f, 0.5f, 0.5f, 0.5f), RenderMeshReader.ReadUvTransform(new byte[64]));
		}

		[Fact]
		public void ATruncatedChunk_Throws()
		{
			Assert.Throws<InvalidDataException>(() => RenderMeshReader.ReadUvTransform(Inf0(3, 1, 1, 0, 0).AsSpan(0, 20)));
		}

		[Fact]
		public void AZeroScale_Throws()
		{
			Assert.Throws<InvalidDataException>(() => RenderMeshReader.ReadUvTransform(Inf0(3, 0, 1, 0, 0)));
		}

		private static byte[] Inf0(uint version, float scaleU, float scaleV, float offsetU, float offsetV)
		{
			var ms = new MemoryStream();
			var w = new BinaryWriter(ms);
			w.Write("INF0"u8);
			w.Write(version);
			w.Write(24u);
			w.Write(scaleU);
			w.Write(scaleV);
			w.Write(offsetU);
			w.Write(offsetV);
			w.Write(0f);
			w.Write(0f);
			return ms.ToArray();
		}
	}
}
