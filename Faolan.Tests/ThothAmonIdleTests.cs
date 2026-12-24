using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.Core.Network.Codecs.World;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     Thoth-Amon waiting for a fight: his immunity, then Soul Channel on himself and a turn on the spot every 8.0 s,
	///     against the records retail sent over one life of his on map 3042, from his respawn to the pull that ended it.
	/// </summary>
	public sealed class ThothAmonIdleTests
	{
		private const uint Handle = 0x37DDD;
		private static readonly Vector3 Spot = new(162.79342651367188f, 290.41748046875f, 413.37579345703125f);
		private static readonly Quaternion SpawnFacing = new(0f, 0.9997860193252563f, 0f, -0.020671000704169273f);
		private static readonly IdleRoutine Routine = CreatureKits.For(8181)!.Idle!;

		// 0.2 s after he appears.
		private static readonly string[] Opening =
		[
			"0d1556950000c35000037ddd000000c35000037ddd0000000000000002",
			"96c467400000c35000037ddd00004322cb1e4391357043ceb01a080000c35000037ddd013f490fdb3f490fdb00",
			"642cd3d60000c35000037ddd0004000000040000001608c1e80a180228183000520808d0860310ddfb0d60010000002d003fec020100000000000000000000000100",
			"642cd3d60000c35000037ddd000a000000040000001608c1e80a180228183000520808d0860310ddfb0d60010000002d003fec020100000000000000000000000101",
			"6b87e3160000c35000037ddd00003fec02000000c35000037ddd0000000000000000001608a000000000000100000000003fec020000005000000000000000000000000000000050000000000c8475cf",
			"d751ebb40000c35000037ddd004322cb1e4391357043ceb01a000000003f7ff1fa00000000bca9563b",
			"96c467400000c35000037ddd00004322cb1e4391357043ceb01a024322cb1e4391357043ceb01a800000003f80000000000000000000000000",
			"96b8dc590000c35000037ddd0000000001000001fa0a3de9c4",
			"f508f4c10000c35000037ddd00000007e20000cff600006bd8000000040000000000000001000000000000000100000000003c74686f74685f74686f7468616d6f6e5f7370656c6c77656176696e675f626173655f69646c6576657273696f6e2e7061727469636c6565666665637400000023000000000000000000000000000000000000000000",
		];

		// His first three channels, 1.2 to 24.2 s after he appears: each a begin, a complete and a turn.
		private static readonly string[] Cycles =
		[
			"96c467400000c35000037ddd00004322cb1e4391357043ceb01a080000c35000037ddd013f490fdb3f490fdb00",
			"642cd3d60000c35000037ddd0004000000040000001708c1e80a180328183000520808d0860310ddfb0d60d8040000002d00411df30100000000000000000000025800",
			"642cd3d60000c35000037ddd000a000000040000001708c1e80a180328183000520808d0860310ddfb0d60d8040000002d00411df30100000000000000000000025801",
			"96b8dc590000c35000037ddd0000000001000001fa0a3de9c4",
			"d751ebb40000c35000037ddd004322cb1e4391357043ceb01a000000003f7ffffb00000000b5904000",
			"96c467400000c35000037ddd00004322cb1e4391357043ceb01a024322cb1e4391357043ceb01a000000003f350a86000000003f34ff610000",
			"96c467400000c35000037ddd00004322cb1e4391357043ceb01a080000c35000037ddd013f490fdb3f490fdb00",
			"642cd3d60000c35000037ddd0004000000040000001708c1e80a180428183000520808d0860310ddfb0d60d8040000002d00411df30100000000000000000000025800",
			"642cd3d60000c35000037ddd000a000000040000001708c1e80a180428183000520808d0860310ddfb0d60d8040000002d00411df30100000000000000000000025801",
			"96b8dc590000c35000037ddd0000000001000001fa0a3de9c4",
			"d751ebb40000c35000037ddd004322cb1e4391357043ceb01a000000003f350a8a000000003f34ff56",
			"96c467400000c35000037ddd00004322cb1e4391357043ceb01a024322cb1e4391357043ceb01a00000000bf350a86000000003f34ff600000",
			"96c467400000c35000037ddd00004322cb1e4391357043ceb01a080000c35000037ddd013f490fdb3f490fdb00",
			"642cd3d60000c35000037ddd0004000000040000001708c1e80a180528183000520808d0860310ddfb0d60d8040000002d00411df30100000000000000000000025800",
			"642cd3d60000c35000037ddd000a000000040000001708c1e80a180528183000520808d0860310ddfb0d60d8040000002d00411df30100000000000000000000025801",
			"96b8dc590000c35000037ddd0000000001000001fa0a3de9c4",
			"d751ebb40000c35000037ddd004322cb1e4391357043ceb01a000000003f350a8600000000bf34ff5d",
			"96c467400000c35000037ddd00004322cb1e4391357043ceb01a024322cb1e4391357043ceb01a00000000ba6082e4000000003f7ffffa0000",
		];

		// The pull, 1.1 s into a channel.
		private static readonly string[] Pull =
		[
			"f508f4c10000c35000037ddd00000007e20000cff600006be7000000040000000000000001000000000000000100000000002d74686f74685f74686f7468616d6f6e5f7370656c6c77656176696e675f626173655f69646c6576657273696f6e00000023000000000000000000000000000000000100000000",
			"642cd3d60000c35000037ddd0007000000040000001708c1e80a186428183000520808d0860310ddfb0d60d8040000002d00411df30100000000000000000000025800",
			"f508f4c10000c35000037ddd00000007e20000cfca00000000000000040000000000000001000000000000000100000009000000000000000000",
			"d751ebb40000c35000037ddd004322cb1e4391357043ceb01a000000003f350a7f000000003f34ff9f",
		];

		[Fact]
		public void HisOpening_GoesOutAsRetailSentIt()
		{
			Assert.Equal(Opening, Records(new IdleStep.Open(2, SpawnFacing, Buff(OpeningBuffExpiry), false), Instance(Opening[^1])));
		}

		// Each stop states the way he faces at that moment, which retail's own turning leaves up to 0.1 degrees off the way it
		// told him to face; every other byte comes from the routine.
		[Fact]
		public void ACycle_GoesOutAsRetailSentIt()
		{
			var sent = new List<string>();
			for (var i = 0; i < 3; i++)
			{
				var stop = StopCodec.Parse(Convert.FromHexString(Cycles.Where(r => r.StartsWith("d751ebb4", StringComparison.Ordinal)).ElementAt(i)));
				var before = i == 0 ? Routine.OpenerFacing : Routine.Turns[i - 1];
				Assert.InRange(MathF.Abs(Quaternion.Dot(stop.Rotation, before)), 0.999999f, 1.000001f);

				sent.AddRange(Records(new IdleStep.Begin((uint)(3 + i))));
				sent.AddRange(Records(new IdleStep.Complete((uint)(3 + i))));
				sent.AddRange(Records(new IdleStep.Turn(stop.Rotation, Routine.Turns[i])));
			}

			Assert.Equal(Cycles, sent);
		}

		[Fact]
		public void ThePull_GoesOutAsRetailSentIt()
		{
			var facing = StopCodec.Parse(Convert.FromHexString(Pull[^1])).Rotation;
			Assert.Equal(Pull, Records(new IdleStep.Interrupt(100, facing), Instance(Pull[0])));
			// Between channels there is no cast to call off, and the rest goes out the same.
			Assert.Equal([Pull[0], Pull[2], Pull[3]], Records(new IdleStep.Interrupt(null, facing), Instance(Pull[0])));
		}

		// The pull's immunity: the buff he has worn since he appeared ends and a fresh one starts, then his mana.
		[Fact]
		public async Task ThePullsImmunity_RenewsHisBuff()
		{
			string[] captured =
			[
				"6b87e3160000c35000037ddd00003fec02010000c35000037ddd",
				"6b87e3160000c35000037ddd00003fec02000000c35000037ddd0000000000000000001608a000000000000100000000003fec020000005000000000000000000000000000000050000000000c905b37"
			];
			var boss = Room().Boss;
			Assert.Equal(captured, NpcCombatService.SelfBuffRecords(boss, Buff(captured[1]), true).Select(Convert.ToHexStringLower));

			var (world, zone, waiting) = Room();
			Run(world, waiting, 3);
			var first = waiting.SelfBuff!;
			var raider = Raider();
			raider.Knowledge.Known.Add(Handle);
			zone.Add(raider);
			for (var i = 0; i < 50 && waiting.CastResolved?.Cast != StrongholdKits.ThothAmonImmunityAndTaunt; i++)
				world.Tick(0.1);
			var parts = TestWorld.Build();
			var combat = new NpcCombatService(parts.BuffTicks, NullLogger.Instance);
			var output = new RecordingWorldOutbound();
			combat.BindOutbound(output);
			var client = (RecordingNetworkClient)raider.Client!;
			client.Sent.Clear();

			await combat.CompleteCastAttack(waiting, raider, [raider]);

			Assert.NotSame(first, waiting.SelfBuff);
			var sent = client.Sent.Select(Convert.ToHexStringLower).ToList();
			Assert.Equal(3, sent.Count);
			Assert.Equal(NpcCastPhase.Complete, Assert.Single(output.CastAttacks).Item5);
			Assert.Contains(captured[0], sent[0], StringComparison.Ordinal);
			Assert.Contains(captured[1][..^8], sent[1], StringComparison.Ordinal);
			Assert.Contains(Opening[^2], sent[2], StringComparison.Ordinal);
		}

		/// <summary>What retail's spawn of him says of the moment: the turns he had made, the buff's start and time left, and its closing block.</summary>
		public static TheoryData<int, bool, uint, uint, uint, string> Arrivals => new()
		{
			// During a channel.
			{ 0, true, 0x36E0D, 0x013208CE, 0x001603BC, "00000000000000180000000101080000c35000036e0d013f490fdb3f490fdb00000007e2003fec02000007e200000000013208ce001608a0001603bc00000000000000500000c35000036e0d000000000000000000000000000000000000000000000000000003f1000003f10000000000000000000003f1" },
			// Between two, on his way to 90 degrees and to 0.
			{ 1, false, 0x35BCC, 0x0124B008, 0x00148337, "00000000000000240000000101024322cb1e4391357043ceb01a000000003f350a86000000003f34ff610000000007e2003fec02000007e2000000000124b008001608a00014833700000000000000500000c35000035bcc000000000000000000000000000000000000000000000000000003f1000003f10000000000000000000003f1" },
			{ 3, false, 0x3B5ED, 0x010341C2, 0x0015FF17, "00000000000000240000000101024322cb1e4391357043ceb01a00000000ba6082e4000000003f7ffffa0000000007e2003fec02000007e200000000010341c2001608a00015ff1700000000000000500000c3500003b5ed000000000000000000000000000000000000000000000000000003f1000003f10000000000000000000003f1" }
		};

		[Theory, MemberData(nameof(Arrivals))]
		public async Task ALateArrival_IsSentHimAsHeStands(int turns, bool channelling, uint handle, uint applied, uint left, string captured)
		{
			RaidSeed.Require(8181);
			var row = Assert.Single(await new DatabaseRepository(new TestDb.ContextFactory(TestDb.ReadOnly(TestDb.GameDatabase))).GetNpcSpawns(3042, null), s => s.NpcTemplateId == 8181);
			var (world, _, boss) = Room(handle);
			Run(world, boss, 0.2 + turns * 8 + (channelling ? 3 : 0.3));
			boss.SelfBuff = new SelfBuff(4189186, 1444000, applied * 10UL);

			var record = WorldBroadcaster.WithStateOf(boss, NpcSpawnBuilder.BuildLive(row, handle, 0x05B62C53), (applied + 1444000UL - left) * 10);

			Assert.EndsWith(captured, Convert.ToHexStringLower(record), StringComparison.Ordinal);
			Assert.Equal(handle, SimpleCharFullUpdateCodec.Parse(record).Character.OffensiveTarget!.Instance);
		}

		// Retail's medians over 2,900 captured cycles: 6.01 s of channel, the turn 1.01 s later, and 2.01 s to the next begin.
		[Fact]
		public void HeChannels_EveryEightSeconds_WhileHeWaits()
		{
			var (world, _, boss) = Room();
			var steps = Run(world, boss, 60);

			Assert.IsType<IdleStep.Open>(steps[0].Step);
			Assert.InRange(steps[0].At, 0, 0.2);
			var begins = steps.Where(s => s.Step is IdleStep.Begin).Select(s => s.At).ToList();
			Assert.Equal(8, begins.Count);
			Assert.InRange(begins[0] - steps[0].At, 0.9, 1.1);
			Assert.All(begins.Zip(begins.Skip(1), (a, b) => b - a), gap => Assert.InRange(gap, 7.9, 8.1));
			Assert.All(begins.Zip(steps.Where(s => s.Step is IdleStep.Complete).Select(s => s.At), (a, b) => b - a), cast => Assert.InRange(cast, 5.9, 6.1));
			Assert.All(steps.Where(s => s.Step is IdleStep.Turn).Select(s => s.At).Zip(begins.Skip(1), (a, b) => b - a), pause => Assert.InRange(pause, 0.9, 1.1));

			var turns = steps.Select(s => s.Step).OfType<IdleStep.Turn>().Select(t => t.To).Take(6);
			Assert.Equal([.. Routine.Turns, .. Routine.Turns], turns);
			Assert.False(boss.InCombat);
		}

		// The pull calls the channel off before anything of the fight goes out, and the wait is over until the fight is.
		[Fact]
		public void APull_CallsTheChannelOff_BeforeTheFightStarts()
		{
			var (world, zone, boss) = Room();
			var channel = Run(world, boss, 3).Select(s => s.Step).OfType<IdleStep.Begin>().Single();
			zone.Add(Raider());

			var effects = world.Tick(0.1).Where(e => e.Entity == boss).Select(e => e.Type).ToList();

			Assert.Equal(channel.Counter, Assert.IsType<IdleStep.Interrupt>(Assert.Single(boss.IdleSteps)).Counter);
			Assert.Contains(WorldTickEffectType.NpcEnterCombat, effects);
			Assert.True(effects.IndexOf(WorldTickEffectType.NpcIdleSteps) < effects.IndexOf(WorldTickEffectType.NpcEnterCombat));
			boss.IdleSteps.Clear();
			Assert.Empty(Run(world, boss, 20));
		}

		[Fact]
		public void AfterAWipe_HeStartsOver()
		{
			var (world, zone, boss) = Room();
			Run(world, boss, 12); // past his first turn
			var raider = Raider();
			zone.Add(raider);
			Run(world, boss, 5);
			world.Remove(raider);

			var steps = Run(world, boss, 30).Select(s => s.Step).ToList();

			Assert.IsType<IdleStep.Open>(steps[0]);
			Assert.Equal(Routine.Turns[0], steps.OfType<IdleStep.Turn>().First().To);
		}

		[Fact]
		public void KilledWhileHeWaits_HeStops()
		{
			var (world, _, boss) = Room();
			Run(world, boss, 3);
			boss.Vitals!.Health = 0;

			world.Tick(0.1);

			Assert.NotNull(Assert.IsType<IdleStep.Interrupt>(Assert.Single(boss.IdleSteps)).Counter);
			Assert.Null(boss.Idle);
		}

		// A raid that comes in part way through sees him the way he last turned, as retail's spawns of him do. The record is his
		// respawn's, up to its playfield; the second transform is one retail sent of him between turns.
		[Fact]
		public void ALateArrival_SeesHimTheWayHeFaces()
		{
			var record = Convert.FromHexString("fa0158070000c35000037ddd000000002c0a0f0d1ecb224315703591431d1ab0ce4312140d0000000015faf17f3f1d00000000253b56a9bc18c3cadb0f");

			SpawnTransformPatch.WriteRotation(record, Routine.OpenerTurn);
			Assert.Equal("0d00000000150000803f1d000000002500000000", Convert.ToHexStringLower(record[36..56]));

			SpawnTransformPatch.WriteRotation(record, Routine.OpenerFacing);
			Assert.Equal("0d0000000015fbff7f3f1d0000000025004090b518c3cadb0f", Convert.ToHexStringLower(record[36..]));
		}

		// Everyone who has him streamed is sent a step, once each; a player who has not is sent nothing.
		[Fact]
		public async Task AStep_GoesToEveryoneWhoSeesHim()
		{
			var (_, _, boss) = Room();
			var (sees, blind) = (Raider(2), Raider(3));
			sees.Knowledge.Known.Add(Handle);

			await NpcCombatService.SendIdleStep(boss, new IdleStep.Begin(3), [sees, blind]);

			var sent = ((RecordingNetworkClient)sees.Client!).Sent.Select(Convert.ToHexStringLower).ToList();
			Assert.Equal(2, sent.Count);
			Assert.Contains(Cycles[0], sent[0], StringComparison.Ordinal);
			Assert.Contains(Cycles[1], sent[1], StringComparison.Ordinal);
			Assert.Empty(((RecordingNetworkClient)blind.Client!).Sent);
		}

		private const string OpeningBuffExpiry = "0c8475cf";

		// The buff whose apply record this is: its closing word is when it expires.
		private static SelfBuff Buff(string apply)
		{
			return new SelfBuff(4189186, 1444000, Convert.FromHexString(apply[^8..]).ReadU32Be(0) - 14_440_000UL);
		}

		private static string[] Records(IdleStep step, uint instance = 0)
		{
			return [.. IdleRoutineRecords.For(Room().Boss, Routine, step, () => instance).Select(Convert.ToHexStringLower)];
		}

		// The running instance id retail gave the effect, which follows the type in the action list.
		private static uint Instance(string record)
		{
			return Convert.FromHexString(record).ReadU32Be(21);
		}

		private static List<(double At, IdleStep Step)> Run(WorldState world, WorldEntity boss, double seconds)
		{
			var steps = new List<(double, IdleStep)>();
			for (var i = 0; i < seconds * 10; i++)
			{
				world.Tick(0.1);
				while (boss.IdleSteps.TryDequeue(out var step))
					steps.Add((i * 0.1, step));
			}

			return steps;
		}

		private static WorldEntity Raider(uint handle = 2)
		{
			return new WorldEntity(handle, 3042, true, "P" + handle, new RecordingNetworkClient(handle)) { Position = Spot + new Vector3(2f, 0, 0), Vitals = EntityVitals.FromMax(10_000_000, 0, 10_000_000) };
		}

		private static (WorldState World, Zone Zone, WorldEntity Boss) Room(uint handle = Handle)
		{
			var world = new WorldState();
			var zone = world.ZoneFor(3042);
			var boss = WorldEntity.ForNpc(handle, 3042, Spot, SpawnFacing, "Thoth-Amon", EntityVitals.FromMax(6_014_039, 1_718_297, 1_718_297), 8181);
			boss.Level = 80;
			boss.Hostile = true;
			boss.Aggressive = true;
			boss.SightRange = 40f;
			zone.Add(boss);
			return (world, zone, boss);
		}
	}
}
