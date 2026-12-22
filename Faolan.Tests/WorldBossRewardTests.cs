using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core;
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
			var buffs = new BuffService(null!, null!, null!, sim, broadcaster, null!, null!, null!, null!, NullLogger.Instance);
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
