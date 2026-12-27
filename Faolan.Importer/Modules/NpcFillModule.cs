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
	///     Adds the NPCs of a placed type that the captures prove the map is short of: more of the type live on the client
	///     at once, in one spot, than the stored spawns there number.
	/// </summary>
	/// <remarks>
	///     <para>
	///         The append (<c>npcs</c> in insert mode) takes any harvested spawn within
	///         <see cref="NpcImportOps.AppendSameNpcRadius" /> of a stored one of its type to be that NPC seen again, which
	///         is right for one patroller seen mid-beat and wrong for a group: a camp of eleven Cunning Pirates stands
	///         within 25u of each other, so the first few stored ones swallow the rest. Here the evidence is a count, not
	///         a sighting. Every time a capture streams an NPC in, the NPCs of its type live on the client at that instant
	///         form one snapshot, and a spot is owed as many NPCs as the largest snapshot across all captures shows there.
	///     </para>
	///     <para>
	///         Snapshots are applied largest first. A live NPC no stored one can be (a one-to-one match, nearest pair first,
	///         within the append radius) is added only while the stored spawns within <see cref="SpotRadius" /> of it are
	///         fewer than the snapshot's live NPCs there. The cap is what keeps a wanderer from being counted twice: seen in a
	///         second session past the match radius from where the first placed it, it is unmatched, but its spot already
	///         holds as many as that session shows. An addition also counts toward every stored NPC's spot within the
	///         radius, so it is refused if any of those, or its own, would then hold more than the most any capture showed
	///         live there at once. The module ends by printing every spot the result still holds more of a
	///         type than any capture showed at once, which is the check that the cap held.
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
		/// <summary>
		///     The ground-plane radius of a spot: the neighbourhood whose stored count may not exceed what one snapshot shows
		///     live there. Wider than the match radius, so a camp counts as one place, and far narrower than the spacing
		///     between camps.
		/// </summary>
		public const float SpotRadius = 40f;

		public IReadOnlyList<string> DependsOn => [];

		public IReadOnlySet<WriteMode> SupportedModes => new HashSet<WriteMode>
		{
			WriteMode.Insert,
			WriteMode.Upsert
		};

		public ImportSource Source => ImportSource.Captures;
		public bool InDefaultSet => false;

		public string Description => "NPCs of a placed type that more were live at once than the stored spawns number, opt-in, add-only.";
		public string Name => "npc-fill";

		private sealed class Unit
		{
			public required List<(float X, float Z)> Points { get; init; }
			public required (float X, float Z) Home { get; init; }
		}

		private sealed record Snapshot(string Capture, List<NpcSpawnEntry> Live);

		public async Task<ImportResult> RunAsync(ImportContext ctx)
		{
			var (onlyMap, onlyName) = ParseFilter(ctx.ModuleArg);
			var classSpecific = await ctx.Db.Maps.Where(m => m.ClassSpecific).Select(m => m.Id).ToHashSetAsync();
			var stored = await ctx.Db.NpcSpawns.AsNoTracking().Include(s => s.PatrolNodes).ThenInclude(n => n.Waypoints).ToListAsync();
			var areas = await ctx.Db.NpcSpawnAreas.AsNoTracking().Where(a => a.NpcTemplateId != null).ToListAsync();
			var storedIds = stored.Select(s => s.Id).ToHashSet();
			var templateNames = await ctx.Db.NpcTemplates.AsNoTracking().ToDictionaryAsync(t => t.TemplateId, t => t.Name ?? "");

			// The stored NPCs of each (map, name), a variant pool counted once. Keyed by name rather than template because
			// retail rolls one of several templates of a name at a spawn point (the Cunning Pirate camp holds templates
			// 12246 and 12247 in varying shares): counted per template, each template's best moment would add up to more
			// NPCs than ever stood there.
			var units = stored.Where(s => s.ClassId == null)
				.GroupBy(s => (s.MapId, NameOf(s.NpcTemplateId, null)))
				.ToDictionary(g => g.Key, g => g.GroupBy(s => s.PlacementId ?? s.Id)
					.Select(pool => new Unit
					{
						Points = pool.SelectMany(s => s.PatrolNodes.SelectMany(n => n.Waypoints).Select(w => (w.PositionX, w.PositionZ)).Prepend((s.PositionX, s.PositionZ))).ToList(),
						Home = (pool.First().PositionX, pool.First().PositionZ)
					})
					.ToList());

			// Every capture's snapshots, per (map, type): the type's live NPCs at each instant one of them streamed in.
			var snapshots = new Dictionary<(uint Map, string Name), List<Snapshot>>();
			var moments = 0;
			var harvested = ctx.Captures.Select(c => (Capture: c, Spawns: NpcSpawnExtractor.Extract(c.Packets))).ToList();
			var chase = ChaseFilter.Build(harvested.Select(h => (h.Capture, (IReadOnlyList<NpcSpawnEntry>)h.Spawns)));
			foreach (var (capture, extracted) in harvested)
			{
				// An owned creature (a summon) is no evidence of how many of its type the world places.
				// Nor is one a chase had displaced (ChaseFilter): it stands wherever the fight took it, so it would add
				// a spot nobody is placed on.
				var npcHandles = extracted.Select(e => e.Handle).ToHashSet();
				var spawns = extracted.Where(e => e.PetOwner == 0 && !chase.IsDisplaced(e, npcHandles)).ToLookup(e => e.SourceIndex);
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
						if (!live.TryAdd(e.Handle, e) || e.TemplateId == 0 || classSpecific.Contains(e.MapId) || !units.ContainsKey((e.MapId, NameOf(e.TemplateId, e.Name))))
							continue;

						if ((onlyMap != null && e.MapId != onlyMap) || (onlyName != null && !string.Equals(e.Name, onlyName, StringComparison.OrdinalIgnoreCase)))
							continue;

						moments++;
						var together = live.Values.Where(o => o.MapId == e.MapId && NameOf(o.TemplateId, o.Name) == NameOf(e.TemplateId, e.Name) && o.Health != 0 && !InArea(o)).ToList();
						if (!snapshots.TryGetValue((e.MapId, NameOf(e.TemplateId, e.Name)), out var list))
							snapshots[(e.MapId, NameOf(e.TemplateId, e.Name))] = list = [];
						list.Add(new Snapshot(capture.Name, together));
					}
				}
			}

			var added = new List<NpcSpawn>();
			foreach (var (key, list) in snapshots)
			{
				var typeUnits = units[key];
				foreach (var snap in list.OrderByDescending(s => s.Live.Count))
				{
					foreach (var extra in Unaccounted(snap.Live, typeUnits))
					{
						// The spot already holds as many as this snapshot shows there: the extra is one of them, wandered.
						if (Near(typeUnits.Select(u => u.Home), extra) >= Near(snap.Live.Select(o => (o.X, o.Z)), extra))
							continue;

						// Nor may it push a neighbouring spot past the most any capture showed live there at once.
						var at = (extra.X, extra.Z);
						if (typeUnits.Select(u => u.Home).Where(h => Near([h], at) == 1).Prepend(at)
						    .Any(h => Near(typeUnits.Select(u => u.Home), h) + 1 > MostLive(list, h)))
							continue;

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
						typeUnits.Add(new Unit { Points = [(extra.X, extra.Z)], Home = (extra.X, extra.Z) }); // it accounts for itself from now on
						ctx.Out.WriteLine($"  map {extra.MapId} {extra.Name} t{extra.TemplateId} at ({extra.X:F1}, {extra.Y:F1}, {extra.Z:F1}) - {snap.Live.Count} live at once in {snap.Capture}");
					}
				}
			}

			await ctx.Db.SaveChangesAsync();

			// The check: around every added NPC, the stored count against the most any capture showed live there at once.
			var over = 0;
			foreach (var row in added)
			{
				var e = (row.PositionX, row.PositionZ);
				var now = Near(units[(row.MapId, NameOf(row.NpcTemplateId, null))].Select(u => u.Home), e);
				var most = MostLive(snapshots[(row.MapId, NameOf(row.NpcTemplateId, null))], e);
				if (now <= most)
					continue;

				over++;
				ctx.Out.WriteLine($"  over: map {row.MapId} t{row.NpcTemplateId} at ({row.PositionX:F1}, {row.PositionZ:F1}) - {now} stored within {SpotRadius}u, at most {most} live at once");
			}

			return new ImportResult($"{moments} streamed-in moment(s) of placed types checked; {added.Count} NPC(s) added that the stored spawns could not account for; {over} added spot(s) above the captured maximum.");

			string NameOf(uint template, string? captured)
			{
				return (templateNames.TryGetValue(template, out var name) && name.Length > 0 ? name : captured ?? "").ToLowerInvariant();
			}

			bool InArea(NpcSpawnEntry e)
			{
				return areas.Any(a => a.MapId == e.MapId && a.NpcTemplateId == e.TemplateId && e.X >= a.BoundsMinX - NpcImportOps.AppendAreaMargin &&
				                      e.X <= a.BoundsMaxX + NpcImportOps.AppendAreaMargin && e.Z >= a.BoundsMinZ - NpcImportOps.AppendAreaMargin &&
				                      e.Z <= a.BoundsMaxZ + NpcImportOps.AppendAreaMargin);
			}
		}

		// The most NPCs of the type any capture showed live within a spot's radius of this point at one instant.
		private static int MostLive(List<Snapshot> snapshots, (float X, float Z) at)
		{
			return snapshots.Max(s => Near(s.Live.Select(o => (o.X, o.Z)), at));
		}

		private static int Near(IEnumerable<(float X, float Z)> points, NpcSpawnEntry e)
		{
			return Near(points, (e.X, e.Z));
		}

		private static int Near(IEnumerable<(float X, float Z)> points, (float X, float Z) at)
		{
			return points.Count(p => (p.X - at.X) * (p.X - at.X) + (p.Z - at.Z) * (p.Z - at.Z) <= SpotRadius * SpotRadius);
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
