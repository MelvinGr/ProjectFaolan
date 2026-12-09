using System;
using System.Linq;
using Faolan.Core.Database;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.World;
using Faolan.GameServer.Combat;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Faolan.Tests
{
	// A melee fatality is announced in the killing combo finisher's ack: middle words 6/7 of its hit-result block name
	// the client's fatality group (RDB 1010219) and the finisher's position in it, and word 2 sets bits 4/5. Without
	// them the client has no execution to play, and the kill reads as an ordinary death.
	public class FatalityExecutionTests
	{
		// 13-15 barbarian fr57002: the fatal ack's 81-byte tail, verbatim - no targets, the 8-word middle (selector 1),
		// one result. Word 6 is 0x003C7D3F = 3964223 (Fatalitygroup_1H-Sword), word 7 is 1 (its first finisher).
		private const string CapturedFatalTail =
			"00000000" + "3e981060" + "00000001" + "00000030" + "00000000" + "000000c9" + "000bbc4b" + "003c7d3f" + "00000001" +
			"00000001" + "0000c35000020ae30100000006000000cb000000060000000300000ede000000010000000000000000";

		// The block's head: the target count, then the eight middle words at 4..36, then the result count at 36.
		private const int Word2 = 4 + 2 * 4, Word5 = 4 + 5 * 4, Word6 = 4 + 6 * 4, Word7 = 4 + 7 * 4, ResultCount = 4 + 8 * 4;

		// The first result's lead word sits after the count and the result's class and handle.
		private const int ResultLead = ResultCount + 4 + 8;

		// Words 0 (the charge float) and 4 (never read) and the result record's undecoded codes are not what makes a
		// fatality, and this server sends its own values there for every swing; the words that do - the finisher, and
		// word 5's direction ability, which every captured fatal ack names - and the framing around them must sit
		// exactly where retail's do.
		[Fact]
		public void FatalAck_PutsTheFinisherWhereRetailDoes()
		{
			var captured = Convert.FromHexString(CapturedFatalTail);
			var built = BehaviorAcks.HitResultBlock([], [BehaviorAcks.ExecutedResult(0x00020AE3, 0x0EDE, SwingDirection.Overhead)],
				fatality: new BehaviorAcks.FatalityMark(3964223, 1), directionAbility: BehaviorAcks.DirectionAbility(SwingDirection.Overhead));

			Assert.Equal(captured.Length, built.Length);
			Assert.Equal(captured.ReadU32Be(0), built.ReadU32Be(0));
			Assert.Equal(captured.ReadU32Be(Word2), built.ReadU32Be(Word2));
			Assert.Equal(captured.ReadU32Be(Word5), built.ReadU32Be(Word5));
			Assert.Equal(captured.ReadU32Be(Word6), built.ReadU32Be(Word6));
			Assert.Equal(captured.ReadU32Be(Word7), built.ReadU32Be(Word7));
			Assert.Equal(captured.ReadU32Be(ResultCount), built.ReadU32Be(ResultCount));

			// The executed victim's result: lead 0x01000000, the 0x06 byte, the direction, outcome 6.
			Assert.Equal(captured.AsSpan(ResultLead, 13).ToArray(), built.AsSpan(ResultLead, 13).ToArray());
		}

		// ...and an ordinary hit carries neither word, which is what keeps every other kill a normal death.
		[Fact]
		public void OrdinaryAck_CarriesNoFinisher()
		{
			var built = BehaviorAcks.HitResultBlock(0x00020AE3, 0x0EDE);

			Assert.Equal(0u, built.ReadU32Be(Word2));
			Assert.Equal(0u, built.ReadU32Be(Word5));
			Assert.Equal(0u, built.ReadU32Be(Word6));
			Assert.Equal(0u, built.ReadU32Be(Word7));
		}

		// A fatal ack that also cleaves marks only the executed victim: in retail's 21 eight-word fatal acks the four
		// results without the executed lead are the second and third results of cleaving acks, the bystanders. They
		// follow the victim's result and the target list names them, as on any cleave.
		[Fact]
		public void FatalAck_WithACleave_MarksOnlyTheExecutedVictim()
		{
			var request = Convert.FromHexString("0000002a642cd3d60000c350021663dd00030000000f00000004089bc80200000000");

			var tail = BehaviorControlCenterCodec.Parse(BehaviorControlCenterCodec.Build(BehaviorAcks.HitResultAck(request, 0x0131B54F, 1, 0x2001, 1000,
				SwingDirection.Overhead, splash: [new BehaviorAcks.SplashHit(0x2002, 500)], fatality: new BehaviorAcks.FatalityMark(3964223, 1)))).Tail;
			var block = AttackResultBlockCodec.Parse(tail);

			Assert.Equal([0x2002u], block.Targets.Select(t => t.Handle));
			Assert.Equal(3964223u, block.Middle[6]);
			Assert.Equal(1u, block.Middle[7]);
			Assert.Equal([0x2001u, 0x2002u], block.Results.Select(r => r.VictimHandle));
			Assert.Equal(0x01000000u, block.Results[0].Lead);
			Assert.Equal(6u, block.Results[0].Outcome);
			Assert.Equal(0u, block.Results[1].Lead);
			Assert.Equal(0u, block.Results[1].Outcome);
		}

		// The groups a wielder can draw, keyed by Items.SearchCategory: main hand alone, or main hand with the off hand
		// it names. A shield in the off hand is not a weapon, so it leaves the main-hand group alone.
		[Fact]
		public void Groups_AreKeyedByTheWieldedWeapons()
		{
			Assert.Equal([3964223u], Ids(NpcWeapon.OneHandEdge, NpcWeapon.Shield));
			Assert.Equal([3964223u, 3964228u], Ids(NpcWeapon.OneHandEdge, NpcWeapon.OneHandEdge));
			Assert.Equal([3964223u, 3964226u], Ids(NpcWeapon.OneHandEdge, NpcWeapon.OneHandBlunt));
			Assert.Equal([3964229u, 3964232u], Ids(NpcWeapon.TwoHandEdge, null)); // 2H axe and 2H sword share criteria 28
			Assert.Equal([3964230u], Ids(NpcWeapon.TwoHandBlunt, null));
			Assert.Equal([3964217u], Ids(NpcWeapon.OneHandBlunt, null));
			Assert.Empty(Ids(null, null)); // unarmed
			Assert.Empty(Ids(NpcWeapon.Shield, null));
		}

		// Positions count only the finishers the level qualifies for, which the captures bear out: 3964223
		// (minlevels 1, 1, 5, 30, ...) is drawn at 1-3 by a level 10-15 barbarian and never higher; 3964217 (1, 1, 30)
		// only at 1-2.
		[Theory]
		[InlineData(3964223u, 4u, 2)]
		[InlineData(3964223u, 15u, 3)]
		[InlineData(3964217u, 15u, 2)]
		[InlineData(3964232u, 5u, 3)]
		[InlineData(3964228u, 80u, 15)]
		public void EligibleFinishers_AreTheLevelPrefix(uint group, uint level, int expected)
		{
			Assert.Equal(expected, FatalityGroups.EligibleCount(Groups.Generic.Single(g => g.Id == group), level));
		}

		[Fact]
		public void Choose_StaysInsideTheEligiblePrefix()
		{
			var random = new Random(7);
			for (var i = 0; i < 500; i++)
			{
				var pick = Groups.Choose(NpcWeapon.OneHandEdge, NpcWeapon.OneHandEdge, 13, Sex.Female, random)!.Value;
				var group = Groups.Generic.Single(g => g.Id == pick.GroupId);

				Assert.Contains(pick.GroupId, new[] { 3964223u, 3964228u });
				Assert.InRange(pick.Index, 1u, (uint)FatalityGroups.EligibleCount(group, 13));
			}
		}

		// Only the weapon groups are drawn: the stealth, class-exclusive, Khitai and scripted ones need a trigger the
		// server does not model. The importer's classification leaves 23 groups and 164 finishers.
		[Fact]
		public void OnlyTheWeaponGroups_AreDrawn()
		{
			Assert.Equal(23, Groups.Generic.Count);
			Assert.Equal(164, Groups.Generic.Sum(g => g.Finishers.Count));
			Assert.DoesNotContain(Groups.Generic, g => g.Name.Contains("Khitai") || g.Name.Contains("stealth") || g.Name.Contains("Exclusive"));
		}

		// A killer with no player skeleton gets no execution, rather than one played at the other body's length.
		[Fact]
		public void Choose_RefusesAKillerWithNoPlayerBody()
		{
			Assert.Null(Groups.Choose(NpcWeapon.OneHandEdge, null, 15, Sex.None, new Random(1)));
		}

		// Each finisher's length is its attacker clip on the killer's body, duration / speedscale (RDB 1010511:1), and
		// the female lengths are bit-for-bit the attach durations of the barbarian captures: all 65 attach records carry
		// one of these, 2.109091 (2.32 / 1.1) and 4.166667 (5.0 / 1.2) included.
		[Theory]
		[InlineData(3964217u, 1u, 0x40E3D70Au)] // 7.12
		[InlineData(3964217u, 2u, 0x4030A3D7u)] // 2.76
		[InlineData(3964223u, 1u, 0x4083D70Au)] // 4.12
		[InlineData(3964223u, 2u, 0x4006FB58u)] // 2.109091
		[InlineData(3964223u, 3u, 0x40855555u)] // 4.166667
		[InlineData(3964228u, 1u, 0x40B851ECu)] // 5.76
		[InlineData(3964229u, 1u, 0x40C8F5C3u)] // 6.28
		[InlineData(3964229u, 2u, 0x40ACCCCDu)] // 5.4
		[InlineData(3964230u, 1u, 0x406E147Bu)] // 3.72
		[InlineData(3964230u, 3u, 0x408147AEu)] // 4.04
		[InlineData(3964232u, 3u, 0x402E147Bu)] // 2.72
		public void FemaleLengths_AreTheCapturedAttachDurations(uint group, uint position, uint wireBits)
		{
			var finisher = Groups.Generic.Single(g => g.Id == group).Finishers.Single(f => f.Position == position);

			Assert.Equal(wireBits, BitConverter.SingleToUInt32Bits(finisher.FemaleSeconds!.Value));
		}

		// 1-10 barbarian fr6544: the MoveTask retail sends the victim (0x00046A2C) in the finisher's ack frame, pinning it
		// to the killer (0x0131B54F) for the 3.72 s of 3964230's first finisher on the female body. Byte-exact, including
		// the mode-9 attach child the codec reads and writes.
		private const string CapturedExecutionAttach =
			"96c467400000c35000046a2c000043bf4aef4319ac2a443573de040100030900406e147b406e147b0000c3500131b54f060b00";

		[Fact]
		public void ExecutionAttach_MatchesCapture()
		{
			var captured = Convert.FromHexString(CapturedExecutionAttach);
			var parsed = MoveTaskCodec.Parse(captured);
			var seconds = Groups.Generic.Single(g => g.Id == 3964230).Finishers.Single(f => f.Position == 1).FemaleSeconds!.Value;

			var built = MoveTaskCodec.Build(new MoveTaskIIR(0x00046A2C, parsed.FromX, parsed.FromY, parsed.FromZ, MoveTaskNodes.ExecutionAttach(0x0131B54F, seconds)));

			Assert.Equal(CapturedExecutionAttach, Convert.ToHexStringLower(built));
			Assert.Equal(captured, MoveTaskCodec.Build(parsed));
		}

		// The shipped groups, read once from the seeded game database.
		private static FatalityGroups Groups => LoadedGroups.Value;

		private static readonly Lazy<FatalityGroups> LoadedGroups = new Lazy<FatalityGroups>(() =>
		{
			using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			return new FatalityGroups(db.FatalityGroups.Include(g => g.Finishers).AsNoTracking().ToList());
		});

		private static uint[] Ids(uint? main, uint? off)
		{
			return Groups.For(main, off).Select(g => g.Id).Order().ToArray();
		}
	}
}
