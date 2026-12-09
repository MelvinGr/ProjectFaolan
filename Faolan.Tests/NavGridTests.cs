using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Faolan.Core.Database.Tables;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Xunit;

namespace Faolan.Tests
{
	// The chase path planner (NavGrid) over a synthetic walk surface, and the chase that steers by it (WorldState).
	public class NavGridTests
	{
		private const uint Map = 4010;

		[Fact]
		public void OpenGround_WalksStraight()
		{
			var nav = new NavGrid(new SyntheticSurface());

			Assert.True(nav.CanWalk(Map, new Vector3(0, 0, 0), new Vector3(20, 0, 3)));
		}

		[Fact]
		public void AWall_IsRoutedRoundAtItsEnd()
		{
			var surface = new SyntheticSurface().Wall(4, -6, 5, 6);
			var nav = new NavGrid(surface);
			var from = new Vector3(0, 0, 0);
			var to = new Vector3(10, 0, 0);

			Assert.False(nav.CanWalk(Map, from, to));
			var route = nav.Plan(Map, from, to, 0.75f, out var reached);

			Assert.True(reached);
			Assert.NotNull(route);
			AssertWalkable(nav, from, route);
			Assert.True(Horizontal(route[^1], to) <= 0.75f);
			// The way round is past an end of the wall, not through it.
			Assert.Contains(route, c => MathF.Abs(c.Z) >= 6f);
		}

		[Fact]
		public void AGapInAWall_IsTheWayThrough()
		{
			// A wall from z=-20 to z=20 with a gap at z in (2, 4): going round an end is a 40u detour, the gap a small one.
			var surface = new SyntheticSurface().Wall(4, -20, 5, 2).Wall(4, 4, 5, 20);
			var nav = new NavGrid(surface);
			var from = new Vector3(0, 0, 0);
			var route = nav.Plan(Map, from, new Vector3(10, 0, 0), 0.75f, out var reached)!;

			Assert.True(reached);
			AssertWalkable(nav, from, route);
			Assert.All(route, c => Assert.InRange(c.Z, -1f, 5f));
		}

		[Fact]
		public void ATrench_IsLeftByItsRamp_NotClimbedOutOfAtTheNearestWall()
		{
			// Ground at 0, a trench 3u deep along x in [0, 30] and z in [-2, 2], whose floor rises back to the ground
			// over x in [24, 30]: the one way out.
			var surface = new SyntheticSurface { Height = (x, z) => MathF.Abs(z) <= 2f && x is >= 0f and <= 30f
				? x < 24f ? -3f : -3f + (x - 24f) / 2f
				: 0f };
			var nav = new NavGrid(surface);
			var from = new Vector3(5, -3, 0);
			var to = new Vector3(5, 0, 6); // straight up the trench side, 6u away

			Assert.False(nav.CanWalk(Map, from, to));
			var route = nav.Plan(Map, from, to, 0.75f, out var reached)!;

			Assert.True(reached);
			AssertWalkable(nav, from, route);
			Assert.Contains(route, c => c.X >= 24f);
		}

		[Fact]
		public void AnEnclosedGoal_EndsAtTheClosestReachablePoint()
		{
			var surface = new SyntheticSurface().Wall(8, -4, 9, 4).Wall(11, -4, 12, 4).Wall(8, -4, 12, -3).Wall(8, 3, 12, 4);
			var nav = new NavGrid(surface);
			var from = new Vector3(0, 0, 0);
			var to = new Vector3(10, 0, 0);

			var route = nav.Plan(Map, from, to, 0.75f, out var reached);

			Assert.False(reached);
			Assert.NotNull(route);
			Assert.True(Horizontal(route![^1], to) < Horizontal(from, to) - 1f);
		}

		[Fact]
		public void AChaser_NeverWalksThroughTheWall_AndStillReachesItsTarget()
		{
			var surface = new SyntheticSurface().Wall(4, -6, 5, 6);
			var world = new WorldState(walkSurface: surface);
			var zone = world.ZoneFor(Map);
			var npc = WorldEntity.ForNpc(1, Map, new Vector3(0, 0, 0), Quaternion.Identity, "Mob", EntityVitals.FromMax(100, 0, 100));
			npc.Hostile = true;
			zone.Add(npc);
			zone.Add(new WorldEntity(2, Map, true, "P2", null!) { Position = new Vector3(10, 0, 0) });

			var swung = false;
			for (var i = 0; i < 200 && !swung; i++)
			{
				swung = world.Tick(0.1).Any(e => e.Type == WorldTickEffectType.NpcAttack);
				Assert.False(surface.Blocked(npc.Position.X, npc.Position.Z), $"tick {i}: the chaser stands inside the wall at {npc.Position}");
				if (npc.SegmentEnd is { } end)
					Assert.True(new NavGrid(surface).CanWalk(Map, npc.Position, end), $"tick {i}: a segment from {npc.Position} to {end} crosses the wall");
			}

			Assert.True(swung, "the chaser should round the wall and reach swing range");
		}

		[Fact]
		public void AChaser_OnOpenGround_PlansNoRoute()
		{
			var world = new WorldState(walkSurface: new SyntheticSurface());
			var zone = world.ZoneFor(Map);
			var npc = WorldEntity.ForNpc(1, Map, new Vector3(0, 0, 0), Quaternion.Identity, "Mob", EntityVitals.FromMax(100, 0, 100));
			npc.Hostile = true;
			zone.Add(npc);
			zone.Add(new WorldEntity(2, Map, true, "P2", null!) { Position = new Vector3(10, 0, 0) });

			world.Tick(0.1);

			Assert.NotNull(npc.SegmentEnd);
			Assert.Null(npc.NavCorners);
		}

		// A crowd piled up on a player standing on a narrow deck (the City of Tortage trench bridge): the fan-out sidesteps
		// go along the deck, never off its edge into the drop, and every mob still ends in swing range.
		[Fact]
		public void ACrowdOnANarrowDeck_FansOutAlongIt_NotOffIt()
		{
			const float halfWidth = 0.75f; // narrow enough that the ring spots nearest the pile hang over the edge
			var surface = new SyntheticSurface { Height = (_, z) => MathF.Abs(z) <= halfWidth ? 0f : -5f };
			var world = new WorldState(walkSurface: surface);
			var zone = world.ZoneFor(Map);
			var mobs = Enumerable.Range(1, 4).Select(i =>
			{
				var npc = WorldEntity.ForNpc((uint)i, Map, new Vector3(1.4f, 0, 0.05f * i), Quaternion.Identity, "Mob", EntityVitals.FromMax(100, 0, 100));
				npc.Hostile = true;
				zone.Add(npc);
				return npc;
			}).ToList();
			zone.Add(new WorldEntity(100, Map, true, "P", null!) { Position = new Vector3(0, 0, 0) });

			for (var i = 0; i < 60; i++)
			{
				world.Tick(0.1);
				foreach (var mob in mobs)
				{
					Assert.True(MathF.Abs(mob.Position.Z) <= halfWidth, $"tick {i}: mob {mob.Handle:X} stepped off the deck to {mob.Position}");
					if (mob.SegmentEnd is { } end)
						Assert.True(MathF.Abs(end.Z) <= halfWidth, $"tick {i}: mob {mob.Handle:X} is heading off the deck to {end}");
				}
			}

			Assert.All(mobs, m => Assert.True(Horizontal(m.Position, Vector3.Zero) <= WorldState.NpcMeleeRange + 0.5f, $"mob {m.Handle:X} left the fight at {m.Position}"));
		}

		// A chaser on a deck whose target stands below it, beside the deck, with no way down inside the search: the
		// fallback straight walk would step off the edge, so it holds on the deck instead.
		[Fact]
		public void AChaserWithNoWayDown_HoldsOnTheDeck_RatherThanSteppingOff()
		{
			var surface = new SyntheticSurface { Height = (_, z) => MathF.Abs(z) <= 2f ? 0f : -5f };
			var world = new WorldState(walkSurface: surface);
			var zone = world.ZoneFor(Map);
			var npc = WorldEntity.ForNpc(1, Map, new Vector3(0, 0, 0), Quaternion.Identity, "Mob", EntityVitals.FromMax(100, 0, 100));
			npc.Hostile = true;
			zone.Add(npc);
			zone.Add(new WorldEntity(2, Map, true, "P2", null!) { Position = new Vector3(0, -5, 6) });

			for (var i = 0; i < 40; i++)
			{
				world.Tick(0.1);
				Assert.True(MathF.Abs(npc.Position.Z) <= 2f, $"tick {i}: the chaser stepped off the deck to {npc.Position}");
				if (npc.SegmentEnd is { } end)
					Assert.True(MathF.Abs(end.Z) <= 2f, $"tick {i}: the chaser is heading off the deck to {end}");
			}
		}

		// The same chaser, left there: with no move it can make it gives up after retail's chase de-aggro delay and turns
		// for home rather than standing engaged for as long as the player stays out of reach.
		[Fact]
		public void AChaserThatCannotMove_GivesUpAfterTheDeaggroDelay()
		{
			var surface = new SyntheticSurface { Height = (_, z) => MathF.Abs(z) <= 2f ? 0f : -5f };
			var world = new WorldState(walkSurface: surface);
			var zone = world.ZoneFor(Map);
			var npc = WorldEntity.ForNpc(1, Map, new Vector3(0, 0, 0), Quaternion.Identity, "Mob", EntityVitals.FromMax(100, 0, 100));
			npc.Hostile = true;
			zone.Add(npc);
			zone.Add(new WorldEntity(2, Map, true, "P2", null!) { Position = new Vector3(0, -5, 6) });

			world.Tick(0.1);
			Assert.True(npc.InCombat);
			var gaveUpAt = -1.0;
			for (var i = 1; i <= (int)(WorldState.NpcChaseDeaggroDelaySeconds / 0.1) + 10 && gaveUpAt < 0; i++)
			{
				world.Tick(0.1);
				if (!npc.InCombat)
					gaveUpAt = i * 0.1;
			}

			Assert.True(gaveUpAt >= WorldState.NpcChaseDeaggroDelaySeconds,
				$"a chaser boxed in short of its target should give up after the delay: at {npc.Position} stuck {npc.ChaseStuckSeconds} returning {npc.Route.Returning} corners {npc.NavCorners?.Count}");
			Assert.True(MathF.Abs(npc.Position.Z) <= 2f, $"and not step off the deck doing it: {npc.Position}");
		}

		// Giving up is not a grudge: retail's mobs pick the player they let go up again by sight, unprovoked, as soon as
		// 1.6 s, 1.9 s and 3.3 s after letting go (`--report aggro-drops`, 27 such re-draws), so a mob home again with
		// the player still in view engages them again.
		[Fact]
		public void AMobThatGaveUp_PicksTheSamePlayerUpAgainBySight()
		{
			var surface = new SyntheticSurface { Height = (_, z) => MathF.Abs(z) <= 2f ? 0f : -5f };
			var world = new WorldState(walkSurface: surface);
			var zone = world.ZoneFor(Map);
			var npc = WorldEntity.ForNpc(1, Map, new Vector3(0, 0, 0), Quaternion.Identity, "Mob", EntityVitals.FromMax(100, 0, 100));
			npc.Hostile = true;
			zone.Add(npc);
			zone.Add(new WorldEntity(2, Map, true, "P2", null!) { Position = new Vector3(0, -5, 6) });

			var gaveUp = false;
			var again = false;
			for (var i = 0; i < (int)(3 * WorldState.NpcChaseDeaggroDelaySeconds / 0.1) && !again; i++)
			{
				world.Tick(0.1);
				gaveUp |= i > 0 && !npc.InCombat;
				again = gaveUp && npc.InCombat;
			}

			Assert.True(again);
		}

		// A mob on its way home stranded on a raised spot, every step off which is a drop (the City of Tortage market
		// ramp's collision top), walks off it and home rather than standing there out of combat for good.
		[Fact]
		public void AMobStrandedOnARaisedSpot_WalksOffItAndHome()
		{
			const float ground = -2f;
			var surface = new SyntheticSurface { Height = (x, z) => MathF.Abs(x) <= 0.2f && MathF.Abs(z - 10f) <= 0.2f ? 0f : ground };
			var world = new WorldState(walkSurface: surface);
			var zone = world.ZoneFor(Map);
			var npc = WorldEntity.ForNpc(1, Map, new Vector3(0, ground, 0), Quaternion.Identity, "Mob", EntityVitals.FromMax(100, 0, 100));
			npc.Hostile = true;
			zone.Add(npc);
			npc.Position = new Vector3(0, 0, 10);
			npc.Route.Returning = true;
			Assert.True(new NavGrid(surface).Boxed(Map, npc.Position));

			for (var i = 0; i < 300 && npc.Route.Returning; i++)
				world.Tick(0.1);

			Assert.False(npc.Route.Returning);
			Assert.True(npc.Position.Z <= WorldState.NpcMeleeRange + 0.01f, $"it walked home: {npc.Position}");
			Assert.Equal(ground, npc.Position.Y, 0.01f);
		}

		// A chaser at the end of a bridge deck still holds rather than walking off: only a mob on its way home with no
		// step left walks off a drop.
		[Fact]
		public void Boxed_IsEveryStepRefused_NotOneDrop()
		{
			var nav = new NavGrid(new SyntheticSurface { Height = (_, z) => z <= 2f ? 0f : -5f });

			Assert.False(nav.Boxed(Map, new Vector3(0, 0, 2)));
			Assert.True(new NavGrid(new SyntheticSurface { Height = (x, z) => MathF.Abs(x) <= 0.2f && MathF.Abs(z) <= 0.2f ? 0f : -5f }).Boxed(Map, Vector3.Zero));
		}

		// A player on a raised walkway, the chaser on the ground at the foot of its side: being under the player is not
		// being at them. The route goes round by the ramp and up, instead of stopping at the foot of the drop (the
		// pirates that stood beneath a player on the City of Tortage market walkway).
		[Fact]
		public void Plan_ArrivesAtTheTargetsHeight_NotBeneathIt()
		{
			const float deck = 4.5f;
			var surface = new SyntheticSurface
			{
				Height = (x, z) => x >= 10f ? deck : z >= 20f && z <= 24f && x >= 2f ? (x - 2f) * deck / 8f : 0f,
			};
			var nav = new NavGrid(surface);

			var route = nav.Plan(Map, new Vector3(9, 0, 5), new Vector3(10.5f, deck, 5), 1.5f, out var reached);

			Assert.True(reached);
			Assert.NotNull(route);
			Assert.Equal(deck, route[^1].Y, 0.01f);
			Assert.Contains(route, c => c.Z >= 19f); // by the ramp
		}

		// A mob at the foot of a raised walkway, a player on the walkway right above it: close on the flat, but 4.5u of
		// height between them, more than a melee mob reaches (NpcMeleeVerticalReach). It does not swing from beneath
		// (the pirates under the City of Tortage market walkway); it goes round by the ramp, up, and swings there.
		[Fact]
		public void AChaserBeneathAPlayerOnAWalkway_TakesTheRampUp_AndSwingsOnlyThere()
		{
			const float deck = 4.5f;
			var surface = new SyntheticSurface
			{
				// The ramp 4u along the walkway's side, as the market walkway's is a few strides from its stalls. An overhead
				// goal gives the planner no lead to the ramp, so it searches the floor beneath first, and a ramp 15u off
				// across open ground is past its search budget.
				Height = (x, z) => x >= 10f ? deck : z >= 9f && z <= 13f && x >= 2f ? (x - 2f) * deck / 8f : 0f,
			};
			var world = new WorldState(walkSurface: surface);
			var zone = world.ZoneFor(Map);
			var npc = WorldEntity.ForNpc(1, Map, new Vector3(9, 0, 5), Quaternion.Identity, "Mob", EntityVitals.FromMax(100, 0, 100));
			npc.Hostile = true;
			npc.Aggressive = true;
			zone.Add(npc);
			zone.Add(new WorldEntity(2, Map, true, "P2", null!) { Position = new Vector3(10.5f, deck, 5) });

			var swungFromBelow = false;
			var swung = false;
			for (var i = 0; i < 600 && !swung; i++)
			{
				foreach (var effect in world.Tick(0.1))
				{
					if (effect.Type != WorldTickEffectType.NpcAttack || effect.Entity != npc)
						continue;
					swung = true;
					swungFromBelow |= deck - npc.Position.Y > WorldState.NpcMeleeVerticalReach;
				}
			}

			Assert.False(swungFromBelow, "it swung at the player from beneath the walkway");
			Assert.True(swung, $"it never reached the player: at {npc.Position}");
			Assert.Equal(deck, npc.Position.Y, 0.5f);
		}

		[Fact]
		public void WalkEnd_IsWhereTheLineEnds_NotWhereItAims()
		{
			var nav = new NavGrid(new SyntheticSurface { Height = (_, _) => 0f });

			Assert.Equal(0f, nav.WalkEnd(Map, Vector3.Zero, new Vector3(5, 4.5f, 0)));
		}

		[Fact]
		public void FallsOff_IsADrop_NotAWall()
		{
			var surface = new SyntheticSurface { Height = (_, z) => z <= 2f ? 0f : -5f }.Wall(-1, -4, 1, -3);
			var nav = new NavGrid(surface);

			Assert.True(nav.FallsOff(Map, Vector3.Zero, new Vector3(0, 0, 4)));
			Assert.False(nav.FallsOff(Map, Vector3.Zero, new Vector3(0, 0, -6))); // through the wall: blocked, not a fall
			Assert.False(nav.CanWalk(Map, Vector3.Zero, new Vector3(0, 0, -6)));
			// Already down in the drop with the model holding it at deck height: climbing back is no fall.
			Assert.False(nav.FallsOff(Map, new Vector3(0, 0, 4), new Vector3(0, 0, 0)));
		}

		private static void AssertWalkable(NavGrid nav, Vector3 from, IReadOnlyList<Vector3> corners)
		{
			var at = from;
			foreach (var c in corners)
			{
				Assert.True(nav.CanWalk(Map, at, c), $"the leg {at} -> {c} is not walkable");
				at = c;
			}
		}

		private static float Horizontal(Vector3 a, Vector3 b)
		{
			return MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z));
		}

		// Flat ground (or the given height field) with axis-aligned walls, stepped under the same limits as the baked
		// terrain (TerrainService.MaxStepRise / MaxStepDrop).
		private sealed class SyntheticSurface : IWalkSurface
		{
			private readonly List<(float X0, float Z0, float X1, float Z1)> _walls = [];

			public Func<float, float, float> Height { get; init; } = (_, _) => 0f;

			public SyntheticSurface Wall(float x0, float z0, float x1, float z1)
			{
				_walls.Add((x0, z0, x1, z1));
				return this;
			}

			public bool Blocked(float x, float z)
			{
				return _walls.Any(w => x >= w.X0 && x <= w.X1 && z >= w.Z0 && z <= w.Z1);
			}

			public bool Covers(uint mapId)
			{
				return true;
			}

			public float? Land(uint mapId, Vector3 from, float x, float z)
			{
				return Height(x, z);
			}

			public float? Step(uint mapId, Vector3 from, float x, float z)
			{
				// Steps are at most a half-unit diagonal and every wall is a unit thick, so testing the landing point and
				// the step's midpoint finds every wall a step meets.
				if (Blocked(x, z) || Blocked((from.X + x) / 2f, (from.Z + z) / 2f))
					return null;

				var y = Height(x, z);
				var rise = y - from.Y;
				return rise > TerrainService.MaxStepRise || -rise > TerrainService.MaxStepDrop
					? null
					: y;
			}
		}
	}
}
