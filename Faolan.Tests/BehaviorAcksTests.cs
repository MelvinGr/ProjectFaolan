using System;
using System.Linq;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Protobuf;
using Xunit;

namespace Faolan.Tests
{
	// Golden tests for the BehaviorControlCenter echo-acks, byte-exact against the armed+unarmed combat capture
	// (Captures/Stihetfv_soldier-conqueror_login_combat_armed-and-unarmed.pcapng, 2026-06-12). Each case is a real
	// client request (up) paired with retail's reply (down); request/reply hex includes the leading u32 body length
	// (the builders take the length-prefixed request and return the reply content without its length prefix).
	public class BehaviorAcksTests
	{
		private const uint Instance = 0x021663DD; // the captured character

		// The captured Broken Oar (item 23246) identity quad, as carried by the equip ack (= Items.Data1..4).
		private static readonly Item Oar = new Item
		{
			Id = 23246,
			Key = new ProtoDecryptionKey
			{
				Key1 = 0x8B2978E3,
				Key2 = 0xAE53830B,
				Key3 = 0x0D5B7D66,
				Key4 = 0x2985A0FE
			}
		};

		// A loot-bag use: a 1-10 barbarian capture, frame 4419 (the client's UseDynel begin, 0x0003, on bag 0x1c62) ->
		// 4422 (retail's ack, seq 0x0004, field 3 spliced in, tail echoed), sent ahead of the NewCurrentLooter and the
		// window. Every captured bag use is answered this way; unanswered, the client keeps the use pending and will not
		// start another. Field 3 is retail's own server-side id (0x13), which the server stands in for.
		[Fact]
		public void UseDynelLootBagAck_MatchesCapture()
		{
			var use = Convert.FromHexString("00000037642cd3d60000c3500131b54f0003000000120000001508c5c802100e280a3000520908d0860310cfeac6090000c87a00001c6200000001");
			var expected = Convert.FromHexString("642cd3d60000c3500131b54f0004000000120000001708c5c802100e1813280a3000520908d0860310cfeac6090000c87a00001c6200000001");

			Assert.Equal(expected, BehaviorControlCenterCodec.Build(BehaviorAcks.EchoAck(use, 0x0131B54F, 0x13)));
		}

		// The mount toggle's one reply per press, NecroL80_mage-necromancer_login_mount_move_dismount. Mount: press frame
		// 498 (SummonMount, seq 0x0003, Fading Black Horse 0x3E34F1) -> frame 520, the seq-0x0004 echo with field 3 = 2,
		// sent between the ride buff and the StatUpd 545 ms later. Dismount: press frame 1231 -> frame 1253, field 3 = 3,
		// sent at once. Neither direction has a second reply: no 0x000A follows either press anywhere in the capture.
		[Theory]
		[InlineData("0000002d642cd3d60000c3500802e5d400030000000a0000000a08b9d7081001280a3000003e34f1000000000000022601",
			"642cd3d60000c3500802e5d400040000000a0000000c08b9d70810011802280a3000003e34f1000000000000022601", 2u)]
		[InlineData("00000030642cd3d60000c3500802e5d400030000000a0000000d08a591081002280a300060f003003e34f1000000000000022800",
			"642cd3d60000c3500802e5d400040000000a0000000f08a5910810021803280a300060f003003e34f1000000000000022800", 3u)]
		public void MountToggleReply_MatchesCapture(string pressHex, string replyHex, uint commandNumber)
		{
			var press = Convert.FromHexString(pressHex);

			Assert.Equal(Convert.FromHexString(replyHex), BehaviorControlCenterCodec.Build(BehaviorAcks.EchoAck(press, 0x0802E5D4, commandNumber)));
		}

		// A quest pickup's gather, cancelled by the player moving - a 5-10 bear shaman capture, frame 6345 (the client's
		// ObjectInteraction phase 0x0002) -> 6352 (retail's abort). The abort is the cancel at seq 0x0007 without its
		// anim_random (field 4), tail unchanged.
		[Fact]
		public void ObjectActionCancelAbort_MatchesCapture()
		{
			var cancel = Convert.FromHexString(
				"000001fe642cd3d60000c350021670de00020000002a0000001c08c4c80210d8843d182b20abae0128083000520808f8900310d69f04000000020014" +
				"736f6369616c5f6974656d5f6163636570745f3200000000404ccccd4091eb8501a03c72656d6f7465666f726d617420746f6b656e3d227374617274" +
				"6f626a656374616374696f6e283234297c6f6e696e746572616374696f6e2834297c47656e6572696353696d706c6544796e656c5069636b75702220" +
				"63617465676f72793d22353030323622206b65793d22464c2e262333363b31505d2d66486f68422e536664495d7422206b6e75626f743d2230222020" +
				"3e3c706172616d657465722076616c75653d22373b266c743b6c6f63616c697a656420746f6b656e3d2671756f743b50726f67726573736261724465" +
				"736372697074696f6e283334297c47656e6572696353696d706c6544796e656c5069636b75707c696e697469616c76616c75652671756f743b206361" +
				"7465676f72793d2671756f743b35303032352671756f743b20666c6167733d2671756f743b2671756f743b206b65793d2671756f743b21354d6c6452" +
				"26616d703b2333393b5f63726135436829327726616d703b2333393b6c2b2671756f743b202667743b22206e616d653d2250726f6772657373626172" +
				"4465736372697074696f6e22202f3e3c2f72656d6f7465666f726d61743e00000001");
			var expected = Convert.FromHexString(
				"642cd3d60000c350021670de00070000002a0000001808c4c80210d8843d182b28083000520808f8900310d69f04000000020014736f6369616c5f69" +
				"74656d5f6163636570745f3200000000404ccccd4091eb8501a03c72656d6f7465666f726d617420746f6b656e3d2273746172746f626a6563746163" +
				"74696f6e283234297c6f6e696e746572616374696f6e2834297c47656e6572696353696d706c6544796e656c5069636b7570222063617465676f7279" +
				"3d22353030323622206b65793d22464c2e262333363b31505d2d66486f68422e536664495d7422206b6e75626f743d22302220203e3c706172616d65" +
				"7465722076616c75653d22373b266c743b6c6f63616c697a656420746f6b656e3d2671756f743b50726f67726573736261724465736372697074696f" +
				"6e283334297c47656e6572696353696d706c6544796e656c5069636b75707c696e697469616c76616c75652671756f743b2063617465676f72793d26" +
				"71756f743b35303032352671756f743b20666c6167733d2671756f743b2671756f743b206b65793d2671756f743b21354d6c645226616d703b233339" +
				"3b5f63726135436829327726616d703b2333393b6c2b2671756f743b202667743b22206e616d653d2250726f67726573736261724465736372697074" +
				"696f6e22202f3e3c2f72656d6f7465666f726d61743e00000001");

			Assert.Equal(expected, BehaviorControlCenterCodec.Build(BehaviorAcks.ObjectActionCancelAbort(cancel, 0x021670DE)));
		}

		[Fact]
		public void CastInterruptAbort_MatchesCapture() // NecroL80_..._cast-interupt idx988 begin + idx1006 cancel -> idx1013
		{
			// A ground-target Deadly Blizzard cast, interrupted by movement: the client sends the cancel (state=2) and
			// retail answers with the state=0x0007 abort that drops the cast bar + pops "Interrupted". The abort carries
			// the begin's args with phase=Mode(2) spliced in, at wire state 7, with the cancel's tail (last byte cleared).
			// Only the begin's args block feed the builder; behaviorId + tail come from the cancel packet.
			var beginArgs = Convert.FromHexString("08c1e80a1002280a3000609a08"); // idx988 args (13 bytes)
			var cancel = Convert.FromHexString("0000004a642cd3d60000c3500802e5d40002000000040000001208c1e80a1002180220e45f280a3000609a080000002d0002348e004378e0e141bfe148436ed78c00000000032047a70000041a01");
			var expected = Convert.FromHexString("642cd3d60000c3500802e5d40007000000040000000f08c1e80a10021802280a3000609a080000002d0002348e004378e0e141bfe148436ed78c00000000032047a70000041a00");

			Assert.Equal(expected, BehaviorControlCenterCodec.Build(BehaviorAcks.CastInterruptAbort(beginArgs, cancel, 0x0802E5D4, 2)));
		}

		[Fact]
		public void EquipIntoSheathSlot_AckMatchesCapture() // frames 369 -> 375, Mode 5: oar into slot 0x14
		{
			var request = Convert.FromHexString(
				"00000078642cd3d60000c350021663dd0003000000090000000a089bc8021005280a3000000000000000001400005ace00005ace000000000000000100000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000");
			var expected = Convert.FromHexString(
				"642cd3d60000c350021663dd0004000000090000000c089bc80210051805280a3000000000000000001400005ace00005ace0000000000000001000000008b2978e3ae53830b0d5b7d662985a0fe8b2978e3ae53830b0d5b7d662985a0feb290805c29e627cab290805c29e627ca000000000000000000000000");

			Assert.Equal(expected, BehaviorControlCenterCodec.Build(BehaviorAcks.EquipMoveAck(request, Instance, 5, Oar)));
		}

		[Fact]
		public void EquipIntoSlot_AckMatchesCapture() // frames 285 -> 289, Mode 1: oar into main hand (slot 6)
		{
			var request = Convert.FromHexString(
				"00000078642cd3d60000c350021663dd0003000000090000000a089bc8021001280a3000000000000000000600005ace00005ace000000000000000100000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000");
			var expected = Convert.FromHexString(
				"642cd3d60000c350021663dd0004000000090000000c089bc80210011801280a3000000000000000000600005ace00005ace0000000000000001000000008b2978e3ae53830b0d5b7d662985a0fe8b2978e3ae53830b0d5b7d662985a0feb290805c29e627cab290805c29e627ca000000000000000000000000");

			Assert.Equal(expected, BehaviorControlCenterCodec.Build(BehaviorAcks.EquipMoveAck(request, Instance, 1, Oar)));
		}

		[Fact]
		public void UnarmedAirSwing2_AckMatchesCapture() // frames 501 -> 509, Mode 9 (non-zero charge float in the tail)
		{
			var request = Convert.FromHexString("00000040642cd3d60000c350021663dd0003000000110000000e08c0c7021009280a300058406040000000003e5f3b6500000001000000000000000000000000000bbc4b");
			var expected = Convert.FromHexString("642cd3d60000c350021663dd0004000000110000001008c0c70210091809280a300058406040000000003e5f3b6500000001000000000000000000000000000bbc4b000000000000000000000000");

			Assert.Equal(expected, BehaviorControlCenterCodec.Build(BehaviorAcks.EchoAck(request, Instance, 9)));
		}

		// A talk click on an NPC (UseCharacter 0x16, seq 0x0003) is answered with the begin and the abort back to back,
		// both under command number 1, and the client's seq-0x0002 follow-up with the commit (play2 capture, Turach:
		// frames 298 -> 300, 304 -> 307). Unanswered, the client keeps the interaction pending and re-sends it later.
		[Fact]
		public void TalkClick_IsAnsweredWithBeginAndAbort_AndItsFollowUpWithTheCommit()
		{
			const uint player = 0x01317CF8;
			var click = Convert.FromHexString("0000002e642cd3d60000c35001317cf8000300000016000000140898c8021001280a3000520808d0860310a9f2090000000d");
			var followUp = Convert.FromHexString("00000030642cd3d60000c35001317cf8000200000016000000160898c80210011801280a3000520808d0860310a9f2090000000d");

			Assert.Equal(Convert.FromHexString("642cd3d60000c35001317cf8000400000016000000160898c80210011801280a3000520808d0860310a9f2090000000d"),
				BehaviorControlCenterCodec.Build(BehaviorAcks.EchoAck(click, player, 1)));
			Assert.Equal(Convert.FromHexString("642cd3d60000c35001317cf8000700000016000000160898c80210011801280a3000520808d0860310a9f2090000000d"),
				BehaviorControlCenterCodec.Build(BehaviorAcks.AbortEcho(click, player, 1)));
			Assert.Equal(Convert.FromHexString("642cd3d60000c35001317cf8000f00000016000000160898c80210011801280a3000520808d0860310a9f2090000000d"),
				BehaviorControlCenterCodec.Build(BehaviorAcks.EchoAck(followUp, player, 1)));
		}

		// The channel-complete ack - the record that closes the cast bar when a server-timed channel ends. Request is a
		// live client's `Ice Strike` cast begin (phase 0x0003, behaviour 4, 21 args bytes + a 22-byte tail); the reply
		// echoes it at form 0x000A with `18 03` (field3 = phase 3, cast-state complete) spliced in after field2 and the
		// tail untouched - behaviour 4 is not one of the two that take a 12-byte pad.
		[Fact]
		public void ChannelCompleteAck_IsFormOxA_AndEchoesTheRequest()
		{
			var request = Convert.FromHexString("00000041642cd3d60000c3500802e5d4000300000004000000150" + "8c0e80a1001280a30005206" + "08d086031025" + "60c801"
				+ "00000001000233bb01000000000000000000000000c800");
			var expected = Convert.FromHexString("642cd3d60000c3500802e5d4000a00000004000000170" + "8c0e80a10011803280a30005206" + "08d086031025" + "60c801"
				+ "00000001000233bb01000000000000000000000000c800");

			Assert.Equal(expected, BehaviorControlCenterCodec.Build(BehaviorAcks.ChannelCompleteAck(request, 0x0802E5D4, 3)));
		}

		// ...and why that builder exists rather than the byte patch it replaced. The three channel-complete sites used
		// to reach form 0x000A by stamping `seq = 9` over offsets 16/17 of a clone of the request, so the echo-ack's +1
		// would land on it. Phase 0x09 is one of the phases whose record ends at the seq word, so the patched bytes are
		// a record that says "no command follows" with a whole command block behind it - and once the codec started
		// accounting for every byte, this threw inside the deferred cast resolve. Nothing was sent, and the cast bar sat
		// at 100% for ever. Gate the rejection so the patch cannot come back quietly.
		[Fact]
		public void TheOldSeq9BytePatch_IsRejectedByTheCodec()
		{
			var patched = Convert.FromHexString("00000041642cd3d60000c3500802e5d4000900000004000000150" + "8c0e80a1001280a30005206" + "08d086031025" + "60c801"
				+ "00000001000233bb01000000000000000000000000c800");

			Assert.Throws<CodecParseException>(() => BehaviorAcks.EchoAck(patched, 0x0802E5D4, 3));
		}

		[Fact]
		public void UnarmedAirSwing_AckMatchesCapture() // frames 481 -> 486, Mode 8
		{
			var request = Convert.FromHexString("00000040642cd3d60000c350021663dd0003000000110000000e08c6d3061008280a300058326024000000000000000000000001000000000000000000000000000bbc46");
			var expected = Convert.FromHexString("642cd3d60000c350021663dd0004000000110000001008c6d30610081808280a300058326024000000000000000000000001000000000000000000000000000bbc46000000000000000000000000");

			Assert.Equal(expected, BehaviorControlCenterCodec.Build(BehaviorAcks.EchoAck(request, Instance, 8)));
		}

		[Fact]
		public void UnequipOutOfSlot_AckMatchesCapture() // frames 317 -> 320, Mode 2: out of main hand, null identity
		{
			var request = Convert.FromHexString(
				"00000078642cd3d60000c350021663dd0003000000090000000a089ac8021002280a3000000000060000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000");
			var expected = Convert.FromHexString(
				"642cd3d60000c350021663dd0004000000090000000c089ac80210021802280a300000000006000000000000000000000000000000000000000000000000b290805c29e627cab290805c29e627cab290805c29e627cab290805c29e627cab290805c29e627cab290805c29e627ca000000000000000000000000");

			Assert.Equal(expected, BehaviorControlCenterCodec.Build(BehaviorAcks.EquipMoveAck(request, Instance, 2, null!)));
		}

		// The hit-result block is `[u32 targetCount][targets][8 x u32][u32 resultCount][41-byte results]`,
		// decoded from the corpus after the client's reader showed the attack commands read a counted record loop.
		// This pins the arithmetic the decode rests on - `40 + 8*targets + 41*results` - which accounts for all 3687
		// captured s2c attack tails, so a change to the block's layout has to face it. (The middle is 9 words rather
		// than 8 on 28 of them, selected by its own second word; we always send the 8-word form, whose selector is
		// 1.)
		//
		// The single-target form is the one production sends and it must stay byte-identical: the counts move
		// together in most captures (one extra target, one extra result), which makes the lengths look like a single
		// 49-byte stride. 49 is 8 + 41, not one record - modelling it as one is the trap this test exists to hold
		// shut.
		[Theory]
		[InlineData(0, 0, 40)] // the air swing - 130 captured tails carry no targets and no results
		[InlineData(0, 1, 81)] // the ordinary single hit - what HitResultAck sends
		[InlineData(1, 2, 130)]
		[InlineData(2, 3, 179)]
		public void HitResultBlock_LengthIsHeadPlusTargetsPlusResults(int targets, int results, int expected)
		{
			var block = BehaviorAcks.HitResultBlock(
				[.. Enumerable.Range(1, targets).Select(i => (uint)(0x1000 + i))],
				[.. Enumerable.Range(1, results).Select(i => new BehaviorAcks.HitResult((uint)(0x2000 + i), (uint)(10 * i)))]);

			Assert.Equal(expected, block.Length);
			Assert.Equal((uint)targets, block.ReadU32Be(0));
			Assert.Equal((uint)results, block.ReadU32Be(4 + 8 * targets + 32));
		}

		// The convenience form production calls still builds exactly the single-target block - the decode was a
		// re-expression, not a wire change.
		[Fact]
		public void HitResultBlock_SingleTargetForm_IsUnchanged()
		{
			Assert.Equal(
				BehaviorAcks.HitResultBlock([], [new BehaviorAcks.HitResult(0x2001, 77)]),
				BehaviorAcks.HitResultBlock(0x2001, 77));
		}

		// A swing that cleaves: retail's result block for a combo step that hit three mobs (1-10 barbarian fr48666, an
		// Upper Right swing). The selected target's result is first; the target list names only the two secondaries,
		// in their results' order; every result carries the swing's direction code. Building the same values must
		// give the captured bytes, which pins the target list's class word and the order.
		private const string CleaveResultBlock =
			"000000020000c350000218b10000c350000218c1" + // the target list: the two secondaries
			"0000000000000001000000000000000000000000000000000000000000000000" + // the middle words
			"00000003" +
			"0000c350000218af0000000006000000ca0000000000000001000006da000000030000000000000000" + // the selected target
			"0000c350000218b10000000006000000ca0000000000000001000001d6000000030000000000000000" +
			"0000c350000218c10000000006000000ca000000000000000100000275000000030000000000000000";

		[Fact]
		public void HitResultBlock_WithSecondaries_MatchesRetailsCleave()
		{
			var block = BehaviorAcks.HitResultBlock([0x000218B1, 0x000218C1], [
				new BehaviorAcks.HitResult(0x000218AF, 0x6DA, 0xCA, K1: 1, K2: 3),
				new BehaviorAcks.HitResult(0x000218B1, 0x1D6, 0xCA, K1: 1, K2: 3),
				new BehaviorAcks.HitResult(0x000218C1, 0x275, 0xCA, K1: 1, K2: 3)
			]);

			Assert.Equal(CleaveResultBlock, Convert.ToHexStringLower(block));
		}

		[Fact]
		public void AttackResultBlockCodec_ReadsRetailsCleave_AndRebuildsIt()
		{
			var bytes = Convert.FromHexString(CleaveResultBlock);

			var block = AttackResultBlockCodec.Parse(bytes);

			Assert.Equal([0x000218B1u, 0x000218C1u], block.Targets.Select(t => t.Handle));
			Assert.Equal([0x000218AFu, 0x000218B1u, 0x000218C1u], block.Results.Select(r => r.VictimHandle));
			Assert.Equal([0x6DAu, 0x1D6u, 0x275u], block.Results.Select(r => r.Damage));
			Assert.False(block.Ranged);
			Assert.Equal(bytes, AttackResultBlockCodec.Build(block));
		}

		// The fields a result carries that we never send ourselves: a 0x08 marker and a non-zero first trailer
		// (13-15 barbarian fr4644 has the marker; 0x258 is the common trailer). A strict reader must keep them, not
		// assert the 0x06 / zero forms we build.
		[Fact]
		public void AttackResultBlockCodec_KeepsTheResultFieldsWeDoNotSend()
		{
			var built = AttackResultBlockCodec.Build(new AttackResultBlock([], [0, 2, 0, 0, 0, 0, 0, 0, 0],
				[new BehaviorAcks.HitResult(0x0001F92B, 0x468, 0xC9, K1: 2, K2: 3, Marker: 0x08, Trailer0: 0x258)], Ranged: true));

			var block = AttackResultBlockCodec.Parse(built);

			Assert.Equal(9, block.Middle.Count); // selector 2 carries the ninth word
			Assert.Equal(0x08, block.Results[0].Marker);
			Assert.Equal(0x258u, block.Results[0].Trailer0);
			Assert.True(block.Ranged);
			Assert.Equal(built, AttackResultBlockCodec.Build(block));
		}

		[Fact]
		public void HitResultAck_WithSplash_ListsThePrimaryFirstAndNamesTheSecondaries()
		{
			var request = Convert.FromHexString("0000002a642cd3d60000c350021663dd00030000000f00000004089bc80200000000");

			var tail = BehaviorControlCenterCodec.Parse(BehaviorControlCenterCodec.Build(BehaviorAcks.HitResultAck(request, Instance, 1, 0x2001, 1000,
				SwingDirection.UpperRight, splash: [new BehaviorAcks.SplashHit(0x2002, 500), new BehaviorAcks.SplashHit(0x2003, 400)]))).Tail;

			Assert.Equal(
				BehaviorAcks.HitResultBlock([0x2002, 0x2003], [
					new BehaviorAcks.HitResult(0x2001, 1000, 0xCA),
					new BehaviorAcks.HitResult(0x2002, 500, 0xCA),
					new BehaviorAcks.HitResult(0x2003, 400, 0xCA)
				]),
				tail);
		}

		[Fact]
		public void HitResultAck_WithNoSplash_IsTheSingleHitForm()
		{
			var request = Convert.FromHexString("0000002a642cd3d60000c350021663dd00030000000f00000004089bc80200000000");

			Assert.Equal(
				BehaviorControlCenterCodec.Build(BehaviorAcks.HitResultAck(request, Instance, 1, 0x2001, 77, SwingDirection.Overhead)),
				BehaviorControlCenterCodec.Build(BehaviorAcks.HitResultAck(request, Instance, 1, 0x2001, 77, SwingDirection.Overhead, splash: [])));
		}

		// The player half: a swing is always directed, so the player's own hit ack has to state the zone they swung
		// from rather than the `0xCB` default - otherwise the client is told "Overhead" while the mitigation is charged
		// for whatever the request's direction ability said. The result type is the u32 at +13 of the 41-byte result,
		// which is the last record in the block.
		[Theory]
		[InlineData(SwingDirection.UpperLeft, 0xC9u)]
		[InlineData(SwingDirection.UpperRight, 0xCAu)]
		[InlineData(SwingDirection.Overhead, 0xCBu)]
		[InlineData(SwingDirection.LowerLeft, 0xCCu)]
		[InlineData(SwingDirection.LowerRight, 0xCDu)]
		public void HitResultAck_StatesTheZoneTheSwingCameFrom(SwingDirection direction, uint expected)
		{
			// A minimal Combat:Melee request: [len][subop][c350][instance][seq][behaviorId][argsLen][args][tail].
			var request = Convert.FromHexString("0000002a642cd3d60000c350021663dd00030000000f00000004089bc80200000000");

			var ack = BehaviorControlCenterCodec.Build(BehaviorAcks.HitResultAck(request, Instance, 1, 0x2001, 77, direction));

			Assert.Equal(expected, ack.ReadU32Be(ack.Length - 41 + 13));
		}

		// Retail's Cunning Strike I finisher (combo 225934, step 1; 1-10 barbarian capture, 05:14:31.867 c2s /
		// 31.952 s2c). The ack echoes the request's CommandMessage with the server id (f3 = 0x5C) and
		// combo_attack_hits (f9 = 1) inserted; without f9 the client re-sends the finisher and holds the Overhead key.
		private const string CunningStrikeFinisherRequest =
			"00000064642cd3d60000c3500131b54f00030000000f0000001e08ecfd021048280a3000388ee50d4001520808d0860310afb108581e6059" +
			"000000020000c350000218b10000c350000218c13dc28f5d0000000200000000000000000000000000000000000bbc4b";

		private const string CunningStrikeFinisherAckArgs = "08ecfd021048185c280a3000388ee50d40014801520808d0860310afb108581e6059";

		// Retail's ack to that request (Captchabarb frame 48624). The request's middle is the nine-word form - selector 2 in
		// word 1 - and the ack echoes it whole with bit 5 on word 3, the flags word of that form. Answered in the eight-word
		// form instead, the client drops the ack: no hit lands on the bar, no number shows and the combo never completes.
		private const string CunningStrikeFinisherAck =
			"642cd3d60000c3500131b54f00040000000f0000002208ecfd021048185c280a3000388ee50d40014801520808d0860310afb108581e6059" +
			"000000020000c350000218b10000c350000218c13dc28f5d0000000200000000000000200000000000000000000bbc4b0000000000000000" +
			"000000030000c350000218af0000000006000000cb0000000300000001000016b00000000300000000000000000000c350000218b1000000" +
			"0006000000cb000000060000000000000b2d0000000300000000000000000000c350000218c10000000006000000cb0000000a0000000300" +
			"000e35000000030000000000000000";

		[Fact]
		public void HitResultAck_OnANineWordCombo_EchoesTheRequestsMiddle()
		{
			var retail = AttackResultBlockCodec.Parse(BehaviorControlCenterCodec.Parse(Convert.FromHexString(CunningStrikeFinisherAck)).Tail);

			var ours = AttackResultBlockCodec.Parse(BehaviorControlCenterCodec.Parse(BehaviorControlCenterCodec.Build(
				BehaviorAcks.HitResultAck(Convert.FromHexString(CunningStrikeFinisherRequest), 0x0131B54F, 0x5C, 0x000218AF, 0x16B0, SwingDirection.Overhead,
					comboStep: true))).Tail);

			Assert.Equal(9, retail.Middle.Count);
			Assert.Equal(retail.Middle, ours.Middle);
		}

		// A fatal finisher of a nine-word combo keeps the form: retail's 165 such acks put the 0x30 on word 3 and the
		// fatality's group and position on words 7 and 8 (e.g. 3EDC28F7 00000002 00000000 00000030 00000000 000000C9
		// 000BBC46 003C7D46 00000003).
		[Fact]
		public void HitResultAck_OnANineWordFatality_MovesTheFlagsAndThePairDownOneWord()
		{
			var ours = AttackResultBlockCodec.Parse(BehaviorControlCenterCodec.Parse(BehaviorControlCenterCodec.Build(
				BehaviorAcks.HitResultAck(Convert.FromHexString(CunningStrikeFinisherRequest), 0x0131B54F, 0x5C, 0x000218AF, 0x16B0, SwingDirection.Overhead,
					comboStep: true, fatality: new BehaviorAcks.FatalityMark(0x003C7D46, 3)))).Tail);

			Assert.Equal(9, ours.Middle.Count);
			Assert.Equal(2u, ours.Middle[1]);
			Assert.Equal(0x30u, ours.Middle[3]);
			Assert.Equal(BehaviorAcks.DirectionAbility(SwingDirection.Overhead), ours.Middle[6]);
			Assert.Equal(0x003C7D46u, ours.Middle[7]);
			Assert.Equal(3u, ours.Middle[8]);
		}

		[Fact]
		public void HitResultAck_OnAComboStep_EchoesTheArgsAsRetailDoes()
		{
			var request = Convert.FromHexString(CunningStrikeFinisherRequest);

			var ack = BehaviorControlCenterCodec.Parse(BehaviorControlCenterCodec.Build(
				BehaviorAcks.HitResultAck(request, 0x0131B54F, 0x5C, 0x000218AF, 0x16B0, SwingDirection.Overhead, comboStep: true)));

			Assert.Equal(CunningStrikeFinisherAckArgs, Convert.ToHexStringLower(ack.Args));
		}

		// Retail's completion of a Vicious Strike I finisher (combo 225931; 1-10 barbarian, 05:42:34.547 c2s report /
		// 34.628 s2c answer): the report is the finisher's ack handed back with anim_random added, and the answer echoes
		// it at seq 0x000F with flags 10 -> 14 and a fresh anim_random (0x734E0FF0 here).
		private const string ViciousStrikeCompletionReport =
			"0000005d642cd3d60000c3500131b54f00020000000f0000002708b3c7021043184c20f98901280a3000388be50d40014801520808d086031080df0b581f6082010000" +
			"00003df1a9fd00000003000000020000000000000000000000c9000bbc47";

		private const string ViciousStrikeCompletionArgs = "08b3c7021043184c20f09fb89a07280e3000388be50d40014801520808d086031080df0b581f608201";

		// Sweep (combo 3536865; 1-10 barbarian, fr56310 -> fr56315): the report came 1.10 s after the request, whose
		// activation_time and recharge_time add up to 1.09 s.
		private const string ExpiredSweepReport =
			"0000005a642cd3d60000c3500131b54f00020000000f0000002808eefd0210a60118c80120bf71280a300038e1efd70140014801520808d0860310c8ac08581d6050000000003deb8520000000010000000000000000000000ca000bbc46";

		private const string ExpiredSweepAnswer =
			"642cd3d60000c3500131b54f000f0000000f0000002808eefd0210a60118c80120bf71280a300038e1efd70140014801520808d0860310c8ac08581d6050000000003deb8520000000010000000000000000000000ca000bbc46000000000000000000000000";

		[Fact]
		public void ExpiredReportEcho_MatchesRetailsAnswerToAReportPastTheRecharge()
		{
			Assert.Equal(ExpiredSweepAnswer, Convert.ToHexStringLower(BehaviorControlCenterCodec.Build(
				BehaviorAcks.ExpiredReportEcho(Convert.FromHexString(ExpiredSweepReport), 0x0131B54F))));
		}

		[Fact]
		public void ComboCompletionAck_EchoesTheReportAsRetailDoes()
		{
			var tail = new byte[] { 1, 2, 3 };

			var ack = BehaviorControlCenterCodec.Parse(BehaviorControlCenterCodec.Build(
				BehaviorAcks.ComboCompletionAck(Convert.FromHexString(ViciousStrikeCompletionReport), 0x0131B54F, 0x734E0FF0, tail)));

			Assert.Equal(0x000F, ack.Seq);
			Assert.Equal(0x0Fu, ack.BehaviorId);
			Assert.Equal(ViciousStrikeCompletionArgs, Convert.ToHexStringLower(ack.Args));
			Assert.Equal(tail, ack.Tail);
		}

		// Retail's abort of a Vicious Strike I finisher reported early (1-10 barbarian): the request (05:54:21.403)
		// carries activation_time 130, the report reaches the server 0.26 s later (21.665), and the answer (21.743) is
		// the report at seq 0x0007 with only anim_random replaced (0x05A6B6E4), and the ack's tail (21.487) verbatim.
		private const string ViciousStrikeEarlyReport =
			"00000053642cd3d60000c3500131b54f00020000000f0000001d08b3c7021033183920ced501280a3000388be50d40014801581f608201" +
			"000000003d8106250000000300000000000000000000000000000000000bbc47";

		private const string ViciousStrikeAbortRecord =
			"642cd3d60000c3500131b54f00070000000f0000001e08b3c7021033183920e4ed9a2d280a3000388be50d40014801581f608201" +
			"000000003d8106250000000300000000000000200000000000000000000bbc47000000000000000000000000";

		private const string ViciousStrikeAckTail =
			"000000003d8106250000000300000000000000200000000000000000000bbc47000000000000000000000000";

		[Fact]
		public void ComboReportAbort_MatchesRetailsAbortOfAnEarlyReport()
		{
			var abort = BehaviorControlCenterCodec.Build(BehaviorAcks.ComboReportAbort(Convert.FromHexString(ViciousStrikeEarlyReport), 0x0131B54F,
				0x05A6B6E4, Convert.FromHexString(ViciousStrikeAckTail)));

			Assert.Equal(ViciousStrikeAbortRecord, Convert.ToHexStringLower(abort));
		}

		[Fact]
		public void HitResultAck_OnAPlainSwing_CarriesNoComboHits()
		{
			var request = Convert.FromHexString(CunningStrikeFinisherRequest);

			var ack = BehaviorControlCenterCodec.Parse(BehaviorControlCenterCodec.Build(
				BehaviorAcks.HitResultAck(request, 0x0131B54F, 0x5C, 0x000218AF, 0x16B0, SwingDirection.Overhead)));

			Assert.False(ack.Args.FromProtobuf<CommandMessage>().ShouldSerializeComboAttackHits());
		}

		// Retail's landed unarmed swing (1-5 ranger: request fr6947, ack fr6949, completion report fr6966, completion
		// fr6971). The ack is the armed hit ack under behaviour 0x11, with the request's direction ability (Overhead,
		// 769099) echoed in middle word 5. The request's tail is the head of that same block.
		private const string UnarmedSwingRequest =
			"0000004a642cd3d60000c3500131b6620003000000110000001808c0c7021068280a3000520808d0860310a19b0b58406040" +
			"000000000000000000000001000000000000000000000000000bbc4b";

		private const string UnarmedHitAck =
			"642cd3d60000c3500131b6620004000000110000001b08c0c7021068188701280a3000520808d0860310a19b0b58406040" +
			"000000000000000000000001000000000000000000000000000bbc4b0000000000000000000000010000c3500002cda10000000006000000cb" +
			"0000001600000003000002fd000000030000000000000000";

		private const string UnarmedCompletionReport =
			"0000004d642cd3d60000c3500131b6620002000000110000001b08c0c7021068188701280a3000520808d0860310a19b0b58406040" +
			"000000000000000000000001000000000000000000000000000bbc4b";

		private const string UnarmedCompletion =
			"642cd3d60000c3500131b662000f000000110000001b08c0c7021068188701280e3000520808d0860310a19b0b58406040" +
			"000000000000000000000001000000000000000000000000000bbc4b0000000000000000000000010000c3500002cda10000000006000000cb" +
			"0000001600000003000002fd000000030000000000000000";

		// The two result words a punch's ack does not model, as offsets into the 41-byte record that closes a one-result
		// tail: the outcome after the direction (retail 0x16, unguarded) and K1 before the damage (retail 3). We send zero
		// and 1 there. K2 after the damage (offset 29) is pinned: retail's unarmed results all carry 3.
		private static readonly int[] UnmodelledResultWords = [17, 21];

		[Fact]
		public void UnarmedHitAck_MatchesRetail()
		{
			var built = BehaviorControlCenterCodec.Parse(BehaviorControlCenterCodec.Build(BehaviorAcks.HitResultAck(Convert.FromHexString(UnarmedSwingRequest),
				0x0131B662, 0x87, 0x0002CDA1, 0x2FD, SwingDirection.Overhead, behavior: BehaviorId.CombatUnarmed, directionAbility: 769099)));
			var retail = BehaviorControlCenterCodec.Parse(Convert.FromHexString(UnarmedHitAck));

			Assert.Equal(retail.Seq, built.Seq);
			Assert.Equal(retail.BehaviorId, built.BehaviorId);
			Assert.Equal(Convert.ToHexStringLower(retail.Args), Convert.ToHexStringLower(built.Args));

			// Byte-exact except the result's outcome and K1, which we do not model for a punch.
			var tail = built.Tail.ToArray();
			var record = tail.Length - 41;
			foreach (var offset in UnmodelledResultWords)
				retail.Tail.AsSpan(record + offset, 4).CopyTo(tail.AsSpan(record + offset));
			Assert.Equal(Convert.ToHexStringLower(retail.Tail), Convert.ToHexStringLower(tail));
		}

		[Fact]
		public void UnarmedCompletion_MatchesRetail()
		{
			var ackTail = BehaviorControlCenterCodec.Parse(Convert.FromHexString(UnarmedHitAck)).Tail;

			// The unarmed report carries no anim_random, and neither does retail's answer, so the random is unused.
			Assert.Equal(UnarmedCompletion, Convert.ToHexStringLower(BehaviorControlCenterCodec.Build(
				BehaviorAcks.ComboCompletionAck(Convert.FromHexString(UnarmedCompletionReport), 0x0131B662, 0x12345678, ackTail))));
		}

		// A finisher's result is outcome 7, retail's commonest finisher outcome; the client shows the player's own hit
		// number from this word, not from the DamageResult, so a finisher left at 0 shows its name and no number.
		[Fact]
		public void HitResultAck_OnAFinisher_CarriesTheFinisherOutcome()
		{
			var request = Convert.FromHexString(CunningStrikeFinisherRequest);

			var finisher = AttackResultBlockCodec.Parse(BehaviorControlCenterCodec.Parse(BehaviorControlCenterCodec.Build(
				BehaviorAcks.HitResultAck(request, 0x0131B54F, 0x5C, 0x000218AF, 0xFCB, SwingDirection.Overhead, comboStep: true, finisher: true))).Tail);
			var step = AttackResultBlockCodec.Parse(BehaviorControlCenterCodec.Parse(BehaviorControlCenterCodec.Build(
				BehaviorAcks.HitResultAck(request, 0x0131B54F, 0x5C, 0x000218AF, 0xFCB, SwingDirection.Overhead, comboStep: true))).Tail);

			Assert.Equal(7u, finisher.Results[0].Outcome);
			Assert.Equal(0xFCBu, finisher.Results[0].Damage);
			Assert.Equal(0u, step.Results[0].Outcome);
		}

		// Retail's Slave_1_AOE_2hb_Sweep_2 finisher request and ack (1-10 barbarian fr5187 / fr5193): the ack echoes the
		// request's middle words - the charge float, word 4 (0xCA) and the direction ability (769094) - and sets bit 5 of
		// word 2; each result names the school (3) the DamageResult states.
		private const string SweepFinisherRequest =
			"00000059642cd3d60000c3500131b54f00030000000f0000001f08eefd021018280a300038e1efd7014001520808d0860310bdd411581d6050" +
			"000000010000c35000046a3e3e991687000000010000000000000000000000ca000bbc46";

		[Fact]
		public void HitResultAck_OnAComboStep_EchoesTheRequestsMiddleAsRetailDoes()
		{
			var ack = AttackResultBlockCodec.Parse(BehaviorControlCenterCodec.Parse(BehaviorControlCenterCodec.Build(
				BehaviorAcks.HitResultAck(Convert.FromHexString(SweepFinisherRequest), 0x0131B54F, 0x1E, 0x46A3D, 3423, SwingDirection.UpperLeft,
					comboStep: true, finisher: true, school: 3))).Tail);

			Assert.Equal(new uint[] { 0x3E991687, 1, 0x20, 0, 0xCA, 769094, 0, 0 }, ack.Middle);
			Assert.Equal(3u, ack.Results[0].K2);
			Assert.Equal(7u, ack.Results[0].Outcome);
		}

		// A finisher's cleave secondaries carry the finisher outcome and the school too: both results of retail's Sweep
		// finisher are outcome 7, school 3.
		[Fact]
		public void HitResultAck_OnAFinisherThatCleaves_MarksEverySecondaryAsTheFinisher()
		{
			var ack = AttackResultBlockCodec.Parse(BehaviorControlCenterCodec.Parse(BehaviorControlCenterCodec.Build(
				BehaviorAcks.HitResultAck(Convert.FromHexString(SweepFinisherRequest), 0x0131B54F, 0x1E, 0x46A3D, 3423, SwingDirection.UpperLeft,
					comboStep: true, finisher: true, school: 3, splash: [new BehaviorAcks.SplashHit(0x46A3E, 1426)]))).Tail);

			Assert.Equal(2, ack.Results.Count);
			Assert.All(ack.Results, r => Assert.Equal(7u, r.Outcome));
			Assert.All(ack.Results, r => Assert.Equal(3u, r.K2));
			Assert.Equal(0x46A3Eu, ack.Targets.Single().Handle);
		}
	}
}
