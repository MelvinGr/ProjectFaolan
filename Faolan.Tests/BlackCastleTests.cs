using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Threading.Tasks;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     The fights of the Black Castle: every cast and hit of their kits against the records retail sent, byte for
	///     byte, and the rounds of Remuses' protection.
	/// </summary>
	/// <remarks>
	///     A row carries only what the record says about its moment, as in <see cref="RaidEncounterCaptureTests" />.
	/// </remarks>
	public sealed class BlackCastleTests : IDisposable
	{
		private const uint Castle = 3001;

		private string? _players;

		public static TheoryData<string, NpcCastPhase, uint, uint, uint, string> CastRecords => new()
		{
			{ nameof(BlackCastleKits.DefilerCursed), NpcCastPhase.Begin, 0x2634Fu, 0xF253DDBu, 5u, "642cd3d60000c3500002634f0004000000040000001708cd8904180528183000520908d0860310dbfb9479600a0000002d000335270100000000000000000000000a00" },
			{ nameof(BlackCastleKits.DefilerCursed), NpcCastPhase.Complete, 0x2634Fu, 0xF253DDBu, 5u, "642cd3d60000c3500002634f000a000000040000001708cd8904180528183000520908d0860310dbfb9479600a0000002d000335270100000000000000000000000a01" },
			{ nameof(BlackCastleKits.DefilerRain), NpcCastPhase.Begin, 0x2634Fu, 0x2634Fu, 7u, "642cd3d60000c3500002634f0004000000040000001708cd8904180728183000520808d0860310cfc60960fa010000002d00033612010000000000000000000000fa00" },
			{ nameof(BlackCastleKits.DefilerRain), NpcCastPhase.Complete, 0x2634Fu, 0x2634Fu, 7u, "642cd3d60000c3500002634f000a000000040000001708cd8904180728183000520808d0860310cfc60960fa010000002d00033612010000000000000000000000fa01" },
			{ nameof(BlackCastleKits.MutationLeech), NpcCastPhase.Begin, 0x2635Eu, 0x2635Eu, 6u, "642cd3d60000c3500002635e0004000000040000001708cd8904180628183000520808d0860310dec60960ac020000002d003a39980100000000000000000000012c00" },
			{ nameof(BlackCastleKits.MutationLeech), NpcCastPhase.Complete, 0x2635Eu, 0x2635Eu, 6u, "642cd3d60000c3500002635e000a000000040000001708cd8904180628183000520808d0860310dec60960ac020000002d003a39980100000000000000000000012c01" },
			{ nameof(BlackCastleKits.HavocRuin), NpcCastPhase.Begin, 0x2A514u, 0xFFF613Cu, 4u, "642cd3d60000c3500002a5140004000000040000001808829c03180428183000520908d0860310bcc2fd7f60ac020000002d003022e50100000000000000000000012c00" },
			{ nameof(BlackCastleKits.HavocRuin), NpcCastPhase.Complete, 0x2A514u, 0xFFF613Cu, 4u, "642cd3d60000c3500002a514000a000000040000001808829c03180428183000520908d0860310bcc2fd7f60ac020000002d003022e50100000000000000000000012c01" },
			{ nameof(BlackCastleKits.HavocBlast), NpcCastPhase.Begin, 0x2A514u, 0xFFF613Cu, 10u, "642cd3d60000c3500002a5140004000000040000001808829c03180a28183000520908d0860310bcc2fd7f60fa010000002d003021fc010000000000000000000000fa00" },
			{ nameof(BlackCastleKits.HavocBlast), NpcCastPhase.Complete, 0x2A514u, 0xFFF613Cu, 10u, "642cd3d60000c3500002a514000a000000040000001808829c03180a28183000520908d0860310bcc2fd7f60fa010000002d003021fc010000000000000000000000fa01" },
			{ nameof(BlackCastleKits.HavocTerror), NpcCastPhase.Begin, 0x2A514u, 0x2A514u, 12u, "642cd3d60000c3500002a5140004000000040000001708829c03180c28183000520808d086031094ca0a60c8010000002d00302324010000000000000000000000c800" },
			{ nameof(BlackCastleKits.HavocTerror), NpcCastPhase.Complete, 0x2A514u, 0x2A514u, 12u, "642cd3d60000c3500002a514000a000000040000001708829c03180c28183000520808d086031094ca0a60c8010000002d00302324010000000000000000000000c801" },
			{ nameof(BlackCastleKits.HavocWorms), NpcCastPhase.Begin, 0x2A514u, 0xFFF613Cu, 14u, "642cd3d60000c3500002a5140004000000040000001808829c03180e28183000520908d0860310bcc2fd7f60ac020000002d003021fd0100000000000000000000012c00" },
			{ nameof(BlackCastleKits.HavocWorms), NpcCastPhase.Complete, 0x2A514u, 0xFFF613Cu, 14u, "642cd3d60000c3500002a514000a000000040000001808829c03180e28183000520908d0860310bcc2fd7f60ac020000002d003021fd0100000000000000000000012c01" },
			{ nameof(BlackCastleKits.GrimaskShockblast), NpcCastPhase.Begin, 0x263CCu, 0xF253DDBu, 8u, "642cd3d60000c350000263cc0004000000040000001808829c03180828183000520908d0860310dbfb947960ac020000002d0030094e0100000000000000000000012c00" },
			{ nameof(BlackCastleKits.GrimaskShockblast), NpcCastPhase.Complete, 0x263CCu, 0xF253DDBu, 8u, "642cd3d60000c350000263cc000a000000040000001808829c03180828183000520908d0860310dbfb947960ac020000002d0030094e0100000000000000000000012c01" },
			{ nameof(BlackCastleKits.GrimaskShockstrike), NpcCastPhase.Begin, 0x263CCu, 0xF253DDBu, 6u, "642cd3d60000c350000263cc0004000000040000001808829c03180628183000520908d0860310dbfb947960fa010000002d00300928010000000000000000000000fa00" },
			{ nameof(BlackCastleKits.GrimaskShockstrike), NpcCastPhase.Complete, 0x263CCu, 0xF253DDBu, 6u, "642cd3d60000c350000263cc000a000000040000001808829c03180628183000520908d0860310dbfb947960fa010000002d00300928010000000000000000000000fa01" },
			{ nameof(BlackCastleKits.GrimaskShock), NpcCastPhase.Begin, 0x263CCu, 0xF253DDBu, 4u, "642cd3d60000c350000263cc0004000000040000001708829c03180428183000520908d0860310dbfb947960640000002d0030092a0100000000000000000000006400" },
			{ nameof(BlackCastleKits.GrimaskShock), NpcCastPhase.Complete, 0x263CCu, 0xF253DDBu, 4u, "642cd3d60000c350000263cc000a000000040000001708829c03180428183000520908d0860310dbfb947960640000002d0030092a0100000000000000000000006401" },
			{ nameof(BlackCastleKits.GrimaskKnockback), NpcCastPhase.Begin, 0x263CCu, 0xF253DDBu, 11u, "642cd3d60000c350000263cc0004000000040000001808829c03180b28183000520908d0860310dbfb947960fa010000002d0003820e010000000000000000000000fa00" },
			{ nameof(BlackCastleKits.GrimaskKnockback), NpcCastPhase.Complete, 0x263CCu, 0xF253DDBu, 11u, "642cd3d60000c350000263cc000a000000040000001808829c03180b28183000520908d0860310dbfb947960fa010000002d0003820e010000000000000000000000fa01" },
			{ nameof(BlackCastleKits.GrimaskLightningStrike), NpcCastPhase.Begin, 0x263CCu, 0xF52FA6Cu, 12u, "642cd3d60000c350000263cc0004000000040000001808829c03180c28183000520908d0860310ecf4cb7a60fa010000002d00112f7e010000000000000000000000fa00" },
			{ nameof(BlackCastleKits.GrimaskLightningStrike), NpcCastPhase.Complete, 0x263CCu, 0xF52FA6Cu, 12u, "642cd3d60000c350000263cc000a000000040000001808829c03180c28183000520908d0860310ecf4cb7a60fa010000002d00112f7e010000000000000000000000fa01" },
			{ nameof(BlackCastleKits.RemusesFlamestrike), NpcCastPhase.Begin, 0x26343u, 0xF253DDBu, 4u, "642cd3d60000c350000263430004000000040000001808829c03180428183000520908d0860310dbfb947960fa0100000000003a4e01010000000000000000000000fa00" },
			{ nameof(BlackCastleKits.RemusesFlamestrike), NpcCastPhase.Complete, 0x26343u, 0xF253DDBu, 4u, "642cd3d60000c35000026343000a000000040000001808829c03180428183000520908d0860310dbfb947960fa0100000000003a4e01010000000000000000000000fa01" },
			{ nameof(BlackCastleKits.RemusesInferno), NpcCastPhase.Begin, 0x26343u, 0xF253DDBu, 5u, "642cd3d60000c350000263430004000000040000001808829c03180528183000520908d0860310dbfb947960ac0200000000003a4e000100000000000000000000012c00" },
			{ nameof(BlackCastleKits.RemusesInferno), NpcCastPhase.Complete, 0x26343u, 0xFD28043u, 12u, "642cd3d60000c35000026343000a000000040000001808829c03180c28183000520908d0860310c380ca7e60ac0200000000003a4e000100000000000000000000012c01" },
		};

		public static TheoryData<uint, DamageSchool, uint, uint, int, uint, uint, uint, string> HitRecords => new()
		{
			{ 210215u, DamageSchool.Unholy, 0xFFF613Cu, 190402u, -14087, 0x2634Fu, 32u, 1993u, "e9f241840000c3500fff613c000002e7c2000007c900000000000000000000001b00000002ffffc8f9000000070000c3500002634f00000001000000000003352700000020000000000000000000000000" },
			{ 210215u, DamageSchool.Unholy, 0x131B54Fu, 304840u, -4453, 0x2634Fu, 32u, 1993u, "e9f241840000c3500131b54f000004a6c8000007c900000000000000000000001b00000002ffffee9b000000070000c3500002634f00000001000000000003352700000020000000000000000000000000" },
			{ 210444u, DamageSchool.Unholy, 0xFFF613Cu, 220481u, -24806, 0x2634Fu, 32u, 1993u, "e9f241840000c3500fff613c0000035d41000007c900000000000000000000001b00000002ffff9f1a000000070000c3500002634f00000001000000000003360c00000020000000000000000000000000" },
			{ 3154660u, DamageSchool.Unholy, 0xF7155D3u, 171725u, -64328, 0x2A514u, 33u, 1993u, "e9f241840000c3500f7155d30000029ecd000007c900000000000000000000001b00000002ffff04b8000000070000c3500002a5140000000100000000003022e400000021000000000000000000000000" },
			{ 3154428u, DamageSchool.Unholy, 0xFFF613Cu, 202896u, -42391, 0x2A514u, 33u, 1993u, "e9f241840000c3500fff613c0000031890000007c900000000000000000000001b00000002ffff5a69000000070000c3500002a5140000000100000000003021fc00000021000000000000000000000000" },
			{ 3156529u, DamageSchool.Unholy, 0xF253DDBu, 320056u, -2397, 0x2A514u, 33u, 1993u, "e9f241840000c3500f253ddb000004e238000007c900000000000000000000001b00000002fffff6a3000000070000c3500002a514000000010000000000302a3100000021000000000000000000000000" },
			{ 3154429u, DamageSchool.Electrical, 0xFFF613Cu, 220301u, -24986, 0x2A514u, 33u, 1993u, "e9f241840000c3500fff613c0000035c8d000007c900000000000000000000001b00000002ffff9e66000000050000c3500002a5140000000100000000003021fd00000021000000000000000000000000" },
			{ 3148111u, DamageSchool.Electrical, 0xFD28043u, 107331u, -66653, 0x263CCu, 34u, 1993u, "e9f241840000c3500fd28043000001a343000007c900000000000000000000001b00000002fffefba3000000050000c350000263cc00000001000000000030094f00000022000000000000000000000000" },
			{ 3148072u, DamageSchool.Electrical, 0xF52FA6Cu, 222916u, -41637, 0x263CCu, 34u, 1993u, "e9f241840000c3500f52fa6c00000366c4000007c900000000000000000000001b00000002ffff5d5b000000050000c350000263cc00000001000000000030092800000022000000000000000000000000" },
			{ 3148074u, DamageSchool.Electrical, 0xF52FA6Cu, 49113u, -8915, 0x263CCu, 34u, 1993u, "e9f241840000c3500f52fa6c000000bfd9000007c900000000000000000000001b00000002ffffdd2d000000050000c350000263cc00000001000000000030092a00000022000000000000000000000000" },
			{ 210446u, DamageSchool.Electrical, 0xFD28043u, 108171u, -26609, 0x263CCu, 34u, 1993u, "e9f241840000c3500fd28043000001a68b000007c900000000000000000000001b00000002ffff980f000000050000c350000263cc00000001000000000003360e00000022000000000000000000000000" },
			{ 3821057u, DamageSchool.Fire, 0x131B54Fu, 281875u, -55709, 0x26343u, 34u, 1993u, "e9f241840000c3500131b54f0000044d13000007c900000000000000000000001b00000002ffff2663000000040000c350000263430000000100000000003a4e0100000022000000000000000000000000" },
		};

		[Theory]
		[MemberData(nameof(CastRecords))]
		public void EveryCast_GoesOutAsRetailSentIt(string name, NpcCastPhase phase, uint caster, uint target, uint counter, string expected)
		{
			var cast = Cast(name);

			Assert.Equal(cast.OnSelf, caster == target);
			Assert.Equal(expected, Convert.ToHexStringLower(CombatService.NpcCastAttackRecord(caster, target, cast, counter, phase)));
		}

		[Theory]
		[MemberData(nameof(HitRecords))]
		public void EveryHit_GoesOutAsRetailSentIt(uint spell, DamageSchool school, uint target, uint health, int delta, uint caster, uint level, uint word1, string expected)
		{
			Assert.Equal(expected, Convert.ToHexStringLower(StatDamageCodec.Build(StatDamages.CreatureSpell(target, health, delta, school, caster, spell, level) with { Word1 = word1 })));
		}

		[Theory]
		[InlineData(0x1FAu, 10260u, -1140, "e9f241840000c3500f7155d30000002814000000000000000000000000000001fa00000002fffffb8c000000000000c3500002635e0000000100000000003a399900000020000000000000000000000000")]
		[InlineData(0x1F8u, 171720u, -19080, "e9f241840000c3500f7155d30000029ec8000000000000000000000000000001f800000002ffffb578000000000000c3500002635e0000000100000000003a399900000020000000000000000000000000")]
		public void TheLeechsDrain_GoesOutAsRetailSentIt(uint stat, uint left, int delta, string expected)
		{
			Assert.Equal(expected, Hex(StatDamageCodec.Build(StatDamages.CreatureDrain(0xF7155D3, stat, left, delta, 0x2635E, 3815833, 32))));
		}

		[Fact]
		public void EveryCast_HasItsRecords()
		{
			var held = CastRecords.Select(r => (r.Data.Item1, r.Data.Item2)).ToHashSet();
			var names = typeof(BlackCastleKits).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.FieldType == typeof(CreatureCastAttack)).Select(f => f.Name).ToList();

			Assert.Equal(names.Count, BlackCastleKits.Casts.Length);
			Assert.All(names, n =>
			{
				Assert.Contains(Cast(n), CreatureKits.AllCasts);
				Assert.Contains((n, NpcCastPhase.Begin), held);
				Assert.Contains((n, NpcCastPhase.Complete), held);
			});
		}

		[Fact]
		public void RemusesRecords_GoOutAsRetailSentThem()
		{
			Assert.Equal("642cd3d60000c350000263430004000000050000000a0888b508180828183000", Hex(RemusesMantises.ProtectedRecord(0x26343, 8)));
			Assert.Equal("642cd3d60000c350000263430004000000050000000d08dd880a18092818300060d402", Hex(RemusesMantises.RiseRecord(0x26343, 9)));
			Assert.Equal("e7f4f8f80000c878000080d1000000000300000000", Hex(RemusesMantises.CageRecord(0xC878, 0x80D1, false)));
			Assert.Equal("e7f4f8f80000c878000080d10000000002003a3bbe0000002300000000000000000000000000000000", Hex(RemusesMantises.CageRecord(0xC878, 0x80D1, true)));
			Assert.Equal("f508f4c10000c3500002634300000007e20000cff600006bb100000004000000000000000100000000000000010000000000297370656369616c5f72656d757365735f70726f74656374696f6e2e7061727469636c6565666665637400000023000000000000000000000000000000000000000000", Hex(RemusesMantises.EffectRecord(0x26343, 0x6BB1, RemusesMantises.Protection, false)));
			Assert.Equal("f508f4c10000c3500002634300000007e20000cff600006bb400000004000000000000000100000000000000010000000000297370656369616c5f72656d757365735f70726f74656374696f6e2e7061727469636c6565666665637400000023000000000000000000000000000000000100000000", Hex(RemusesMantises.EffectRecord(0x26343, 0x6BB4, RemusesMantises.Protection, true)));
			Assert.Equal("f508f4c10000c350000263f700000007e20000cff600006bb200000004000000000000000100000000000000010000000000227370656369616c5f6d616e746973737061776e2e7061727469636c6565666665637400000023000000000000000000000000000000000000000000", Hex(RemusesMantises.EffectRecord(0x263F7, 0x6BB2, RemusesMantises.Waking, false)));
		}

		[Fact]
		public async Task Remuses_IsProtected_WhileTwoOfTheEightCagedMantisesCome()
		{
			var (encounters, zone, _) = Room(Castle);
			var boss = Boss(zone, BlackCastleKits.Remuses, new Vector3(135.7f, 41f, 300.5f));
			boss.Kit = CreatureKits.For(BlackCastleKits.Remuses);

			await encounters.Tick(zone, 0.1);
			await encounters.Tick(zone, 0.1);
			Assert.Equal((8, 0), Mantises());
			Assert.False(boss.Shielded);

			await encounters.Tick(zone, RemusesMantises.FirstRoundSeconds);
			Assert.True(boss.Shielded);
			Assert.Equal((6, 2), Mantises());

			await encounters.Tick(zone, RemusesMantises.RefillSeconds);
			Assert.Equal((8, 2), Mantises());
			await encounters.Tick(zone, RemusesMantises.ProtectedSeconds - RemusesMantises.RefillSeconds);
			Assert.False(boss.Shielded);

			await encounters.Tick(zone, RemusesMantises.RoundSeconds);
			Assert.True(boss.Shielded);
			Assert.Equal((6, 4), Mantises());

			// The group leaves: he stands unprotected, and the cages are filled anew.
			boss.InCombat = false;
			boss.BossFight = null;
			await encounters.Tick(zone, 0.1);
			Assert.Equal((0, 0), Mantises());
			Assert.False(boss.Shielded);
			await encounters.Tick(zone, RemusesMantises.WipeRefillSeconds);
			Assert.Equal((8, 0), Mantises());

			(int Caged, int Loose) Mantises()
			{
				var all = zone.Entities.Where(e => e is { NpcTemplateId: BlackCastleKits.EnthralledMantis, IsDead: false }).ToList();
				return (all.Count(m => m is { Hostile: false, Shielded: true }), all.Count(m => m is { Hostile: true, Shielded: false }));
			}
		}

		public void Dispose()
		{
			if (_players != null)
				TestDb.Delete(_players);
		}

		private static string Hex(byte[] record)
		{
			return Convert.ToHexStringLower(record);
		}

		internal static CreatureCastAttack Cast(string name)
		{
			return (CreatureCastAttack)typeof(BlackCastleKits).GetField(name)!.GetValue(null)!;
		}

		private (EncounterService Encounters, Zone Zone, WorldEntity Player) Room(uint map)
		{
			var database = new DatabaseRepository(new TestDb.ContextFactory(TestDb.ReadOnly(TestDb.GameDatabase)));
			(var options, _players) = TestDb.NewSeededDatabase(2);
			var parts = TestWorld.Build(new DatabaseRepository(new TestDb.ContextFactory(options)));
			parts.Sim.BindOutbound(new RecordingWorldOutbound());
			var zone = parts.World.ZoneFor(map);
			var player = new WorldEntity(2, map, true, "P2", new RecordingNetworkClient(2)) { Vitals = EntityVitals.FromMax(100_000, 0, 100_000) };
			zone.Add(player);
			parts.Players[player.Client!] = player;
			return (new EncounterService(parts.Sim, database, new RuntimeHandleAllocator(), new ComboService(database, NullLogger.Instance), _ => Task.CompletedTask, NullLogger.Instance), zone, player);
		}

		private static WorldEntity Boss(Zone zone, uint template, Vector3 at)
		{
			var boss = WorldEntity.ForNpc(1, zone.MapId, at, Quaternion.Identity, "Boss", EntityVitals.FromMax(1000, 0, 1000), template);
			boss.Hostile = true;
			boss.InCombat = true;
			boss.BossFight = new BossFight();
			zone.Add(boss);
			return boss;
		}
	}
}
