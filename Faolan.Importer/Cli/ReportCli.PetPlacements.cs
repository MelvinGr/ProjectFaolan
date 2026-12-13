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
	///     <c>--report pet-placements</c>: which stored <c>NpcSpawns</c> rows are somebody's summon.
	/// </summary>
	/// <remarks>
	///     A creature with a <c>pet_owner_instance</c> (CoreCharacter f8, <see cref="NpcSpawnEntry.PetOwner" />) is owned.
	///     The owner is an NPC when its handle streamed in as a free NPC in the same capture, otherwise a player (another
	///     player's spawn is not an NPC entry, and the viewer's own instance is above the NPC handle range). The report
	///     prints the per-type census, then every row that stands within <see cref="MatchRadius" /> of an owned sighting of
	///     its own type on its own map, then the rows of types that were only ever seen player-owned.
	/// </remarks>
	public static partial class ReportCli
	{
		private const float MatchRadius = 2f;

		private static async Task PetPlacements(IReadOnlyList<NamedCapture> captures)
		{
			var owned = new List<(NpcSpawnEntry Spawn, bool ByNpc, string Capture)>();
			var freeSightings = new Dictionary<uint, int>();
			foreach (var c in captures)
			{
				var spawns = NpcSpawnExtractor.Extract(c.Packets).Where(e => e.TemplateId != 0).ToList();
				var npcHandles = spawns.Where(e => e.PetOwner == 0).Select(e => e.Handle).ToHashSet();
				foreach (var e in spawns)
				{
					if (e.PetOwner == 0)
						freeSightings[e.TemplateId] = freeSightings.GetValueOrDefault(e.TemplateId) + 1;
					else
						owned.Add((e, npcHandles.Contains(e.PetOwner), c.Name));
				}
			}

			Console.WriteLine($"{owned.Count} owned sighting(s) over {captures.Count} capture(s)");
			Console.WriteLine($"{"template",9} {"name",-32} {"player",6} {"npc",5} {"free",5}");
			foreach (var g in owned.GroupBy(o => o.Spawn.TemplateId).OrderByDescending(g => g.Count()))
			{
				var name = g.First().Spawn.Name;
				Console.WriteLine($"{g.Key,9} {(name.Length > 32 ? name[..32] : name),-32} {g.Count(o => !o.ByNpc),6} {g.Count(o => o.ByNpc),5} {freeSightings.GetValueOrDefault(g.Key),5}");
			}

			await using var db = OpenDb();
			var rows = await db.NpcSpawns.Include(s => s.NpcTemplate).AsNoTracking().ToListAsync();

			Console.WriteLine();
			Console.WriteLine($"--- stored spawns within {MatchRadius}u of an owned sighting of their own type ---");
			var matched = new HashSet<uint>();
			foreach (var r in rows)
			{
				var here = new Vector3(r.PositionX, r.PositionY, r.PositionZ);
				var hit = owned.FirstOrDefault(o => o.Spawn.MapId == r.MapId && o.Spawn.TemplateId == r.NpcTemplateId
				                                    && Vector3.Distance(here, new Vector3(o.Spawn.X, o.Spawn.Y, o.Spawn.Z)) <= MatchRadius);
				if (hit.Spawn == null)
					continue;

				matched.Add(r.Id);
				Console.WriteLine($"  {r.Id,10} map {r.MapId,-6} L{r.Level,-3} {r.NpcTemplateId,7} {r.NpcTemplate?.Name,-30} owner 0x{hit.Spawn.PetOwner:X8} {(hit.ByNpc ? "NPC" : "player")}  {hit.Capture}");
			}

			Console.WriteLine();
			Console.WriteLine("--- other stored spawns of types only ever seen player-owned (never free) ---");
			var playerOnly = owned.GroupBy(o => o.Spawn.TemplateId)
				.Where(g => g.All(o => !o.ByNpc) && !freeSightings.ContainsKey(g.Key))
				.Select(g => g.Key)
				.ToHashSet();
			foreach (var r in rows.Where(r => playerOnly.Contains(r.NpcTemplateId) && !matched.Contains(r.Id)).OrderBy(r => r.MapId))
				Console.WriteLine($"  {r.Id,10} map {r.MapId,-6} L{r.Level,-3} {r.NpcTemplateId,7} {r.NpcTemplate?.Name}");
		}
	}
}
