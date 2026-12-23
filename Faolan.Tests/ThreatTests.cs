using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Faolan.Core.Database.Tables;
using Faolan.Core.Rdb;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Xunit;

namespace Faolan.Tests
{
	// A creature fights whoever tops its threat list. The rules are retail's threat meter's: the target held the top
	// total in 2,108 of 2,129 raid-boss snapshots, and a taunt's threat fades to nothing.
	public class ThreatTests
	{
		private const uint Tank = 2;
		private const uint Mage = 3;
		private const uint Pet = 4;

		[Fact]
		public void Top_IsTheHighestTotal_AndATieStaysWithTheCurrentTarget()
		{
			var threat = new ThreatList();
			threat.AddDamage(Tank, 100);
			threat.AddDamage(Mage, 100);

			Assert.Equal(Tank, threat.Top(_ => true, Tank));
			Assert.Equal(Mage, threat.Top(_ => true, Mage));

			threat.AddDamage(Mage, 1); // no margin: retail turned with the new target under 10% ahead in 57 of 118 switches
			Assert.Equal(Mage, threat.Top(_ => true, Tank));
			Assert.Equal(Tank, threat.Top(h => h != Mage, Mage));
		}

		[Fact]
		public void APetsDamage_IsWorthAQuarterOfAPlayers()
		{
			var threat = new ThreatList();
			threat.AddDamage(Tank, 40);
			threat.AddDamage(Pet, 40, byPet: true);

			Assert.Equal(4000, threat.Total(Tank));
			Assert.Equal(1000, threat.Total(Pet));
		}

		[Fact]
		public void TemporaryThreat_Fades_WhileDamageStays()
		{
			var threat = new ThreatList();
			threat.AddDamage(Tank, 10);
			threat.Add(Tank, 1_000_000, temporary: true);

			threat.Advance(1);
			Assert.Equal(1000 + 835_000, threat.Total(Tank), 3);

			for (var i = 0; i < 1000; i++)
				threat.Advance(0.1);
			Assert.Equal(1000, threat.Total(Tank));
		}

		[Fact]
		public void Steps_MoveOnePlace_AndToTheTop()
		{
			var threat = new ThreatList();
			threat.AddDamage(1, 10);
			threat.AddDamage(Tank, 20);
			threat.AddDamage(Mage, 30);

			threat.StepUp(1);
			Assert.Equal([Mage, 1u, Tank], Order(threat));
			threat.StepToTop(Tank);
			Assert.Equal([Tank, Mage, 1u], Order(threat));
			threat.StepDown(Tank);
			Assert.Equal([Mage, Tank, 1u], Order(threat));

			// The first and the last have nowhere to go, and a detaunt puts nobody on the list.
			threat.StepUp(Mage);
			threat.StepDown(1);
			threat.Add(9, -500, temporary: false);
			Assert.Equal([Mage, Tank, 1u], Order(threat));
		}

		[Fact]
		public void AMob_TurnsOnWhoeverHurtsItMost_NotOnWhoeverStandsNearest()
		{
			var (world, npc, tank, mage) = Fight();
			world.Tick(0.1);
			Assert.Same(tank, npc.AggroTarget); // nobody has hit it: the one it noticed first

			npc.Threat.AddDamage(Mage, 50);
			var turned = Assert.Single(world.Tick(0.1), e => e.Type == WorldTickEffectType.NpcTargetChanged);
			Assert.Same(mage, turned.Target);
			Assert.Same(mage, npc.AggroTarget);

			npc.Threat.AddDamage(Tank, 40);
			Assert.DoesNotContain(world.Tick(0.1), e => e.Type == WorldTickEffectType.NpcTargetChanged);
			npc.Threat.AddDamage(Tank, 20);
			Assert.Same(tank, Assert.Single(world.Tick(0.1), e => e.Type == WorldTickEffectType.NpcTargetChanged).Target);
		}

		[Fact]
		public void WhenItsTargetDies_ItTurnsOnTheNext_AndLetsTheDeadPlayerGo()
		{
			var (world, npc, tank, mage) = Fight();
			npc.Threat.AddDamage(Tank, 50);
			npc.Threat.AddDamage(Mage, 10);
			world.Tick(0.1);
			Assert.Same(tank, npc.AggroTarget);

			tank.Vitals!.ApplyHealthDelta(-100);
			var effects = world.Tick(0.1);

			Assert.Same(mage, npc.AggroTarget);
			Assert.True(npc.InCombat);
			Assert.False(npc.Route.Returning);
			Assert.False(npc.Threat.Contains(Tank));
			Assert.Same(tank, Assert.Single(effects, e => e.Type == WorldTickEffectType.NpcAggroReleased).Target);
		}

		// Each player whose client was put in combat is owed one release, or it stays there.
		[Theory]
		[InlineData(true)]
		[InlineData(false)]
		public void TheEndOfAFight_ReleasesEveryPlayerItTurnedOn(bool killed)
		{
			var (world, npc, tank, mage) = Fight();
			world.Tick(0.1);
			npc.Threat.AddDamage(Mage, 50);
			world.Tick(0.1);

			if (killed)
			{
				npc.Vitals.ApplyHealthDelta(-1000);
				npc.MarkDead();
			}
			else
				npc.Position = new Vector3(500, 0, 0);

			var released = world.Tick(0.1).Where(e => e.Type is WorldTickEffectType.NpcAggroReleased or WorldTickEffectType.NpcExitCombat).Select(e => e.Target).ToList();
			Assert.Equal(2, released.Count);
			Assert.Contains(tank, released);
			Assert.Contains(mage, released);
			Assert.Equal(0, npc.Threat.Count);
			Assert.Empty(npc.AggroSentTo);
		}

		[Fact]
		public void APetOnTopOfTheList_IsPassedOverForAPlayer()
		{
			var (world, npc, tank, _) = Fight();
			world.Tick(0.1);
			npc.Threat.AddDamage(Pet, 1000, byPet: true);
			npc.Threat.AddDamage(Tank, 1);
			world.Tick(0.1);
			Assert.Same(tank, npc.AggroTarget);
		}

		[Fact]
		public void Goad_TakesTheMob_AndItReturnsToTheMageOnceTheTauntHasFaded()
		{
			var (world, npc, tank, mage) = Fight();
			world.Tick(0.1);
			npc.Threat.AddDamage(Mage, 1000);
			world.Tick(0.1);
			Assert.Same(mage, npc.AggroTarget);

			// Goad's own record (3478910): 1,000,000 of threat kind 6.
			Assert.True(SpellThreatService.Apply(npc.Threat, npc, Tank, Change(GameActionTypes.HateValueAdd, 1_000_000, 6), 0));
			world.Tick(0.1);
			Assert.Same(tank, npc.AggroTarget);

			for (var i = 0; i < 200; i++)
				world.Tick(0.1);
			Assert.Same(mage, npc.AggroTarget);
		}

		[Fact]
		public void AForcedEngage_HoldsTheMobWhateverTheListSays_UntilItRunsOut()
		{
			var (world, npc, tank, mage) = Fight();
			npc.Threat.AddDamage(Mage, 1000);
			world.Tick(0.1);

			Assert.True(SpellThreatService.Apply(npc.Threat, npc, Tank, Change(GameActionTypes.OverrideMostHatedTarget), 3500));
			world.Tick(0.1);
			Assert.Same(tank, npc.AggroTarget);

			npc.ForcedTarget = (Tank, DateTimeOffset.UtcNow.AddSeconds(-1));
			world.Tick(0.1);
			Assert.Same(mage, npc.AggroTarget);

			// The same element on a spell with no duration holds nobody.
			Assert.False(SpellThreatService.Apply(npc.Threat, npc, Tank, Change(GameActionTypes.OverrideMostHatedTarget), 0));
			Assert.Null(npc.ForcedTarget);
		}

		[Theory]
		[InlineData(50, 0.5)] // Detaunt (-50%)
		[InlineData(125, 1.25)] // Taunt (+25%)
		[InlineData(0, 0)] // Detaunt (Clear)
		[InlineData(-50, 0.5)] // Dark Meditation, which Misdirection casts: "by 50%"
		public void HateModify_ScalesWhatIsThere(int amount, double left)
		{
			var npc = Mob();
			npc.Threat.AddDamage(Mage, 10);
			SpellThreatService.Apply(npc.Threat, npc, Mage, Change(GameActionTypes.HateModify, amount, -1), 0);
			Assert.Equal(1000 * left, npc.Threat.Total(Mage), 6);
			Assert.True(npc.Threat.Contains(Mage));
		}

		private static SpellHateEffect Change(uint kind, int amount = 0, int type = -1)
		{
			return new SpellHateEffect { Kind = kind, Amount = amount, HateType = type };
		}

		private static uint[] Order(ThreatList threat)
		{
			return threat.Handles.OrderByDescending(threat.Total).ToArray();
		}

		// A mob with the tank beside it and the mage further off, both in its sight.
		private static (WorldState World, WorldEntity Npc, WorldEntity Tank, WorldEntity Mage) Fight()
		{
			var world = new WorldState();
			var npc = Mob();
			var tank = Player(Tank, 2);
			var mage = Player(Mage, 10);
			foreach (var e in new List<WorldEntity> { npc, tank, mage })
				world.Place(e, 4010, e.Position, Quaternion.Identity);
			return (world, npc, tank, mage);
		}

		private static WorldEntity Mob()
		{
			var npc = WorldEntity.ForNpc(1, 4010, Vector3.Zero, Quaternion.Identity, "Mob", EntityVitals.FromMax(1000, 0, 1000));
			npc.Hostile = true;
			return npc;
		}

		private static WorldEntity Player(uint handle, float x)
		{
			return new WorldEntity(handle, 4010, true, $"P{handle}", null!) { Position = new Vector3(x, 0, 0), Vitals = EntityVitals.FromMax(100, 0, 100) };
		}
	}
}
