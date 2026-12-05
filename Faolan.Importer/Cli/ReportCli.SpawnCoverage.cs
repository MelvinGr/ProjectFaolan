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
			if (!uint.TryParse(arg, NumberStyles.None, CultureInfo.InvariantCulture, out var mapId))
			{
				Console.WriteLine("spawn-coverage: --report-arg <mapId> (e.g. 4020)");
				return;
			}

			var captured = captures.SelectMany(c => NpcSpawnExtractor.Extract(c.Packets)).Where(e => e.MapId == mapId && e.TemplateId != 0)
				.Select(e => (e.TemplateId, e.Name, Pos: new Vector3(e.X, e.Y, e.Z))).ToList();

			using var db = OpenDb();
			var stored = db.NpcSpawns.AsNoTracking().Include(s => s.NpcTemplate).Where(s => s.MapId == mapId).ToList();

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
