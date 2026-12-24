using System;
using System.IO;
using System.Numerics;
using Faolan.Core.Database.Tables;
using Faolan.Core.Rdb.Assets;
using Faolan.GameServer.World;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	// The aggro line-of-sight gate (tier 2/3) as WorldState consults it, on a synthetic bake: a flat 64x64 grid at
	// Y=100 with, per test, a terrain hump or a collision actor between an NPC and a player 20 u apart. Locks the two
	// rules that matter - the collision half's three-ray test (a post is not cover) and the terrain half standing aside for
	// an endpoint the heightmap does not describe (a cellar NPC is not melee-only) - and the Terrain-before-Collision
	// attribution `--report terrain-los` relies on.
	public sealed class TerrainServiceTests : IDisposable
	{
		private const uint MapId = 7;
		private const int Extent = 64;
		private const float Ground = 100f;
		private static readonly Vector3 Npc = new(10, Ground, 32);
		private static readonly Vector3 Player = new(30, Ground, 32);

		private readonly string _dir = Path.Combine(Path.GetTempPath(), $"faolan-terrain-{Guid.NewGuid():N}");

		public TerrainServiceTests()
		{
			Directory.CreateDirectory(_dir);
		}

		public void Dispose()
		{
			Directory.Delete(_dir, true);
		}

		[Fact]
		public void Flat_Open_Ground_IsClear()
		{
			var terrain = Bake(Flat(), []);
			Assert.Equal(LineOfSightBlocker.None, terrain.Trace(MapId, Npc, Player));
			Assert.True(terrain.HasLineOfSight(MapId, Npc, Player));
		}

		[Fact]
		public void A_Hump_Above_Both_Eyes_Blocks_ByTerrain()
		{
			// A ridge 4 u high across the middle: above the 1.5 u eyes by more than the 1.5 u margin.
			var terrain = Bake(Flat((gx, _) => gx is >= 19 and <= 21
				? Ground + 4
				: Ground), []);
			Assert.Equal(LineOfSightBlocker.Terrain, terrain.Trace(MapId, Npc, Player));
		}

		[Fact]
		public void A_Bump_Inside_The_Margin_Does_Not_Block()
		{
			// 2.5 u: above the eyes, but not by the margin - the slack that keeps a dune from reading as a wall.
			var terrain = Bake(Flat((gx, _) => gx is >= 19 and <= 21
				? Ground + 2.5f
				: Ground), []);
			Assert.Equal(LineOfSightBlocker.None, terrain.Trace(MapId, Npc, Player));
		}

		// An existing folder with no bake in it is no terrain: reporting it as loaded hid that every ground-snap and
		// line-of-sight query answered nothing.
		[Fact]
		public void An_Empty_Terrain_Dir_Is_Not_Available()
		{
			Assert.False(new TerrainService(_dir, NullLogger.Instance).Available);
		}

		[Fact]
		public void A_Post_Between_Them_Is_Seen_Past()
		{
			// A 0.4 u wide post square on the eye-line. The centre ray hits it - that is what made a single-ray gate
			// call it cover - and both shoulder rays, half a unit to either side, miss it.
			var post = Wall(20, 31.8f, 32.2f);
			var terrain = Bake(Flat(), post);

			Assert.True(RdbCollisionMesh.TryParse(post, out var mesh));
			Assert.True(mesh.SegmentBlocked(Eye(Npc), Eye(Player))); // the single ray is blocked ...
			Assert.Equal(LineOfSightBlocker.None, terrain.Trace(MapId, Npc, Player)); // ... and the gate sees past it
		}

		[Fact]
		public void A_Wall_Wider_Than_The_Shoulders_Blocks_ByCollision()
		{
			// 8 u wide: all three rays end in it.
			var terrain = Bake(Flat(), Wall(20, 28, 36));
			Assert.Equal(LineOfSightBlocker.Collision, terrain.Trace(MapId, Npc, Player));
			Assert.False(terrain.HasLineOfSight(MapId, Npc, Player));
		}

		[Fact]
		public void A_Wall_Covering_Only_One_Shoulder_Does_Not_Block()
		{
			// Ends exactly on the far shoulder ray's line: the centre and one shoulder are blocked, the other clear.
			var terrain = Bake(Flat(), Wall(20, 28, 32.4f));
			Assert.Equal(LineOfSightBlocker.None, terrain.Trace(MapId, Npc, Player));
		}

		[Fact]
		public void Terrain_Is_Attributed_Before_Collision()
		{
			var terrain = Bake(Flat((gx, _) => gx is >= 19 and <= 21
				? Ground + 4
				: Ground), Wall(20, 28, 36));
			Assert.Equal(LineOfSightBlocker.Terrain, terrain.Trace(MapId, Npc, Player));
		}

		[Fact]
		public void An_Npc_Under_The_Surface_Is_Not_Blocked_By_The_Roof_Over_It()
		{
			// A cellar: the NPC and the player both stand 10 u under the grid. Every sample along the ray reads the
			// surface 10 u overhead, so a gate that trusted the heightmap here occluded at every range - the melee-only
			// aggro seen on the 7 City of Tortage spawns that sit under their grid.
			var terrain = Bake(Flat(), []);
			var npc = Npc with { Y = Ground - 10 };
			var player = Player with { Y = Ground - 10 };
			Assert.Equal(LineOfSightBlocker.None, terrain.Trace(MapId, npc, player));
		}

		[Fact]
		public void Under_The_Surface_The_Collision_Mesh_Still_Gates()
		{
			// The terrain half standing aside does not open the gate: the cellar's own wall (collision) still blocks.
			var terrain = Bake(Flat(), Wall(20, 28, 36, Ground - 15, Ground + 5));
			var npc = Npc with { Y = Ground - 10 };
			var player = Player with { Y = Ground - 10 };
			Assert.Equal(LineOfSightBlocker.Collision, terrain.Trace(MapId, npc, player));
		}

		[Fact]
		public void Either_Endpoint_Under_The_Surface_Counts()
		{
			// Only the player is under the grid (a cellar the NPC on the street cannot see into is the collision mesh's
			// job, not the heightmap's): the terrain half stands aside for that end too.
			var terrain = Bake(Flat(), []);
			var player = Player with { Y = Ground - 10 };
			Assert.Equal(LineOfSightBlocker.None, terrain.Trace(MapId, Npc, player));
		}

		[Fact]
		public void Without_A_Bake_Every_Ray_Is_Clear()
		{
			// The dir holds another map's bake and none for MapId.
			File.WriteAllBytes(Path.Combine(_dir, $"{MapId + 1}{TerrainFile.Extension}"), []);
			var terrain = new TerrainService(_dir, NullLogger.Instance);
			Assert.True(terrain.Available);
			Assert.Equal(LineOfSightBlocker.None, terrain.Trace(MapId, Npc, Player));
		}

		// A mob chasing a player up a slope walks on the slope. Without the snap it kept the height it started at, and a
		// creature killed at the top of the chase died inside the ground - Scavenger Tuut's corpse two metres under the
		// Tortage sand.
		[Fact]
		public void A_Chasing_Npc_Follows_The_Ground_Up_A_Slope()
		{
			// Flat to x=8 (the bake's own sanity sample sits there), then rising a quarter metre per cell along X: the
			// player at x=26 stands 4 m above the NPC's start at x=10.
			static float Slope(float x) => x <= 8 ? Ground : Ground + (x - 8) * 0.25f;
			var terrain = Bake(Flat((gx, _) => Slope(gx)), []);
			var world = new WorldState(terrain);
			var npc = WorldEntity.ForNpc(10, MapId, Npc with { Y = Slope(10) }, Quaternion.Identity, "Mob", Faolan.GameServer.Combat.EntityVitals.FromMax(100, 0, 100));
			npc.Hostile = true;
			npc.SightRange = 20f; // sees the player 16u up the slope
			var player = new WorldEntity(0x02000001, MapId, true, "Target", null!) { Position = new Vector3(26, Slope(26), 32) };
			world.Place(npc, MapId, npc.Position, Quaternion.Identity);
			world.Place(player, MapId, player.Position, Quaternion.Identity);

			for (var i = 0; i < 20; i++)
				world.Tick(0.1);

			Assert.True(npc.Position.X > 15f, $"the NPC should have chased up the slope, but is at x={npc.Position.X}");
			Assert.Equal(Slope(npc.Position.X), npc.Position.Y, 0.3f);
		}

		// The heightmap is the ground under every prop, so a rock is only in the surface layer. A walk heading for the
		// rock's top stands on it; one heading for the ground beside a canopy stays on the ground.
		[Fact]
		public void Standing_Height_Takes_The_Prop_Top_Only_When_It_Is_Nearer()
		{
			var terrain = Bake(Flat(), [], Flat((gx, gz) => gx is >= 20 and <= 30 && gz is >= 28 and <= 36
				? Ground + 3
				: Ground));

			Assert.Equal(Ground + 3, terrain.StandingHeight(MapId, 25, 32, Ground + 2.5f, 5f));
			Assert.Equal(Ground, terrain.StandingHeight(MapId, 25, 32, Ground + 1f, 5f));
			Assert.Equal(Ground, terrain.StandingHeight(MapId, 10, 32, Ground + 3f, 5f)); // no prop here
			Assert.Equal(Ground, terrain.GroundHeight(MapId, 25, 32)); // the ground itself is untouched
		}

		[Fact]
		public void Without_A_Surface_Layer_Standing_Height_Is_The_Ground()
		{
			var terrain = Bake(Flat(), []);
			Assert.Equal(Ground, terrain.StandingHeight(MapId, 25, 32, Ground + 3f, 5f));
		}

		// A Cunning Pirate chasing a player who stands on a rock: the rock is in the surface layer only, and the chase
		// must end on its top rather than inside it at the ground's height.
		[Fact]
		public void A_Chasing_Npc_Climbs_Onto_The_Rock_Its_Target_Stands_On()
		{
			const float rock = Ground + 3;
			var terrain = Bake(Flat(), [], Flat((gx, gz) => gx is >= 20 and <= 30 && gz is >= 28 and <= 36
				? rock
				: Ground));
			var world = new WorldState(terrain);
			var npc = WorldEntity.ForNpc(10, MapId, Npc, Quaternion.Identity, "Mob", Faolan.GameServer.Combat.EntityVitals.FromMax(100, 0, 100));
			npc.Hostile = true;
			npc.SightRange = 20f;
			var player = new WorldEntity(0x02000001, MapId, true, "Target", null!) { Position = new Vector3(26, rock, 32) };
			world.Place(npc, MapId, npc.Position, Quaternion.Identity);
			world.Place(player, MapId, player.Position, Quaternion.Identity);

			for (var i = 0; i < 60; i++)
				world.Tick(0.1);

			Assert.True(npc.Position.X >= 21f, $"the NPC should have reached the rock, but is at x={npc.Position.X}");
			Assert.Equal(rock, npc.Position.Y, 0.01f);
		}

		// A bridge deck the surface layer misses (the City of Tortage trench bridge reads the trench floor at a quarter
		// of its points): the collision mesh's floor holds whoever stands at its height, and only them.
		[Fact]
		public void Standing_Height_Takes_A_Collision_Floor_At_The_Height_Stood_On()
		{
			const float deck = Ground + 4;
			var terrain = Bake(Flat(), Deck(20, 30, 28, 36, deck));

			Assert.Equal(deck, terrain.StandingHeight(MapId, 25, 32, deck, 5f) ?? float.NaN, 0.01f);
			Assert.Equal(deck, terrain.StandingHeight(MapId, 25, 32, deck - 0.8f, 5f) ?? float.NaN, 0.01f); // a step below still lands on it
			Assert.Equal(Ground, terrain.StandingHeight(MapId, 25, 32, Ground, 5f)); // underneath: out of reach
			Assert.Equal(Ground, terrain.StandingHeight(MapId, 10, 32, deck, 5f)); // off the deck: the ground
		}

		[Fact]
		public void A_Wall_In_The_Collision_Mesh_Is_Not_A_Floor()
		{
			var terrain = Bake(Flat(), Wall(25, 28, 36));
			Assert.Equal(Ground, terrain.StandingHeight(MapId, 25, 32, Ground + 3f, 5f));
		}

		// A ramp in the collision mesh rising off the ground (the east end of the raised walkway over the City of Tortage
		// market stalls): a walker coming from the ground steps up onto it and climbs it, rather than staying on the
		// ground that is nearer its own height at every step and passing under it.
		[Fact]
		public void A_Walker_From_The_Ground_Climbs_A_Ramp()
		{
			const float top = Ground + 5;
			Vector3[] verts = [new(20, Ground + 0.2f, 30), new(30, top, 30), new(20, Ground + 0.2f, 34), new(30, top, 34)];
			var terrain = Bake(Flat(), RdbCollisionMeshTests.Actor(verts, [(0, 1, 2), (1, 3, 2)]));

			var at = new Vector3(19, Ground, 32);
			for (var x = 19.5f; x <= 29.5f; x += 0.5f)
				at = new Vector3(x, terrain.Step(MapId, at, x, 32) ?? float.NaN, 32);

			Assert.Equal(Ground + 0.2f + (29.5f - 20) / 10 * 4.8f, at.Y, 0.05f);
		}

		// The chase the in-client bug was: an NPC on the deck chasing a player along it stays on the deck.
		[Fact]
		public void A_Chasing_Npc_Crosses_A_Deck_Without_Dropping_Off_It()
		{
			const float deck = Ground + 4;
			var terrain = Bake(Flat(), Deck(10, 40, 30, 34, deck));
			var world = new WorldState(terrain);
			var npc = WorldEntity.ForNpc(10, MapId, new Vector3(12, deck, 32), Quaternion.Identity, "Mob", Faolan.GameServer.Combat.EntityVitals.FromMax(100, 0, 100));
			npc.Hostile = true;
			npc.SightRange = 25f;
			var player = new WorldEntity(0x02000001, MapId, true, "Target", null!) { Position = new Vector3(32, deck, 32) };
			world.Place(npc, MapId, npc.Position, Quaternion.Identity);
			world.Place(player, MapId, player.Position, Quaternion.Identity);

			for (var i = 0; i < 60; i++)
			{
				world.Tick(0.1);
				Assert.Equal(deck, npc.Position.Y, 0.05f);
			}

			Assert.True(npc.Position.X > 25f, $"the NPC should have crossed the deck, but is at x={npc.Position.X}");
		}

		// The edge of a raised block in the heightmap: the cell past it is the drop, even though the ground-snap
		// neighbour search would borrow the block's height for it (the Tortage trench-bridge corner chasers fell off).
		[Fact]
		public void A_Step_Off_A_Ledge_Takes_The_Cell_Under_It_Not_The_Ledge_Beside_It()
		{
			const float top = Ground + 6; // past the 5u snap tolerance, so the snap searches the neighbours
			var terrain = Bake(Flat((gx, _) => gx >= 20 ? top : Ground), []);

			Assert.Equal(top, terrain.StandingHeight(MapId, 19, 32, top, 5f) ?? float.NaN); // the snap borrows the ledge
			Assert.Null(terrain.Step(MapId, new Vector3(20, top, 32), 19, 32));
			Assert.Equal(top, terrain.Step(MapId, new Vector3(20, top, 32), 21, 32) ?? float.NaN);
		}

		// A prop's footprint in the heightmap (a building corner or a trunk, stored at its own height): a walker standing
		// in it is on the ground beside the prop, and its steps find that ground rather than a wall on every side (the
		// City of Tortage pirate that read 174 under a 153.9 foot and stood boxed in until the player came back).
		[Fact]
		public void A_Step_Inside_A_Props_Footprint_Finds_The_Ground_Beside_It()
		{
			const float prop = Ground + 20;
			var terrain = Bake(Flat((gx, gz) => gx == 20 && gz == 32 ? prop : Ground), []);

			Assert.Equal(Ground, terrain.Step(MapId, new Vector3(19.6f, Ground, 32), 20f, 32) ?? float.NaN);
			Assert.Equal(Ground, terrain.Step(MapId, new Vector3(20f, Ground, 32), 20.4f, 32) ?? float.NaN);
		}

		// An ambient pool area whose box spans the ground to 8u over it. A point at the box floor on a hill is lifted onto
		// the hill (the Tortage panther under the slope); a point with its own height on a deck inside the box stays on the
		// deck rather than being pulled down to the ground beneath (half the shipped points carry such a height).
		[Fact]
		public void A_Pool_Point_Is_Put_On_The_Ground_From_Its_Own_Height()
		{
			const float hill = Ground + 3;
			const float deck = Ground + 4;
			var terrain = Bake(Flat((gx, _) => gx is >= 6 and <= 12 ? hill : Ground), Deck(20, 30, 28, 36, deck));
			var area = new NpcSpawnArea { MapId = MapId, BoundsMinY = Ground, BoundsMaxY = Ground + 8 };

			var onHill = AmbientPoolService.OnGround(terrain, MapId, area, new Vector3(8, Ground, 32));
			var onDeck = AmbientPoolService.OnGround(terrain, MapId, area, new Vector3(25, deck, 32));
			var unbaked = AmbientPoolService.OnGround(null, MapId, area, new Vector3(8, Ground, 32));

			Assert.Equal(hill, onHill.Y, 0.01f);
			Assert.Equal(deck, onDeck.Y, 0.01f);
			Assert.Equal(Ground, unbaked.Y);
		}

		private TerrainService Bake(byte[] heightmap, byte[] collision, byte[]? surface = null)
		{
			using (var fs = File.Create(Path.Combine(_dir, $"{MapId}{TerrainFile.Extension}")))
				TerrainFile.Write(fs, Extent, heightmap, collision, surface);

			var terrain = new TerrainService(_dir, NullLogger.Instance);
			Assert.True(terrain.Available);
			Assert.Equal(Ground, terrain.GroundHeight(MapId, 5, 5) ?? float.NaN);
			return terrain;
		}

		private static Vector3 Eye(Vector3 feet)
		{
			return feet with { Y = feet.Y + TerrainService.EyeHeight };
		}

		private static byte[] Flat(Func<int, int, float>? height = null)
		{
			return RdbHeightmapTests.Build(Extent, Extent, height ?? ((_, _) => Ground));
		}

		// A horizontal quad at height y over X[x0,x1] and Z[z0,z1], as one two-triangle collision actor.
		private static byte[] Deck(float x0, float x1, float z0, float z1, float y)
		{
			Vector3[] verts = [new(x0, y, z0), new(x1, y, z0), new(x0, y, z1), new(x1, y, z1)];
			return RdbCollisionMeshTests.Actor(verts, [(0, 1, 2), (1, 3, 2)]);
		}

		// A vertical quad in the X=x plane spanning Z[z0,z1] and Y[y0,y1] (default: from below the ground to well above
		// the eyes), as one two-triangle collision actor.
		private static byte[] Wall(float x, float z0, float z1, float y0 = Ground - 5, float y1 = Ground + 10)
		{
			Vector3[] verts = [new(x, y0, z0), new(x, y1, z0), new(x, y0, z1), new(x, y1, z1)];
			return RdbCollisionMeshTests.Actor(verts, [(0, 1, 2), (1, 3, 2)]);
		}
	}
}
