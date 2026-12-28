using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Extensions;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     The Slithering Chaos (map 3078) and Palace of Cetriss (map 3082) bosses: the line voice, the chain of bosses
	///     each death brings in, and the casts whose effect lands on the target.
	/// </summary>
	public sealed class T6RaidBossTests
	{
		private const uint HallZealot = 22781;
		private const uint AvatarFirstForm = 21306;
		private const uint AvatarSecondForm = 21311;
		private const uint AvatarLastForm = 21319;
		private const uint LadyZelandra = 21862;
		private const uint TheWhisperer = 22211;
		private const uint DesertRaiderSagaris = 22235;
		private const uint CourtyardLotus = 22270;
		private const uint Cetriss = 22216;
		private const uint Neesa = 21863;
		private const uint EthramFal = 22217;

		// Lady Zelandra's pull line, as one raid member's client was sent it (the carrier length aside): the
		// npc-specific stock-phrase script naming her (409129) and npc_specific_stock_10, framed to that member.
		// [V1: a level 80 Palace of Cetriss raid capture, map 3082, frame 66026.]
		[Fact]
		public void AnNpcSpecificLine_IsTheCapturedScript()
		{
			Assert.Equal(
				"f508f4c10000c350012fa48a00000007e20000d00c000000000000000400000000000000010000000000000001000000090030e428003e536f756e64536f757263654e50433d35303030303a3430393132393b53746f636b706872617365313d6e70635f73706563696669635f73746f636b5f31300000000000",
				Convert.ToHexString(EncounterService.BossLineRecord(0x012fa48a, 409129, 10, BossVoice.NpcSpecific)).ToLowerInvariant());
		}

		[Fact]
		public void Zelandra_SpeaksHerLineByName_OnThePull()
		{
			var (world, boss, _) = Fight(LadyZelandra, playerDistance: 2f);

			world.Tick(0.25);

			Assert.Equal([new BossStep.Speak(10)], boss.BossSteps);
			Assert.Equal(BossVoice.NpcSpecific, CreatureKits.For(LadyZelandra)!.Script!.Voice);
		}

		[Fact]
		public void ABossRetailNeverHeardSpeak_StartsItsFightInSilence()
		{
			var (world, boss, _) = Fight(AvatarSecondForm, playerDistance: 1f);

			world.Tick(0.25);

			Assert.NotNull(boss.BossFight);
			Assert.Empty(boss.BossSteps);
		}

		// How long after the death each comes in, as the captures show: the Avatar's forms 6 and 11 s after, Cetriss 97 s
		// after the Lotus, the rest in the frame of the death.
		[Theory]
		[InlineData(HallZealot, AvatarFirstForm, 6.0)]
		[InlineData(AvatarFirstForm, 22782u, 0.0)] // the Avatar's Treasures
		[InlineData(AvatarSecondForm, 22783u, 0.0)]
		[InlineData(AvatarSecondForm, AvatarLastForm, 11.0)]
		[InlineData(AvatarLastForm, 22784u, 0.0)]
		[InlineData(TheWhisperer, DesertRaiderSagaris, 0.0)]
		[InlineData(CourtyardLotus, Cetriss, 97.0)]
		[InlineData(Cetriss, EthramFal, 0.0)]
		[InlineData(14680u, 12512u, 1.0)] // the Pyramid of the Ancients: the Oracle of Derketo, then Lord Atum-Keket
		public void EachDeath_BringsInWhatComesNext_AfterItsDelay(uint dies, uint comes, double delaySeconds)
		{
			var spawn = Assert.Single(CreatureKits.For(dies)!.Script!.DeathSpawns!, d => d.TemplateId == comes);
			Assert.Equal(delaySeconds, spawn.DelaySeconds);
		}

		[Fact]
		public void ADelayedDeathSpawn_ComesInOnceItsDelayHasPassed_AndNotTwice()
		{
			var cetriss = CreatureKits.For(CourtyardLotus)!.Script!.DeathSpawns!.Single();
			var pending = new PendingDeathSpawns();

			pending.Add(cetriss, "The Emerald Lotus");
			pending.Add(cetriss, "The Emerald Lotus"); // a second death while the first waits brings no second Cetriss
			Assert.Empty(pending.Advance(96.9));
			Assert.True(pending.Holds(Cetriss));

			var due = pending.Advance(0.2);
			Assert.Equal(cetriss, Assert.Single(due).Spawn);
			Assert.False(pending.Holds(Cetriss));
			Assert.Empty(pending.Advance(1000));
		}

		[Fact]
		public void ATreasureChest_NeverStrikesBack()
		{
			var kit = CreatureKits.For(22784)!;

			Assert.True(kit.Rooted);
			Assert.True(kit.StandOff);
			Assert.Empty(kit.Casts);
		}

		// Every item a boss's bag holds is one the shipped database knows, or the bag would spawn with a hole in it.
		[Fact]
		public async Task EveryBossBagItem_IsAShippedItem()
		{
			uint[] carriers = [22783, 22784, DesertRaiderSagaris, 22212, 22213, CourtyardLotus, Cetriss, EthramFal];
			var ids = carriers.SelectMany(t => BossLoot.For(t)!).Distinct().ToList();
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));

			var known = await db.Items.Where(i => ids.Contains(i.Id)).Select(i => i.Id).ToListAsync(TestContext.Current.CancellationToken);

			Assert.Equal(ids.Order(), known.Order());
		}

		[Fact]
		public void TheBossesADeathBrings_StandNowhereUntilThen()
		{
			var summoned = CreatureKits.SummonedTemplateIds.ToHashSet();

			Assert.Subset(summoned, new HashSet<uint> { AvatarFirstForm, AvatarLastForm, Cetriss, EthramFal, DesertRaiderSagaris, 22782, 22783, 22784 });
			Assert.DoesNotContain(AvatarSecondForm, summoned);
			Assert.DoesNotContain(LadyZelandra, summoned);
			Assert.DoesNotContain(CourtyardLotus, summoned);
		}

		// The Whisperer's orb casts hurt no one themselves: each sends out an orb that goes after a player and bursts,
		// and the burst's records name the orb. The acid and flame orbs are one type (22232), each with its own burst.
		[Fact]
		public void AnOrbCast_SendsOutAnOrb_ThatBurstsOnce()
		{
			foreach (var (cast, burst, type) in new[]
			         {
				         (CreatureKits.AcidLacedOrb, CreatureKits.AcidOrbBurst, 22232u), (CreatureKits.FlameLacedOrb, CreatureKits.FlameOrbBurst, 22232u),
				         (CreatureKits.ChaosLacedOrb, CreatureKits.ChaosOrbBurst, 22234u)
			         })
			{
				Assert.Equal(0, cast.Damage);
				Assert.False(cast.LandsOnTarget);
				Assert.Equal(type, cast.Summon!.TemplateId);
				Assert.Equal(CastSummonPlace.Caster, cast.Summon.Place);
				Assert.Equal([burst], cast.Summon.Kit!.Casts);
				Assert.True(cast.Summon.Kit.SpentAfterCasts);
				Assert.Equal(1, burst.MaxCasts);
			}
		}

		// An orb that reaches its player bursts round itself, hitting everyone within 6, and goes half a second later.
		[Fact]
		public void AnOrb_BurstsOnReachingItsPlayer_AndGoes()
		{
			var world = new WorldState();
			var zone = world.ZoneFor(3082);
			var orb = Boss(22232);
			orb.Kit = CreatureKits.AcidLacedOrb.Summon!.Kit;
			orb.Hostile = true;
			orb.SightRange = 40f;
			zone.Add(orb);
			var player = Player(2, 3f);
			var farther = Player(3, 9f);
			zone.Add(player);
			zone.Add(farther);
			orb.LastAttackerHandle = player.Handle;
			orb.LastCombatAt = DateTimeOffset.UtcNow;

			var effects = Enumerable.Range(0, 6).SelectMany(_ => world.Tick(0.25)).ToList();

			Assert.Single(effects, e => e.Type == WorldTickEffectType.NpcCastAttackBegin && e.Entity == orb);
			Assert.Single(effects, e => e.Type == WorldTickEffectType.NpcCastAttackComplete && e.Entity == orb);
			Assert.NotNull(orb.DespawnAt);
			Assert.Equal([player], NpcCombatService.Victims(orb, player, [player, farther], CreatureKits.AcidOrbBurst).ToList());
		}

		// Shadow Visage carries 52738, and 177217 on its first begin of a fight and after a gap past 35 s: 8 and 4 of
		// the 12 captured begins, the two later 177217 ones 40 and 45 s after the last.
		[Fact]
		public void ShadowVisage_OpensOnItsOtherAnimation()
		{
			var visage = CreatureKits.ShadowVisage;

			Assert.Equal(177217u, visage.ActionFor(0, 0));
			Assert.Equal(52738u, visage.ActionFor(1, 28.0));
			Assert.Equal(177217u, visage.ActionFor(3, 40.0));
		}

		[Fact]
		public void Neesa_OpensHerFightOnTheOtherAnimation()
		{
			var (world, boss, _) = Fight(Neesa, playerDistance: 1f);

			for (var i = 0; i < 8 && boss.CastInFlight?.Cast.SpellBaseId != CreatureKits.ShadowVisage.SpellBaseId; i++)
				world.Tick(0.25);

			Assert.Equal(177217u, boss.CastInFlight!.Cast.ActionId);
			Assert.Equal(1, boss.CastsMade[CreatureKits.ShadowVisage]);
		}

		// Abject Darkness hurts no one itself: it leaves a void where the player it is fighting stands.
		[Fact]
		public void AbjectDarkness_LeavesAVoidWhereItsTargetStands()
		{
			var (world, boss, player) = Fight(AvatarFirstForm, playerDistance: 1f);

			var summons = new List<BossStep.Summon>();
			for (var t = 0; t < 40; t++)
			{
				world.Tick(0.5);
				while (boss.BossSteps.TryDequeue(out var step))
					if (step is BossStep.Summon summon)
						summons.Add(summon);
			}

			Assert.Contains(summons, s => s.What.TemplateId == 21307 && s.Position == player.Position);
			Assert.Equal(0, CreatureKits.AbjectDarkness.Damage);
		}

		// A creature a cast left behind pulses its aura for its whole life, fighting or not: an Acid Pool every 0.5 s
		// from 0.7 s after it appears.
		[Fact]
		public void APool_PulsesEveryHalfSecond()
		{
			var world = new WorldState();
			var zone = world.ZoneFor(3082);
			var pool = WorldEntity.ForNpc(1, 3082, Vector3.Zero, Quaternion.Identity, "Acid Pool", EntityVitals.FromMax(500, 0, 500), 22230);
			pool.DespawnAt = DateTimeOffset.UtcNow.AddMinutes(1);
			pool.AuraCooldown = pool.Kit!.Aura!.FirstSeconds;
			zone.Add(pool);

			var pulses = Enumerable.Range(0, 10).Sum(_ => world.Tick(0.5).Count(e => e.Type == WorldTickEffectType.NpcAuraPulse && e.Entity == pool));

			Assert.Equal(9, pulses); // 1.0, 1.5 ... 5.0 s
		}

		// The Yothians breathe three times 13.4 s apart, then wait for the next burst 153 s after the last one opened.
		[Fact]
		public void TheYothiansBreath_ComesInBurstsOfThree()
		{
			var breath = CreatureKits.AcidBreath;

			Assert.Equal(13.4, breath.CooldownAfter(1), 3);
			Assert.Equal(13.4, breath.CooldownAfter(2), 3);
			Assert.Equal(153.0 - 2 * 13.4, breath.CooldownAfter(3), 3);
		}

		// Igneous's clock: six pairs of sand storms only, and Visceratus in threes 27 s apart, 166 s between threes.
		[Fact]
		public void IgneousHazards_FollowTheCapturedClock()
		{
			var script = CreatureKits.For(22213)!.Script!;
			var steps = new Queue<BossStep>();

			new BossFight().Advance(script, 1000, steps);

			Assert.Equal(6, steps.OfType<BossStep.Hazard>().Count(h => h.Index == 2));
			var visceratus = script.Hazards[3];
			Assert.Equal([287.3, 314.3, 341.3, 453.3], Enumerable.Range(0, 4).Select(i => Math.Round(visceratus.TimeOf(i), 1)));
		}

		// A kit's casts are static fields: one declared below the kit that lists it is still null when the kit is built.
		[Theory]
		[InlineData(22210u)]
		[InlineData(22209u)]
		[InlineData(22212u)]
		[InlineData(22213u)]
		[InlineData(21863u)]
		[InlineData(Cetriss)]
		[InlineData(EthramFal)]
		[InlineData(AvatarFirstForm)]
		[InlineData(AvatarSecondForm)]
		[InlineData(AvatarLastForm)]
		public void EveryRaidKit_HasAllItsCasts(uint template)
		{
			var kit = CreatureKits.For(template)!;

			Assert.All(kit.Casts.Concat(kit.Phases.SelectMany(p => p.Casts)), Assert.NotNull);
		}

		// Every creature these raids' bosses bring in - a helper a cast leaves, a hazard on the fight's clock, what a death
		// brings - is a type the shipped database can build.
		[Fact]
		public async Task EverySummonedType_HasAStatCore()
		{
			uint[] bosses = [HallZealot, AvatarFirstForm, AvatarSecondForm, AvatarLastForm, 22210, 22209, TheWhisperer, 22212, 22213, 21863, CourtyardLotus, Cetriss, EthramFal];
			var ids = bosses.Select(t => CreatureKits.For(t)!)
				.SelectMany(k => k.Casts.Concat(k.Phases.SelectMany(p => p.Casts)).Select(c => c.Summon?.TemplateId)
					.Concat(k.Script?.DeathSpawns?.Select(d => (uint?)d.TemplateId) ?? [])
					.Concat(k.Script?.Hazards.SelectMany(h => h.TemplateIds).Select(t => (uint?)t) ?? []))
				.OfType<uint>()
				.Distinct()
				.ToList();
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));

			var built = await db.NpcStatCores.Where(c => ids.Contains(c.NpcTemplateId) && c.Health != null && c.Level != null)
				.Select(c => c.NpcTemplateId).ToListAsync(TestContext.Current.CancellationToken);

			Assert.Empty(ids.Except(built));
		}

		[Fact]
		public void EthramFal_OpensWithViscousSeed()
		{
			var (world, _, _) = Fight(EthramFal, playerDistance: 2f);

			var first = Enumerable.Range(1, 20)
				.SelectMany(_ => world.Tick(0.5).Where(e => e.Type == WorldTickEffectType.NpcCastAttackBegin))
				.Select(e => e.Entity.CastInFlight!.Cast.SpellBaseId)
				.First();

			Assert.Equal(CreatureKits.ViscousSeed.SpellBaseId, first);
		}

		// The Whisperer speaks its approach line to a player who has stood within 50 units for 7.2 s, once, and again
		// after the player has left beyond 60 and come back.
		[Fact]
		public void TheWhisperer_SpeaksToEachPlayerWhoComesNear()
		{
			var world = new WorldState();
			var zone = world.ZoneFor(3082);
			var boss = Boss(TheWhisperer);
			zone.Add(boss);
			var near = Player(2, 40f);
			var far = Player(3, 55f);
			zone.Add(near);
			zone.Add(far);

			var spoken = new List<BossStep>();
			for (var t = 0; t < 20; t++)
			{
				world.Tick(0.5);
				while (boss.BossSteps.TryDequeue(out var step))
					spoken.Add(step);
			}

			Assert.Equal([new BossStep.SpeakTo(2, 2)], spoken);

			near.Position = new Vector3(70f, 0, 0);
			world.Tick(0.5);
			near.Position = new Vector3(40f, 0, 0);
			for (var t = 0; t < 20; t++)
			{
				world.Tick(0.5);
				while (boss.BossSteps.TryDequeue(out var step))
					spoken.Add(step);
			}

			Assert.Equal(2, spoken.Count(s => s == new BossStep.SpeakTo(2, 2)));
		}

		[Fact]
		public void TheWhisperersApproachLine_IsTheNpcSpecificRecordNamingThePlayer()
		{
			var record = EncounterService.BossLineRecord(0x12fa48a, 399923, 2, BossVoice.NpcSpecific);

			Assert.True(record.AsSpan().IndexOf("SoundSourceNPC=50000:399923;Stockphrase1=npc_specific_stock_02"u8) >= 0);
			Assert.Equal(0x012fa48au, record.ReadU32Be(8)); // the listener the record names
		}

		// 54.1 s into its fight the second Avatar swings and casts its tactics as a second set of spells, and casts no
		// more Smites; its voids go on through the switch on the clock they started on.
		[Fact]
		public void TheSecondAvatar_MovesOnToItsLaterCastsMidFight()
		{
			var (world, _, _) = Fight(AvatarSecondForm, playerDistance: 1f);
			var begun = new List<(double At, uint Spell)>();
			for (var t = 0.5; t <= 90; t += 0.5)
				begun.AddRange(world.Tick(0.5).Where(e => e.Type == WorldTickEffectType.NpcCastAttackBegin).Select(e => (t, e.Entity.CastInFlight!.Cast.SpellBaseId)));

			Assert.Contains(begun, b => b is { Spell: 4928683, At: < 54.1 }); // the opening swing
			Assert.DoesNotContain(begun, b => b is { Spell: 4928683, At: > 54.6 });
			Assert.DoesNotContain(begun, b => b is { Spell: 5064640, At: < 54.1 });
			Assert.Contains(begun, b => b.Spell == 5064640);
			Assert.DoesNotContain(begun, b => b is { Spell: 4928684, At: > 54.6 }); // no Smite after the switch
			Assert.Contains(begun, b => b.Spell == 5065082); // the later Undertow
			Assert.Contains(begun, b => b is { Spell: 4928687, At: > 54.1 }); // the voids go on
		}

		private static WorldEntity Boss(uint template)
		{
			return WorldEntity.ForNpc(1, 3082, Vector3.Zero, Quaternion.Identity, "Boss", EntityVitals.FromMax(500, 0, 500), template);
		}

		private static WorldEntity Player(uint handle, float x)
		{
			return new WorldEntity(handle, 3082, true, $"P{handle}", null!)
			{
				Position = new Vector3(x, 0, 0),
				Vitals = EntityVitals.FromMax(100, 0, 100)
			};
		}

		private static (WorldState World, WorldEntity Boss, WorldEntity Player) Fight(uint template, float playerDistance)
		{
			var world = new WorldState();
			var zone = world.ZoneFor(3082);
			var boss = Boss(template);
			boss.Hostile = true;
			boss.SightRange = 40f;
			zone.Add(boss);
			var player = Player(2, playerDistance);
			zone.Add(player);
			return (world, boss, player);
		}
	}
}
