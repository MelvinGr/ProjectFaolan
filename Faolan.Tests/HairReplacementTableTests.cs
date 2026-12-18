using System;
using System.Buffers.Binary;
using System.Linq;
using Faolan.Core.Rdb.Assets;
using Xunit;

namespace Faolan.Tests
{
	// What a head item does to the hair under it: HairReplacementTable over records shaped like the client's 1000080:0
	// and 1000081:0. The default rows are the client's own (type -> hair); the replacement rows are three of its type-3
	// rows (worn hair -> cropped hair, or 0 to remove).
	public class HairReplacementTableTests
	{
		private static readonly HairReplacementTable Table = HairReplacementTable.Parse(
			Record(2, [6, 208255], [5, 0], [7, 0], [4, 0xFFFFFFFF], [1, 0], [2, 208255], [3, 0], [0, 0xFFFFFFFF]),
			Record(3, [3, 3394702, 208252], [3, 566206, 0], [0, 566209, 208255]));

		private static byte[] Record(int width, params uint[][] rows)
		{
			var b = new byte[16 + rows.Length * width * 4];
			BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(12), (uint)rows.Length);
			foreach (var (row, r) in rows.Select((row, r) => (row, r)))
			{
				for (var k = 0; k < width; k++)
					BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(16 + (r * width + k) * 4), row[k]);
			}

			return b;
		}

		[Fact]
		public void ReplacementWinsOverTheTypeDefault()
		{
			Assert.Equal(208252u, Table.Resolve(3, 3394702)); // a cap crops this hairstyle
			Assert.Null(Table.Resolve(3, 566206)); // and removes this one outright
			Assert.Equal(208255u, Table.Resolve(0, 566209)); // a keep-by-default type can still swap one style
		}

		[Fact]
		public void UnlistedHair_TakesItsTypeDefault()
		{
			Assert.Null(Table.Resolve(1, 3394702)); // bandanas (the Violet Headgear) remove the hair
			Assert.Null(Table.Resolve(3, 12345)); // most caps and helms too
			Assert.Equal(12345u, Table.Resolve(4, 12345)); // the Mask of Acheron's type keeps it
			Assert.Equal(208255u, Table.Resolve(2, 12345)); // a type whose default is itself a hair
		}

		[Fact]
		public void UnknownType_KeepsTheHair()
		{
			Assert.Equal(12345u, Table.Resolve(40, 12345));
		}
	}
}
