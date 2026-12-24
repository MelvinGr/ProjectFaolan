using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Threading.Tasks;
using Faolan.Core;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Protocol;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Microsoft.Extensions.Logging.Abstractions;
using Faolan.Tests.Support;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     What a world boss hands its defenders: Defender of Hyboria every 60.6 s to everyone fighting it, and the
	///     32-day Slayer buff once it falls, which lasts across logins.
	/// </summary>
	public sealed class WorldBossRewardTests
	{
		private const uint Boss = 0x0003e5df;
		private const uint Player = 0x01318b96;

		// The records the White Sands world boss capture sends the capturing player: Defender of Hyboria's apply and its
		// end 90 s later, and the Slayer of the Executioner on its login snapshot. The grant is the level 80 Assassin's
		// capture, frame 563172, 1.13 s after the Executioner died.
		private const string DefenderApply =
			"6b87e3160000c35001318b9600004c4a4600000000000000000000000000000000000000232800000000000100000000004c4a460000000000000000000000000000000000000001000000000a2399a1";

		private const string DefenderEnd = "6b87e3160000c35001318b9600004c4a46010000000000000000";

		private const string SlayerApply =
			"6b87e3160000c35001318b9600004c4988000000c35000000000000000000000000000e6263200000000000100000000004c49880000000000000000000000000000000000000001000000001503b5d9";

		private const string SlayerGrant =
			"6b87e3160000c3500112110200004c49880000000000000000000000000000000000107ac00000000000000100000000004c49880000000000000000000000000000000000000050ffffffffafc1aedd";

		[Theory]
		[InlineData(DefenderApply, WorldBossEvents.DefenderSpellId, false)]
		[InlineData(SlayerApply, 4999560u, true)]
		public void TheCasterlessApply_IsTheCapturedRecord(string captured, uint spellBaseId, bool attributed)
		{
			var bytes = Convert.FromHexString(captured);
			var data = MagicBuffDataCodec.Parse(MagicBuffCodec.Parse(bytes).Data);

			// ApplyCasterless's own construction, with the captured time left, level and clock stamp.
			var built = MagicBuffCodec.Build(new MagicBuffIIR(Player, 0x00, spellBaseId, MagicBuffIds.FormApply, attributed ? 0u : null,
				MagicBuffDataCodec.Build(MagicBuffDatas.ApplyNoCaster(spellBaseId, data.Duration, data.ExpiryStamp, data.CastingLevel))));

			Assert.Equal(captured, Convert.ToHexString(built).ToLowerInvariant());
		}

		[Fact]
		public void TheSlayerGrant_IsTheCapturedRecord()
		{
			const uint uptime = 0x0AF62EDD; // the server's clock as the boss's defenders were rewarded, in ms
			var stamp = ServerUptimeClock.ExpiryAt(uptime + WorldBossEvents.SlayerDurationCentiseconds * 10UL);

			var built = MagicBuffCodec.Build(new MagicBuffIIR(0x01121102, 0x00, WorldBossEvents.BlackOneExecutioner.SlayerSpellId, MagicBuffIds.FormApply, null,
				MagicBuffDataCodec.Build(MagicBuffDatas.ApplyNoCaster(WorldBossEvents.BlackOneExecutioner.SlayerSpellId, WorldBossEvents.SlayerDurationCentiseconds, stamp, 80))));

			Assert.Equal(SlayerGrant, Convert.ToHexString(built).ToLowerInvariant());
		}

		[Fact]
		public async Task TheBosssFall_GivesEveryDefenderADefenderBuff_ThenTheSlayerBuffToWhoeverLacksIt()
		{
			var worldBoss = WorldBossEvents.BlackOneExecutioner;
			var sim = TestWorld.Simulation();
			var broadcaster = TestWorld.Broadcaster(sim);
			var buffs = new BuffService(null!, null!, null!, sim, broadcaster, null!, null!, null!, null!, null!, NullLogger.Instance);
			var output = new WorldOutbound(broadcaster, null!, null!, null!, buffs, null!, null!, null!, null!, null!);
			var zone = sim.World.ZoneFor(worldBoss.MapId);
			var boss = WorldEntity.ForNpc(Boss, worldBoss.MapId, Vector3.Zero, Quaternion.Identity, "B", EntityVitals.FromMax(10_350_000, 0, 10_350_000), 21549);
			zone.Add(boss);
			var (first, firstClient) = Enter(0x01000001); // rewarded by an earlier pulse, silent since
			var (carrier, carrierClient) = Enter(0x01000002);
			var (late, lateClient) = Enter(0x01000003); // hit it only after the last pulse
			var (_, bystander) = Enter(0x01000004);
			var slayer = worldBoss.SlayerSpellId << 8;
			var carried = new ActiveBuff(slayer, 0, DateTimeOffset.UtcNow, 1000f);
			carrier.ActiveBuffs[slayer] = carried;
			boss.Attackers = [late.Handle];
			var run = new WorldBossRun(worldBoss) { Boss = Boss };
			run.Defenders.Add(first.Handle);
			run.Defenders.Add(carrier.Handle);

			await output.RunWorldBossStep(zone, run, new WorldBossStep.Slain());

			(uint, bool, uint)[] both = [(WorldBossEvents.DefenderSpellId, false, 9000), (worldBoss.SlayerSpellId, false, 276_480_000)];
			Assert.Equal(both, Buffs(firstClient, first.Handle));
			Assert.Equal(both, Buffs(lateClient, late.Handle));
			Assert.Equal(both[..1], Buffs(carrierClient, carrier.Handle));
			Assert.Empty(bystander.Sent);
			Assert.Same(carried, carrier.ActiveBuffs[slayer]);
			return;

			(WorldEntity, RecordingNetworkClient) Enter(uint handle)
			{
				var client = new RecordingNetworkClient(handle);
				client.Session.Character.MapId = worldBoss.MapId;
				var entity = new WorldEntity(handle, worldBoss.MapId, true, $"P{handle}", client);
				zone.Add(entity);
				sim.Players[client] = entity;
				return (entity, client);
			}

			// The applies a player was sent about itself: spell, whether a caster is named, duration.
			static (uint, bool, uint)[] Buffs(RecordingNetworkClient client, uint self)
			{
				return [.. client.Sent.Select(p => Rpc.Parse(p).Body[4..].ToArray()).Select(b => MagicBuffCodec.Parse(b)).Where(b => b.ApplyTo == self)
					.Select(b => (b.SpellBaseId, b.ApplyFrom != null, MagicBuffDataCodec.Parse(b.Data).Duration))];
			}
		}

		[Theory]
		[InlineData(276_480_000u, 18_781_962u)] // the full 32 days
		[InlineData(276_470_162u, 18_772_124u)] // 0x1305C48, 98.4 s after its grant (retail sent 18,772,334)
		[InlineData(18_781_962u, 18_781_962u)] // a second re-send leaves it alone
		[InlineData(42_949_673u, 0u)]
		[InlineData(42_949_672u, 42_949_672u)]
		public void TheSlayerResend_WrapsTheTimeLeftAsRetailDoes(uint remaining, uint sent)
		{
			Assert.Equal(sent, WorldBossEvents.SlayerResendCentiseconds(remaining));
		}

		[Fact]
		public async Task AFreshSlayerBuff_RestoresAtRetailsShortenedTime_AndAgainUnchanged()
		{
			var slayer = WorldBossEvents.BlackOneExecutioner.SlayerSpellId;
			var stored = new CharacterBuff { BuffId = slayer << 8 };
			var stats = DispatchProxy.Create<ICharacterStatRepository, BuffStore>();
			((BuffStore)(object)stats).Buffs = [stored];
			var sim = TestWorld.Simulation();
			var buffs = new BuffService(null!, stats, null!, sim, TestWorld.Broadcaster(sim), null!, null!, null!, null!, null!, NullLogger.Instance);
			var client = new RecordingNetworkClient(Player);
			var entity = new WorldEntity(Player, 10800, true, "P", client);
			sim.World.ZoneFor(10800).Add(entity);
			sim.Players[client] = entity;

			stored.ExpiresAt = DateTimeOffset.UtcNow.AddDays(32);
			await buffs.RestoreBuffs(client);
			var first = Sent(client);
			Assert.InRange(first.Duration, 18_781_900u, 18_781_962u);
			Assert.Equal(first.Duration / 100f, entity.ActiveBuffs[slayer << 8].DurationSeconds!.Value, 1f);

			// The next save keeps the shortened time; restored again, it is sent as it is.
			client.Sent.Clear();
			stored.ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(first.Duration / 100.0);
			await buffs.RestoreBuffs(client);
			Assert.InRange(Sent(client).Duration, first.Duration - 100, first.Duration);
			return;

			static (uint Duration, uint Stamp) Sent(RecordingNetworkClient c)
			{
				var apply = c.Sent.Select(p => Rpc.Parse(p).Body[4..].ToArray()).Select(b => MagicBuffCodec.Parse(b)).Single(b => b.Form == MagicBuffIds.FormApply);
				var data = MagicBuffDataCodec.Parse(apply.Data);
				Assert.Equal(0u, apply.ApplyFrom); // attributed: the class word, then a zero instance
				Assert.Equal(0ul, data.ExpiryStamp >> 32); // as every captured re-send
				return (data.Duration, (uint)(data.ExpiryStamp >> 32));
			}
		}

		[Theory]
		[InlineData(24.0, 10_141_962u)] // 18,781,962 cs less 24 h
		[InlineData(60.0, 0u)] // past the shortened time: lapsed, nothing sent
		public async Task AGrantSavedAtOnce_ComesBackWithTheShortenedTimeLessTheTimeOffline(double hoursOffline, uint expected)
		{
			var slayer = WorldBossEvents.BlackOneExecutioner.SlayerSpellId;
			var sim = TestWorld.Simulation();
			var client = new RecordingNetworkClient(Player);
			var entity = new WorldEntity(Player, 10800, true, "P", client);
			sim.World.ZoneFor(10800).Add(entity);
			sim.Players[client] = entity;
			var granted = DateTimeOffset.UtcNow;
			entity.ActiveBuffs[slayer << 8] = new ActiveBuff(slayer << 8, 0, granted, WorldBossEvents.SlayerDurationCentiseconds / 100f);

			// Logged out where the boss died: saved at once, then loaded hoursOffline later.
			var saved = Assert.Single(PlayerPersistenceService.BuffRows(entity, granted));
			saved.ExpiresAt = saved.ExpiresAt!.Value.AddHours(-hoursOffline); // the same as restoring that much later
			var stats = DispatchProxy.Create<ICharacterStatRepository, BuffStore>();
			((BuffStore)(object)stats).Buffs = [saved];
			var buffs = new BuffService(null!, stats, null!, sim, TestWorld.Broadcaster(sim), null!, null!, null!, null!, null!, NullLogger.Instance);
			entity.ActiveBuffs.Clear();

			await buffs.RestoreBuffs(client);

			var applies = client.Sent.Select(p => Rpc.Parse(p).Body[4..].ToArray()).Select(b => MagicBuffCodec.Parse(b)).Where(b => b.Form == MagicBuffIds.FormApply).ToList();
			if (expected == 0)
			{
				Assert.Empty(applies);
				return;
			}

			Assert.InRange(MagicBuffDataCodec.Parse(Assert.Single(applies).Data).Duration, expected - 100, expected);
		}

		// The one call RestoreBuffs makes on the stat repository.
		public class BuffStore : DispatchProxy
		{
			public CharacterBuff[] Buffs { get; set; } = [];

			protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
			{
				return targetMethod?.Name == nameof(ICharacterStatRepository.GetCharacterBuffs)
					? Task.FromResult(Buffs)
					: throw new NotSupportedException(targetMethod?.Name);
			}
		}

		[Fact]
		public void DefenderOfHyboriasEnd_CarriesNoCaster()
		{
			var built = MagicBuffCodec.Build(new MagicBuffIIR(Player, 0x00, WorldBossEvents.DefenderSpellId, 1, null, []));

			Assert.Equal(DefenderEnd, Convert.ToHexString(built).ToLowerInvariant());
			Assert.Equal(9000u, MagicBuffDataCodec.Parse(MagicBuffCodec.Parse(Convert.FromHexString(DefenderApply)).Data).Duration);
		}

		[Fact]
		public void TheSlayerBuff_IsKeptAcrossLogins_ThoughNoOneCastIt()
		{
			var entity = new WorldEntity(Player, 10800, true, "P", new RecordingNetworkClient(Player));

			Assert.True(BuffService.ShouldPersistBuff(entity, new ActiveBuff(4999560u << 8, 0, DateTimeOffset.UtcNow, 2_764_800f)));
			Assert.False(BuffService.ShouldPersistBuff(entity, new ActiveBuff(WorldBossEvents.DefenderSpellId << 8, 0, DateTimeOffset.UtcNow, 90f)));
			Assert.Equal([4999552u, 4999560u], WorldBossEvents.All.Select(e => e.SlayerSpellId).Order());
		}

		[Fact]
		public void WhileTheBossIsUp_ThePulseComesEvery60_6s_AndItsFallIsRewardedOnce()
		{
			var run = new WorldBossRun(WorldBossEvents.BlackOneExecutioner, 0.1);
			var steps = new List<(double At, WorldBossStep Step)>();
			var at = 0.0;
			void Tick(int count, bool gone = false, bool dead = false)
			{
				for (var i = 0; i < count; i++)
				{
					at += 0.1;
					run.Advance(0.1, gone, bossDead: dead);
					while (run.Steps.TryDequeue(out var step))
						steps.Add((Math.Round(at, 1), step));
				}
			}

			Tick(3100); // the summoning: the boss is out from 304.4 s
			Tick(1300); // 130 s of fight
			Tick(50, dead: true);
			Tick(10, gone: true);

			var pulses = steps.Where(s => s.Step is WorldBossStep.DefenderPulse).Select(s => s.At).ToList();
			Assert.Equal(2, pulses.Count);
			Assert.InRange(pulses[0] - 304.4, 60.5, 60.7);
			Assert.InRange(pulses[1] - pulses[0], 60.5, 60.7);
			var slain = Assert.Single(steps, s => s.Step is WorldBossStep.Slain);
			Assert.InRange(slain.At - 440, 1.0, 1.2); // it died on the tick after 440 s
			Assert.DoesNotContain(steps, s => s.Step is WorldBossStep.DefenderPulse && s.At > 440);
		}

		[Fact]
		public void TheDefenders_AreThePlayersWhoHitIt_APetCountingForItsOwner()
		{
			var world = new WorldState();
			var zone = world.ZoneFor(10800);
			var boss = WorldEntity.ForNpc(Boss, 10800, Vector3.Zero, Quaternion.Identity, "B", EntityVitals.FromMax(10_350_000, 0, 10_350_000), 21549);
			boss.Attackers = [];
			var player = new WorldEntity(Player, 10800, true, "P", new RecordingNetworkClient(Player));
			var owner = new WorldEntity(0x01318b97, 10800, true, "O", new RecordingNetworkClient(0x01318b97));
			var pet = WorldEntity.ForNpc(0x3e790, 10800, Vector3.Zero, Quaternion.Identity, "pet", EntityVitals.FromMax(100, 0, 100), 1);
			pet.OwnerHandle = owner.Handle;
			var guard = WorldEntity.ForNpc(0x3e791, 10800, Vector3.Zero, Quaternion.Identity, "guard", EntityVitals.FromMax(100, 0, 100), 2);
			foreach (var e in new[] { boss, player, owner, pet, guard })
				zone.Add(e);
			var run = new WorldBossRun(WorldBossEvents.BlackOneExecutioner) { Boss = Boss };

			boss.LastAttackerHandle = player.Handle;
			boss.LastAttackerHandle = pet.Handle;
			boss.LastAttackerHandle = guard.Handle;
			var first = WorldOutbound.FreshDefenders(zone, run);
			var second = WorldOutbound.FreshDefenders(zone, run);

			Assert.Equal([player, owner], first);
			Assert.Empty(second);
			Assert.Equal([player.Handle, owner.Handle], run.Defenders.Order());
		}
	}
}
