using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.GameServer.World;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Faolan.Importer.Cli
{
	// `--report terrain-spawns`: does the baked walk surface hold the NPCs where they are placed? A spawn position is a
	// point a creature stands on, so per map with spawns and a terrain file it scores
	//
	// - ground: the bare heightmap cell within 1u of the spawn's Y (props, floors and bridges legitimately miss this);
	// - stand: TerrainService.StandingHeight at the spawn's own height - the height a chaser is put down at, ground or
	//   collision floor - within 1u of it. This is the number that has to hold, on an interior above its tilemap ground
	//   as much as outdoors;
	// - boxed: NavGrid.Boxed, no half-unit step possible from the spawn, so a mob placed there could not leave it.
	//
	// Maps whose terrain file has no heightmap are listed apart: the planner does not run on them (NavGrid.Covers).
	// Run against a bake before installing it with --terrain-out <dir>.
	public static partial class ReportCli
	{
		private const float SpawnScoreTolerance = 1f;

		// The tolerance the world snaps an NPC with (WorldState.NpcGroundSnapTolerance).
		private const float SpawnSnapTolerance = 5f;

		private static async Task TerrainSpawns()
		{
			var terrain = new TerrainService(TerrainDir(), NullLogger.Instance);
			var nav = new NavGrid(terrain);
			await using var db = OpenDb();
			var spawns = await db.NpcSpawns.Select(s => new { s.MapId, s.PositionX, s.PositionY, s.PositionZ }).ToListAsync();
			var names = await db.Maps.ToDictionaryAsync(m => m.Id, m => m.Name);

			Console.WriteLine($"terrain-spawns over {TerrainDir()}: per map, the share of NPC spawns within {SpawnScoreTolerance}u of");
			Console.WriteLine("the bare ground and of the standing height, and the share boxed in (no step out).");
			Console.WriteLine($"{"map",6}  {"name",-32} {"spawns",6} {"ground",7} {"stand",7} {"boxed",7}");
			var uncovered = 0;
			foreach (var group in spawns.GroupBy(s => s.MapId).OrderBy(g => g.Key))
			{
				var mapId = group.Key;
				var name = names.GetValueOrDefault(mapId) ?? "?";
				if (!terrain.Covers(mapId))
				{
					uncovered++;
					Console.WriteLine($"{mapId,6}  {Trim(name),-32} {group.Count(),6}  no heightmap - the planner does not run here");
					continue;
				}

				int n = 0, ground = 0, stand = 0, boxed = 0;
				foreach (var s in group)
				{
					n++;
					if (terrain.GroundHeight(mapId, s.PositionX, s.PositionZ) is { } g && MathF.Abs(g - s.PositionY) <= SpawnScoreTolerance)
						ground++;
					if (terrain.StandingHeight(mapId, s.PositionX, s.PositionZ, s.PositionY, SpawnSnapTolerance) is { } h
					    && MathF.Abs(h - s.PositionY) <= SpawnScoreTolerance)
						stand++;
					if (nav.Boxed(mapId, new Vector3(s.PositionX, s.PositionY, s.PositionZ)))
						boxed++;
				}

				Console.WriteLine($"{mapId,6}  {Trim(name),-32} {n,6} {Pct(ground, n),7} {Pct(stand, n),7} {Pct(boxed, n),7}");
			}

			Console.WriteLine($"{uncovered} map(s) with spawns have no heightmap.");

			static string Trim(string s) => s.Length > 32 ? s[..32] : s;
			static string Pct(int k, int n) => $"{100.0 * k / n:0}%";
		}
	}
}
