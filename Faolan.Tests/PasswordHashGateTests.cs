using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Faolan.Core.Crypt;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     <see cref="PasswordHashGate" />: at most its slot count hashes at once, a bounded number wait, and anything
	///     beyond that (or past the wait) is refused without running; <see cref="PasswordHashGate.RunAsync{T}" /> is never
	///     refused and waits as long as a slot takes.
	/// </summary>
	public class PasswordHashGateTests
	{
		private static readonly TimeSpan Long = TimeSpan.FromSeconds(30);

		private static CancellationToken Ct => TestContext.Current.CancellationToken;

		[Fact]
		public async Task Runs_TheHash_AndReturnsItsResult()
		{
			var gate = new PasswordHashGate(1, 0, Long);

			var (ran, result) = await gate.TryRunAsync(() => Task.FromResult(42), Ct);

			Assert.True(ran);
			Assert.Equal(42, result);
			Assert.Equal(0, gate.Pending);
		}

		[Fact]
		public async Task NeverRunsMoreThanItsSlots_AtOnce()
		{
			var gate = new PasswordHashGate(2, 50, Long);
			var running = 0;
			var peak = 0;

			var runs = Enumerable.Range(0, 20).Select(_ => gate.TryRunAsync(async () =>
			{
				var now = Interlocked.Increment(ref running);
				InterlockedMax(ref peak, now);
				await Task.Delay(10, Ct);
				Interlocked.Decrement(ref running);
				return true;
			}, Ct)).ToArray();
			var results = await Task.WhenAll(runs);

			Assert.All(results, r => Assert.True(r.Ran));
			Assert.InRange(peak, 1, 2);
			Assert.Equal(0, gate.Pending);
		}

		[Fact]
		public async Task RefusesAtOnce_WhenSlotsAndQueueAreFull()
		{
			var gate = new PasswordHashGate(1, 1, Long);
			var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

			var holding = gate.TryRunAsync(() => release.Task, Ct); // takes the slot
			var waiting = gate.TryRunAsync(() => Task.FromResult(true), Ct); // takes the queue place
			var ranThird = false;
			var third = await gate.TryRunAsync(() =>
			{
				ranThird = true;
				return Task.FromResult(true);
			}, Ct);

			Assert.False(third.Ran);
			Assert.False(ranThird);
			Assert.Equal(2, gate.Pending);

			release.SetResult(true);
			Assert.True((await holding).Ran);
			Assert.True((await waiting).Ran);
			Assert.Equal(0, gate.Pending);
		}

		[Fact]
		public async Task RefusesAWaiter_WhoseWaitRunsOut()
		{
			var gate = new PasswordHashGate(1, 5, TimeSpan.FromMilliseconds(50));
			var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
			var holding = gate.TryRunAsync(() => release.Task, Ct);

			var late = await gate.TryRunAsync(() => Task.FromResult(true), Ct);

			Assert.False(late.Ran);
			Assert.Equal(1, gate.Pending);
			release.SetResult(true);
			await holding;
			Assert.Equal(0, gate.Pending);
		}

		[Fact]
		public async Task FreesTheSlot_WhenTheHashThrows()
		{
			var gate = new PasswordHashGate(1, 0, Long);

			await Assert.ThrowsAsync<InvalidOperationException>(() => gate.TryRunAsync<bool>(() => throw new InvalidOperationException(), Ct));
			var after = await gate.TryRunAsync(() => Task.FromResult(true), Ct);

			Assert.True(after.Ran);
			Assert.Equal(0, gate.Pending);
		}

		[Fact]
		public async Task RunAsync_WaitsPastTheLimits_InsteadOfRefusing()
		{
			var gate = new PasswordHashGate(1, 0, TimeSpan.FromMilliseconds(20));
			var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
			var holding = gate.RunAsync(() => release.Task, Ct);

			var waiters = Enumerable.Range(0, 5).Select(i => gate.RunAsync(() => Task.FromResult(i), Ct)).ToArray();
			await Task.Delay(200, Ct); // ten times the bounded wait

			Assert.All(waiters, w => Assert.False(w.IsCompleted));
			Assert.Equal(6, gate.Pending);
			Assert.False((await gate.TryRunAsync(() => Task.FromResult(true), Ct)).Ran);

			release.SetResult(true);
			Assert.True(await holding);
			Assert.Equal([0, 1, 2, 3, 4], (await Task.WhenAll(waiters)).Order());
			Assert.Equal(0, gate.Pending);
		}

		[Fact]
		public async Task RunAsync_FreesTheSlot_WhenTheHashThrows()
		{
			var gate = new PasswordHashGate(1, 0, Long);

			await Assert.ThrowsAsync<InvalidOperationException>(() => gate.RunAsync<bool>(() => throw new InvalidOperationException(), Ct));

			Assert.True(await gate.RunAsync(() => Task.FromResult(true), Ct));
			Assert.Equal(0, gate.Pending);
		}

		[Fact]
		public async Task GuardsTheRealPbkdf2Verify()
		{
			var stored = PasswordHashing.Hash("hunter2");

			var (ran, matches) = await PasswordHashGate.Shared.TryRunAsync(() => Task.FromResult(PasswordHashing.Verify("hunter2", stored)), Ct);

			Assert.True(ran);
			Assert.True(matches);
		}

		private static void InterlockedMax(ref int target, int value)
		{
			int seen;
			while ((seen = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, seen) != seen)
			{
			}
		}
	}
}
