using System;
using System.Linq;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Constants;
using Xunit;

namespace Faolan.Tests
{
	// The player stances: retail's answer to a `PerformSpecialAction` press is a player-addressed
	// `BehaviorControlCenterIIR`, and the client waits for it before the stance visibly takes. These are byte-exact
	// goldens against the records the corpus contains, re-derivable with
	// `--report player-actions --report-arg <selector>`.
	//
	// Two characters of two classes appear, which is the point: the animation action id is the character's and
	// everything else about the record is shared, so a golden on one class alone would not show which half varies.
	public class PlayerStanceCodecTests
	{
		private const uint Necro = 0x0802E5D4; // NecroL80, necromancer
		private const uint Hox = 0x1101B4F5; // Hakotep, Herald of Xotli

		// Search (selector 0x064) - the cleanest pairing in the corpus: four presses, four answers, identical apart
		// from the actor and the action id. flags 8, activation 159 and the five-byte zero tail are the same on both.
		[Theory]
		[InlineData("642CD3D60000C3500802E5D40004000000200000000D089DC802180628083000609F010000000000", Necro, 42013u, 6u)]
		[InlineData("642CD3D60000C3501101B4F50004000000200000000D08E39E03180528083000609F010000000000", Hox, 53091u, 5u)]
		public void SearchStance_MatchesTheCapturedRecord(string hex, uint actor, uint animAction, uint phase)
		{
			Assert.Equal(Bytes(hex), BehaviorControlCenterCodec.Build(BehaviorAnimations.SearchStance(actor, animAction, phase)));
		}

		// The one capture whose search tail leads with 01 rather than 00. It is passed rather than pinned: a single
		// differing sighting is a datum, not a constant, and a builder that could not produce it would be asserting
		// the zero is part of the record's identity.
		[Fact]
		public void SearchStance_CarriesTheLeadingTailByte()
		{
			Assert.Equal(Bytes("642CD3D60000C3500802E5D40004000000200000000D089DC802180628083000609F010100000000"), BehaviorControlCenterCodec.Build(BehaviorAnimations.SearchStance(Necro, 42013, 6, 1)));
		}

		// Hide, entering (selector 0x068). Unlike every other stance here the flags word is 10, the client's command
		// id is echoed back, and the four-byte tail is the shadow coverage the client itself reported a moment
		// earlier - 100 in both captures.
		[Theory]
		[InlineData("642CD3D60000C3500802E5D400040000001E0000000C089EC80210031805280A300000000064", Necro, 42014u, 5u, 3u)]
		[InlineData("642CD3D60000C3501101B4F500040000001E0000000C0881B60B10031803280A300000000064", Hox, 187137u, 3u, 3u)]
		public void SneakHideEnter_MatchesTheCapturedRecord(string hex, uint actor, uint animAction, uint phase, uint clientCommandId)
		{
			Assert.Equal(Bytes(hex), BehaviorControlCenterCodec.Build(BehaviorAnimations.SneakHideEnter(actor, animAction, phase, clientCommandId, 100)));
		}

		// Hide, leaving. The action id is not class-specific - both captured characters exit with the same one, which
		// is why it is a constant rather than a third per-class map.
		[Fact]
		public void SneakHideExit_MatchesTheCapturedRecord_AndIsNotClassSpecific()
		{
			Assert.Equal(Bytes("642CD3D60000C3500802E5D400040000001E0000000A08AAD6021807280830000000000000000000"),
				BehaviorControlCenterCodec.Build(BehaviorAnimations.SneakHideExit(Necro, StartingData.SneakHideExitAction, 7)));

			// Same id on the Herald, from a different capture and a different character - the asymmetry this test
			// exists for: the enter animation is the character's own sneak pose, the exit is the shared stand-up.
			Assert.Equal(43818u, StartingData.SneakHideExitAction);
		}

		// The per-class maps hold only the classes a capture shows, deliberately - the same call
		// StartingData.SpellweaveToggleAction makes. An unmapped class must be absent so the handler logs and does
		// nothing, rather than borrowing another class's animation and reading as working.
		[Fact]
		public void TheStanceActionMaps_HoldOnlyTheCapturedClasses()
		{
			Assert.Equal([ConanClass.Necromancer, ConanClass.HeraldOfXotli], StartingData.SearchStanceAction.Keys.Order());
			Assert.Equal([ConanClass.Necromancer, ConanClass.HeraldOfXotli], StartingData.SneakHideEnterAction.Keys.Order());
			Assert.DoesNotContain(ConanClass.Demonologist, StartingData.SearchStanceAction.Keys);
		}

		// Rest (selector 0x06A). Not a stance record at all - a self-cast of the `Resting` spell (3164147, "Recovering
		// health, mana, energy, and stamina"), which is why it rides slot 4 MagicAttack. The action id is the generic
		// cast animation shared with the Path of Asura recall, so unlike search and hide this one is neither class-
		// nor spell-specific: two classes, two captures, one id.
		[Theory]
		[InlineData("642CD3D60000C3500802E5D40004000000040000001808C0E80A180828083000520908D0860310D4CB8B4060821000000001003047F30100000000000000000000080200", Necro, 8u)]
		[InlineData("642CD3D60000C35001316E710004000000040000001808C0E80A181028083000520908D0860310F1DCC50960821000000001003047F30100000000000000000000080200", 0x01316E71u, 16u)]
		public void RestCast_MatchesTheCapturedRecord(string hex, uint actor, uint phase)
		{
			Assert.Equal(Bytes(hex), BehaviorControlCenterCodec.Build(BehaviorAnimations.RestCast(actor, phase)));
		}

		// A rest run to its full length ends with this complete, 20.5 s after its begin (13-15 barbarian capture frame
		// 6369; its begin, frame 6211, is the record above with seq 0x0004 and a last byte of 0).
		[Theory]
		[InlineData("642CD3D60000C3500131B54F000A000000040000001808C0E80A182528083000520908D0860310CFEAC60960821000000001003047F30100000000000000000000080201", 0x0131B54Fu, 0x25u)]
		public void RestComplete_MatchesTheCapturedRecord(string hex, uint actor, uint phase)
		{
			Assert.Equal(Bytes(hex), BehaviorControlCenterCodec.Build(BehaviorAnimations.RestCast(actor, phase, complete: true)));
		}

		// The weapon draw and sheathe (`--report weapon-stance`): a Transition whose tail opens with the stance pair, (4, 1)
		// to draw and (1, 4) to sheathe. The action is the weapon loadout's and the two timing words are the character's
		// sex: the same 2H blunt draw carries (47, 38) on the female barbarian and (56, 40) on a male dark templar, and the
		// 1H edge sheathe (45, 44) is a male ranger's. The 2H blunt pair is the draw a mob's engage brings and the sheathe
		// once the last mob is dead.
		[Theory]
		[InlineData("642CD3D60000C3500131B54F0004000000010000000E0883FE02180528083000582F60260000000400000001000000000000000000000000", 0x0131B54Fu, Sex.Female, 30014u, 5u, true)]
		[InlineData("642CD3D60000C3500131B54F0004000000010000000E0882FE02181228083000582360350000000100000004000000000000000000000000", 0x0131B54Fu, Sex.Female, 30014u, 0x12u, false)]
		[InlineData("642CD3D60000C3500131B54F0004000000010000000E08E2C702183128083000581B60400000000100000004000000000000000000000000", 0x0131B54Fu, Sex.Female, 30012u, 0x31u, false)]
		[InlineData("642CD3D60000C3500131B6950004000000010000000E0883FE02180528083000583860280000000400000001000000000000000000000000", 0x0131B695u, Sex.Male, 30014u, 5u, true)]
		[InlineData("642CD3D60000C3500131B6620004000000010000000F08D5C70218A20228083000582D602C0000000100000004000000000000000000000000", 0x0131B662u, Sex.Male, 30011u, 290u, false)]
		public void CombatStance_MatchesTheCapturedRecord(string hex, uint actor, Sex sex, uint mainHand, uint phase, bool draw)
		{
			var pair = CombatStances.For(mainHand, null, sex)!.Value;

			Assert.Equal(Bytes(hex), BehaviorControlCenterCodec.Build(BehaviorAnimations.CombatStance(actor, draw ? pair.Draw : pair.Sheathe, phase, draw)));
		}

		// A race dance's cast ends with two Transition records under one command number: the seq-0x0010 prepare (timing
		// 100/100, zero tail) and the begin into the dance stance, tail (stance, idle). Cimmerian on the 1-10 barbarian
		// (f67780/f67781), Aquilonian on the 1-5 priest of Mitra (f16056/f16057), Stygian on the multiclass punches
		// capture (f5787/f5788), Khitan on the multiclass level21-80_a capture (f39249/f39251).
		[Theory]
		[InlineData(4307375u, 0x0131B54Fu, Sex.Female, 0x0Fu, "642CD3D60000C3500131B54F0010000000010000000E08A2AA0E180F28083000586460640000000000000000000000000000000000000000",
			"642CD3D60000C3500131B54F0004000000010000000C08A2AA0E180F28083000604F0000005E00000001000000000000000000000000")]
		[InlineData(4307373u, 0x0131B5E2u, Sex.Female, 0x12Cu, "642CD3D60000C3500131B5E20010000000010000000F08E7A50B18AC0228083000586460640000000000000000000000000000000000000000",
			"642CD3D60000C3500131B5E20004000000010000000D08E7A50B18AC022808300060430000005F00000001000000000000000000000000")]
		[InlineData(4307374u, 0x0131B695u, Sex.Male, 0x5Eu, "642CD3D60000C3500131B6950010000000010000000E08A4AA0E185E28083000586460640000000000000000000000000000000000000000",
			"642CD3D60000C3500131B6950004000000010000000D08A4AA0E185E28083000608B010000006000000001000000000000000000000000")]
		[InlineData(4307372u, 0x0C0461A8u, Sex.Male, 0x32u, "642CD3D60000C3500C0461A80010000000010000000E08A3AA0E183228083000586460640000000000000000000000000000000000000000",
			"642CD3D60000C3500C0461A80004000000010000000D08A3AA0E18322808300060AB010000006100000001000000000000000000000000")]
		public void DanceStance_MatchesTheCapturedRecords(uint danceSpell, uint actor, Sex sex, uint phase, string prepareHex, string enterHex)
		{
			var dance = DanceStances.ForSpell(danceSpell)!.Value;

			Assert.Equal(Bytes(prepareHex), BehaviorControlCenterCodec.Build(BehaviorAnimations.DanceStancePrepare(actor, dance, phase)));
			Assert.Equal(Bytes(enterHex), BehaviorControlCenterCodec.Build(BehaviorAnimations.DanceStanceEnter(actor, dance, sex, phase)));
		}

		// The other sex of each dance, off dancers other players watched (a watcher never gets the prepare): Cimmerian male
		// (NecroL80 chat-annotated-3 f21388), Stygian and Khitan female (the same dancer, tempest of set level80_3_h f336206
		// and f337098), and a second female Khitan (ranger level1_20260808-1843 f51254).
		[Theory]
		[InlineData(4307375u, 0x02166797u, Sex.Male, 0x605u, "642CD3D60000C350021667970004000000010000000E08A2AA0E18850C280830006083010000005E00000001000000000000000000000000")]
		[InlineData(4307374u, 0x01318536u, Sex.Female, 0x36Cu, "642CD3D60000C350013185360004000000010000000E08A4AA0E18EC0628083000609F010000006000000001000000000000000000000000")]
		[InlineData(4307372u, 0x01318536u, Sex.Female, 0x36Fu, "642CD3D60000C350013185360004000000010000000E08A3AA0E18EF0628083000609F010000006100000001000000000000000000000000")]
		[InlineData(4307372u, 0x013188DFu, Sex.Female, 0x0Cu, "642CD3D60000C350013188DF0004000000010000000D08A3AA0E180C28083000609F010000006100000001000000000000000000000000")]
		public void DanceStanceEnter_TimesTheDanceBySex(uint danceSpell, uint actor, Sex sex, uint phase, string enterHex)
		{
			var dance = DanceStances.ForSpell(danceSpell)!.Value;

			Assert.Equal(Bytes(enterHex), BehaviorControlCenterCodec.Build(BehaviorAnimations.DanceStanceEnter(actor, dance, sex, phase)));
		}

		// The male Aquilonian dance was only captured on NPCs, two Aquilonian Folk Dancers (assassin level80_20260811-1657_i
		// f654968). Their record is the player's with an NPC's flags word, 0x18 where a player's is 8.
		[Fact]
		public void DanceStanceEnter_MaleAquilonian_MatchesTheCapturedDancerButForItsNpcFlags()
		{
			const string captured = "642CD3D60000C350000197240004000000010000000E08E7A50B180228183000580160620000005F00000001000000000000000000000000";
			var dance = DanceStances.ForSpell(4307373)!.Value;

			Assert.Equal(Bytes(captured.Replace("18022818", "18022808")), BehaviorControlCenterCodec.Build(BehaviorAnimations.DanceStanceEnter(0x00019724, dance, Sex.Male, 2)));
		}

		// Every race dance has a stance, and nothing else does: a spell that is not a dance resolves as before.
		[Fact]
		public void DanceStances_CoverExactlyTheRaceDances()
		{
			Assert.All(StartingData.RaceDance.Values, spell => Assert.NotNull(DanceStances.ForSpell(spell)));
			Assert.Null(DanceStances.ForSpell(3164147)); // Resting
		}

		// Only the loadouts and sexes a capture shows have a pair, so nothing is sent rather than another weapon's or
		// another body's animation.
		[Fact]
		public void CombatStances_HoldOnlyTheCapturedLoadouts()
		{
			Assert.Equal(48899u, CombatStances.For(30044, null, Sex.Male)!.Value.Draw.Action); // a staff draws like a 2H blunt
			Assert.Equal(41942u, CombatStances.For(30011, 30013, Sex.Female)!.Value.Sheathe.Action); // 1H edge with a 1H off hand
			Assert.Equal(41941u, CombatStances.For(30011, null, Sex.Female)!.Value.Sheathe.Action); // 1H edge alone
			Assert.Equal(41953u, CombatStances.For(30013, null, Sex.Female)!.Value.Sheathe.Action); // 1H blunt alone
			Assert.Equal(42047u, CombatStances.For(null, null, Sex.Male)!.Value.Draw.Action); // both hands empty
			Assert.Null(CombatStances.For(30016, null, Sex.Male)); // a polearm: no capture
			Assert.Equal(CombatStances.For(30015, null, Sex.Male), CombatStances.For(30015, 30009, Sex.Male)); // a focus off hand plays as an empty one
			Assert.Equal(new StanceTransition(41949, 35, 50), CombatStances.For(30015, null, Sex.Male)!.Value.Sheathe);
			Assert.Equal(new StanceTransition(49737, 43, 45), CombatStances.For(30015, 30015, Sex.Male)!.Value.Sheathe); // two daggers
			Assert.Equal(new StanceTransition(134509, 39, 52), CombatStances.For(30013, 30005, Sex.Female)!.Value.Draw); // 1H blunt and shield
			Assert.Null(CombatStances.For(30011, 30005, Sex.Female)); // 1H edge and shield: only its sheathe is captured
			Assert.Null(CombatStances.For(30015, 30015, Sex.Female)); // a female's two daggers: no capture
			Assert.Null(CombatStances.For(30012, null, Sex.Male)); // a male 2H edge: only its sheathe is captured
			Assert.Null(CombatStances.For(null, null, Sex.Female)); // a female empty-handed: no capture
		}

		// The timing words follow the sex, not the weapon: the same action carries a different pair on each body.
		[Fact]
		public void CombatStances_TimeTheSameActionBySex()
		{
			var male = CombatStances.For(30011, null, Sex.Male)!.Value;
			var female = CombatStances.For(30011, null, Sex.Female)!.Value;

			Assert.Equal(male.Draw.Action, female.Draw.Action);
			Assert.Equal(new StanceTransition(42027, 38, 42), male.Draw);
			Assert.Equal(new StanceTransition(42027, 51, 43), female.Draw);
		}

		private static byte[] Bytes(string hex)
		{
			return Convert.FromHexString(hex);
		}
	}
}
