using System.IO;
using System.Text;
using Faolan.Importer.Captures;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>A dump that cannot be read must stop the import, never pass as a capture with nothing in it.</summary>
	public class TsharkDumpTests
	{
		[Theory]
		[InlineData("")]
		[InlineData("{ \"Packets\": [ { \"Frame\": 1 }, ")]
		public void AnIncompleteDump_Throws_NamingTheFile(string content)
		{
			var path = Path.GetTempFileName();
			try
			{
				File.WriteAllText(path, content);

				var error = Assert.Throws<InvalidDataException>(() => TsharkCaptureReader.Read(path));
				Assert.Contains(path, error.Message);
			}
			finally
			{
				File.Delete(path);
			}
		}

		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void ADumpWithNoPackets_ReadsAsEmpty_WithOrWithoutAByteOrderMark(bool byteOrderMark)
		{
			var path = Path.GetTempFileName();
			try
			{
				File.WriteAllText(path, "{ \"Packets\": [] }", new UTF8Encoding(byteOrderMark));

				Assert.Empty(TsharkCaptureReader.Read(path));
			}
			finally
			{
				File.Delete(path);
			}
		}
	}
}
