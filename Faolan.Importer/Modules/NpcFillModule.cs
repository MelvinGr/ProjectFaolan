using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database.Tables;
using Faolan.Core.Network.Codecs.World;
using Faolan.Importer.Captures;
using Faolan.Importer.Cli;
using Faolan.Importer.Extractors;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Importer.Modules
{
	/// <summary>
	///     Adds the NPCs of a placed type that the captures prove the map is short of: more of the type streamed in at
	///     once, in one spot, than the stored spawns there can account for.
	/// </summary>
	/// <remarks>
	///     <para>
	///         The append (<c>npcs</c> in insert mode) takes any harvested spawn within
	///         <see cref="NpcImportOps.AppendSameNpcRadius" /> of a stored one of its type to be that NPC seen again, which
	///         is right for one patroller seen mid-beat and wrong for a group: the ten Tortage Pirates on the Tortage City
	///         docks stand within 25u of each other, so the six stored ones swallowed the other four. Here the unit of
	///         evidence is a moment rather than a sighting. Every time a capture streams an NPC in, the NPCs of its type
	///         live on the client at that instant are matched one-to-one to the stored ones, nearest first, within the same
	///         radius; one stored NPC can be only one live NPC. What is left over is an NPC the database does not place.
	///     </para>
	///     <para>
	///         A variant pool (stored spawns sharing a <see cref="NpcSpawn.PlacementId" />) is one NPC, and a stored
	///         patroller stands anywhere on its route. Only types the map already places are filled, which keeps summons and
	///         trigger spawns out; spawns inside an ambient area of their type, captured corpses (wire health 0) and
	///         class-specific maps are skipped. An added NPC stands where it was first streamed, with no route. It adds
	///         rows and never changes or deletes one, and prints each addition so it can be checked by eye.
	///     </para>
	/// </remarks>
	public sealed class NpcFillModule : IImportModule
	{
		public IReadOnlyList<string> DependsOn => [];

		public IReadOnlySet<WriteMode> SupportedModes => new HashSet<WriteMode>
		{
			WriteMode.Insert,
			WriteMode.Upsert
		};

		public ImportSource Source => ImportSource.Captures;
		public bool InDefaultSet => false;

		public string Description => "NPCs of a placed type that more streamed in at once than the stored spawns account for, opt-in, add-only.";
		public string Name => "npc-fill";

		private sealed class Unit
		{
			public required List<(float X, float Z)> Points { get; init; }
		}

		public async Task<ImportResult> RunAsync(ImportContext ctx)
		{
			var (onlyMap, onlyName) = ParseFilter(ctx.ModuleArg);
			var classSpecific = await ctx.Db.Maps.Where(m => m.ClassSpecific).Select(m => m.Id).ToHashSetAsync();
			var stored = await ctx.Db.NpcSpawns.AsNoTracking().Include(s => s.PatrolNodes).ThenInclude(n => n.Waypoints).ToListAsync();
			var areas = await ctx.Db.NpcSpawnAreas.AsNoTracking().Where(a => a.NpcTemplateId != null).ToListAsync();
			var storedIds = stored.Select(s => s.Id).ToHashSet();

			// The stored NPCs of each (map, type), a variant pool counted once.
			var units = stored.Where(s => s.ClassId == null)
				.GroupBy(s => (s.MapId, s.NpcTemplateId))
				.ToDictionary(g => g.Key, g => g.GroupBy(s => s.PlacementId ?? s.Id)
					.Select(pool => new Unit
					{
						Points = pool.SelectMany(s => s.PatrolNodes.SelectMany(n => n.Waypoints).Select(w => (w.PositionX, w.PositionZ)).Prepend((s.PositionX, s.PositionZ))).ToList()
					})
					.ToList());

			var added = new List<NpcSpawn>();
			var moments = 0;
			foreach (var capture in ctx.Captures)
			{
				// An owned creature (a summon) is no evidence of how many of its type the world places.
				var spawns = NpcSpawnExtractor.Extract(capture.Packets).Where(e => e.PetOwner == 0).ToLookup(e => e.SourceIndex);
				var live = new Dictionary<uint, NpcSpawnEntry>();
				for (var i = 0; i < capture.Packets.Count; i++)
				{
					var p = capture.Packets[i];
					if (p is { IsDownload: true, IsIirCarrier: true })
					{
						if (p.SubOpcode == PlayfieldFCodec.Opcode)
							live.Clear(); // a new map: nothing of the old one is on the client
						else if (p.SubOpcode == N3ToClientQuitCodec.Opcode && p.TryParse(N3ToClientQuitCodec.Parse, out var quit))
							live.Remove(quit.Handle);
					}

					foreach (var e in spawns[i])
					{
						// The first spawn of a live run is where it stood when streamed in; a re-send keeps that.
						if (!live.TryAdd(e.Handle, e) || e.TemplateId == 0 || classSpecific.Contains(e.MapId) || !units.TryGetValue((e.MapId, e.TemplateId), out var typeUnits))
							continue;

						if ((onlyMap != null && e.MapId != onlyMap) || (onlyName != null && !string.Equals(e.Name, onlyName, StringComparison.OrdinalIgnoreCase)))
							continue;

						moments++;
						var together = live.Values.Where(o => o.MapId == e.MapId && o.TemplateId == e.TemplateId && o.Health != 0 && !InArea(o)).ToList();
						foreach (var extra in Unaccounted(together, typeUnits))
						{
							var id = NpcSpawn.ComputeId(extra.MapId, extra.X, extra.Y, extra.Z, null);
							if (!storedIds.Add(id))
								continue;

							var row = NpcImportOps.Populate(new NpcSpawn
							{
								Id = id,
								MapId = extra.MapId,
								PositionX = extra.X,
								PositionY = extra.Y,
								PositionZ = extra.Z
							}, extra);
							row.NpcTemplateId = extra.TemplateId;
							ctx.Db.NpcSpawns.Add(row);
							added.Add(row);
							typeUnits.Add(new Unit { Points = [(extra.X, extra.Z)] }); // it accounts for itself from now on
							ctx.Out.WriteLine($"  map {extra.MapId} {extra.Name} t{extra.TemplateId} at ({extra.X:F1}, {extra.Y:F1}, {extra.Z:F1}) - {together.Count} live at once in {capture.Name}");
						}
					}
				}
			}

			await ctx.Db.SaveChangesAsync();
			return new ImportResult($"{moments} streamed-in moment(s) of placed types checked; {added.Count} NPC(s) added that the stored spawns could not account for.");

			bool InArea(NpcSpawnEntry e)
			{
				return areas.Any(a => a.MapId == e.MapId && a.NpcTemplateId == e.TemplateId && e.X >= a.BoundsMinX - NpcImportOps.AppendAreaMargin &&
				                      e.X <= a.BoundsMaxX + NpcImportOps.AppendAreaMargin && e.Z >= a.BoundsMinZ - NpcImportOps.AppendAreaMargin &&
				                      e.Z <= a.BoundsMaxZ + NpcImportOps.AppendAreaMargin);
			}
		}

		private static (uint? Map, string? Name) ParseFilter(string? arg)
		{
			if (string.IsNullOrWhiteSpace(arg))
				return (null, null);

			var parts = arg.Split(':', 2);
			if (!uint.TryParse(parts[0], out var map))
				throw new ArgumentException($"npc-fill: --module-arg <mapId>[:<npc name>], not '{arg}'");

			return (map, parts.Length > 1 ? parts[1] : null);
		}

		// The live NPCs no stored one can be: a one-to-one match, nearest pair first, within the append radius.
		private static List<NpcSpawnEntry> Unaccounted(List<NpcSpawnEntry> together, List<Unit> typeUnits)
		{
			var pairs = new List<(float D, int Live, int Unit)>();
			for (var l = 0; l < together.Count; l++)
			for (var u = 0; u < typeUnits.Count; u++)
			{
				var e = together[l];
				var d = typeUnits[u].Points.Min(pt => MathF.Sqrt((pt.X - e.X) * (pt.X - e.X) + (pt.Z - e.Z) * (pt.Z - e.Z)));
				if (d < NpcImportOps.AppendSameNpcRadius)
					pairs.Add((d, l, u));
			}

			var liveTaken = new HashSet<int>();
			var unitTaken = new HashSet<int>();
			foreach (var (_, l, u) in pairs.OrderBy(x => x.D))
			{
				if (liveTaken.Contains(l) || unitTaken.Contains(u))
					continue;

				liveTaken.Add(l);
				unitTaken.Add(u);
			}

			// Only an NPC near the type's stored ones is filled: one far from all of them is a placement the append adds.
			return together.Where((e, l) => !liveTaken.Contains(l) && pairs.Any(x => x.Live == l)).ToList();
		}
	}
}
