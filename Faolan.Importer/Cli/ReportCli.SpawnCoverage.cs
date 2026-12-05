using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Faolan.Importer.Captures;
using Faolan.Importer.Extractors;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Importer.Cli
{
	// `--report spawn-coverage --report-arg <mapId>`: which stored spawns on a map the captures confirm, which they
	// contradict and which they cannot speak to.
	//
	// A stored spawn is CONFIRMED when some capture spawned its type within `MatchRadius` of it. It is CONTRADICTED when
	// the capture's player was close enough to have streamed it - another captured spawn stands within
	// `CoverageRadius` - and retail never sent one of its type there. Anything else is UNCOVERED: no capture looked.
	// The neighbour is the coverage proxy because retail streams by distance, so a viewer that received the neighbour
	// would have received this one too. Captured spawns with no stored row of their type nearby are listed as MISSING.
	public static partial class ReportCli
	{
		private const float SpawnMatchRadius = 10f;
		private const float SpawnCoverageRadius = 25f;

		private static void SpawnCoverage(IReadOnlyList<NamedCapture> captures, string? arg)
		{
			// <mapId> or <mapId>:<npc name>; a name also lists every captured instance of it, per capture.
			var parts = (arg ?? "").Split(':', 2);
			if (!uint.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var mapId))
			{
				Console.WriteLine("spawn-coverage: --report-arg <mapId>[:<npc name>] (e.g. 4020 or \"4020:Tortage Pirate\")");
				return;
			}

			var name = parts.Length > 1 ? parts[1] : null;
			bool Named(string? n) => name == null || string.Equals(n, name, StringComparison.OrdinalIgnoreCase);

			var perCapture = captures.Select(c => (c.Name, Spawns: NpcSpawnExtractor.Extract(c.Packets).Where(e => e.MapId == mapId && e.TemplateId != 0 && Named(e.Name)).ToList())).ToList();
			var captured = perCapture.SelectMany(c => c.Spawns).Select(e => (e.TemplateId, e.Name, Pos: new Vector3(e.X, e.Y, e.Z))).ToList();

			using var db = OpenDb();
			var stored = db.NpcSpawns.AsNoTracking().Include(s => s.NpcTemplate).Where(s => s.MapId == mapId).ToList().Where(s => Named(s.NpcTemplate?.Name)).ToList();

			if (name != null)
			{
				// A handle is reused over a capture, so an instance is a run of spawns on one handle and type; its first
				// position is where it stood when first streamed, its others where it was on each re-stream.
				foreach (var (captureName, spawns) in perCapture)
				{
					Console.WriteLine($"--- captured in {captureName}:");
					foreach (var g in spawns.GroupBy(e => (e.Handle, e.TemplateId)))
					{
						var positions = g.Select(e => new Vector3(e.X, e.Y, e.Z)).ToList();
						var spread = positions.Max(p => Vector3.Distance(p, positions[0]));
						Console.WriteLine($"  0x{g.Key.Handle:X6} t{g.Key.TemplateId,-6} x{positions.Count,-3} first ({positions[0].X:F1}, {positions[0].Y:F1}, {positions[0].Z:F1})  spread {spread:F1}u");
					}
				}

				Console.WriteLine();
			}

			Console.WriteLine($"=== spawn coverage, map {mapId}: {stored.Count} stored spawn(s), {captured.Count} captured spawn record(s) ===");
			Console.WriteLine($"    match radius {SpawnMatchRadius}u, coverage radius {SpawnCoverageRadius}u");
			Console.WriteLine();

			var verdicts = new List<(string Verdict, string Line)>();
			foreach (var s in stored.OrderBy(s => s.NpcTemplate?.Name).ThenBy(s => s.PositionX))
			{
				var pos = new Vector3(s.PositionX, s.PositionY, s.PositionZ);
				var verdict = captured.Any(c => c.TemplateId == s.NpcTemplateId && Vector3.Distance(c.Pos, pos) <= SpawnMatchRadius) ? "confirmed"
					: captured.Any(c => Vector3.Distance(c.Pos, pos) <= SpawnCoverageRadius) ? "CONTRADICTED"
					: "uncovered";
				verdicts.Add((verdict, $"  {verdict,-12} {s.Id,10}  {s.NpcTemplate?.Name,-28} t{s.NpcTemplateId,-6} L{s.Level,-3} hp {s.Health,6} wire {s.WireHealth?.ToString(CultureInfo.InvariantCulture) ?? "-",6}  " +
				                         $"({s.PositionX:F1}, {s.PositionY:F1}, {s.PositionZ:F1}){(s.PlacementId != null ? "  rdb" : "")}{(s.NpcSpawnAreaId != null ? "  area" : "")}"));
			}

			foreach (var group in verdicts.GroupBy(v => v.Verdict).OrderBy(g => g.Key))
			{
				Console.WriteLine($"--- {group.Key}: {group.Count()}");
				foreach (var (_, line) in group)
					Console.WriteLine(line);
				Console.WriteLine();
			}

			var missing = captured.Where(c => !stored.Any(s => s.NpcTemplateId == c.TemplateId &&
			                                                   Vector3.Distance(new Vector3(s.PositionX, s.PositionY, s.PositionZ), c.Pos) <= SpawnMatchRadius))
				.GroupBy(c => (c.TemplateId, X: MathF.Round(c.Pos.X), Z: MathF.Round(c.Pos.Z))).Select(g => g.First()).ToList();
			Console.WriteLine($"--- MISSING (captured, no stored row of the type within {SpawnMatchRadius}u): {missing.Count}");
			foreach (var m in missing)
				Console.WriteLine($"  {m.Name,-28} t{m.TemplateId,-6} ({m.Pos.X:F1}, {m.Pos.Y:F1}, {m.Pos.Z:F1})");
		}
	}
}
