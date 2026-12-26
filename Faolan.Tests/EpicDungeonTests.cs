using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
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
	///     What the bosses of <see cref="EpicDungeonKits" /> and <see cref="NamedBossKits" /> do beyond beginning and
	///     landing casts: the rite that kills its own caster, channels that pulse or break, and what a cast brings in.
	///     The cast records themselves are held by <see cref="RaidEncounterCaptureTests" />.
	/// </summary>
	public sealed class EpicDungeonTests
	{
		// Maximum health in wire units, from the two bosses' own spawns.
		[Theory]
		[InlineData(0x4F8D0u, 90_871_650L, "e9f241840000c3500004f8d0000000000000000000000000000000000a0000001b00000002f52ad140000000000000c3500004f8d00000000100000000004b35af00000055000000000000000000000000")]
		[InlineData(0x4F8D2u, 106_016_925L, "e9f241840000c3500004f8d2000000000000000000000000000000000a0000001b00000002f35c9ec0000000000000c3500004f8d20000000100000000004b35af00000055000000000000000000000000")]
		public void TheRitesDeath_GoesOutAsRetailSentIt(uint boss, long maxHealth, string expected)
		{
			Assert.Equal(expected, Convert.ToHexStringLower(StatDamageCodec.Build(StatDamages.CreatureOwnDeath(boss, maxHealth, EpicDungeonKits.RitesDeath.SpellBaseId, 85))));
		}

		[Theory]
		[InlineData(21285u, 4826764u)]
		[InlineData(21286u, 4928082u)]
		[InlineData(21287u, 4832563u)]
		[InlineData(21288u, 4932903u)]
		[InlineData(12127u, 4928082u)]
		[InlineData(12128u, 4832563u)]
		[InlineData(10230u, 4826764u)]
		public void EveryHideoutBoss_BeginsItsRite_OnlyAtATenthOfItsHealth(uint template, uint rite)
		{
			var kit = CreatureKits.For(template);
			Assert.NotNull(kit);
			var cast = Assert.Single(kit.Casts.Concat(kit.Phases.SelectMany(p => p.Casts)).Where(c => c.SpellBaseId == rite).Distinct());
			Assert.Equal((10.0, 20.0, 3.0, 30f), (cast.BelowHealthPercent, cast.CastSeconds, cast.ChannelPulse!.IntervalSeconds, cast.ChannelPulse.Area));
			Assert.Same(EpicDungeonKits.RitesDeath, cast.EndsWith);
		}

		[Fact]
		public async Task ARiteThatLands_KillsItsCaster_AndCreditsThePlayer()
		{
			var parts = TestWorld.Build();
			var combat = new NpcCombatService(parts.BuffTicks, NullLogger.Instance);
			var output = new RecordingWorldOutbound();
			combat.BindOutbound(output);
			var boss = Boss(21285);
			var player = Player(2);
			player.Knowledge.Known.Add(1);
			boss.CastResolved = new PendingCast(1, 96, EpicDungeonKits.EpicSethikRite);

			await combat.CompleteCastAttack(boss, player, [player]);

			Assert.Equal(0u, boss.Vitals!.Health);
			Assert.Equal(1u, Assert.Single(output.CreditedDeaths).Npc);
			Assert.Equal([(4826764u, NpcCastPhase.Complete), (4928943u, NpcCastPhase.Begin), (4928943u, NpcCastPhase.Complete), (4928943u, NpcCastPhase.Closed)],
				output.CastAttacks.Select(c => (c.SpellBaseId, c.Phase)));
		}

		[Fact]
		public void TheRite_PulsesSixTimes_InItsTwentySeconds()
		{
			Assert.Equal([3.0, 6.0, 9.0, 12.0, 15.0, 18.0], Pulses(21285, 4826764, 9.0));
		}

		[Fact]
		public void BloodDraw_DrainsTwice_AndNotAsItLands()
		{
			Assert.Equal([2.5, 5.0], Pulses(21914, 5022720, 100.0, NamedBossKits.PrimeApostleBloodDraw));
		}

		[Fact]
		public async Task BloodDraw_DrainsItsTargetAlone()
		{
			var parts = TestWorld.Build();
			var combat = new NpcCombatService(parts.BuffTicks, NullLogger.Instance);
			combat.BindOutbound(new RecordingWorldOutbound());
			var boss = Boss(21914);
			var (target, other) = (Player(2), Player(3));
			target.Knowledge.Known.Add(1);
			other.Knowledge.Known.Add(1);
			boss.CastInFlight = new PendingCast(2, 1, NamedBossKits.PrimeApostleBloodDraw);

			await combat.PulseChannel(boss, [target, other]);

			Assert.Equal(9_999_630u, target.Vitals!.Health);
			Assert.Equal(10_000_000u, other.Vitals!.Health);
		}

		[Fact]
		public void TheZealot_ChangesForm_AsItsFinalEvolutionLands_NotBefore()
		{
			var (world, boss) = Fight(21533);
			world.Tick(0.25);
			boss.Vitals!.Health = (uint)(boss.Vitals.MaxHealth * 0.49);
			double? began = null, changed = null;
			for (var t = 0.25; t < 40 && changed == null; t += 0.25)
			{
				world.Tick(0.25);
				if (began == null && boss.CastInFlight?.Cast.SpellBaseId == 4926430)
					began = t;
				if (boss.BossSteps.Contains(new BossStep.NextForm()))
					changed = t;
			}

			Assert.NotNull(began);
			Assert.Equal(EpicDungeonKits.ZealotFinalEvolution.CastSeconds, changed!.Value - began.Value, 0.3);
		}

		[Fact]
		public void TheZealotsBroodCall_BringsBothItsBroods()
		{
			var summoned = Summons(21533, 40, 100.0);
			Assert.Equal(5, summoned.Count(s => s.What.TemplateId == 11772));
			Assert.Equal(2, summoned.Count(s => s.What.TemplateId == 21529));
		}

		[Fact]
		public void NadjensShards_BringTheFiveDefilersNearestHim()
		{
			var shards = NamedBossKits.NadjenSkeletalShards.Summon!;
			var summoned = Summons(22368, 15, 100.0).Where(s => s.What.TemplateId == shards.TemplateId).Select(s => s.Position).ToList();
			Assert.Equal(shards.Spots.OrderBy(p => Vector2.Distance(new Vector2(p.X, p.Z), Vector2.Zero)).Take(5).ToHashSet(), summoned.ToHashSet());
			Assert.Equal(5, summoned.Count);
		}

		private static List<double> Pulses(uint template, uint spell, double healthPercent, CreatureCastAttack? expected = null)
		{
			if (expected != null)
				spell = expected.SpellBaseId;
			var (world, boss) = Fight(template);
			world.Tick(0.05);
			boss.Vitals!.Health = (uint)(boss.Vitals.MaxHealth * healthPercent / 100);
			var pulses = new List<double>();
			int? began = null;
			for (var tick = 0; tick < 2400; tick++)
			{
				var effects = world.Tick(0.05).Where(e => e.Entity == boss).ToList();
				if (began == null && effects.Any(e => e.Type == WorldTickEffectType.NpcCastAttackBegin) && boss.CastInFlight?.Cast.SpellBaseId == spell)
					began = tick;
				else if (began is { } from)
				{
					pulses.AddRange(effects.Where(e => e.Type == WorldTickEffectType.NpcChannelPulse).Select(_ => Math.Round((tick - from) * 0.05 * 2) / 2));
					if (effects.Any(e => e.Type is WorldTickEffectType.NpcCastAttackComplete or WorldTickEffectType.NpcCastAttackAbort))
						break;
				}
			}

			Assert.NotNull(began);
			return pulses;
		}

		private static List<BossStep.Summon> Summons(uint template, double seconds, double healthPercent)
		{
			var (world, boss) = Fight(template);
			boss.Vitals!.Health = (uint)(boss.Vitals.MaxHealth * healthPercent / 100);
			var summoned = new List<BossStep.Summon>();
			for (var t = 0.0; t < seconds; t += 0.25)
			{
				world.Tick(0.25);
				while (boss.BossSteps.TryDequeue(out var step))
					if (step is BossStep.Summon summon)
						summoned.Add(summon);
			}

			return summoned;
		}

		private static (WorldState World, WorldEntity Boss) Fight(uint template)
		{
			var world = new WorldState();
			var zone = world.ZoneFor(3032);
			var boss = Boss(template);
			boss.Hostile = true;
			boss.SightRange = 40f;
			zone.Add(boss);
			zone.Add(new WorldEntity(2, 3032, true, "P2", null!) { Position = new Vector3(2f, 0, 0), Vitals = EntityVitals.FromMax(10_000_000, 0, 10_000_000) });
			return (world, boss);
		}

		private static WorldEntity Boss(uint template)
		{
			return WorldEntity.ForNpc(1, 3032, Vector3.Zero, Quaternion.Identity, "Boss", EntityVitals.FromMax(10_000_000, 0, 10_000_000), template);
		}

		private static WorldEntity Player(uint handle)
		{
			return new WorldEntity(handle, 3032, true, $"P{handle}", new RecordingNetworkClient(handle))
			{
				Position = new Vector3(2f, 0, 0),
				Vitals = EntityVitals.FromMax(10_000_000, 0, 10_000_000)
			};
		}
	}
}
