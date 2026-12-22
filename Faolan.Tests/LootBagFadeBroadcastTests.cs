using System;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Xunit;

namespace Faolan.Tests
{
	// A loot bag leaving the world is a world event, not a message to one player.
	//
	// Retail's captured completion is `DispatchCloseLootBag -> looter resets -> n3ToClientFade -> UpdateSimpleDynel`.
	// The first three are the looter's - their window closes, their looter rights reset - but the last two are the
	// bag going away. Sending all five to the looter alone leaves every other player in range with the bag on screen,
	// and a client that keeps the object keeps everything hanging off it, which is what a lingering lootable sparkle
	// is.
	//
	// The expiry path had the complementary half of the same bug: it broadcast the fade and not the consumed visual.
	public class LootBagFadeBroadcastTests
	{
		// The two bodies as retail sends them (hoxxling gameplay, bag 0x000021fe). Spelled as hex rather than built
		// through the codecs on purpose: the byte-exact goldens for these live in `WorldLootTakeTests` and `LootTests`,
		// and `docs/protocol/gen/messages.md` cites whichever test names a codec - so calling `Build` here would
		// quietly demote the page's citation from a capture golden to this behaviour test.
		private const string CapturedFade = "66180b200000c87a000021fe";
		private const string CapturedConsumedVisual = "305364110000c87a000021fe000000000000000001000101";

		private const uint MapId = 4010; // Tortage Beach
		private const uint BagHandle = 0x000021FE; // the hoxxling capture's bag

		// Both halves of the sequence reach every player in range, in the captured order.
		[Fact]
		public async Task Fade_ReachesEveryViewerInRange_WithTheConsumedVisual()
		{
			var sim = TestWorld.Simulation();
			var broadcaster = TestWorld.Broadcaster(sim);

			var position = new Vector3(100f, 0f, 100f);
			var looter = Place(sim, 0x01317CF8, position);
			var bystander = Place(sim, 0x013184AE, position + new Vector3(5f, 0f, 0f));
			var farAway = Place(sim, 0x0131830B, position + new Vector3(10_000f, 0f, 0f));

			var bag = new WorldEntity(BagHandle, MapId, false, "Bag of loot", null!); // a loot bag has no client, as ForLoot says
			sim.World.Place(bag, MapId, position, Quaternion.Identity);

			await broadcaster.BroadcastEntityFade(bag);

			foreach (var viewer in new[] { looter, bystander })
			{
				Assert.Equal(2, viewer.Sent.Count);
				Assert.Contains(CapturedFade, viewer.SentHex());
				Assert.Contains(CapturedConsumedVisual, viewer.SentHex());
			}

			Assert.Empty(farAway.Sent); // interest still bounds it - this is a broadcast, not a shout
		}

		// The consumed visual is the second message, not the first: retail's order is fade then update, and a client
		// told the bag is spent before it is told to fade it is a different sequence.
		[Fact]
		public async Task TheConsumedVisual_FollowsTheFade()
		{
			var sim = TestWorld.Simulation();
			var broadcaster = TestWorld.Broadcaster(sim);

			var position = new Vector3(0f, 0f, 0f);
			var viewer = Place(sim, 0x01317CF8, position);
			var bag = new WorldEntity(BagHandle, MapId, false, "Bag of loot", null!); // a loot bag has no client, as ForLoot says
			sim.World.Place(bag, MapId, position, Quaternion.Identity);

			await broadcaster.BroadcastEntityFade(bag);

			Assert.Contains(CapturedFade, Convert.ToHexStringLower(viewer.Sent[0]));
			Assert.Contains(CapturedConsumedVisual, Convert.ToHexStringLower(viewer.Sent[1]));
		}

		// A faded bag leaves every client that holds it: retail's n3ToClientQuit follows the fade by 3.4 s (hoxxling
		// gameplay, frame 1548). It goes only to the players the bag was sent to - a quit for a handle a client never
		// received crashes it - so a player who walked up later gets nothing.
		[Fact]
		public async Task FadedBag_IsRemoved_FromThePlayersThatGotIt()
		{
			var sim = TestWorld.Simulation();
			var broadcaster = TestWorld.Broadcaster(sim);

			var position = new Vector3(100f, 0f, 100f);
			var looter = Place(sim, 0x01317CF8, position);
			var member = Place(sim, 0x013184AE, position);
			var latecomer = Place(sim, 0x0131830B, position);

			var bag = WorldEntity.ForLoot(BagHandle, MapId, position, Quaternion.Identity, "Bag of loot", [], 300);
			sim.World.Place(bag, MapId, position, Quaternion.Identity);
			bag.LootRecipients.Add(sim.Players[looter]);
			bag.LootRecipients.Add(sim.Players[member]);

			await broadcaster.BroadcastEntityFade(bag);
			await Task.Delay(WorldBroadcaster.LootBagQuitDelay + TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);

			const string quit = "04b82b2d0000c87a000021fe01"; // n3ToClientQuit, loot-bag class, the bag, the record marker
			Assert.Contains(quit, looter.SentHex());
			Assert.Contains(quit, member.SentHex());
			Assert.DoesNotContain(quit, latecomer.SentHex());
		}

		private static RecordingNetworkClient Place(WorldSimulation sim, uint handle, Vector3 position)
		{
			var client = new RecordingNetworkClient(handle);
			var entity = new WorldEntity(handle, MapId, true, $"P{handle:x8}", client);
			sim.Players[client] = entity;
			sim.World.Place(entity, MapId, position, Quaternion.Identity);

			return client;
		}
	}
}
