using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     The Chamber of Lost Dreams bosses (map 6427): their lines, waves, openers and area casts, against what one
	///     level 80 raid capture shows.
	/// </summary>
	public sealed class RaidBossTests
	{
		private const uint Saddur = 20930;
		private const uint Strom = 20931;
		private const uint Mithrelle = 20929;
		private const uint TheEntity = 20915;

		// Saddur's pull line, as one raid member's client was sent it (the carrier length aside): the stock-phrase scry
		// script naming Saddur (121754) and phrase 21, framed to that member. [V1: a level 80 conqueror raid capture,
		// map 6427, frame 3084.]
		[Fact]
		public void ABossLine_IsTheCapturedStockphraseScript()
		{
			Assert.Equal(
				"f508f4c10000c35003b21e1800000007e20000d00c00000000000000040000000000000001000000000000000100000009004143bb0035536f75726365436861723d35303030303a3132313735343b53746f636b7068726173654e723d32313b5573653344566f6963653d300000000000",
				Convert.ToHexString(EncounterService.BossLineRecord(0x03b21e18, 121754, 21)).ToLowerInvariant());
		}

		[Fact]
		public void ThePull_StartsTheFight_AndSpeaksThePullLine()
		{
			var (world, boss, _) = Fight(Saddur, playerDistance: 2f);

			var effects = world.Tick(0.25);

			Assert.NotNull(boss.BossFight);
			Assert.Contains(effects, e => e.Type == WorldTickEffectType.BossScriptSteps && e.Entity == boss);
			Assert.Equal([new BossStep.Speak(21)], boss.BossSteps);
		}

		[Fact]
		public void AnOpener_WaitsItsCapturedFirstSeconds()
		{
			var (world, _, _) = Fight(Saddur, playerDistance: 2f);

			var begins = Enumerable.Range(1, 200)
				.SelectMany(i => world.Tick(0.5).Where(e => e.Type == WorldTickEffectType.NpcCastAttackBegin)
					.Select(e => (At: i * 0.5, Spell: e.Entity.CastInFlight!.Cast.SpellBaseId)))
				.ToList();

			// Slaver's Backhand 15 s in and 26.7 s apart; Hopeless Reality 70 s in, or as soon after as the Backhand begun
			// at 68.4 s has landed.
			Assert.Equal(15.0, begins.First(b => b.Spell == CreatureKits.SlaversBackhand.SpellBaseId).At, 0.5);
			Assert.InRange(begins.First(b => b.Spell == CreatureKits.HopelessReality.SpellBaseId).At, 70.0, 73.0);
			Assert.Equal(4, begins.Count(b => b.Spell == CreatureKits.SlaversBackhand.SpellBaseId));
		}

		[Fact]
		public void TheEntity_BringsAYagTrio_OneSecondIn_ThenEveryHundredTwentyFourAndAHalfSeconds_AtTheNextSpot()
		{
			var script = CreatureKits.For(TheEntity)!.Script!;
			var fight = new BossFight();
			var steps = new Queue<BossStep>();

			fight.Advance(script, 1.0, steps);
			Assert.Equal([new BossStep.Speak(27), new BossStep.Wave(0)], steps);

			steps.Clear();
			fight.Advance(script, 124.0, steps);
			Assert.Empty(steps);
			fight.Advance(script, 0.5, steps);
			Assert.Equal([new BossStep.Speak(27), new BossStep.Wave(1)], steps);

			var wave = script.Wave!;
			Assert.Equal([21042u, 21043u, 21044u], wave.TemplateIds);
			Assert.Equal(new Vector3(811f, 267f, 246f), wave.SpotFor(0, 2));
			Assert.Equal(new Vector3(795f, 267f, 193f), wave.SpotFor(1, 0));
			Assert.Equal(new Vector3(811f, 267f, 246f), wave.SpotFor(3, 1));
		}

		[Fact]
		public void Mithrelle_BringsFourChillCrawlers_OneAtEachSpot()
		{
			var script = CreatureKits.For(Mithrelle)!.Script!;
			var fight = new BossFight();
			var steps = new Queue<BossStep>();

			fight.Advance(script, 3.0 + 51.5, steps);

			Assert.Equal([new BossStep.Wave(0), new BossStep.Wave(1)], steps);
			Assert.Equal(4, script.Wave!.TemplateIds.Count);
			Assert.Equal(4, Enumerable.Range(0, 4).Select(i => script.Wave.SpotFor(0, i)).Distinct().Count());
		}

		[Fact]
		public void Strom_SpeaksHisSecondLine_NinetyEightSecondsIn()
		{
			var script = CreatureKits.For(Strom)!.Script!;
			var fight = new BossFight();
			var steps = new Queue<BossStep>();

			fight.Advance(script, 97.9, steps);
			Assert.Empty(steps);
			fight.Advance(script, 0.2, steps);
			Assert.Equal([new BossStep.Speak(24)], steps);
		}

		[Fact]
		public void AWipe_SpeaksTheWipeLine_TakesTheAddsAway_AndResetsTheOpeners()
		{
			var (world, boss, player) = Fight(TheEntity, playerDistance: 30f);
			world.Tick(0.25);
			boss.BossSteps.Clear();

			player.Position = new Vector3(400f, 0, 0); // out of its reach: the raid is gone
			world.Tick(0.25);

			Assert.Null(boss.BossFight);
			Assert.Equal([new BossStep.Speak(29), new BossStep.Reset()], boss.BossSteps);
			Assert.Empty(boss.CastCooldowns);
		}

		[Fact]
		public void ABossDeath_EndsTheFight_AndBringsInWhatItsDeathBrings()
		{
			var (world, boss, _) = Fight(Mithrelle, playerDistance: 10f);
			world.Tick(0.25);
			boss.BossSteps.Clear();

			boss.Vitals!.ApplyHealthDelta(-(int)boss.Vitals.Health);
			world.Tick(0.25);

			Assert.Null(boss.BossFight);
			Assert.Equal([new BossStep.Died()], boss.BossSteps);
			Assert.Equal(20933u, CreatureKits.For(Mithrelle)!.Script!.DeathSpawns!.Single().TemplateId); // Lu Zhi
		}

		[Fact]
		public void EveryEffectABossDeathQueues_IsCarriedOut_ThoughTheBossIsDead()
		{
			var (world, boss, _) = Fight(Mithrelle, playerDistance: 10f);
			world.Tick(0.25);

			boss.Vitals!.ApplyHealthDelta(-(int)boss.Vitals.Health);
			var steps = world.Tick(0.25).Where(e => e.Entity == boss && e.Type == WorldTickEffectType.BossScriptSteps).ToList();

			Assert.NotEmpty(steps);
			Assert.All(steps, e => Assert.True(WorldSimulation.OutlivesItsCreature(e.Type)));
			Assert.True(WorldSimulation.OutlivesItsCreature(WorldTickEffectType.EncounterReset));
			Assert.False(WorldSimulation.OutlivesItsCreature(WorldTickEffectType.NpcAttack));
			Assert.False(WorldSimulation.OutlivesItsCreature(WorldTickEffectType.NpcPatrol));
		}

		[Fact]
		public void TheRaidsAddsAndLuZhi_StandNowhereUntilTheirFightPutsThemThere()
		{
			var summoned = CreatureKits.SummonedTemplateIds.ToHashSet();

			Assert.Subset(summoned, new HashSet<uint> { 21034, 21042, 21043, 21044, 20933 });
			Assert.DoesNotContain(Saddur, summoned);
		}

		[Fact]
		public void ABurstRoundTheCaster_HitsEveryLivingPlayerWithinItsRadius()
		{
			var boss = WorldEntity.ForNpc(1, 6427, Vector3.Zero, Quaternion.Identity, "Saddur", EntityVitals.FromMax(500, 0, 500), Saddur);
			var near = Player(2, 10f);
			var far = Player(3, 40f);
			var dead = Player(4, 5f);
			dead.Vitals!.ApplyHealthDelta(-(int)dead.Vitals.Health);

			var hit = NpcCombatService.Victims(boss, near, [near, far, dead], CreatureKits.HopelessReality).ToList();

			Assert.Equal([near], hit);
		}

		[Fact]
		public void ACastAtATarget_WithAnArea_HitsThePlayersRoundTheTarget()
		{
			var boss = WorldEntity.ForNpc(1, 6427, Vector3.Zero, Quaternion.Identity, "The Entity", EntityVitals.FromMax(500, 0, 500), TheEntity);
			var target = Player(2, 50f);
			var beside = Player(3, 55f);
			var nearBoss = Player(4, 2f);

			var hit = NpcCombatService.Victims(boss, target, [target, beside, nearBoss], CreatureKits.WrathOfTheEntity).ToList();

			Assert.Equal([target, beside], hit);
		}

		[Fact]
		public void ATacticOnItself_HitsNoOne_AndNeedsNoRange()
		{
			var boss = WorldEntity.ForNpc(1, 6427, Vector3.Zero, Quaternion.Identity, "Strom", EntityVitals.FromMax(500, 0, 500), Strom);
			var target = Player(2, 2f);

			Assert.Empty(NpcCombatService.Victims(boss, target, [target], CreatureKits.TacticDefense));
			// The Entity holds at its one cast at a target, Wrath of the Entity, not at a cast on itself.
			Assert.Equal(CreatureKits.WrathOfTheEntity.Range, CreatureKits.For(TheEntity)!.CastRange);
		}

		private static WorldEntity Player(uint handle, float x)
		{
			return new WorldEntity(handle, 6427, true, $"P{handle}", null!)
			{
				Position = new Vector3(x, 0, 0),
				Vitals = EntityVitals.FromMax(100, 0, 100)
			};
		}

		private static (WorldState World, WorldEntity Boss, WorldEntity Player) Fight(uint template, float playerDistance)
		{
			var world = new WorldState();
			var zone = world.ZoneFor(6427);
			var boss = WorldEntity.ForNpc(1, 6427, Vector3.Zero, Quaternion.Identity, "Boss", EntityVitals.FromMax(500, 0, 500), template);
			boss.Hostile = true;
			boss.SightRange = 40f;
			zone.Add(boss);
			var player = Player(2, playerDistance);
			zone.Add(player);
			return (world, boss, player);
		}
	}
}
