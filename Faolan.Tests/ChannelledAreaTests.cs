using System.Numerics;
using Faolan.Core.Database.Tables;
using Faolan.Core.Rdb;
using Faolan.GameServer.Combat;
using Xunit;

namespace Faolan.Tests
{
	// A channelled cast's areas tick over the channel (`CastService.ChannelAreas`): which areas tick, and what a cone
	// reaches. `Waves of Flame` is the case: a 5-10 s channel at 1 s whose castable carries a `ConeFormula` (53259) of
	// its damage spell, 90 degrees wide.
	public class ChannelledAreaTests
	{
		private static SpellAreaEffect Area(uint sequence, uint kind, uint effect, uint radius, uint period = 0)
		{
			return new SpellAreaEffect
			{
				SpellId = 1148662,
				Sequence = sequence,
				Kind = kind,
				EffectSpellId = effect,
				RadiusMetres = radius,
				PeriodCentiseconds = period,
				Repeats = 1
			};
		}

		// `Waves of Flame (Rank 4)` states its cone twice, at 5 m and at 8 m, beside a `CastNano` chain edge. Ticking
		// both cones would hit everything inside 5 m twice a second; the wider one is the reach.
		[Fact]
		public void ARankStatingItsConeTwice_TicksTheWiderOnce()
		{
			var areas = CastService.ChannelledAreas(
			[
				Area(0, GameActionTypes.ConeFormula, 1148659, 5),
				Area(1, GameActionTypes.ConeFormula, 1148659, 8)
			]);

			var only = Assert.Single(areas);
			Assert.Equal(8u, only.RadiusMetres);
		}

		[Fact]
		public void DistinctEffects_EachTick()
		{
			Assert.Equal(2, CastService.ChannelledAreas(
			[
				Area(0, GameActionTypes.ConeFormula, 1136241, 5),
				Area(1, 53088, 1136581, 4)
			]).Count);
		}

		// The cone is the arc in front of the caster: 45 degrees either side of the facing, so a mob at 40 degrees is
		// burned and one beside or behind the caster is not.
		[Theory]
		[InlineData(0f, true)]
		[InlineData(40f, true)]
		[InlineData(50f, false)]
		[InlineData(90f, false)]
		[InlineData(180f, false)]
		public void TheCone_IsNinetyDegreesInFront(float bearingDegrees, bool inCone)
		{
			var bearing = double.DegreesToRadians(bearingDegrees);
			var point = new Vector3((float)System.Math.Sin(bearing) * 3f, 0f, (float)System.Math.Cos(bearing) * 3f);

			Assert.Equal(inCone, CombatTargeting.IsInFrontOf(Vector3.Zero, 0.0, point, CombatTargeting.SpellConeHalfAngleDegrees));
		}
	}
}
