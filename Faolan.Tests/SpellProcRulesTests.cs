using System;
using System.Collections.Generic;
using System.Linq;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.GameServer.Combat;
using Xunit;

namespace Faolan.Tests
{
	// The buff-carried procs: which of a running buff's AddProc rows a weapon hit reaches, and the stance records retail
	// answers the Blood Rage button with.
	public class SpellProcRulesTests
	{
		private const uint BloodRage = 1093373;
		private const uint BloodRageProc = 1093382;

		// Blood Rage's six AddProc elements as the importer reads them out of spell record 1093373: one rung per rank of
		// feat 122400..122404, 15 procs a minute untrained and one more per rank.
		private static readonly IReadOnlyDictionary<uint, SpellProc[]> BloodRageProcs = new Dictionary<uint, SpellProc[]>
		{
			[BloodRage] =
			[
				Rung(0, 15, null, 122400),
				Rung(1, 16, 122400, 122401),
				Rung(2, 17, 122401, 122402),
				Rung(3, 18, 122402, 122403),
				Rung(4, 19, 122403, 122404),
				Rung(5, 20, 122404, null)
			]
		};

		private static SpellProc Rung(int sequence, int rate, uint? required, uint? excluded)
		{
			return new SpellProc
			{
				SpellId = BloodRage, Sequence = sequence, SelfSpellId = BloodRageProc, Trigger = (uint)FeatProcTrigger.Damage, Flags = 3,
				ProcsPerMinute = rate, RequiredFeatId = required, ExcludedFeatId = excluded
			};
		}

		[Theory]
		[InlineData(new uint[0], 15)]
		[InlineData(new uint[] { 122400 }, 16)]
		[InlineData(new uint[] { 122400, 122401, 122402 }, 18)]
		[InlineData(new uint[] { 122400, 122401, 122402, 122403, 122404 }, 20)]
		public void TheFeatGates_LeaveExactlyOneRung(uint[] feats, int expectedRate)
		{
			var reached = ProcRules.ForWeaponHit(BloodRageProcs, [BloodRage], feats.ToHashSet()).ToList();

			var rung = Assert.Single(reached);
			Assert.Equal(expectedRate, rung.ProcsPerMinute);
			Assert.Equal(BloodRageProc, rung.SelfSpellId);
		}

		[Fact]
		public void NoProc_WithoutTheBuffRunning()
		{
			Assert.Empty(ProcRules.ForWeaponHit(BloodRageProcs, [4087170u], new HashSet<uint>()));
		}

		[Fact]
		public void AGettingProcOrASpellTrigger_IsNotAWeaponHitProc()
		{
			var procs = new Dictionary<uint, SpellProc[]>
			{
				[1] =
				[
					new SpellProc { SpellId = 1, Sequence = 0, SelfSpellId = 10, Trigger = (uint)FeatProcTrigger.Hit, ProcsPerMinute = 10, Getting = true },
					new SpellProc { SpellId = 1, Sequence = 1, SelfSpellId = 11, Trigger = (uint)FeatProcTrigger.SpellDamage, ProcsPerMinute = 10 },
					new SpellProc { SpellId = 1, Sequence = 2, SelfSpellId = 12, Trigger = (uint)FeatProcTrigger.Hit, ProcsPerMinute = 10 }
				]
			};

			Assert.Equal(12u, Assert.Single(ProcRules.ForWeaponHit(procs, [1u], new HashSet<uint>())).SelfSpellId);
		}

		// Retail's three stance StatIIRs in the frame that answers the Blood Rage button: CombatStance cleared, then set
		// to the stance spell, then CombatFlags 8, all on base byte 0.
		// [V2: Captchabarb_rogue-barbarian_login_level13-15.tshark.json fr16733]
		[Theory]
		[InlineData(0x000F4242u, 0u, "f98e10b30000c3500131b54f00000f424200000000")]
		[InlineData(0x000F4242u, BloodRage, "f98e10b30000c3500131b54f00000f42420010aefd")]
		[InlineData(0x0000040Eu, 8u, "f98e10b30000c3500131b54f000000040e00000008")]
		public void TheStanceStatRecords_MatchTheCapturedBytes(uint stat, uint value, string expected)
		{
			Assert.Equal(expected, Convert.ToHexStringLower(StatCodec.Build(StatIirs.ForCharacter(0x0131B54F, stat, value, env: 0x00))));
		}

		// The stat records a fresh press sends, in order.
		// [V2: Captchabarb_rogue-barbarian_login_level13-15.tshark.json fr16733]
		[Fact]
		public void AFreshPress_SendsTheCapturedStatRecords()
		{
			Assert.Equal(
			[
				"f98e10b30000c3500131b54f00000f424200000000",
				"f98e10b30000c3500131b54f00000f42420010aefd",
				"f98e10b30000c3500131b54f000000040e00000008"
			], StanceService.StanceStatRecords(0x0131B54F, BloodRage, inStance: false).Select(Convert.ToHexStringLower));
		}

		// Pressed again with Blood Rage already running, retail first clears CombatFlags, then sends the fresh records.
		// [V2: Captchabarb_rogue-barbarian_login_level20-21.tshark.json fr13952 -> fr13955, Blood Rage on since fr3348]
		[Fact]
		public void ARePressInTheStance_FirstClearsCombatFlags()
		{
			Assert.Equal(
			[
				"f98e10b30000c3500131b54f000000040e00000000",
				"f98e10b30000c3500131b54f00000f424200000000",
				"f98e10b30000c3500131b54f00000f42420010aefd",
				"f98e10b30000c3500131b54f000000040e00000008"
			], StanceService.StanceStatRecords(0x0131B54F, BloodRage, inStance: true).Select(Convert.ToHexStringLower));
		}

		// A restored Blood Rage goes out after its CombatFlags record; no other buff carries one.
		// [V2: Captchabarb_rogue-barbarian_login_level15-17.tshark.json fr775 0x40E = 8 then MagicBuffIIR 1093373]
		[Fact]
		public void OnlyAStanceBuff_CarriesCombatFlags()
		{
			Assert.Equal(8u, StanceService.CombatFlagsOf(BloodRage));
			Assert.Null(StanceService.CombatFlagsOf(4061768));
			Assert.Equal("f98e10b30000c3500131b54f000000040e00000008", Convert.ToHexStringLower(StanceService.CombatFlagsRecord(0x0131B54F, 8)));
		}

		// Both stance buttons are locked for 5 s.
		// [V2: Captchabarb_rogue-barbarian_login_level13-15.tshark.json fr16733 DispatchLockTemplate 0010af0740a00000 and 0010aeef40a00000]
		[Theory]
		[InlineData(1093383u, "0010af0740a00000")]
		[InlineData(1093359u, "0010aeef40a00000")]
		public void TheStanceButtonLocks_MatchTheCapturedBytes(uint template, string expected)
		{
			Assert.Equal(expected, Convert.ToHexStringLower(LockTemplateCodec.Build(template, 5f)));
		}

		[Fact]
		public void TheBloodRageButton_IsSelector0x1A()
		{
			Assert.Equal(0x1Au, StanceService.BloodRageStanceAction);
		}
	}
}
