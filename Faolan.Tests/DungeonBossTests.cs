using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     The level 80 dungeon bosses: the Sepulcher of the Wyrm (map 3077) and the Caravan Raider's Hideout (map 3033).
	///     Each cast's records are rebuilt from its kit and held to the bytes retail sent, and the fights run on their
	///     captured clocks.
	/// </summary>
	public sealed class DungeonBossTests
	{
		private const uint JarlKosh = 21086;
		private const uint LotusCopy = 21284;
		private const uint OsseousAbomination = 21087;
		private const uint SupernalCustodian = 21167;

		// Every kit cast's begin and complete as retail sent them (the carrier length aside): the caster, the player it
		// was aimed at (the caster itself for a cast on itself), the swing counter both carry, then the action, spell,
		// lead and activation the kit states.
		[Theory]
		// Jarl-Kosh the Lotus-Haunted's Poisonous Barrage: Sepulcher capture frames 4509 (begin) and 4571 (complete).
		[InlineData(4927133u, NpcCastPhase.Begin, 0x35907u, 0x35907u, 3u,
			"642cd3d60000c350000359070004000000040000001708829c03180328183000520808d086031087b20d60fa010000002d004b2e9d010000000000000000000000fa00")]
		[InlineData(4927133u, NpcCastPhase.Complete, 0x35907u, 0x35907u, 3u,
			"642cd3d60000c35000035907000a000000040000001708829c03180328183000520808d086031087b20d60fa010000002d004b2e9d010000000000000000000000fa01")]
		// Jarl-Kosh the Lotus-Haunted's Poisonous Helicoid: Sepulcher capture frames 6514 (begin) and 6687 (complete).
		[InlineData(4927142u, NpcCastPhase.Begin, 0x35b3au, 0x1269cfcu, 6u,
			"642cd3d60000c35000035b3a0004000000040000001808829c03180628183000520908d0860310fcb99a0960c8010000002d004b2ea6010000000000000000000000c800")]
		[InlineData(4927142u, NpcCastPhase.Complete, 0x35b3au, 0x1269cfcu, 6u,
			"642cd3d60000c35000035b3a000a000000040000001808829c03180628183000520908d0860310fcb99a0960c8010000002d004b2ea6010000000000000000000000c801")]
		// Jarl-Kosh the Lotus-Haunted's Corruptive Blitz: Sepulcher capture frames 7236 (begin) and 9000 (complete).
		[InlineData(4927143u, NpcCastPhase.Begin, 0x35b3au, 0x35b3au, 10u,
			"642cd3d60000c35000035b3a0004000000040000001708829c03180a28183000520808d0860310bab60d608e0c0000002d004b2ea70100000000000000000000060e00")]
		[InlineData(4927143u, NpcCastPhase.Complete, 0x35b3au, 0x35b3au, 10u,
			"642cd3d60000c35000035b3a000a000000040000001708829c03180a28183000520808d0860310bab60d608e0c0000002d004b2ea70100000000000000000000060e01")]
		// Jarl-Kosh the Lotus-Haunted's Consume Lotus Powder: Sepulcher capture frames 9695 (begin) and 9884 (complete).
		[InlineData(4927122u, NpcCastPhase.Begin, 0x35b3au, 0x35b3au, 13u,
			"642cd3d60000c35000035b3a0004000000040000001708829c03180d28183000520808d0860310bab60d60dc010000002d004b2e92010000000000000000000000dc00")]
		[InlineData(4927122u, NpcCastPhase.Complete, 0x35b3au, 0x35b3au, 13u,
			"642cd3d60000c35000035b3a000a000000040000001708829c03180d28183000520808d0860310bab60d60dc010000002d004b2e92010000000000000000000000dc01")]
		// Osseous Abomination's Ground Slam: Sepulcher capture frames 58302 (begin) and 58561 (complete).
		[InlineData(4927173u, NpcCastPhase.Begin, 0x1418u, 0x1418u, 6u,
			"642cd3d60000c350000014180004000000040000001608f1880e180628183000520708d0860310982860ac0200000000004b2ec50100000000000000000000012c00")]
		[InlineData(4927173u, NpcCastPhase.Complete, 0x1418u, 0x1418u, 6u,
			"642cd3d60000c35000001418000a000000040000001608f1880e180628183000520708d0860310982860ac0200000000004b2ec50100000000000000000000012c01")]
		// Osseous Abomination's Violent Swipe: Sepulcher capture frames 58884 (begin) and 59092 (complete).
		[InlineData(4927171u, NpcCastPhase.Begin, 0x1418u, 0x1418u, 8u,
			"642cd3d60000c350000014180004000000040000001608f1880e180828183000520708d0860310982860c8010000002d004b2ec3010000000000000000000000c800")]
		[InlineData(4927171u, NpcCastPhase.Complete, 0x1418u, 0x1418u, 8u,
			"642cd3d60000c35000001418000a000000040000001608f1880e180828183000520708d0860310982860c8010000002d004b2ec3010000000000000000000000c801")]
		// Osseous Abomination's Cave-in: Sepulcher capture frames 61454 (begin) and 61720 (complete).
		[InlineData(4927175u, NpcCastPhase.Begin, 0x1418u, 0x130c249u, 18u,
			"642cd3d60000c350000014180004000000040000001808f1880e181228183000520908d0860310c984c30960fa010000002d004b2ec7010000000000000000000000fa00")]
		[InlineData(4927175u, NpcCastPhase.Complete, 0x1418u, 0x130c249u, 18u,
			"642cd3d60000c35000001418000a000000040000001808f1880e181228183000520908d0860310c984c30960fa010000002d004b2ec7010000000000000000000000fa01")]
		// Osseous Abomination's Seeing Red: Sepulcher capture frames 64764 (begin) and 65090 (complete).
		[InlineData(4927179u, NpcCastPhase.Begin, 0x1418u, 0x130283du, 30u,
			"642cd3d60000c350000014180004000000040000001808f1880e181e28183000520908d0860310bdd0c00960ac020000002d004b2ecb0100000000000000000000012c00")]
		[InlineData(4927179u, NpcCastPhase.Complete, 0x1418u, 0x130283du, 30u,
			"642cd3d60000c35000001418000a000000040000001808f1880e181e28183000520908d0860310bdd0c00960ac020000002d004b2ecb0100000000000000000000012c01")]
		// Osseous Abomination's Pulverize V: Sepulcher capture frames 65409 (begin) and 65587 (complete).
		[InlineData(4927202u, NpcCastPhase.Begin, 0x1418u, 0x1418u, 31u,
			"642cd3d60000c350000014180004000000040000001608f1880e181f28183000520708d0860310982860960100000000004b2ee20100000000000000000000009600")]
		[InlineData(4927202u, NpcCastPhase.Complete, 0x1418u, 0x1418u, 31u,
			"642cd3d60000c35000001418000a000000040000001608f1880e181f28183000520708d0860310982860960100000000004b2ee20100000000000000000000009601")]
		// Custodian of Yoth's Censure Outsider: Sepulcher capture frames 88376 (begin) and 88638 (complete).
		[InlineData(4927305u, NpcCastPhase.Begin, 0x141au, 0x130c249u, 3u,
			"642cd3d60000c3500000141a0004000000040000001808cd8904180328183000520908d0860310c984c30960fa010000002d004b2f49010000000000000000000000fa00")]
		[InlineData(4927305u, NpcCastPhase.Complete, 0x141au, 0x130c249u, 3u,
			"642cd3d60000c3500000141a000a000000040000001808cd8904180328183000520908d0860310c984c30960fa010000002d004b2f49010000000000000000000000fa01")]
		// Supernal Custodian of Yoth's Conjure Yoth-Gate: Sepulcher capture frames 78929 (begin) and 79160 (complete).
		[InlineData(4927266u, NpcCastPhase.Begin, 0x141cu, 0x141cu, 9u,
			"642cd3d60000c3500000141c0004000000040000001608cd8904180928183000520708d08603109c2860c8010000002d004b2f22010000000000000000000000c800")]
		[InlineData(4927266u, NpcCastPhase.Complete, 0x141cu, 0x141cu, 9u,
			"642cd3d60000c3500000141c000a000000040000001608cd8904180928183000520708d08603109c2860c8010000002d004b2f22010000000000000000000000c801")]
		// Supernal Custodian of Yoth's Assemble Support: Sepulcher capture frames 80953 (begin) and 81107 (complete).
		[InlineData(4935111u, NpcCastPhase.Begin, 0x141cu, 0x141cu, 19u,
			"642cd3d60000c3500000141c0004000000040000001608cd8904181328183000520708d08603109c286096010000002d004b4dc70100000000000000000000009600")]
		[InlineData(4935111u, NpcCastPhase.Complete, 0x141cu, 0x141cu, 19u,
			"642cd3d60000c3500000141c000a000000040000001608cd8904181328183000520708d08603109c286096010000002d004b4dc70100000000000000000000009601")]
		// Supernal Custodian of Yoth's Reunion: Sepulcher capture frames 87997 (begin) and 88209 (complete).
		[InlineData(4932880u, NpcCastPhase.Begin, 0x141cu, 0x141cu, 53u,
			"642cd3d60000c3500000141c0004000000040000001608cd8904183528183000520708d08603109c2860c8010000002d004b4510010000000000000000000000c800")]
		[InlineData(4932880u, NpcCastPhase.Complete, 0x141cu, 0x141cu, 53u,
			"642cd3d60000c3500000141c000a000000040000001608cd8904183528183000520708d08603109c2860c8010000002d004b4510010000000000000000000000c801")]
		// Forsaken Child of Yig's Chide: Sepulcher capture frames 78449 (begin) and 78676 (complete).
		[InlineData(4927306u, NpcCastPhase.Begin, 0x1f4fu, 0x130c249u, 3u,
			"642cd3d60000c35000001f4f0004000000040000001808f1880e180328183000520908d0860310c984c30960c8010000002d004b2f4a010000000000000000000000c800")]
		[InlineData(4927306u, NpcCastPhase.Complete, 0x1f4fu, 0x130c249u, 3u,
			"642cd3d60000c35000001f4f000a000000040000001808f1880e180328183000520908d0860310c984c30960c8010000002d004b2f4a010000000000000000000000c801")]
		// Medjian the Unholy's Frost Void: Hideout capture frames 73785 (begin) and 74121 (complete).
		[InlineData(4928986u, NpcCastPhase.Begin, 0x5e55u, 0x5e55u, 6u,
			"642cd3d60000c35000005e550004000000040000001708829c03180628183000520808d0860310d5bc0160f4030000002d004b35da010000000000000000000001f400")]
		[InlineData(4928986u, NpcCastPhase.Complete, 0x5e55u, 0x5e55u, 6u,
			"642cd3d60000c35000005e55000a000000040000001708829c03180628183000520808d0860310d5bc0160f4030000002d004b35da010000000000000000000001f401")]
		// Medjian the Unholy's Abyssal Frost Bolt: Hideout capture frames 74124 (begin) and 74295 (complete).
		[InlineData(4266520u, NpcCastPhase.Begin, 0x5e55u, 0x13086c7u, 7u,
			"642cd3d60000c35000005e550004000000040000001808829c03180728183000520908d0860310c78dc20960fa010000002d00411a18010000000000000000000000fa00")]
		[InlineData(4266520u, NpcCastPhase.Complete, 0x5e55u, 0x13086c7u, 7u,
			"642cd3d60000c35000005e55000a000000040000001808829c03180728183000520908d0860310c78dc20960fa010000002d00411a18010000000000000000000000fa01")]
		// Medjian the Unholy's Forgotten Soul: Hideout capture frames 74614 (begin) and 74755 (complete).
		[InlineData(4928088u, NpcCastPhase.Begin, 0x5e55u, 0x5e55u, 8u,
			"642cd3d60000c35000005e550004000000040000001708829c03180828183000520808d0860310d5bc0160af010000002d004b3258010000000000000000000000af00")]
		[InlineData(4928088u, NpcCastPhase.Complete, 0x5e55u, 0x5e55u, 8u,
			"642cd3d60000c35000005e55000a000000040000001708829c03180828183000520808d0860310d5bc0160af010000002d004b3258010000000000000000000000af01")]
		// Medjian the Unholy's Soul Binder: Hideout capture frames 74758 (begin) and 74831 (complete).
		[InlineData(4928091u, NpcCastPhase.Begin, 0x5e55u, 0xf016846u, 9u,
			"642cd3d60000c35000005e550004000000040000001708829c03180928183000520908d0860310c6d0857860640000002d004b325b0100000000000000000000006400")]
		[InlineData(4928091u, NpcCastPhase.Complete, 0x5e55u, 0xf016846u, 9u,
			"642cd3d60000c35000005e55000a000000040000001708829c03180928183000520908d0860310c6d0857860640000002d004b325b0100000000000000000000006401")]
		// Vral the Wrathful's Ritualist's Shield: Hideout capture frames 97847 (begin) and 97960 (complete).
		[InlineData(4928131u, NpcCastPhase.Begin, 0x5e57u, 0x5e57u, 4u,
			"642cd3d60000c35000005e570004000000040000001708829c03180428183000520808d0860310d7bc0160b4010000002d004b3283010000000000000000000000b400")]
		[InlineData(4928131u, NpcCastPhase.Complete, 0x5e57u, 0x5e57u, 4u,
			"642cd3d60000c35000005e57000a000000040000001708829c03180428183000520808d0860310d7bc0160b4010000002d004b3283010000000000000000000000b401")]
		// Vral the Wrathful's Bleeding Wounds: Hideout capture frames 98356 (begin) and 98529 (complete).
		[InlineData(4928128u, NpcCastPhase.Begin, 0x5e57u, 0x130283du, 9u,
			"642cd3d60000c35000005e570004000000040000001808829c03180928183000520908d0860310bdd0c00960dc010000002d004b3280010000000000000000000000dc00")]
		[InlineData(4928128u, NpcCastPhase.Complete, 0x5e57u, 0x130283du, 9u,
			"642cd3d60000c35000005e57000a000000040000001808829c03180928183000520908d0860310bdd0c00960dc010000002d004b3280010000000000000000000000dc01")]
		// Vral the Wrathful's Invocation: Hideout capture frames 98529 (begin) and 98731 (complete).
		[InlineData(4928172u, NpcCastPhase.Begin, 0x5e57u, 0x5e57u, 10u,
			"642cd3d60000c35000005e570004000000040000001708829c03180a28183000520808d0860310d7bc0160e1010000002d004b32ac010000000000000000000000e100")]
		[InlineData(4928172u, NpcCastPhase.Complete, 0x5e57u, 0x5e57u, 10u,
			"642cd3d60000c35000005e57000a000000040000001708829c03180a28183000520808d0860310d7bc0160e1010000002d004b32ac010000000000000000000000e101")]
		// Vral the Wrathful's Reign in Blood: Hideout capture frames 98731 (begin) and 99988 (complete).
		[InlineData(4928130u, NpcCastPhase.Begin, 0x5e57u, 0x5e57u, 11u,
			"642cd3d60000c35000005e570004000000040000001708829c03180b28183000520808d0860310d7bc0160b0090000002d004b3282010000000000000000000004b000")]
		[InlineData(4928130u, NpcCastPhase.Complete, 0x5e57u, 0x5e57u, 11u,
			"642cd3d60000c35000005e57000a000000040000001708829c03180b28183000520808d0860310d7bc0160b0090000002d004b3282010000000000000000000004b001")]
		// Vral the Wrathful's Bloody Tongue: Hideout capture frames 186227 (begin) and 186449 (complete).
		[InlineData(4928124u, NpcCastPhase.Begin, 0xbd64bu, 0xbd64bu, 14u,
			"642cd3d60000c350000bd64b0004000000040000001708829c03180e28183000520808d0860310cbac2f60dc010000002d004b327c010000000000000000000000dc00")]
		[InlineData(4928124u, NpcCastPhase.Complete, 0xbd64bu, 0xbd64bu, 14u,
			"642cd3d60000c350000bd64b000a000000040000001708829c03180e28183000520808d0860310cbac2f60dc010000002d004b327c010000000000000000000000dc01")]
		// Jathred the Life-Drinker's Drain the Blood: Hideout capture frames 58001 (begin) and 58232 (complete).
		[InlineData(4820915u, NpcCastPhase.Begin, 0x5e56u, 0x13086c7u, 23u,
			"642cd3d60000c35000005e560004000000040000001808829c03181728183000520908d0860310c78dc20960c8010000002d00498fb3010000000000000000000000c800")]
		[InlineData(4820915u, NpcCastPhase.Complete, 0x5e56u, 0x13086c7u, 23u,
			"642cd3d60000c35000005e56000a000000040000001808829c03181728183000520908d0860310c78dc20960c8010000002d00498fb3010000000000000000000000c801")]
		// Jathred the Life-Drinker's Essence of the Life-Drinker: Hideout capture frames 61049 (begin) and 61523 (complete).
		[InlineData(4832557u, NpcCastPhase.Begin, 0x5e56u, 0x5e56u, 43u,
			"642cd3d60000c35000005e560004000000040000001708829c03182b28183000520808d0860310d6bc016090030000002d0049bd2d0100000000000000000000019000")]
		[InlineData(4832557u, NpcCastPhase.Complete, 0x5e56u, 0x5e56u, 43u,
			"642cd3d60000c35000005e56000a000000040000001708829c03182b28183000520808d0860310d6bc016090030000002d0049bd2d0100000000000000000000019001")]
		// Jathred the Life-Drinker's Mark of the Life-Drinker: Hideout capture frames 127692 (begin) and 127895 (complete).
		[InlineData(4832559u, NpcCastPhase.Begin, 0xbd64au, 0x130283du, 28u,
			"642cd3d60000c350000bd64a0004000000040000001808829c03181c28183000520908d0860310bdd0c0096096010000002d0049bd2f0100000000000000000000009600")]
		[InlineData(4832559u, NpcCastPhase.Complete, 0xbd64au, 0x130283du, 28u,
			"642cd3d60000c350000bd64a000a000000040000001808829c03181c28183000520908d0860310bdd0c0096096010000002d0049bd2f0100000000000000000000009601")]
		// Sethik Bloodblade's Incapacitate Foe: Hideout capture frames 83342 (begin) and 83486 (complete).
		[InlineData(4934778u, NpcCastPhase.Begin, 0x5e54u, 0x5e54u, 4u,
			"642cd3d60000c35000005e540004000000040000001708829c03180428183000520808d0860310d4bc0160c8010000002d004b4c7a010000000000000000000000c800")]
		[InlineData(4934778u, NpcCastPhase.Complete, 0x5e54u, 0x5e54u, 4u,
			"642cd3d60000c35000005e54000a000000040000001708829c03180428183000520808d0860310d4bc0160c8010000002d004b4c7a010000000000000000000000c801")]
		// Sethik Bloodblade's Capture: Hideout capture frames 83490 (begin) and 83636 (complete).
		[InlineData(4826762u, NpcCastPhase.Begin, 0x5e54u, 0x131b647u, 5u,
			"642cd3d60000c35000005e540004000000040000001808829c03180528183000520908d0860310c7ecc60960b4010000002d0049a68a010000000000000000000000b400")]
		[InlineData(4826762u, NpcCastPhase.Complete, 0x5e54u, 0x131b647u, 5u,
			"642cd3d60000c35000005e54000a000000040000001808829c03180528183000520908d0860310c7ecc60960b4010000002d0049a68a010000000000000000000000b401")]
		// Sethik Bloodblade's Blood Ward: Hideout capture frames 84318 (begin) and 84499 (complete).
		[InlineData(4821484u, NpcCastPhase.Begin, 0x5e54u, 0x5e54u, 12u,
			"642cd3d60000c35000005e540004000000040000001708829c03180c28183000520808d0860310d4bc0160b4010000002d004991ec010000000000000000000000b400")]
		[InlineData(4821484u, NpcCastPhase.Complete, 0x5e54u, 0x5e54u, 12u,
			"642cd3d60000c35000005e54000a000000040000001708829c03180c28183000520808d0860310d4bc0160b4010000002d004991ec010000000000000000000000b401")]
		// Sethik Bloodblade's Blood for the Blood God: Hideout capture frames 86906 (begin) and 86921 (the abort an interrupt
		// sends, which differs from the begin in its sequence word alone).
		[InlineData(4826764u, NpcCastPhase.Begin, 0x5e54u, 0x5e54u, 30u,
			"642cd3d60000c35000005e540004000000040000001708829c03181e28183000520808d0860310d4bc0160d00f0000002d0049a68c010000000000000000000007d000")]
		[InlineData(4826764u, NpcCastPhase.Abort, 0x5e54u, 0x5e54u, 30u,
			"642cd3d60000c35000005e540007000000040000001708829c03181e28183000520808d0860310d4bc0160d00f0000002d0049a68c010000000000000000000007d000")]
		public void EveryDungeonCast_MatchesItsCapturedRecords(uint spell, NpcCastPhase phase, uint caster, uint target, uint counter, string expected)
		{
			var cast = CreatureKits.AllCasts.First(c => c.SpellBaseId == spell);

			var bytes = BehaviorControlCenterCodec.Build(BehaviorAnimations.NpcMagicAttack(caster, target, cast.ActionId, counter, cast.SpellBaseId,
				cast.ActivationCentiseconds, cast.Lead, phase));

			Assert.Equal(expected, Convert.ToHexStringLower(bytes));
		}

		// Jarl-Kosh opens with Poisonous Barrage and channels Corruptive Blitz 10.5 s in: every 2.5 s of its 15.5 s a
		// lotus copy rises where each player stands, six sets in all, and none when it lands.
		[Fact]
		public void CorruptiveBlitz_RaisesALotusCopyOnEachPlayer_EveryTwoAndAHalfSeconds()
		{
			var (world, boss, players) = Fight(JarlKosh, 2f, 3f);
			var begun = new List<(double At, uint Spell)>();
			var copies = new List<(double At, Vector3 Where)>();
			for (var t = 0.25; t <= 40; t += 0.25)
			{
				begun.AddRange(world.Tick(0.25).Where(e => e.Type == WorldTickEffectType.NpcCastAttackBegin && e.Entity == boss)
					.Select(e => (t, e.Entity.CastInFlight!.Cast.SpellBaseId)));
				while (boss.BossSteps.TryDequeue(out var step))
					if (step is BossStep.Summon { What.TemplateId: LotusCopy } summon)
						copies.Add((t, summon.Position));
			}

			Assert.Equal(4927133u, begun[0].Spell);
			var blitz = Assert.Single(begun, b => b.Spell == 4927143).At;
			Assert.InRange(blitz, 10.5, 12.5);
			Assert.Equal(12, copies.Count);
			Assert.Equal(Enumerable.Range(1, 6).Select(n => blitz + n * 2.5), copies.Select(c => c.At).Distinct().Select(a => Math.Round(a * 4) / 4));
			Assert.All(players, p => Assert.Equal(6, copies.Count(c => c.Where == p.Position)));
		}

		// 66.5 s into its fight the Osseous Abomination stops its Ground Slams, Cave-ins and Swipes and turns to Seeing
		// Red and the Pulverize each one ends in.
		[Fact]
		public void TheOsseousAbomination_TurnsToSeeingRedLateInItsFight()
		{
			var (world, boss, _) = Fight(OsseousAbomination, 1f);
			var begun = new List<(double At, uint Spell)>();
			for (var t = 0.5; t <= 90; t += 0.5)
				begun.AddRange(world.Tick(0.5).Where(e => e.Type == WorldTickEffectType.NpcCastAttackBegin && e.Entity == boss)
					.Select(e => (t, e.Entity.CastInFlight!.Cast.SpellBaseId)));

			Assert.Contains(begun, b => b is { Spell: 4927173, At: < 66.5 }); // Ground Slam
			Assert.Contains(begun, b => b is { Spell: 4927175, At: < 66.5 }); // Cave-in
			Assert.DoesNotContain(begun, b => b.Spell is 4927173 or 4927175 or 4927171 && b.At > 69.5);
			Assert.DoesNotContain(begun, b => b is { Spell: 4927179, At: < 66.5 });
			Assert.Contains(begun, b => b.Spell == 4927179); // Seeing Red
			Assert.Contains(begun, b => b.Spell == 4927202); // Pulverize V
		}

		// A Cave-in leaves its rubble where the player it hit stood.
		[Fact]
		public void ACaveIn_LeavesRubbleWhereItsTargetStood()
		{
			var (world, boss, players) = Fight(OsseousAbomination, 1f);
			var rubble = new List<Vector3>();
			for (var t = 0; t < 40; t++)
			{
				world.Tick(0.5);
				while (boss.BossSteps.TryDequeue(out var step))
					if (step is BossStep.Summon { What.TemplateId: 21180 } summon)
						rubble.Add(summon.Position);
			}

			Assert.Contains(players[0].Position, rubble);
		}

		// The Supernal Custodian's Children of Yig come on its fight's clock: a pair at the side doors from 3 s, one at the
		// Yoth-Gate from 12.9 s, each every 20 s or so.
		[Fact]
		public void TheSupernalCustodian_BringsInChildrenOfYigOnItsClock()
		{
			var script = CreatureKits.For(SupernalCustodian)!.Script!;

			Assert.Equal([3.0, 23.2, 43.4], Enumerable.Range(0, 3).Select(w => Math.Round(script.Wave!.TimeOf(w), 1)));
			Assert.Equal([21090u, 21090u], script.Wave!.TemplateIds);
			Assert.Equal([12.9, 32.9, 52.9], Enumerable.Range(0, 3).Select(w => Math.Round(script.Hazards[0].TimeOf(w), 1)));
		}

		[Theory]
		[InlineData(LotusCopy)]
		[InlineData(21180u)] // Cave-in rubble
		[InlineData(21090u)] // Forsaken Child of Yig
		public void AnEncounterHelper_StandsOnlyWhenItsFightPutsItThere(uint template)
		{
			Assert.Contains(template, CreatureKits.SummonedTemplateIds);
		}

		[Theory]
		[InlineData(JarlKosh, true)]
		[InlineData(OsseousAbomination, false)]
		[InlineData(21088u, false)] // Custodian of Yoth
		[InlineData(SupernalCustodian, false)]
		[InlineData(12127u, false)] // Medjian the Unholy
		[InlineData(12126u, false)] // Vral the Wrathful
		[InlineData(12128u, false)] // Jathred the Life-Drinker
		[InlineData(10230u, false)] // Sethik Bloodblade
		public void EveryDungeonBoss_HasAKit_AndStaysOutOfTheSummonedSet(uint template, bool standOff)
		{
			var kit = CreatureKits.For(template);

			Assert.NotNull(kit);
			Assert.NotEmpty(kit.Casts);
			Assert.Equal(standOff, kit.StandOff);
			Assert.DoesNotContain(template, CreatureKits.SummonedTemplateIds);
		}

		private static (WorldState World, WorldEntity Boss, WorldEntity[] Players) Fight(uint template, params float[] playerDistances)
		{
			var world = new WorldState();
			var zone = world.ZoneFor(3077);
			var boss = WorldEntity.ForNpc(1, 3077, Vector3.Zero, Quaternion.Identity, "Boss", EntityVitals.FromMax(10_000_000, 0, 10_000_000), template);
			boss.Hostile = true;
			boss.SightRange = 40f;
			zone.Add(boss);
			var players = playerDistances.Select((x, i) => new WorldEntity((uint)(2 + i), 3077, true, $"P{2 + i}", null!)
			{
				Position = new Vector3(x, 0, i),
				Vitals = EntityVitals.FromMax(10_000_000, 0, 10_000_000)
			}).ToArray();
			foreach (var player in players)
				zone.Add(player);
			return (world, boss, players);
		}
	}
}
