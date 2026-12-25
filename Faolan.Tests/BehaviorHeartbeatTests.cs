using System;
using Faolan.Core.Network.Codecs.Combat;
using Xunit;

namespace Faolan.Tests
{
	// Byte-exact construct of the short-form BehaviorControlCenterIIR idle/AI heartbeat vs the captured pulses
	// in NecroL80_..._leave_king_conan_castle-Dismount.pcapng (frame 105). Actor + monotonic tick are the only variables.
	public class BehaviorHeartbeatTests
	{
		[Fact]
		public void Build_MultiByteTick_WidensPayloadLen()
		{
			// tick 300 (> 127) a 2-byte varint (ac 02) payload len 0x0b, matching the ticket's frame-86 sample shape.
			var bytes = BehaviorControlCenterCodec.Build(BehaviorAnimations.Heartbeat(0x00008322, 300));
			Assert.Equal("642cd3d60000c350000083220004000000070000000b08c5c30218ac0228183000", Convert.ToHexStringLower(bytes));
		}

		[Fact]
		public void Build_Tick1_MatchesCapture()
		{
			// frame 105: actor 0x00008322, tick 1 (payload len 0x0a).
			var bytes = BehaviorControlCenterCodec.Build(BehaviorAnimations.Heartbeat(0x00008322, 1));
			Assert.Equal("642cd3d60000c350000083220004000000070000000a08c5c302180128183000", Convert.ToHexStringLower(bytes));
		}

		[Fact]
		public void BuildSitDownAndStandUp_MatchCapture()
		{
			// One creature of the level 5-10 bear shaman capture, sitting down and getting up again.
			Assert.Equal("642cd3d60000c350000343330004000000010000000d08a9c802181b2818300060d4020000000900000001000000000000000000000000",
				Convert.ToHexStringLower(BehaviorControlCenterCodec.Build(BehaviorAnimations.SitDown(0x00034333, 27))));
			Assert.Equal("642cd3d60000c350000343330004000000010000000a08bfc9021811281830000000000100000009000000000000000000000000",
				Convert.ToHexStringLower(BehaviorControlCenterCodec.Build(BehaviorAnimations.StandUp(0x00034333, 17))));
		}

		[Fact]
		public void BuildCombatIdle_MatchesCapture()
		{
			Assert.Equal("642cd3d60000c350000349550004000000070000000a08e2c302180228183000",
				Convert.ToHexStringLower(BehaviorControlCenterCodec.Build(BehaviorAnimations.CombatIdle(0x00034955, 2))));
		}

		[Fact]
		public void BuildAmbientEmote_MatchesCapture()
		{
			// The recurring ambient animation, which is a different command from the heartbeat above -
			// BehaviorId.Emote (0x05), a per-creature animation id rather than the one fixed idle, and the animation's
			// own length in `activation_time`. Frame 90 of NecroL80_..._chat-annotated-3: actor 0x000304ED, animation
			// 42115, tick 4, 3580 centiseconds.
			var bytes = BehaviorControlCenterCodec.Build(BehaviorAnimations.AmbientEmote(0x000304ED, 42115, 4, 3580));
			Assert.Equal("642cd3d60000c350000304ed0004000000050000000d0883c90218042818300060fc1b", Convert.ToHexStringLower(bytes));
		}
	}
}
