using System;
using System.Threading.Tasks;
using Faolan.GameServer.Session;
using Xunit;

namespace Faolan.Tests
{
	// The race CharacterSessionFence closes: a disconnect leaves the registry before its logout save lands, so a new
	// login of the same character can load first, and the old save can then land over what the new session wrote.
	public class CharacterSessionFenceTests
	{
		private const uint CharacterId = 0x0802E5D4;

		[Fact]
		public async Task Claim_SupersedesTheEarlierSession_WhoseSaveIsThenRefused()
		{
			var fence = new CharacterSessionFence();
			var old = await fence.ClaimAsync(CharacterId);
			var current = await fence.ClaimAsync(CharacterId);

			var oldWrote = false;
			var currentWrote = false;
			Assert.False(await fence.RunIfCurrentAsync(CharacterId, old, () => Task.FromResult(oldWrote = true)));
			Assert.True(await fence.RunIfCurrentAsync(CharacterId, current, () => Task.FromResult(currentWrote = true)));
			Assert.False(oldWrote);
			Assert.True(currentWrote);
			Assert.Equal(current, fence.CurrentGeneration(CharacterId));
		}

		[Fact]
		public async Task Generations_AreCountedPerCharacter()
		{
			var fence = new CharacterSessionFence();
			var mine = await fence.ClaimAsync(CharacterId);
			await fence.ClaimAsync(CharacterId + 1);

			Assert.True(await fence.RunIfCurrentAsync(CharacterId, mine, () => Task.CompletedTask));
		}

		[Fact]
		public async Task GenerationZero_IsNotFenced()
		{
			// A session that never went through the hello (a test double) holds 0 and saves as before.
			var fence = new CharacterSessionFence();
			await fence.ClaimAsync(CharacterId);

			Assert.True(await fence.RunIfCurrentAsync(CharacterId, 0, () => Task.CompletedTask));
		}

		[Fact]
		public async Task IsForeignTo_OnlyARefusedConnectionWhileAnotherSessionOwnsTheCharacter()
		{
			var fence = new CharacterSessionFence();
			// Nothing has claimed yet: an unclaimed connection (a test double, a hello in progress) still owns its teardown.
			Assert.False(fence.IsForeignTo(CharacterId, 0));

			var old = await fence.ClaimAsync(CharacterId);
			var live = await fence.ClaimAsync(CharacterId);

			// A dropped duplicate login never claimed, and the live session has.
			Assert.True(fence.IsForeignTo(CharacterId, 0));
			// A superseded session (a teleport's outgoing side) and the live one keep their cleanup.
			Assert.False(fence.IsForeignTo(CharacterId, old));
			Assert.False(fence.IsForeignTo(CharacterId, live));
		}

		[Fact]
		public async Task Claim_WaitsForASaveAlreadyWriting()
		{
			var fence = new CharacterSessionFence();
			var old = await fence.ClaimAsync(CharacterId);

			var release = new TaskCompletionSource();
			var writing = new TaskCompletionSource();
			var save = fence.RunIfCurrentAsync(CharacterId, old, async () =>
			{
				writing.SetResult();
				await release.Task;
			});
			await writing.Task;

			// The new login cannot claim, and so cannot load, while the old session's save is mid-write.
			var claim = fence.ClaimAsync(CharacterId);
			await Task.Delay(50, TestContext.Current.CancellationToken);
			Assert.False(claim.IsCompleted);

			release.SetResult();
			Assert.True(await save);
			Assert.Equal(old + 1, await claim);
		}

		[Fact]
		public async Task WaitForTeardown_ReturnsWhenTheTeardownEnds()
		{
			var fence = new CharacterSessionFence();
			Assert.True(await fence.WaitForTeardownAsync(CharacterId, TimeSpan.Zero));

			var lease = Assert.IsType<CharacterSessionFence.TeardownLease>(fence.BeginTeardown(CharacterId, 0));
			var wait = fence.WaitForTeardownAsync(CharacterId, TimeSpan.FromSeconds(30));
			await Task.Delay(50, TestContext.Current.CancellationToken);
			Assert.False(wait.IsCompleted);

			CharacterSessionFence.EndTeardown(lease);
			Assert.True(await wait);
		}

		[Fact]
		public async Task WaitForTeardown_WaitsForEveryOverlappingTeardown()
		{
			var fence = new CharacterSessionFence();
			var first = fence.BeginTeardown(CharacterId, 0)!;
			var second = fence.BeginTeardown(CharacterId, 0)!;

			CharacterSessionFence.EndTeardown(first);
			Assert.False(await fence.WaitForTeardownAsync(CharacterId, TimeSpan.FromMilliseconds(50)));

			CharacterSessionFence.EndTeardown(second);
			Assert.True(await fence.WaitForTeardownAsync(CharacterId, TimeSpan.Zero));
		}

		[Fact]
		public async Task WaitForTeardown_GivesUpAfterTheTimeout()
		{
			var fence = new CharacterSessionFence();
			fence.BeginTeardown(CharacterId, 0);

			Assert.False(await fence.WaitForTeardownAsync(CharacterId, TimeSpan.FromMilliseconds(50)));
		}

		[Fact]
		public async Task Teardown_OfAnUnclaimedConnection_EndsEvenWhenALoginClaimsMeanwhile()
		{
			// An unclaimed connection drops while a login of the same character is loading. Its teardown begins while it
			// still owns the character, then the login claims, which makes the old connection foreign. The teardown that
			// was begun must still end, or every later login of the character waits out the full timeout.
			var fence = new CharacterSessionFence();
			var lease = Assert.IsType<CharacterSessionFence.TeardownLease>(fence.BeginTeardown(CharacterId, 0));

			await fence.ClaimAsync(CharacterId);
			Assert.True(fence.IsForeignTo(CharacterId, 0));

			CharacterSessionFence.EndTeardown(lease);
			Assert.True(await fence.WaitForTeardownAsync(CharacterId, TimeSpan.Zero));
		}

		[Fact]
		public async Task BeginTeardown_OfAForeignConnection_MarksNothing()
		{
			// A dropped duplicate login: it never claimed, and the live session has. It owns no cleanup and no teardown.
			var fence = new CharacterSessionFence();
			await fence.ClaimAsync(CharacterId);

			Assert.Null(fence.BeginTeardown(CharacterId, 0));
			Assert.True(await fence.WaitForTeardownAsync(CharacterId, TimeSpan.Zero));
		}

		[Fact]
		public async Task EndTeardown_TwiceForOneLease_DoesNotReleaseAnotherTeardown()
		{
			var fence = new CharacterSessionFence();
			var mine = fence.BeginTeardown(CharacterId, 0)!;
			fence.BeginTeardown(CharacterId, 0);

			CharacterSessionFence.EndTeardown(mine);
			CharacterSessionFence.EndTeardown(mine);

			Assert.False(await fence.WaitForTeardownAsync(CharacterId, TimeSpan.FromMilliseconds(50)));
		}
	}
}
