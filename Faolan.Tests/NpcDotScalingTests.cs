using Faolan.GameServer.World;
using Faolan.Importer.Captures;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     An NPC's damage-over-time tick scales with the NPC's level, as retail's does (<c>--report dot-damage</c>):
	///     Ripper Volley ticks 8 wire from a level-3 beach archer and 878 from a level-30 one.
	/// </summary>
	public class NpcDotScalingTests
	{
		[Fact]
		public void APerLevelRate_ScalesTheTickWithTheCaster()
		{
			// Ripper Volley's captured beach tick is -8 wire; a rate of -28 per level puts a level-30 caster at -840
			// wire, 8.4 displayed, where a level-30 retail archer ticked 8.78.
			Assert.Equal(-8, BuffTickService.NpcDotDelta(-8, -28, 30));
			Assert.Equal(-6, BuffTickService.NpcDotDelta(-8, -28, 20));
		}

		[Fact]
		public void ALowLevelTick_StillDoesOnePoint()
		{
			Assert.Equal(-1, BuffTickService.NpcDotDelta(-8, -28, 1));
		}

		[Fact]
		public void ASpellWithNoRate_KeepsItsCapturedTick()
		{
			Assert.Equal(-1, BuffTickService.NpcDotDelta(-8, 0, 30));
			Assert.Equal(-2, BuffTickService.NpcDotDelta(-180, 0, 30));
		}

		[Fact]
		public void ARate_DoesNotMakeASpellTick()
		{
			Assert.Equal(0, BuffTickService.NpcDotDelta(0, -19, 30));
		}

		[Fact]
		public void AnUnknownCasterLevel_KeepsTheCapturedTick()
		{
			Assert.Equal(-1, BuffTickService.NpcDotDelta(-54, -16, 0));
		}

		[Fact]
		public void TheDisplayConversion_RoundsRatherThanTruncates()
		{
			Assert.Equal(-2, BuffTickService.DisplayDotDelta(-186));
			Assert.Equal(-1, BuffTickService.DisplayDotDelta(-54));
			Assert.Equal(1, BuffTickService.DisplayDotDelta(8));
			Assert.Equal(0, BuffTickService.DisplayDotDelta(0));
		}

		[Fact]
		public void TheRate_IsTheMedianTickPerLevel()
		{
			Assert.Equal(-25, CaptureStatDamageImporter.Median([-22.6, -26.3, -25.0, -27.6, -13.6]));
			Assert.Equal(-16, CaptureStatDamageImporter.Median([-15.2, -16.1]));
		}
	}
}
