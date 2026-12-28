using System;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network.Constants;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.World;
using Faolan.GameServer.Combat;
using Faolan.GameServer.Wire;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     The Eyes of Set of the Black Castle and the Protector one calls on whoever walks into its beam while it stands.
	///     The records are the captured ones.
	/// </summary>
	public sealed class EyesOfSetTests : IDisposable
	{
		private const uint Castle = 3001, Him = 0x2A44D, Player = 0x131B54F;

		private static readonly Vector3 UnderEastEye = new(524f, 32.6f, 311.5f), WestPassage = new(408f, 32.6f, 321f), Hall = new(524f, 32.6f, 290f);

		private string? _players;

		[Fact]
		public void HisRecords_GoOutAsRetailSentThem()
		{
			Assert.Equal("f508f4c10000c3500002a44d00000007e20000cff600006b040000000400000000000000010000000000000001000000000023737061776e5f64656d6f6e5f67656e65726963332e7061727469636c6565666665637400000023000000000000000000000000000000000000000000",
				Hex(EyesOfSet.ArrivalRecord(Him, 0x6B04)));
			Assert.Equal("642cd3d60000c3500002a44d0004000000070000000a08d98401180128183000", Hex(EyesOfSet.ActionRecord(Him, 16985, 1)));
			Assert.Equal("642cd3d60000c3500002a44d0004000000070000000a08e28401180228183000", Hex(EyesOfSet.ActionRecord(Him, 16994, 2)));
			Assert.Equal("6b87e3160000c3500131b54f00000334d5000000c3500002a44d00000000000000000000032000000000000200000000000334d5000000210000000000000000000000000000002900000000055ac931",
				Hex(EyesOfSet.DrainEffectRecord(Player, 41, Him, 33, EyesOfSet.StaminaDrain, 0x55AC931)));
			Assert.Equal("6b87e3160000c3500131b54f00000334da000000c3500002a44d00000000000000000000032000000000000200000000000334da000000210000000000000000000000000000002900000000055ac931",
				Hex(EyesOfSet.DrainEffectRecord(Player, 41, Him, 33, EyesOfSet.ManaDrain, 0x55AC931)));
			Assert.Equal("e9f241840000c3500131b54f0000035c34000000000000000000000000000001f800000002ffffa06c000000000000c3500002a44d0000000200000000000334d500000021000000000000000000000000",
				Hex(EyesOfSet.DrainRecord(Player, (uint)CharacterStatId.StaminaCurrent, 220212, -24468, Him, EyesOfSet.StaminaDrain, 33)));
		}

		[Fact]
		public void ABrokenEyesRecords_GoOutAsRetailSentThem()
		{
			Assert.Equal("e9f241840000c87900005ffc0000005aa6000000060000c3500fd2804300000000000000000000000000000000000000000000000000000000",
				Hex(StatDamageCodec.Build(StatDamages.OnObject(0x5FFC, 23206, (DamageSchool)6, 0xFD28043))));
			Assert.Equal("f98e10b30000c87900005ffc000000001b00000000", Hex(StatCodec.Build(StatIIRs(0))));

			// A shot's result on it: no K1, and the shot's own school.
			var hit = BehaviorAcks.DestructibleResult(0x5FFC, 10528, SwingDirection.Overhead) with { K2 = (uint)DamageSchool.Piercing };
			Assert.Contains("0000c87900005ffc0000000006000000cb00000000000000000000292000000002", Hex(BehaviorAcks.HitResultBlock([], [hit])));

			static StatIIR StatIIRs(uint health)
			{
				return StatIirs.ForWorldObject(EntityClass.Destructible, 0x5FFC, CharacterStatId.HealthCurrent, health);
			}
		}

		[Theory]
		[InlineData(EyesOfSet.EastEye)]
		[InlineData(EyesOfSet.WestEye)]
		public async Task ABeam_CallsHim_AndBreakingTheEyeKillsHim(uint display)
		{
			var (encounters, zone, player) = Room();
			var eye = zone.WorldObjects.Single(o => o.Row.DisplayId == display);
			player.Position = Hall;
			await encounters.Tick(zone, 0.1);
			Assert.Null(Protector(zone));

			player.Position = display == EyesOfSet.EastEye ? UnderEastEye : WestPassage;
			await encounters.Tick(zone, 0.1);
			await encounters.Tick(zone, 0.1);
			var protector = Assert.Single(zone.Entities, e => e.NpcTemplateId == EyesOfSet.Protector);
			Assert.Equal(player.Handle, protector.LastAttackerHandle);
			Assert.True(protector.Hostile);

			eye.IsBroken = true;
			await encounters.Tick(zone, 0.1);
			Assert.True(protector.IsDead);
			Assert.True(protector.DropsNoLoot);

			// Under the broken Eye nothing comes.
			await encounters.Tick(zone, 0.1);
			await encounters.Tick(zone, 0.1);
			Assert.Null(Protector(zone));

			eye.IsBroken = false;
			await encounters.Tick(zone, 0.1);
			Assert.NotNull(Protector(zone));
		}

		[Fact]
		public async Task WhoeverStrikesHim_IsDrained_AndHeLeavesWhenNoOneIsLeft()
		{
			var (encounters, zone, player) = Room();
			player.Position = UnderEastEye;
			await encounters.Tick(zone, 0.1);
			var protector = Protector(zone)!;
			player.Position = Hall;
			player.Vitals = EntityVitals.FromMax(5000, 1000, 2000);

			protector.Strikers.Add(player.Handle);
			protector.InCombat = true;
			await encounters.Tick(zone, 0.1);
			Assert.Equal((1800u, 900u), (player.Vitals.Stamina, player.Vitals.Mana));
			for (var i = 0; i < 6; i++)
				await encounters.Tick(zone, 2);
			Assert.Equal((1400u, 700u), (player.Vitals.Stamina, player.Vitals.Mana));
			Assert.Empty(zone.Eyes.Drains);

			protector.InCombat = false;
			await encounters.Tick(zone, EyesOfSet.IdleLimitSeconds + 1);
			Assert.Null(Protector(zone));
		}

		[Fact]
		public void HitsHardlyMarkHim()
		{
			var protector = WorldEntity.ForNpc(1, Castle, Hall, Quaternion.Identity, "Protector of the Eye", EntityVitals.FromMax(15982, 0, 0), EyesOfSet.Protector);
			protector.Kit = CreatureKits.For(EyesOfSet.Protector);

			Assert.Equal(1u, CombatService.Taken(protector, 5000, out _));
			Assert.Equal(0u, CombatService.Taken(protector, 0, out _));
		}

		public void Dispose()
		{
			if (_players != null)
				TestDb.Delete(_players);
		}

		private static WorldEntity? Protector(Zone zone)
		{
			return zone.Entities.FirstOrDefault(e => e is { NpcTemplateId: EyesOfSet.Protector, IsDead: false });
		}

		private static string Hex(byte[] record)
		{
			return Convert.ToHexStringLower(record);
		}

		private (EncounterService Encounters, Zone Zone, WorldEntity Player) Room()
		{
			var database = new DatabaseRepository(new TestDb.ContextFactory(TestDb.ReadOnly(TestDb.GameDatabase)));
			(var options, _players) = TestDb.NewSeededDatabase(2);
			var parts = TestWorld.Build(new DatabaseRepository(new TestDb.ContextFactory(options)));
			parts.Sim.BindOutbound(new RecordingWorldOutbound());
			var zone = parts.World.ZoneFor(Castle);
			zone.WorldObjects =
			[
				.. new[] { (EyesOfSet.EastEye, 523.2f), (EyesOfSet.WestEye, 430.9f) }.Select((e, i) => new LiveWorldObject((uint)(0x5FFC + i),
					new WorldObject { MapId = Castle, DisplayId = e.Item1, PositionX = e.Item2, PositionY = 54.1f, PositionZ = 311.5f, Name = "Eye of Set" }))
			];
			var player = new WorldEntity(2, Castle, true, "P2", new RecordingNetworkClient(2)) { Vitals = EntityVitals.FromMax(100_000, 0, 100_000) };
			zone.Add(player);
			parts.Players[player.Client!] = player;
			return (new EncounterService(parts.Sim, database, new RuntimeHandleAllocator(), new ComboService(database, NullLogger.Instance), e =>
			{
				zone.Remove(e.Handle);
				return Task.CompletedTask;
			}, NullLogger.Instance), zone, player);
		}
	}
}
