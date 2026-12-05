using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Faolan.Core.Database.Tables;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Xunit;

namespace Faolan.Tests
{
	// The live in-memory world model: per-map zones, an entity registry, and
	// the spatial range queries interest management uses to send moves/spawns to nearby players only.
	public class WorldStateTests
	{
		[Fact]
		public void EntitiesInRange_IncludesNpcs_WithinRange()
		{
			var zone = new Zone(2040);
			zone.Add(Player(1, 0, 0));
			zone.Add(NpcTemplate(4, 5, 0));
			zone.Add(NpcTemplate(5, 100, 0));

			var seen = zone.EntitiesInRange(new Vector3(0, 0, 0), 50f).Select(e => e.Handle).OrderBy(h => h).ToArray();

			Assert.Equal(new uint[] { 1, 4 }, seen); // self + near npc; the far npc is out of range
		}

		[Fact]
		public void NextPlayfieldToken_IsMonotonic()
		{
			var world = new WorldState();
			Assert.True(world.NextPlayfieldToken() < world.NextPlayfieldToken());
		}

		[Fact]
		public void Place_AddsToMapZone_AndRelocatesOnMapChange()
		{
			var world = new WorldState();
			var e = Player(1, 0, 0);

			world.Place(e, 2040, new Vector3(10, 0, 10), Quaternion.Identity);
			Assert.Equal(2040u, e.MapId);
			Assert.Equal(1, world.ZoneFor(2040).Count);

			// A map change moves the entity out of the old zone into the new one.
			world.Place(e, 3000, new Vector3(5, 0, 5), Quaternion.Identity);
			Assert.Equal(0, world.ZoneFor(2040).Count);
			Assert.Equal(1, world.ZoneFor(3000).Count);
			Assert.True(world.ZoneFor(3000).TryGet(1, out _));
		}

		[Fact]
		public void PlayersInRange_ReturnsNearbyPlayers_ExcludesSelfFarAndNpcs()
		{
			var zone = new Zone(2040);
			var self = Player(1, 0, 0);
			var near = Player(2, 30, 0); // within 50
			var far = Player(3, 200, 0); // outside 50
			var npc = NpcTemplate(4, 5, 0); // close but not a player
			foreach (var e in new[] { self, near, far, npc })
				zone.Add(e);

			var seen = zone.PlayersInRange(self.Position, 50f, self.Handle).Select(e => e.Handle).OrderBy(h => h).ToArray();

			Assert.Equal(new uint[] { 2 }, seen); // only the near player; self excluded, far out of range, npc filtered
		}

		[Fact]
		public void Remove_TakesEntityOutOfItsZone()
		{
			var world = new WorldState();
			var e = Player(1, 0, 0);
			world.Place(e, 2040, Vector3.Zero, Quaternion.Identity);

			world.Remove(e);

			Assert.Equal(0, world.ZoneFor(2040).Count);
		}

		[Fact]
		public void ResolveEntryInstance_KeepsCopyOnReentry_NewCopyOnMapChange( /* #268 */)
		{
			var world = new WorldState();
			var solo = world.ResolveEntryInstance(null, 4010, MapInstanceMode.Solo);
			var p = Player(1, 0, 0);
			world.Place(p, 4010, solo, p.Position, Quaternion.Identity);

			// Same-map re-entry (respawn/teleport back) keeps the player's existing copy.
			Assert.Equal(solo, world.ResolveEntryInstance(p, 4010, MapInstanceMode.Solo));
			// A different map mints a fresh copy (the old instance id doesn't carry across maps).
			Assert.NotEqual(solo, world.ResolveEntryInstance(p, 5000, MapInstanceMode.Solo));
		}

		// An epic entry never shares a zone with normal players, and the two modes of one map are two copies.
		// Retail's own captured epic re-entry to the map it had just left as normal minted a fresh instance
		// (consecutive playfield tokens), which is exactly the stay-in rule refusing a difficulty mismatch.
		[Fact]
		public void EpicEntry_GetsItsOwnCopy_AndReentryRespectsTheDifficulty()
		{
			var world = new WorldState();

			// A Shared map: normal entry lands in the shared world, an epic one never does.
			Assert.Equal(WorldState.DefaultInstance, world.ResolveEntryInstance(null, 1004, MapInstanceMode.Shared));
			var epic = world.ResolveEntryInstance(null, 1004, MapInstanceMode.Shared, epic: true);
			Assert.NotEqual(WorldState.DefaultInstance, epic);

			// The player stands in their epic copy: an epic re-entry stays, a normal one must not reuse it.
			var p = Player(1, 0, 0);
			world.Place(p, 1004, epic, p.Position, Quaternion.Identity);
			world.ZoneFor(1004, epic).IsEpic = true;
			Assert.Equal(epic, world.ResolveEntryInstance(p, 1004, MapInstanceMode.Shared, epic: true));
			Assert.NotEqual(epic, world.ResolveEntryInstance(p, 1004, MapInstanceMode.Shared));

			// A team's epic copy is bound separately from the same team's normal copy of the same map.
			var teamNormal = world.ResolveEntryInstance(null, 1092, MapInstanceMode.Group, 0x000F08DB);
			var teamEpic = world.ResolveEntryInstance(null, 1092, MapInstanceMode.Group, 0x000F08DB, true);
			Assert.NotEqual(teamNormal, teamEpic);
		}

		// A group map is one copy per team. Retail's own group entry names the team in the PlayfieldProxy's
		// owner slots, so the routing has to be by team id and not by character.
		[Fact]
		public void Group_RoutesTheWholeTeamIntoOneCopy_AndADifferentTeamElsewhere()
		{
			var world = new WorldState();
			var first = world.ResolveEntryInstance(null, 1092, MapInstanceMode.Group, 0x000F08DB);
			Assert.NotEqual(WorldState.DefaultInstance, first); // a group map is always somebody's copy, never shared

			var leader = Player(1, 0, 0);
			world.Place(leader, 1092, first, leader.Position, Quaternion.Identity);

			// A member arriving later joins the team's copy rather than minting a second one...
			var member = Player(2, 1, 0);
			var second = world.ResolveEntryInstance(null, 1092, MapInstanceMode.Group, 0x000F08DB);
			Assert.Equal(first, second);
			world.Place(member, 1092, second, member.Position, Quaternion.Identity);
			Assert.Same(world.ZoneForEntity(leader), world.ZoneForEntity(member));

			// ...while another team gets its own, and a player with no team gets a private copy.
			Assert.NotEqual(first, world.ResolveEntryInstance(null, 1092, MapInstanceMode.Group, 0x00500099));
			Assert.NotEqual(first, world.ResolveEntryInstance(null, 1092, MapInstanceMode.Group));

			// The wire side: the zone knows it is the team's, which is what puts (0xDEA9, teamId) on the proxy.
			Assert.Equal(0x000F08DBu, world.TeamOwning(1092, first));
			Assert.Null(world.TeamOwning(1092, WorldState.DefaultInstance));
		}

		// The lifetime half: "empty = gone". Retail's leave message is "You will be unable to return to this
		// instance", and the part of that which follows from state we hold is that a copy nobody is in is not the
		// team's copy any more.
		[Fact]
		public void Group_EmptyCopyIsGone_AndReentryMintsANewOne()
		{
			var world = new WorldState();
			var instance = world.ResolveEntryInstance(null, 1092, MapInstanceMode.Group, 0x000F08DB);
			var player = Player(1, 0, 0);
			world.Place(player, 1092, instance, player.Position, Quaternion.Identity);

			// Still occupied: the same team comes back to the same copy.
			Assert.Equal(instance, world.ResolveEntryInstance(null, 1092, MapInstanceMode.Group, 0x000F08DB));

			world.Remove(player);
			Assert.NotEqual(instance, world.ResolveEntryInstance(null, 1092, MapInstanceMode.Group, 0x000F08DB));
		}

		[Fact]
		public void Shared_PlacesEveryoneInOneCopy( /* #268 */)
		{
			var world = new WorldState();
			var a = world.ResolveEntryInstance(null, 4010, MapInstanceMode.Shared);
			var b = world.ResolveEntryInstance(null, 4010, MapInstanceMode.Shared);
			Assert.Equal(WorldState.DefaultInstance, a);
			Assert.Equal(WorldState.DefaultInstance, b); // a Shared map always resolves to the one shared copy

			var p1 = Player(1, 0, 0);
			var p2 = Player(2, 1, 0);
			world.Place(p1, 4010, a, p1.Position, Quaternion.Identity);
			world.Place(p2, 4010, b, p2.Position, Quaternion.Identity);

			Assert.Same(world.ZoneForEntity(p1), world.ZoneForEntity(p2)); // same zone object
			Assert.Equal(2, world.ZoneForEntity(p1).Count);
			// and they see each other via interest
			var events = InterestManager.ResolveMove(world.ZoneForEntity(p1), p1, 50f);
			Assert.Contains(events, e => e.Subject.Handle == 2);
		}

		[Fact]
		public void Solo_GivesEachPlayerAPrivateCopy_NoCrossVisibility( /* #268 */)
		{
			var world = new WorldState();
			var i1 = world.ResolveEntryInstance(null, 4010, MapInstanceMode.Solo);
			var i2 = world.ResolveEntryInstance(null, 4010, MapInstanceMode.Solo);
			Assert.NotEqual(WorldState.DefaultInstance, i1);
			Assert.NotEqual(i1, i2); // a fresh private copy per entry

			var p1 = Player(1, 0, 0);
			var p2 = Player(2, 0, 0); // Same position as p1
			world.Place(p1, 4010, i1, p1.Position, Quaternion.Identity);
			world.Place(p2, 4010, i2, p2.Position, Quaternion.Identity);

			Assert.NotSame(world.ZoneForEntity(p1), world.ZoneForEntity(p2));
			Assert.Equal(1, world.ZoneForEntity(p1).Count); // alone in their own copy
			// p1 does not see p2 despite the identical position - different instances.
			var events = InterestManager.ResolveMove(world.ZoneForEntity(p1), p1, 50f);
			Assert.DoesNotContain(events, e => e.Subject.Handle == 2);
		}

		[Fact]
		public void Tick_NpcEngagesAndDisengages_EmitsCombatModeEffects()
		{
			// A hostile NPC with a player in aggro range engages: the tick flips InCombat and emits NpcEnterCombat so the
			// broadcaster can draw the NPC's weapon. When the player leaves range it disengages: InCombat clears
			// and NpcExitCombat is emitted (sheathe). The transition fires once, not every tick.
			var world = new WorldState();
			var npc = WorldEntity.ForNpc(10, 2040, new Vector3(0, 0, 0), Quaternion.Identity, "Mob", EntityVitals.FromMax(100, 0, 100));
			npc.Hostile = true;
			var player = Player(1, 5, 0); // within aggro range (20)
			world.Place(npc, 2040, new Vector3(0, 0, 0), Quaternion.Identity);
			world.Place(player, 2040, player.Position, Quaternion.Identity);

			var first = world.Tick(0.1);
			Assert.Contains(first, e => e.Type == WorldTickEffectType.NpcEnterCombat && e.Entity == npc);
			Assert.True(npc.InCombat);

			// Already engaged: a second tick must not re-emit enter-combat.
			var second = world.Tick(0.1);
			Assert.DoesNotContain(second, e => e.Type == WorldTickEffectType.NpcEnterCombat);

			// Player walks far away -> NPC disengages and sheathes.
			player.Position = new Vector3(500, 0, 0);
			var third = world.Tick(0.1);
			Assert.Contains(third, e => e.Type == WorldTickEffectType.NpcExitCombat && e.Entity == npc);
			Assert.False(npc.InCombat);
		}

		// The engage puts the NPC on the player's hate list, and that is the client's "in combat". Both ends of the fight
		// must hand that player back to the broadcaster for release, or the player stays in combat for good: the
		// disengage carries it on NpcExitCombat, and a kill - which clears InCombat without the disengage path -
		// raises NpcAggroReleased once, on the corpse's first tick.
		[Fact]
		public void Tick_EndOfAFight_HandsTheEngagedPlayerBackForRelease()
		{
			var world = new WorldState();
			var npc = WorldEntity.ForNpc(10, 2040, new Vector3(0, 0, 0), Quaternion.Identity, "Mob", EntityVitals.FromMax(100, 0, 100));
			npc.Hostile = true;
			var player = Player(1, 5, 0);
			world.Place(npc, 2040, new Vector3(0, 0, 0), Quaternion.Identity);
			world.Place(player, 2040, player.Position, Quaternion.Identity);

			world.Tick(0.1);
			Assert.Same(player, npc.AggroTarget);

			// Disengage: the exit effect names the player it was fighting.
			player.Position = new Vector3(500, 0, 0);
			var exit = Assert.Single(world.Tick(0.1), e => e.Type == WorldTickEffectType.NpcExitCombat);
			Assert.Same(player, exit.Target);
			Assert.Null(npc.AggroTarget);

			// Re-engage, then kill it: the corpse releases the player once.
			player.Position = new Vector3(5, 0, 0);
			world.Tick(0.1);
			npc.Vitals.ApplyHealthDelta(-100);
			npc.MarkDead();

			var released = Assert.Single(world.Tick(0.1), e => e.Type == WorldTickEffectType.NpcAggroReleased);
			Assert.Same(player, released.Target);
			Assert.DoesNotContain(world.Tick(0.1), e => e.Type == WorldTickEffectType.NpcAggroReleased);
		}

		// A mob in attack range has its facing bound to its target, once per arrival: the walk only ever pointed it along
		// its last segment, so without the bind a player who stepped round it was swung at by a mob facing the old way.
		// Re-binding every tick would flood the client; any step clears the bind and the next arrival re-sends it.
		[Fact]
		public void Tick_NpcInAttackRange_BindsItsFacingToTheTarget_OncePerArrival()
		{
			var world = new WorldState();
			var npc = WorldEntity.ForNpc(10, 2040, new Vector3(0, 0, 0), Quaternion.Identity, "Mob", EntityVitals.FromMax(100, 0, 100));
			npc.Hostile = true;
			var player = Player(1, 1, 0); // already within contact range
			world.Place(npc, 2040, npc.Position, Quaternion.Identity);
			world.Place(player, 2040, player.Position, Quaternion.Identity);

			// Settling onto its ring slot may send one short walk step first, which the bind waits for (it would replace
			// the walk on the client) - and once settled it must not re-send the bind every tick.
			var binds = new List<WorldTickEffect>();
			for (var i = 0; i < 10; i++)
			{
				var effects = world.Tick(0.1);
				AssertBindFollowsAnyStep(effects);
				binds.AddRange(effects.Where(e => e.Type == WorldTickEffectType.NpcFaceTarget));
			}

			Assert.Same(player, Assert.Single(binds).Target);
			Assert.DoesNotContain(world.Tick(0.1), e => e.Type == WorldTickEffectType.NpcFaceTarget);

			// The player steps back out of contact: the mob walks after them, and binds again once back in range.
			player.Position = new Vector3(8, 0, 0);
			var rebound = false;
			for (var i = 0; i < 30 && !rebound; i++)
			{
				var effects = world.Tick(0.1);
				AssertBindFollowsAnyStep(effects);
				rebound = effects.Any(e => e.Type == WorldTickEffectType.NpcFaceTarget && e.Target == player);
			}

			Assert.True(rebound, "the mob should re-bind its facing after walking back into range");
			return;

			void AssertBindFollowsAnyStep(IReadOnlyList<WorldTickEffect> effects)
			{
				var bind = effects.ToList().FindIndex(e => e.Type == WorldTickEffectType.NpcFaceTarget);
				var step = effects.ToList().FindLastIndex(e => e.Type == WorldTickEffectType.NpcMove && e.Entity == npc);
				if (bind >= 0 && step >= 0)
					Assert.True(bind > step, "the facing bind must follow the tick's walk step, or the step replaces it on the client");
			}
		}

		// A MoveTask replaces the walk the client is on rather than queueing behind it, so a segment that starts anywhere
		// but where the client has the NPC snaps it there - the "warpy" chase. Each segment is sent as it starts, the
		// model walks it alongside the client, and a re-aim at a target that has moved starts from the spot both have
		// reached; the facing bind still waits for the walk to end.
		[Fact]
		public void Tick_ChaseSegments_StartWhereTheClientHasTheNpc()
		{
			var world = new WorldState();
			var npc = WorldEntity.ForNpc(10, 2040, new Vector3(0, 0, 0), Quaternion.Identity, "Mob", EntityVitals.FromMax(100, 0, 100));
			npc.Hostile = true;
			npc.SightRange = 20f; // sees 17.3u out, so the chase runs a few segments
			var player = Player(1, 17.3f, 0); // a chase of a few segments
			world.Place(npc, 2040, npc.Position, Quaternion.Identity);
			world.Place(player, 2040, player.Position, Quaternion.Identity);

			var client = new ClientWalk(npc.Position);
			var segments = 0;
			var bound = false;
			for (var i = 0; i < 120 && !bound; i++)
			{
				// The target sidesteps partway in, so the chase re-aims mid-segment.
				if (i == 8)
					player.Position = new Vector3(17.3f, 0, 6f);

				client.Advance(0.1);
				foreach (var e in world.Tick(0.1))
				{
					if (e.Type == WorldTickEffectType.NpcMove && e.Entity == npc)
					{
						client.AssertSegmentStartsHere(npc, segments);
						Assert.Equal(Horizontal(npc.MoveFrom, npc.MoveEnd) / npc.ClientSpeed, npc.MoveSegmentSeconds, 3);
						client.Start(npc);
						segments++;
					}
					else if (e.Type == WorldTickEffectType.NpcFaceTarget)
					{
						Assert.True(client.Done, "the facing bind must wait for the client to finish walking up");
						bound = true;
					}
				}
			}

			Assert.True(segments >= 3, $"expected a streamed chase, got {segments} segments");
			Assert.True(bound, "the mob should bind its facing once the client has it in range");
		}

		// The model steps an NPC at the speed the client moves it - its movement set at its current mode, the combat set
		// once it is engaged - not at a shared constant, or the two drift apart and each segment snaps it forward. One
		// spawned walking runs at its target once engaged.
		[Fact]
		public void Tick_Chase_RunsAtTheCombatSetsSpeed_EvenWhenSpawnedWalking()
		{
			var world = new WorldState();
			var npc = WorldEntity.ForNpc(10, 2040, new Vector3(0, 0, 0), Quaternion.Identity, "Ape", EntityVitals.FromMax(100, 0, 100));
			npc.Hostile = true;
			npc.IdleSpeeds = new MovementSpeeds(1f, 1.2f, 3f);
			npc.CombatSpeeds = new MovementSpeeds(2f, 4f, 6f);
			npc.MovementMode = 1; // walk
			var player = Player(1, 15f, 0);
			world.Place(npc, 2040, npc.Position, Quaternion.Identity);
			world.Place(player, 2040, player.Position, Quaternion.Identity);

			world.Tick(0.1); // engages and sends the first segment
			world.Tick(0.1); // walks it

			Assert.True(npc.InCombat);
			Assert.Equal(2u, npc.CurrentMovementMode);
			Assert.Equal(0.4f, new Vector2(npc.Position.X, npc.Position.Z).Length(), 3); // combat run 4 u/s for 0.1 s
		}

		// A wander hop is walked by the model at the client's pace rather than landed on at once, so a chase that
		// starts mid-hop starts where the client has the NPC.
		[Fact]
		public void Tick_WanderHop_IsWalkedAtTheClientsSpeed_NotJumpedTo()
		{
			var world = new WorldState();
			var start = new Vector3(0, 0, 0);
			var far = new Vector3(10, 0, 0);
			var npc = WorldEntity.ForNpc(10, 2040, start, Quaternion.Identity, "Croc", EntityVitals.FromMax(100, 0, 100));
			npc.Route.PatrolWaypoints = [start, far];
			npc.IdleSpeeds = new MovementSpeeds(1f, 2f, 3f); // runs (the default spawn mode) at 2 u/s
			world.Place(npc, 2040, npc.Position, Quaternion.Identity);

			var hops = world.Tick(0.1).Count(e => e.Type == WorldTickEffectType.NpcMove && e.Entity == npc);
			Assert.Equal(1, hops);
			Assert.Equal(far, npc.MoveEnd); // the hop the client is sent ends at the anchor...
			Assert.True(npc.Position.X < 1f, "...but the model has not jumped there");
			Assert.Equal(5.0, npc.ClientWalkRemaining, 3);

			for (var i = 0; i < 50; i++) // the hop starts walking on the tick after it is sent
				world.Tick(0.1);
			Assert.Equal(10f, npc.Position.X, 1); // 10 u at 2 u/s
		}

		// A pet takes the escort follow: bound to its owner once, walked by the client rather than re-placed step by
		// step, and stood down facing its owner on its own slot once they stop. Two pets settle on different slots,
		// behind the owner in the owner's frame - the frame the formation task gives the client.
		[Fact]
		public void Tick_Pets_TakeTheEscortFollow_AndSettleOnTheirOwnSlotsBehind()
		{
			var world = new WorldState();
			var player = Player(1, 0, 0);
			player.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2); // facing +X
			world.Place(player, 2040, player.Position, player.Rotation);

			var pets = new[] { 20u, 21u }.Select(handle =>
			{
				var pet = WorldEntity.ForNpc(handle, 2040, new Vector3(-6, 0, 0), Quaternion.Identity, "Pet", EntityVitals.FromMax(100, 0, 100));
				world.Place(pet, 2040, pet.Position, Quaternion.Identity);
				pet.OwnerHandle = player.Handle;
				pet.FollowTargetHandle = player.Handle;
				return pet;
			}).ToArray();

			var effects = new List<WorldTickEffect>();
			for (var i = 0; i < 20; i++)
			{
				player.Position += new Vector3(0.5f, 0, 0);
				effects.AddRange(world.Tick(0.1));
			}

			foreach (var pet in pets)
			{
				Assert.Single(effects, e => e.Entity == pet && e.Type == WorldTickEffectType.NpcFollow);
				Assert.DoesNotContain(effects, e => e.Entity == pet && e.Type == WorldTickEffectType.NpcMove);
			}

			for (var i = 0; i < 80; i++)
				world.Tick(0.1);

			foreach (var pet in pets)
			{
				Assert.True(pet.EscortFacing, "a pet stands down facing its owner once they stop");
				var spot = WorldState.EscortSpot(player, WorldState.FollowOffset(pet));
				Assert.True(Horizontal(spot, pet.Position) < 0.01f, $"pet 0x{pet.Handle:X} is {Horizontal(spot, pet.Position):F2}u off its slot");
				Assert.True(pet.Position.X < player.Position.X, "a pet's slot is behind its owner");
			}

			Assert.True(Horizontal(pets[0].Position, pets[1].Position) > 1f, "two pets hold different slots");
		}

		// The necromancer's Mutilators in a level 5-10 bear shaman capture: a pet takes up the fight of a mob that has
		// turned on its owner - weapon drawn, run in, facing bound - swings on the 2 s NPC clock, and sheathes and goes
		// back to its owner once the mob dies.
		[Fact]
		public void Tick_APet_FightsTheMobItsOwnerIsFighting_ThenComesBackToHeel()
		{
			var (world, player, pet, mob) = PetFight();

			var effects = new List<WorldTickEffect>();
			for (var i = 0; i < 100; i++)
				effects.AddRange(world.Tick(0.1));

			Assert.Equal(mob.Handle, pet.PetTargetHandle);
			Assert.Contains(effects, e => e.Entity == pet && e.Type == WorldTickEffectType.NpcEnterCombat && e.Target == null);
			Assert.Contains(effects, e => e.Entity == pet && e.Type == WorldTickEffectType.NpcMove && e.Target == mob);
			Assert.Contains(effects, e => e.Entity == pet && e.Type == WorldTickEffectType.NpcFaceTarget && e.Target == mob);
			var swings = effects.Count(e => e.Entity == pet && e.Type == WorldTickEffectType.PetAttack && e.Target == mob);
			Assert.InRange(swings, 3, 5); // ten seconds, the first two of them spent winding up on the run in
			Assert.True(Horizontal(pet.Position, mob.Position) <= WorldState.NpcMeleeRange);

			mob.Vitals!.ApplyHealthDelta(-10_000);
			mob.MarkDead(); // what the kill path does
			effects.Clear();
			effects.AddRange(world.Tick(0.1));

			Assert.Null(pet.PetTargetHandle);
			Assert.False(pet.InCombat);
			Assert.Contains(effects, e => e.Entity == pet && e.Type == WorldTickEffectType.NpcExitCombat);
			for (var i = 0; i < 100; i++)
				effects.AddRange(world.Tick(0.1));
			Assert.DoesNotContain(effects, e => e.Entity == pet && e.Type == WorldTickEffectType.PetAttack);
			Assert.True(Horizontal(pet.Position, player.Position) < 5f, "the pet walks back to its owner");
		}

		// A pet ignores a mob nobody is fighting, and a pet told to hold its fire stays at heel through its owner's fight.
		[Fact]
		public void Tick_APet_LeavesAloneWhatItsOwnerIsNotFighting_AndHoldsFireWhenTold()
		{
			var (world, _, pet, mob) = PetFight();
			mob.InCombat = false;
			mob.AggroTarget = null;
			mob.LastAttackerHandle = null;
			mob.Aggressive = false;

			var effects = new List<WorldTickEffect>();
			for (var i = 0; i < 30; i++)
				effects.AddRange(world.Tick(0.1));
			Assert.Null(pet.PetTargetHandle);

			var (world2, _, held, mob2) = PetFight();
			held.PetHoldFire = true;
			for (var i = 0; i < 30; i++)
				effects.AddRange(world2.Tick(0.1));
			Assert.Null(held.PetTargetHandle);
			Assert.DoesNotContain(effects, e => e.Type == WorldTickEffectType.PetAttack);
			Assert.True(mob2.InCombat);
		}

		private static (WorldState World, WorldEntity Player, WorldEntity Pet, WorldEntity Mob) PetFight()
		{
			var world = new WorldState();
			var player = Player(1, 0, 0);
			world.Place(player, 2040, player.Position, player.Rotation);

			var pet = WorldEntity.ForNpc(20, 2040, new Vector3(-3, 0, 0), Quaternion.Identity, "Pet", EntityVitals.FromMax(100, 0, 100));
			world.Place(pet, 2040, pet.Position, Quaternion.Identity);
			pet.OwnerHandle = player.Handle;
			pet.FollowTargetHandle = player.Handle;

			var mob = WorldEntity.ForNpc(30, 2040, new Vector3(2, 0, 0), Quaternion.Identity, "Mob", EntityVitals.FromMax(10_000, 0, 100));
			world.Place(mob, 2040, mob.Position, Quaternion.Identity);
			mob.Hostile = true;
			mob.InCombat = true;
			mob.AggroTarget = player;
			mob.LastAttackerHandle = player.Handle;
			return (world, player, pet, mob);
		}

		// A settled pet holds its ground while its slot behind the owner is close: a short step or a turn on the spot does
		// not walk it. Once the slot is further off than PetSlotSlack it goes back into formation.
		[Fact]
		public void Tick_ASettledPet_OnlyMovesOnceItsSlotIsFarFromIt()
		{
			var world = new WorldState();
			var player = Player(1, 0, 0);
			player.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2); // facing +X
			world.Place(player, 2040, player.Position, player.Rotation);
			var pet = WorldEntity.ForNpc(20, 2040, new Vector3(-3, 0, 0), Quaternion.Identity, "Pet", EntityVitals.FromMax(100, 0, 100));
			world.Place(pet, 2040, pet.Position, Quaternion.Identity);
			pet.OwnerHandle = player.Handle;
			pet.FollowTargetHandle = player.Handle;

			for (var i = 0; i < 60; i++)
				world.Tick(0.1);
			Assert.True(pet.EscortFacing);
			var stood = pet.Position;

			// A short step and a quarter turn: the slot moves, but not far.
			var effects = new List<WorldTickEffect>();
			player.Position += new Vector3(1.5f, 0, 0);
			player.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 3);
			for (var i = 0; i < 20; i++)
				effects.AddRange(world.Tick(0.1));
			Assert.True(pet.EscortFacing, "a pet near its slot stays where it is");
			Assert.Equal(stood, pet.Position);
			Assert.DoesNotContain(effects, e => e.Entity == pet && e.Type == WorldTickEffectType.NpcFollow);

			// Walked off: the slot is now well away, so the pet follows.
			player.Position += new Vector3(4f, 0, 0);
			effects.AddRange(world.Tick(0.1));
			Assert.False(pet.EscortFacing);
			Assert.Contains(effects, e => e.Entity == pet && e.Type == WorldTickEffectType.NpcFollow);
		}

		[Fact]
		public void EscortSpot_TurnsTheOffsetWithTheLeader()
		{
			var leader = Player(1, 10, 10);
			leader.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2); // facing +X

			var behind = WorldState.EscortSpot(leader, (0f, -3f));
			var right = WorldState.EscortSpot(leader, (2f, 0f));

			Assert.Equal(7f, behind.X, 3); // 3u behind a leader facing +X
			Assert.Equal(10f, behind.Z, 3);
			Assert.Equal(10f, right.X, 3); // +X in the leader's frame is its right: -Z when facing +X
			Assert.Equal(8f, right.Z, 3);
		}

		private static float Horizontal(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));

		// The client's copy of an NPC: it walks the last segment it was sent, from its start, at the stated speed, and a
		// new segment replaces it from wherever it has got to.
		private sealed class ClientWalk(Vector3 at)
		{
			private Vector3 _at = at;
			private Vector3 _to = at;
			private float _speed;

			public bool Done => Horizontal(_at, _to) < 1e-3f;

			public void Advance(double dt)
			{
				var left = Horizontal(_at, _to);
				if (left < 1e-6f)
					return;

				var step = MathF.Min(left, (float)(_speed * dt));
				_at += new Vector3(_to.X - _at.X, 0, _to.Z - _at.Z) / left * step;
			}

			public void AssertSegmentStartsHere(WorldEntity npc, int index)
			{
				var gap = Horizontal(_at, npc.MoveFrom);
				Assert.True(gap < 0.05f, $"segment {index} starts {gap:F2}u from where the client has the NPC");
			}

			public void Start(WorldEntity npc)
			{
				_at = npc.MoveFrom;
				_to = npc.MoveEnd;
				_speed = npc.MoveSpeed;
			}
		}

		// An escort is bound to the player in formation once (never re-placed step by step), stands down to only facing
		// the player once they have been still long enough for her to arrive behind them, and goes back into formation
		// only when they walk away - so up close she turns instead of copying the player's strafes.
		[Fact]
		public void Tick_Escort_FormationWhileMoving_FacingOnceSettled_FormationAgainOnLeaving()
		{
			var world = new WorldState();
			var escort = WorldEntity.ForNpc(10, 2040, new Vector3(0, 0, -10), Quaternion.Identity, "Escort", EntityVitals.FromMax(100, 0, 100));
			var player = Player(1, 0, 0); // facing +Z, so her spot is 3u behind at (0, 0, -3)
			player.Rotation = Quaternion.Identity;
			world.Place(escort, 2040, escort.Position, Quaternion.Identity);
			world.Place(player, 2040, player.Position, Quaternion.Identity);
			escort.FollowTargetHandle = player.Handle;

			List<WorldTickEffect> Run(int ticks, Vector3 step = default)
			{
				var all = new List<WorldTickEffect>();
				for (var i = 0; i < ticks; i++)
				{
					player.Position += step;
					all.AddRange(world.Tick(0.1).Where(e => e.Entity == escort));
				}

				return all;
			}

			// The first tick binds the formation, once; nothing re-places her while the player walks.
			var walking = Run(20, new Vector3(0, 0, 0.5f));
			Assert.Single(walking, e => e.Type == WorldTickEffectType.NpcFollow && e.Target == player);
			Assert.DoesNotContain(walking, e => e.Type is WorldTickEffectType.NpcMove or WorldTickEffectType.NpcFaceTarget);
			Assert.False(escort.EscortFacing);

			// The player stops: once she has had time to arrive, she stands down at her spot behind them, facing them.
			var settling = Run(40);
			var face = Assert.Single(settling, e => e.Type == WorldTickEffectType.NpcFaceTarget);
			Assert.Same(player, face.Target);
			Assert.True(escort.EscortFacing);
			var spot = player.Position - new Vector3(0, 0, WorldState.EscortFormationDistance);
			Assert.True(Vector3.Distance(spot, escort.Position) < 0.01f, $"she should stand down on her spot, {Vector3.Distance(spot, escort.Position):F2}u off");

			// Moving about near her keeps her facing; nothing re-binds the formation.
			Assert.Empty(Run(8, new Vector3(0.5f, 0, 0)));
			Assert.True(escort.EscortFacing);

			// Walking off past the release distance puts her back into formation, once.
			var leaving = Run(10, new Vector3(0.5f, 0, 0));
			Assert.Single(leaving, e => e.Type == WorldTickEffectType.NpcFollow && e.Target == player);
			Assert.False(escort.EscortFacing);
		}

		// The two sides of the shield rose are owned by different ends. A player enters the world already guarding
		// the retail default (one shield per arc) and the tick never touches it - it is the client that moves a player's
		// guard, and it uploads each change. An NPC is the mirror: no rose at all until the tick rolls one on engage.
		[Fact]
		public void Tick_RollsAnNpcsRose_AndNeverTouchesAPlayers()
		{
			var world = new WorldState();
			var npc = WorldEntity.ForNpc(10, 2040, new Vector3(0, 0, 0), Quaternion.Identity, "Mob", EntityVitals.FromMax(100, 0, 100));
			npc.Hostile = true;
			var player = Player(1, 5, 0); // within aggro range (20), so the NPC engages

			Assert.Equal(CombatShieldCodec.DefaultDistribution, player.ShieldDistribution);
			Assert.Equal(0u, npc.ShieldDistribution); // an unengaged NPC has no rose

			world.Place(npc, 2040, npc.Position, Quaternion.Identity);
			world.Place(player, 2040, player.Position, Quaternion.Identity);

			var effects = world.Tick(0.1);

			Assert.Contains(effects, e => e.Type == WorldTickEffectType.NpcShieldRose && e.Entity == npc);
			Assert.NotEqual(0u, npc.ShieldDistribution);
			// The player is skipped outright: no rose effect names them, and their guard is exactly where they left it.
			Assert.DoesNotContain(effects, e => e.Entity == player);
			Assert.Equal(CombatShieldCodec.DefaultDistribution, player.ShieldDistribution);

			// ...and it stays put over the shift cadence, which would have moved a guard on an NPC several times over.
			for (var i = 0; i < 200; i++)
				world.Tick(0.1);

			Assert.Equal(CombatShieldCodec.DefaultDistribution, player.ShieldDistribution);
		}

		[Fact]
		public void ZoneFor_MintsAMonotonicPlayfieldToken()
		{
			var world = new WorldState();

			var first = world.ZoneFor(2040).PlayfieldToken;
			var second = world.ZoneFor(4010).PlayfieldToken;

			Assert.NotEqual(0u, first); // every zone has a token from creation (despawns never skipped for lack of one)
			Assert.True(second > first, "playfield tokens are allocated monotonically");
			// re-fetching the same map returns the same zone, not a fresh token
			Assert.Equal(first, world.ZoneFor(2040).PlayfieldToken);
		}

		private static WorldEntity NpcTemplate(uint handle, float x, float z)
		{
			return new WorldEntity(handle, 0, false, $"N{handle}", null!)
			{
				Position = new Vector3(x, 0, z)
			};
		}

		private static WorldEntity Player(uint handle, float x, float z)
		{
			return new WorldEntity(handle, 0, true, $"P{handle}", null!)
			{
				Position = new Vector3(x, 0, z)
			};
		}
	}
}
