using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Faolan.Importer.Cli
{
	/// <summary>
	///     Runs a resolved module plan inside one transaction, prints each module's summary and a full table delta,
	///     and either commits or, under --dry-run, rolls the whole thing back.
	/// </summary>
	/// <remarks>
	///     Migrations must already have run: they cannot execute inside a user transaction, so the caller migrates
	///     before invoking this.
	/// </remarks>
	public static class ImportRunner
	{
		/// <summary>
		///     The mode a module runs in when it does not support the one requested.
		/// </summary>
		/// <remarks>
		///     <para>
		///         Deterministic, and deliberately not <c>SupportedModes.First()</c>: that is a HashSet, so its order is
		///         unspecified and the fallback could differ between runs.
		///     </para>
		///     <para>
		///         With <c>--allow-overwrite</c> the order is Upsert (refresh in place, the closest thing to any
		///         request), then Overwrite, then Insert. Under <see cref="KeepExistingGuard" /> Insert comes before
		///         Overwrite. A guarded overwrite deletes nothing in the end, since the guard puts every deleted row back,
		///         so its result is the stored rows plus the whole rebuild, with nothing matched between them. Where a
		///         rebuild re-keys a row, that union holds it twice: spawn ids derive from the exact position, and a full
		///         corpus rebuild of <c>npcs</c> re-keys about a tenth of the shipped spawns, nearly half of them to a
		///         same-type spawn within 5 units. A module's insert mode is its own append, which matches what it adds
		///         against what is stored (<c>npcs</c> by distance, <c>conversations</c> by fold group, <c>characters</c>
		///         by name), so it is the mode that means "add only".
		///     </para>
		/// </remarks>
		public static WriteMode FallbackMode(IReadOnlySet<WriteMode> supported, bool allowOverwrite)
		{
			WriteMode[] order = allowOverwrite
				? [WriteMode.Upsert, WriteMode.Overwrite, WriteMode.Insert]
				: [WriteMode.Upsert, WriteMode.Insert, WriteMode.Overwrite];
			return order.First(supported.Contains);
		}

		public static async Task<int> RunAsync(ImportContext ctx, IReadOnlyList<IImportModule> plan)
		{
			await ctx.Out.WriteLineAsync($"Plan ({plan.Count} modules): {string.Join(" -> ", plan.Select(m => m.Name))}");
			await ctx.Out.WriteLineAsync($"Mode: {ctx.Mode}{(ctx.ModeOverrides.Count > 0 ? " (" + string.Join(", ", ctx.ModeOverrides.Select(o => $"{o.Key}={o.Value}")) + ")" : "")}" + (ctx.DryRun
				? "   [DRY-RUN - nothing will be written]"
				: ""));

			var before = await TableSnapshot.CaptureAsync(ctx.Db);

			await using var tx = await ctx.Db.Database.BeginTransactionAsync();

			var guard = ctx.AllowOverwrite
				? null
				: await KeepExistingGuard.CaptureAsync(ctx.Db);
			await ctx.Out.WriteLineAsync(guard == null
				? "Existing data: --allow-overwrite - modules may change and delete existing rows."
				: "Existing data: kept - this run only adds rows and fills empty fields.");

			for (var i = 0; i < plan.Count; i++)
			{
				var module = plan[i];
				var mode = ctx.ModeFor(module.Name);
				if (!module.SupportedModes.Contains(mode))
				{
					var fallback = FallbackMode(module.SupportedModes, ctx.AllowOverwrite);
					await ctx.Out.WriteLineAsync($"[{module.Name}] WARNING: mode '{mode}' unsupported; using '{fallback}'.");
					mode = fallback;
				}

				// Record it so the module sees the mode it is actually running in - it branches on ModeFor.
				ctx.SetEffectiveMode(module.Name, mode);

				ImportResult result;
				try
				{
					result = await module.RunAsync(ctx);
				}
				catch (Exception e)
				{
					// The plan is one transaction, so a module throwing must abort everything: a half-applied plan is
					// not a state to commit, and swallowing the failure to carry on would be a silent fallback. Name
					// the module that died and the ones it took with it, then rethrow - without that the failure
					// surfaces as a bare exception and the modules sequenced after it go missing with nothing said.
					var skipped = plan.Skip(i + 1).Select(m => m.Name).ToList();
					await ctx.Out.WriteLineAsync($"[{module.Name}] FAILED: {e.GetType().Name}: {e.Message}");
					await ctx.Out.WriteLineAsync(skipped.Count == 0
						? "Nothing was written - the transaction is rolled back. It was the last module in the plan."
						: $"Nothing was written - the transaction is rolled back. {skipped.Count} module(s) never ran: {string.Join(", ", skipped)}");
					throw;
				}

				await ctx.Out.WriteLineAsync($"[{module.Name}] {result.Summary}");
			}

			if (guard != null)
				await guard.RestoreAsync(ctx.Out);

			var after = await TableSnapshot.CaptureAsync(ctx.Db);
			TableSnapshot.PrintDelta(before, after, ctx.Out);

			if (ctx.DryRun)
			{
				await tx.RollbackAsync();
				await ctx.Out.WriteLineAsync("\n[dry-run] transaction rolled back - nothing written.");
			}
			else
			{
				await tx.CommitAsync();
				await ctx.Out.WriteLineAsync("\nCommitted.");
			}

			return 0;
		}
	}
}
