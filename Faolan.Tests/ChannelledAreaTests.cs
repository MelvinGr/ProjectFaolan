using System.Collections.Generic;
using System.Numerics;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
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

		// `Waves of Flame (Rank 4)`'s two cones as the catalog states them: 5 m when `Ring of Fire` (4282304) is not
		// running (operator 101), 8 m when it is (operator 91), each behind subject selector 26.
		private static (SpellAreaEffect, IReadOnlyList<ItemTemplateStatModifiers.Criterion>)[] RankFourCones()
		{
			return
			[
				(Area(0, GameActionTypes.ConeFormula, 1148659, 5), [new(0, 0, 26), new(0, RingOfFire, CriteriaEvaluator.SpellNotRunningOperator)]),
				(Area(1, GameActionTypes.ConeFormula, 1148659, 8), [new(0, 0, 26), new(0, RingOfFire, (uint)CriteriaOperator.MustHavePassiveAbilityRunning)])
			];
		}

		private const uint RingOfFire = 4282304;

		// The two cones are alternatives, not one reach: the feat picks the 8 m one and its absence the 5 m one, and
		// never both, which would hit everything inside 5 m twice a tick.
		[Theory]
		[InlineData(false, 5u)]
		[InlineData(true, 8u)]
		public void RingOfFire_PicksTheWiderCone(bool trained, uint radius)
		{
			var holding = CastService.ChannelledAreas(CastService.AreasThatHold(RankFourCones(), s => trained && s == RingOfFire, _ => false, _ => false, _ => null));

			Assert.Equal(radius, Assert.Single(holding).RadiusMetres);
		}

		[Fact]
		public void AnUngatedArea_AlwaysHolds_AndARadiusOfNothingNeverTicks()
		{
			var holding = CastService.AreasThatHold(
			[
				(Area(0, GameActionTypes.ConeFormula, 1136241, 5), []),
				(Area(1, 53088, 1136581, 0), [])
			], _ => false, _ => false, _ => false, _ => null);

			Assert.Equal(2, holding.Count);
			Assert.Equal(5u, Assert.Single(CastService.ChannelledAreas(holding)).RadiusMetres);
		}

		// The channel's end belongs to the completion: retail ticks a 5 s, 1 s channel four times and completes at 5 s.
		// A Rank 4 that a fully trained `Ring of Fire` cuts to 5 s at 0.5 s ticks nine times, as an untrained 10 s one at
		// 1 s does; Grip of Death's 12.5 s at 2 s six.
		[Theory]
		[InlineData(5000, 1000, 4)]
		[InlineData(10000, 1000, 9)]
		[InlineData(5000, 500, 9)]
		[InlineData(12500, 2000, 6)]
		[InlineData(1000, 1000, 0)]
		[InlineData(5000, 0, 0)]
		public void TheChannelEnd_IsTheCompletionsAlone(int channelMs, int intervalMs, int ticks)
		{
			Assert.Equal(ticks, CastService.ChannelTicks(channelMs, intervalMs));
		}

		// Grip of Death states health hits of its own beside its area, so its target still takes them at the end of the
		// channel; Waves of Flame's castable states none, so the completion lands no hit of its own.
		[Fact]
		public void OnlyACastableStatingAHealthHit_HitsItsTarget()
		{
			Assert.True(CombatService.StatesHit([new SpellPoolEffects.PoolEffect(CharacterStatId.HealthCurrent, -5630, null, false, 0, null)]));
			Assert.False(CombatService.StatesHit([new SpellPoolEffects.PoolEffect(CharacterStatId.HealthCurrent, 780, null, false, 0, null)]));
			Assert.False(CombatService.StatesHit([]));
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
