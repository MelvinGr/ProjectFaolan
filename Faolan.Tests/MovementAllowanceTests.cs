using System;
using System.Numerics;
using Faolan.GameServer.World;
using Xunit;

namespace Faolan.Tests
{
	// Server:ValidateMovement's travel allowance: 30 u/s of horizontal distance, two seconds of it banked.
	public class MovementAllowanceTests
	{
		[Fact]
		public void FirstMove_MayUseTheWholeBank_AndNoMore()
		{
			Assert.True(new MovementAllowance(new Clock()).TryMove(Vector3.Zero, new Vector3(60f, 0, 0)));
			Assert.False(new MovementAllowance(new Clock()).TryMove(Vector3.Zero, new Vector3(60.5f, 0, 0)));
		}

		// The fastest sustained retail speed is 26 u/s; a minute of it in 100 ms steps never trips.
		[Fact]
		public void SustainedRetailTopSpeed_IsNeverRefused()
		{
			var clock = new Clock();
			var allowance = new MovementAllowance(clock);
			var at = Vector3.Zero;
			for (var i = 0; i < 600; i++)
			{
				clock.Advance(TimeSpan.FromMilliseconds(100));
				var to = at + new Vector3(2.6f, 0, 0);
				Assert.True(allowance.TryMove(at, to), $"step {i}");
				at = to;
			}
		}

		// A speed-hack: 40 u/s spends the bank down at 10 u/s and is refused once it runs out, about six seconds in.
		[Fact]
		public void SustainedOverspeed_IsRefusedOnceTheBankRunsOut()
		{
			var clock = new Clock();
			var allowance = new MovementAllowance(clock);
			var at = Vector3.Zero;
			var accepted = 0;
			for (var i = 0; i < 100; i++)
			{
				clock.Advance(TimeSpan.FromMilliseconds(100));
				var to = at + new Vector3(4f, 0, 0);
				if (!allowance.TryMove(at, to))
					break;

				at = to;
				accepted++;
			}

			Assert.InRange(accepted, 55, 65);
		}

		[Fact]
		public void RefusedMove_SpendsNothing_AndTheNextLegalMoveFromTheOldSpotPasses()
		{
			var clock = new Clock();
			var allowance = new MovementAllowance(clock);
			Assert.True(allowance.TryMove(Vector3.Zero, new Vector3(1f, 0, 0)));
			clock.Advance(TimeSpan.FromMilliseconds(100));
			Assert.False(allowance.TryMove(new Vector3(1f, 0, 0), new Vector3(200f, 0, 0)));
			Assert.True(allowance.TryMove(new Vector3(1f, 0, 0), new Vector3(50f, 0, 0)));
		}

		// A position the server set (a teleport, a knockback) starts afresh instead of counting as travel.
		[Fact]
		public void ServerRelocation_StartsTheAllowanceAfresh()
		{
			var clock = new Clock();
			var allowance = new MovementAllowance(clock);
			Assert.True(allowance.TryMove(Vector3.Zero, new Vector3(59f, 0, 0)));
			Assert.False(allowance.TryMove(new Vector3(59f, 0, 0), new Vector3(70f, 0, 0)));

			var teleported = new Vector3(5000f, 0, 5000f);
			Assert.True(allowance.TryMove(teleported, teleported + new Vector3(0, 0, 50f)));
		}

		[Fact]
		public void Height_IsNotCounted()
		{
			Assert.True(new MovementAllowance(new Clock()).TryMove(Vector3.Zero, new Vector3(0, -500f, 10f)));
		}

		[Fact]
		public void BadCoordinates_AreRefused()
		{
			Assert.False(new MovementAllowance(new Clock()).TryMove(Vector3.Zero, new Vector3(float.NaN, 0, 0)));
			Assert.False(new MovementAllowance(new Clock()).TryMove(Vector3.Zero, new Vector3(float.PositiveInfinity, 0, 0)));
		}

		private sealed class Clock : TimeProvider
		{
			private long _ticks;

			public override long TimestampFrequency => TimeSpan.TicksPerSecond;

			public override long GetTimestamp()
			{
				return _ticks;
			}

			public void Advance(TimeSpan by)
			{
				_ticks += by.Ticks;
			}
		}
	}
}
