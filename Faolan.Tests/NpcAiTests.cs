using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Faolan.Core.Database.Tables;
using Faolan.Core.Network.Codecs.World;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Xunit;

namespace Faolan.Tests
{
	// NPC aggro + attack AI on the tick: a living NPC with a player in aggro
	// range swings on a fixed cadence, emitting an NpcAttack effect for the listener to turn into a vitals hit.
	public class NpcAiTests
	{
		// Pulls a mob out to `distance` along +X, lets it go, and returns the mob and what its viewers are sent from then
		// on: each move's record as the broadcaster builds it, null for a stop.
		private static (WorldEntity Npc, List<MoveTaskIIR?> Sent) FightAndLetGo(float distance, bool rooted = false)
		{
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			var npc = NpcTemplate(1, 0, 0);
			npc.Route.SpawnRotation = SpawnFacing;
			if (rooted)
				npc.Kit = new CreatureKit(true, false, 0, []);
			zone.Add(npc);
			var player = Player(2, distance + 1f, 0);
			npc.Position = new Vector3(distance, 0, 0);
			zone.Add(player);
			world.Tick(0.1);
			Assert.True(npc.InCombat);

			zone.Remove(player.Handle);
			var sent = new List<MoveTaskIIR?>();
			for (var i = 0; i < 100; i++)
			{
				foreach (var e in world.Tick(0.1))
				{
					if (e.Entity == npc && e.Type is WorldTickEffectType.NpcMove or WorldTickEffectType.NpcStopped)
						sent.Add(e.Type == WorldTickEffectType.NpcMove ? NpcBroadcaster.MoveRecord(npc) : null);
				}

				if (npc.Route.TargetLostAt != null)
					npc.Route.TargetLostAt = DateTimeOffset.UtcNow.AddSeconds(-WorldState.NpcChaseDeaggroDelaySeconds);
			}

			return (npc, sent);
		}

		private static readonly Quaternion SpawnFacing = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1.2f);

		[Theory]
		[InlineData(20f)] // a walk home of several segments
		[InlineData(1.5f)] // fought beside its spawn: only the last step is left
		public void MobHomeFromAFight_StandsOnItsSpawn_FacingTheSpawnsWay(float distance)
		{
			var (npc, sent) = FightAndLetGo(distance);

			// The last record is retail's own form: an untimed path (header 0x01, no duration pair), then the turn. No stop after.
			var task = sent[^1]?.Task;
			Assert.NotNull(task);
			Assert.Equal([MoveTaskNodes.ModePath, MoveTaskNodes.ModeRotate], task!.Children.Select(c => c.Mode));
			Assert.Equal(0x01, task.Children[0].HeaderFlags);
			Assert.Equal(new[] { SpawnFacing.X, SpawnFacing.Y, SpawnFacing.Z, SpawnFacing.W }.Select(BitConverter.SingleToUInt32Bits), task.Children[1].Vec7[3..]);
			Assert.InRange(Vector3.Distance(npc.Position, npc.Route.SpawnPosition), 0f, 0.05f);
			Assert.False(npc.Route.Returning);
			Assert.False(npc.HomeStepDue);
		}

		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void MobThatNeverLeftItsSpawn_IsSentNothing_AndKeepsItsFacing(bool rooted)
		{
			var (_, sent) = FightAndLetGo(0f, rooted);

			Assert.Empty(sent);
		}

		// The client paces the untimed last leg off the movement mode, so a walker must still be running until it is home.
		[Fact]
		public void Walker_KeepsRunning_UntilTheLastLegHomeIsWalked()
		{
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			var npc = NpcTemplate(1, 0, 0);
			npc.MovementMode = 1;
			zone.Add(npc);
			npc.Position = new Vector3(5f, 0, 0);
			npc.Route.Returning = true;

			for (var i = 0; i < 200 && npc.Route.Returning; i++)
			{
				world.Tick(0.05);
				if (npc.SegmentEnd != null)
					Assert.Equal(2u, npc.CurrentMovementMode);
			}

			Assert.False(npc.Route.Returning);
			Assert.Null(npc.SegmentEnd);
			Assert.InRange(Vector3.Distance(npc.Position, npc.Route.SpawnPosition), 0f, 0.05f);
		}

		[Fact]
		public void ArrivesHome_EndsOnTheTurn_WithNoStop()
		{
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			var npc = NpcTemplate(1, 0, 0);
			npc.Position = new Vector3(WorldState.NpcLeashRange + 5f, 0, 0); // chased out past the leash
			zone.Add(npc);
			zone.Add(Player(2, WorldState.NpcLeashRange + 6f, 0));

			world.Tick(0.5); // flips to returning
			var stopped = false;
			for (var i = 0; i < 400 && npc.Route.Returning; i++)
			{
				foreach (var e in world.Tick(0.5))
					stopped |= e.Type == WorldTickEffectType.NpcStopped && e.Entity == npc;
			}

			Assert.False(npc.Route.Returning);
			Assert.False(stopped, "the turn closes the walk home; retail sends no stop after it");
			Assert.NotNull(npc.MoveTurn);
		}

		[Fact]
		public void AttacksNearestPlayer()
		{
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			var npc = NpcTemplate(1, 0, 0);
			var far = Player(2, 15, 0);
			var near = Player(3, 3, 0);
			zone.Add(npc);
			zone.Add(far);
			zone.Add(near);

			// The engage tick also carries the combat-mode (weapon-draw) effect, so select the attack itself.
			var effects = world.Tick(WorldState.NpcAttackInterval);
			Assert.Same(near, effects.Single(e => e.Type == WorldTickEffectType.NpcAttack).Target);
		}

		[Fact]
		public void Chase_ArrivesInMeleeRangeThenAttacks()
		{
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			var npc = NpcTemplate(1, 0, 0);
			zone.Add(npc);
			zone.Add(Player(2, 8, 0));

			// Several seconds of chasing closes the gap; eventually a swing lands once inside melee range.
			var sawAttack = false;
			for (var i = 0; i < 40 && !sawAttack; i++)
			{
				foreach (var e in world.Tick(0.5))
					sawAttack |= e.Type == WorldTickEffectType.NpcAttack;
			}

			Assert.True(sawAttack);
		}

		[Fact]
		public void DamagedNpc_DoesNotHealWhilePlayerInRange()
		{
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			var npc = NpcTemplate(1, 0, 0);
			npc.Vitals.ApplyHealthDelta(-50);
			zone.Add(npc);
			zone.Add(Player(2, 3, 0)); // still in combat range

			world.Tick(0.1);
			Assert.Equal(50u, npc.Vitals.Health); // still damaged - no leash heal mid-fight
		}

		[Fact]
		public void DamagedNpc_LeashHealsWhenNoPlayerInRange()
		{
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			var npc = NpcTemplate(1, 0, 0);
			npc.Vitals.ApplyHealthDelta(-50); // hurt to 50/100
			zone.Add(npc);
			zone.Add(Player(2, 1000, 1000)); // fled far away

			world.Tick(0.1);
			Assert.Equal(npc.Vitals.MaxHealth, npc.Vitals.Health); // healed back to full
		}

		[Fact]
		public void DeadNpc_DoesNotAttack()
		{
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			var npc = NpcTemplate(1, 0, 0);
			npc.Vitals.ApplyHealthDelta(-100); // dead
			npc.MarkDead();
			zone.Add(npc);
			zone.Add(Player(2, 5, 0));

			// No attack from a corpse (it counts down to respawn instead).
			Assert.DoesNotContain(world.Tick(WorldState.NpcAttackInterval), e => e.Type == WorldTickEffectType.NpcAttack);
		}

		[Fact]
		public void DeadNpc_EmitsNoHeartbeat()
		{
			// A dead NPC awaiting respawn must not heartbeat - its handle is being torn down, and a pulse for a
			// corpse the client is despawning would reference a handle in flux. The emit sits past the IsDead gate.
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			var npc = NpcTemplate(1, 0, 0, hostile: false);
			npc.Vitals.ApplyHealthDelta(-100); // killing blow
			npc.MarkDead();
			zone.Add(npc);

			Assert.DoesNotContain(world.Tick(1.0), e => e.Type == WorldTickEffectType.NpcAmbientAnimation);
		}

		[Fact]
		public void EnterCombat_EffectCarriesAggroTarget()
		{
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			var npc = NpcTemplate(1, 0, 0);
			var player = Player(2, 3, 0);
			zone.Add(npc);
			zone.Add(player);

			// The engage tick emits NpcEnterCombat carrying the aggroed target (so the broadcaster can push HateList/
			// ThreatLevel).
			var enter = world.Tick(WorldState.NpcAttackInterval).Single(e => e.Type == WorldTickEffectType.NpcEnterCombat);
			Assert.Same(player, enter.Target);
		}

		// Aggro reaches as far as the mob's own SightSkill: Tortage's mobs carry 15, and retail's hate-list entries
		// sit a median 14.1u from the player.
		[Theory]
		[InlineData(15f, 14f, true)]
		[InlineData(15f, 17f, false)]
		[InlineData(20f, 17f, true)]
		public void ProximityAggro_ReachesTheMobsSightRange(float sight, float distance, bool engages)
		{
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			var npc = NpcTemplate(1, 0, 0);
			npc.SightRange = sight;
			zone.Add(npc);
			zone.Add(Player(2, distance, 0));

			var entered = world.Tick(WorldState.NpcAttackInterval).Any(e => e.Type == WorldTickEffectType.NpcEnterCombat);
			Assert.Equal(engages, entered);
		}

		// The grey-name gap: retail's mobs never started a fight with a player 8+ levels above them (0 of 211 passes
		// inside sight range, `--report aggro-levels`), and still did at 7 below. An unknown level never gates.
		[Theory]
		[InlineData(5u, 13u, false)] // the level-5 Young Saltwater Crocodile beside a level-13 player: grey
		[InlineData(6u, 13u, true)] // 7 below still aggroes
		[InlineData(13u, 13u, true)]
		[InlineData(0u, 40u, true)]
		[InlineData(5u, 0u, true)]
		public void ProximityAggro_SkipsAPlayerFarAboveTheMob(uint npcLevel, uint playerLevel, bool engages)
		{
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			var npc = NpcTemplate(1, 0, 0);
			npc.Level = npcLevel;
			zone.Add(npc);
			var player = Player(2, 5, 0);
			player.Level = playerLevel;
			zone.Add(player);

			var entered = world.Tick(WorldState.NpcAttackInterval).Any(e => e.Type == WorldTickEffectType.NpcEnterCombat);
			Assert.Equal(engages, entered);
		}

		// Grey is about noticing, not fighting: hit it, or pull its packmate, and it fights like any other mob.
		[Fact]
		public void AGreyMob_StillFightsBackWhenHit_AndAnswersACallForHelp()
		{
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			var hit = NpcTemplate(1, 0, 0);
			hit.Level = 3;
			zone.Add(hit);
			var player = Player(2, 3, 0);
			player.Level = 20;
			player.Vitals = EntityVitals.FromMax(100, 0, 100);
			zone.Add(player);

			world.Tick(WorldState.NpcAttackInterval);
			Assert.False(hit.InCombat);

			hit.LastAttackerHandle = player.Handle; // what a hit records (CombatService.ApplyNpcDamage)
			hit.LastCombatAt = DateTimeOffset.UtcNow;
			world.Tick(0.5);
			Assert.True(hit.InCombat);

		}

		// Grey gates starting a fight, not keeping one: hit once, a grey mob fights on past the irritation memory
		// (NpcIrritationForgetSeconds), which only the player's hits refresh, the way a mob of any level does.
		[Fact]
		public void AGreyMob_KeepsFightingAfterItsLastHitIsForgotten()
		{
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			var npc = NpcTemplate(1, 0, 0);
			npc.Level = 5;
			zone.Add(npc);
			var player = Player(2, 2, 0);
			player.Level = 13;
			player.Vitals = EntityVitals.FromMax(100000, 0, 100000);
			zone.Add(player);

			npc.LastAttackerHandle = player.Handle;
			npc.LastCombatAt = DateTimeOffset.UtcNow;
			world.Tick(0.5);
			Assert.True(npc.InCombat);

			npc.LastCombatAt = DateTimeOffset.UtcNow.AddSeconds(-2 * WorldState.NpcIrritationForgetSeconds); // the hit is long forgotten
			for (var i = 0; i < 10; i++)
				world.Tick(0.5);

			Assert.True(npc.InCombat, "a grey mob in a fight keeps its target once it forgets the last hit");
			Assert.Same(player, npc.AggroTarget);
		}

		// The start-a-fight checks are not re-run to end one (`--report aggro-drops`: retail never let a living player go
		// who had hit the mob in the last 12 s). A player who steps out of the vertical band - down off a bridge - and then
		// past the mob's sight range stays its target; only the leash, death or leaving ends the fight.
		[Fact]
		public void AnEngagedMob_KeepsItsTarget_OutOfTheVerticalBandAndSightRange()
		{
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			var npc = NpcTemplate(1, 0, 0);
			zone.Add(npc);
			var player = Player(2, 5, 0);
			player.Vitals = EntityVitals.FromMax(100000, 0, 100000);
			zone.Add(player);

			world.Tick(WorldState.NpcAttackInterval);
			Assert.True(npc.InCombat);

			player.Position = new Vector3(4, npc.Position.Y - WorldState.NpcAggroVerticalRange - 2, 0); // dropped into a trench
			world.Tick(0.1);
			Assert.True(npc.InCombat, "out of the vertical band");

			player.Position = new Vector3(npc.SightRange + 10, npc.Position.Y, 0); // ran past its sight range, inside the leash
			world.Tick(0.1);
			Assert.True(npc.InCombat, "past its sight range");
			Assert.Same(player, npc.AggroTarget);

			player.Vitals.ApplyHealthDelta(-(int)player.Vitals.MaxHealth); // dead: the fight is over
			world.Tick(0.1);
			Assert.False(npc.InCombat);
		}

		[Fact]
		public void AGreyPackmate_StillAnswersACallForHelp()
		{
			// A level-18 caller sees the level-20 player and engages; its level-3 packmate, too low to notice the
			// player itself and beyond its sight anyway, is pulled in by the call.
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			var caller = NpcTemplate(1, 0, 0);
			caller.Community = 60;
			caller.Level = 18;
			zone.Add(caller);
			var ally = Ally(3, -10);
			ally.Level = 3;
			zone.Add(ally);
			var player = Player(9, 10, 0);
			player.Level = 20;
			zone.Add(player);

			world.Tick(WorldState.NpcAttackInterval);
			world.Tick(0.1);

			Assert.True(caller.InCombat);
			Assert.True(ally.InCombat, "a grey packmate still answers the call");
		}

		[Fact]
		public void SightRange_IsTheSpawnsSightSkill_ElseTheTypes_ElseTheDefault()
		{
			Assert.Equal(10f, WorldState.SightRangeFor(10, 15));
			Assert.Equal(20f, WorldState.SightRangeFor(null, 20));
			Assert.Equal(WorldState.NpcDefaultSightRange, WorldState.SightRangeFor(null, null));
			Assert.Equal(WorldState.NpcDefaultSightRange, WorldState.SightRangeFor(0, null));
		}

		// Social aggro. The player stands 10u east of the caller, so the allies west of it are always beyond their own
		// 15u sight of the player: anything they do is the call, not their own eyes.
		private static (WorldState World, WorldEntity Caller, WorldEntity Player) Pull(params WorldEntity[] allies)
		{
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			var caller = NpcTemplate(1, 0, 0);
			caller.Community = 60;
			zone.Add(caller);
			foreach (var a in allies)
				zone.Add(a);
			var player = Player(9, 10, 0);
			zone.Add(player);
			world.Tick(WorldState.NpcAttackInterval); // the caller engages and calls
			world.Tick(0.1); // the allies answer
			return (world, caller, player);
		}

		private static WorldEntity Ally(uint handle, float x, uint? community = 60)
		{
			var a = NpcTemplate(handle, x, 0);
			a.Community = community;
			return a;
		}

		[Fact]
		public void SocialAggro_AnAllyInSightOfTheCallerJoins()
		{
			var ally = Ally(2, -12);
			var (_, caller, player) = Pull(ally);

			Assert.True(caller.InCombat);
			Assert.True(ally.InCombat, "a same-community mob 12u from the engaged one should join");
			Assert.Same(player, ally.AggroTarget);
		}

		[Fact]
		public void SocialAggro_OutOfSightOfTheCaller_StaysPut()
		{
			var ally = Ally(2, -17); // beyond its 15u sight of the caller
			Pull(ally);
			Assert.False(ally.InCombat);
		}

		[Fact]
		public void SocialAggro_AnotherCommunity_StaysPut()
		{
			var other = Ally(2, -12, community: 317);
			Pull(other);
			Assert.False(other.InCombat);
		}

		[Fact]
		public void SocialAggro_APassiveMob_StaysPut()
		{
			var slave = Ally(2, -8); // 18u from the player, 8u from the fight
			slave.Aggressive = false; // the unarmed Slaves of Acheron stood 3-6u from fights and never joined
			Pull(slave);
			Assert.False(slave.InCombat);
		}

		[Fact]
		public void SocialAggro_IsOneHop()
		{
			var near = Ally(2, -12);
			var far = Ally(3, -24); // in sight of the joiner, not of the caller
			Pull(near, far);
			Assert.True(near.InCombat);
			Assert.False(far.InCombat, "a mob that was called in does not call its own allies");
		}

		[Fact]
		public void SameSide_FallsBackToTheTypeWhenNoCommunityIsStated()
		{
			var a = WorldEntity.ForNpc(1, 4010, Vector3.Zero, Quaternion.Identity, "Boozed Bully", templateId: 7);
			var b = WorldEntity.ForNpc(2, 4010, Vector3.Zero, Quaternion.Identity, "Boozed Bully", templateId: 7);
			var c = WorldEntity.ForNpc(3, 4010, Vector3.Zero, Quaternion.Identity, "Harbor Guard", templateId: 8);
			Assert.True(WorldState.SameSide(a, b));
			Assert.False(WorldState.SameSide(a, c));
		}

		[Fact]
		public void InvisiblePlayer_DrawsNoAggro()
		{
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			zone.Add(NpcTemplate(1, 0, 0));
			var player = Player(2, 3, 0); // right next to a hostile NPC
			player.Invisible = true; // .invisible
			zone.Add(player);

			Assert.Empty(NonHeartbeat(world.Tick(WorldState.NpcAttackInterval))); // no aggro -> no attack/combat effects
		}

		// Retail's `AIDefaults_ChaseDeaggroDelayTime` (5) - a mob that loses its target holds its ground for the
		// delay before turning for home, so stepping out of aggro range and straight back in is one engagement.
		[Fact]
		public void LosingTheTarget_DoesNotTurnForHomeUntilTheDeaggroDelayHasPassed()
		{
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			var npc = NpcTemplate(1, 0, 0); // homes at the origin
			npc.Position = new Vector3(10, 0, 0); // chased out, but well inside the leash
			zone.Add(npc);

			world.Tick(0.5); // no player anywhere: the target is lost, and the clock starts
			Assert.NotNull(npc.Route.TargetLostAt);
			Assert.False(npc.Route.Returning, "a mob that just lost its target should hold its ground, not turn for home");

			// A player walking back into range inside the delay clears the stamp - one engagement, not two.
			var player = Player(2, 11, 0);
			zone.Add(player);
			world.Tick(0.5);
			Assert.Null(npc.Route.TargetLostAt);
			Assert.False(npc.Route.Returning);

			// Gone again, and this time the delay elapses.
			zone.Remove(player.Handle);
			world.Tick(0.5);
			npc.Route.TargetLostAt = npc.Route.TargetLostAt!.Value.AddSeconds(-WorldState.NpcChaseDeaggroDelaySeconds);
			world.Tick(0.5);
			Assert.True(npc.Route.Returning, "past the deaggro delay the mob should head home");
		}

		[Fact]
		public void LeashedNpc_StopsChasingAndReturnsHome()
		{
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			var npc = NpcTemplate(1, 0, 0); // spawns (and homes) at the origin
			npc.Position = new Vector3(WorldState.NpcLeashRange + 5f, 0, 0); // already chased out past the leash
			zone.Add(npc);
			zone.Add(Player(2, WorldState.NpcLeashRange + 6f, 0)); // a player right next to it, well within aggro range

			// First tick past the leash flips it to returning; it then ignores the adjacent player and heads home.
			world.Tick(0.5);
			Assert.True(npc.Route.Returning, "NPC should leash after straying past NpcLeashRange");

			for (var i = 0; i < 400 && npc.Route.Returning; i++)
				world.Tick(0.5);
			Assert.False(npc.Route.Returning);
			Assert.True(npc.Position.X < WorldState.NpcMeleeRange + 0.001f, "NPC returned home, not parked by the player");
		}

		[Fact]
		public void LeashedWalker_RunsHome_AndWalksAgainOnceThere()
		{
			// A patroller walks its beat (mode 1), but a leash sends it home at a run rather than trudging back past the
			// player it gave up on; home again, it walks.
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			var npc = NpcTemplate(1, 0, 0);
			npc.MovementMode = 1;
			npc.Position = new Vector3(WorldState.NpcLeashRange + 5f, 0, 0);
			zone.Add(npc);
			zone.Add(Player(2, WorldState.NpcLeashRange + 6f, 0));

			var turned = world.Tick(0.5);
			Assert.True(npc.Route.Returning);
			Assert.Equal(2u, npc.CurrentMovementMode);
			Assert.Equal(MovementSpeeds.DefaultIdle.Run, npc.MoveSpeed); // the segment home is stepped at the run
			Assert.Contains(turned, e => e.Type == WorldTickEffectType.NpcExitCombat && e.Entity == npc); // viewers told: run

			var toldWalk = false;
			for (var i = 0; i < 400 && !toldWalk; i++)
			{
				foreach (var e in world.Tick(0.5))
					toldWalk |= e.Type == WorldTickEffectType.NpcExitCombat && e.Entity == npc && !npc.Route.Returning;
			}

			Assert.True(toldWalk, "home again, viewers are told it walks");
			Assert.Equal(1u, npc.CurrentMovementMode);
		}

		[Fact]
		public void ANeutralMob_IgnoresAPasserBy_ButFightsBackWhenHit()
		{
			// Yellow (disposition 2) wildlife such as the 4020 scorpions: retail's neutral Spotted Snake never started a
			// fight, but struck back at the player who hit it.
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			var npc = NpcTemplate(1, 0, 0, hostile: false);
			npc.Disposition = WorldEntity.DispositionNeutral;
			zone.Add(npc);
			var player = Player(2, 3, 0);
			player.Vitals = EntityVitals.FromMax(100, 0, 100);
			zone.Add(player);

			world.Tick(0.5);
			Assert.False(npc.InCombat); // standing beside it is not enough

			npc.LastAttackerHandle = player.Handle; // what a hit records (CombatService.ApplyNpcDamage)
			npc.LastCombatAt = DateTimeOffset.UtcNow;
			world.Tick(0.5);
			Assert.True(npc.InCombat);
			Assert.Same(player, npc.AggroTarget);
		}

		[Fact]
		public void AFriendlyNpc_DoesNotFightBack()
		{
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			var npc = NpcTemplate(1, 0, 0, hostile: false); // disposition 0
			zone.Add(npc);
			var player = Player(2, 3, 0);
			player.Vitals = EntityVitals.FromMax(100, 0, 100);
			zone.Add(player);

			npc.LastAttackerHandle = player.Handle;
			npc.LastCombatAt = DateTimeOffset.UtcNow;
			world.Tick(0.5);
			Assert.False(npc.InCombat);
		}

		[Fact]
		public void InAttackRange_TheMobHoldsItsGround_AsTheTargetMovesAroundIt()
		{
			// A target stepping round a mob it is already in reach of does not make it shuffle to a new ring slot: the
			// shuffle reverses its last walk, which in combat starts a walk-back a beast cannot play.
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			var npc = NpcTemplate(1, 0, 0);
			zone.Add(npc);
			var player = Player(2, 2, 0);
			zone.Add(player);
			world.Tick(0.5);
			Assert.True(npc.InCombat);

			foreach (var (x, z) in new[] { (0f, 2f), (-2f, 0.5f), (0.5f, -2f) })
			{
				player.Position = new Vector3(x, 0, z);
				var effects = world.Tick(0.5);
				Assert.DoesNotContain(effects, e => e.Type == WorldTickEffectType.NpcMove && e.Entity == npc);
			}
		}

		[Fact]
		public void AMoveStartingTheTickAStopComesDue_SendsNoStop()
		{
			// The last approach ended and its held stop comes due this tick, but the target has stepped off and the mob
			// sets off again the same tick. The stop is built after the tick from the walk's end, so sending it would
			// put the mob at the end of a segment it has not started, and the walk would snap it back.
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			var npc = NpcTemplate(1, 0, 0);
			npc.StopPending = true;
			npc.ClientWalkRemaining = 0.05;
			zone.Add(npc);
			zone.Add(Player(2, 8, 0));

			var effects = world.Tick(0.1);

			Assert.Contains(effects, e => e.Type == WorldTickEffectType.NpcMove && e.Entity == npc);
			Assert.DoesNotContain(effects, e => e.Type == WorldTickEffectType.NpcStopped && e.Entity == npc);
		}

		[Fact]
		public void LiveNpc_EmitsHeartbeat_OncePerInterval()
		{
			// An ordinary NPC's idle behaviour is the ambient animation, on its own per-entity clock - there is no
			// per-tick heartbeat pulse to fire at all. Non-hostile so no aggro/move effects muddy it.
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			var npc = NpcTemplate(1, 0, 0, hostile: false);
			npc.Presentation.AmbientAnimations = [new AmbientAnimation(62171, 200, 10)];
			zone.Add(npc);

			Assert.Single(world.Tick(1.0), e => e.Type == WorldTickEffectType.NpcAmbientAnimation && e.Entity == npc);
			// ...and the next is not due until this one has finished (2s) plus the pause it then stands for.
			Assert.DoesNotContain(world.Tick(1.0), e => e.Type == WorldTickEffectType.NpcAmbientAnimation);
		}

		[Fact]
		public void NoPlayerInRange_NoAttack()
		{
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			zone.Add(NpcTemplate(1, 0, 0));
			zone.Add(Player(2, 1000, 1000)); // far away

			Assert.Empty(NonHeartbeat(world.Tick(WorldState.NpcAttackInterval * 2)));
		}

		[Fact]
		public void NonHostileNpc_DoesNotAttack()
		{
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			zone.Add(NpcTemplate(1, 0, 0, hostile: false)); // a quest-giver / vendor
			zone.Add(Player(2, 3, 0)); // right next to it

			Assert.Empty(NonHeartbeat(world.Tick(WorldState.NpcAttackInterval)));
		}

		[Fact]
		public void PlayerBeyondMeleeRange_ChasesTowardPlayer()
		{
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			var npc = NpcTemplate(1, 0, 0);
			var player = Player(2, 10, 0); // aggro range (20) but beyond melee (3)
			zone.Add(npc);
			zone.Add(player);

			// The engage tick sends the first chase segment as it starts, alongside the combat-mode (weapon-draw) effect.
			var move = Assert.Single(world.Tick(0.5), e => e.Type == WorldTickEffectType.NpcMove);
			Assert.Same(npc, move.Entity);
			Assert.Same(player, move.Target);
			Assert.Equal(0f, npc.MoveFrom.X); // the segment starts where the NPC stands...
			Assert.True(npc.MoveEnd.X is > 0 and < 10); // ...and runs toward the player, not past them

			// The model then walks it alongside the client.
			world.Tick(0.5);
			Assert.True(npc.Position.X is > 0 and < 10);
		}

		[Fact]
		public void PlayerInMeleeRange_AttacksOnCadence()
		{
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			var npc = NpcTemplate(1, 0, 0);
			var player = Player(2, 2, 0); // within NpcMeleeRange (3)
			zone.Add(npc);
			zone.Add(player);

			// First contact swings immediately (cooldown starts at 0), targeting the player. The same engage tick also
			// emits the combat-mode (weapon-draw) effect, so pick the attack out of the pair.
			var first = world.Tick(0.1);
			var attack = first.Single(e => e.Type == WorldTickEffectType.NpcAttack);
			Assert.Same(npc, attack.Entity);
			Assert.Same(player, attack.Target);

			// Within the interval, no further swing. (The mob may still flush a trailing walk-up step toward contact
			// range - that is an NpcMove, not a swing - so assert on the attack itself, not on emptiness.)
			Assert.DoesNotContain(world.Tick(WorldState.NpcAttackInterval / 2), e => e.Type == WorldTickEffectType.NpcAttack);
			// Once the interval elapses, it swings again.
			Assert.Single(world.Tick(WorldState.NpcAttackInterval), e => e.Type == WorldTickEffectType.NpcAttack);
		}

		[Fact]
		public void PlayerOnDifferentFloor_DrawsNoAggro()
		{
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			zone.Add(NpcTemplate(1, 0, 0));
			// Right above the NPC (1u horizontal) but a storey up - through a floor (the vertical-delta gate).
			var player = new WorldEntity(2, 4010, true, "P2", null!)
			{
				Position = new Vector3(1, WorldState.NpcAggroVerticalRange + 2f, 0)
			};
			zone.Add(player);

			Assert.Empty(NonHeartbeat(world.Tick(WorldState.NpcAttackInterval))); // no aggro across the vertical gap -> no effects
		}

		[Fact]
		public void ResolveNpcAttackDamage_ScalesWithLevel()
		{
			Assert.True(CombatResolver.ResolveNpcAttackDamage(10, 10) > CombatResolver.ResolveNpcAttackDamage(1, 1));
			Assert.Equal(CombatResolver.ResolveNpcAttackDamage(1, 1), CombatResolver.ResolveNpcAttackDamage(0, 0));
		}

		// An NPC's swing must be in the same unit as the pool it lands in. The curve is measured in wire units
		// (level * 100) while every live pool is the /100 display value, so reading it at the wrong scale has a level-1
		// mob swinging 100 into a 63-point pool and a level-3 swinging 300 into a level-1 player's 88, killing on
		// contact. The monotonic-and-floored test above is true on either scale and cannot see it; this pins the ratio
		// instead, which is what retail actually measures (a few percent of a same-level pool per hit).
		[Fact]
		public void ResolveNpcAttackDamage_IsASmallFractionOfASameLevelPool_NotWireUnits()
		{
			Assert.Equal(1u, CombatResolver.ResolveNpcAttackDamage(1, 1)); // display units: 1, not the wire 100

			foreach (var level in new uint[] { 1, 2, 3, 5, 10, 20, 40, 60 })
			{
				var swing = CombatResolver.ResolveNpcAttackDamage(level, level);
				var pool = CombatResolver.NpcMaxHealthForLevel(level);

				// A same-level fight lasts tens of hits, not one. On the wire scale every one of these is >= 100% and
				// the whole range fails, which is the regression this exists to catch. The ceiling is retail's own:
				// level-10 mobs at gap 0-2 land 3.3-8.7% of a same-level pool a hit (`--report npc-damage`, hit%hp).
				Assert.InRange(swing * 100.0 / pool, 0.5, 10.0);
			}
		}

		// The level-gap penalty against a player well above the mob, pinned to retail's measured hits over the per-level
		// line (`--report npc-hit-levels`, `x line`) rather than to the model's own constants - so if the table is ever
		// retuned, this fails against retail, not against a copy of the code.
		[Theory]
		// The beach: ~1.0 at gap 0.
		[InlineData(1u, 1u, 0.8, 1.2)]
		// Gap 5: three templates at level 75 against a level-80 player measure 0.96 / 0.99 - the 2.0x band at half.
		[InlineData(75u, 80u, 0.85, 1.15)]
		// Gap 6: template 15441 at level 74, 0.42 over 11 hits.
		[InlineData(74u, 80u, 0.3, 0.55)]
		// Gap 7 through 21: the floor. 0.10-0.14 over 39 hits and six templates.
		[InlineData(73u, 80u, 0.08, 0.16)]
		[InlineData(70u, 80u, 0.08, 0.16)]
		[InlineData(59u, 80u, 0.08, 0.16)]
		public void ResolveNpcAttackDamage_ReproducesTheMeasuredLevelGapCurve(uint npcLevel, uint playerLevel, double low, double high)
		{
			var line = CombatResolver.NpcAttackDamagePerLevel * npcLevel;
			var actual = CombatResolver.NpcAttackDamageWire(npcLevel, playerLevel);

			Assert.InRange(actual / (double)line, low, high);
		}

		// The gap is a slope, not a cliff at 5: each template against itself at gap 0, levels 6-40, measures 0.90 at
		// gap 1, 0.69 at 3, 0.50 at 5, 0.16 at 6 and 0.04-0.05 from 7 (`--report npc-hit-levels`).
		[Theory]
		[InlineData(12u, 13u, 0.8, 1.0)]
		[InlineData(12u, 15u, 0.6, 0.8)]
		[InlineData(12u, 17u, 0.4, 0.6)]
		[InlineData(12u, 18u, 0.1, 0.3)]
		[InlineData(12u, 19u, 0.02, 0.1)]
		// A mob above the player is not amplified (gaps -1 to -3 sit at 1.7-1.8 x line, the band already).
		[InlineData(42u, 23u, 0.95, 1.05)]
		public void TheLevelGap_IsASlope(uint npcLevel, uint playerLevel, double low, double high)
		{
			var full = CombatResolver.NpcAttackDamageWire(npcLevel, npcLevel);
			var actual = CombatResolver.NpcAttackDamageWire(npcLevel, playerLevel);

			Assert.InRange(actual / (double)full, low, high);
		}

		// The full hit grows faster than the level above the beach. Each row is a level and the full-hit `x line` band
		// `--report npc-hit-levels` measures there (hits at gap 1-5 divided by the gap slope): ~1.0 on the beach, 1.2-1.8
		// (fitted to 1.5 across every bucket) at 9-21, 1.8-2.1 at 22-30, 1.92 at 75, and 2.8-3.1 from 78. The rows at 78-80 include `Wharf Rat
		// Thug` / `Boros` / `Ravenous Crocodile Follower`, all untitled, which is what says the top factor is the band
		// and not a boss multiplier.
		[Theory]
		[InlineData(3u, 0.8, 1.2)]
		[InlineData(10u, 1.3, 1.7)]
		[InlineData(15u, 1.3, 1.7)]
		[InlineData(20u, 1.3, 1.8)]
		[InlineData(25u, 1.7, 2.2)]
		[InlineData(30u, 1.8, 2.2)]
		[InlineData(75u, 1.8, 2.2)]
		[InlineData(78u, 2.5, 3.6)]
		[InlineData(80u, 2.5, 3.6)]
		public void TheFullHit_FollowsTheMeasuredLevelBand(uint npcLevel, double low, double high)
		{
			var line = CombatResolver.NpcAttackDamagePerLevel * npcLevel;
			var actual = CombatResolver.NpcAttackDamageWire(npcLevel, npcLevel);

			Assert.InRange(actual / (double)line, low, high);
		}

		// A beach archer deals about a fifth of what a melee mob of the same level does. Pinned to the three
		// well-sampled bow templates (`Poacher Marksman` 8758 at 0.17 over 31 hits, 13961 at 0.18 over 18, `Bat Pict
		// Archer` 937 at 0.21 over 70 - all level 2-4, at gap 0-1). The ratio is asserted on the wire curve: in display
		// units the floor of 1 swallows it.
		[Theory]
		[InlineData(2u)]
		[InlineData(3u)]
		[InlineData(5u)]
		public void ABeachArcher_DealsAboutAFifthOfAMeleeMob(uint level)
		{
			var melee = CombatResolver.NpcAttackDamageWire(level, level);
			var ranged = CombatResolver.NpcAttackDamageWire(level, level, true);

			Assert.InRange((double)ranged / melee, 0.15, 0.25);
		}

		// Above the beach an archer hits like a swing (`--report npc-hit-levels`: 1.5-2.0x the line at levels 6-40,
		// where melee is 1.3-1.8x). The beach factor applied everywhere made every archer a 1-point hit.
		[Theory]
		[InlineData(6u, 6u)]
		[InlineData(10u, 12u)]
		[InlineData(20u, 20u)]
		[InlineData(80u, 80u)]
		[InlineData(75u, 80u)] // and it composes with the level gap rather than replacing it
		public void AnArcherAboveTheBeach_HitsLikeAMeleeMob(uint npcLevel, uint playerLevel)
		{
			Assert.Equal(CombatResolver.ResolveNpcAttackDamage(npcLevel, playerLevel), CombatResolver.ResolveNpcAttackDamage(npcLevel, playerLevel, true));
		}

		// A low-level archer still lands: a level-3 archer's fifth is 0.57 of a display point, and a hit that lands
		// for 0 reads as a miss.
		[Theory]
		[InlineData(1u)]
		[InlineData(2u)]
		[InlineData(3u)]
		public void ALowLevelRangedMob_StillLandsForAtLeastOne(uint level)
		{
			var ranged = CombatResolver.ResolveNpcAttackDamage(level, level, true);

			Assert.True(ranged >= 1);
			Assert.True(ranged <= CombatResolver.ResolveNpcAttackDamage(level, level));
		}

		// The archetype is read off the item catalog, never off a name: three unrelated bow names, one answer.
		[Theory]
		[InlineData(30017u, 6u, true)] // bow
		[InlineData(30018u, 6u, true)] // crossbow
		[InlineData(30019u, 6u, true)] // thrown
		[InlineData(30011u, 6u, false)] // 1h edge - the common melee case
		[InlineData(30016u, 6u, false)] // polearm
		[InlineData(30017u, 8u, false)] // a bow in the off hand is not what the mob attacks with
		public void NpcWeapon_ReadsTheRangedArchetypeFromTheItemCategory(uint category, uint pos, bool expected)
		{
			var equipment = new[]
			{
				new NpcSpawnEquipment { Pos = pos, Template = 1, Item = new Item { Id = 1, Name = "whatever", SearchCategory = category } }
			};

			Assert.Equal(expected, NpcWeapon.IsRanged(equipment));
		}

		[Fact]
		public void NpcWeapon_AnUnarmedOrAnimalNpc_IsNotRanged()
		{
			Assert.False(NpcWeapon.IsRanged(null));
			Assert.False(NpcWeapon.IsRanged([]));
		}

		// The consequence in the pool the damage actually lands in, rather than a restatement of the table above: a
		// level-80 player wading through level-70 mobs takes fractions of a percent a hit.
		[Fact]
		public void ALevel70Mob_BarelyScratchesALevel80Player()
		{
			var swing = CombatResolver.ResolveNpcAttackDamage(70, 80);
			var pool = CombatResolver.NpcMaxHealthForLevel(80); // a level-80 pool, standing in for the player's

			Assert.InRange(swing * 100.0 / pool, 0.05, 0.5); // fractions of a percent a hit, not ~2%
		}

		[Fact]
		public void Respawn_ResetsToOriginalSpawnPoint()
		{
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			var npc = NpcTemplate(1, 0, 0); // homes at the origin
			npc.Route.RespawnDelaySeconds = 1.0;
			zone.Add(npc);

			// It died well away from its spawn (chased out, killed at range).
			npc.Position = new Vector3(50f, 0, 30f);
			npc.Vitals.ApplyHealthDelta(-100);
			npc.MarkDead();

			var respawned = false;
			for (var i = 0; i < 100 && !respawned; i++)
			{
				foreach (var e in world.Tick(0.5))
					respawned |= e.Type == WorldTickEffectType.NpcRespawned && e.Entity == npc;
			}

			Assert.True(respawned, "a dead NPC should respawn once its delay elapses");
			// It reappears at its original spawn point, not where it was killed.
			Assert.Equal(npc.Route.SpawnPosition, npc.Position);
			Assert.Equal(npc.Route.SpawnPosition, npc.MoveFrom);
		}

		// Retail's opening swing lands a median 0.35 s after the mob's last chase segment (--report npc-first-swing): the
		// run in winds the swing up, so a mob swings the moment it is in reach once an interval has passed since it took
		// the target, rather than standing there for a full interval after arriving.
		[Fact]
		public void AMobThatChased_SwingsOnArrival()
		{
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			var npc = NpcTemplate(1, 0, 0);
			var player = Player(2, 40, 0); // out of sight: the mob idles, which arms its swing timer
			zone.Add(npc);
			zone.Add(player);
			world.Tick(0.1);
			player.Position = new Vector3(14, 0, 0); // inside sight range, well outside melee range

			const double step = 0.1;
			double? arrived = null;
			double? swung = null;
			for (var t = step; t <= 15 && swung == null; t += step)
			{
				var effects = world.Tick(step);
				if (arrived == null && 14 - npc.Position.X <= WorldState.NpcMeleeRange)
					arrived = t;
				if (effects.Any(e => e.Type == WorldTickEffectType.NpcAttack))
					swung = t;
			}

			Assert.NotNull(arrived);
			Assert.NotNull(swung);
			var due = System.Math.Max(arrived!.Value, WorldState.NpcAttackInterval);
			Assert.True(swung <= due + 2 * step, $"arrived at {arrived:F1}s, due at {due:F1}s, but first swung at {swung:F1}s");
		}

		// A target that steps out of reach for a moment and back does not restart the mob's swing timer: it swings on
		// its usual cadence from the last swing.
		[Fact]
		public void AStepOutOfReach_DoesNotRestartTheSwingTimer()
		{
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			var npc = NpcTemplate(1, 0, 0);
			var player = Player(2, 2, 0);
			zone.Add(npc);
			zone.Add(player);

			Assert.Contains(world.Tick(0.1), e => e.Type == WorldTickEffectType.NpcAttack); // the first swing

			player.Position = new Vector3(npc.Position.X + WorldState.NpcMeleeRange + 1, 0, 0); // just out of reach
			Assert.DoesNotContain(world.Tick(0.5), e => e.Type == WorldTickEffectType.NpcAttack);
			player.Position = new Vector3(npc.Position.X + 2, 0, 0); // back in reach

			// 0.5 s out of reach plus 1.6 s back in is past the 2.0 s interval: the swing is due. Re-arming on the
			// out-of-reach tick would hold it until 2.0 s after the return.
			Assert.Contains(world.Tick(1.6), e => e.Type == WorldTickEffectType.NpcAttack);
		}

		// The ambient idle animation fires on each NPC's own clock, so the "no aggro/attack happened" assertions
		// filter it out - they care that no combat effect was produced, not that the tick was silent.
		private static IEnumerable<WorldTickEffect> NonHeartbeat(IReadOnlyList<WorldTickEffect> effects)
		{
			return effects.Where(e => e.Type != WorldTickEffectType.NpcAmbientAnimation);
		}

		[Fact]
		public void KillingItsPlayer_SendsTheMobHome_AndItLeavesThemAloneOnTheWay()
		{
			// A mob that has killed the player it was chasing does not stand over the body: it disengages and goes home,
			// forgetting the grudge, so a player revived nearby is not picked straight back up.
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			var npc = NpcTemplate(1, 0, 0);
			zone.Add(npc);
			var player = Player(2, 15, 0);
			player.Vitals = EntityVitals.FromMax(100, 0, 100);
			zone.Add(player);

			for (var i = 0; i < 20 && Vector3.Distance(npc.Position, player.Position) > WorldState.NpcMeleeRange; i++)
				world.Tick(0.5);
			Assert.True(npc.InCombat);
			npc.LastAttackerHandle = player.Handle;

			player.Vitals.ApplyHealthDelta(-1000);
			world.Tick(0.5);
			Assert.False(npc.InCombat);
			Assert.True(npc.Route.Returning);
			Assert.Null(npc.LastAttackerHandle);

			// Revived where it died: the mob on its way home ignores it.
			player.Vitals.ReviveToFull();
			world.Tick(0.5);
			Assert.False(npc.InCombat);
			Assert.True(npc.Route.Returning);
		}

		[Fact]
		public void ADeadPlayer_DrawsNoAggro()
		{
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			var npc = NpcTemplate(1, 0, 0);
			zone.Add(npc);
			var player = Player(2, 3, 0);
			player.Vitals = EntityVitals.FromMax(100, 0, 100);
			player.Vitals.ApplyHealthDelta(-1000);
			zone.Add(player);

			var effects = world.Tick(0.5);
			Assert.False(npc.InCombat);
			Assert.DoesNotContain(effects, e => e.Type == WorldTickEffectType.NpcAttack);
		}

		private static WorldEntity NpcTemplate(uint handle, float x, float z, bool hostile = true)
		{
			var e = WorldEntity.ForNpc(handle, 4010, new Vector3(x, 0, z), Quaternion.Identity, "Mob", EntityVitals.FromMax(100, 0, 100));
			e.Hostile = hostile;
			return e;
		}

		private static WorldEntity Player(uint handle, float x, float z)
		{
			return new WorldEntity(handle, 4010, true, $"P{handle}", null!)
			{
				Position = new Vector3(x, 0, z)
			};
		}
	}
}
