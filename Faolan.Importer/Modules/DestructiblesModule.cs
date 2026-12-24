using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database.Tables;
using Faolan.Importer.Cli;
using Faolan.Importer.Extractors;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Importer.Modules
{
	/// <summary>
	///     The breakable objects' hit, break and restore visuals (<see cref="DestructibleType" />), harvested per
	///     intact geometry by <see cref="DestructibleExtractor" />.
	/// </summary>
	/// <remarks>
	///     A kind this run harvested has its steps replaced; a kind it did not see is kept, since the stored one was
	///     measured over captures this run may not hold. Insert adds only kinds with no row. Overwrite clears every
	///     kind first.
	/// </remarks>
	public sealed class DestructiblesModule : IImportModule
	{
		public IReadOnlyList<string> DependsOn => [];

		public IReadOnlySet<WriteMode> SupportedModes => new HashSet<WriteMode>
		{
			WriteMode.Upsert,
			WriteMode.Overwrite,
			WriteMode.Insert
		};

		public ImportSource Source => ImportSource.Captures;

		public string Description => "Breakable objects' hit/break/restore visual sequences and respawn time, per intact geometry.";
		public string Name => "destructibles";

		public async Task<ImportResult> RunAsync(ImportContext ctx)
		{
			var skipped = 0;
			var observed = new List<DestructibleExtractor.Observation>();
			foreach (var capture in ctx.Captures)
			{
				observed.AddRange(DestructibleExtractor.Extract(capture.Packets, out var tooWide));
				skipped += tooWide;
			}

			var harvested = DestructibleExtractor.Merge(observed);
			var mode = ctx.ModeFor(Name);
			if (mode == WriteMode.Overwrite)
			{
				// The steps are removed by hand: EF turns a kind deleted and re-added in one save into an update, which
				// cascades to nothing and would leave the old steps in the new ones' way.
				ctx.Db.DestructibleVisualSteps.RemoveRange(await ctx.Db.DestructibleVisualSteps.ToListAsync());
				ctx.Db.DestructibleTypes.RemoveRange(await ctx.Db.DestructibleTypes.ToListAsync());
			}

			var stored = mode == WriteMode.Overwrite
				? []
				: await ctx.Db.DestructibleTypes.Include(t => t.Steps).ToDictionaryAsync(t => t.GeometryAssetId);

			// Parents first, children after: the cascade on a replaced kind's steps must run before its new steps are
			// added (Faolan.Core.Database/AGENTS.md, the EF traps).
			// A kind this run broke but never saw stand again keeps the restore an earlier harvest measured.
			var written = new List<DestructibleExtractor.Entry>();
			var keptRestores = new Dictionary<uint, List<DestructibleExtractor.Step>>();
			foreach (var e in harvested)
			{
				if (stored.TryGetValue(e.GeometryAssetId, out var row))
				{
					if (mode == WriteMode.Insert)
						continue;

					keptRestores[e.GeometryAssetId] = row.Steps.Where(st => st.Phase == DestructiblePhase.Restore).OrderBy(st => st.Sequence)
						.Select(st => new DestructibleExtractor.Step(st.Kind, st.Name, Words(st))).ToList();
					ctx.Db.DestructibleVisualSteps.RemoveRange(row.Steps);
					row.RespawnSeconds = e.RespawnSeconds ?? row.RespawnSeconds;
				}
				else
				{
					ctx.Db.DestructibleTypes.Add(new DestructibleType
					{
						GeometryAssetId = e.GeometryAssetId,
						RespawnSeconds = e.RespawnSeconds
					});
				}

				written.Add(e);
			}

			await ctx.Db.SaveChangesAsync();

			var steps = 0;
			foreach (var e in written)
			{
				var restore = e.Restore.Count > 0 || !keptRestores.TryGetValue(e.GeometryAssetId, out var kept)
					? e.Restore
					: kept;

				steps += AddSteps(ctx, e.GeometryAssetId, DestructiblePhase.Hit, e.Hit);
				steps += AddSteps(ctx, e.GeometryAssetId, DestructiblePhase.Break, e.Break);
				steps += AddSteps(ctx, e.GeometryAssetId, DestructiblePhase.Restore, restore);
			}

			await ctx.Db.SaveChangesAsync();

			var lines = written.Select(e => $"  geometry {e.GeometryAssetId}: {e.Breaks} break(s), hit {e.Hit.Count} / break {e.Break.Count} / restore {e.Restore.Count} step(s)"
			                                + (e.RespawnSeconds is { } s ? $", respawn {s:F1}s" : ", never seen restored"));
			return new ImportResult($"{observed.Count} break(s) over {harvested.Count} kind(s), {written.Count} written, {steps} step row(s)"
			                        + (skipped > 0 ? $"; {skipped} visual change(s) wider than {DestructibleExtractor.MaxWords} words skipped" : "") + ".\n"
			                        + string.Join("\n", lines));
		}

		private static int AddSteps(ImportContext ctx, uint geometry, DestructiblePhase phase, IReadOnlyList<DestructibleExtractor.Step> steps)
		{
			for (var i = 0; i < steps.Count; i++)
			{
				var w = steps[i].Words;
				ctx.Db.DestructibleVisualSteps.Add(new DestructibleVisualStep
				{
					GeometryAssetId = geometry,
					Phase = phase,
					Sequence = i,
					Kind = steps[i].Kind,
					Name = steps[i].Name,
					Word0 = w.Count > 0 ? w[0] : 0,
					Word1 = w.Count > 1 ? w[1] : 0,
					Word2 = w.Count > 2 ? w[2] : 0,
					Word3 = w.Count > 3 ? w[3] : 0,
					Word4 = w.Count > 4 ? w[4] : 0,
					Word5 = w.Count > 5 ? w[5] : 0
				});
			}

			return steps.Count;
		}

		private static uint[] Words(DestructibleVisualStep s)
		{
			return [s.Word0, s.Word1, s.Word2, s.Word3, s.Word4, s.Word5];
		}
	}
}
