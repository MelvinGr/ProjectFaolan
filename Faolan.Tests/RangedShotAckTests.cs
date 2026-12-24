using System;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Protobuf;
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

		private const uint Crossbowman = 0x0FD308D9;

		// A level 80 bear shaman's crossbow, 2026-11-20 22:01: the client's report on a shot and retail's answer to it. The
		// shot's activation_time is 1.14 s. fr30076 (request) -> fr30098 (begin) -> fr30290 (report, 1.48 s after the
		// request) -> fr30363 (completion).
		private const string LateReportBegin =
			"00000082642cd3d60000c3500fd308d90004000000100000001a08be8d05104e1837280a3000520808d0860310eabd0258326072000000000000000000000001000000000000000000000000000bbc4b0000000000000000000000010000c35000009eea0000000006000000cb000000000000000100005c3100000002000000000000000000";

		private const string LateReport =
			"0000004d642cd3d60000c3500fd308d90002000000100000001a08be8d05104e1837280a3000520808d0860310eabd0258326072000000000000000000000001000000000000000000000000000bbc4b00";

		private const string LateReportCompletion =
			"00000082642cd3d60000c3500fd308d9000f000000100000001a08be8d05104e1837280e3000520808d0860310eabd0258326072000000000000000000000001000000000000000000000000000bbc4b0000000000000000000000010000c35000009eea0000000006000000cb000000000000000100005c3100000002000000000000000000";

		// fr44417 (begin) -> fr44460 (report, 0.59 s after the request) -> fr44532 (abort).
		private const string EarlyReportBegin =
			"00000083642cd3d60000c3500fd308d90004000000100000001b08be8d0510c201186a280a3000520808d0860310eabd0258326072000000003d978d5000000001000000000000000000000000000bbc4b0000000000000000000000010000c35000009eea0000000006000000cb0000000000000001000069f500000002000000000000000000";

		private const string EarlyReport =
			"0000004e642cd3d60000c3500fd308d90002000000100000001b08be8d0510c201186a280a3000520808d0860310eabd0258326072000000003d978d5000000001000000000000000000000000000bbc4b00";

		private const string EarlyReportAbort =
			"00000083642cd3d60000c3500fd308d90007000000100000001b08be8d0510c201186a280a3000520808d0860310eabd0258326072000000003d978d5000000001000000000000000000000000000bbc4b0000000000000000000000010000c35000009eea0000000006000000cb0000000000000001000069f500000002000000000000000000";

		// fr79046 (report) -> fr79097 (begin, command number 0x101) -> fr79103 (abort): the client reported before the begin
		// reached it, so the report states no command number and the abort does.
		private const string UnnumberedReport =
			"0000004c642cd3d60000c3500fd308d90002000000100000001908be8d05109405280a3000520808d0860310fabd0258326072000000003e7be76d00000001000000000000000000000000000bbc4b00";

		private const string UnnumberedReportBegin =
			"00000084642cd3d60000c3500fd308d90004000000100000001c08be8d05109405188102280a3000520808d0860310fabd0258326072000000003e7be76d00000001000000000000000000000000000bbc4b0000000000000000000000010000c35000009efa0000000006000000cb000000000000000200005fc100000002000000000000000000";

		private const string UnnumberedReportAbort =
			"00000084642cd3d60000c3500fd308d90007000000100000001c08be8d05109405188102280a3000520808d0860310fabd0258326072000000003e7be76d00000001000000000000000000000000000bbc4b0000000000000000000000010000c35000009efa0000000006000000cb000000000000000200005fc100000002000000000000000000";

		// Another player's Linebreaker (combo 4621106) as a bystander receives it, in the level 80 necromancer capture of
		// 2026-11-28, part j: fr451495 (begin) -> fr451546 (abort, 0.39 s later).
		private const string BystanderComboBegin =
			"00000088642cd3d60000c3500131af3c0004000000100000002008f9df04102b1836280a300038b2869a02520808d086031097ac075840608b01000000003ea147af00000001000000200000000000000000000000000000000000000000000000010000c3500001d6170000000006000000cb0000000700000001000089f300000002000000000000000000";

		private const string BystanderComboAbort =
			"0000008e642cd3d60000c3500131af3c0007000000100000002608f9df04102b18362085d2baba06280a300038b2869a02520808d086031097ac075840608b01000000003ea147af00000001000000200000000000000000000000000000000000000000000000010000c3500001d6170000000006000000cb0000000700000001000089f300000002000000000000000000";

		[Fact]
		public void ReportAfterTheActivationTime_IsAnsweredWithTheCompletion()
		{
			var completion = BehaviorAcks.ComboCompletionAck(Convert.FromHexString(LateReport), Crossbowman, 0x12345678, TailOf(LateReportBegin), 0x37);

			Assert.Equal(Body(LateReportCompletion), Convert.ToHexString(BehaviorControlCenterCodec.Build(completion)).ToLowerInvariant());
		}

		[Theory]
		[InlineData(EarlyReport, EarlyReportBegin, 0x6Au, EarlyReportAbort)]
		[InlineData(UnnumberedReport, UnnumberedReportBegin, 0x101u, UnnumberedReportAbort)]
		public void ReportBeforeTheActivationTime_IsAnsweredWithTheAbort(string report, string begin, uint commandNumber, string expected)
		{
			var abort = BehaviorAcks.ComboReportAbort(Convert.FromHexString(report), Crossbowman, 0x12345678, TailOf(begin), commandNumber);

			Assert.Equal(Body(expected), Convert.ToHexString(BehaviorControlCenterCodec.Build(abort)).ToLowerInvariant());
		}

		/// <summary>
		///     The report itself never reaches a bystander, so it is rebuilt here from the begin, as the client does: its
		///     args with an <c>anim_random</c> of the client's own.
		/// </summary>
		[Fact]
		public void AComboShotsAbort_IsItsBeginWithAFreshAnimRandom()
		{
			var begin = BehaviorControlCenterCodec.Parse(Convert.FromHexString(BystanderComboBegin).AsSpan(4));
			var retail = BehaviorControlCenterCodec.Parse(Convert.FromHexString(BystanderComboAbort).AsSpan(4));
			var args = begin.Args.FromProtobuf<CommandMessage>();
			args.AnimRandom = 1;
			byte[] report = [0, 0, 0, 0, .. BehaviorControlCenterCodec.Build(begin with { Seq = 0x0002, Args = args.ToProtobuf() })];

			var abort = BehaviorAcks.ComboReportAbort(report, begin.Actor, retail.Args.FromProtobuf<CommandMessage>().AnimRandom, begin.Tail, 0x36);

			Assert.Equal(Body(BystanderComboAbort), Convert.ToHexString(BehaviorControlCenterCodec.Build(abort)).ToLowerInvariant());
		}

		// The 1-12 ranger capture's own bow combos. Bleeding Puncture I (combo 3154600, activation 1.35 s, recharge 0.62 s):
		// fr45709 (begin) -> fr45740 (report, 1.86 s after the request) -> fr45744 (completion).
		private const string BleedingPunctureBegin =
			"00000088642cd3d60000c3500f4a7b0f0004000000100000002008f7df0410301848280a300038a8c5c001520808d0860310bdc801583e608701000000003f96041a00000001000000200000000000000000000000000000000000000000000000010000c3500000643d0000000006000000c90000000700000002000008ed00000002000000000000000000";

		private const string BleedingPunctureReport =
			"00000056642cd3d60000c3500f4a7b0f0002000000100000002308f7df041030184820a251280a300038a8c5c001520808d0860310bdc801583e608701000000003f96041a000000010000000000000000000000000000000000";

		private const string BleedingPunctureCompletion =
			"0000008d642cd3d60000c3500f4a7b0f000f000000100000002508f7df041030184820eabcf619280e300038a8c5c001520808d0860310bdc801583e608701000000003f96041a00000001000000200000000000000000000000000000000000000000000000010000c3500000643d0000000006000000c90000000700000002000008ed00000002000000000000000000";

		// Piercing Shot I (combo 4621180, activation 1.39 s, recharge 0.64 s): fr172520 (begin) -> fr172541 (report, 1.97 s
		// after the request) -> fr172546 (completion).
		private const string PiercingShotBegin =
			"00000088642cd3d60000c3500f4a7b0f0004000000100000002008f9df0410421863280a300038fc869a02520808d086031081800e5840608b01000000003f8ba5e400000001000000300000000000000000000000000000000000000000000000010000c350000380010000000006000000cb0000000600000003000058a200000002000000000000000000";

		private const string PiercingShotReport =
			"00000056642cd3d60000c3500f4a7b0f0002000000100000002308f9df041042186320a66a280a300038fc869a02520808d086031081800e5840608b01000000003f8ba5e4000000010000000000000000000000000000000000";

		private const string PiercingShotCompletion =
			"0000008d642cd3d60000c3500f4a7b0f000f000000100000002508f9df041042186320cbf5bd11280e300038fc869a02520808d086031081800e5840608b01000000003f8ba5e400000001000000300000000000000000000000000000000000000000000000010000c350000380010000000006000000cb0000000600000003000058a200000002000000000000000000";

		// Piercing Shot I again: fr170297 (report, 2.00 s after the request) -> fr170301 (echo).
		private const string ExpiredReport =
			"00000056642cd3d60000c3500f4a7b0f0002000000100000002308f9df041026183a20f079280a300038fc869a02520808d086031089800e5840608b01000000003ecb4393000000010000000000000000000000000000000000";

		private const string ExpiredReportAnswer =
			"00000062642cd3d60000c3500f4a7b0f000f000000100000002308f9df041026183a20f079280a300038fc869a02520808d086031089800e5840608b01000000003ecb4393000000010000000000000000000000000000000000000000000000000000000000";

		// Pin Down I (combo 3154601, activation 1.00 s): the begin -> fr71115 (report, 0.69 s after the request) -> fr71119 (abort).
		private const string PinDownBegin =
			"00000054642cd3d60000c3500f4a7b0f0004000000100000001508f6df0410051808280a300038a9c5c00158276064000000003efbe76e000000010000002000000000000000000000000000000000000000000000000000";

		private const string PinDownReport =
			"0000004b642cd3d60000c3500f4a7b0f0002000000100000001808f6df0410051808208d51280a300038a9c5c00158276064000000003efbe76e000000010000000000000000000000000000000000";

		private const string PinDownAbort =
			"0000005a642cd3d60000c3500f4a7b0f0007000000100000001b08f6df0410051808208efb99d204280a300038a9c5c00158276064000000003efbe76e000000010000002000000000000000000000000000000000000000000000000000";

		private const uint Ranger = 0x0F4A7B0F;

		[Theory]
		[InlineData(BleedingPunctureReport, BleedingPunctureBegin, 0x48u, 54369898u, BleedingPunctureCompletion)]
		[InlineData(PiercingShotReport, PiercingShotBegin, 0x63u, 36666059u, PiercingShotCompletion)]
		public void AComboShotsLateReport_IsAnsweredWithTheCompletion(string report, string begin, uint commandNumber, uint animRandom, string expected)
		{
			var completion = BehaviorAcks.ComboCompletionAck(Convert.FromHexString(report), Ranger, animRandom, TailOf(begin), commandNumber);

			Assert.Equal(Body(expected), Convert.ToHexString(BehaviorControlCenterCodec.Build(completion)).ToLowerInvariant());
		}

		[Fact]
		public void AComboShotsReportPastItsRecharge_IsEchoed()
		{
			var echo = BehaviorAcks.ExpiredReportEcho(Convert.FromHexString(ExpiredReport), Ranger);

			Assert.Equal(Body(ExpiredReportAnswer), Convert.ToHexString(BehaviorControlCenterCodec.Build(echo)).ToLowerInvariant());
		}

		[Fact]
		public void AComboShotsEarlyReport_IsAnsweredWithTheAbort()
		{
			var abort = BehaviorAcks.ComboReportAbort(Convert.FromHexString(PinDownReport), Ranger, 1246133646, TailOf(PinDownBegin), 8);

			Assert.Equal(Body(PinDownAbort), Convert.ToHexString(BehaviorControlCenterCodec.Build(abort)).ToLowerInvariant());
		}

		private static byte[] TailOf(string record)
		{
			return BehaviorControlCenterCodec.Parse(Convert.FromHexString(record).AsSpan(4)).Tail;
		}

		// The reply hex without its u32 length prefix, which the codec does not write.
		private static string Body(string reply)
		{
			return reply[8..];
		}
	}
}
