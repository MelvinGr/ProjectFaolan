using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Protocol;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     The Black One Executioner, August's world boss of White Sands (map 10800): the Prisoners' summoning, the boss
	///     executing them before any player, and its kit, against the White Sands world boss captures.
	/// </summary>
	public sealed class ExecutionerWorldBossTests
	{
		private const uint Boss = 0x0003e5df;
		private const uint NearPrisoner = 0x0003e58c;
		private const uint FarPrisoner = 0x0003e58d;

		[Fact]
		public void TheSummoning_PlaysTheCapturedClock()
		{
			var run = new WorldBossRun(WorldBossEvents.BlackOneExecutioner, 0.1);
			var at = new List<(double At, WorldBossStep Step)>();
			for (var i = 1; i <= 3100; i++)
			{
				run.Advance(0.1, bossGone: false);
				while (run.Steps.TryDequeue(out var step))
					at.Add((Math.Round(i * 0.1, 1), step));
			}

			(double At, WorldBossStep Step)[] expected =
			[
				(0.1, new WorldBossStep.SpawnHeralds()), (0.4, new WorldBossStep.HeraldsIntro()), (61.3, new WorldBossStep.Ritual(0)),
				(121.8, new WorldBossStep.Ritual(1)), (182.3, new WorldBossStep.Ritual(2)), (242.8, new WorldBossStep.Ritual(3)),
				(303.3, new WorldBossStep.Ritual(4)), (304.2, new WorldBossStep.SpawnBoss()), (304.4, new WorldBossStep.BossIntro())
			];
			Assert.Equal(expected.Select(e => e.Step), at.Select(a => a.Step));
			Assert.All(expected.Zip(at), p => Assert.InRange(p.Second.At - p.First.At, -0.001, 0.101));
		}

		[Fact]
		public void TheEvent_IsAugustsOnWhiteSands_WithTwoPrisoners()
		{
			var executioner = WorldBossEvents.BlackOneExecutioner;

			Assert.Same(executioner, WorldBossEvents.ForMap(10800));
			Assert.Equal(8, executioner.Month);
			Assert.Equal([21565u, 21565u], executioner.Heralds.Select(h => h.TemplateId));
			Assert.Equal(21549u, executioner.Boss.TemplateId);
			Assert.True(executioner is { ExecutesHeralds: true, Roams: true });
		}

		[Fact]
		public void TheBoss_MarksTheNearestPrisonerFirst_OnItsOpeningAnimation_AndNeverSwingsAtOne()
		{
			var (world, boss, near, far) = Arena();
			// A player stands right beside it; the Prisoners come first all the same.
			world.ZoneFor(10800).Add(Player(2, new Vector3(1f, 0, 0)));

			var effects = TickUntil(world, e => e.Type == WorldTickEffectType.NpcCastAttackBegin);

			var cast = boss.CastInFlight!;
			Assert.Equal(CreatureKits.ExecutionersMark, cast.Cast with { ActionId = CreatureKits.ExecutionersMark.ActionId });
			Assert.Equal(177217u, cast.Cast.ActionId);
			Assert.Equal(near.Handle, cast.TargetHandle);
			Assert.DoesNotContain(effects, e => e.Type == WorldTickEffectType.NpcAttack);
			Assert.DoesNotContain(effects, e => e is { Type: WorldTickEffectType.NpcEnterCombat, Target.IsPlayer: true });
			Assert.False(far.IsDead);
		}

		[Fact]
		public void TheMark_LandsOnAPrisoner_AndTheFinisherStrikesItOnceTheBossIsOnIt()
		{
			var (world, boss, near, _) = Arena();

			var effects = TickUntil(world, e => e.Type == WorldTickEffectType.NpcExecutionStrike);

			Assert.Contains(effects, e => e is { Type: WorldTickEffectType.NpcCastAttackComplete } && e.Target == near);
			Assert.DoesNotContain(effects, e => e.Type == WorldTickEffectType.NpcCastAttackAbort);
			var strike = effects.Last();
			Assert.Same(near, strike.Target);
			Assert.Same(boss, strike.Entity);
			Assert.InRange(WorldState.HorizontalDistance(boss.Position, near.Position), 0f, 4f);
			Assert.True(boss.Execution!.Struck);
		}

		// The swing decides whether the strike is a fatality. A player who weakens after a step swing still dies to the
		// strike, with no Fatality on the boss.
		[Theory]
		[InlineData(20_000, 20_000, true)]
		[InlineData(100_000, 20_000, false)]
		public async Task AKillingStrike_PutsAFatalityOnTheBoss_OnlyAfterAFatalSwing(int healthAtSwing, int healthAtStrike, bool fatality)
		{
			var combat = new NpcCombatService(TestWorld.Build().BuffTicks, NullLogger.Instance);
			combat.BindOutbound(new RecordingWorldOutbound());
			var boss = Npc(Boss, 21549, Vector3.Zero);
			var player = Player(2, new Vector3(1f, 0, 0));
			player.Knowledge.Known.Add(Boss);
			player.Vitals!.ApplyHealthDelta(healthAtSwing - (int)player.Vitals.Health);
			var finisher = CreatureKits.ExecutionersMark.Execution!;
			boss.CastResolved = new PendingCast(player.Handle, 1, CreatureKits.ExecutionersMark);
			boss.Execution = new PendingExecution(player.Handle, finisher);

			await combat.CompleteCastAttack(boss, player, [player]);
			player.Vitals.ApplyHealthDelta(healthAtStrike - healthAtSwing);
			await combat.StrikeExecution(boss, player, [player]);

			Assert.True(player.Vitals.IsDead);
			var forms = ((RecordingNetworkClient)player.Client!).Sent.Select(p => Rpc.Parse(p).Body[4..].ToArray())
				.Where(b => BinaryPrimitives.ReadUInt32BigEndian(b) == (uint)IirTypes.MagicBuffIIR).Select(b => MagicBuffCodec.Parse(b))
				.Where(b => b.SpellBaseId == finisher.FatalitySpellId).Select(b => b.Form);
			byte[] expected = fatality ? [MagicBuffIds.FormApply, 1] : [];
			Assert.Equal(expected, forms);
		}

		[Fact]
		public void AMarkedPlayerTheBossCannotReachInTime_IsNotStruck_AndTheMarkRunsOut()
		{
			var (world, boss, near, far) = Arena();
			Kill(near);
			Kill(far);
			var player = Player(2, new Vector3(1f, 0, 0));
			world.ZoneFor(10800).Add(player);
			boss.Execution = new PendingExecution(player.Handle, CreatureKits.ExecutionersMark.Execution!);
			player.Position = new Vector3(400f, 0, 0); // further off than the boss can run in the mark's 10 s

			var effects = TickUntil(world, e => e.Type is WorldTickEffectType.NpcExecutionLapsed or WorldTickEffectType.NpcExecutionStrike);

			Assert.Equal(WorldTickEffectType.NpcExecutionLapsed, effects.Last().Type);
			Assert.Same(player, effects.Last().Target);
		}

		[Fact]
		public void OnceThePrisonersAreDead_TheBossEngagesAPlayer_AndSendsTheAggro()
		{
			var (world, boss, near, far) = Arena();
			var player = Player(2, new Vector3(1f, 0, 0));
			world.ZoneFor(10800).Add(player);
			TickUntil(world, e => e.Type == WorldTickEffectType.NpcCastAttackBegin);

			Kill(near);
			Kill(far);
			var effects = TickUntil(world, e => e is { Type: WorldTickEffectType.NpcEnterCombat, Target.IsPlayer: true });

			Assert.Contains(effects, e => e.Entity == boss && e.Target == player);
		}

		// The boss's target dies while a pet tops its list, and it goes on to a player whose client is already in combat.
		[Fact]
		public void APlayerAlreadyTold_IsNotEngagedAgain_WhenTheBossComesOffAPet()
		{
			var (world, boss, near, far) = Arena();
			Kill(near);
			Kill(far);
			var zone = world.ZoneFor(10800);
			var tank = Player(2, new Vector3(1f, 0, 0));
			var mage = Player(3, new Vector3(2f, 0, 0));
			var pet = Npc(4, 1, new Vector3(-1f, 0, 0));
			pet.OwnerHandle = tank.Handle;
			pet.PetIsCombat = true;
			zone.Add(tank);
			zone.Add(mage);
			zone.Add(pet);
			world.Tick(0.1);
			boss.Threat.AddDamage(tank.Handle, 50);
			boss.Threat.AddDamage(mage.Handle, 10);
			world.Tick(0.1);
			Assert.Equal(2, boss.AggroSentTo.Count);

			boss.Threat.AddDamage(pet.Handle, 100_000, byPet: true);
			tank.Vitals!.ApplyHealthDelta(-(int)tank.Vitals.Health);
			world.Tick(0.1);
			Assert.Null(boss.AggroTarget);

			Kill(pet);
			var effects = world.Tick(0.1);
			Assert.Same(mage, boss.AggroTarget);
			Assert.DoesNotContain(effects, e => e.Type is WorldTickEffectType.NpcEnterCombat or WorldTickEffectType.NpcHatesPlayer);
			Assert.Same(mage, Assert.Single(boss.AggroSentTo));
		}

		[Fact]
		public void TheBoss_HasNoLeash()
		{
			var (world, boss, near, far) = Arena();
			Kill(near);
			Kill(far);
			boss.Position = new Vector3(120f, 0, 0); // far past the 45 m leash from its spot
			world.ZoneFor(10800).Add(Player(2, new Vector3(121f, 0, 0)));

			for (var i = 0; i < 20; i++)
				world.Tick(0.5);

			Assert.False(boss.Route.Returning);
		}

		[Fact]
		public void AStorm_StandsWhereItsPlayerStood_AndStrikesWithin3mEvery2s()
		{
			var summon = CreatureKits.ExecutionerLightningStorm.Summon!;
			var storm = CreatureKits.For(21558)!;

			Assert.Equal((21558u, CastSummonPlace.Target, 90.5), (summon.TemplateId, summon.Place, summon.LifetimeSeconds));
			Assert.True(storm.Rooted);
			Assert.Equal((3f, 2.0, 2.2, 990, 4991793u), (storm.Aura!.Area, storm.Aura.IntervalSeconds!.Value, storm.Aura.FirstSeconds, storm.Aura.Damage!.Value,
				storm.Aura.HitSpellId!.Value));
			Assert.Equal([CreatureKits.StormIndestructible, CreatureKits.StormLightning], storm.Casts);
		}

		// The boss on its spot with its two Prisoners 20 and 25 m off, as the summoning leaves them.
		private static (WorldState World, WorldEntity Boss, WorldEntity Near, WorldEntity Far) Arena()
		{
			var world = new WorldState();
			var zone = world.ZoneFor(10800);
			var boss = Npc(Boss, 21549, Vector3.Zero);
			boss.Hostile = true;
			boss.SightRange = 40f;
			boss.Roams = true;
			var near = Npc(NearPrisoner, 21565, new Vector3(-20f, 0, 0));
			var far = Npc(FarPrisoner, 21565, new Vector3(-25f, 0, 3f));
			near.RitualFor = Boss;
			far.RitualFor = Boss;
			near.Vitals = EntityVitals.FromMax(4605, 0, 4605);
			far.Vitals = EntityVitals.FromMax(4605, 0, 4605);
			zone.Add(boss);
			zone.Add(near);
			zone.Add(far);
			zone.WorldBoss = new WorldBossRun(WorldBossEvents.BlackOneExecutioner) { Boss = Boss };
			return (world, boss, near, far);
		}

		private static void Kill(WorldEntity prisoner)
		{
			prisoner.Vitals!.ApplyHealthDelta(-(int)prisoner.Vitals.Health);
			prisoner.MarkDead();
		}

		private static List<WorldTickEffect> TickUntil(WorldState world, Func<WorldTickEffect, bool> done)
		{
			var seen = new List<WorldTickEffect>();
			for (var i = 0; i < 400; i++)
			{
				var effects = world.Tick(0.25);
				seen.AddRange(effects);
				if (effects.Any(done))
					return seen;
			}

			throw new Xunit.Sdk.XunitException("the awaited effect never came");
		}

		private static WorldEntity Npc(uint handle, uint template, Vector3 position)
		{
			return WorldEntity.ForNpc(handle, 10800, position, Quaternion.Identity, $"N{handle:x}", EntityVitals.FromMax(10_350_000, 0, 10_350_000), template);
		}

		private static WorldEntity Player(uint handle, Vector3 position)
		{
			return new WorldEntity(handle, 10800, true, $"P{handle}", new RecordingNetworkClient(handle))
			{
				Position = position,
				Vitals = EntityVitals.FromMax(100000, 0, 100000)
			};
		}
	}
}
