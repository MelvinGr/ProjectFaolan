using Faolan.GameServer.Combat;
using Xunit;

namespace Faolan.Tests
{
	// A player's melee hit on an NPC reaches the client in the swing ack's result record, and the client moves the
	// NPC's health bar from that itself. Retail sends nothing more: across ~2,800 distinct player melee hits on NPCs
	// in the corpus, none is followed by a StatUpdateIIR stat 27 for the target (the one exception is an Evade reset
	// to full, 1-10 barbarian fr97569). A pin of our own on top made a melee-only mob's bar jump up by about one hit,
	// 10-15%, in the middle of a fight - read in-client as the mob regenerating.
	public class NpcHealthPinTests
	{
		[Fact]
		public void AHitTheSwingAckCarried_IsNotPinned()
		{
			Assert.False(CombatService.PinsHealthAfterHit(hitInAck: true, targetDead: false));
		}

		// The kill still sends its zero: it can only move the bar down, so it cannot read as a heal.
		[Fact]
		public void AKillingHitTheSwingAckCarried_StillSendsItsZero()
		{
			Assert.True(CombatService.PinsHealthAfterHit(hitInAck: true, targetDead: true));
		}

		// A spell, a DoT tick, a pet's hit or a GM command has no ack the client applies, so its pin stays.
		[Fact]
		public void AHitWithNoAck_IsPinned()
		{
			Assert.True(CombatService.PinsHealthAfterHit(hitInAck: false, targetDead: false));
		}
	}
}
