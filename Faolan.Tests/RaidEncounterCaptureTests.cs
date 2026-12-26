using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.Dialogue;
using Faolan.Core.Network.Codecs.Text;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     The raid bosses' casts against the records retail sent for them, byte for byte: each one's begin and complete,
	///     its abort where one was captured, the health record of each hit it lands, and each line it speaks with its text.
	/// </summary>
	/// <remarks>
	///     A row carries only what the record says about its moment - who cast, at whom, the swing counter, the target's
	///     health. The action, lead, spell, cast time, school and hit spell come from the kit, so a kit that states any of
	///     them wrongly fails its rows. A hit row's <c>word1</c> is the target's own protection
	///     (<see cref="StatDamages.CreatureSpell" />), which the server does not model.
	/// </remarks>
	public sealed class RaidEncounterCaptureTests
	{
		private static readonly Type[] Raids =
		[
			typeof(CryptAndLairKits), typeof(BlackRingCitadelKits), typeof(StrongholdKits), typeof(JadeCitadelKits), typeof(FirstSealKits), typeof(IronTowerAndOutdoorKits),
			typeof(EpicDungeonKits), typeof(NamedBossKits)
		];

		public static TheoryData<Type, string, NpcCastPhase, uint, uint, uint, bool, string> CastRecords => new()
		{
			{ typeof(CryptAndLairKits), nameof(CryptAndLairKits.ChampionOfSadism1), NpcCastPhase.Begin, 0x34EC9u, 0x34EC9u, 76u, false, "642cd3d60000c35000034ec90004000000040000001408829c03184c28183000520808d0860310c99d0d00000000003a2ec40100000000000000000000000000" }, // Kyllikki's Crypt, frame 164595
			{ typeof(CryptAndLairKits), nameof(CryptAndLairKits.ChampionOfSadism1), NpcCastPhase.Complete, 0x34EC9u, 0x34EC9u, 76u, false, "642cd3d60000c35000034ec9000a000000040000001408829c03184c28183000520808d0860310c99d0d00000000003a2ec40100000000000000000000000001" }, // Kyllikki's Crypt, frame 164595
			{ typeof(CryptAndLairKits), nameof(CryptAndLairKits.ChampionOfSadism2), NpcCastPhase.Begin, 0x34EC9u, 0x34EC9u, 83u, false, "642cd3d60000c35000034ec90004000000040000001408829c03185328183000520808d0860310c99d0d00000000003a2ec50100000000000000000000000000" }, // Kyllikki's Crypt, frame 166224
			{ typeof(CryptAndLairKits), nameof(CryptAndLairKits.ChampionOfSadism2), NpcCastPhase.Complete, 0x34EC9u, 0x34EC9u, 83u, false, "642cd3d60000c35000034ec9000a000000040000001408829c03185328183000520808d0860310c99d0d00000000003a2ec50100000000000000000000000001" }, // Kyllikki's Crypt, frame 166224
			{ typeof(CryptAndLairKits), nameof(CryptAndLairKits.ChampionOfSadism3), NpcCastPhase.Begin, 0x34EC9u, 0x34EC9u, 92u, false, "642cd3d60000c35000034ec90004000000040000001408829c03185c28183000520808d0860310c99d0d00000000003a2ec60100000000000000000000000000" }, // Kyllikki's Crypt, frame 168118
			{ typeof(CryptAndLairKits), nameof(CryptAndLairKits.ChampionOfSadism3), NpcCastPhase.Complete, 0x34EC9u, 0x34EC9u, 92u, false, "642cd3d60000c35000034ec9000a000000040000001408829c03185c28183000520808d0860310c99d0d00000000003a2ec60100000000000000000000000001" }, // Kyllikki's Crypt, frame 168118
			{ typeof(CryptAndLairKits), nameof(CryptAndLairKits.ChampionOfSadism4), NpcCastPhase.Begin, 0x34EC9u, 0x34EC9u, 102u, false, "642cd3d60000c35000034ec90004000000040000001408829c03186628183000520808d0860310c99d0d00000000003a2ec70100000000000000000000000000" }, // Kyllikki's Crypt, frame 169684
			{ typeof(CryptAndLairKits), nameof(CryptAndLairKits.ChampionOfSadism4), NpcCastPhase.Complete, 0x34EC9u, 0x34EC9u, 102u, false, "642cd3d60000c35000034ec9000a000000040000001408829c03186628183000520808d0860310c99d0d00000000003a2ec70100000000000000000000000001" }, // Kyllikki's Crypt, frame 169684
			{ typeof(CryptAndLairKits), nameof(CryptAndLairKits.KyllikkiFrostJavelin), NpcCastPhase.Begin, 0x34ECEu, 0x11F36CBu, 5u, false, "642cd3d60000c35000034ece0004000000040000001708829c03180528183000520908d0860310cbedfc0860640000002d003430aa0100000000000000000000006400" }, // Kyllikki's Crypt, frame 242746
			{ typeof(CryptAndLairKits), nameof(CryptAndLairKits.KyllikkiFrostJavelin), NpcCastPhase.Complete, 0x34ECEu, 0x11F36CBu, 5u, false, "642cd3d60000c35000034ece000a000000040000001708829c03180528183000520908d0860310cbedfc0860640000002d003430aa0100000000000000000000006401" }, // Kyllikki's Crypt, frame 242873
			{ typeof(CryptAndLairKits), nameof(CryptAndLairKits.KyllikkiFrostJavelin), NpcCastPhase.Abort, 0x34ECEu, 0x11F36CBu, 70u, false, "642cd3d60000c35000034ece0007000000040000001708829c03184628183000520908d0860310cbedfc0860640000002d003430aa0100000000000000000000006400" }, // Kyllikki's Crypt, frame 255503
			{ typeof(CryptAndLairKits), nameof(CryptAndLairKits.KyllikkiSprayOfSnowballs), NpcCastPhase.Begin, 0x34ECEu, 0x34ECEu, 19u, false, "642cd3d60000c35000034ece0004000000040000001708829c03181328183000520808d0860310ce9d0d60c8010000002d00303f90010000000000000000000000c800" }, // Kyllikki's Crypt, frame 245125
			{ typeof(CryptAndLairKits), nameof(CryptAndLairKits.KyllikkiSprayOfSnowballs), NpcCastPhase.Complete, 0x34ECEu, 0x34ECEu, 19u, false, "642cd3d60000c35000034ece000a000000040000001708829c03181328183000520808d0860310ce9d0d60c8010000002d00303f90010000000000000000000000c801" }, // Kyllikki's Crypt, frame 245439
			{ typeof(CryptAndLairKits), nameof(CryptAndLairKits.Kyllikki), NpcCastPhase.Begin, 0x34ECEu, 0x3A73A62u, 57u, false, "642cd3d60000c35000034ece0004000000040000001708829c03183928183000520908d0860310e2f49c1d60640000002d0037f4d80100000000000000000000006400" }, // Kyllikki's Crypt, frame 251642
			{ typeof(CryptAndLairKits), nameof(CryptAndLairKits.Kyllikki), NpcCastPhase.Complete, 0x34ECEu, 0x3A73A62u, 57u, false, "642cd3d60000c35000034ece000a000000040000001708829c03183928183000520908d0860310e2f49c1d60640000002d0037f4d80100000000000000000000006401" }, // Kyllikki's Crypt, frame 251767
			{ typeof(CryptAndLairKits), nameof(CryptAndLairKits.YakhmarBlizzard), NpcCastPhase.Begin, 0x6E7A3u, 0x8038413u, 75u, false, "642cd3d60000c3500006e7a30004000000040000001508cd8904184b28183000520908d086031093888e400000002d0039fa8d0100000000000000000000000000" }, // Yakhmar's Cave, frame 5825
			{ typeof(CryptAndLairKits), nameof(CryptAndLairKits.YakhmarBlizzard), NpcCastPhase.Complete, 0x6E7A3u, 0x3A73A62u, 87u, false, "642cd3d60000c3500006e7a3000a000000040000001508cd8904185728183000520908d0860310e2f49c1d0000002d0039fa8d0100000000000000000000000001" }, // Yakhmar's Cave, frame 8388
			{ typeof(CryptAndLairKits), nameof(CryptAndLairKits.YakhmarPiercingGaze), NpcCastPhase.Begin, 0x6E7A3u, 0x6E7A3u, 85u, false, "642cd3d60000c3500006e7a30004000000040000001608cd8904185528183000520808d0860310a3cf1b60640000002d000316410100000000000000000000006400" }, // Yakhmar's Cave, frame 7509
			{ typeof(CryptAndLairKits), nameof(CryptAndLairKits.YakhmarPiercingGaze), NpcCastPhase.Complete, 0x6E7A3u, 0x6E7A3u, 85u, false, "642cd3d60000c3500006e7a3000a000000040000001608cd8904185528183000520808d0860310a3cf1b60640000002d000316410100000000000000000000006401" }, // Yakhmar's Cave, frame 7605
			{ typeof(CryptAndLairKits), nameof(CryptAndLairKits.YakhmarShake), NpcCastPhase.Begin, 0x6E7A3u, 0x6E7A3u, 409u, false, "642cd3d60000c3500006e7a30004000000040000001708cd890418990328183000520808d0860310a3cf1b60640000002d000316510100000000000000000000006400" }, // Yakhmar's Cave, frame 10482
			{ typeof(CryptAndLairKits), nameof(CryptAndLairKits.YakhmarShake), NpcCastPhase.Complete, 0x6E7A3u, 0x6E7A3u, 409u, false, "642cd3d60000c3500006e7a3000a000000040000001708cd890418990328183000520808d0860310a3cf1b60640000002d000316510100000000000000000000006401" }, // Yakhmar's Cave, frame 10553
			{ typeof(CryptAndLairKits), nameof(CryptAndLairKits.VistrixProfanity), NpcCastPhase.Begin, 0xA1A5u, 0x12090C2u, 5u, false, "642cd3d60000c3500000a1a50004000000040000001708cd8904180528183000520908d0860310c2a1820960320000002d000340860100000000000000000000003200" }, // The Dragon's Lair, frame 308606
			{ typeof(CryptAndLairKits), nameof(CryptAndLairKits.VistrixProfanity), NpcCastPhase.Complete, 0xA1A5u, 0x12090C2u, 5u, false, "642cd3d60000c3500000a1a5000a000000040000001708cd8904180528183000520908d0860310c2a1820960320000002d000340860100000000000000000000003201" }, // The Dragon's Lair, frame 308647
			{ typeof(CryptAndLairKits), nameof(CryptAndLairKits.VistrixTalonSweep), NpcCastPhase.Begin, 0xA1A5u, 0x12090C2u, 12u, false, "642cd3d60000c3500000a1a50004000000040000001508cd8904180c28183000520908d0860310c2a182090000002d000342b80100000000000000000000000000" }, // The Dragon's Lair, frame 310110
			{ typeof(CryptAndLairKits), nameof(CryptAndLairKits.VistrixTalonSweep), NpcCastPhase.Complete, 0xA1A5u, 0x12090C2u, 12u, false, "642cd3d60000c3500000a1a5000a000000040000001508cd8904180c28183000520908d0860310c2a182090000002d000342b80100000000000000000000000001" }, // The Dragon's Lair, frame 310110
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.SabaziosToxicFrailty), NpcCastPhase.Begin, 0x1D629u, 0x130F8BCu, 9u, false, "642cd3d60000c3500001d6290004000000040000001508829c03180928183000520908d0860310bcf1c3090000002d000626200100000000000000000000000000" }, // Black Ring Citadel Wing 1, frame 706352
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.SabaziosToxicFrailty), NpcCastPhase.Complete, 0x1D629u, 0x130F8BCu, 9u, false, "642cd3d60000c3500001d629000a000000040000001508829c03180928183000520908d0860310bcf1c3090000002d000626200100000000000000000000000001" }, // Black Ring Citadel Wing 1, frame 706352
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.YaremkaEatSoul), NpcCastPhase.Begin, 0x1D618u, 0x130C687u, 10u, false, "642cd3d60000c3500001d6180004000000040000001708cd8904180a28183000520908d0860310878dc30960640000002d00058f910100000000000000000000006400" }, // Black Ring Citadel Wing 1, frame 576575
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.YaremkaEatSoul), NpcCastPhase.Complete, 0x1D618u, 0x130C687u, 10u, false, "642cd3d60000c3500001d618000a000000040000001708cd8904180a28183000520908d0860310878dc30960640000002d00058f910100000000000000000000006401" }, // Black Ring Citadel Wing 1, frame 576632
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.YaremkaPowerSmash), NpcCastPhase.Begin, 0x1D618u, 0x1D618u, 12u, false, "642cd3d60000c3500001d6180004000000040000001608cd8904180c28183000520808d086031098ac0760640000002d0008b0b60100000000000000000000006400" }, // Black Ring Citadel Wing 1, frame 576737
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.YaremkaPowerSmash), NpcCastPhase.Complete, 0x1D618u, 0x1D618u, 12u, false, "642cd3d60000c3500001d618000a000000040000001608cd8904180c28183000520808d086031098ac0760640000002d0008b0b60100000000000000000000006401" }, // Black Ring Citadel Wing 1, frame 576798
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.YaremkaPacify), NpcCastPhase.Begin, 0x1D618u, 0x1D618u, 19u, false, "642cd3d60000c3500001d6180004000000040000001608cd8904181328183000520808d086031098ac0760640000002d00058f940100000000000000000000006400" }, // Black Ring Citadel Wing 1, frame 577713
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.YaremkaPacify), NpcCastPhase.Complete, 0x1D618u, 0x1D618u, 19u, false, "642cd3d60000c3500001d618000a000000040000001608cd8904181328183000520808d086031098ac0760640000002d00058f940100000000000000000000006401" }, // Black Ring Citadel Wing 1, frame 577784
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.BloodFusedBlackRingGargoyleBleedingWoundProc), NpcCastPhase.Begin, 0x1D9C4u, 0x1D9C4u, 2u, false, "642cd3d60000c3500001d9c40004000000040000001408cd8904180228183000520808d0860310c4b3070000002d0004f8ee0100000000000000000000000000" }, // Black Ring Citadel Wing 1, frame 474719
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.BloodFusedBlackRingGargoyleBleedingWoundProc), NpcCastPhase.Complete, 0x1D9C4u, 0x1D9C4u, 2u, false, "642cd3d60000c3500001d9c4000a000000040000001408cd8904180228183000520808d0860310c4b3070000002d0004f8ee0100000000000000000000000001" }, // Black Ring Citadel Wing 1, frame 474719
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.BloodFusedBlackRingGargoyleForgotten), NpcCastPhase.Begin, 0x1D9C4u, 0x12B19C9u, 16u, false, "642cd3d60000c3500001d9c40004000000040000001508cd8904181028183000520908d0860310c9b3ac090000002d003c4f850100000000000000000000000000" }, // Black Ring Citadel Wing 1, frame 477928
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.BloodFusedBlackRingGargoyleForgotten), NpcCastPhase.Complete, 0x1D9C4u, 0x12B19C9u, 16u, false, "642cd3d60000c3500001d9c4000a000000040000001508cd8904181028183000520908d0860310c9b3ac090000002d003c4f850100000000000000000000000001" }, // Black Ring Citadel Wing 1, frame 477928
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.BloodFusedBlackRingGargoylePBAOEFear), NpcCastPhase.Begin, 0x1D9C4u, 0x1D9C4u, 21u, false, "642cd3d60000c3500001d9c40004000000040000001408cd8904181528183000520808d0860310c4b3070000002d0004f8e60100000000000000000000000000" }, // Black Ring Citadel Wing 1, frame 479518
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.BloodFusedBlackRingGargoylePBAOEFear), NpcCastPhase.Complete, 0x1D9C4u, 0x1D9C4u, 21u, false, "642cd3d60000c3500001d9c4000a000000040000001408cd8904181528183000520808d0860310c4b3070000002d0004f8e60100000000000000000000000001" }, // Black Ring Citadel Wing 1, frame 479518
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.ExcorantImmunityShield), NpcCastPhase.Begin, 0x1D617u, 0x1D617u, 2u, false, "642cd3d60000c3500001d6170004000000040000001408829c03180228183000520808d086031097ac070000002d0008a6a00100000000000000000000000000" }, // Black Ring Citadel Wing 1, frame 448327
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.ExcorantImmunityShield), NpcCastPhase.Complete, 0x1D617u, 0x1D617u, 2u, false, "642cd3d60000c3500001d617000a000000040000001408829c03180228183000520808d086031097ac070000002d0008a6a00100000000000000000000000001" }, // Black Ring Citadel Wing 1, frame 448327
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.DemonLordChathaInferno), NpcCastPhase.Begin, 0x73855u, 0x73855u, 7u, false, "642cd3d60000c350000738550004000000040000001708cd8904180728183000520808d0860310d5f01c60c8010000002d000d5519010000000000000000000000c800" }, // Black Ring Citadel Wing 2, frame 663835
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.DemonLordChathaInferno), NpcCastPhase.Complete, 0x73855u, 0x73855u, 7u, false, "642cd3d60000c35000073855000a000000040000001708cd8904180728183000520808d0860310d5f01c60c8010000002d000d5519010000000000000000000000c801" }, // Black Ring Citadel Wing 2, frame 664065
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.DemonLordChathaPowerSmash), NpcCastPhase.Begin, 0x73855u, 0x73855u, 10u, false, "642cd3d60000c350000738550004000000040000001608cd8904180a28183000520808d0860310d5f01c60640000002d003b18a90100000000000000000000006400" }, // Black Ring Citadel Wing 2, frame 664457
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.DemonLordChathaPowerSmash), NpcCastPhase.Complete, 0x73855u, 0x73855u, 10u, false, "642cd3d60000c35000073855000a000000040000001608cd8904180a28183000520808d0860310d5f01c60640000002d003b18a90100000000000000000000006401" }, // Black Ring Citadel Wing 2, frame 664550
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.DemonLordChathaSavageToss), NpcCastPhase.Begin, 0x73855u, 0x12090C2u, 18u, false, "642cd3d60000c350000738550004000000040000001708cd8904181228183000520908d0860310c2a1820960320000002d003c57670100000000000000000000003200" }, // Black Ring Citadel Wing 2, frame 666316
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.DemonLordChathaSavageToss), NpcCastPhase.Complete, 0x73855u, 0x12090C2u, 18u, false, "642cd3d60000c35000073855000a000000040000001708cd8904181228183000520908d0860310c2a1820960320000002d003c57670100000000000000000000003201" }, // Black Ring Citadel Wing 2, frame 666393
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.ChathaCommanderLastingBurn), NpcCastPhase.Begin, 0x70FB2u, 0x131B443u, 12u, false, "642cd3d60000c35000070fb20004000000040000001808829c03180c28183000520908d0860310c3e8c60960c8010000002d000d550e010000000000000000000000c800" }, // Black Ring Citadel Wing 2, frame 622421
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.ChathaCommanderLastingBurn), NpcCastPhase.Complete, 0x70FB2u, 0x131B443u, 12u, false, "642cd3d60000c35000070fb2000a000000040000001808829c03180c28183000520908d0860310c3e8c60960c8010000002d000d550e010000000000000000000000c801" }, // Black Ring Citadel Wing 2, frame 622695
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.SeruahAstralForce), NpcCastPhase.Begin, 0x70FB1u, 0x12E32F7u, 20u, false, "642cd3d60000c35000070fb10004000000040000001708829c03181428183000520908d0860310f7e5b80960640000002d003c50120100000000000000000000006400" }, // Black Ring Citadel Wing 2, frame 595861
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.SeruahAstralForce), NpcCastPhase.Complete, 0x70FB1u, 0x12E32F7u, 20u, false, "642cd3d60000c35000070fb1000a000000040000001708829c03181428183000520908d0860310f7e5b80960640000002d003c50120100000000000000000000006401" }, // Black Ring Citadel Wing 2, frame 596036
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.SuccubusFrostwind), NpcCastPhase.Begin, 0x70FB3u, 0x70FB3u, 3u, false, "642cd3d60000c35000070fb30004000000040000001708cd8904180328183000520808d0860310b39f1c60c8010000002d000d5549010000000000000000000000c800" }, // Black Ring Citadel Wing 2, frame 448510
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.SuccubusFrostwind), NpcCastPhase.Complete, 0x70FB3u, 0x70FB3u, 3u, false, "642cd3d60000c35000070fb3000a000000040000001708cd8904180328183000520808d0860310b39f1c60c8010000002d000d5549010000000000000000000000c801" }, // Black Ring Citadel Wing 2, frame 448709
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.SuccubusCharmed), NpcCastPhase.Begin, 0x70FB3u, 0x131B443u, 5u, false, "642cd3d60000c35000070fb30004000000040000001708cd8904180528183000520908d0860310c3e8c60960640000002d0004ddd60100000000000000000000006400" }, // Black Ring Citadel Wing 2, frame 449163
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.SuccubusCharmed), NpcCastPhase.Complete, 0x70FB3u, 0x131B443u, 5u, false, "642cd3d60000c35000070fb3000a000000040000001708cd8904180528183000520908d0860310c3e8c60960640000002d0004ddd60100000000000000000000006401" }, // Black Ring Citadel Wing 2, frame 449313
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.ShadowImpLordOverwhelmingDarkness), NpcCastPhase.Begin, 0x1FECCu, 0x1FECCu, 4u, false, "642cd3d60000c3500001fecc0004000000040000001408db8904180428183000520808d0860310ccfd070000002d003db17f0100000000000000000000000000" }, // Black Ring Citadel, frame 109387
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.ShadowImpLordOverwhelmingDarkness), NpcCastPhase.Complete, 0x1FECCu, 0x1FECCu, 4u, false, "642cd3d60000c3500001fecc000a000000040000001408db8904180428183000520808d0860310ccfd070000002d003db17f0100000000000000000000000001" }, // Black Ring Citadel, frame 109387
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.ShadowImpLordConsumeShadows), NpcCastPhase.Begin, 0x1FECCu, 0x1FECCu, 5u, false, "642cd3d60000c3500001fecc0004000000040000001408db8904180528183000520808d0860310ccfd070000002d003c745d0100000000000000000000000000" }, // Black Ring Citadel, frame 109389
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.ShadowImpLordConsumeShadows), NpcCastPhase.Complete, 0x1FECCu, 0x1FECCu, 5u, false, "642cd3d60000c3500001fecc000a000000040000001408db8904180528183000520808d0860310ccfd070000002d003c745d0100000000000000000000000001" }, // Black Ring Citadel, frame 109389
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.LeviathusPunchDrunk), NpcCastPhase.Begin, 0x21E45u, 0x130F8BCu, 7u, false, "642cd3d60000c35000021e450004000000040000001508cd8904180728183000520908d0860310bcf1c3090000002d000d55060100000000000000000000000000" }, // Black Ring Citadel, frame 266786
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.LeviathusPunchDrunk), NpcCastPhase.Complete, 0x21E45u, 0x130F8BCu, 7u, false, "642cd3d60000c35000021e45000a000000040000001508cd8904180728183000520908d0860310bcf1c3090000002d000d55060100000000000000000000000001" }, // Black Ring Citadel, frame 266786
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.LeviathusIgnited), NpcCastPhase.Begin, 0x21E45u, 0x131ACE6u, 13u, false, "642cd3d60000c35000021e450004000000040000001508cd8904180d28183000520908d0860310e6d9c6090000002d000d55080100000000000000000000000000" }, // Black Ring Citadel, frame 267160
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.LeviathusIgnited), NpcCastPhase.Complete, 0x21E45u, 0x131ACE6u, 13u, false, "642cd3d60000c35000021e45000a000000040000001508cd8904180d28183000520908d0860310e6d9c6090000002d000d55080100000000000000000000000001" }, // Black Ring Citadel, frame 267160
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.LeviathusShieldOfTheVoid), NpcCastPhase.Begin, 0x21E45u, 0x21E45u, 15u, false, "642cd3d60000c35000021e450004000000040000001408cd8904180f28183000520808d0860310c5bc080000002d003c8d480100000000000000000000000000" }, // Black Ring Citadel, frame 267293
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.LeviathusShieldOfTheVoid), NpcCastPhase.Complete, 0x21E45u, 0x21E45u, 15u, false, "642cd3d60000c35000021e45000a000000040000001408cd8904180f28183000520808d0860310c5bc080000002d003c8d480100000000000000000000000001" }, // Black Ring Citadel, frame 267293
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.AthyrBastTouchOfFiftyWinters), NpcCastPhase.Begin, 0x1FECEu, 0x130C687u, 9u, false, "642cd3d60000c3500001fece0004000000040000001508829c03180928183000520908d0860310878dc3090000002d000c68530100000000000000000000000000" }, // Black Ring Citadel, frame 111015
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.AthyrBastTouchOfFiftyWinters), NpcCastPhase.Complete, 0x1FECEu, 0x130C687u, 9u, false, "642cd3d60000c3500001fece000a000000040000001508829c03180928183000520908d0860310878dc3090000002d000c68530100000000000000000000000001" }, // Black Ring Citadel, frame 111015
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.AthyrBastFrozen), NpcCastPhase.Begin, 0x1FECEu, 0x1FECEu, 11u, false, "642cd3d60000c3500001fece0004000000040000001408829c03180b28183000520808d0860310cefd070000002d000c68510100000000000000000000000000" }, // Black Ring Citadel, frame 111392
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.AthyrBastFrozen), NpcCastPhase.Complete, 0x1FECEu, 0x1FECEu, 11u, false, "642cd3d60000c3500001fece000a000000040000001408829c03180b28183000520808d0860310cefd070000002d000c68510100000000000000000000000001" }, // Black Ring Citadel, frame 111392
			{ typeof(StrongholdKits), nameof(StrongholdKits.ArbanusBloodDraw), NpcCastPhase.Begin, 0x1C3B9u, 0x120DDCAu, 16u, false, "642cd3d60000c3500001c3b90004000000040000001808829c03181028183000520908d0860310cabb830960ee050000002d003feb95010000000000000000000002ee00" }, // Thoth-Amon's Stronghold, frame 583321
			{ typeof(StrongholdKits), nameof(StrongholdKits.ArbanusBloodDraw), NpcCastPhase.Complete, 0x1C3B9u, 0x120DDCAu, 16u, false, "642cd3d60000c3500001c3b9000a000000040000001808829c03181028183000520908d0860310cabb830960ee050000002d003feb95010000000000000000000002ee01" }, // Thoth-Amon's Stronghold, frame 584518
			{ typeof(StrongholdKits), nameof(StrongholdKits.ArbanusUnholyWord), NpcCastPhase.Begin, 0x1C3B9u, 0x1C3B9u, 23u, false, "642cd3d60000c3500001c3b90004000000040000001708829c03181728183000520808d0860310b9870760ac020000002d0041066c0100000000000000000000012c00" }, // Thoth-Amon's Stronghold, frame 586104
			{ typeof(StrongholdKits), nameof(StrongholdKits.ArbanusUnholyWord), NpcCastPhase.Complete, 0x1C3B9u, 0x1C3B9u, 23u, false, "642cd3d60000c3500001c3b9000a000000040000001708829c03181728183000520808d0860310b9870760ac020000002d0041066c0100000000000000000000012c01" }, // Thoth-Amon's Stronghold, frame 586647
			{ typeof(StrongholdKits), nameof(StrongholdKits.HathorKaConsume), NpcCastPhase.Begin, 0x1C3B8u, 0x1C3B8u, 38u, false, "642cd3d60000c3500001c3b80004000000040000001408c1e80a182628183000520808d0860310b887070000002d00402f040100000000000000000000000000" }, // Thoth-Amon's Stronghold, frame 468784
			{ typeof(StrongholdKits), nameof(StrongholdKits.HathorKaConsume), NpcCastPhase.Complete, 0x1C3B8u, 0x1C3B8u, 38u, false, "642cd3d60000c3500001c3b8000a000000040000001408c1e80a182628183000520808d0860310b887070000002d00402f040100000000000000000000000001" }, // Thoth-Amon's Stronghold, frame 468785
			{ typeof(StrongholdKits), nameof(StrongholdKits.HathorKaConsume), NpcCastPhase.Begin, 0x1C3B8u, 0x1C3B8u, 5u, true, "642cd3d60000c3500001c3b80004000000040000001408829c03180528183000520808d0860310b887070000002d00402f040100000000000000000000000000" }, // Thoth-Amon's Stronghold, frame 460103
			{ typeof(StrongholdKits), nameof(StrongholdKits.HathorKaPestilentBolt), NpcCastPhase.Begin, 0x1C3B8u, 0x120DDCAu, 6u, false, "642cd3d60000c3500001c3b80004000000040000001808c1e80a180628183000520908d0860310cabb830960fa010000002d00402c4f010000000000000000000000fa00" }, // Thoth-Amon's Stronghold, frame 460106
			{ typeof(StrongholdKits), nameof(StrongholdKits.HathorKaPestilentBolt), NpcCastPhase.Complete, 0x1C3B8u, 0x120DDCAu, 6u, false, "642cd3d60000c3500001c3b8000a000000040000001808c1e80a180628183000520908d0860310cabb830960fa010000002d00402c4f010000000000000000000000fa01" }, // Thoth-Amon's Stronghold, frame 460407
			{ typeof(StrongholdKits), nameof(StrongholdKits.HathorKaPestilentBolt), NpcCastPhase.Abort, 0x1FDD4u, 0x1297865u, 114u, false, "642cd3d60000c3500001fdd40007000000040000001808c1e80a187228183000520908d0860310e5f0a50960fa010000002d00402c4f010000000000000000000000fa00" }, // Thoth-Amon's Stronghold, frame 527051
			{ typeof(StrongholdKits), nameof(StrongholdKits.HathorKaMiasma), NpcCastPhase.Begin, 0x1C3B8u, 0xB04B75Bu, 9u, false, "642cd3d60000c3500001c3b80004000000040000001808c1e80a180928183000520908d0860310dbee925860c8010000002d00402c50010000000000000000000000c800" }, // Thoth-Amon's Stronghold, frame 460894
			{ typeof(StrongholdKits), nameof(StrongholdKits.HathorKaMiasma), NpcCastPhase.Complete, 0x1C3B8u, 0xB04B75Bu, 9u, false, "642cd3d60000c3500001c3b8000a000000040000001808c1e80a180928183000520908d0860310dbee925860c8010000002d00402c50010000000000000000000000c801" }, // Thoth-Amon's Stronghold, frame 461165
			{ typeof(StrongholdKits), nameof(StrongholdKits.HathorKaVirulentSpark), NpcCastPhase.Begin, 0x1C3B8u, 0x1C3B8u, 20u, false, "642cd3d60000c3500001c3b80004000000040000001708c1e80a181428183000520808d0860310b8870760de020000002d004031c60100000000000000000000015e00" }, // Thoth-Amon's Stronghold, frame 464467
			{ typeof(StrongholdKits), nameof(StrongholdKits.HathorKaVirulentSpark), NpcCastPhase.Complete, 0x1C3B8u, 0x1C3B8u, 20u, false, "642cd3d60000c3500001c3b8000a000000040000001708c1e80a181428183000520808d0860310b8870760de020000002d004031c60100000000000000000000015e01" }, // Thoth-Amon's Stronghold, frame 465027
			{ typeof(StrongholdKits), nameof(StrongholdKits.DaimoneImmunity), NpcCastPhase.Begin, 0x1DECEu, 0x1DECEu, 2u, false, "642cd3d60000c3500001dece0004000000040000001608c1e80a180228183000520808d0860310cebd0760010000002d003fec030100000000000000000000000100" }, // Thoth-Amon's Stronghold, frame 201842
			{ typeof(StrongholdKits), nameof(StrongholdKits.DaimoneImmunity), NpcCastPhase.Complete, 0x1DECEu, 0x1DECEu, 2u, false, "642cd3d60000c3500001dece000a000000040000001608c1e80a180228183000520808d0860310cebd0760010000002d003fec030100000000000000000000000101" }, // Thoth-Amon's Stronghold, frame 201852
			{ typeof(StrongholdKits), nameof(StrongholdKits.DaimoneFury), NpcCastPhase.Begin, 0x1DECEu, 0x1DECEu, 3u, false, "642cd3d60000c3500001dece0004000000040000001408c1e80a180328183000520808d0860310cebd070000002d00425dc40100000000000000000000000000" }, // Thoth-Amon's Stronghold, frame 201852
			{ typeof(StrongholdKits), nameof(StrongholdKits.DaimoneFury), NpcCastPhase.Complete, 0x1DECEu, 0x1DECEu, 3u, false, "642cd3d60000c3500001dece000a000000040000001408c1e80a180328183000520808d0860310cebd070000002d00425dc40100000000000000000000000001" }, // Thoth-Amon's Stronghold, frame 201852
			{ typeof(StrongholdKits), nameof(StrongholdKits.DaimoneStagger), NpcCastPhase.Begin, 0x1DECEu, 0x1DECEu, 7u, false, "642cd3d60000c3500001dece0004000000040000001408829c03180728183000520808d0860310cebd070000002d004102320100000000000000000000000000" }, // Thoth-Amon's Stronghold, frame 202318
			{ typeof(StrongholdKits), nameof(StrongholdKits.DaimoneStagger), NpcCastPhase.Complete, 0x1DECEu, 0x1DECEu, 7u, false, "642cd3d60000c3500001dece000a000000040000001408829c03180728183000520808d0860310cebd070000002d004102320100000000000000000000000001" }, // Thoth-Amon's Stronghold, frame 202318
			{ typeof(StrongholdKits), nameof(StrongholdKits.IxionBrilliance), NpcCastPhase.Begin, 0x1DF79u, 0x1DF79u, 4u, false, "642cd3d60000c3500001df790004000000040000001708829c03180428183000520808d0860310f9be0760ac020000002d00425da10100000000000000000000012c00" }, // Thoth-Amon's Stronghold, frame 217693
			{ typeof(StrongholdKits), nameof(StrongholdKits.IxionBrilliance), NpcCastPhase.Complete, 0x1DF79u, 0x1DF79u, 4u, false, "642cd3d60000c3500001df79000a000000040000001708829c03180428183000520808d0860310f9be0760ac020000002d00425da10100000000000000000000012c01" }, // Thoth-Amon's Stronghold, frame 218015
			{ typeof(StrongholdKits), nameof(StrongholdKits.IxionBrilliance), NpcCastPhase.Abort, 0x1F66Eu, 0x1F66Eu, 146u, false, "642cd3d60000c3500001f66e0007000000040000001808829c0318920128183000520808d0860310eeec0760ac020000002d00425da10100000000000000000000012c00" }, // Thoth-Amon's Stronghold, frame 416189
			{ typeof(StrongholdKits), nameof(StrongholdKits.IxionImmunity), NpcCastPhase.Begin, 0x1EBC0u, 0x1EBC0u, 4u, false, "642cd3d60000c3500001ebc00004000000040000001608829c03180428183000520808d0860310c0d70760010000002d003fec030100000000000000000000000100" }, // Thoth-Amon's Stronghold, frame 314961
			{ typeof(StrongholdKits), nameof(StrongholdKits.IxionImmunity), NpcCastPhase.Complete, 0x1EBC0u, 0x1EBC0u, 4u, false, "642cd3d60000c3500001ebc0000a000000040000001608829c03180428183000520808d0860310c0d70760010000002d003fec030100000000000000000000000101" }, // Thoth-Amon's Stronghold, frame 314964
			{ typeof(StrongholdKits), nameof(StrongholdKits.IxionFury), NpcCastPhase.Begin, 0x1EBC0u, 0x1EBC0u, 5u, false, "642cd3d60000c3500001ebc00004000000040000001408829c03180528183000520808d0860310c0d7070000002d00425dc40100000000000000000000000000" }, // Thoth-Amon's Stronghold, frame 314964
			{ typeof(StrongholdKits), nameof(StrongholdKits.IxionFury), NpcCastPhase.Complete, 0x1EBC0u, 0x1EBC0u, 5u, false, "642cd3d60000c3500001ebc0000a000000040000001408829c03180528183000520808d0860310c0d7070000002d00425dc40100000000000000000000000001" }, // Thoth-Amon's Stronghold, frame 314964
			{ typeof(StrongholdKits), nameof(StrongholdKits.KharonImmunity), NpcCastPhase.Begin, 0x1DECFu, 0x1DECFu, 2u, false, "642cd3d60000c3500001decf0004000000040000001608c1e80a180228183000520808d0860310cfbd0760010000002d003fec030100000000000000000000000100" }, // Thoth-Amon's Stronghold, frame 201858
			{ typeof(StrongholdKits), nameof(StrongholdKits.KharonImmunity), NpcCastPhase.Complete, 0x1DECFu, 0x1DECFu, 2u, false, "642cd3d60000c3500001decf000a000000040000001608c1e80a180228183000520808d0860310cfbd0760010000002d003fec030100000000000000000000000101" }, // Thoth-Amon's Stronghold, frame 201860
			{ typeof(StrongholdKits), nameof(StrongholdKits.KharonIncinerate), NpcCastPhase.Begin, 0x1DECFu, 0x125E71Cu, 4u, false, "642cd3d60000c3500001decf0004000000040000001808829c03180428183000520908d08603109cce970960ac020000002d0041005d0100000000000000000000012c00" }, // Thoth-Amon's Stronghold, frame 202187
			{ typeof(StrongholdKits), nameof(StrongholdKits.KharonIncinerate), NpcCastPhase.Complete, 0x1DECFu, 0x125E71Cu, 4u, false, "642cd3d60000c3500001decf000a000000040000001808829c03180428183000520908d08603109cce970960ac020000002d0041005d0100000000000000000000012c01" }, // Thoth-Amon's Stronghold, frame 202407
			{ typeof(StrongholdKits), nameof(StrongholdKits.KharonLivingFirestorm), NpcCastPhase.Begin, 0x1DECFu, 0x112FE23u, 15u, false, "642cd3d60000c3500001decf0004000000040000001808829c03180f28183000520908d0860310a3fccb0860ac020000002d004117d00100000000000000000000012c00" }, // Thoth-Amon's Stronghold, frame 205833
			{ typeof(StrongholdKits), nameof(StrongholdKits.KharonLivingFirestorm), NpcCastPhase.Complete, 0x1DECFu, 0x112FE23u, 15u, false, "642cd3d60000c3500001decf000a000000040000001808829c03180f28183000520908d0860310a3fccb0860ac020000002d004117d00100000000000000000000012c01" }, // Thoth-Amon's Stronghold, frame 206529
			{ typeof(StrongholdKits), nameof(StrongholdKits.GyasImpel), NpcCastPhase.Begin, 0x20D88u, 0x20D88u, 3u, false, "642cd3d60000c35000020d880004000000040000001708829c03180328183000520808d0860310889b0860ac020000002d003fdd610100000000000000000000012c00" }, // Thoth-Amon's Stronghold, frame 643197
			{ typeof(StrongholdKits), nameof(StrongholdKits.GyasImpel), NpcCastPhase.Complete, 0x20D88u, 0x20D88u, 3u, false, "642cd3d60000c35000020d88000a000000040000001708829c03180328183000520808d0860310889b0860ac020000002d003fdd610100000000000000000000012c01" }, // Thoth-Amon's Stronghold, frame 643471
			{ typeof(StrongholdKits), nameof(StrongholdKits.GyasImmunity), NpcCastPhase.Begin, 0x20D88u, 0x20D88u, 4u, false, "642cd3d60000c35000020d880004000000040000001608829c03180428183000520808d0860310889b0860010000002d003fec030100000000000000000000000100" }, // Thoth-Amon's Stronghold, frame 643477
			{ typeof(StrongholdKits), nameof(StrongholdKits.GyasImmunity), NpcCastPhase.Complete, 0x20D88u, 0x20D88u, 4u, false, "642cd3d60000c35000020d88000a000000040000001608829c03180428183000520808d0860310889b0860010000002d003fec030100000000000000000000000101" }, // Thoth-Amon's Stronghold, frame 643480
			{ typeof(StrongholdKits), nameof(StrongholdKits.GyasSecondFormImpel), NpcCastPhase.Begin, 0x20E7Bu, 0x20E7Bu, 3u, false, "642cd3d60000c35000020e7b0004000000040000001708cd8904180328183000520808d0860310fb9c0860ac020000002d003fdd610100000000000000000000012c00" }, // Thoth-Amon's Stronghold, frame 664617
			{ typeof(StrongholdKits), nameof(StrongholdKits.GyasSecondFormImpel), NpcCastPhase.Complete, 0x20E7Bu, 0x20E7Bu, 3u, false, "642cd3d60000c35000020e7b000a000000040000001708cd8904180328183000520808d0860310fb9c0860ac020000002d003fdd610100000000000000000000012c01" }, // Thoth-Amon's Stronghold, frame 665268
			{ typeof(StrongholdKits), nameof(StrongholdKits.GyasSecondFormImpel), NpcCastPhase.Abort, 0x319E3u, 0x319E3u, 156u, false, "642cd3d60000c350000319e30007000000040000001808cd8904189c0128183000520808d0860310e3b30c60ac020000002d003fdd610100000000000000000000012c00" }, // Thoth-Amon's Stronghold, frame 278038
			{ typeof(StrongholdKits), nameof(StrongholdKits.GyasSecondFormImmunity), NpcCastPhase.Begin, 0x20E7Bu, 0x20E7Bu, 4u, false, "642cd3d60000c35000020e7b0004000000040000001608cd8904180428183000520808d0860310fb9c0860010000002d003fec030100000000000000000000000100" }, // Thoth-Amon's Stronghold, frame 665271
			{ typeof(StrongholdKits), nameof(StrongholdKits.GyasSecondFormImmunity), NpcCastPhase.Complete, 0x20E7Bu, 0x20E7Bu, 4u, false, "642cd3d60000c35000020e7b000a000000040000001608cd8904180428183000520808d0860310fb9c0860010000002d003fec030100000000000000000000000101" }, // Thoth-Amon's Stronghold, frame 665274
			{ typeof(StrongholdKits), nameof(StrongholdKits.GyasSecondFormSnareProtection), NpcCastPhase.Begin, 0x20E7Bu, 0x20E7Bu, 5u, false, "642cd3d60000c35000020e7b0004000000040000001408cd8904180528183000520808d0860310fb9c080000002d0041ca4a0100000000000000000000000000" }, // Thoth-Amon's Stronghold, frame 665274
			{ typeof(StrongholdKits), nameof(StrongholdKits.GyasSecondFormSnareProtection), NpcCastPhase.Complete, 0x20E7Bu, 0x20E7Bu, 5u, false, "642cd3d60000c35000020e7b000a000000040000001408cd8904180528183000520808d0860310fb9c080000002d0041ca4a0100000000000000000000000001" }, // Thoth-Amon's Stronghold, frame 665274
			{ typeof(StrongholdKits), nameof(StrongholdKits.GyasSecondFormWhirlwind), NpcCastPhase.Begin, 0x20E7Bu, 0x20E7Bu, 9u, false, "642cd3d60000c35000020e7b0004000000040000001708cd8904180928183000520808d0860310fb9c0860b6020000002d004111850100000000000000000000013600" }, // Thoth-Amon's Stronghold, frame 666932
			{ typeof(StrongholdKits), nameof(StrongholdKits.GyasSecondFormWhirlwind), NpcCastPhase.Complete, 0x20E7Bu, 0x20E7Bu, 9u, false, "642cd3d60000c35000020e7b000a000000040000001708cd8904180928183000520808d0860310fb9c0860b6020000002d004111850100000000000000000000013601" }, // Thoth-Amon's Stronghold, frame 667645
			{ typeof(StrongholdKits), nameof(StrongholdKits.GyasSecondFormWhirlwind), NpcCastPhase.Abort, 0x20E7Bu, 0x20E7Bu, 95u, false, "642cd3d60000c35000020e7b0007000000040000001708cd8904185f28183000520808d0860310fb9c0860b6020000002d004111850100000000000000000000013600" }, // Thoth-Amon's Stronghold, frame 696318
			{ typeof(StrongholdKits), nameof(StrongholdKits.GyasSecondFormHeedless), NpcCastPhase.Begin, 0x20E7Bu, 0x20E7Bu, 24u, false, "642cd3d60000c35000020e7b0004000000040000001708cd8904181828183000520808d0860310fb9c0860c8010000002d00414d02010000000000000000000000c800" }, // Thoth-Amon's Stronghold, frame 672663
			{ typeof(StrongholdKits), nameof(StrongholdKits.GyasSecondFormHeedless), NpcCastPhase.Complete, 0x20E7Bu, 0x20E7Bu, 24u, false, "642cd3d60000c35000020e7b000a000000040000001708cd8904181828183000520808d0860310fb9c0860c8010000002d00414d02010000000000000000000000c801" }, // Thoth-Amon's Stronghold, frame 673054
			{ typeof(StrongholdKits), nameof(StrongholdKits.GyasSecondFormExecute), NpcCastPhase.Begin, 0x20E7Bu, 0x112FE23u, 25u, false, "642cd3d60000c35000020e7b0004000000040000001808cd8904181928183000520908d0860310a3fccb0860c8010000002d004110eb010000000000000000000000c800" }, // Thoth-Amon's Stronghold, frame 673142
			{ typeof(StrongholdKits), nameof(StrongholdKits.GyasSecondFormExecute), NpcCastPhase.Complete, 0x20E7Bu, 0x112FE23u, 25u, false, "642cd3d60000c35000020e7b000a000000040000001808cd8904181928183000520908d0860310a3fccb0860c8010000002d004110eb010000000000000000000000c801" }, // Thoth-Amon's Stronghold, frame 673551
			{ typeof(StrongholdKits), nameof(StrongholdKits.KeeperGlacier), NpcCastPhase.Begin, 0x9EEAu, 0x9EEAu, 167u, false, "642cd3d60000c35000009eea0004000000040000001508829c0318a70128183000520808d0860310eabd020000002d0040806a0100000000000000000000000000" }, // Thoth-Amon's Stronghold: Upper Floor, frame 24282
			{ typeof(StrongholdKits), nameof(StrongholdKits.KeeperGlacier), NpcCastPhase.Complete, 0x9EEAu, 0x9EEAu, 167u, false, "642cd3d60000c35000009eea000a000000040000001508829c0318a70128183000520808d0860310eabd020000002d0040806a0100000000000000000000000001" }, // Thoth-Amon's Stronghold: Upper Floor, frame 24282
			{ typeof(StrongholdKits), nameof(StrongholdKits.KeeperGlacier2), NpcCastPhase.Begin, 0x9EEAu, 0x9EEAu, 168u, false, "642cd3d60000c35000009eea0004000000040000001808f2a30518a80128083000520808d0860310eabd0260f4030000000100408623010000000000000000000001f400" }, // Thoth-Amon's Stronghold: Upper Floor, frame 24284
			{ typeof(StrongholdKits), nameof(StrongholdKits.KeeperGlacier2), NpcCastPhase.Complete, 0x9EEAu, 0x9EEAu, 168u, false, "642cd3d60000c35000009eea000a000000040000001808f2a30518a80128083000520808d0860310eabd0260f4030000000100408623010000000000000000000001f401" }, // Thoth-Amon's Stronghold: Upper Floor, frame 24405
			{ typeof(StrongholdKits), nameof(StrongholdKits.KeeperGlacier2), NpcCastPhase.Abort, 0x36E0Cu, 0x36E0Cu, 206u, false, "642cd3d60000c35000036e0c0007000000040000001808f2a30518ce0128083000520808d08603108cdc0d60f4030000000100408623010000000000000000000001f400" }, // Thoth-Amon's Stronghold: Upper Floor, frame 387365
			{ typeof(StrongholdKits), nameof(StrongholdKits.KeeperAnimateArtifact), NpcCastPhase.Begin, 0x9EEAu, 0x9EEAu, 186u, false, "642cd3d60000c35000009eea0004000000040000001808829c0318ba0128183000520808d0860310eabd0260ac020000002d004084820100000000000000000000012c00" }, // Thoth-Amon's Stronghold: Upper Floor, frame 28961
			{ typeof(StrongholdKits), nameof(StrongholdKits.KeeperAnimateArtifact), NpcCastPhase.Complete, 0x9EEAu, 0x9EEAu, 186u, false, "642cd3d60000c35000009eea000a000000040000001808829c0318ba0128183000520808d0860310eabd0260ac020000002d004084820100000000000000000000012c01" }, // Thoth-Amon's Stronghold: Upper Floor, frame 29344
			{ typeof(StrongholdKits), nameof(StrongholdKits.FavoredSpiritualAttunement), NpcCastPhase.Begin, 0xAB43u, 0xAB43u, 81u, false, "642cd3d60000c3500000ab430004000000040000001408829c03185128183000520808d0860310c3d6020000002d00407b470100000000000000000000000000" }, // Thoth-Amon's Stronghold: Upper Floor, frame 9977
			{ typeof(StrongholdKits), nameof(StrongholdKits.FavoredSpiritualAttunement), NpcCastPhase.Complete, 0xAB43u, 0xAB43u, 81u, false, "642cd3d60000c3500000ab43000a000000040000001408829c03185128183000520808d0860310c3d6020000002d00407b470100000000000000000000000001" }, // Thoth-Amon's Stronghold: Upper Floor, frame 9977
			{ typeof(StrongholdKits), nameof(StrongholdKits.FavoredHalo), NpcCastPhase.Begin, 0xAB43u, 0xAB43u, 82u, false, "642cd3d60000c3500000ab430004000000040000001708829c03185228183000520808d0860310c3d60260ac020000002d004066d40100000000000000000000012c00" }, // Thoth-Amon's Stronghold: Upper Floor, frame 9996
			{ typeof(StrongholdKits), nameof(StrongholdKits.FavoredHalo), NpcCastPhase.Complete, 0xAB43u, 0xAB43u, 82u, false, "642cd3d60000c3500000ab43000a000000040000001708829c03185228183000520808d0860310c3d60260ac020000002d004066d40100000000000000000000012c01" }, // Thoth-Amon's Stronghold: Upper Floor, frame 10388
			{ typeof(StrongholdKits), nameof(StrongholdKits.FavoredHalo), NpcCastPhase.Abort, 0xAB43u, 0xAB43u, 182u, false, "642cd3d60000c3500000ab430007000000040000001808829c0318b60128183000520808d0860310c3d60260ac020000002d004066d40100000000000000000000012c00" }, // Thoth-Amon's Stronghold: Upper Floor, frame 46655
			{ typeof(StrongholdKits), nameof(StrongholdKits.FavoredHolyArc), NpcCastPhase.Begin, 0xAB43u, 0xAB43u, 83u, false, "642cd3d60000c3500000ab430004000000040000001708829c03185328183000520808d0860310c3d60260fa010000002d00406611010000000000000000000000fa00" }, // Thoth-Amon's Stronghold: Upper Floor, frame 10397
			{ typeof(StrongholdKits), nameof(StrongholdKits.FavoredHolyArc), NpcCastPhase.Complete, 0xAB43u, 0xAB43u, 83u, false, "642cd3d60000c3500000ab43000a000000040000001708829c03185328183000520808d0860310c3d60260fa010000002d00406611010000000000000000000000fa01" }, // Thoth-Amon's Stronghold: Upper Floor, frame 10781
			{ typeof(StrongholdKits), nameof(StrongholdKits.FavoredHolyArc), NpcCastPhase.Abort, 0x36E0Bu, 0x36E0Bu, 235u, false, "642cd3d60000c35000036e0b0007000000040000001808829c0318eb0128183000520808d08603108bdc0d60fa010000002d00406611010000000000000000000000fa00" }, // Thoth-Amon's Stronghold: Upper Floor, frame 329859
			{ typeof(StrongholdKits), nameof(StrongholdKits.FavoredSmite), NpcCastPhase.Begin, 0xAB43u, 0x105B4DFu, 84u, false, "642cd3d60000c3500000ab430004000000040000001808829c03185428183000520908d0860310dfe9960860b4010000002d004065ae010000000000000000000000b400" }, // Thoth-Amon's Stronghold: Upper Floor, frame 10785
			{ typeof(StrongholdKits), nameof(StrongholdKits.FavoredSmite), NpcCastPhase.Complete, 0xAB43u, 0x105B4DFu, 84u, false, "642cd3d60000c3500000ab43000a000000040000001808829c03185428183000520908d0860310dfe9960860b4010000002d004065ae010000000000000000000000b401" }, // Thoth-Amon's Stronghold: Upper Floor, frame 11072
			{ typeof(StrongholdKits), nameof(StrongholdKits.FavoredSmite), NpcCastPhase.Abort, 0x1E005u, 0x210EA9Eu, 84u, false, "642cd3d60000c3500001e0050007000000040000001808829c03185428183000520908d08603109ed5c31060b4010000002d004065ae010000000000000000000000b400" }, // Thoth-Amon's Stronghold: Upper Floor, frame 421389
			{ typeof(StrongholdKits), nameof(StrongholdKits.HollowKnightSingingSword), NpcCastPhase.Begin, 0x9EFAu, 0x9EFAu, 5u, false, "642cd3d60000c35000009efa0004000000040000001408829c03180528183000520808d0860310fabd020000002d0041bbb00100000000000000000000000000" }, // Thoth-Amon's Stronghold: Upper Floor, frame 67375
			{ typeof(StrongholdKits), nameof(StrongholdKits.HollowKnightSingingSword), NpcCastPhase.Complete, 0x9EFAu, 0x9EFAu, 5u, false, "642cd3d60000c35000009efa000a000000040000001408829c03180528183000520808d0860310fabd020000002d0041bbb00100000000000000000000000001" }, // Thoth-Amon's Stronghold: Upper Floor, frame 67375
			{ typeof(StrongholdKits), nameof(StrongholdKits.HollowKnightShatter), NpcCastPhase.Begin, 0x9EFAu, 0x9EFAu, 17u, false, "642cd3d60000c35000009efa0004000000040000001608829c03181128183000520808d0860310fabd0260640000002d004088ac0100000000000000000000006400" }, // Thoth-Amon's Stronghold: Upper Floor, frame 71583
			{ typeof(StrongholdKits), nameof(StrongholdKits.HollowKnightShatter), NpcCastPhase.Complete, 0x9EFAu, 0x9EFAu, 17u, false, "642cd3d60000c35000009efa000a000000040000001608829c03181128183000520808d0860310fabd0260640000002d004088ac0100000000000000000000006401" }, // Thoth-Amon's Stronghold: Upper Floor, frame 71759
			{ typeof(StrongholdKits), nameof(StrongholdKits.SlaveOfDemonicSweep), NpcCastPhase.Begin, 0x3B588u, 0x3B588u, 3u, false, "642cd3d60000c3500003b5880004000000040000001708cd8904180328183000520808d086031088eb0e60b4010000002d0040f631010000000000000000000000b400" }, // Thoth-Amon's Stronghold: Upper Floor, frame 121815
			{ typeof(StrongholdKits), nameof(StrongholdKits.SlaveOfDemonicSweep), NpcCastPhase.Complete, 0x3B588u, 0x3B588u, 3u, false, "642cd3d60000c3500003b588000a000000040000001708cd8904180328183000520808d086031088eb0e60b4010000002d0040f631010000000000000000000000b401" }, // Thoth-Amon's Stronghold: Upper Floor, frame 122186
			{ typeof(StrongholdKits), nameof(StrongholdKits.SlaveOfRage), NpcCastPhase.Begin, 0x3B588u, 0x3B588u, 21u, false, "642cd3d60000c3500003b5880004000000040000001708cd8904181528183000520808d086031088eb0e6096010000002d00414a510100000000000000000000009600" }, // Thoth-Amon's Stronghold: Upper Floor, frame 127104
			{ typeof(StrongholdKits), nameof(StrongholdKits.SlaveOfRage), NpcCastPhase.Complete, 0x3B588u, 0x3B588u, 21u, false, "642cd3d60000c3500003b588000a000000040000001708cd8904181528183000520808d086031088eb0e6096010000002d00414a510100000000000000000000009601" }, // Thoth-Amon's Stronghold: Upper Floor, frame 127389
			{ typeof(StrongholdKits), nameof(StrongholdKits.PhylacteryUnholyRetribution), NpcCastPhase.Begin, 0xAB40u, 0xAB40u, 1u, false, "642cd3d60000c3500000ab400004000000040000001408db8904180128183000520808d0860310c0d6020000002d004066fb0100000000000000000000000000" }, // Thoth-Amon's Stronghold: Upper Floor, frame 20971
			{ typeof(StrongholdKits), nameof(StrongholdKits.PhylacteryUnholyRetribution), NpcCastPhase.Complete, 0xAB40u, 0xAB40u, 1u, false, "642cd3d60000c3500000ab40000a000000040000001408db8904180128183000520808d0860310c0d6020000002d004066fb0100000000000000000000000001" }, // Thoth-Amon's Stronghold: Upper Floor, frame 20971
			{ typeof(StrongholdKits), nameof(StrongholdKits.PhylacterySoulFlay), NpcCastPhase.Begin, 0xAB40u, 0xAB40u, 2u, false, "642cd3d60000c3500000ab400004000000040000001708db8904180228183000520808d0860310c0d6026096010000002d004155f10100000000000000000000009600" }, // Thoth-Amon's Stronghold: Upper Floor, frame 20979
			{ typeof(StrongholdKits), nameof(StrongholdKits.PhylacterySoulFlay), NpcCastPhase.Complete, 0xAB40u, 0xAB40u, 2u, false, "642cd3d60000c3500000ab40000a000000040000001708db8904180228183000520808d0860310c0d6026096010000002d004155f10100000000000000000000009601" }, // Thoth-Amon's Stronghold: Upper Floor, frame 21271
			{ typeof(StrongholdKits), nameof(StrongholdKits.PhylacterySoulFlay), NpcCastPhase.Abort, 0xAB3Fu, 0xAB3Fu, 31u, false, "642cd3d60000c3500000ab3f0007000000040000001708db8904181f28183000520808d0860310bfd6026096010000002d004155f10100000000000000000000009600" }, // Thoth-Amon's Stronghold: Upper Floor, frame 40761
			{ typeof(StrongholdKits), nameof(StrongholdKits.ThothAmonIdleImmunityAndTaunt), NpcCastPhase.Begin, 0x37DDDu, 0x37DDDu, 2u, false, "642cd3d60000c35000037ddd0004000000040000001608c1e80a180228183000520808d0860310ddfb0d60010000002d003fec020100000000000000000000000100" }, // Thoth-Amon's Stronghold: Upper Floor, frame 148030
			{ typeof(StrongholdKits), nameof(StrongholdKits.ThothAmonIdleImmunityAndTaunt), NpcCastPhase.Complete, 0x37DDDu, 0x37DDDu, 2u, false, "642cd3d60000c35000037ddd000a000000040000001608c1e80a180228183000520808d0860310ddfb0d60010000002d003fec020100000000000000000000000101" }, // Thoth-Amon's Stronghold: Upper Floor, frame 148032
			{ typeof(StrongholdKits), nameof(StrongholdKits.ThothAmonSoulChannel), NpcCastPhase.Begin, 0x37DDDu, 0x37DDDu, 3u, false, "642cd3d60000c35000037ddd0004000000040000001708c1e80a180328183000520808d0860310ddfb0d60d8040000002d00411df30100000000000000000000025800" }, // Thoth-Amon's Stronghold: Upper Floor, frame 148040
			{ typeof(StrongholdKits), nameof(StrongholdKits.ThothAmonSoulChannel), NpcCastPhase.Complete, 0x37DDDu, 0x37DDDu, 3u, false, "642cd3d60000c35000037ddd000a000000040000001708c1e80a180328183000520808d0860310ddfb0d60d8040000002d00411df30100000000000000000000025801" }, // Thoth-Amon's Stronghold: Upper Floor, frame 148086
			{ typeof(StrongholdKits), nameof(StrongholdKits.ThothAmonSoulChannel), NpcCastPhase.Abort, 0x37DDDu, 0x37DDDu, 100u, false, "642cd3d60000c35000037ddd0007000000040000001708c1e80a186428183000520808d0860310ddfb0d60d8040000002d00411df30100000000000000000000025800" }, // Thoth-Amon's Stronghold: Upper Floor, frame 159467
			{ typeof(StrongholdKits), nameof(StrongholdKits.ThothAmonImmunityAndTaunt), NpcCastPhase.Begin, 0x3B3E1u, 0x3B3E1u, 34u, false, "642cd3d60000c3500003b3e10004000000040000001608829c03182228183000520808d0860310e1e70e60010000002d003fec020100000000000000000000000100" }, // Thoth-Amon's Stronghold: Upper Floor, frame 4812
			{ typeof(StrongholdKits), nameof(StrongholdKits.ThothAmonImmunityAndTaunt), NpcCastPhase.Complete, 0x3B3E1u, 0x3B3E1u, 34u, false, "642cd3d60000c3500003b3e1000a000000040000001608829c03182228183000520808d0860310e1e70e60010000002d003fec020100000000000000000000000101" }, // Thoth-Amon's Stronghold: Upper Floor, frame 4814
			{ typeof(StrongholdKits), nameof(StrongholdKits.ThothAmonSet), NpcCastPhase.Begin, 0x3B3E1u, 0x12B19C9u, 35u, false, "642cd3d60000c3500003b3e10004000000040000001808829c03182328183000520908d0860310c9b3ac0960f4030000002d004165f3010000000000000000000001f400" }, // Thoth-Amon's Stronghold: Upper Floor, frame 4825
			{ typeof(StrongholdKits), nameof(StrongholdKits.ThothAmonSet), NpcCastPhase.Complete, 0x3B3E1u, 0x12B19C9u, 35u, false, "642cd3d60000c3500003b3e1000a000000040000001808829c03182328183000520908d0860310c9b3ac0960f4030000002d004165f3010000000000000000000001f401" }, // Thoth-Amon's Stronghold: Upper Floor, frame 5483
			{ typeof(StrongholdKits), nameof(StrongholdKits.ThothAmonSacrilege), NpcCastPhase.Begin, 0x3B3E1u, 0x105B4DFu, 37u, false, "642cd3d60000c3500003b3e10004000000040000001808829c03182528183000520908d0860310dfe9960860c8010000002d0040d8f5010000000000000000000000c800" }, // Thoth-Amon's Stronghold: Upper Floor, frame 5780
			{ typeof(StrongholdKits), nameof(StrongholdKits.ThothAmonSacrilege), NpcCastPhase.Complete, 0x3B3E1u, 0x105B4DFu, 37u, false, "642cd3d60000c3500003b3e1000a000000040000001808829c03182528183000520908d0860310dfe9960860c8010000002d0040d8f5010000000000000000000000c801" }, // Thoth-Amon's Stronghold: Upper Floor, frame 6114
			{ typeof(StrongholdKits), nameof(StrongholdKits.ThothAmonBegone), NpcCastPhase.Begin, 0x3B3E1u, 0x3B3E1u, 72u, false, "642cd3d60000c3500003b3e10004000000040000001408829c03184828183000520808d0860310e1e70e0000002d0040d2460100000000000000000000000000" }, // Thoth-Amon's Stronghold: Upper Floor, frame 17280
			{ typeof(StrongholdKits), nameof(StrongholdKits.ThothAmonBegone), NpcCastPhase.Complete, 0x3B3E1u, 0x3B3E1u, 72u, false, "642cd3d60000c3500003b3e1000a000000040000001408829c03184828183000520808d0860310e1e70e0000002d0040d2460100000000000000000000000001" }, // Thoth-Amon's Stronghold: Upper Floor, frame 17280
			{ typeof(StrongholdKits), nameof(StrongholdKits.ThothAmonAegis), NpcCastPhase.Begin, 0x3B3E1u, 0x3B3E1u, 73u, false, "642cd3d60000c3500003b3e10004000000040000001408829c03184928183000520808d0860310e1e70e0000002d0040fe4f0100000000000000000000000000" }, // Thoth-Amon's Stronghold: Upper Floor, frame 17291
			{ typeof(StrongholdKits), nameof(StrongholdKits.ThothAmonAegis), NpcCastPhase.Complete, 0x3B3E1u, 0x3B3E1u, 73u, false, "642cd3d60000c3500003b3e1000a000000040000001408829c03184928183000520808d0860310e1e70e0000002d0040fe4f0100000000000000000000000001" }, // Thoth-Amon's Stronghold: Upper Floor, frame 17291
			{ typeof(StrongholdKits), nameof(StrongholdKits.ThothAmonMarkOfAcheron), NpcCastPhase.Begin, 0x3B3E1u, 0x12CA004u, 74u, false, "642cd3d60000c3500003b3e10004000000040000001808829c03184a28183000520908d086031084c0b20960f4030000002d0040d634010000000000000000000001f400" }, // Thoth-Amon's Stronghold: Upper Floor, frame 17303
			{ typeof(StrongholdKits), nameof(StrongholdKits.ThothAmonMarkOfAcheron), NpcCastPhase.Complete, 0x3B3E1u, 0x12CA004u, 74u, false, "642cd3d60000c3500003b3e1000a000000040000001808829c03184a28183000520908d086031084c0b20960f4030000002d0040d634010000000000000000000001f401" }, // Thoth-Amon's Stronghold: Upper Floor, frame 17773
			{ typeof(StrongholdKits), nameof(StrongholdKits.ThothAmonPrecognitionOfDoom), NpcCastPhase.Begin, 0x3B4A0u, 0x3B4A0u, 356u, false, "642cd3d60000c3500003b4a00004000000040000001808829c0318e40228183000520808d0860310a0e90e60ac020000002d0041ba160100000000000000000000012c00" }, // Thoth-Amon's Stronghold: Upper Floor, frame 121037
			{ typeof(StrongholdKits), nameof(StrongholdKits.ThothAmonPrecognitionOfDoom), NpcCastPhase.Complete, 0x3B4A0u, 0x3B4A0u, 356u, false, "642cd3d60000c3500003b4a0000a000000040000001808829c0318e40228183000520808d0860310a0e90e60ac020000002d0041ba160100000000000000000000012c01" }, // Thoth-Amon's Stronghold: Upper Floor, frame 121497
			{ typeof(StrongholdKits), nameof(StrongholdKits.ThothAmonShadowSurge), NpcCastPhase.Begin, 0x3B4A0u, 0x105B4DFu, 357u, false, "642cd3d60000c3500003b4a00004000000040000001908829c0318e50228183000520908d0860310dfe9960860f4030000002d004165d1010000000000000000000001f400" }, // Thoth-Amon's Stronghold: Upper Floor, frame 121506
			{ typeof(StrongholdKits), nameof(StrongholdKits.ThothAmonShadowSurge), NpcCastPhase.Complete, 0x3B4A0u, 0x105B4DFu, 357u, false, "642cd3d60000c3500003b4a0000a000000040000001908829c0318e50228183000520908d0860310dfe9960860f4030000002d004165d1010000000000000000000001f401" }, // Thoth-Amon's Stronghold: Upper Floor, frame 122561
			{ typeof(StrongholdKits), nameof(StrongholdKits.ThothAmonShadowSurge2), NpcCastPhase.Begin, 0x3B4A0u, 0x105B4DFu, 358u, false, "642cd3d60000c3500003b4a00004000000040000001608829c0318e60228183000520908d0860310dfe996080000002d004164b20100000000000000000000000000" }, // Thoth-Amon's Stronghold: Upper Floor, frame 122563
			{ typeof(StrongholdKits), nameof(StrongholdKits.ThothAmonShadowSurge2), NpcCastPhase.Complete, 0x3B4A0u, 0x105B4DFu, 358u, false, "642cd3d60000c3500003b4a0000a000000040000001608829c0318e60228183000520908d0860310dfe996080000002d004164b20100000000000000000000000001" }, // Thoth-Amon's Stronghold: Upper Floor, frame 122563
			{ typeof(StrongholdKits), nameof(StrongholdKits.HavocBlastWave), NpcCastPhase.Begin, 0x3B482u, 0x3B482u, 3u, false, "642cd3d60000c3500003b4820004000000040000001708cd8904180328183000520808d086031082e90e60bc050000002d0041bf15010000000000000000000002bc00" }, // Thoth-Amon's Stronghold: Upper Floor, frame 49788
			{ typeof(StrongholdKits), nameof(StrongholdKits.HavocBlastWave), NpcCastPhase.Complete, 0x3B482u, 0x3B482u, 2u, false, "642cd3d60000c3500003b482000a000000040000001708cd8904180228183000520808d086031082e90e60bc050000002d0041bf15010000000000000000000002bc01" }, // Thoth-Amon's Stronghold: Upper Floor, frame 49429
			{ typeof(StrongholdKits), nameof(StrongholdKits.HavocBlastWave), NpcCastPhase.Abort, 0x3B482u, 0x3B482u, 14u, false, "642cd3d60000c3500003b4820007000000040000001708cd8904180e28183000520808d086031082e90e60bc050000002d0041bf15010000000000000000000002bc00" }, // Thoth-Amon's Stronghold: Upper Floor, frame 56628
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.ShengGeneralShengCooldown), NpcCastPhase.Begin, 0xD7A0u, 0xD7A0u, 3u, false, "642cd3d60000c3500000d7a00004000000040000001408829c03180328183000520808d0860310a0af030000002d004322b40100000000000000000000000000" }, // The Jade Citadel Courtyard, frame 137660
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.ShengGeneralShengCooldown), NpcCastPhase.Complete, 0xD7A0u, 0xD7A0u, 3u, false, "642cd3d60000c3500000d7a0000a000000040000001408829c03180328183000520808d0860310a0af030000002d004322b40100000000000000000000000001" }, // The Jade Citadel Courtyard, frame 137660
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.ShengCommandAura), NpcCastPhase.Begin, 0xD7A0u, 0xD7A0u, 4u, false, "642cd3d60000c3500000d7a00004000000040000001408829c03180428183000520808d0860310a0af030000002d00427e020100000000000000000000000000" }, // The Jade Citadel Courtyard, frame 137661
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.ShengCommandAura), NpcCastPhase.Complete, 0xD7A0u, 0xD7A0u, 4u, false, "642cd3d60000c3500000d7a0000a000000040000001408829c03180428183000520808d0860310a0af030000002d00427e020100000000000000000000000001" }, // The Jade Citadel Courtyard, frame 137661
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.ShengAflame), NpcCastPhase.Begin, 0xD7A0u, 0xD7A0u, 5u, false, "642cd3d60000c3500000d7a00004000000040000001408829c03180528183000520808d0860310a0af030000002d00435a990100000000000000000000000000" }, // The Jade Citadel Courtyard, frame 137663
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.ShengAflame), NpcCastPhase.Complete, 0xD7A0u, 0xD7A0u, 5u, false, "642cd3d60000c3500000d7a0000a000000040000001408829c03180528183000520808d0860310a0af030000002d00435a990100000000000000000000000001" }, // The Jade Citadel Courtyard, frame 137663
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.ShengImmunity), NpcCastPhase.Begin, 0xD7A0u, 0xD7A0u, 6u, false, "642cd3d60000c3500000d7a00004000000040000001608829c03180628183000520808d0860310a0af0360010000002d003fec030100000000000000000000000100" }, // The Jade Citadel Courtyard, frame 137666
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.ShengImmunity), NpcCastPhase.Complete, 0xD7A0u, 0xD7A0u, 6u, false, "642cd3d60000c3500000d7a0000a000000040000001608829c03180628183000520808d0860310a0af0360010000002d003fec030100000000000000000000000101" }, // The Jade Citadel Courtyard, frame 137670
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.ShengSpeedup30), NpcCastPhase.Begin, 0xD7A0u, 0xD7A0u, 7u, false, "642cd3d60000c3500000d7a00004000000040000001408829c03180728183000520808d0860310a0af030000002d00466de30100000000000000000000000000" }, // The Jade Citadel Courtyard, frame 137672
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.ShengSpeedup30), NpcCastPhase.Complete, 0xD7A0u, 0xD7A0u, 7u, false, "642cd3d60000c3500000d7a0000a000000040000001408829c03180728183000520808d0860310a0af030000002d00466de30100000000000000000000000001" }, // The Jade Citadel Courtyard, frame 137672
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.ShengGeneralShengGainArcher), NpcCastPhase.Begin, 0xD7A0u, 0xD7A0u, 11u, false, "642cd3d60000c3500000d7a00004000000040000001408829c03180b28183000520808d0860310a0af030000002d00443aa30100000000000000000000000000" }, // The Jade Citadel Courtyard, frame 139159
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.ShengGeneralShengGainArcher), NpcCastPhase.Complete, 0xD7A0u, 0xD7A0u, 11u, false, "642cd3d60000c3500000d7a0000a000000040000001408829c03180b28183000520808d0860310a0af030000002d00443aa30100000000000000000000000001" }, // The Jade Citadel Courtyard, frame 139159
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.ShengCyclone), NpcCastPhase.Begin, 0xD7A0u, 0xD7A0u, 12u, false, "642cd3d60000c3500000d7a00004000000040000001708829c03180c28183000520808d0860310a0af036090030000002d004283740100000000000000000000019000" }, // The Jade Citadel Courtyard, frame 141368
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.ShengCyclone), NpcCastPhase.Complete, 0xD7A0u, 0xD7A0u, 12u, false, "642cd3d60000c3500000d7a0000a000000040000001708829c03180c28183000520808d0860310a0af036090030000002d004283740100000000000000000000019001" }, // The Jade Citadel Courtyard, frame 141922
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.ShengSkyPierce), NpcCastPhase.Begin, 0xD7A0u, 0xD7A0u, 14u, false, "642cd3d60000c3500000d7a00004000000040000001708829c03180e28183000520808d0860310a0af0360f4030000002d00427ed7010000000000000000000001f400" }, // The Jade Citadel Courtyard, frame 142201
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.ShengSkyPierce), NpcCastPhase.Complete, 0xD7A0u, 0xD7A0u, 14u, false, "642cd3d60000c3500000d7a0000a000000040000001708829c03180e28183000520808d0860310a0af0360f4030000002d00427ed7010000000000000000000001f401" }, // The Jade Citadel Courtyard, frame 142663
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.ShengTrailingStrikes), NpcCastPhase.Begin, 0xD7A0u, 0x1314AB7u, 24u, false, "642cd3d60000c3500000d7a00004000000040000001808829c03181828183000520908d0860310b795c50960c8010000002d00428475010000000000000000000000c800" }, // The Jade Citadel Courtyard, frame 144884
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.ShengTrailingStrikes), NpcCastPhase.Complete, 0xD7A0u, 0x1314AB7u, 24u, false, "642cd3d60000c3500000d7a0000a000000040000001808829c03181828183000520908d0860310b795c50960c8010000002d00428475010000000000000000000000c801" }, // The Jade Citadel Courtyard, frame 145113
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.BannermanRally), NpcCastPhase.Begin, 0xD7E0u, 0xD7E0u, 4u, false, "642cd3d60000c3500000d7e00004000000040000001608829c03180428183000520808d0860310e0af0360320000002d0042ccd60100000000000000000000003200" }, // The Jade Citadel Courtyard, frame 109794
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.BannermanRally), NpcCastPhase.Complete, 0xD7E0u, 0xD7E0u, 4u, false, "642cd3d60000c3500000d7e0000a000000040000001608829c03180428183000520808d0860310e0af0360320000002d0042ccd60100000000000000000000003201" }, // The Jade Citadel Courtyard, frame 109899
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.BannermanRally), NpcCastPhase.Abort, 0x1FCFCu, 0x1FCFCu, 23u, false, "642cd3d60000c3500001fcfc0007000000040000001608829c03181728183000520808d0860310fcf90760320000002d0042ccd60100000000000000000000003200" }, // The Jade Citadel Courtyard, frame 163130
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.YiQinImmunity), NpcCastPhase.Begin, 0xD7E2u, 0xD7E2u, 3u, false, "642cd3d60000c3500000d7e20004000000040000001608829c03180328183000520808d0860310e2af0360010000002d003fec030100000000000000000000000100" }, // The Jade Citadel Courtyard, frame 128610
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.YiQinImmunity), NpcCastPhase.Complete, 0xD7E2u, 0xD7E2u, 3u, false, "642cd3d60000c3500000d7e2000a000000040000001608829c03180328183000520808d0860310e2af0360010000002d003fec030100000000000000000000000101" }, // The Jade Citadel Courtyard, frame 128616
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.YiQinGeneralShengCooldownArcher), NpcCastPhase.Begin, 0xD7E2u, 0xD7E2u, 4u, false, "642cd3d60000c3500000d7e20004000000040000001408829c03180428183000520808d0860310e2af030000002d00443d360100000000000000000000000000" }, // The Jade Citadel Courtyard, frame 128616
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.YiQinGeneralShengCooldownArcher), NpcCastPhase.Complete, 0xD7E2u, 0xD7E2u, 4u, false, "642cd3d60000c3500000d7e2000a000000040000001408829c03180428183000520808d0860310e2af030000002d00443d360100000000000000000000000001" }, // The Jade Citadel Courtyard, frame 128616
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.YiQinSpeedup30), NpcCastPhase.Begin, 0xD7E2u, 0xD7E2u, 5u, false, "642cd3d60000c3500000d7e20004000000040000001408829c03180528183000520808d0860310e2af030000002d00466de30100000000000000000000000000" }, // The Jade Citadel Courtyard, frame 128619
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.YiQinSpeedup30), NpcCastPhase.Complete, 0xD7E2u, 0xD7E2u, 5u, false, "642cd3d60000c3500000d7e2000a000000040000001408829c03180528183000520808d0860310e2af030000002d00466de30100000000000000000000000001" }, // The Jade Citadel Courtyard, frame 128619
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.YiQinPoisonArrow), NpcCastPhase.Begin, 0xD7E2u, 0xD7E2u, 14u, false, "642cd3d60000c3500000d7e20004000000040000001708829c03180e28183000520808d0860310e2af0360ac020000002d0042cc250100000000000000000000012c00" }, // The Jade Citadel Courtyard, frame 131059
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.YiQinPoisonArrow), NpcCastPhase.Complete, 0xD7E2u, 0xD7E2u, 14u, false, "642cd3d60000c3500000d7e2000a000000040000001708829c03180e28183000520808d0860310e2af0360ac020000002d0042cc250100000000000000000000012c01" }, // The Jade Citadel Courtyard, frame 132065
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.YiQinPoisonArrow), NpcCastPhase.Abort, 0x20B6Au, 0x20B6Au, 30u, false, "642cd3d60000c35000020b6a0007000000040000001708829c03181e28183000520808d0860310ea960860ac020000002d0042cc250100000000000000000000012c00" }, // The Jade Citadel Courtyard, frame 276006
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.YiQinVolley), NpcCastPhase.Begin, 0xD7E2u, 0x210EA9Eu, 15u, false, "642cd3d60000c3500000d7e20004000000040000001808829c03180f28183000520908d08603109ed5c31060ac020000002d0042cbc50100000000000000000000012c00" }, // The Jade Citadel Courtyard, frame 132069
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.YiQinVolley), NpcCastPhase.Complete, 0xD7E2u, 0x210EA9Eu, 15u, false, "642cd3d60000c3500000d7e2000a000000040000001808829c03180f28183000520908d08603109ed5c31060ac020000002d0042cbc50100000000000000000000012c01" }, // The Jade Citadel Courtyard, frame 132486
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.YiQinVolley), NpcCastPhase.Abort, 0xF54Fu, 0x13123FCu, 38u, false, "642cd3d60000c3500000f54f0007000000040000001808829c03182628183000520908d0860310fcc7c40960ac020000002d0042cbc50100000000000000000000012c00" }, // The Jade Citadel Courtyard, frame 436522
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.ZhuMengCrest), NpcCastPhase.Begin, 0xD7E5u, 0xD7E5u, 10u, false, "642cd3d60000c3500000d7e50004000000040000001608829c03180a28183000520808d0860310e5af0360640000002d00445b410100000000000000000000006400" }, // The Jade Citadel Courtyard, frame 128678
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.ZhuMengCrest), NpcCastPhase.Complete, 0xD7E5u, 0xD7E5u, 10u, false, "642cd3d60000c3500000d7e5000a000000040000001608829c03180a28183000520808d0860310e5af0360640000002d00445b410100000000000000000000006401" }, // The Jade Citadel Courtyard, frame 128934
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.DaiGangGeneralShengCooldownPikeman), NpcCastPhase.Begin, 0xD7E4u, 0xD7E4u, 3u, false, "642cd3d60000c3500000d7e40004000000040000001408829c03180328183000520808d0860310e4af030000002d00443d350100000000000000000000000000" }, // The Jade Citadel Courtyard, frame 128612
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.DaiGangGeneralShengCooldownPikeman), NpcCastPhase.Complete, 0xD7E4u, 0xD7E4u, 3u, false, "642cd3d60000c3500000d7e4000a000000040000001408829c03180328183000520808d0860310e4af030000002d00443d350100000000000000000000000001" }, // The Jade Citadel Courtyard, frame 128612
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.DaiGangGeneralShengCooldownMonk), NpcCastPhase.Begin, 0xD7E4u, 0xD7E4u, 4u, false, "642cd3d60000c3500000d7e40004000000040000001408829c03180428183000520808d0860310e4af030000002d00443d330100000000000000000000000000" }, // The Jade Citadel Courtyard, frame 128616
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.DaiGangGeneralShengCooldownMonk), NpcCastPhase.Complete, 0xD7E4u, 0xD7E4u, 4u, false, "642cd3d60000c3500000d7e4000a000000040000001408829c03180428183000520808d0860310e4af030000002d00443d330100000000000000000000000001" }, // The Jade Citadel Courtyard, frame 128616
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.DaiGangGeneralShengCooldownArcher), NpcCastPhase.Begin, 0xD7E4u, 0xD7E4u, 5u, false, "642cd3d60000c3500000d7e40004000000040000001408829c03180528183000520808d0860310e4af030000002d00443d360100000000000000000000000000" }, // The Jade Citadel Courtyard, frame 128621
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.DaiGangGeneralShengCooldownArcher), NpcCastPhase.Complete, 0xD7E4u, 0xD7E4u, 5u, false, "642cd3d60000c3500000d7e4000a000000040000001408829c03180528183000520808d0860310e4af030000002d00443d360100000000000000000000000001" }, // The Jade Citadel Courtyard, frame 128621
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.DaiGangImmunity), NpcCastPhase.Begin, 0xD7E4u, 0xD7E4u, 6u, false, "642cd3d60000c3500000d7e40004000000040000001608829c03180628183000520808d0860310e4af0360010000002d003fec030100000000000000000000000100" }, // The Jade Citadel Courtyard, frame 128634
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.DaiGangImmunity), NpcCastPhase.Complete, 0xD7E4u, 0xD7E4u, 6u, false, "642cd3d60000c3500000d7e4000a000000040000001608829c03180628183000520808d0860310e4af0360010000002d003fec030100000000000000000000000101" }, // The Jade Citadel Courtyard, frame 128640
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.DaiGangSpeedup30), NpcCastPhase.Begin, 0xD7E4u, 0xD7E4u, 7u, false, "642cd3d60000c3500000d7e40004000000040000001408829c03180728183000520808d0860310e4af030000002d00466de30100000000000000000000000000" }, // The Jade Citadel Courtyard, frame 128640
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.DaiGangSpeedup30), NpcCastPhase.Complete, 0xD7E4u, 0xD7E4u, 7u, false, "642cd3d60000c3500000d7e4000a000000040000001408829c03180728183000520808d0860310e4af030000002d00466de30100000000000000000000000001" }, // The Jade Citadel Courtyard, frame 128640
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.SergeantImmunity), NpcCastPhase.Begin, 0xD7D3u, 0xD7D3u, 224u, false, "642cd3d60000c3500000d7d30004000000040000001708829c0318e00128183000520808d0860310d3af0360010000002d003fec030100000000000000000000000100" }, // The Jade Citadel Courtyard, frame 109762
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.SergeantImmunity), NpcCastPhase.Complete, 0xD7D3u, 0xD7D3u, 224u, false, "642cd3d60000c3500000d7d3000a000000040000001708829c0318e00128183000520808d0860310d3af0360010000002d003fec030100000000000000000000000101" }, // The Jade Citadel Courtyard, frame 109781
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.SergeantSpeedup30), NpcCastPhase.Begin, 0xD7D3u, 0xD7D3u, 225u, false, "642cd3d60000c3500000d7d30004000000040000001508829c0318e10128183000520808d0860310d3af030000002d00466de30100000000000000000000000000" }, // The Jade Citadel Courtyard, frame 109781
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.SergeantSpeedup30), NpcCastPhase.Complete, 0xD7D3u, 0xD7D3u, 225u, false, "642cd3d60000c3500000d7d3000a000000040000001508829c0318e10128183000520808d0860310d3af030000002d00466de30100000000000000000000000001" }, // The Jade Citadel Courtyard, frame 109781
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.ArcherImmunity), NpcCastPhase.Begin, 0xDD2Eu, 0xDD2Eu, 3u, false, "642cd3d60000c3500000dd2e0004000000040000001608829c03180328183000520808d0860310aeba0360010000002d003fec030100000000000000000000000100" }, // The Jade Citadel Courtyard, frame 128953
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.ArcherImmunity), NpcCastPhase.Complete, 0xDD2Eu, 0xDD2Eu, 3u, false, "642cd3d60000c3500000dd2e000a000000040000001608829c03180328183000520808d0860310aeba0360010000002d003fec030100000000000000000000000101" }, // The Jade Citadel Courtyard, frame 128958
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.ArcherGeneralShengCooldownArcher), NpcCastPhase.Begin, 0xDD2Eu, 0xDD2Eu, 4u, false, "642cd3d60000c3500000dd2e0004000000040000001408829c03180428183000520808d0860310aeba030000002d00443d360100000000000000000000000000" }, // The Jade Citadel Courtyard, frame 128958
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.ArcherGeneralShengCooldownArcher), NpcCastPhase.Complete, 0xDD2Eu, 0xDD2Eu, 4u, false, "642cd3d60000c3500000dd2e000a000000040000001408829c03180428183000520808d0860310aeba030000002d00443d360100000000000000000000000001" }, // The Jade Citadel Courtyard, frame 128958
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.ArcherSpeedup30), NpcCastPhase.Begin, 0xDD2Eu, 0xDD2Eu, 5u, false, "642cd3d60000c3500000dd2e0004000000040000001408829c03180528183000520808d0860310aeba030000002d00466de30100000000000000000000000000" }, // The Jade Citadel Courtyard, frame 128962
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.ArcherSpeedup30), NpcCastPhase.Complete, 0xDD2Eu, 0xDD2Eu, 5u, false, "642cd3d60000c3500000dd2e000a000000040000001408829c03180528183000520808d0860310aeba030000002d00466de30100000000000000000000000001" }, // The Jade Citadel Courtyard, frame 128962
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.WarfistImmunity), NpcCastPhase.Begin, 0xDD2Cu, 0xDD2Cu, 3u, false, "642cd3d60000c3500000dd2c0004000000040000001608829c03180328183000520808d0860310acba0360010000002d003fec030100000000000000000000000100" }, // The Jade Citadel Courtyard, frame 128950
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.WarfistImmunity), NpcCastPhase.Complete, 0xDD2Cu, 0xDD2Cu, 3u, false, "642cd3d60000c3500000dd2c000a000000040000001608829c03180328183000520808d0860310acba0360010000002d003fec030100000000000000000000000101" }, // The Jade Citadel Courtyard, frame 128958
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.WarfistSpeedup30), NpcCastPhase.Begin, 0xDD2Cu, 0xDD2Cu, 4u, false, "642cd3d60000c3500000dd2c0004000000040000001408829c03180428183000520808d0860310acba030000002d00466de30100000000000000000000000000" }, // The Jade Citadel Courtyard, frame 128958
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.WarfistSpeedup30), NpcCastPhase.Complete, 0xDD2Cu, 0xDD2Cu, 4u, false, "642cd3d60000c3500000dd2c000a000000040000001408829c03180428183000520808d0860310acba030000002d00466de30100000000000000000000000001" }, // The Jade Citadel Courtyard, frame 128958
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.PikemanImmunity), NpcCastPhase.Begin, 0xDD2Au, 0xDD2Au, 3u, false, "642cd3d60000c3500000dd2a0004000000040000001608829c03180328183000520808d0860310aaba0360010000002d003fec030100000000000000000000000100" }, // The Jade Citadel Courtyard, frame 128948
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.PikemanImmunity), NpcCastPhase.Complete, 0xDD2Au, 0xDD2Au, 3u, false, "642cd3d60000c3500000dd2a000a000000040000001608829c03180328183000520808d0860310aaba0360010000002d003fec030100000000000000000000000101" }, // The Jade Citadel Courtyard, frame 128956
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.PikemanSpeedup30), NpcCastPhase.Begin, 0xDD2Au, 0xDD2Au, 4u, false, "642cd3d60000c3500000dd2a0004000000040000001408829c03180428183000520808d0860310aaba030000002d00466de30100000000000000000000000000" }, // The Jade Citadel Courtyard, frame 128958
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.PikemanSpeedup30), NpcCastPhase.Complete, 0xDD2Au, 0xDD2Au, 4u, false, "642cd3d60000c3500000dd2a000a000000040000001408829c03180428183000520808d0860310aaba030000002d00466de30100000000000000000000000001" }, // The Jade Citadel Courtyard, frame 128958
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.PikemanDazingStrike), NpcCastPhase.Begin, 0xDD2Au, 0xDD2Au, 6u, false, "642cd3d60000c3500000dd2a0004000000040000001708829c03180628183000520808d0860310aaba036096010000002d0042bd8a0100000000000000000000009600" }, // The Jade Citadel Courtyard, frame 128975
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.PikemanDazingStrike), NpcCastPhase.Complete, 0xDD2Au, 0xDD2Au, 6u, false, "642cd3d60000c3500000dd2a000a000000040000001708829c03180628183000520808d0860310aaba036096010000002d0042bd8a0100000000000000000000009601" }, // The Jade Citadel Courtyard, frame 129130
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.PikemanDazingStrike), NpcCastPhase.Abort, 0xDD5Au, 0xDD5Au, 18u, false, "642cd3d60000c3500000dd5a0007000000040000001708829c03181228183000520808d0860310daba036096010000002d0042bd8a0100000000000000000000009600" }, // The Jade Citadel Courtyard, frame 149077
			{ typeof(FirstSealKits), nameof(FirstSealKits.BrittleBackSandStorm), NpcCastPhase.Begin, 0x61A35u, 0x61A35u, 16u, false, "642cd3d60000c35000061a350004000000040000001608f1880e181028183000520808d0860310b5b41860640000002d004d172c0100000000000000000000006400" }, // The Palace of Cetriss, frame 13382
			{ typeof(FirstSealKits), nameof(FirstSealKits.BrittleBackSandStorm), NpcCastPhase.Complete, 0x61A35u, 0x61A35u, 16u, false, "642cd3d60000c35000061a35000a000000040000001608f1880e181028183000520808d0860310b5b41860640000002d004d172c0100000000000000000000006401" }, // The Palace of Cetriss, frame 13555
			{ typeof(FirstSealKits), nameof(FirstSealKits.StoneCoatStoneSpear), NpcCastPhase.Begin, 0x61A2Fu, 0x61A2Fu, 22u, false, "642cd3d60000c35000061a2f0004000000040000001608f1880e181628183000520808d0860310afb41860640000002d004d17270100000000000000000000006400" }, // The Palace of Cetriss, frame 16022
			{ typeof(FirstSealKits), nameof(FirstSealKits.StoneCoatStoneSpear), NpcCastPhase.Complete, 0x61A2Fu, 0x61A2Fu, 22u, false, "642cd3d60000c35000061a2f000a000000040000001608f1880e181628183000520808d0860310afb41860640000002d004d17270100000000000000000000006401" }, // The Palace of Cetriss, frame 16218
			{ typeof(FirstSealKits), nameof(FirstSealKits.EmeraldLeviathanTheLightFantastic), NpcCastPhase.Begin, 0x4EF65u, 0x4EF65u, 21u, false, "642cd3d60000c3500004ef650004000000040000001708f1880e181528183000520808d0860310e5de1360c8010000002d004d1651010000000000000000000000c800" }, // The First Seal, frame 218716
			{ typeof(FirstSealKits), nameof(FirstSealKits.EmeraldLeviathanTheLightFantastic), NpcCastPhase.Complete, 0x4EF65u, 0x4EF65u, 21u, false, "642cd3d60000c3500004ef65000a000000040000001708f1880e181528183000520808d0860310e5de1360c8010000002d004d1651010000000000000000000000c801" }, // The First Seal, frame 218839
			{ typeof(FirstSealKits), nameof(FirstSealKits.EmeraldLeviathanTheColorOfMagic), NpcCastPhase.Begin, 0x4EF65u, 0x4EF65u, 29u, false, "642cd3d60000c3500004ef650004000000040000001708f1880e181d28183000520808d0860310e5de1360a0060000002d004d166d0100000000000000000000032000" }, // The First Seal, frame 221330
			{ typeof(FirstSealKits), nameof(FirstSealKits.EmeraldLeviathanTheColorOfMagic), NpcCastPhase.Complete, 0x4EF65u, 0x4EF65u, 29u, false, "642cd3d60000c3500004ef65000a000000040000001708f1880e181d28183000520808d0860310e5de1360a0060000002d004d166d0100000000000000000000032001" }, // The First Seal, frame 222568
			{ typeof(FirstSealKits), nameof(FirstSealKits.EmeraldLeviathanTheColorOfMagic), NpcCastPhase.Abort, 0x4EF65u, 0x4EF65u, 144u, false, "642cd3d60000c3500004ef650007000000040000001808f1880e18900128183000520808d0860310e5de1360a0060000002d004d166d0100000000000000000000032000" }, // The First Seal, frame 259534
			{ typeof(FirstSealKits), nameof(FirstSealKits.EmeraldLeviathanBioengineering), NpcCastPhase.Begin, 0x4EF65u, 0x4EF65u, 33u, false, "642cd3d60000c3500004ef650004000000040000001608f1880e182128183000520808d0860310e5de1360640000002d004d16a80100000000000000000000006400" }, // The First Seal, frame 223678
			{ typeof(FirstSealKits), nameof(FirstSealKits.EmeraldLeviathanBioengineering), NpcCastPhase.Complete, 0x4EF65u, 0x4EF65u, 33u, false, "642cd3d60000c3500004ef65000a000000040000001608f1880e182128183000520808d0860310e5de1360640000002d004d16a80100000000000000000000006401" }, // The First Seal, frame 223844
			{ typeof(FirstSealKits), nameof(FirstSealKits.EmeraldLeviathanAlchemy), NpcCastPhase.Begin, 0x4EF65u, 0x4EF65u, 51u, false, "642cd3d60000c3500004ef650004000000040000001708f1880e183328183000520808d0860310e5de1360ac020000002d004d16ae0100000000000000000000012c00" }, // The First Seal, frame 229806
			{ typeof(FirstSealKits), nameof(FirstSealKits.EmeraldLeviathanAlchemy), NpcCastPhase.Complete, 0x4EF65u, 0x4EF65u, 51u, false, "642cd3d60000c3500004ef65000a000000040000001708f1880e183328183000520808d0860310e5de1360ac020000002d004d16ae0100000000000000000000012c01" }, // The First Seal, frame 230288
			{ typeof(FirstSealKits), nameof(FirstSealKits.AcidHideYothianXXYothians), NpcCastPhase.Begin, 0x4EF63u, 0x4EF63u, 53u, false, "642cd3d60000c3500004ef630004000000040000001408f1880e183528183000520808d0860310e3de130000002d004d15130100000000000000000000000000" }, // The First Seal, frame 117731
			{ typeof(FirstSealKits), nameof(FirstSealKits.AcidHideYothianXXYothians), NpcCastPhase.Complete, 0x4EF63u, 0x4EF63u, 53u, false, "642cd3d60000c3500004ef63000a000000040000001408f1880e183528183000520808d0860310e3de130000002d004d15130100000000000000000000000001" }, // The First Seal, frame 117731
			{ typeof(FirstSealKits), nameof(FirstSealKits.AcidHideYothianShedSkin), NpcCastPhase.Begin, 0x4EF63u, 0x4EF63u, 56u, false, "642cd3d60000c3500004ef630004000000040000001708f1880e183828183000520808d0860310e3de1360ac020000002d004d15110100000000000000000000012c00" }, // The First Seal, frame 119528
			{ typeof(FirstSealKits), nameof(FirstSealKits.AcidHideYothianShedSkin), NpcCastPhase.Complete, 0x4EF63u, 0x4EF63u, 56u, false, "642cd3d60000c3500004ef63000a000000040000001708f1880e183828183000520808d0860310e3de1360ac020000002d004d15110100000000000000000000012c01" }, // The First Seal, frame 120081
			{ typeof(FirstSealKits), nameof(FirstSealKits.AcidHideYothianAcidBreath), NpcCastPhase.Begin, 0x4EF63u, 0x4EF63u, 61u, false, "642cd3d60000c3500004ef630004000000040000001708f1880e183d28183000520808d0860310e3de1360c8010000002d004d150d010000000000000000000000c800" }, // The First Seal, frame 123468
			{ typeof(FirstSealKits), nameof(FirstSealKits.AcidHideYothianAcidBreath), NpcCastPhase.Complete, 0x4EF63u, 0x4EF63u, 61u, false, "642cd3d60000c3500004ef63000a000000040000001708f1880e183d28183000520808d0860310e3de1360c8010000002d004d150d010000000000000000000000c801" }, // The First Seal, frame 123769
			{ typeof(FirstSealKits), nameof(FirstSealKits.CharHideYothianShedSkin), NpcCastPhase.Begin, 0x4EF68u, 0x4EF68u, 58u, false, "642cd3d60000c3500004ef680004000000040000001708f1880e183a28183000520808d0860310e8de1360ac020000002d004d15120100000000000000000000012c00" }, // The First Seal, frame 119777
			{ typeof(FirstSealKits), nameof(FirstSealKits.CharHideYothianShedSkin), NpcCastPhase.Complete, 0x4EF68u, 0x4EF68u, 58u, false, "642cd3d60000c3500004ef68000a000000040000001708f1880e183a28183000520808d0860310e8de1360ac020000002d004d15120100000000000000000000012c01" }, // The First Seal, frame 120305
			{ typeof(FirstSealKits), nameof(FirstSealKits.WhispererXXYothians), NpcCastPhase.Begin, 0x4EF6Au, 0x4EF6Au, 7u, false, "642cd3d60000c3500004ef6a0004000000040000001408f1880e180728183000520808d0860310eade130000002d004d15130100000000000000000000000000" }, // The First Seal, frame 118215
			{ typeof(FirstSealKits), nameof(FirstSealKits.WhispererXXYothians), NpcCastPhase.Complete, 0x4EF6Au, 0x4EF6Au, 7u, false, "642cd3d60000c3500004ef6a000a000000040000001408f1880e180728183000520808d0860310eade130000002d004d15130100000000000000000000000001" }, // The First Seal, frame 118215
			{ typeof(FirstSealKits), nameof(FirstSealKits.WhispererChargeOrbs), NpcCastPhase.Begin, 0x4EF6Au, 0x4EF6Au, 8u, false, "642cd3d60000c3500004ef6a0004000000040000001708f1880e180828183000520808d0860310eade13609c020000002d004d151e0100000000000000000000011c00" }, // The First Seal, frame 119964
			{ typeof(FirstSealKits), nameof(FirstSealKits.WhispererChargeOrbs), NpcCastPhase.Complete, 0x4EF6Au, 0x4EF6Au, 8u, false, "642cd3d60000c3500004ef6a000a000000040000001708f1880e180828183000520808d0860310eade13609c020000002d004d151e0100000000000000000000011c01" }, // The First Seal, frame 120424
			{ typeof(FirstSealKits), nameof(FirstSealKits.WhispererChargeOrbs), NpcCastPhase.Abort, 0x4EF6Au, 0x4EF6Au, 10u, false, "642cd3d60000c3500004ef6a0007000000040000001708f1880e180a28183000520808d0860310eade13609c020000002d004d151e0100000000000000000000011c00" }, // The First Seal, frame 122054
			{ typeof(FirstSealKits), nameof(FirstSealKits.WhispererAcidLacedOrb), NpcCastPhase.Begin, 0x4EF6Au, 0x4EF6Au, 9u, false, "642cd3d60000c3500004ef6a0004000000040000001708f1880e180928183000520808d0860310eade136096010000002d004d14cf0100000000000000000000009600" }, // The First Seal, frame 120496
			{ typeof(FirstSealKits), nameof(FirstSealKits.WhispererAcidLacedOrb), NpcCastPhase.Complete, 0x4EF6Au, 0x4EF6Au, 9u, false, "642cd3d60000c3500004ef6a000a000000040000001708f1880e180928183000520808d0860310eade136096010000002d004d14cf0100000000000000000000009601" }, // The First Seal, frame 120770
			{ typeof(FirstSealKits), nameof(FirstSealKits.WhispererVeilOfWhispers), NpcCastPhase.Begin, 0x4EF6Au, 0x4EF6Au, 12u, false, "642cd3d60000c3500004ef6a0004000000040000001608f1880e180c28183000520808d0860310eade1360320000002d004d15210100000000000000000000003200" }, // The First Seal, frame 122334
			{ typeof(FirstSealKits), nameof(FirstSealKits.WhispererVeilOfWhispers), NpcCastPhase.Complete, 0x4EF6Au, 0x4EF6Au, 12u, false, "642cd3d60000c3500004ef6a000a000000040000001608f1880e180c28183000520808d0860310eade1360320000002d004d15210100000000000000000000003201" }, // The First Seal, frame 122411
			{ typeof(FirstSealKits), nameof(FirstSealKits.WhispererChaosLacedOrb), NpcCastPhase.Begin, 0x4EF6Au, 0x4EF6Au, 13u, false, "642cd3d60000c3500004ef6a0004000000040000001708f1880e180d28183000520808d0860310eade136096010000002d004d14d10100000000000000000000009600" }, // The First Seal, frame 123752
			{ typeof(FirstSealKits), nameof(FirstSealKits.WhispererChaosLacedOrb), NpcCastPhase.Complete, 0x4EF6Au, 0x4EF6Au, 13u, false, "642cd3d60000c3500004ef6a000a000000040000001708f1880e180d28183000520808d0860310eade136096010000002d004d14d10100000000000000000000009601" }, // The First Seal, frame 124065
			{ typeof(FirstSealKits), nameof(FirstSealKits.SerpentManMindFlayerSerpentsFury), NpcCastPhase.Begin, 0x4F838u, 0x131A776u, 3u, false, "642cd3d60000c3500004f8380004000000040000001808f1880e180328183000520908d0860310f6cec60960fa010000002d004bdc75010000000000000000000000fa00" }, // The First Seal, frame 122453
			{ typeof(FirstSealKits), nameof(FirstSealKits.SerpentManMindFlayerSerpentsFury), NpcCastPhase.Complete, 0x4F838u, 0x131A776u, 3u, false, "642cd3d60000c3500004f838000a000000040000001808f1880e180328183000520908d0860310f6cec60960fa010000002d004bdc75010000000000000000000000fa01" }, // The First Seal, frame 122871
			{ typeof(FirstSealKits), nameof(FirstSealKits.SerpentManMindFlayerSerpentsFury), NpcCastPhase.Abort, 0x4F838u, 0x12AE1EBu, 9u, false, "642cd3d60000c3500004f8380007000000040000001808f1880e180928183000520908d0860310ebc3ab0960fa010000002d004bdc75010000000000000000000000fa00" }, // The First Seal, frame 125762
			{ typeof(FirstSealKits), nameof(FirstSealKits.SerpentManMindFlayerMindFlay), NpcCastPhase.Begin, 0x4F838u, 0x131A776u, 4u, false, "642cd3d60000c3500004f8380004000000040000001808f1880e180428183000520908d0860310f6cec60960ac020000002d004c206a0100000000000000000000012c00" }, // The First Seal, frame 123335
			{ typeof(FirstSealKits), nameof(FirstSealKits.SerpentManMindFlayerMindFlay), NpcCastPhase.Complete, 0x4F838u, 0x131A776u, 4u, false, "642cd3d60000c3500004f838000a000000040000001808f1880e180428183000520908d0860310f6cec60960ac020000002d004c206a0100000000000000000000012c01" }, // The First Seal, frame 123839
			{ typeof(IronTowerAndOutdoorKits), nameof(IronTowerAndOutdoorKits.VulferamAntiStaticBubble), NpcCastPhase.Begin, 0x46A7u, 0x46A7u, 7u, false, "642cd3d60000c350000046a70004000000040000001708829c03180728183000520808d0860310a78d0160fa010000002d0040f26d010000000000000000000000fa00" }, // The Iron Tower, frame 42365
			{ typeof(IronTowerAndOutdoorKits), nameof(IronTowerAndOutdoorKits.VulferamAntiStaticBubble), NpcCastPhase.Complete, 0x46A7u, 0x46A7u, 7u, false, "642cd3d60000c350000046a7000a000000040000001708829c03180728183000520808d0860310a78d0160fa010000002d0040f26d010000000000000000000000fa01" }, // The Iron Tower, frame 42521
			{ typeof(IronTowerAndOutdoorKits), nameof(IronTowerAndOutdoorKits.VulferamAntiStaticBubble), NpcCastPhase.Abort, 0x46A7u, 0x46A7u, 21u, false, "642cd3d60000c350000046a70007000000040000001708829c03181528183000520808d0860310a78d0160fa010000002d0040f26d010000000000000000000000fa00" }, // The Iron Tower, frame 44597
			{ typeof(IronTowerAndOutdoorKits), nameof(IronTowerAndOutdoorKits.RoswaldaAreaAttack), NpcCastPhase.Begin, 0x46CAu, 0x46CAu, 114u, false, "642cd3d60000c350000046ca0004000000040000001408829c03187228183000520808d0860310ca8d010000002d0039fd770100000000000000000000000000" }, // The Iron Tower, frame 47725
			{ typeof(IronTowerAndOutdoorKits), nameof(IronTowerAndOutdoorKits.RoswaldaAreaAttack), NpcCastPhase.Complete, 0x46CAu, 0x46CAu, 114u, false, "642cd3d60000c350000046ca000a000000040000001408829c03187228183000520808d0860310ca8d010000002d0039fd770100000000000000000000000001" }, // The Iron Tower, frame 47725
			{ typeof(IronTowerAndOutdoorKits), nameof(IronTowerAndOutdoorKits.DiscipleHolyRepulse), NpcCastPhase.Begin, 0x49B4u, 0x49B4u, 7u, false, "642cd3d60000c350000049b40004000000040000001708829c03180728183000520808d0860310b493016096010000002d0040dcf30100000000000000000000009600" }, // The Iron Tower, frame 80326
			{ typeof(IronTowerAndOutdoorKits), nameof(IronTowerAndOutdoorKits.DiscipleHolyRepulse), NpcCastPhase.Complete, 0x49B4u, 0x49B4u, 7u, false, "642cd3d60000c350000049b4000a000000040000001708829c03180728183000520808d0860310b493016096010000002d0040dcf30100000000000000000000009601" }, // The Iron Tower, frame 80472
			{ typeof(IronTowerAndOutdoorKits), nameof(IronTowerAndOutdoorKits.DiscipleHolyRepulse), NpcCastPhase.Abort, 0x49B7u, 0x49B7u, 8u, false, "642cd3d60000c350000049b70007000000040000001708829c03180828183000520808d0860310b793016096010000002d0040dcf30100000000000000000000009600" }, // The Iron Tower, frame 95600
			{ typeof(IronTowerAndOutdoorKits), nameof(IronTowerAndOutdoorKits.DiscipleHolyVulnerability), NpcCastPhase.Begin, 0x49B4u, 0x1123258u, 32u, false, "642cd3d60000c350000049b40004000000040000001508829c03182028183000520908d0860310d8e4c8080000002d003506990100000000000000000000000000" }, // The Iron Tower, frame 83268
			{ typeof(IronTowerAndOutdoorKits), nameof(IronTowerAndOutdoorKits.DiscipleHolyVulnerability), NpcCastPhase.Complete, 0x49B4u, 0x1123258u, 32u, false, "642cd3d60000c350000049b4000a000000040000001508829c03182028183000520908d0860310d8e4c8080000002d003506990100000000000000000000000001" }, // The Iron Tower, frame 83268
			{ typeof(IronTowerAndOutdoorKits), nameof(IronTowerAndOutdoorKits.BloodDefilerGuardianHatredUnleashed), NpcCastPhase.Begin, 0xA316u, 0xA316u, 13u, false, "642cd3d60000c3500000a3160004000000040000001708cd8904180d28183000520808d086031096c6026090030000002d004915ab0100000000000000000000019000" }, // Blessed Caves, frame 125757
			{ typeof(IronTowerAndOutdoorKits), nameof(IronTowerAndOutdoorKits.BloodDefilerGuardianHatredUnleashed), NpcCastPhase.Complete, 0xA316u, 0xA316u, 13u, false, "642cd3d60000c3500000a316000a000000040000001708cd8904180d28183000520808d086031096c6026090030000002d004915ab0100000000000000000000019001" }, // Blessed Caves, frame 125847
			{ typeof(IronTowerAndOutdoorKits), nameof(IronTowerAndOutdoorKits.BloodDefilerGuardianMythOfTheDefiler), NpcCastPhase.Begin, 0xA316u, 0xA316u, 14u, false, "642cd3d60000c3500000a3160004000000040000001608cd8904180e28183000520808d086031096c602606400000000004915c00100000000000000000000006400" }, // Blessed Caves, frame 125847
			{ typeof(IronTowerAndOutdoorKits), nameof(IronTowerAndOutdoorKits.BloodDefilerGuardianMythOfTheDefiler), NpcCastPhase.Complete, 0xA316u, 0xA316u, 14u, false, "642cd3d60000c3500000a316000a000000040000001608cd8904180e28183000520808d086031096c602606400000000004915c00100000000000000000000006401" }, // Blessed Caves, frame 125871
			{ typeof(IronTowerAndOutdoorKits), nameof(IronTowerAndOutdoorKits.BlackRingArchMageStingOfSet), NpcCastPhase.Begin, 0xA317u, 0x131B54Fu, 3u, false, "642cd3d60000c3500000a3170004000000040000001808829c03180328183000520908d0860310cfeac60960c8010000002d004915a1010000000000000000000000c800" }, // Blessed Caves, frame 118322
			{ typeof(IronTowerAndOutdoorKits), nameof(IronTowerAndOutdoorKits.BlackRingArchMageStingOfSet), NpcCastPhase.Complete, 0xA317u, 0x131B54Fu, 3u, false, "642cd3d60000c3500000a317000a000000040000001808829c03180328183000520908d0860310cfeac60960c8010000002d004915a1010000000000000000000000c801" }, // Blessed Caves, frame 118400
			{ typeof(IronTowerAndOutdoorKits), nameof(IronTowerAndOutdoorKits.ThutShotan), NpcCastPhase.Begin, 0xEBA0u, 0xEBA0u, 4u, false, "642cd3d60000c3500000eba00004000000040000001408829c03180428183000520808d0860310a0d7030000002d004cb6800100000000000000000000000000" }, // Khemi Night, frame 6817
			{ typeof(IronTowerAndOutdoorKits), nameof(IronTowerAndOutdoorKits.ThutShotan), NpcCastPhase.Complete, 0xEBA0u, 0xEBA0u, 4u, false, "642cd3d60000c3500000eba0000a000000040000001408829c03180428183000520808d0860310a0d7030000002d004cb6800100000000000000000000000001" }, // Khemi Night, frame 6817
			{ typeof(IronTowerAndOutdoorKits), nameof(IronTowerAndOutdoorKits.ThutShotanAid), NpcCastPhase.Begin, 0xEBA0u, 0xEBA0u, 6u, false, "642cd3d60000c3500000eba00004000000040000001408829c03180628183000520808d0860310a0d7030000002d004cb67d0100000000000000000000000000" }, // Khemi Night, frame 6895
			{ typeof(IronTowerAndOutdoorKits), nameof(IronTowerAndOutdoorKits.ThutShotanAid), NpcCastPhase.Complete, 0xEBA0u, 0xEBA0u, 6u, false, "642cd3d60000c3500000eba0000a000000040000001408829c03180628183000520808d0860310a0d7030000002d004cb67d0100000000000000000000000001" }, // Khemi Night, frame 6895
			{ typeof(IronTowerAndOutdoorKits), nameof(IronTowerAndOutdoorKits.ThutShotanLightningStorm), NpcCastPhase.Begin, 0xEBA0u, 0x131829Cu, 9u, false, "642cd3d60000c3500000eba00004000000040000001808829c03180928183000520908d08603109c85c60960ac020000002d004c2b2f0100000000000000000000012c00" }, // Khemi Night, frame 7491
			{ typeof(IronTowerAndOutdoorKits), nameof(IronTowerAndOutdoorKits.ThutShotanLightningStorm), NpcCastPhase.Complete, 0xEBA0u, 0x131829Cu, 9u, false, "642cd3d60000c3500000eba0000a000000040000001808829c03180928183000520908d08603109c85c60960ac020000002d004c2b2f0100000000000000000000012c01" }, // Khemi Night, frame 7611
			{ typeof(IronTowerAndOutdoorKits), nameof(IronTowerAndOutdoorKits.ThutShotanLightningStorm), NpcCastPhase.Abort, 0x17FCDu, 0x131B54Fu, 10u, false, "642cd3d60000c35000017fcd0007000000040000001808829c03180a28183000520908d0860310cfeac60960ac020000002d004c2b2f0100000000000000000000012c00" }, // Khemi Night, frame 69783
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.LeviathusDrainedSoul), NpcCastPhase.Begin, 0x21E45u, 0x210EA9Eu, 423u, false, "642cd3d60000c35000021e450004000000040000001608cd890418a70328183000520908d08603109ed5c3100000002d003c7bfd0100000000000000000000000000" }, // Black Ring Citadel, frame 298761
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.LeviathusDrainedSoul), NpcCastPhase.Complete, 0x21E45u, 0x210EA9Eu, 423u, false, "642cd3d60000c35000021e45000a000000040000001608cd890418a70328183000520908d08603109ed5c3100000002d003c7bfd0100000000000000000000000001" }, // Black Ring Citadel, frame 298761
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.LeviathusFlameTorrent), NpcCastPhase.Begin, 0x21E45u, 0x210EA9Eu, 424u, false, "642cd3d60000c35000021e450004000000040000001908cd890418a80328183000520908d08603109ed5c31060ac020000002d003c7c000100000000000000000000012c00" }, // Black Ring Citadel, frame 298766
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.LeviathusFlameTorrent), NpcCastPhase.Complete, 0x21E45u, 0x210EA9Eu, 424u, false, "642cd3d60000c35000021e45000a000000040000001908cd890418a80328183000520908d08603109ed5c31060ac020000002d003c7c000100000000000000000000012c01" }, // Black Ring Citadel, frame 299079
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.LeviathusDemonicCurrent), NpcCastPhase.Begin, 0x21E45u, 0x3AA7681u, 17u, false, "642cd3d60000c35000021e450004000000040000001508fd9804181128183000520908d086031081eda91d0000002d000d55040100000000000000000000000000" }, // Black Ring Citadel, frame 268008
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.LeviathusDemonicCurrent), NpcCastPhase.Complete, 0x21E45u, 0x3AA7681u, 17u, false, "642cd3d60000c35000021e45000a000000040000001508fd9804181128183000520908d086031081eda91d0000002d000d55040100000000000000000000000001" }, // Black Ring Citadel, frame 268008
			{ typeof(StrongholdKits), nameof(StrongholdKits.ArbanusGrimBane), NpcCastPhase.Begin, 0x1C3B9u, 0x1314ABEu, 108u, false, "642cd3d60000c3500001c3b90004000000040000001508829c03186c28183000520908d0860310be95c5090000002d003fec710100000000000000000000000000" }, // Thoth-Amon's Stronghold, frame 611449
			{ typeof(StrongholdKits), nameof(StrongholdKits.ArbanusGrimBane), NpcCastPhase.Complete, 0x1C3B9u, 0x1314ABEu, 108u, false, "642cd3d60000c3500001c3b9000a000000040000001508829c03186c28183000520908d0860310be95c5090000002d003fec710100000000000000000000000001" }, // Thoth-Amon's Stronghold, frame 611449
			{ typeof(StrongholdKits), nameof(StrongholdKits.ThothAmonEtherealLash), NpcCastPhase.Begin, 0x3B3E1u, 0x12B19C9u, 36u, false, "642cd3d60000c3500003b3e10004000000040000001808829c03182428183000520908d0860310c9b3ac0960c8010000002d004153be010000000000000000000000c800" }, // Thoth-Amon's Stronghold: Upper Floor, frame 5484
			{ typeof(StrongholdKits), nameof(StrongholdKits.ThothAmonEtherealLash), NpcCastPhase.Complete, 0x3B3E1u, 0x12B19C9u, 36u, false, "642cd3d60000c3500003b3e1000a000000040000001808829c03182428183000520908d0860310c9b3ac0960c8010000002d004153be010000000000000000000000c801" }, // Thoth-Amon's Stronghold: Upper Floor, frame 5779
			{ typeof(StrongholdKits), nameof(StrongholdKits.HollowKnightTarget), NpcCastPhase.Begin, 0x9EFAu, 0x1319094u, 7u, false, "642cd3d60000c35000009efa0004000000040000001708829c03180728183000520908d086031094a1c609600a0000002d0047bd890100000000000000000000000a00" }, // Thoth-Amon's Stronghold: Upper Floor, frame 67741
			{ typeof(StrongholdKits), nameof(StrongholdKits.HollowKnightTarget), NpcCastPhase.Complete, 0x9EFAu, 0x1319094u, 7u, false, "642cd3d60000c35000009efa000a000000040000001708829c03180728183000520908d086031094a1c609600a0000002d0047bd890100000000000000000000000a01" }, // Thoth-Amon's Stronghold: Upper Floor, frame 67753
			{ typeof(StrongholdKits), nameof(StrongholdKits.HollowKnightTarget), NpcCastPhase.Abort, 0x1CE57u, 0x1311CC8u, 125u, false, "642cd3d60000c3500001ce570007000000040000001708829c03187d28183000520908d0860310c8b9c409600a0000002d0047bd890100000000000000000000000a00" }, // Thoth-Amon's Stronghold: Upper Floor, frame 202250
			{ typeof(StrongholdKits), nameof(StrongholdKits.HollowKnightDemolish), NpcCastPhase.Begin, 0x9EFAu, 0x9EFAu, 8u, false, "642cd3d60000c35000009efa0004000000040000001708829c03180828183000520808d0860310fabd026096010000002d0040882d0100000000000000000000009600" }, // Thoth-Amon's Stronghold: Upper Floor, frame 68788
			{ typeof(StrongholdKits), nameof(StrongholdKits.HollowKnightDemolish), NpcCastPhase.Complete, 0x9EFAu, 0x9EFAu, 8u, false, "642cd3d60000c35000009efa000a000000040000001708829c03180828183000520808d0860310fabd026096010000002d0040882d0100000000000000000000009601" }, // Thoth-Amon's Stronghold: Upper Floor, frame 68899
			{ typeof(StrongholdKits), nameof(StrongholdKits.HollowKnightDemolish), NpcCastPhase.Abort, 0x36E1Cu, 0x36E1Cu, 78u, false, "642cd3d60000c35000036e1c0007000000040000001708829c03184e28183000520808d08603109cdc0d6096010000002d0040882d0100000000000000000000009600" }, // Thoth-Amon's Stronghold: Upper Floor, frame 411049
			{ typeof(StrongholdKits), nameof(StrongholdKits.ThothAmonLaterSet), NpcCastPhase.Begin, 0x3B4A0u, 0x105B4DFu, 359u, false, "642cd3d60000c3500003b4a00004000000040000001908829c0318e70228183000520908d0860310dfe9960860f4030000002d004165f3010000000000000000000001f400" }, // Thoth-Amon's Stronghold: Upper Floor, frame 122566
			{ typeof(StrongholdKits), nameof(StrongholdKits.ThothAmonLaterSet), NpcCastPhase.Complete, 0x3B4A0u, 0x105B4DFu, 359u, false, "642cd3d60000c3500003b4a0000a000000040000001908829c0318e70228183000520908d0860310dfe9960860f4030000002d004165f3010000000000000000000001f401" }, // Thoth-Amon's Stronghold: Upper Floor, frame 123429
			{ typeof(StrongholdKits), nameof(StrongholdKits.ThothAmonLaterSacrilege), NpcCastPhase.Begin, 0x3B4A0u, 0x12B19C9u, 362u, false, "642cd3d60000c3500003b4a00004000000040000001908829c0318ea0228183000520908d0860310c9b3ac0960c8010000002d0040d8f5010000000000000000000000c800" }, // Thoth-Amon's Stronghold: Upper Floor, frame 124816
			{ typeof(StrongholdKits), nameof(StrongholdKits.ThothAmonLaterSacrilege), NpcCastPhase.Complete, 0x3B4A0u, 0x12B19C9u, 362u, false, "642cd3d60000c3500003b4a0000a000000040000001908829c0318ea0228183000520908d0860310c9b3ac0960c8010000002d0040d8f5010000000000000000000000c801" }, // Thoth-Amon's Stronghold: Upper Floor, frame 125178
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicSethikIncapacitateFoe), NpcCastPhase.Begin, 0x4F8D0u, 0x4F8D0u, 4u, false, "642cd3d60000c3500004f8d00004000000040000001708829c03180428183000520808d0860310d0f11360c8010000002d004b4c7a010000000000000000000000c800" }, // Caravan Raider's Hideout, frame 285546
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicSethikIncapacitateFoe), NpcCastPhase.Complete, 0x4F8D0u, 0x4F8D0u, 4u, false, "642cd3d60000c3500004f8d0000a000000040000001708829c03180428183000520808d0860310d0f11360c8010000002d004b4c7a010000000000000000000000c801" }, // Caravan Raider's Hideout, frame 285601
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicSethikCapture), NpcCastPhase.Begin, 0x4F8D0u, 0x131317Cu, 5u, false, "642cd3d60000c3500004f8d00004000000040000001808829c03180528183000520908d0860310fce2c40960b4010000002d0049a68a010000000000000000000000b400" }, // Caravan Raider's Hideout, frame 285604
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicSethikCapture), NpcCastPhase.Complete, 0x4F8D0u, 0x131317Cu, 5u, false, "642cd3d60000c3500004f8d0000a000000040000001808829c03180528183000520908d0860310fce2c40960b4010000002d0049a68a010000000000000000000000b401" }, // Caravan Raider's Hideout, frame 285760
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicSethikBloodWard), NpcCastPhase.Begin, 0x4F8D0u, 0x4F8D0u, 13u, false, "642cd3d60000c3500004f8d00004000000040000001708829c03180d28183000520808d0860310d0f11360b4010000002d004991ec010000000000000000000000b400" }, // Caravan Raider's Hideout, frame 286566
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicSethikBloodWard), NpcCastPhase.Complete, 0x4F8D0u, 0x4F8D0u, 13u, false, "642cd3d60000c3500004f8d0000a000000040000001708829c03180d28183000520808d0860310d0f11360b4010000002d004991ec010000000000000000000000b401" }, // Caravan Raider's Hideout, frame 286756
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicSethikOrderToTheDeath), NpcCastPhase.Begin, 0x4F8D0u, 0x4F8D0u, 34u, false, "642cd3d60000c3500004f8d00004000000040000001608829c03182228183000520808d0860310d0f11360640000002d004c35da0100000000000000000000006400" }, // Caravan Raider's Hideout, frame 289353
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicSethikOrderToTheDeath), NpcCastPhase.Complete, 0x4F8D0u, 0x4F8D0u, 34u, false, "642cd3d60000c3500004f8d0000a000000040000001608829c03182228183000520808d0860310d0f11360640000002d004c35da0100000000000000000000006401" }, // Caravan Raider's Hideout, frame 289448
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicSethikRite), NpcCastPhase.Begin, 0x4F8D0u, 0x4F8D0u, 95u, false, "642cd3d60000c3500004f8d00004000000040000001708829c03185f28183000520808d0860310d0f11360d00f0000002d0049a68c010000000000000000000007d000" }, // Caravan Raider's Hideout, frame 297726
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicSethikRite), NpcCastPhase.Complete, 0x4F8D0u, 0x4F8D0u, 95u, false, "642cd3d60000c3500004f8d0000a000000040000001708829c03185f28183000520808d0860310d0f11360d00f0000002d0049a68c010000000000000000000007d001" }, // Caravan Raider's Hideout, frame 298943
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicMedjianFrostVoid), NpcCastPhase.Begin, 0x4F8D1u, 0x4F8D1u, 8u, false, "642cd3d60000c3500004f8d10004000000040000001708829c03180828183000520808d0860310d1f11360f4030000002d004b35da010000000000000000000001f400" }, // Caravan Raider's Hideout, frame 244774
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicMedjianFrostVoid), NpcCastPhase.Complete, 0x4F8D1u, 0x4F8D1u, 8u, false, "642cd3d60000c3500004f8d1000a000000040000001708829c03180828183000520808d0860310d1f11360f4030000002d004b35da010000000000000000000001f401" }, // Caravan Raider's Hideout, frame 245312
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicMedjianForgottenSoul), NpcCastPhase.Begin, 0x4F8D1u, 0x4F8D1u, 9u, false, "642cd3d60000c3500004f8d10004000000040000001708829c03180928183000520808d0860310d1f11360af010000002d004b3258010000000000000000000000af00" }, // Caravan Raider's Hideout, frame 245549
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicMedjianForgottenSoul), NpcCastPhase.Complete, 0x4F8D1u, 0x4F8D1u, 9u, false, "642cd3d60000c3500004f8d1000a000000040000001708829c03180928183000520808d0860310d1f11360af010000002d004b3258010000000000000000000000af01" }, // Caravan Raider's Hideout, frame 245707
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicMedjianSoulBinder), NpcCastPhase.Begin, 0x4F8D1u, 0x13199DFu, 10u, false, "642cd3d60000c3500004f8d10004000000040000001708829c03180a28183000520908d0860310dfb3c60960640000002d004b325b0100000000000000000000006400" }, // Caravan Raider's Hideout, frame 245711
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicMedjianSoulBinder), NpcCastPhase.Complete, 0x4F8D1u, 0x13199DFu, 10u, false, "642cd3d60000c3500004f8d1000a000000040000001708829c03180a28183000520908d0860310dfb3c60960640000002d004b325b0100000000000000000000006401" }, // Caravan Raider's Hideout, frame 245801
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicMedjianSecondSoulBinder), NpcCastPhase.Begin, 0x4F8D1u, 0x13199DFu, 10u, false, "642cd3d60000c3500004f8d10004000000040000001708829c03180a28183000520908d0860310dfb3c60960640000002d004b325b0100000000000000000000006400" }, // Caravan Raider's Hideout, frame 245711
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicMedjianSecondSoulBinder), NpcCastPhase.Complete, 0x4F8D1u, 0x13199DFu, 10u, false, "642cd3d60000c3500004f8d1000a000000040000001708829c03180a28183000520908d0860310dfb3c60960640000002d004b325b0100000000000000000000006401" }, // Caravan Raider's Hideout, frame 245801
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicMedjianAbyssalFrostBolt), NpcCastPhase.Begin, 0x4F8D1u, 0x1269CFCu, 4u, false, "642cd3d60000c3500004f8d10004000000040000001808829c03180428183000520908d0860310fcb99a0960fa010000002d00411a18010000000000000000000000fa00" }, // Caravan Raider's Hideout, frame 244009
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicMedjianAbyssalFrostBolt), NpcCastPhase.Complete, 0x4F8D1u, 0x1269CFCu, 6u, false, "642cd3d60000c3500004f8d1000a000000040000001808829c03180628183000520908d0860310fcb99a0960fa010000002d00411a18010000000000000000000000fa01" }, // Caravan Raider's Hideout, frame 244547
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicMedjianRite), NpcCastPhase.Begin, 0x4F8D1u, 0x4F8D1u, 64u, false, "642cd3d60000c3500004f8d10004000000040000001708829c03184028183000520808d0860310d1f11360d00f0000002d004b3252010000000000000000000007d000" }, // Caravan Raider's Hideout, frame 259684
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicMedjianRite), NpcCastPhase.Complete, 0x4F8D1u, 0x4F8D1u, 64u, false, "642cd3d60000c3500004f8d1000a000000040000001708829c03184028183000520808d0860310d1f11360d00f0000002d004b3252010000000000000000000007d001" }, // Caravan Raider's Hideout, frame 260800
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicJathredDrainTheBlood), NpcCastPhase.Begin, 0x4F8D2u, 0x1269CFCu, 42u, false, "642cd3d60000c3500004f8d20004000000040000001808829c03182a28183000520908d0860310fcb99a0960c8010000002d00498fb3010000000000000000000000c800" }, // Caravan Raider's Hideout, frame 194298
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicJathredDrainTheBlood), NpcCastPhase.Complete, 0x4F8D2u, 0x1269CFCu, 42u, false, "642cd3d60000c3500004f8d2000a000000040000001808829c03182a28183000520908d0860310fcb99a0960c8010000002d00498fb3010000000000000000000000c801" }, // Caravan Raider's Hideout, frame 194511
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicJathredEssence), NpcCastPhase.Begin, 0x4F8D2u, 0x4F8D2u, 129u, false, "642cd3d60000c3500004f8d20004000000040000001808829c0318810128183000520808d0860310d2f1136090030000002d0049bd2d0100000000000000000000019000" }, // Caravan Raider's Hideout, frame 208282
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicJathredEssence), NpcCastPhase.Complete, 0x4F8D2u, 0x4F8D2u, 129u, false, "642cd3d60000c3500004f8d2000a000000040000001808829c0318810128183000520808d0860310d2f1136090030000002d0049bd2d0100000000000000000000019001" }, // Caravan Raider's Hideout, frame 208680
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicJathredMark), NpcCastPhase.Begin, 0x4F8D2u, 0x131317Cu, 130u, false, "642cd3d60000c3500004f8d20004000000040000001908829c0318820128183000520908d0860310fce2c4096096010000002d0049bd2f0100000000000000000000009600" }, // Caravan Raider's Hideout, frame 208683
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicJathredMark), NpcCastPhase.Complete, 0x4F8D2u, 0x131317Cu, 130u, false, "642cd3d60000c3500004f8d2000a000000040000001908829c0318820128183000520908d0860310fce2c4096096010000002d0049bd2f0100000000000000000000009601" }, // Caravan Raider's Hideout, frame 208829
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicJathredPurge), NpcCastPhase.Begin, 0x4F8D2u, 0x4F8D2u, 134u, false, "642cd3d60000c3500004f8d20004000000040000001708829c0318860128183000520808d0860310d2f11360190000002d004b50100100000000000000000000001900" }, // Caravan Raider's Hideout, frame 210577
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicJathredPurge), NpcCastPhase.Complete, 0x4F8D2u, 0x4F8D2u, 134u, false, "642cd3d60000c3500004f8d2000a000000040000001708829c0318860128183000520808d0860310d2f11360190000002d004b50100100000000000000000000001901" }, // Caravan Raider's Hideout, frame 210599
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicJathredRite), NpcCastPhase.Begin, 0x4F8D2u, 0x4F8D2u, 141u, false, "642cd3d60000c3500004f8d20004000000040000001808829c03188d0128183000520808d0860310d2f11360d00f0000002d0049bd33010000000000000000000007d000" }, // Caravan Raider's Hideout, frame 216487
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicJathredRite), NpcCastPhase.Complete, 0x4F8D2u, 0x4F8D2u, 141u, false, "642cd3d60000c3500004f8d2000a000000040000001808829c03188d0128183000520808d0860310d2f11360d00f0000002d0049bd33010000000000000000000007d001" }, // Caravan Raider's Hideout, frame 217214
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicVralRitualistsShield), NpcCastPhase.Begin, 0x4F8D3u, 0x4F8D3u, 4u, false, "642cd3d60000c3500004f8d30004000000040000001708829c03180428183000520808d0860310d3f11360b4010000002d004b3283010000000000000000000000b400" }, // Caravan Raider's Hideout, frame 317648
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicVralRitualistsShield), NpcCastPhase.Complete, 0x4F8D3u, 0x4F8D3u, 4u, false, "642cd3d60000c3500004f8d3000a000000040000001708829c03180428183000520808d0860310d3f11360b4010000002d004b3283010000000000000000000000b401" }, // Caravan Raider's Hideout, frame 317816
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicVralBleedingWounds), NpcCastPhase.Begin, 0x4F8D3u, 0x131317Cu, 9u, false, "642cd3d60000c3500004f8d30004000000040000001808829c03180928183000520908d0860310fce2c40960dc010000002d004b3280010000000000000000000000dc00" }, // Caravan Raider's Hideout, frame 318285
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicVralBleedingWounds), NpcCastPhase.Complete, 0x4F8D3u, 0x131317Cu, 9u, false, "642cd3d60000c3500004f8d3000a000000040000001808829c03180928183000520908d0860310fce2c40960dc010000002d004b3280010000000000000000000000dc01" }, // Caravan Raider's Hideout, frame 318504
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicVralInvocation), NpcCastPhase.Begin, 0x4F8D3u, 0x4F8D3u, 10u, false, "642cd3d60000c3500004f8d30004000000040000001708829c03180a28183000520808d0860310d3f11360e1010000002d004b32ac010000000000000000000000e100" }, // Caravan Raider's Hideout, frame 318506
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicVralInvocation), NpcCastPhase.Complete, 0x4F8D3u, 0x4F8D3u, 10u, false, "642cd3d60000c3500004f8d3000a000000040000001708829c03180a28183000520808d0860310d3f11360e1010000002d004b32ac010000000000000000000000e101" }, // Caravan Raider's Hideout, frame 318720
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicVralReignInBlood), NpcCastPhase.Begin, 0x4F8D3u, 0x4F8D3u, 29u, false, "642cd3d60000c3500004f8d30004000000040000001708829c03181d28183000520808d0860310d3f11360b0090000002d004b3282010000000000000000000004b000" }, // Caravan Raider's Hideout, frame 321456
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicVralReignInBlood), NpcCastPhase.Complete, 0x4F8D3u, 0x4F8D3u, 29u, false, "642cd3d60000c3500004f8d3000a000000040000001708829c03181d28183000520808d0860310d3f11360b0090000002d004b3282010000000000000000000004b001" }, // Caravan Raider's Hideout, frame 322746
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicVralRite), NpcCastPhase.Begin, 0x51DFDu, 0x51DFDu, 115u, false, "642cd3d60000c35000051dfd0004000000040000001708829c03187328183000520808d0860310fdbb1460d00f0000002d004b4527010000000000000000000007d000" }, // Caravan Raider's Hideout, frame 396963
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicVralRite), NpcCastPhase.Complete, 0x51DFDu, 0x51DFDu, 115u, false, "642cd3d60000c35000051dfd000a000000040000001708829c03187328183000520808d0860310fdbb1460d00f0000002d004b4527010000000000000000000007d001" }, // Caravan Raider's Hideout, frame 397865
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.DemigodWithering), NpcCastPhase.Begin, 0x51EB0u, 0x51EB0u, 4u, false, "642cd3d60000c35000051eb00004000000040000001708cd8904180428183000520808d0860310b0bd1460de020000002d004b3be00100000000000000000000015e00" }, // Caravan Raider's Hideout, frame 399425
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.DemigodWithering), NpcCastPhase.Complete, 0x51EB0u, 0x51EB0u, 4u, false, "642cd3d60000c35000051eb0000a000000040000001708cd8904180428183000520808d0860310b0bd1460de020000002d004b3be00100000000000000000000015e01" }, // Caravan Raider's Hideout, frame 399565
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.DemigodRainOfTheAbyss), NpcCastPhase.Begin, 0x51EB0u, 0x51EB0u, 5u, false, "642cd3d60000c35000051eb00004000000040000001708cd8904180528183000520808d0860310b0bd1460dc010000000f004b4ec8010000000000000000000000dc00" }, // Caravan Raider's Hideout, frame 399566
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.DemigodRainOfTheAbyss), NpcCastPhase.Complete, 0x51EB0u, 0x51EB0u, 5u, false, "642cd3d60000c35000051eb0000a000000040000001708cd8904180528183000520808d0860310b0bd1460dc010000000f004b4ec8010000000000000000000000dc01" }, // Caravan Raider's Hideout, frame 399641
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.DemigodWail), NpcCastPhase.Begin, 0x51EB1u, 0x51EB1u, 9u, false, "642cd3d60000c35000051eb10004000000040000001408cd8904180928183000520808d0860310b1bd140000002d004b3c130100000000000000000000000000" }, // Caravan Raider's Hideout, frame 412115
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.DemigodWail), NpcCastPhase.Complete, 0x51EB1u, 0x51EB1u, 9u, false, "642cd3d60000c35000051eb1000a000000040000001408cd8904180928183000520808d0860310b1bd140000002d004b3c130100000000000000000000000001" }, // Caravan Raider's Hideout, frame 412115
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.DemigodWailOfTheDarkestDark), NpcCastPhase.Begin, 0x51EB1u, 0x51EB1u, 10u, false, "642cd3d60000c35000051eb10004000000040000001708cd8904180a28183000520808d0860310b1bd1460f4030000002d004b3c14010000000000000000000001f400" }, // Caravan Raider's Hideout, frame 412116
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.DemigodWailOfTheDarkestDark), NpcCastPhase.Complete, 0x51EB1u, 0x51EB1u, 10u, false, "642cd3d60000c35000051eb1000a000000040000001708cd8904180a28183000520808d0860310b1bd1460f4030000002d004b3c14010000000000000000000001f401" }, // Caravan Raider's Hideout, frame 412632
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.DemigodTailLash), NpcCastPhase.Begin, 0x51EB1u, 0x51EB1u, 11u, false, "642cd3d60000c35000051eb10004000000040000001708cd8904180b28183000520808d0860310b1bd1460fa010000002d004b3bee010000000000000000000000fa00" }, // Caravan Raider's Hideout, frame 412632
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.DemigodTailLash), NpcCastPhase.Complete, 0x51EB1u, 0x51EB1u, 11u, false, "642cd3d60000c35000051eb1000a000000040000001708cd8904180b28183000520808d0860310b1bd1460fa010000002d004b3bee010000000000000000000000fa01" }, // Caravan Raider's Hideout, frame 412838
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.DemigodHellBarbs), NpcCastPhase.Begin, 0x51EB0u, 0x131B963u, 6u, false, "642cd3d60000c35000051eb00004000000040000001808cd8904180628183000520908d0860310e3f2c60960c8010000000f004b3bda010000000000000000000000c800" }, // Caravan Raider's Hideout, frame 399643
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.DemigodHellBarbs), NpcCastPhase.Complete, 0x51EB0u, 0x131B963u, 6u, false, "642cd3d60000c35000051eb0000a000000040000001808cd8904180628183000520908d0860310e3f2c60960c8010000000f004b3bda010000000000000000000000c801" }, // Caravan Raider's Hideout, frame 399780
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.DemigodLaterTailLash), NpcCastPhase.Begin, 0x51EB1u, 0x51EB1u, 59u, false, "642cd3d60000c35000051eb10004000000040000001708cd8904183b28183000520808d0860310b1bd1460fa010000002d004c27fa010000000000000000000000fa00" }, // Caravan Raider's Hideout, frame 422030
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.DemigodLaterTailLash), NpcCastPhase.Complete, 0x51EB1u, 0x51EB1u, 59u, false, "642cd3d60000c35000051eb1000a000000040000001708cd8904183b28183000520808d0860310b1bd1460fa010000002d004c27fa010000000000000000000000fa01" }, // Caravan Raider's Hideout, frame 422284
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.DemigodSeasonsOfTheAbyss), NpcCastPhase.Begin, 0x51EB1u, 0x51EB1u, 64u, false, "642cd3d60000c35000051eb10004000000040000001708cd8904184028183000520808d0860310b1bd1460a0060000002d004c27fd0100000000000000000000032000" }, // Caravan Raider's Hideout, frame 424291
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.DemigodSeasonsOfTheAbyss), NpcCastPhase.Complete, 0x51EB1u, 0x51EB1u, 70u, false, "642cd3d60000c35000051eb1000a000000040000001708cd8904184628183000520808d0860310b1bd1460a0060000002d004c27fd0100000000000000000000032001" }, // Caravan Raider's Hideout, frame 428823
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.DemigodSeasonsOfTheAbyss), NpcCastPhase.Abort, 0x51EB1u, 0x51EB1u, 64u, false, "642cd3d60000c35000051eb10007000000040000001708cd8904184028183000520808d0860310b1bd1460a0060000002d004c27fd0100000000000000000000032000" }, // Caravan Raider's Hideout, frame 424645
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.BloodletterDrainTheBlood), NpcCastPhase.Begin, 0x51F1Fu, 0x3AACF95u, 3u, false, "642cd3d60000c35000051f1f0004000000040000001808829c03180328183000520908d0860310959fab1d60c8010000002d00498fb3010000000000000000000000c800" }, // Caravan Raider's Hideout, frame 422752
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.BloodletterDrainTheBlood), NpcCastPhase.Complete, 0x51F1Fu, 0x3AACF95u, 3u, false, "642cd3d60000c35000051f1f000a000000040000001808829c03180328183000520908d0860310959fab1d60c8010000002d00498fb3010000000000000000000000c801" }, // Caravan Raider's Hideout, frame 422993
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ArcherPrinceFlailingSlash), NpcCastPhase.Begin, 0xABC6u, 0x1269CFCu, 4u, false, "642cd3d60000c3500000abc60004000000040000001708cd8904180428183000520908d0860310fcb99a0960640000002d004104010100000000000000000000006400" }, // The Scorpion Cave, frame 549808
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ArcherPrinceFlailingSlash), NpcCastPhase.Complete, 0xABC6u, 0x1269CFCu, 4u, false, "642cd3d60000c3500000abc6000a000000040000001708cd8904180428183000520908d0860310fcb99a0960640000002d004104010100000000000000000000006401" }, // The Scorpion Cave, frame 549884
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ArcherPrinceRancidVolley), NpcCastPhase.Begin, 0xABC6u, 0xF7B913Bu, 9u, false, "642cd3d60000c3500000abc60004000000040000001708cd8904180928183000520908d0860310bba2ee7b60640000002d004a1dbc0100000000000000000000006400" }, // The Scorpion Cave, frame 550248
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ArcherPrinceRancidVolley), NpcCastPhase.Complete, 0xABC6u, 0xF7B913Bu, 9u, false, "642cd3d60000c3500000abc6000a000000040000001708cd8904180928183000520908d0860310bba2ee7b60640000002d004a1dbc0100000000000000000000006401" }, // The Scorpion Cave, frame 550334
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ArcherPrinceBerserkerToxin), NpcCastPhase.Begin, 0xABC6u, 0x13187CCu, 16u, false, "642cd3d60000c3500000abc60004000000040000001808cd8904181028183000520908d0860310cc8fc60960c8010000002d004a1dcb010000000000000000000000c800" }, // The Scorpion Cave, frame 550861
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ArcherPrinceBerserkerToxin), NpcCastPhase.Complete, 0xABC6u, 0x13187CCu, 16u, false, "642cd3d60000c3500000abc6000a000000040000001808cd8904181028183000520908d0860310cc8fc60960c8010000002d004a1dcb010000000000000000000000c801" }, // The Scorpion Cave, frame 551047
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ArcherPrinceBowShot), NpcCastPhase.Begin, 0xABC6u, 0x1269CFCu, 5u, false, "642cd3d60000c3500000abc60004000000040000001708cd8904180528183000520908d0860310fcb99a0960640000002d004a1dd60100000000000000000000006400" }, // The Scorpion Cave, frame 549886
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ArcherPrinceBowShot), NpcCastPhase.Complete, 0xABC6u, 0x1269CFCu, 5u, false, "642cd3d60000c3500000abc6000a000000040000001708cd8904180528183000520908d0860310fcb99a0960640000002d004a1dd60100000000000000000000006401" }, // The Scorpion Cave, frame 549960
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ArcherPrinceBowShot), NpcCastPhase.Abort, 0xABC6u, 0x1269CFCu, 218u, false, "642cd3d60000c3500000abc60007000000040000001808cd890418da0128183000520908d0860310fcb99a0960640000002d004a1dd60100000000000000000000006400" }, // The Scorpion Cave, frame 574889
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ZealotAbominableEvolution), NpcCastPhase.Begin, 0xABC8u, 0xABC8u, 4u, false, "642cd3d60000c3500000abc80004000000040000001708829c03180428183000520808d0860310c8d70260e8020000002d004b2bdc0100000000000000000000016800" }, // The Scorpion Cave, frame 583939
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ZealotAbominableEvolution), NpcCastPhase.Complete, 0xABC8u, 0xABC8u, 4u, false, "642cd3d60000c3500000abc8000a000000040000001708829c03180428183000520808d0860310c8d70260e8020000002d004b2bdc0100000000000000000000016801" }, // The Scorpion Cave, frame 584058
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ZealotBroodCall), NpcCastPhase.Begin, 0xABC8u, 0xABC8u, 12u, false, "642cd3d60000c3500000abc80004000000040000001708829c03180c28183000520808d0860310c8d70260e1010000002d004b2bd6010000000000000000000000e100" }, // The Scorpion Cave, frame 585135
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ZealotBroodCall), NpcCastPhase.Complete, 0xABC8u, 0xABC8u, 12u, false, "642cd3d60000c3500000abc8000a000000040000001708829c03180c28183000520808d0860310c8d70260e1010000002d004b2bd6010000000000000000000000e101" }, // The Scorpion Cave, frame 585339
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ZealotFinalEvolution), NpcCastPhase.Begin, 0xABC8u, 0xABC8u, 49u, false, "642cd3d60000c3500000abc80004000000040000001708829c03183128183000520808d0860310c8d70260ac0200000000004b2bde0100000000000000000000012c00" }, // The Scorpion Cave, frame 592668
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ZealotFinalEvolution), NpcCastPhase.Complete, 0xABC8u, 0xABC8u, 49u, false, "642cd3d60000c3500000abc8000a000000040000001708829c03183128183000520808d0860310c8d70260ac0200000000004b2bde0100000000000000000000012c01" }, // The Scorpion Cave, frame 592904
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ZealotStingOfSet), NpcCastPhase.Begin, 0xABC8u, 0x1269CFCu, 5u, false, "642cd3d60000c3500000abc80004000000040000001808829c03180528183000520908d0860310fcb99a0960c8010000002d004915a1010000000000000000000000c800" }, // The Scorpion Cave, frame 584061
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ZealotStingOfSet), NpcCastPhase.Complete, 0xABC8u, 0x1269CFCu, 5u, false, "642cd3d60000c3500000abc8000a000000040000001808829c03180528183000520908d0860310fcb99a0960c8010000002d004915a1010000000000000000000000c801" }, // The Scorpion Cave, frame 584138
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.AbominationBroodCall), NpcCastPhase.Begin, 0xBCDAu, 0xBCDAu, 4u, false, "642cd3d60000c3500000bcda0004000000040000001708cd8904180428183000520808d0860310daf902608c010000002d004b2bd70100000000000000000000008c00" }, // The Scorpion Cave, frame 592944
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.AbominationBroodCall), NpcCastPhase.Complete, 0xBCDAu, 0xBCDAu, 4u, false, "642cd3d60000c3500000bcda000a000000040000001708cd8904180428183000520808d0860310daf902608c010000002d004b2bd70100000000000000000000008c01" }, // The Scorpion Cave, frame 593004
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.AbominationScorpionsSting), NpcCastPhase.Begin, 0xBCDAu, 0xBCDAu, 7u, false, "642cd3d60000c3500000bcda0004000000040000001708cd8904180728183000520808d0860310daf90260c8010000002d004b2bda010000000000000000000000c800" }, // The Scorpion Cave, frame 593380
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.AbominationScorpionsSting), NpcCastPhase.Complete, 0xBCDAu, 0xBCDAu, 7u, false, "642cd3d60000c3500000bcda000a000000040000001708cd8904180728183000520808d0860310daf90260c8010000002d004b2bda010000000000000000000000c801" }, // The Scorpion Cave, frame 593540
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.AbominationDreadClaw), NpcCastPhase.Begin, 0xBCDAu, 0xBCDAu, 8u, false, "642cd3d60000c3500000bcda0004000000040000001708cd8904180828183000520808d0860310daf90260ac020000002d004b2bd80100000000000000000000012c00" }, // The Scorpion Cave, frame 593543
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.AbominationDreadClaw), NpcCastPhase.Complete, 0xBCDAu, 0xBCDAu, 8u, false, "642cd3d60000c3500000bcda000a000000040000001708cd8904180828183000520808d0860310daf90260ac020000002d004b2bd80100000000000000000000012c01" }, // The Scorpion Cave, frame 593800
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ConstantiusDeathlyResilience), NpcCastPhase.Begin, 0xABC7u, 0xABC7u, 5u, false, "642cd3d60000c3500000abc70004000000040000001708829c03180528183000520808d0860310c7d7026096010000002d0040b15f0100000000000000000000009600" }, // The Scorpion Cave, frame 625372
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ConstantiusDeathlyResilience), NpcCastPhase.Complete, 0xABC7u, 0xABC7u, 5u, false, "642cd3d60000c3500000abc7000a000000040000001708829c03180528183000520808d0860310c7d7026096010000002d0040b15f0100000000000000000000009601" }, // The Scorpion Cave, frame 625449
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ConstantiusTouchOfTheGrave), NpcCastPhase.Begin, 0xABC7u, 0x1269CFCu, 6u, false, "642cd3d60000c3500000abc70004000000040000001808829c03180628183000520908d0860310fcb99a0960a2020000002d0040b1ad0100000000000000000000012200" }, // The Scorpion Cave, frame 625692
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ConstantiusTouchOfTheGrave), NpcCastPhase.Complete, 0xABC7u, 0x1269CFCu, 6u, false, "642cd3d60000c3500000abc7000a000000040000001808829c03180628183000520908d0860310fcb99a0960a2020000002d0040b1ad0100000000000000000000012201" }, // The Scorpion Cave, frame 625854
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ConstantiusSecondTouch), NpcCastPhase.Begin, 0xABC7u, 0x1269CFCu, 6u, false, "642cd3d60000c3500000abc70004000000040000001808829c03180628183000520908d0860310fcb99a0960a2020000002d0040b1ad0100000000000000000000012200" }, // The Scorpion Cave, frame 625692
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ConstantiusSecondTouch), NpcCastPhase.Complete, 0xABC7u, 0x1269CFCu, 6u, false, "642cd3d60000c3500000abc7000a000000040000001808829c03180628183000520908d0860310fcb99a0960a2020000002d0040b1ad0100000000000000000000012201" }, // The Scorpion Cave, frame 625854
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ConstantiusFloatAway), NpcCastPhase.Begin, 0xABC7u, 0x1269CFCu, 7u, false, "642cd3d60000c3500000abc70004000000040000001808829c03180728183000520908d0860310fcb99a096090030000002d0049e9c40100000000000000000000019000" }, // The Scorpion Cave, frame 625856
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ConstantiusFloatAway), NpcCastPhase.Complete, 0xABC7u, 0x1269CFCu, 7u, false, "642cd3d60000c3500000abc7000a000000040000001808829c03180728183000520908d0860310fcb99a096090030000002d0049e9c40100000000000000000000019001" }, // The Scorpion Cave, frame 626055
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ConstantiusStranglingGrasp), NpcCastPhase.Begin, 0xABC7u, 0xABC7u, 9u, false, "642cd3d60000c3500000abc70004000000040000001608829c03180928183000520808d0860310c7d70260640000002d0008a4e80100000000000000000000006400" }, // The Scorpion Cave, frame 626115
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ConstantiusStranglingGrasp), NpcCastPhase.Complete, 0xABC7u, 0xABC7u, 9u, false, "642cd3d60000c3500000abc7000a000000040000001608829c03180928183000520808d0860310c7d70260640000002d0008a4e80100000000000000000000006401" }, // The Scorpion Cave, frame 626172
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ConstantiusRevenge), NpcCastPhase.Begin, 0xABC7u, 0xABC7u, 10u, false, "642cd3d60000c3500000abc70004000000040000001708829c03180a28183000520808d0860310c7d70260f4030000002d0008a4e4010000000000000000000001f400" }, // The Scorpion Cave, frame 626173
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ConstantiusRevenge), NpcCastPhase.Complete, 0xABC7u, 0xABC7u, 10u, false, "642cd3d60000c3500000abc7000a000000040000001708829c03180a28183000520808d0860310c7d70260f4030000002d0008a4e4010000000000000000000001f401" }, // The Scorpion Cave, frame 626556
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ConstantiusReckless), NpcCastPhase.Begin, 0xABC7u, 0xABC7u, 11u, false, "642cd3d60000c3500000abc70004000000040000001408829c03180b28183000520808d0860310c7d7020000002d0049e9de0100000000000000000000000000" }, // The Scorpion Cave, frame 626559
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ConstantiusReckless), NpcCastPhase.Complete, 0xABC7u, 0xABC7u, 11u, false, "642cd3d60000c3500000abc7000a000000040000001408829c03180b28183000520808d0860310c7d7020000002d0049e9de0100000000000000000000000001" }, // The Scorpion Cave, frame 626559
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ShahRelentlessVenom), NpcCastPhase.Begin, 0xABC5u, 0x1269CFCu, 225u, false, "642cd3d60000c3500000abc50004000000040000001908cd890418e10128183000520908d0860310fcb99a096096010000002d004a1d2b0100000000000000000000009600" }, // The Scorpion Cave, frame 528639
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ShahRelentlessVenom), NpcCastPhase.Complete, 0xABC5u, 0x1269CFCu, 225u, false, "642cd3d60000c3500000abc5000a000000040000001908cd890418e10128183000520908d0860310fcb99a096096010000002d004a1d2b0100000000000000000000009601" }, // The Scorpion Cave, frame 528711
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ShahGiantClawCrush), NpcCastPhase.Begin, 0xABC5u, 0x1269CFCu, 226u, false, "642cd3d60000c3500000abc50004000000040000001908cd890418e20128183000520908d0860310fcb99a0960c8010000002d00410447010000000000000000000000c800" }, // The Scorpion Cave, frame 528717
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ShahGiantClawCrush), NpcCastPhase.Complete, 0xABC5u, 0x1269CFCu, 236u, false, "642cd3d60000c3500000abc5000a000000040000001908cd890418ec0128183000520908d0860310fcb99a0960c8010000002d00410447010000000000000000000000c801" }, // The Scorpion Cave, frame 530532
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ShahFend), NpcCastPhase.Begin, 0xABC5u, 0xABC5u, 227u, false, "642cd3d60000c3500000abc50004000000040000001808cd890418e30128183000520808d0860310c5d7026096010000002d0040b0a80100000000000000000000009600" }, // The Scorpion Cave, frame 528870
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ShahFend), NpcCastPhase.Complete, 0xABC5u, 0xABC5u, 227u, false, "642cd3d60000c3500000abc5000a000000040000001808cd890418e30128183000520808d0860310c5d7026096010000002d0040b0a80100000000000000000000009601" }, // The Scorpion Cave, frame 528987
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ShahFade), NpcCastPhase.Begin, 0xABC5u, 0xABC5u, 228u, false, "642cd3d60000c3500000abc50004000000040000001808cd890418e40128183000520808d0860310c5d7026096010000002d004c27960100000000000000000000009600" }, // The Scorpion Cave, frame 528987
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ShahFade), NpcCastPhase.Complete, 0xABC5u, 0xABC5u, 228u, false, "642cd3d60000c3500000abc5000a000000040000001808cd890418e40128183000520808d0860310c5d7026096010000002d004c27960100000000000000000000009601" }, // The Scorpion Cave, frame 529126
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ShahFade), NpcCastPhase.Abort, 0xABC5u, 0xABC5u, 287u, false, "642cd3d60000c3500000abc50007000000040000001808cd8904189f0228183000520808d0860310c5d7026096010000002d004c27960100000000000000000000009600" }, // The Scorpion Cave, frame 538265
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.TyrantGiantClawCrush), NpcCastPhase.Begin, 0xC329u, 0x1269CFCu, 3u, false, "642cd3d60000c3500000c3290004000000040000001808cd8904180328183000520908d0860310fcb99a0960c8010000002d00410447010000000000000000000000c800" }, // The Scorpion Cave, frame 619920
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.TyrantGiantClawCrush), NpcCastPhase.Complete, 0xC329u, 0x1269CFCu, 6u, false, "642cd3d60000c3500000c329000a000000040000001808cd8904180628183000520908d0860310fcb99a0960c8010000002d00410447010000000000000000000000c801" }, // The Scorpion Cave, frame 621547
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.TyrantGiantClawCrush), NpcCastPhase.Abort, 0xC329u, 0x1269CFCu, 3u, false, "642cd3d60000c3500000c3290007000000040000001808cd8904180328183000520908d0860310fcb99a0960c8010000002d00410447010000000000000000000000c800" }, // The Scorpion Cave, frame 620066
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.SoulRaisethTheDead), NpcCastPhase.Begin, 0x31A85u, 0x31A85u, 3u, false, "642cd3d60000c35000031a850004000000040000001708829c03180328183000520808d086031085b50c60bc050000002d004a6e15010000000000000000000002bc00" }, // Halls of Eternal Frost, frame 670977
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.SoulRaisethTheDead), NpcCastPhase.Complete, 0x31A85u, 0x31A85u, 3u, false, "642cd3d60000c35000031a85000a000000040000001708829c03180328183000520808d086031085b50c60bc050000002d004a6e15010000000000000000000002bc01" }, // Halls of Eternal Frost, frame 671473
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.SoulSecondRaise), NpcCastPhase.Begin, 0x31A85u, 0x31A85u, 3u, false, "642cd3d60000c35000031a850004000000040000001708829c03180328183000520808d086031085b50c60bc050000002d004a6e15010000000000000000000002bc00" }, // Halls of Eternal Frost, frame 670977
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.SoulSecondRaise), NpcCastPhase.Complete, 0x31A85u, 0x31A85u, 3u, false, "642cd3d60000c35000031a85000a000000040000001708829c03180328183000520808d086031085b50c60bc050000002d004a6e15010000000000000000000002bc01" }, // Halls of Eternal Frost, frame 671473
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.SoulThirdRaise), NpcCastPhase.Begin, 0x31A85u, 0x31A85u, 3u, false, "642cd3d60000c35000031a850004000000040000001708829c03180328183000520808d086031085b50c60bc050000002d004a6e15010000000000000000000002bc00" }, // Halls of Eternal Frost, frame 670977
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.SoulThirdRaise), NpcCastPhase.Complete, 0x31A85u, 0x31A85u, 3u, false, "642cd3d60000c35000031a85000a000000040000001708829c03180328183000520808d086031085b50c60bc050000002d004a6e15010000000000000000000002bc01" }, // Halls of Eternal Frost, frame 671473
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.SoulSoulBind), NpcCastPhase.Begin, 0x31A85u, 0x31A85u, 5u, false, "642cd3d60000c35000031a850004000000040000001708829c03180528183000520808d086031085b50c60f4030000002d004a6e22010000000000000000000001f400" }, // Halls of Eternal Frost, frame 671918
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.SoulSoulBind), NpcCastPhase.Complete, 0x31A85u, 0x31A85u, 5u, false, "642cd3d60000c35000031a85000a000000040000001708829c03180528183000520808d086031085b50c60f4030000002d004a6e22010000000000000000000001f401" }, // Halls of Eternal Frost, frame 672412
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.SoulSoulBind), NpcCastPhase.Abort, 0x31A85u, 0x31A85u, 17u, false, "642cd3d60000c35000031a850007000000040000001708829c03181128183000520808d086031085b50c60f4030000002d004a6e22010000000000000000000001f400" }, // Halls of Eternal Frost, frame 679913
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.SpiritAwakening), NpcCastPhase.Begin, 0x31ABEu, 0x31ABEu, 3u, false, "642cd3d60000c35000031abe0004000000040000001708829c03180328183000520808d0860310beb50c60f4030000002d004b23b7010000000000000000000001f400" }, // Halls of Eternal Frost, frame 681258
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.SpiritAwakening), NpcCastPhase.Complete, 0x31ABEu, 0x31ABEu, 3u, false, "642cd3d60000c35000031abe000a000000040000001708829c03180328183000520808d0860310beb50c60f4030000002d004b23b7010000000000000000000001f401" }, // Halls of Eternal Frost, frame 681607
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.SpiritUnholyLightning), NpcCastPhase.Begin, 0x31ABEu, 0x1269CFCu, 4u, false, "642cd3d60000c35000031abe0004000000040000001808829c03180428183000520908d0860310fcb99a0960de020000002d004a6e140100000000000000000000015e00" }, // Halls of Eternal Frost, frame 681612
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.SpiritUnholyLightning), NpcCastPhase.Complete, 0x31ABEu, 0x1269CFCu, 4u, false, "642cd3d60000c35000031abe000a000000040000001808829c03180428183000520908d0860310fcb99a0960de020000002d004a6e140100000000000000000000015e01" }, // Halls of Eternal Frost, frame 682033
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.SpiritUnholyLightning), NpcCastPhase.Abort, 0x31ABEu, 0x1269CFCu, 18u, false, "642cd3d60000c35000031abe0007000000040000001808829c03181228183000520908d0860310fcb99a0960de020000002d004a6e140100000000000000000000015e00" }, // Halls of Eternal Frost, frame 686870
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.LaterSpiritRaisethTheDead), NpcCastPhase.Begin, 0x31A64u, 0x31A64u, 3u, false, "642cd3d60000c35000031a640004000000040000001708829c03180328183000520808d0860310e4b40c60bc050000002d004b23b6010000000000000000000002bc00" }, // Halls of Eternal Frost, frame 663130
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.LaterSpiritRaisethTheDead), NpcCastPhase.Complete, 0x31A64u, 0x31A64u, 3u, false, "642cd3d60000c35000031a64000a000000040000001708829c03180328183000520808d0860310e4b40c60bc050000002d004b23b6010000000000000000000002bc01" }, // Halls of Eternal Frost, frame 663673
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.LaterSpiritUnholyLightning), NpcCastPhase.Begin, 0x31A64u, 0x1319423u, 4u, false, "642cd3d60000c35000031a640004000000040000001808829c03180428183000520908d0860310a3a8c60960de020000002d004a6e140100000000000000000000015e00" }, // Halls of Eternal Frost, frame 663675
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.LaterSpiritUnholyLightning), NpcCastPhase.Complete, 0x31A64u, 0x1319423u, 4u, false, "642cd3d60000c35000031a64000a000000040000001808829c03180428183000520908d0860310a3a8c60960de020000002d004a6e140100000000000000000000015e01" }, // Halls of Eternal Frost, frame 663983
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.LaterSpiritUnholyLightning), NpcCastPhase.Abort, 0x31A64u, 0x1269CFCu, 18u, false, "642cd3d60000c35000031a640007000000040000001808829c03181228183000520908d0860310fcb99a0960de020000002d004a6e140100000000000000000000015e00" }, // Halls of Eternal Frost, frame 669742
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.WarlordGiftOfAcheron), NpcCastPhase.Begin, 0x3170Cu, 0x3170Cu, 3u, false, "642cd3d60000c3500003170c0004000000040000001708cd8904180328183000520808d08603108cae0c60c8010000002d00498abc010000000000000000000000c800" }, // Halls of Eternal Frost, frame 700045
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.WarlordGiftOfAcheron), NpcCastPhase.Complete, 0x3170Cu, 0x3170Cu, 3u, false, "642cd3d60000c3500003170c000a000000040000001708cd8904180328183000520808d08603108cae0c60c8010000002d00498abc010000000000000000000000c801" }, // Halls of Eternal Frost, frame 700167
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.WarlordShatterfield), NpcCastPhase.Begin, 0x3170Cu, 0x131B963u, 11u, false, "642cd3d60000c3500003170c0004000000040000001508cd8904180b28183000520908d0860310e3f2c6090000002d004b44a40100000000000000000000000000" }, // Halls of Eternal Frost, frame 701405
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.WarlordShatterfield), NpcCastPhase.Complete, 0x3170Cu, 0x131B963u, 11u, false, "642cd3d60000c3500003170c000a000000040000001508cd8904180b28183000520908d0860310e3f2c6090000002d004b44a40100000000000000000000000001" }, // Halls of Eternal Frost, frame 701405
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.WarlordShatterfieldChannel), NpcCastPhase.Begin, 0x3170Cu, 0x131B963u, 12u, false, "642cd3d60000c3500003170c0004000000040000001808cd8904180c28183000520908d0860310e3f2c60960e2090000002d00498ac8010000000000000000000004e200" }, // Halls of Eternal Frost, frame 701408
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.WarlordShatterfieldChannel), NpcCastPhase.Complete, 0x31BD1u, 0x131B963u, 113u, false, "642cd3d60000c35000031bd1000a000000040000001808cd8904187128183000520908d0860310e3f2c60960e2090000002d00498ac8010000000000000000000004e201" }, // Halls of Eternal Frost, frame 751464
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.WarlordShatterfieldChannel), NpcCastPhase.Abort, 0x3170Cu, 0x131B963u, 12u, false, "642cd3d60000c3500003170c0007000000040000001808cd8904180c28183000520908d0860310e3f2c60960e2090000002d00498ac8010000000000000000000004e200" }, // Halls of Eternal Frost, frame 702026
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.WarlordFlamesOfAcheron), NpcCastPhase.Begin, 0x3170Cu, 0x3170Cu, 13u, false, "642cd3d60000c3500003170c0004000000040000001708cd8904180d28183000520808d08603108cae0c60ea030000002d00498acd010000000000000000000001ea00" }, // Halls of Eternal Frost, frame 702026
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.WarlordFlamesOfAcheron), NpcCastPhase.Complete, 0x3170Cu, 0x3170Cu, 13u, false, "642cd3d60000c3500003170c000a000000040000001708cd8904180d28183000520808d08603108cae0c60ea030000002d00498acd010000000000000000000001ea01" }, // Halls of Eternal Frost, frame 702449
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.WarlordFlamesOfAcheron), NpcCastPhase.Abort, 0x3207Du, 0x3207Du, 98u, false, "642cd3d60000c3500003207d0007000000040000001708cd8904186228183000520808d0860310fdc00c60ea030000002d00498acd010000000000000000000001ea00" }, // Halls of Eternal Frost, frame 800834
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.WarlordCryOfAcheron), NpcCastPhase.Begin, 0x3170Cu, 0x3170Cu, 14u, false, "642cd3d60000c3500003170c0004000000040000001708cd8904180e28183000520808d08603108cae0c60fa010000002d00498abe010000000000000000000000fa00" }, // Halls of Eternal Frost, frame 702449
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.WarlordCryOfAcheron), NpcCastPhase.Complete, 0x3170Cu, 0x3170Cu, 14u, false, "642cd3d60000c3500003170c000a000000040000001708cd8904180e28183000520808d08603108cae0c60fa010000002d00498abe010000000000000000000000fa01" }, // Halls of Eternal Frost, frame 702618
			{ typeof(NamedBossKits), nameof(NamedBossKits.NadjenUndyingService), NpcCastPhase.Begin, 0x1B630u, 0x1B630u, 3u, false, "642cd3d60000c3500001b6300004000000040000001708829c03180328183000520808d0860310b0ec066096010000002d004d25c50100000000000000000000009600" }, // The Catacombs Night, frame 57808
			{ typeof(NamedBossKits), nameof(NamedBossKits.NadjenUndyingService), NpcCastPhase.Complete, 0x1B630u, 0x1B630u, 3u, false, "642cd3d60000c3500001b630000a000000040000001708829c03180328183000520808d0860310b0ec066096010000002d004d25c50100000000000000000000009601" }, // The Catacombs Night, frame 57835
			{ typeof(NamedBossKits), nameof(NamedBossKits.NadjenSkeletalShards), NpcCastPhase.Begin, 0x1B630u, 0x1B630u, 11u, false, "642cd3d60000c3500001b6300004000000040000001708829c03180b28183000520808d0860310b0ec0660ac020000002d004d22f20100000000000000000000012c00" }, // The Catacombs Night, frame 58159
			{ typeof(NamedBossKits), nameof(NamedBossKits.NadjenSkeletalShards), NpcCastPhase.Complete, 0x1B630u, 0x1B630u, 11u, false, "642cd3d60000c3500001b630000a000000040000001708829c03180b28183000520808d0860310b0ec0660ac020000002d004d22f20100000000000000000000012c01" }, // The Catacombs Night, frame 58253
			{ typeof(NamedBossKits), nameof(NamedBossKits.NadjenTimewornHorrors), NpcCastPhase.Begin, 0x1B630u, 0x1B630u, 25u, false, "642cd3d60000c3500001b6300004000000040000001708829c03181928183000520808d0860310b0ec0660f4030000002d004d2302010000000000000000000001f400" }, // The Catacombs Night, frame 58796
			{ typeof(NamedBossKits), nameof(NamedBossKits.NadjenTimewornHorrors), NpcCastPhase.Complete, 0x1B630u, 0x1B630u, 25u, false, "642cd3d60000c3500001b630000a000000040000001708829c03181928183000520808d0860310b0ec0660f4030000002d004d2302010000000000000000000001f401" }, // The Catacombs Night, frame 58952
			{ typeof(NamedBossKits), nameof(NamedBossKits.SofieWebSpray), NpcCastPhase.Begin, 0xC01Au, 0xC01Au, 10u, false, "642cd3d60000c3500000c01a0004000000040000001708cd8904180a28183000520808d08603109a800360ac020000002d004088f30100000000000000000000012c00" }, // Conall's Valley, frame 12220
			{ typeof(NamedBossKits), nameof(NamedBossKits.SofieWebSpray), NpcCastPhase.Complete, 0xC01Au, 0xC01Au, 10u, false, "642cd3d60000c3500000c01a000a000000040000001708cd8904180a28183000520808d08603109a800360ac020000002d004088f30100000000000000000000012c01" }, // Conall's Valley, frame 12273
			{ typeof(NamedBossKits), nameof(NamedBossKits.SofieDevour), NpcCastPhase.Begin, 0xC01Au, 0x131B54Fu, 12u, false, "642cd3d60000c3500000c01a0004000000040000001808cd8904180c28183000520908d0860310cfeac60960a6040000002d00408bb40100000000000000000000022600" }, // Conall's Valley, frame 12326
			{ typeof(NamedBossKits), nameof(NamedBossKits.SofieDevour), NpcCastPhase.Complete, 0xC01Au, 0x131B54Fu, 12u, false, "642cd3d60000c3500000c01a000a000000040000001808cd8904180c28183000520908d0860310cfeac60960a6040000002d00408bb40100000000000000000000022601" }, // Conall's Valley, frame 12468
			{ typeof(NamedBossKits), nameof(NamedBossKits.SofieDevour), NpcCastPhase.Abort, 0xC01Au, 0x131B54Fu, 23u, false, "642cd3d60000c3500000c01a0007000000040000001808cd8904181728183000520908d0860310cfeac60960a6040000002d00408bb40100000000000000000000022600" }, // Conall's Valley, frame 12870
			{ typeof(NamedBossKits), nameof(NamedBossKits.GvaelLegShot), NpcCastPhase.Begin, 0x18D16u, 0x131B54Fu, 6u, false, "642cd3d60000c35000018d160004000000040000001808829c03180628183000520908d0860310cfeac6096096010000002d003de56a0100000000000000000000009600" }, // Conall's Valley, frame 72805
			{ typeof(NamedBossKits), nameof(NamedBossKits.GvaelLegShot), NpcCastPhase.Complete, 0x18D16u, 0x131B54Fu, 6u, false, "642cd3d60000c35000018d16000a000000040000001808829c03180628183000520908d0860310cfeac6096096010000002d003de56a0100000000000000000000009601" }, // Conall's Valley, frame 72868
			{ typeof(NamedBossKits), nameof(NamedBossKits.GvaelLegShot), NpcCastPhase.Abort, 0x18D16u, 0x131B54Fu, 54u, false, "642cd3d60000c35000018d160007000000040000001808829c03183628183000520908d0860310cfeac6096096010000002d003de56a0100000000000000000000009600" }, // Conall's Valley, frame 74498
			{ typeof(NamedBossKits), nameof(NamedBossKits.GvaelRainOfArrows), NpcCastPhase.Begin, 0x18D16u, 0x131B54Fu, 10u, false, "642cd3d60000c35000018d160004000000040000001808829c03180a28183000520908d0860310cfeac6096094010000002d004cbc8c0100000000000000000000009400" }, // Conall's Valley, frame 72956
			{ typeof(NamedBossKits), nameof(NamedBossKits.GvaelRainOfArrows), NpcCastPhase.Complete, 0x18D16u, 0x131B54Fu, 10u, false, "642cd3d60000c35000018d16000a000000040000001808829c03180a28183000520908d0860310cfeac6096094010000002d004cbc8c0100000000000000000000009401" }, // Conall's Valley, frame 73038
			{ typeof(NamedBossKits), nameof(NamedBossKits.VanirShamanLightningStrike), NpcCastPhase.Begin, 0x1881Eu, 0xFD7AE7Fu, 4u, false, "642cd3d60000c3500001881e0004000000040000001808829c03180428183000520908d0860310ffdcde7e60fa010000002d003025d1010000000000000000000000fa00" }, // Field of the Dead, frame 13844
			{ typeof(NamedBossKits), nameof(NamedBossKits.VanirShamanLightningStrike), NpcCastPhase.Complete, 0x1881Eu, 0xFD7AE7Fu, 4u, false, "642cd3d60000c3500001881e000a000000040000001808829c03180428183000520908d0860310ffdcde7e60fa010000002d003025d1010000000000000000000000fa01" }, // Field of the Dead, frame 13929
			{ typeof(NamedBossKits), nameof(NamedBossKits.VanirShamanCorruptedClaws), NpcCastPhase.Begin, 0x1881Eu, 0x1881Eu, 5u, false, "642cd3d60000c3500001881e0004000000040000001708829c03180528183000520808d08603109e900660c8010000002d00302748010000000000000000000000c800" }, // Field of the Dead, frame 13934
			{ typeof(NamedBossKits), nameof(NamedBossKits.VanirShamanCorruptedClaws), NpcCastPhase.Complete, 0x1881Eu, 0x1881Eu, 5u, false, "642cd3d60000c3500001881e000a000000040000001708829c03180528183000520808d08603109e900660c8010000002d00302748010000000000000000000000c801" }, // Field of the Dead, frame 13982
			{ typeof(NamedBossKits), nameof(NamedBossKits.VanirShamanVitalShock), NpcCastPhase.Begin, 0x1881Eu, 0xFD7AE7Fu, 9u, false, "642cd3d60000c3500001881e0004000000040000001808829c03180928183000520908d0860310ffdcde7e60fa010000002d003e0001010000000000000000000000fa00" }, // Field of the Dead, frame 14062
			{ typeof(NamedBossKits), nameof(NamedBossKits.VanirShamanVitalShock), NpcCastPhase.Complete, 0x1881Eu, 0xFD7AE7Fu, 9u, false, "642cd3d60000c3500001881e000a000000040000001808829c03180928183000520908d0860310ffdcde7e60fa010000002d003e0001010000000000000000000000fa01" }, // Field of the Dead, frame 14100
			{ typeof(NamedBossKits), nameof(NamedBossKits.VanirShamanVitalShock), NpcCastPhase.Abort, 0x1881Eu, 0xFD7AE7Fu, 31u, false, "642cd3d60000c3500001881e0007000000040000001808829c03181f28183000520908d0860310ffdcde7e60fa010000002d003e0001010000000000000000000000fa00" }, // Field of the Dead, frame 14685
			{ typeof(NamedBossKits), nameof(NamedBossKits.AudunContinousLifeForce), NpcCastPhase.Begin, 0x1881Cu, 0x1881Cu, 12u, false, "642cd3d60000c3500001881c0004000000040000001708829c03180c28183000520808d08603109c900660c8010000002d0003321c010000000000000000000000c800" }, // Field of the Dead, frame 16778
			{ typeof(NamedBossKits), nameof(NamedBossKits.AudunContinousLifeForce), NpcCastPhase.Complete, 0x1881Cu, 0x1881Cu, 12u, false, "642cd3d60000c3500001881c000a000000040000001708829c03180c28183000520808d08603109c900660c8010000002d0003321c010000000000000000000000c801" }, // Field of the Dead, frame 16825
			{ typeof(NamedBossKits), nameof(NamedBossKits.AudunMagicShield), NpcCastPhase.Begin, 0x1881Cu, 0x1881Cu, 15u, false, "642cd3d60000c3500001881c0004000000040000001408829c03180f28183000520808d08603109c90060000002d003b557b0100000000000000000000000000" }, // Field of the Dead, frame 16911
			{ typeof(NamedBossKits), nameof(NamedBossKits.AudunMagicShield), NpcCastPhase.Complete, 0x1881Cu, 0x1881Cu, 15u, false, "642cd3d60000c3500001881c000a000000040000001408829c03180f28183000520808d08603109c90060000002d003b557b0100000000000000000000000001" }, // Field of the Dead, frame 16911
			{ typeof(NamedBossKits), nameof(NamedBossKits.AudunMeleeShield), NpcCastPhase.Begin, 0x1881Cu, 0x1881Cu, 22u, false, "642cd3d60000c3500001881c0004000000040000001408829c03181628183000520808d08603109c90060000002d003b56820100000000000000000000000000" }, // Field of the Dead, frame 17181
			{ typeof(NamedBossKits), nameof(NamedBossKits.AudunMeleeShield), NpcCastPhase.Complete, 0x1881Cu, 0x1881Cu, 22u, false, "642cd3d60000c3500001881c000a000000040000001408829c03181628183000520808d08603109c90060000002d003b56820100000000000000000000000001" }, // Field of the Dead, frame 17181
			{ typeof(NamedBossKits), nameof(NamedBossKits.WolfrunnerShockblast), NpcCastPhase.Begin, 0x188F1u, 0xFD7AE7Fu, 4u, false, "642cd3d60000c350000188f10004000000040000001808829c03180428183000520908d0860310ffdcde7e60ac020000002d0030094e0100000000000000000000012c00" }, // Field of the Dead, frame 8331
			{ typeof(NamedBossKits), nameof(NamedBossKits.WolfrunnerShockblast), NpcCastPhase.Complete, 0x188F1u, 0xFD7AE7Fu, 4u, false, "642cd3d60000c350000188f1000a000000040000001808829c03180428183000520908d0860310ffdcde7e60ac020000002d0030094e0100000000000000000000012c01" }, // Field of the Dead, frame 8415
			{ typeof(NamedBossKits), nameof(NamedBossKits.WolfrunnerShockblast), NpcCastPhase.Abort, 0x188F1u, 0xFD7AE7Fu, 31u, false, "642cd3d60000c350000188f10007000000040000001808829c03181f28183000520908d0860310ffdcde7e60ac020000002d0030094e0100000000000000000000012c00" }, // Field of the Dead, frame 9162
			{ typeof(NamedBossKits), nameof(NamedBossKits.HoundmasterExposeWeakness), NpcCastPhase.Begin, 0x188DCu, 0xFD7AE7Fu, 5u, false, "642cd3d60000c350000188dc0004000000040000001708829c03180528183000520908d0860310ffdcde7e600a0000002d0003d8790100000000000000000000000a00" }, // Field of the Dead, frame 10558
			{ typeof(NamedBossKits), nameof(NamedBossKits.HoundmasterExposeWeakness), NpcCastPhase.Complete, 0x188DCu, 0xFD7AE7Fu, 5u, false, "642cd3d60000c350000188dc000a000000040000001708829c03180528183000520908d0860310ffdcde7e600a0000002d0003d8790100000000000000000000000a01" }, // Field of the Dead, frame 10562
			{ typeof(NamedBossKits), nameof(NamedBossKits.JorgrimmIceBarrier), NpcCastPhase.Begin, 0x32CB6u, 0x32CB6u, 4u, false, "642cd3d60000c35000032cb60004000000040000001608829c03180428183000520808d0860310b6d90c600a0000002d00033fa50100000000000000000000000a00" }, // Conall's Valley, frame 58534
			{ typeof(NamedBossKits), nameof(NamedBossKits.JorgrimmIceBarrier), NpcCastPhase.Complete, 0x32CB6u, 0x32CB6u, 4u, false, "642cd3d60000c35000032cb6000a000000040000001608829c03180428183000520808d0860310b6d90c600a0000002d00033fa50100000000000000000000000a01" }, // Conall's Valley, frame 58537
			{ typeof(NamedBossKits), nameof(NamedBossKits.SaddurRooted), NpcCastPhase.Begin, 0x17E09u, 0x1316E71u, 33u, false, "642cd3d60000c35000017e090004000000040000001508829c03182128183000520908d0860310f1dcc5090000002d000337d20100000000000000000000000000" }, // Tortage Island, frame 11582
			{ typeof(NamedBossKits), nameof(NamedBossKits.SaddurRooted), NpcCastPhase.Complete, 0x17E09u, 0x1316E71u, 33u, false, "642cd3d60000c35000017e09000a000000040000001508829c03182128183000520908d0860310f1dcc5090000002d000337d20100000000000000000000000001" }, // Tortage Island, frame 11582
			{ typeof(NamedBossKits), nameof(NamedBossKits.BatDemonKnockback), NpcCastPhase.Begin, 0x9422u, 0x131829Cu, 3u, false, "642cd3d60000c350000094220004000000040000001808cd8904180328183000520908d08603109c85c60960fa010000002d0003820e010000000000000000000000fa00" }, // City of Tortage, frame 48622
			{ typeof(NamedBossKits), nameof(NamedBossKits.BatDemonKnockback), NpcCastPhase.Complete, 0x9422u, 0x131829Cu, 3u, false, "642cd3d60000c35000009422000a000000040000001808cd8904180328183000520908d08603109c85c60960fa010000002d0003820e010000000000000000000000fa01" }, // City of Tortage, frame 48642
			{ typeof(NamedBossKits), nameof(NamedBossKits.BatDemonKnockback), NpcCastPhase.Abort, 0x874Au, 0x1318AB7u, 3u, false, "642cd3d60000c3500000874a0007000000040000001808cd8904180328183000520908d0860310b795c60960fa010000002d0003820e010000000000000000000000fa00" }, // City of Tortage, frame 589348
			{ typeof(NamedBossKits), nameof(NamedBossKits.BatDemonStaminaDrain), NpcCastPhase.Begin, 0x9422u, 0x131829Cu, 9u, false, "642cd3d60000c350000094220004000000040000001708cd8904180928183000520908d08603109c85c609600a0000002d000334d30100000000000000000000000a00" }, // City of Tortage, frame 48888
			{ typeof(NamedBossKits), nameof(NamedBossKits.BatDemonStaminaDrain), NpcCastPhase.Complete, 0x9422u, 0x131829Cu, 9u, false, "642cd3d60000c35000009422000a000000040000001708cd8904180928183000520908d08603109c85c609600a0000002d000334d30100000000000000000000000a01" }, // City of Tortage, frame 48900
			{ typeof(NamedBossKits), nameof(NamedBossKits.HighPriestRepenting), NpcCastPhase.Begin, 0x2E210u, 0x131829Cu, 5u, false, "642cd3d60000c3500002e2100004000000040000001708829c03180528183000520908d08603109c85c609600a0000002d003c4e760100000000000000000000000a00" }, // City of Tortage End Battle, frame 163148
			{ typeof(NamedBossKits), nameof(NamedBossKits.HighPriestRepenting), NpcCastPhase.Complete, 0x2E210u, 0x131829Cu, 5u, false, "642cd3d60000c3500002e210000a000000040000001708829c03180528183000520908d08603109c85c609600a0000002d003c4e760100000000000000000000000a01" }, // City of Tortage End Battle, frame 163152
			{ typeof(NamedBossKits), nameof(NamedBossKits.PrimeApostleBloodDraw), NpcCastPhase.Begin, 0x2B172u, 0x131B54Fu, 65u, false, "642cd3d60000c3500002b1720004000000040000001808829c03184128183000520908d0860310cfeac60960ee050000002d004ca3ff010000000000000000000002ee00" }, // The Black Pyramid (Upper Floors), frame 86450
			{ typeof(NamedBossKits), nameof(NamedBossKits.PrimeApostleBloodDraw), NpcCastPhase.Complete, 0x2B172u, 0x131B54Fu, 65u, false, "642cd3d60000c3500002b172000a000000040000001808829c03184128183000520908d0860310cfeac60960ee050000002d004ca3ff010000000000000000000002ee01" }, // The Black Pyramid (Upper Floors), frame 86607
			{ typeof(NamedBossKits), nameof(NamedBossKits.PrimeApostleBloodDraw), NpcCastPhase.Abort, 0x2B172u, 0x131B54Fu, 66u, false, "642cd3d60000c3500002b1720007000000040000001808829c03184228183000520908d0860310cfeac60960ee050000002d004ca3ff010000000000000000000002ee00" }, // The Black Pyramid (Upper Floors), frame 86639
			{ typeof(NamedBossKits), nameof(NamedBossKits.HongGildongPestilentialBlast), NpcCastPhase.Begin, 0x53956u, 0xF95036Cu, 3u, false, "642cd3d60000c350000539560004000000040000001808829c03180328183000520908d0860310ec86d47c60fa010000002d003021fc010000000000000000000000fa00" }, // Kheshatta, frame 273122
			{ typeof(NamedBossKits), nameof(NamedBossKits.HongGildongPestilentialBlast), NpcCastPhase.Complete, 0x53956u, 0xF95036Cu, 3u, false, "642cd3d60000c35000053956000a000000040000001808829c03180328183000520908d0860310ec86d47c60fa010000002d003021fc010000000000000000000000fa01" }, // Kheshatta, frame 273367
			{ typeof(NamedBossKits), nameof(NamedBossKits.HongGildongPestilentialBlast), NpcCastPhase.Abort, 0x8B40u, 0x21092FBu, 19u, false, "642cd3d60000c35000008b400007000000040000001808829c03181328183000520908d0860310fba5c21060fa010000002d003021fc010000000000000000000000fa00" }, // Kheshatta, frame 30217
			{ typeof(NamedBossKits), nameof(NamedBossKits.HongGildongVitalShock), NpcCastPhase.Begin, 0x53956u, 0xF95036Cu, 4u, false, "642cd3d60000c350000539560004000000040000001808829c03180428183000520908d0860310ec86d47c60fa010000002d003e0001010000000000000000000000fa00" }, // Kheshatta, frame 273368
			{ typeof(NamedBossKits), nameof(NamedBossKits.HongGildongVitalShock), NpcCastPhase.Complete, 0x53956u, 0xF95036Cu, 4u, false, "642cd3d60000c35000053956000a000000040000001808829c03180428183000520908d0860310ec86d47c60fa010000002d003e0001010000000000000000000000fa01" }, // Kheshatta, frame 273442
			{ typeof(NamedBossKits), nameof(NamedBossKits.HongGildongVitalShock), NpcCastPhase.Abort, 0x86F0u, 0x21092FBu, 5u, false, "642cd3d60000c350000086f00007000000040000001808829c03180528183000520908d0860310fba5c21060fa010000002d003e0001010000000000000000000000fa00" }, // Kheshatta, frame 21123
			{ typeof(NamedBossKits), nameof(NamedBossKits.HongGildongLightningStrike), NpcCastPhase.Begin, 0x53956u, 0xF95036Cu, 5u, false, "642cd3d60000c350000539560004000000040000001808829c03180528183000520908d0860310ec86d47c60fa010000002d003025d1010000000000000000000000fa00" }, // Kheshatta, frame 273443
			{ typeof(NamedBossKits), nameof(NamedBossKits.HongGildongLightningStrike), NpcCastPhase.Complete, 0x53956u, 0xF95036Cu, 5u, false, "642cd3d60000c35000053956000a000000040000001808829c03180528183000520908d0860310ec86d47c60fa010000002d003025d1010000000000000000000000fa01" }, // Kheshatta, frame 273522
			{ typeof(NamedBossKits), nameof(NamedBossKits.HongGildongLightningStrike), NpcCastPhase.Abort, 0x53956u, 0xF95036Cu, 8u, false, "642cd3d60000c350000539560007000000040000001808829c03180828183000520908d0860310ec86d47c60fa010000002d003025d1010000000000000000000000fa00" }, // Kheshatta, frame 273664
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.SoulIndestructible), NpcCastPhase.Begin, 0x50F55u, 0x50F55u, 2u, false, "642cd3d60000c35000050f550004000000040000001408db8904180228183000520808d0860310d59e140000002d003dd3b80100000000000000000000000000" }, // Caravan Raider's Hideout, frame 245822
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.SoulIndestructible), NpcCastPhase.Complete, 0x50F55u, 0x50F55u, 2u, false, "642cd3d60000c35000050f55000a000000040000001408db8904180228183000520808d0860310d59e140000002d003dd3b80100000000000000000000000001" }, // Caravan Raider's Hideout, frame 245822
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.SoulForgottenSoul), NpcCastPhase.Begin, 0x50F55u, 0x50F55u, 3u, false, "642cd3d60000c35000050f550004000000040000001408db8904180328183000520808d0860310d59e140000002d004b325c0100000000000000000000000000" }, // Caravan Raider's Hideout, frame 245825
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.SoulForgottenSoul), NpcCastPhase.Complete, 0x50F55u, 0x50F55u, 3u, false, "642cd3d60000c35000050f55000a000000040000001408db8904180328183000520808d0860310d59e140000002d004b325c0100000000000000000000000001" }, // Caravan Raider's Hideout, frame 245825
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.RitesDeath), NpcCastPhase.Begin, 0x4F8D0u, 0x4F8D0u, 96u, false, "642cd3d60000c3500004f8d00004000000040000001408829c03186028183000520808d0860310d0f1130000002d004b35af0100000000000000000000000000" }, // Caravan Raider's Hideout, frame 298946
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.RitesDeath), NpcCastPhase.Complete, 0x4F8D0u, 0x4F8D0u, 96u, false, "642cd3d60000c3500004f8d0000a000000040000001408829c03186028183000520808d0860310d0f1130000002d004b35af0100000000000000000000000001" }, // Caravan Raider's Hideout, frame 298946
			{ typeof(NamedBossKits), nameof(NamedBossKits.RainIndestructible), NpcCastPhase.Begin, 0x2A5C6u, 0x2A5C6u, 1u, false, "642cd3d60000c3500002a5c60004000000040000001408db8904180128183000520808d0860310c6cb0a0000002d003dd3b80100000000000000000000000000" }, // Tarantia Noble District, frame 374043
			{ typeof(NamedBossKits), nameof(NamedBossKits.RainIndestructible), NpcCastPhase.Complete, 0x2A5C6u, 0x2A5C6u, 1u, false, "642cd3d60000c3500002a5c6000a000000040000001408db8904180128183000520808d0860310c6cb0a0000002d003dd3b80100000000000000000000000001" }, // Tarantia Noble District, frame 374043
			{ typeof(NamedBossKits), nameof(NamedBossKits.RainFalling), NpcCastPhase.Begin, 0x2A5C6u, 0x2A5C6u, 2u, false, "642cd3d60000c3500002a5c60004000000040000001408db8904180228183000520808d0860310c6cb0a0000002d004cbc8d0100000000000000000000000000" }, // Tarantia Noble District, frame 374055
			{ typeof(NamedBossKits), nameof(NamedBossKits.RainFalling), NpcCastPhase.Complete, 0x2A5C6u, 0x2A5C6u, 2u, false, "642cd3d60000c3500002a5c6000a000000040000001408db8904180228183000520808d0860310c6cb0a0000002d004cbc8d0100000000000000000000000001" }, // Tarantia Noble District, frame 374056
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.RitesDeath), NpcCastPhase.Closed, 0x4F8D0u, 0x4F8D0u, 96u, false, "642cd3d60000c3500004f8d00007000000040000001408829c031860281c3000520808d0860310d0f1130000002d004b35af0100000000000000000000000001" }, // Caravan Raider's Hideout, frame 298947
		};

		public static TheoryData<Type, string, uint, uint, int, uint, uint, uint, string> HitRecords => new()
		{
			{ typeof(CryptAndLairKits), nameof(CryptAndLairKits.KyllikkiFrostJavelin), 0x131A70Au, 710610u, -121116, 0x2078Du, 80u, 0u, "e9f241840000c3500131a70a00000ad7d20000000000000000000000000000001b00000002fffe26e40000000a0000c3500002078d0000000100000000003430aa00000050000000000000000000000000" }, // Kyllikki's Crypt, frame 213457
			{ typeof(CryptAndLairKits), nameof(CryptAndLairKits.KyllikkiSprayOfSnowballs), 0x1311CC8u, 756756u, -73033, 0x2078Du, 80u, 0u, "e9f241840000c35001311cc800000b8c140000000000000000000000000000001b00000002fffee2b70000000a0000c3500002078d000000010000000000303f9100000050000000000000000000000000" }, // Kyllikki's Crypt, frame 221784
			{ typeof(CryptAndLairKits), nameof(CryptAndLairKits.VistrixTalonSweep), 0x12090C2u, 986929u, -30234, 0xA1A5u, 80u, 9200u, "e9f241840000c350012090c200000f0f31000023f000000000000000000000001b00000002ffff89e6000000030000c3500000a1a50000000100000000000342b800000050000000000000000000000000" }, // The Dragon's Lair, frame 310111
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.YaremkaPowerSmash), 0x131AC0Fu, 611762u, -166902, 0x1D618u, 80u, 0u, "e9f241840000c3500131ac0f00000955b20000000000000000000000000000001b00000002fffd740a000000030000c3500001d6180000000100000000003e4eae00000050000000000000000000000000" }, // Black Ring Citadel Wing 1, frame 576802
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.DemonLordChathaPowerSmash), 0x130C687u, 1398200u, -98412, 0x73855u, 80u, 0u, "e9f241840000c3500130c68700001555b80000000000000000000000000000001b00000002fffe7f94000000030000c350000738550000000100000000003b18aa00000050000000000000000000000000" }, // Black Ring Citadel Wing 2, frame 664553
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.SuccubusFrostwind), 0x12E32F7u, 1397084u, -30608, 0x70FB3u, 80u, 0u, "e9f241840000c350012e32f7000015515c0000000000000000000000000000001b00000002ffff88700000000a0000c35000070fb30000000100000000000d554800000050000000000000000000000000" }, // Black Ring Citadel Wing 2, frame 448710
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.AthyrBastTouchOfFiftyWinters), 0x130C687u, 1298529u, -166697, 0x1FECEu, 80u, 0u, "e9f241840000c3500130c687000013d0610000000000000000000000000000001b00000002fffd74d70000000a0000c3500001fece0000000100000000000c685300000050000000000000000000000000" }, // Black Ring Citadel, frame 111015
			{ typeof(StrongholdKits), nameof(StrongholdKits.HathorKaPestilentBolt), 0x1297865u, 1772101u, -147243, 0x1C3B8u, 80u, 0u, "e9f241840000c3500129786500001b0a450000000000000000000000000000001b00000002fffdc0d5000000080000c3500001c3b8000000010000000000402c4f00000050000000000000000000000000" }, // Thoth-Amon's Stronghold, frame 460654
			{ typeof(StrongholdKits), nameof(StrongholdKits.HathorKaVirulentSpark), 0x12F44F6u, 907713u, -105039, 0x1C3B8u, 80u, 0u, "e9f241840000c350012f44f600000dd9c10000000000000000000000000000001b00000002fffe65b1000000080000c3500001c3b800000001000000000041665400000050000000000000000000000000" }, // Thoth-Amon's Stronghold, frame 465032
			{ typeof(StrongholdKits), nameof(StrongholdKits.DaimoneStagger), 0x125E71Cu, 1369550u, -115412, 0x1DECEu, 80u, 0u, "e9f241840000c3500125e71c000014e5ce0000000000000000000000000000001b00000002fffe3d2c000000010000c3500001dece00000001000000000041024200000050000000000000000000000000" }, // Thoth-Amon's Stronghold, frame 202318
			{ typeof(StrongholdKits), nameof(StrongholdKits.FavoredHalo), 0x210EA9Eu, 1623508u, -181614, 0x36E0Bu, 80u, 0u, "e9f241840000c3500210ea9e000018c5d40000000000000000000000000000001b00000002fffd3a92000000060000c35000036e0b00000001000000000041210900000050000000000000000000000000" }, // Thoth-Amon's Stronghold: Upper Floor, frame 302558
			{ typeof(StrongholdKits), nameof(StrongholdKits.FavoredSmite), 0x3B197B1u, 1496812u, -77539, 0x36E0Bu, 80u, 0u, "e9f241840000c35003b197b1000016d6ec0000000000000000000000000000001b00000002fffed11d000000060000c35000036e0b0000000100000000004065ae00000050000000000000000000000000" }, // Thoth-Amon's Stronghold: Upper Floor, frame 303048
			{ typeof(StrongholdKits), nameof(StrongholdKits.ThothAmonSacrilege), 0x105B4DFu, 740195u, -362214, 0x3BD84u, 80u, 0u, "e9f241840000c3500105b4df00000b4b630000000000000000000000000000001b00000002fffa791a000000060000c3500003bd8400000001000000000040d8f500000050000000000000000000000000" }, // Thoth-Amon's Stronghold: Upper Floor, frame 331783
			{ typeof(StrongholdKits), nameof(StrongholdKits.ThothAmonShadowSurge2), 0x1314664u, 1049873u, -146582, 0x36E0Du, 80u, 0u, "e9f241840000c3500131466400001005110000000000000000000000000000001b00000002fffdc36a000000070000c35000036e0d0000000100000000004164b700000050000000000000000000000000" }, // Thoth-Amon's Stronghold: Upper Floor, frame 515662
			{ typeof(JadeCitadelKits), nameof(JadeCitadelKits.YiQinVolley), 0x130C687u, 1146462u, -287030, 0xD7E2u, 80u, 0u, "e9f241840000c3500130c6870000117e5e0000000000000000000000000000001b00000002fffb9eca000000020000c3500000d7e200000001000000000042cbc700000050000000000000000000000000" }, // The Jade Citadel Courtyard, frame 132489
			{ typeof(FirstSealKits), nameof(FirstSealKits.WhispererChargeOrbs), 0x10D80B5u, 1389249u, -314343, 0x4EF6Au, 80u, 0u, "e9f241840000c350010d80b500001532c10000000000000000000000000000001b00000002fffb3419000000000000c3500004ef6a0000000100000000004d151f00000050000000000000000000000000" }, // The First Seal, frame 120427
			{ typeof(FirstSealKits), nameof(FirstSealKits.SerpentManMindFlayerSerpentsFury), 0x13121F9u, 1079308u, -98495, 0x4F838u, 80u, 9200u, "e9f241840000c350013121f9000010780c000023f000000000000000000000001b00000002fffe7f41000000080000c3500004f8380000000100000000004bdc7500000050000000000000000000000000" }, // The First Seal, frame 124417
			{ typeof(FirstSealKits), nameof(FirstSealKits.SerpentManMindFlayerMindFlay), 0x13121F9u, 1471740u, -46404, 0x4F8D5u, 80u, 0u, "e9f241840000c350013121f900001674fc0000000000000000000000000000001b00000002ffff4abc000000050000c3500004f8d50000000100000000004c206b00000050000000000000000000000000" }, // The First Seal, frame 147603
			{ typeof(IronTowerAndOutdoorKits), nameof(IronTowerAndOutdoorKits.BlackRingArchMageStingOfSet), 0x131B54Fu, 262789u, -10004, 0xA317u, 35u, 0u, "e9f241840000c3500131b54f00000402850000000000000000000000000000001b00000002ffffd8ec000000080000c3500000a3170000000100000000004915a100000023000000000000000000000000" }, // Blessed Caves, frame 118400
			{ typeof(StrongholdKits), nameof(StrongholdKits.ThothAmonLaterSacrilege), 0x105B4DFu, 740195u, -362214, 0x3BD84u, 80u, 0u, "e9f241840000c3500105b4df00000b4b630000000000000000000000000000001b00000002fffa791a000000060000c3500003bd8400000001000000000040d8f500000050000000000000000000000000" }, // Thoth-Amon's Stronghold: Upper Floor, frame 331783
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.LeviathusDemonicCurrent), 0x3AA7681u, 459156u, -460825, 0x21E45u, 80u, 9200u, "e9f241840000c35003aa76810000070194000023f000000000000000000000001b00000002fff8f7e7000000050000c35000021e450000000100000000000d550400000050000000000000000000000000" }, // Black Ring Citadel, frame 268008
			{ typeof(BlackRingCitadelKits), nameof(BlackRingCitadelKits.LeviathusFlameTorrent), 0x210EA9Eu, 1002831u, -668370, 0x21E45u, 80u, 0u, "e9f241840000c3500210ea9e00000f4d4f0000000000000000000000000000001b00000002fff5cd2e000000040000c35000021e450000000100000000003c7c0000000050000000000000000000000000" }, // Black Ring Citadel, frame 299079
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicMedjianFrostVoid), 0x1269CFCu, 922465u, -154756, 0x4F8D1u, 85u, 9200u, "e9f241840000c35001269cfc00000e1361000023f000000000000000000000001b00000002fffda37c0000000a0000c3500004f8d10000000100000000004091fc00000055000000000000000000000000" }, // Caravan Raider's Hideout, frame 255657
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicMedjianAbyssalFrostBolt), 0x1269CFCu, 1277042u, -231659, 0x4F8D1u, 85u, 9200u, "e9f241840000c35001269cfc0000137c72000023f000000000000000000000001b00000002fffc77150000000a0000c3500004f8d1000000010000000000411a1800000055000000000000000000000000" }, // Caravan Raider's Hideout, frame 244547
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.EpicVralBleedingWounds), 0xF7B913Bu, 779336u, -38696, 0x4F8D3u, 85u, 9200u, "e9f241840000c3500f7b913b00000be448000023f000000000000000000000001b00000002ffff68d8000000010000c3500004f8d3000000010000000000498fb500000055000000000000000000000000" }, // Caravan Raider's Hideout, frame 318802
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.DemigodHellBarbs), 0x131B963u, 0u, -389079, 0x51EB0u, 85u, 0u, "e9f241840000c3500131b96300000000000000000000000000000000050000001b00000002fffa1029000000010000c35000051eb00000000100000000004b3bda00000055000000000000000000000000" }, // Caravan Raider's Hideout, frame 399782
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ArcherPrinceFlailingSlash), 0x1269CFCu, 1311524u, -67858, 0xABC6u, 85u, 9200u, "e9f241840000c35001269cfc0000140324000023f000000000000000000000001b00000002fffef6ee000000010000c3500000abc600000001000000000041040100000055000000000000000000000000" }, // The Scorpion Cave, frame 549884
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ArcherPrinceRancidVolley), 0xF7B913Bu, 731910u, -53672, 0xABC6u, 85u, 9200u, "e9f241840000c3500f7b913b00000b2b06000023f000000000000000000000001b00000002ffff2e58000000020000c3500000abc60000000100000000004a1dbc00000055000000000000000000000000" }, // The Scorpion Cave, frame 550335
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ArcherPrinceBowShot), 0x1269CFCu, 1275616u, -67858, 0xABC6u, 85u, 9200u, "e9f241840000c35001269cfc00001376e0000023f000000000000000000000001b00000002fffef6ee000000020000c3500000abc60000000100000000004a1dd600000055000000000000000000000000" }, // The Scorpion Cave, frame 549960
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ZealotStingOfSet), 0x1269CFCu, 1221675u, -157707, 0xABC8u, 85u, 9200u, "e9f241840000c35001269cfc000012a42b000023f000000000000000000000001b00000002fffd97f5000000080000c3500000abc80000000100000000004915a100000055000000000000000000000000" }, // The Scorpion Cave, frame 584138
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.AbominationDreadClaw), 0x1269CFCu, 1215202u, -164180, 0xBCDAu, 85u, 9200u, "e9f241840000c35001269cfc0000128ae2000023f000000000000000000000001b00000002fffd7eac000000030000c3500000bcda0000000100000000004b2bd900000055000000000000000000000000" }, // The Scorpion Cave, frame 595673
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ConstantiusTouchOfTheGrave), 0x1269CFCu, 1112228u, -267154, 0xABC7u, 85u, 9200u, "e9f241840000c35001269cfc000010f8a4000023f000000000000000000000001b00000002fffbec6e0000000a0000c3500000abc700000001000000000040b1ad00000055000000000000000000000000" }, // The Scorpion Cave, frame 627536
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ConstantiusSecondTouch), 0x1269CFCu, 1112228u, -267154, 0xABC7u, 85u, 9200u, "e9f241840000c35001269cfc000010f8a4000023f000000000000000000000001b00000002fffbec6e0000000a0000c3500000abc700000001000000000040b1ad00000055000000000000000000000000" }, // The Scorpion Cave, frame 627536
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ShahRelentlessVenom), 0x1269CFCu, 1257014u, -115980, 0xABC5u, 85u, 9200u, "e9f241840000c35001269cfc0000132e36000023f000000000000000000000001b00000002fffe3af4000000080000c3500000abc50000000100000000004a1d2e00000055000000000000000000000000" }, // The Scorpion Cave, frame 528712
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.ShahGiantClawCrush), 0x1269CFCu, 1007192u, -260502, 0xABC5u, 85u, 9200u, "e9f241840000c35001269cfc00000f5e58000023f000000000000000000000001b00000002fffc066a000000030000c3500000abc500000001000000000041044700000055000000000000000000000000" }, // The Scorpion Cave, frame 528870
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.TyrantGiantClawCrush), 0x1269CFCu, 1118880u, -260502, 0xC329u, 85u, 9200u, "e9f241840000c35001269cfc00001112a0000023f000000000000000000000001b00000002fffc066a000000030000c3500000c32900000001000000000041044700000055000000000000000000000000" }, // The Scorpion Cave, frame 621547
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.SpiritUnholyLightning), 0x1269CFCu, 1163904u, -277814, 0x31ABEu, 85u, 9200u, "e9f241840000c35001269cfc000011c280000023f000000000000000000000001b00000002fffbc2ca000000050000c35000031abe0000000100000000004a6e1400000055000000000000000000000000" }, // Halls of Eternal Frost, frame 682702
			{ typeof(EpicDungeonKits), nameof(EpicDungeonKits.LaterSpiritUnholyLightning), 0xF7B913Bu, 252530u, -390975, 0x31A64u, 85u, 9200u, "e9f241840000c3500f7b913b000003da72000023f000000000000000000000001b00000002fffa08c1000000050000c35000031a640000000100000000004a6e1400000055000000000000000000000000" }, // Halls of Eternal Frost, frame 666577
			{ typeof(NamedBossKits), nameof(NamedBossKits.GvaelLegShot), 0x131B54Fu, 218465u, -5275, 0x18D16u, 30u, 0u, "e9f241840000c3500131b54f00000355610000000000000000000000000000001b00000002ffffeb65000000020000c35000018d160000000100000000003de56a0000001e000000000000000000000000" }, // Conall's Valley, frame 72870
			{ typeof(NamedBossKits), nameof(NamedBossKits.VanirShamanLightningStrike), 0xFD7AE7Fu, 480590u, -1, 0x1881Eu, 42u, 2759u, "e9f241840000c3500fd7ae7f000007554e00000ac700000000000000000000001b00000002ffffffff000000050000c3500001881e0000000100000000003025d10000002a000000000000000000000000" }, // Field of the Dead, frame 13929
			{ typeof(NamedBossKits), nameof(NamedBossKits.VanirShamanVitalShock), 0xFD7AE7Fu, 480590u, -1, 0x1881Eu, 42u, 2586u, "e9f241840000c3500fd7ae7f000007554e00000a1a00000000000000000000001b00000002ffffffff000000050000c3500001881e0000000100000000003e00010000002a000000000000000000000000" }, // Field of the Dead, frame 14101
			{ typeof(NamedBossKits), nameof(NamedBossKits.WolfrunnerShockblast), 0xFD7AE7Fu, 480590u, -1, 0x188F1u, 39u, 3546u, "e9f241840000c3500fd7ae7f000007554e00000dda00000000000000000000001b00000002ffffffff000000050000c350000188f100000001000000000030094f00000027000000000000000000000000" }, // Field of the Dead, frame 8418
			{ typeof(NamedBossKits), nameof(NamedBossKits.HighPriestRepenting), 0x131829Cu, 6304u, -681, 0x2E210u, 20u, 1465u, "e9f241840000c3500131829c00000018a0000005b900000000000000000000001b00000002fffffd57000000060000c3500002e2100000000100000000003c4e7600000014000000000000000000000000" }, // City of Tortage End Battle, frame 163152
			{ typeof(NamedBossKits), nameof(NamedBossKits.HongGildongPestilentialBlast), 0xF95036Cu, 740649u, -34001, 0x53956u, 75u, 0u, "e9f241840000c3500f95036c00000b4d290000000000000000000000000000001b00000002ffff7b2f000000070000c350000539560000000100000000003021fc0000004b000000000000000000000000" }, // Kheshatta, frame 273367
			{ typeof(NamedBossKits), nameof(NamedBossKits.HongGildongVitalShock), 0xF95036Cu, 708044u, -33723, 0x53956u, 75u, 0u, "e9f241840000c3500f95036c00000acdcc0000000000000000000000000000001b00000002ffff7c45000000050000c350000539560000000100000000003e00010000004b000000000000000000000000" }, // Kheshatta, frame 273442
			{ typeof(NamedBossKits), nameof(NamedBossKits.HongGildongLightningStrike), 0xF95036Cu, 679084u, -35970, 0x53956u, 75u, 0u, "e9f241840000c3500f95036c00000a5cac0000000000000000000000000000001b00000002ffff737e000000050000c350000539560000000100000000003025d10000004b000000000000000000000000" }, // Kheshatta, frame 273522
		};

		[Theory]
		[MemberData(nameof(CastRecords))]
		public void EveryCast_GoesOutAsRetailSentIt(Type raid, string name, NpcCastPhase phase, uint caster, uint target, uint counter, bool fresh, string expected)
		{
			var cast = Cast(raid, name);

			var bytes = BehaviorControlCenterCodec.Build(BehaviorAnimations.NpcMagicAttack(caster, cast.OnSelf ? caster : target, fresh ? cast.FreshActionId!.Value : cast.ActionId,
				counter, cast.SpellBaseId, cast.ActivationCentiseconds, cast.Lead, phase));

			Assert.Equal(expected, Convert.ToHexStringLower(bytes));
		}

		[Theory]
		[MemberData(nameof(HitRecords))]
		public void EveryHit_GoesOutAsRetailSentIt(Type raid, string name, uint target, uint health, int delta, uint caster, uint level, uint word1, string expected)
		{
			var cast = Cast(raid, name);

			var bytes = StatDamageCodec.Build(StatDamages.CreatureSpell(target, health, delta, cast.School, caster, cast.HitSpellId ?? cast.SpellBaseId, level) with { Word1 = word1 });

			Assert.Equal(expected, Convert.ToHexStringLower(bytes));
		}

		// A creature's hit that empties its target states 5 as the cause of death.
		[Fact]
		public void AKillingHit_GoesOutAsRetailSentIt()
		{
			Assert.Equal("e9f241840000c350012f89ee00000000000000000000000000000000050000001b00000002ff139a4e000000000000c3500001fecc0000000100000000000c67e600000050000000000000000000000000",
				Convert.ToHexStringLower(StatDamageCodec.Build(StatDamages.CreatureSpell(0x12F89EEu, 0u, -15492530, (DamageSchool)0, 0x1FECCu, 813030u, 80u))));
		}

		[Fact]
		public void EveryCast_HasItsBeginAndComplete_AndEveryHitItsRecord()
		{
			var held = CastRecords.Select(r => (r.Data.Item1, r.Data.Item2, r.Data.Item3)).ToHashSet();
			var hits = HitRecords.Select(r => (r.Data.Item1, r.Data.Item2)).ToHashSet();
			var casts = Raids.SelectMany(t => t.GetFields().Where(f => f.FieldType == typeof(CreatureCastAttack)).Select(f => (Raid: t, f.Name))).ToList();

			Assert.NotEmpty(casts);
			Assert.DoesNotContain(casts, c => !held.Contains((c.Raid, c.Name, NpcCastPhase.Begin)) || !held.Contains((c.Raid, c.Name, NpcCastPhase.Complete)));
			Assert.DoesNotContain(casts, c => Cast(c.Raid, c.Name).Damage != 0 && !hits.Contains((c.Raid, c.Name)));
			Assert.DoesNotContain(casts, c => !CreatureKits.AllCasts.Contains(Cast(c.Raid, c.Name)));
		}

		public static TheoryData<uint> Bosses => [.. Raids.SelectMany(Kits).Select(k => k.Key)];

		// A fight against each boss, at full health and then at 1%: every cast of every set of its kit begins, none before
		// its time or above its health, and none more often than retail's count.
		[Theory]
		[MemberData(nameof(Bosses))]
		public void EveryBoss_CastsItsWholeKit_AndNothingEarly(uint template)
		{
			var (world, boss) = Fight(template);
			var kit = CreatureKits.For(template)!;
			const double low = 200;
			var begun = Begins(world, boss, 320, t => t > low ? 1 : 100);

			for (var phase = 0; phase <= kit.Phases.Count; phase++)
			{
				var opens = phase == 0 ? 0 : kit.Phases[phase - 1].BelowHealthPercent == null ? kit.Phases[phase - 1].AtSeconds : low;
				Assert.All(kit.CastsIn(phase), cast =>
				{
					// A set the drop to 1% passes over within one tick is not played; its casts have their own tests.
					if (opens > 0 && phase < kit.Phases.Count)
						return;

					var times = begun.Where(b => b.Spell == cast.SpellBaseId && b.At > opens).Select(b => b.At).ToList();
					Assert.True(times.Count > 0, $"{cast.SpellBaseId} never begins");
					// Casts of one spell are one series on the wire: its first begin is the earliest of theirs.
					var first = kit.CastsIn(phase).Where(c => c.SpellBaseId == cast.SpellBaseId).Min(c => c.FirstSeconds);
					var after = cast.HealthGate(0) == null ? opens : low;
					Assert.True(phase > 0 && kit.CastsIn(phase - 1).Contains(cast) || times[0] >= after + first, $"{cast.SpellBaseId} begins at {times[0]}");
					if (cast.MaxCasts is { } most)
						Assert.True(times.Count <= most, $"{cast.SpellBaseId} begins {times.Count} times");
				});
			}
		}

		// Leviathus's pair comes at each of its three thresholds and never between them, Drained Soul first.
		[Fact]
		public void Leviathus_DrainsAndBurns_AtHalfAQuarterAndATenth()
		{
			var (world, boss) = Fight(11191);
			double[] health = [100, 50.5, 49, 30, 24, 15, 9, 1];
			var begun = Begins(world, boss, 160, t => health[Math.Min((int)(t / 20), 7)])
				.Where(b => b.Spell is 3963901 or 3963904).ToList();

			Assert.Equal([3963901u, 3963904u, 3963901u, 3963904u, 3963901u, 3963904u], begun.Select(b => b.Spell));
			Assert.Equal([2, 2, 4, 4, 6, 6], begun.Select(b => (int)(b.At / 20)));
			Assert.All(begun, b => Assert.InRange(b.At % 20, 0, 3));
		}

		// Demonic Current goes out at every living player at once, each on a counter of its own, 8.3 s after each Shield.
		[Fact]
		public void Leviathus_SendsDemonicCurrent_AtEveryLivingPlayer()
		{
			var (world, boss) = Fight(11191);
			var zone = world.ZoneForEntity(boss);
			zone.Add(new WorldEntity(3, 3032, true, "P3", null!) { Position = new Vector3(60f, 0, 0), Vitals = EntityVitals.FromMax(1000, 0, 1000) });
			zone.Add(new WorldEntity(4, 3032, true, "P4", null!) { Position = new Vector3(5f, 0, 0), Vitals = EntityVitals.FromMax(1000, 0, 1000) });
			zone.Add(new WorldEntity(5, 3032, true, "P5", null!) { Position = new Vector3(140f, 0, 0), Vitals = EntityVitals.FromMax(1000, 0, 1000) });
			zone.TryGet(4, out var dead);
			dead!.Vitals!.Health = 0;

			var shield = 0.0;
			var salvos = new List<double>();
			for (var t = 0.25; t <= 110; t += 0.25)
			{
				var effects = world.Tick(0.25).Where(e => e.Entity == boss).ToList();
				if (effects.Any(e => e.Type == WorldTickEffectType.NpcCastAttackBegin && boss.CastInFlight!.Cast == BlackRingCitadelKits.LeviathusShieldOfTheVoid))
					shield = t;

				var struck = effects.Where(e => e.Type == WorldTickEffectType.NpcInstantCast).Select(e => e.Target!.Handle).ToList();
				if (struck.Count == 0)
					continue;

				Assert.Equal([2u, 3u], struck.Order());
				Assert.Equal(struck, boss.InstantCasts.Select(c => c.TargetHandle));
				Assert.Equal(2, boss.InstantCasts.Select(c => c.Counter).Distinct().Count());
				boss.InstantCasts.Clear();
				salvos.Add(t - shield);
			}

			Assert.True(salvos.Count >= 2, $"{salvos.Count} salvos");
			Assert.All(salvos, s => Assert.InRange(s, 8.3, 9.3));
		}

		[Fact]
		public void AthyrBast_Freezes_FromNinetyFivePercent()
		{
			var (world, boss) = Fight(8219);
			var begun = Begins(world, boss, 120, t => t <= 60 ? 95.5 : 94.5).Where(b => b.Spell == 813137).Select(b => b.At).ToList();

			Assert.InRange(begun[0], 60, 62);
			Assert.InRange(begun[1] - begun[0], 15.7, 17);
		}

		// Grim Bane follows Arbanus's health line by 6.9 s, however long the fight took to get there.
		[Theory]
		[InlineData(40)]
		[InlineData(150)]
		public void Arbanus_CastsGrimBane_AfterHisHealthLine(double reached)
		{
			var (world, boss) = Fight(17206);
			var begun = Begins(world, boss, reached + 60, t => t <= reached ? 60 : 49).Where(b => b.Spell == 4189297).ToList();

			// Blood Draw's 7.5 s cast can hold it up.
			Assert.InRange(Assert.Single(begun).At - reached, 6.9, 15);
		}

		// The Hollow Knight's round: a Target, a Demolish, and after every fifth Demolish a Shatter before the next Target.
		[Fact]
		public void TheHollowKnight_ShattersAfterEveryFifthDemolish()
		{
			var (world, boss) = Fight(17784);
			var begun = Begins(world, boss, 60, _ => 100).Where(b => b.Spell is 4701577 or 4229165 or 4229292).ToList();

			Assert.InRange(begun[0].At, 3.0, 3.5);
			for (var i = 0; i < begun.Count; i++)
			{
				var place = i % 11;
				Assert.Equal(place == 10 ? 4229292u : place % 2 == 0 ? 4701577u : 4229165u, begun[i].Spell);
				if (i > 0 && place != 1 && place % 2 == 0)
					Assert.InRange(begun[i].At - begun[i - 1].At, place == 0 ? 4.0 : 1.5, place == 0 ? 4.5 : 2.0);
			}

			Assert.True(begun.Count > 22, $"{begun.Count} casts");
		}

		// He walks up to a target out of his reach before he strikes, and does not strike short of it.
		[Fact]
		public void TheHollowKnight_WalksToHisTarget_BeforeDemolish()
		{
			var (world, boss) = Fight(17784);
			world.ZoneForEntity(boss).TryGet(2, out var player);
			player!.Position = new Vector3(30f, 0, 0);
			for (var t = 0.25; t <= 60; t += 0.25)
			{
				if (!world.Tick(0.25).Any(e => e.Type == WorldTickEffectType.NpcCastAttackBegin && boss.CastInFlight!.Cast == StrongholdKits.HollowKnightDemolish))
					continue;

				Assert.InRange(WorldState.HorizontalDistance(boss.Position, player.Position), 0, 5);
				return;
			}

			Assert.Fail("he never strikes");
		}

		// Thoth-Amon's three sets: his attacks to 74.9%, Acheron to 61.0%, then the clock King Conan's arrival starts.
		[Fact]
		public void ThothAmon_ChangesHisCasts_WithHisHealth()
		{
			var (world, boss) = Fight(8181);
			var begun = Begins(world, boss, 400, t => t <= 90 ? 90 : t <= 250 ? 70 : 60);
			List<double> Of(uint spell, double from, double to) => begun.Where(b => b.Spell == spell && b.At > from && b.At <= to).Select(b => b.At - from).ToList();

			uint[] attacks = [4285939, 4281278, 4249845]; // Set, Ethereal Lash, Sacrilege
			Assert.All(attacks, s => Assert.NotEmpty(Of(s, 0, 90)));
			Assert.All(attacks, s => Assert.Empty(Of(s, 90.25, 250)));
			Assert.All(attacks, s => Assert.NotEmpty(Of(s, 250, 400)));

			Assert.Equal([4248134u, 4259407u, 4249140u], begun.Where(b => b.At > 90.25 && b.At <= 100).Select(b => b.Spell));
			Assert.DoesNotContain(begun, b => b.Spell is 4248134 or 4259407 or 4249140 && (b.At <= 90 || b.At > 250.25));

			Assert.InRange(Of(4307478, 250, 400)[0], 11.0, 12.0); // Precognition of Doom
			Assert.InRange(Of(4285905, 250, 400)[0], 14.0, 15.0); // Shadow Surge
			Assert.InRange(Of(4285618, 250, 400)[0], 19.0, 20.5); // Shadow Surge, the hit
			Assert.InRange(Of(4285939, 250, 400)[0], 19.1, 20.5); // Set
			Assert.InRange(Of(4281278, 250, 400)[0], 24.1, 26.0); // Ethereal Lash
			Assert.InRange(Of(4249845, 250, 400)[0], 26.1, 28.0); // Sacrilege
		}

		[Fact]
		public void EtherealLash_ComesAsSetCompletes_ThenTwiceMore()
		{
			var (world, boss) = Fight(8181);
			var begun = Begins(world, boss, 100, _ => 100);
			var sets = begun.Where(b => b.Spell == 4285939).Select(b => b.At).ToList();
			var lashes = begun.Where(b => b.Spell == 4281278).Select(b => b.At).ToList();

			Assert.InRange(sets.Count, 2, 3);
			var offsets = lashes.Where(l => l > sets[0] && l < sets[1]).Select(l => l - sets[0]).ToList();
			Assert.Equal(3, offsets.Count);
			Assert.InRange(offsets[0], 5.0, 5.75);
			Assert.InRange(offsets[1], 19.1, 21.5);
			Assert.InRange(offsets[2], 33.2, 37.5);
		}

		// Who a boss's health brings in, once, at its health and after its delay.
		[Theory]
		[InlineData(10168u, 0, 10169u, 50.1, 0.0)] // Kharon: Ixion
		[InlineData(8181u, 0, 17679u, 61.0, 0.0)] // Thoth-Amon: King Conan
		[InlineData(8181u, 1, 17675u, 61.0, 7.0)] // Thoth-Amon: the Slave of the Ring
		public void AHealthSpawn_ComesOnce_AtItsHealth(uint template, int index, uint arrival, double percent, double delay)
		{
			var (world, boss) = Fight(template);
			Assert.Equal(arrival, CreatureKits.For(template)!.Script!.HealthSpawns[index].TemplateId);
			Assert.Contains(arrival, CreatureKits.SummonedTemplateIds);
			var step = new BossStep.HealthSpawn(index);

			for (var t = 0.25; t <= 10; t += 0.25)
			{
				boss.Vitals!.Health = (uint)(boss.Vitals.MaxHealth * (percent + 0.5) / 100);
				world.Tick(0.25);
			}

			Assert.DoesNotContain(step, boss.BossSteps);
			var came = new List<double>();
			for (var t = 0.0; t <= 30; t += 0.25)
			{
				boss.BossSteps.Clear();
				boss.Vitals!.Health = (uint)(boss.Vitals.MaxHealth * (percent - 0.5) / 100);
				world.Tick(0.25);
				came.AddRange(boss.BossSteps.Where(s => s == step).Select(_ => t));
			}

			Assert.Equal([delay], came);
		}

		[Fact]
		public void Daimone_GreetsIxion()
		{
			Assert.Equal(new BossHerald(10167, 1), Assert.Single(CreatureKits.For(10168)!.Script!.HealthSpawns).Herald);
		}

		[Fact]
		public void Ixion_SpeaksAfterHeArrives()
		{
			var (world, boss) = Fight(10169);
			var spoken = new List<double>();
			for (var t = 0.0; t <= 20; t += 0.25)
			{
				boss.BossSteps.Clear();
				world.Tick(0.25);
				spoken.AddRange(boss.BossSteps.Where(s => s == new BossStep.Speak(3)).Select(_ => t));
			}

			Assert.InRange(Assert.Single(spoken), 4.2, 4.6);
		}

		// The spawn a step carries out, on the shipped game data: where it stands, whose side it is on, whom it fights, and
		// that a wipe takes it away. King Conan comes as no one's enemy; the Slave of the Ring and Ixion come to fight.
		[Theory]
		[InlineData(10168u, 0, 10169u, true)]
		[InlineData(8181u, 0, 17679u, false)]
		[InlineData(8181u, 1, 17675u, true)]
		public async Task AHealthSpawn_StandsWhereRetailPutIt_UntilAWipe(uint template, int index, uint arrival, bool hostile)
		{
			RaidSeed.Require(arrival);
			var (encounters, zone, boss, player) = Room(template);
			var spawn = CreatureKits.For(template)!.Script!.HealthSpawns[index];

			await encounters.RunBossStep(boss, new BossStep.HealthSpawn(index));

			var came = Assert.Single(zone.Entities, e => e.NpcTemplateId == arrival);
			Assert.Equal(spawn.Position, came.Position);
			Assert.Equal(hostile, came.Hostile);
			Assert.Equal(hostile ? player.Handle : null, came.LastAttackerHandle);
			Assert.True(came.Vitals!.Health > 1000);

			await encounters.RunBossStep(boss, new BossStep.Reset());
			Assert.DoesNotContain(zone.Entities, e => e.NpcTemplateId == arrival);
		}

		// Daimone's greeting goes out as he arrives if she is alive in the room, and nobody speaks it for her if not.
		[Theory]
		[InlineData(true, 1)]
		[InlineData(false, 0)]
		public async Task IxionsArrival_IsGreeted_OnlyByALivingDaimone(bool alive, int lines)
		{
			RaidSeed.Require(10169);
			var (encounters, zone, kharon, player) = Room(10168);
			var daimone = WorldEntity.ForNpc(900, 3032, Vector3.Zero, Quaternion.Identity, "Daimone", EntityVitals.FromMax(1000, 0, 1000), 10167);
			if (!alive)
				daimone.Vitals!.Health = 0;
			zone.Add(daimone);

			await encounters.RunBossStep(kharon, new BossStep.HealthSpawn(0));

			Assert.Equal(lines, ((RecordingNetworkClient)player.Client!).Sent.Count);
		}

		// A cast at every player sends each one's begin and complete on that player's own counter, and takes the hit off that
		// player alone.
		[Fact]
		public async Task DemonicCurrent_StrikesEachPlayerForItself()
		{
			var parts = TestWorld.Build();
			var combat = new NpcCombatService(parts.BuffTicks, NullLogger.Instance);
			var output = new RecordingWorldOutbound();
			combat.BindOutbound(output);
			var boss = WorldEntity.ForNpc(1, 3032, Vector3.Zero, Quaternion.Identity, "Leviathus", EntityVitals.FromMax(1000, 0, 1000), 11191);
			var first = Raider(2);
			var second = Raider(3);
			first.Knowledge.Known.Add(1);
			second.Knowledge.Known.Add(1);

			await combat.CastAtOnce(boss, first, new PendingCast(2, 17, BlackRingCitadelKits.LeviathusDemonicCurrent), [first, second]);
			Assert.Equal(100_000u - 4703u, first.Vitals!.Health);
			Assert.Equal(100_000u, second.Vitals!.Health);
			await combat.CastAtOnce(boss, second, new PendingCast(3, 18, BlackRingCitadelKits.LeviathusDemonicCurrent), [first, second]);
			Assert.Equal(100_000u - 4703u, second.Vitals!.Health);

			// Each record goes to both players, who have the boss streamed.
			(uint, uint, uint, uint, NpcCastPhase) Sent(uint target, uint counter, NpcCastPhase phase) => (1u, target, 873732u, counter, phase);
			Assert.Equal([Sent(2, 17, NpcCastPhase.Begin), Sent(2, 17, NpcCastPhase.Complete), Sent(3, 18, NpcCastPhase.Begin), Sent(3, 18, NpcCastPhase.Complete)],
				output.CastAttacks.Distinct());
			Assert.Equal(8, output.CastAttacks.Count);
		}

		// A boss in a zone with one player it is fighting, and the service that carries out its steps on the shipped data.
		private static (EncounterService Encounters, Zone Zone, WorldEntity Boss, WorldEntity Player) Room(uint template)
		{
			var database = new DatabaseRepository(new TestDb.ContextFactory(TestDb.ReadOnly(TestDb.GameDatabase)));
			var sim = TestWorld.Simulation(database);
			var zone = sim.World.ZoneFor(3032);
			var boss = WorldEntity.ForNpc(1, 3032, Vector3.Zero, Quaternion.Identity, "Boss", EntityVitals.FromMax(1000, 0, 1000), template);
			var player = Raider(2);
			zone.Add(boss);
			zone.Add(player);
			boss.AggroTarget = player;
			return (new EncounterService(sim, database, new RuntimeHandleAllocator(), new ComboService(database, NullLogger.Instance), _ => Task.CompletedTask, NullLogger.Instance), zone, boss, player);
		}

		private static WorldEntity Raider(uint handle)
		{
			return new WorldEntity(handle, 3032, true, $"P{handle}", new RecordingNetworkClient(handle))
			{
				Position = new Vector3(2f, 0, 0),
				Vitals = EntityVitals.FromMax(100_000, 0, 100_000)
			};
		}

		// Every cast the boss begins over a fight, in order, with its health held at what the caller says for each moment.
		private static List<(double At, uint Spell)> Begins(WorldState world, WorldEntity boss, double seconds, Func<double, double> healthPercent)
		{
			var begun = new List<(double At, uint Spell)>();
			for (var t = 0.25; t <= seconds; t += 0.25)
			{
				boss.Vitals!.Health = (uint)(boss.Vitals.MaxHealth * healthPercent(t) / 100);
				foreach (var effect in world.Tick(0.25).Where(e => e.Entity == boss))
				{
					if (effect.Type == WorldTickEffectType.NpcCastAttackBegin)
						begun.Add((t, boss.CastInFlight!.Cast.SpellBaseId));
					else if (effect.Type == WorldTickEffectType.NpcInstantCast)
						begun.Add((t, boss.InstantCasts.Dequeue().Cast.SpellBaseId));
				}
			}

			return begun;
		}

		[Theory]
		[InlineData(18114u, 10165u, 49.2)] // Master Gyas
		[InlineData(8218u, 11182u, 59.8)] // Chatha Commander of Demons
		public void ABossWithASecondForm_ChangesOnce_AtItsHealth(uint first, uint second, double percent)
		{
			var (world, boss) = Fight(first);
			Assert.Equal(second, CreatureKits.For(first)!.Script!.NextForm!.TemplateId);
			Assert.Contains(second, CreatureKits.SummonedTemplateIds);

			world.Tick(0.25);
			boss.Vitals!.Health = (uint)(boss.Vitals.MaxHealth * (percent + 0.5) / 100);
			world.Tick(0.25);
			Assert.DoesNotContain(new BossStep.NextForm(), boss.BossSteps);

			boss.Vitals.Health = (uint)(boss.Vitals.MaxHealth * (percent - 0.5) / 100);
			world.Tick(0.25);
			world.Tick(0.25);
			Assert.Single(boss.BossSteps, new BossStep.NextForm());
		}

		// A wipe on the second form, on the shipped game data: that form goes and the first stands on its spot as it did before
		// the pull, able to change again. This server's own choice: no capture shows a wipe on a second form.
		[Theory]
		[InlineData(18114u, 10165u)] // Master Gyas
		[InlineData(8218u, 11182u)] // Chatha Commander of Demons
		public async Task AWipeOnTheSecondForm_StandsTheFirstBackUp(uint first, uint second)
		{
			RaidSeed.Require(second);
			var (encounters, zone, boss, player) = Room(first);
			boss.Vitals!.Health = 490;
			boss.Position = new Vector3(5f, 0, 5f);
			boss.InCombat = true;
			boss.BossFight = new BossFight { FormChanged = true };
			boss.LastAttackerHandle = player.Handle;
			boss.CastsMade[boss.Kit!.Casts[0]] = 1;

			await encounters.RunBossStep(boss, new BossStep.NextForm());
			var form = Assert.Single(zone.Entities, e => !e.IsPlayer);
			Assert.Equal(second, form.NpcTemplateId);

			await encounters.RunBossStep(form, new BossStep.Reset());

			Assert.Same(boss, Assert.Single(zone.Entities, e => !e.IsPlayer));
			Assert.Equal((boss.Vitals.MaxHealth, Vector3.Zero), (boss.Vitals.Health, boss.Position));
			Assert.False(boss.InCombat);
			Assert.Null(boss.BossFight);
			Assert.Null(boss.AggroTarget);
			Assert.Null(boss.LastAttackerHandle);
			Assert.Empty(boss.CastsMade);

			await encounters.RunBossStep(boss, new BossStep.NextForm());
			Assert.Equal(second, Assert.Single(zone.Entities, e => !e.IsPlayer).NpcTemplateId);
		}

		// The raid is gone in the very tick the boss changes: its own reset runs after the change and still finds the new form.
		[Fact]
		public async Task AWipeInTheTickOfTheChange_StandsTheFirstBackUpToo()
		{
			RaidSeed.Require(10165);
			var (encounters, zone, boss, _) = Room(18114);

			await encounters.RunBossStep(boss, new BossStep.NextForm());
			await encounters.RunBossStep(boss, new BossStep.Reset());

			Assert.Same(boss, Assert.Single(zone.Entities, e => !e.IsPlayer));
		}

		// The kill is not a wipe: nobody comes back.
		[Fact]
		public async Task TheSecondFormsDeath_BringsNoFirstFormBack()
		{
			RaidSeed.Require(10165);
			var (encounters, zone, boss, _) = Room(18114);
			await encounters.RunBossStep(boss, new BossStep.NextForm());
			var form = Assert.Single(zone.Entities, e => !e.IsPlayer);

			form.Vitals!.Health = 0;
			await encounters.RunBossStep(form, new BossStep.Died());

			Assert.Same(form, Assert.Single(zone.Entities, e => !e.IsPlayer));
		}

		// The second form's fight ends in a reset when its raid is gone, which is what brings the first back.
		[Theory]
		[InlineData(10165u)]
		[InlineData(11182u)]
		public void ASecondForm_ResetsWhenItsRaidIsGone(uint second)
		{
			var (world, boss) = Fight(second);
			world.Tick(0.25);
			Assert.NotNull(boss.BossFight);
			boss.BossSteps.Clear();

			boss.AggroTarget!.Vitals!.Health = 0;
			for (var i = 0; i < 200 && boss.BossFight != null; i++)
				world.Tick(0.25);

			Assert.Contains(new BossStep.Reset(), boss.BossSteps);
		}

		/// <summary>One record of each boss line: the boss's type, the line, the player it names, the boss's handle, the record.</summary>
		public static TheoryData<uint, byte, uint, uint, string> LineRecords => new()
		{
			{ 8181u, 15, 0x114F50Eu, 224781u, "f508f4c10000c3500114f50e00000007e20000d00c00000000000000040000000000000001000000000000000100000009004143bb0028536f75726365436861723d35303030303a3232343738313b53746f636b7068726173654e723d31350000000000" }, // Thoth-Amon
			{ 8234u, 1, 0x12FA48Au, 101252u, "f508f4c10000c350012fa48a00000007e20000d00c00000000000000040000000000000001000000000000000100000009004143bb0027536f75726365436861723d35303030303a3130313235323b53746f636b7068726173654e723d310000000000" }, // Hathor-Ka
			{ 8234u, 2, 0x12FA48Au, 101252u, "f508f4c10000c350012fa48a00000007e20000d00c00000000000000040000000000000001000000000000000100000009004143bb0027536f75726365436861723d35303030303a3130313235323b53746f636b7068726173654e723d320000000000" }, // Hathor-Ka
			{ 8237u, 2, 0x114F50Eu, 224780u, "f508f4c10000c3500114f50e00000007e20000d00c00000000000000040000000000000001000000000000000100000009004143bb0027536f75726365436861723d35303030303a3232343738303b53746f636b7068726173654e723d320000000000" }, // the Keeper of Artifacts
			{ 10168u, 3, 0x114F50Eu, 106649u, "f508f4c10000c3500114f50e00000007e20000d00c00000000000000040000000000000001000000000000000100000009004143bb0027536f75726365436861723d35303030303a3130363634393b53746f636b7068726173654e723d330000000000" }, // Kharon
			{ 17206u, 1, 0x1314664u, 101253u, "f508f4c10000c3500131466400000007e20000d00c00000000000000040000000000000001000000000000000100000009004143bb0027536f75726365436861723d35303030303a3130313235333b53746f636b7068726173654e723d310000000000" }, // Arbanus
			{ 17206u, 2, 0x1314664u, 101253u, "f508f4c10000c3500131466400000007e20000d00c00000000000000040000000000000001000000000000000100000009004143bb0027536f75726365436861723d35303030303a3130313235333b53746f636b7068726173654e723d320000000000" }, // Arbanus
			{ 17784u, 1, 0x114F50Eu, 224796u, "f508f4c10000c3500114f50e00000007e20000d00c00000000000000040000000000000001000000000000000100000009004143bb0027536f75726365436861723d35303030303a3232343739363b53746f636b7068726173654e723d310000000000" }, // the Hollow Knight
			{ 17784u, 3, 0x114F50Eu, 224796u, "f508f4c10000c3500114f50e00000007e20000d00c00000000000000040000000000000001000000000000000100000009004143bb0027536f75726365436861723d35303030303a3232343739363b53746f636b7068726173654e723d330000000000" }, // the Hollow Knight
			{ 18423u, 9, 0x111F9CBu, 144356u, "f508f4c10000c3500111f9cb00000007e20000d00c00000000000000040000000000000001000000000000000100000009004143bb0027536f75726365436861723d35303030303a3134343335363b53746f636b7068726173654e723d390000000000" }, // General Sheng
			{ 18423u, 11, 0x111F9CBu, 144356u, "f508f4c10000c3500111f9cb00000007e20000d00c00000000000000040000000000000001000000000000000100000009004143bb0028536f75726365436861723d35303030303a3134343335363b53746f636b7068726173654e723d31310000000000" }, // General Sheng
			{ 10167u, 1, 0x114F50Eu, 106648u, "f508f4c10000c3500114f50e00000007e20000d00c00000000000000040000000000000001000000000000000100000009004143bb0027536f75726365436861723d35303030303a3130363634383b53746f636b7068726173654e723d310000000000" }, // Daimone
			{ 10169u, 3, 0x114F50Eu, 106713u, "f508f4c10000c3500114f50e00000007e20000d00c00000000000000040000000000000001000000000000000100000009004143bb0027536f75726365436861723d35303030303a3130363731333b53746f636b7068726173654e723d330000000000" }, // Ixion
			{ 21535u, 1, 0x1319AF7u, 43975u, "f508f4c10000c35001319af700000007e20000d00c00000000000000040000000000000001000000000000000100000009004143bb0033536f75726365436861723d35303030303a34333937353b53746f636b7068726173654e723d313b5573653344566f6963653d300000000000" }, // Constantius
		};

		/// <summary>Retail's answer to each line's text request: the boss's type, the token, the request's thread context, the reply.</summary>
		public static TheoryData<uint, string, uint, string> LineTexts => new()
		{
			{ 8181u, "{stock_115}", 0x008172dau, "008172da00623c72656d6f7465666f726d61742069643d2238313731222063617465676f72793d22353030303022206b65793d226f6b7a6b5a31547a504c34384e34676e4651514722206b6e75626f743d223733372220203e3c2f72656d6f7465666f726d61743e" }, // Thoth-Amon
			{ 8234u, "{stock_48}", 0x0024eea1u, "0024eea1006b3c72656d6f7465666f726d61742069643d2236313338222063617465676f72793d22353030303022206b65793d22684535684b762b454c477942625d74262333393b357854262333363b22206b6e75626f743d22313031322220203e3c2f72656d6f7465666f726d61743e" }, // Hathor-Ka
			{ 8234u, "{stock_49}", 0x002df9fau, "002df9fa00683c72656d6f7465666f726d61742069643d2236313339222063617465676f72793d22353030303022206b65793d22432c7621706f4f2671756f743b2b744f2b65472c395074217722206b6e75626f743d22313031322220203e3c2f72656d6f7465666f726d61743e" }, // Hathor-Ka
			{ 8237u, "{stock_49}", 0x006e9077u, "006e9077006f3c72656d6f7465666f726d61742069643d2236313531222063617465676f72793d22353030303022206b65793d22392e53617221262333393b7226616d703b23395f2c402d69546b262333393b2a22206b6e75626f743d22313031372220203e3c2f72656d6f7465666f726d61743e" }, // the Keeper of Artifacts
			{ 10168u, "{stock_50}", 0x0014a596u, "0014a59600683c72656d6f7465666f726d61742069643d2236313738222063617465676f72793d22353030303022206b65793d222b76775b32716d372a2b5073435a793164726d2671756f743b22206b6e75626f743d22313032372220203e3c2f72656d6f7465666f726d61743e" }, // Kharon
			{ 17206u, "{stock_48}", 0x00336542u, "0033654200673c72656d6f7465666f726d61742069643d2236313437222063617465676f72793d22353030303022206b65793d22664529514b71507a296a6f5149315771365f25262333363b22206b6e75626f743d22313031352220203e3c2f72656d6f7465666f726d61743e" }, // Arbanus
			{ 17206u, "{stock_49}", 0x0035eae9u, "0035eae9006f3c72656d6f7465666f726d61742069643d2236313438222063617465676f72793d22353030303022206b65793d225b262333393b58376c4555262339323b64374b7226616d703b292a622b4f6e4a22206b6e75626f743d22313031352220203e3c2f72656d6f7465666f726d61743e" }, // Arbanus
			{ 17784u, "{stock_48}", 0x00756135u, "00756135006b3c72656d6f7465666f726d61742069643d2236313530222063617465676f72793d22353030303022206b65793d226c5e4177262333393b78456e515d5d47752f262333393b4d6c2f2d2b22206b6e75626f743d22313031372220203e3c2f72656d6f7465666f726d61743e" }, // the Hollow Knight
			{ 17784u, "{stock_50}", 0x007a306au, "007a306a00633c72656d6f7465666f726d61742069643d2236313532222063617465676f72793d22353030303022206b65793d22704c4b5d304862575838455965434c35724c705022206b6e75626f743d22313031372220203e3c2f72656d6f7465666f726d61743e" }, // the Hollow Knight
			{ 18423u, "{stock_59}", 0x0024e992u, "0024e99200673c72656d6f7465666f726d61742069643d2238323632222063617465676f72793d22353030303022206b65793d226d636f595f46262333393b67424b6e59767a5f623648236c22206b6e75626f743d22313537372220203e3c2f72656d6f7465666f726d61743e" }, // General Sheng
			{ 18423u, "{stock_111}", 0x0026503bu, "0026503b006c3c72656d6f7465666f726d61742069643d2238323634222063617465676f72793d22353030303022206b65793d22472d776b2671756f743b6050717567446a2b342a786c262333363b624022206b6e75626f743d22313537372220203e3c2f72656d6f7465666f726d61743e" }, // General Sheng
			{ 10167u, "{stock_48}", 0x0016a57au, "0016a57a006b3c72656d6f7465666f726d61742069643d2236313733222063617465676f72793d22353030303022206b65793d224454555d55774f253626616d703b47362d262333393b687030285e7522206b6e75626f743d22313032362220203e3c2f72656d6f7465666f726d61743e" }, // Daimone
			{ 10169u, "{stock_50}", 0x0016d958u, "0016d95800633c72656d6f7465666f726d61742069643d2236313831222063617465676f72793d22353030303022206b65793d226d635f50602d29397530732159497459212a4f5122206b6e75626f743d22313032382220203e3c2f72656d6f7465666f726d61743e" }, // Ixion
			{ 21535u, "{stock_48}", 0x00a0e5f7u, "00a0e5f700673c72656d6f7465666f726d61742069643d2236313539222063617465676f72793d22353030303022206b65793d226578394839287650324e26616d703b78785556424833454122206b6e75626f743d22313032312220203e3c2f72656d6f7465666f726d61743e" }, // Constantius
		};

		// Every line goes out in its boss's own voice: the raids' records carry no Use3DVoice, where Constantius's and the Chamber's do.
		[Theory]
		[MemberData(nameof(LineRecords))]
		public void EveryLine_GoesOutAsRetailSentIt(uint template, byte line, uint player, uint boss, string expected)
		{
			var script = CreatureKits.For(template)!.Script!;

			Assert.Contains(line, LinesOf(template));
			Assert.Equal(expected, Convert.ToHexStringLower(EncounterService.BossLineRecord(player, boss, line, script.Voice)));
		}

		[Fact]
		public void EveryLineARaidBossSpeaks_HasItsRecordAndItsText()
		{
			var spoken = Raids.SelectMany(Kits).SelectMany(k => LinesOf(k.Key).Select(line => (k.Key, line))).Order().ToList();

			Assert.Equal(spoken, LineRecords.Select(r => (r.Data.Item1, r.Data.Item2)).Order());
			Assert.Equal(spoken.Count, LineTexts.Count);
		}

		// The client asks for the text of each line it plays and waits on the answer.
		[Theory]
		[MemberData(nameof(LineTexts))]
		public async Task EveryLinesText_IsRetailsReply(uint template, string token, uint threadContext, string expected)
		{
			RaidSeed.RequireLines(template);
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestPaths.FaolanDb));
			var phrase = await db.StockPhrases.SingleAsync(p => p.NpcTemplateId == template && p.Key == token, TestContext.Current.CancellationToken);

			var reply = ReceivedStockPhraseTextCodec.Build(new ReceivedStockPhraseText(threadContext, RemoteFormatScreenCodec.Build(RemoteFormatScreens.ForStockPhrase(phrase))));
			Assert.Equal(expected, Convert.ToHexStringLower(reply));
		}

		[Theory]
		[InlineData(17206u, 1, false)]
		[InlineData(8234u, 1, false)]
		[InlineData(8237u, 2, true)]
		[InlineData(17784u, 1, false)]
		[InlineData(8181u, 15, true)]
		[InlineData(18423u, 9, false)]
		public void ThePullLine_IsSpokenOnThePull_AlongWithTheDoorItShuts(uint template, byte line, bool shutsDoor)
		{
			var (world, boss) = Fight(template);

			world.Tick(0.25);

			BossStep[] expected = shutsDoor ? [new BossStep.Speak(line), new BossStep.Pulled()] : [new BossStep.Speak(line)];
			Assert.Equal(expected, boss.BossSteps);
		}

		[Fact]
		public void Kharon_SpeaksTwoAndAHalfSecondsIn()
		{
			var (world, boss) = Fight(10168);
			world.Tick(0.25); // the pull
			for (var t = 0.25; t < 2.5; t += 0.25)
			{
				Assert.Empty(boss.BossSteps);
				world.Tick(0.25);
			}

			world.Tick(0.25);
			Assert.Equal([new BossStep.Speak(3)], boss.BossSteps);
		}

		[Theory]
		[InlineData(17206u, 2, 49.6)] // Arbanus
		[InlineData(17784u, 3, 10.1)] // the Hollow Knight
		public void AHealthLine_IsSpokenOnce_AtItsHealth(uint template, byte line, double percent)
		{
			var (world, boss) = Fight(template);
			world.Tick(0.25);
			boss.BossSteps.Clear();

			boss.Vitals!.Health = (uint)(boss.Vitals.MaxHealth * (percent + 0.5) / 100);
			world.Tick(0.25);
			Assert.Empty(boss.BossSteps);

			boss.Vitals.Health = (uint)(boss.Vitals.MaxHealth * (percent - 0.5) / 100);
			world.Tick(0.25);
			world.Tick(0.25);
			Assert.Equal([new BossStep.Speak(line)], boss.BossSteps);
		}

		[Fact]
		public void HathorKa_SpeaksAsSheDies()
		{
			var (world, boss) = Fight(8234);
			world.Tick(0.25);
			boss.BossSteps.Clear();

			boss.Vitals!.Health = 0;
			world.Tick(0.25);

			Assert.Equal([new BossStep.Speak(2), new BossStep.Died()], boss.BossSteps);
		}

		[Fact]
		public void GeneralSheng_SpeaksAsSkyPierceCompletes()
		{
			var (world, boss) = Fight(18423);
			var spoken = 0;
			var completed = 0;
			for (var t = 0.25; t <= 200; t += 0.25)
			{
				completed += world.Tick(0.25).Count(e => e.Type == WorldTickEffectType.NpcCastAttackComplete && e.Entity == boss && boss.CastResolved?.Cast == JadeCitadelKits.ShengSkyPierce);
				spoken += boss.BossSteps.Count(s => s == new BossStep.Speak(11));
				boss.BossSteps.Clear();
				Assert.Equal(completed, spoken);
			}

			Assert.True(completed >= 2, $"only {completed} completed");
		}

		private static IEnumerable<byte> LinesOf(uint template)
		{
			var kit = CreatureKits.For(template)!;
			if (kit.Script is not { } script)
				return [];

			return new[] { script.PullLine, script.WipeLine, script.DeathLine, script.Wave?.Line }.OfType<byte>()
				.Concat(script.Lines.Select(l => l.Stockphrase))
				.Concat(script.HealthLines.Select(l => l.Stockphrase))
				.Concat(kit.Casts.Select(c => c.Line).OfType<byte>())
				.Concat(Raids.SelectMany(Kits).SelectMany(k => k.Value.Script?.HealthSpawns ?? []).Select(s => s.Herald).OfType<BossHerald>().Where(h => h.TemplateId == template).Select(h => h.Stockphrase))
				.Distinct();
		}

		private static (WorldState World, WorldEntity Boss) Fight(uint template)
		{
			var world = new WorldState();
			var zone = world.ZoneFor(3032);
			var boss = WorldEntity.ForNpc(1, 3032, Vector3.Zero, Quaternion.Identity, "Boss", EntityVitals.FromMax(10_000_000, 0, 10_000_000), template);
			boss.Hostile = true;
			boss.SightRange = 40f;
			zone.Add(boss);
			zone.Add(new WorldEntity(2, 3032, true, "P2", null!) { Position = new Vector3(2f, 0, 0), Vitals = EntityVitals.FromMax(10_000_000, 0, 10_000_000) });
			return (world, boss);
		}

		private static IEnumerable<KeyValuePair<uint, CreatureKit>> Kits(Type raid)
		{
			return (IEnumerable<KeyValuePair<uint, CreatureKit>>)raid.GetField("Kits")!.GetValue(null)!;
		}

		internal static CreatureCastAttack Cast(Type raid, string name)
		{
			return (CreatureCastAttack)raid.GetField(name, BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
		}
	}
}
