using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Importer.Cli;
using Faolan.Importer.Extractors;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Importer.Modules
{
	/// <summary>
	///     Stamps each quest pickup object with the item it hands over (<c>WorldObject.PickupItemId</c>), harvested from
	///     the captures where one was used (<see cref="QuestPickupExtractor" />).
	/// </summary>
	/// <remarks>
	///     It only enriches world objects that are already imported, matched by map and position, and writes nothing
	///     else, so it is safe to run on a populated database. An object no capture used takes the item of the used
	///     objects that share its dynel template on the same map, when they all agree. Insert mode leaves a pickup that already has an item
	///     alone; upsert and overwrite take what the captures say.
	/// </remarks>
	public sealed class QuestPickupsModule : IImportModule
	{
		/// <summary>The stored position and the use-time position are the same import's coordinates for one object.</summary>
		private const float PositionTolerance = 1.0f;

		public IReadOnlyList<string> DependsOn => [];

		public IReadOnlySet<WriteMode> SupportedModes => new HashSet<WriteMode>
		{
			WriteMode.Insert,
			WriteMode.Upsert,
			WriteMode.Overwrite
		};

		public ImportSource Source => ImportSource.Captures;

		public string Description => "Quest pickups: the item each QuestItemEffect object hands over, from the captures where it was used.";
		public string Name => "quest-pickups";

		public async Task<ImportResult> RunAsync(ImportContext ctx)
		{
			var report = new List<string>();
			var pickups = QuestPickupExtractor.Merge(ctx.Captures.SelectMany(c => QuestPickupExtractor.Extract(c.Packets)), report);
			foreach (var line in report)
				Console.WriteLine($"  quest-pickups: {line}");

			var maps = pickups.Select(p => p.MapId).Distinct().ToList();
			var objects = await ctx.Db.WorldObjects.Where(o => o.QuestItemEffect > 0 && maps.Contains(o.MapId)).ToListAsync();

			int stamped = 0, kept = 0, unmatched = 0;
			foreach (var pickup in pickups)
			{
				var row = objects
					.Where(o => o.MapId == pickup.MapId)
					.Select(o => (Row: o, DistanceSq: Sq(o.PositionX - pickup.X) + Sq(o.PositionY - pickup.Y) + Sq(o.PositionZ - pickup.Z)))
					.Where(c => c.DistanceSq <= PositionTolerance * PositionTolerance)
					.OrderBy(c => c.DistanceSq)
					.Select(c => c.Row)
					.FirstOrDefault();
				if (row == null)
				{
					Console.WriteLine($"  quest-pickups: \"{pickup.Name}\" on map {pickup.MapId} at ({pickup.X:F1}, {pickup.Y:F1}, {pickup.Z:F1}) is not an imported world object - skipped.");
					unmatched++;
					continue;
				}

				if (row.PickupItemId == pickup.ItemId)
					continue;
				if (row.PickupItemId != null && ctx.ModeFor(Name) == WriteMode.Insert)
				{
					kept++;
					continue;
				}

				row.PickupItemId = pickup.ItemId;
				stamped++;
			}

			// A capture uses a few nodes of a field, never all of them: two of the twelve quarry bricks. The rest are
			// the same object placed again - the same dynel template on the same map - so they give what their used
			// siblings gave, provided every used sibling agrees.
			var shared = 0;
			foreach (var group in objects.GroupBy(o => (o.MapId, o.TemplateItemId)).Where(g => g.Key.TemplateItemId != null))
			{
				var known = group.Where(o => o.PickupItemId != null).Select(o => o.PickupItemId!.Value).Distinct().ToList();
				if (known.Count != 1)
					continue;

				foreach (var sibling in group.Where(o => o.PickupItemId == null))
				{
					sibling.PickupItemId = known[0];
					shared++;
				}
			}

			await ctx.Db.SaveChangesAsync();
			return new ImportResult($"{pickups.Count} pickup(s) harvested: {stamped} stamped, {shared} shared with identical objects" + (kept > 0 ? $", {kept} kept as stored" : "") +
			                        (unmatched > 0 ? $", {unmatched} not an imported object" : "") + ".");

			static float Sq(float v) => v * v;
		}
	}
}
