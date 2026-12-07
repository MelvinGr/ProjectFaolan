using System;
using System.Collections.Generic;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.GameServer.Combat;
using Xunit;

namespace Faolan.Tests
{
	// EnergyPool - the energy mirror's step: retail's drain and regen rates, the post-sprint regen delay and the push
	// rule that keeps the client's copy of the pool in step. The client fades the sprint bar only when its copy is back
	// at the max, so a sprint the server never reports leaves the bar fading the moment the key is let go.
	public class EnergyPoolTests
	{
		private const uint Max = 14000;
		private const double Tick = 0.1;

		[Fact]
		public void TheEnergyPush_CarriesThePoolUnscaled_AsRetailDoes()
		{
			// A retail own-handle push from the 10-13 barbarian capture: Energy 13980 as 0x0000369C, not x100. Scaled,
			// it reads to the client as a pool far above its 14000 max and the bar fades out mid-sprint.
			const string Captured = "96b8dc590000c3500131b54f0000000001000f425c0000369c";
			var stats = CharacterStatBlockCodec.Build(EnergyService.EnergyStat(13980));
			var body = new byte[16 + stats.Length];
			body.WriteU32Be(0, 0x96B8DC59u);
			body.WriteU32Be(4, 0x0000C350u);
			body.WriteU32Be(8, 0x0131B54Fu);
			stats.CopyTo(body, 16);

			Assert.Equal(Captured, Convert.ToHexStringLower(body));
		}

		[Fact]
		public void ASprintFromAFullBar_IsPushedOnItsFirstStep()
		{
			var pool = new EnergyPool(Max);

			var step = pool.Step(Tick, true, Max, Max);

			Assert.True(step.Push);
			Assert.Equal(Max - 95u, step.Energy);
		}

		[Fact]
		public void FiveSecondsOfSprint_DrainRetailsAmount_AndPushAgain()
		{
			var pool = new EnergyPool(Max);
			var energy = Max;
			var pushes = new List<uint>();
			for (var i = 0; i < 51; i++)
			{
				var step = pool.Step(Tick, true, energy, Max);
				energy = step.Energy;
				if (step.Push)
					pushes.Add(energy);
			}

			// Retail: 13980 -> 9204 over 5.02 s of continuous sprint.
			Assert.Equal(Max - 4845u, energy);
			Assert.Equal(new[] { Max - 95u, Max - 4845u }, pushes);
		}

		[Fact]
		public void RegenWaitsASecondAfterTheSprint_ThenClearsTheDelayOnce()
		{
			var pool = new EnergyPool(Max);
			var energy = pool.Step(Tick, true, Max, Max).Energy;

			var clears = 0;
			for (var i = 0; i < 10; i++)
			{
				var step = pool.Step(Tick, false, energy, Max);
				Assert.Equal(energy, step.Energy);
				clears += step.ClearRegenDelay ? 1 : 0;
			}

			Assert.Equal(1, clears);
			Assert.True(pool.Step(Tick, false, energy, Max).Energy > energy);
		}

		[Fact]
		public void TheDelayClearComesEvenWhenTheSprintResumes()
		{
			var pool = new EnergyPool(Max);
			var energy = pool.Step(Tick, true, Max, Max).Energy;
			energy = pool.Step(0.5, false, energy, Max).Energy;

			var cleared = false;
			for (var i = 0; i < 6; i++)
				cleared |= pool.Step(Tick, true, energy, Max).ClearRegenDelay;

			Assert.True(cleared);
		}

		[Fact]
		public void RefillingToTheMax_IsPushedAtOnce_ThenNothing()
		{
			var pool = new EnergyPool(Max);
			var energy = pool.Step(Tick, true, Max, Max).Energy;

			EnergyStep step = default;
			var seconds = 0.0;
			while (energy < Max)
			{
				step = pool.Step(Tick, false, energy, Max);
				energy = step.Energy;
				seconds += Tick;
			}

			Assert.True(step.Push);
			// 95 points back at ~655/s after the one-second delay.
			Assert.InRange(seconds, 1.1, 1.3);
			for (var i = 0; i < 100; i++)
				Assert.False(pool.Step(Tick, false, energy, Max).Push);
		}

		[Fact]
		public void AnEmptyPool_IsPushedAtOnce()
		{
			var pool = new EnergyPool(500);

			var step = pool.Step(1.0, true, 500, Max);

			Assert.Equal(0u, step.Energy);
			Assert.True(step.Push);
		}

		[Fact]
		public void AChangeFromOutsideTheLoop_CountsTowardsThePush()
		{
			// The rest channel tops the pool off during the regen delay: the max is new to the client, so it is pushed.
			var pool = new EnergyPool(Max);
			var energy = pool.Step(Tick, true, Max, Max).Energy;
			for (var i = 0; i < 5; i++)
				energy = pool.Step(Tick, false, energy, Max).Energy;

			Assert.True(energy < Max);
			Assert.True(pool.Step(Tick, false, Max, Max).Push);
		}

		[Fact]
		public void AMovingPool_IsMirroredEverySecond_BetweenThePushes()
		{
			// Retail, 1-10 barbarian: Energy 13979 on the sprint start, then EnergyIIR 13029 and 12069 a second apart.
			var pool = new EnergyPool(Max);
			var energy = Max;
			var mirrors = new List<uint>();
			for (var i = 0; i < 30; i++)
			{
				var step = pool.Step(Tick, true, energy, Max);
				energy = step.Energy;
				Assert.False(step.Push && step.Mirror);
				if (step.Mirror)
					mirrors.Add(energy);
			}

			Assert.Equal(new[] { Max - 1045u, Max - 1995u }, mirrors);
		}

		[Fact]
		public void ASprintStopAndTheDelayClear_AreEachMirrored()
		{
			var pool = new EnergyPool(Max);
			var energy = Max;
			for (var i = 0; i < 5; i++)
				energy = pool.Step(Tick, true, energy, Max).Energy;

			Assert.True(pool.Step(Tick, false, energy, Max).Mirror); // the stop

			var clear = default(EnergyStep);
			for (var i = 0; i < 10 && !clear.ClearRegenDelay; i++)
				clear = pool.Step(Tick, false, energy, Max);

			Assert.True(clear.ClearRegenDelay);
			Assert.True(clear.Mirror);
		}

		[Fact]
		public void AFullIdlePool_IsNeverMirrored()
		{
			var pool = new EnergyPool(Max);

			for (var i = 0; i < 100; i++)
				Assert.False(pool.Step(Tick, false, Max, Max).Mirror);
		}
	}
}
