using System;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Combat;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     Locks <see cref="BehaviorAcks.RangedHitAck" /> byte-exact against a player's bow shots in the 1-5 ranger capture:
	///     the request, retail's begin and retail's complete. The client holds the draw until the complete arrives, so the
	///     pair is what releases it. Request/reply hex includes the leading u32 body length; the builder takes the
	///     length-prefixed request and the codec returns the reply without it.
	/// </summary>
	public class RangedShotAckTests
	{
		private const uint Player = 0x0131B662;

		// fr18724 -> fr18726 (begin) / fr18733 (complete): a plain Overhead shot at 0xBA06 for 2365, command number 0x4A.
		private const string PlainRequest =
			"0000004b642cd3d60000c3500131b6620003000000100000001808f9df04102f280a3000520808d086031086f40258536051000000000000000000000001000000000000000000000000000bbc4b00";

		private const string PlainBegin =
			"00000082642cd3d60000c3500131b6620004000000100000001a08f9df04102f184a280a3000520808d086031086f40258536051000000000000000000000001000000000000000000000000000bbc4b0000000000000000000000010000c3500000ba060000000006000000cb00000000000000030000093d00000002000000000000000000";

		private const string PlainComplete =
			"00000082642cd3d60000c3500131b662000a000000100000001a08f9df04102f184a280a3000520808d086031086f40258536051000000000000000000000001000000000000000000000000000bbc4b0000000000000000000000010000c3500000ba060000000006000000cb00000000000000030000093d00000002000000000000000000";

		// fr18829 -> fr18830 / fr18840: a shot that reached nobody, with a charge (word 0) to echo.
		private const string AirRequest =
			"0000004b642cd3d60000c3500131b6620003000000100000001808f9df041032280a3000520808d086031086f40258536051000000003ea7ef9d00000001000000000000000000000000000bbc4b00";

		private const string AirBegin =
			"0000004f642cd3d60000c3500131b6620004000000100000001008f9df041032184d280a300058536051000000003ea7ef9d00000001000000000000000000000000000bbc4b00000000000000000000000000";

		private const string AirComplete =
			"0000004f642cd3d60000c3500131b662000a000000100000001008f9df041032184d280a300058536051000000003ea7ef9d00000001000000000000000000000000000bbc4b00000000000000000000000000";

		// fr18947 -> fr18951 / fr18971: a combo shot (Bleeding Puncture I) from the Upper Left at 0xBA07 for 2613; the
		// complete carries anim_random 2082617238.
		private const string ComboRequest =
			"00000051642cd3d60000c3500131b6620003000000100000001e08f7df041036280a300038a8c5c001520808d086031087f402583e608701000000003e9ba5e3000000010000000000000000000000000000000000";

		private const string ComboBegin =
			"00000088642cd3d60000c3500131b6620004000000100000002008f7df0410361851280a300038a8c5c001520808d086031087f402583e608701000000003e9ba5e300000001000000200000000000000000000000000000000000000000000000010000c3500000ba070000000006000000c9000000070000000200000a3500000002000000000000000000";

		private const string ComboComplete =
			"0000008e642cd3d60000c3500131b662000a000000100000002608f7df04103618512096ef88e107280a300038a8c5c001520808d086031087f402583e608701000000003e9ba5e300000001000000200000000000000000000000000000000000000000000000010000c3500000ba070000000006000000c9000000070000000200000a3500000002000000000000000000";

		[Theory]
		[InlineData(BehaviorAnimations.RangedBeginSeq, PlainBegin)]
		[InlineData(BehaviorAnimations.RangedCompleteSeq, PlainComplete)]
		public void PlainShot_MatchesCapture(ushort seq, string expected)
		{
			var ack = BehaviorAcks.RangedHitAck(Convert.FromHexString(PlainRequest), Player, 0x4A, seq, 0xBA06, 0x93D, SwingDirection.Overhead, false);

			Assert.Equal(Body(expected), Convert.ToHexString(BehaviorControlCenterCodec.Build(ack)).ToLowerInvariant());
		}

		[Theory]
		[InlineData(BehaviorAnimations.RangedBeginSeq, AirBegin)]
		[InlineData(BehaviorAnimations.RangedCompleteSeq, AirComplete)]
		public void ShotThatReachesNobody_IsStillAPair_WithNoResultAndNoTarget(ushort seq, string expected)
		{
			var ack = BehaviorAcks.RangedHitAck(Convert.FromHexString(AirRequest), Player, 0x4D, seq, 0, 0, SwingDirection.Overhead, false);

			Assert.Equal(Body(expected), Convert.ToHexString(BehaviorControlCenterCodec.Build(ack)).ToLowerInvariant());
		}

		[Fact]
		public void ComboShot_MatchesCapture_AndItsCompleteCarriesAnimRandom()
		{
			var request = Convert.FromHexString(ComboRequest);

			var begin = BehaviorAcks.RangedHitAck(request, Player, 0x51, BehaviorAnimations.RangedBeginSeq, 0xBA07, 0xA35, SwingDirection.UpperLeft, true);
			var complete = BehaviorAcks.RangedHitAck(request, Player, 0x51, BehaviorAnimations.RangedCompleteSeq, 0xBA07, 0xA35, SwingDirection.UpperLeft, true, 2082617238);

			Assert.Equal(Body(ComboBegin), Convert.ToHexString(BehaviorControlCenterCodec.Build(begin)).ToLowerInvariant());
			Assert.Equal(Body(ComboComplete), Convert.ToHexString(BehaviorControlCenterCodec.Build(complete)).ToLowerInvariant());
		}

		[Theory]
		[InlineData(SwingDirection.UpperLeft, 2u)]
		[InlineData(SwingDirection.UpperRight, 1u)]
		[InlineData(SwingDirection.Overhead, 3u)]
		public void ResultWord_FollowsTheDirection(SwingDirection direction, uint expected)
		{
			Assert.Equal(expected, BehaviorAcks.DirectionK1(direction));
		}

		// The reply hex without its u32 length prefix, which the codec does not write.
		private static string Body(string reply)
		{
			return reply[8..];
		}
	}
}
