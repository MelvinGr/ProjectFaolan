using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Enums;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Faolan.Tests
{
	// A signpost names where the road leads, so the importer's name fallback read it as a zone line. The client's own
	// teleport table (RDB 1000087) lists every teleport out of a map it covers, and retail spawns signposts as simple
	// dynels and zone lines as doors: the one exit from the City of Tortage (4020) to the Acheronian Ruins (4025) is the
	// door at (739, 777), and the "Acheronian Ruins" signs by the gate (902, 718) and on the road (791, 706) lead nowhere.
	public class ZoneSignpostTests
	{
		private const uint CityOfTortage = 4020, AcheronianRuins = 4025;

		[Fact]
		public async Task TheRuinsSignsOutsideTortage_AreNotZoneLines()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));

			var signs = await db.WorldObjects.Where(o => o.MapId == CityOfTortage && o.Name == "Acheronian Ruins" && o.PositionX > 780).ToListAsync(TestContext.Current.CancellationToken);

			Assert.Equal(2, signs.Count);
			Assert.All(signs, s =>
			{
				Assert.Null(s.DestinationMapId);
				Assert.Equal(InteractAction.None, s.InteractAction);
			});
		}

		[Fact]
		public async Task TheRuinsDoor_StillLeadsToTheRuins()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));

			var door = await db.WorldObjects.SingleAsync(o => o.MapId == CityOfTortage && o.Name == "Acheronian Ruins" && o.PositionX < 760, TestContext.Current.CancellationToken);

			Assert.Equal(AcheronianRuins, door.DestinationMapId);
			Assert.Equal(InteractAction.ProxyTeleport, door.InteractAction);
		}
	}
}
