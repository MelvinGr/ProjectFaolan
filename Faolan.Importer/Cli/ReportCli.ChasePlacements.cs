using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Importer.Captures;
using Faolan.Importer.Extractors;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Importer.Cli
{
	/// <summary>
	///     <c>--report chase-placements</c>: which stored <c>NpcSpawns</c> rows stand where a creature was only ever seen
	///     mid-chase.
	/// </summary>
	/// <remarks>
	///     A creature that streams in displaced by a fight with a player (<see cref="ChaseFilter" />) is wherever the
	///     fight took it. The harvest skips such a sighting, but an import never deletes, so a stored row can still stand on
	///     one. A row is listed when a chasing sighting of its own template stood within
	///     <see cref="ChaseMatchRadius" /> of it and no at-peace sighting did, unless its type was never seen at
	///     peace on that map (those keep their chase sightings, as the harvest does). Each line gives the distance to the
	///     nearest at-peace sighting of the same template on the map: a few units is a camp the player fought in place,
	///     tens of units is a creature dragged off its spot.
	/// </remarks>
	public static partial class ReportCli
	{
		private const float ChaseMatchRadius = 1f;

		private static async Task ChasePlacements(IReadOnlyList<NamedCapture> captures)
		{
			var chasing = new List<(NpcSpawnEntry Spawn, string Capture)>();
			var atPeace = new Dictionary<(uint Map, uint Template), List<Vector3>>();
			var harvested = captures.Select(c => (Capture: c, Spawns: NpcSpawnExtractor.Extract(c.Packets))).ToList();
			var chase = ChaseFilter.Build(harvested.Select(h => (h.Capture, (IReadOnlyList<NpcSpawnEntry>)h.Spawns)));
			foreach (var (c, spawns) in harvested)
			{
				var npcHandles = spawns.Select(e => e.Handle).ToHashSet();
				foreach (var e in spawns.Where(e => e.TemplateId != 0 && e.PetOwner == 0))
				{
					if (chase.IsDisplaced(e, npcHandles))
						chasing.Add((e, c.Name));
					else
					{
						if (!atPeace.TryGetValue((e.MapId, e.TemplateId), out var list))
							atPeace[(e.MapId, e.TemplateId)] = list = [];
						list.Add(new Vector3(e.X, e.Y, e.Z));
					}
				}
			}

			Console.WriteLine($"{chasing.Count} chasing sighting(s) over {captures.Count} capture(s)");

			await using var db = OpenDb();
			var rows = await db.NpcSpawns.Include(s => s.NpcTemplate).AsNoTracking().ToListAsync();

			Console.WriteLine($"--- stored spawns within {ChaseMatchRadius}u of a chasing sighting of their own type and of no at-peace one ---");
			Console.WriteLine($"  {"id",10} {"map",-10} {"lvl",-4} {"template",7} {"name",-30} {"home",7}  capture");
			var listed = 0;
			foreach (var r in rows.OrderBy(r => r.MapId).ThenBy(r => r.NpcTemplateId))
			{
				var here = new Vector3(r.PositionX, r.PositionY, r.PositionZ);
				var hit = chasing.FirstOrDefault(o => o.Spawn.MapId == r.MapId && o.Spawn.TemplateId == r.NpcTemplateId
				                                     && Vector3.Distance(here, new Vector3(o.Spawn.X, o.Spawn.Y, o.Spawn.Z)) <= ChaseMatchRadius);
				if (hit.Spawn == null)
					continue;

				// A type never seen at peace on the map keeps its chase sightings as placements (the harvest's own
				// fallback), so its rows are not listed.
				if (!atPeace.TryGetValue((r.MapId, r.NpcTemplateId), out var peace))
					continue;

				var home = peace.Min(p => Vector3.Distance(p, here));
				if (home <= ChaseMatchRadius)
					continue;

				listed++;
				Console.WriteLine($"  {r.Id,10} map {r.MapId,-6} L{r.Level,-3} {r.NpcTemplateId,7} {r.NpcTemplate?.Name,-30} {home,7:F1}  {hit.Capture}");
			}

			Console.WriteLine($"{listed} stored spawn(s) stand only where a chaser was seen");
		}
	}
}
