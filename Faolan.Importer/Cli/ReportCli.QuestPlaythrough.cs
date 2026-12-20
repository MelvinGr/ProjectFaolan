using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Faolan.Core.Enums;
using Faolan.Importer.Audit;
using Microsoft.Data.Sqlite;

namespace Faolan.Importer.Cli
{
	// `--report quest-playthrough` - every quest played headless through the server's quest engine on a scratch copy of
	// the database (QuestPlaythrough): granted, its later objectives fired too early (nothing may land), then each
	// objective fired in order until it completes and hands over its successor. The arg is a comma list of quest ids, or
	// a path ending in .tsv to write every result to; with no arg the table goes to the system temp dir.
	public static partial class ReportCli
	{
		private static async Task<int> QuestPlaythroughReport(string? arg)
		{
			_db ??= CliConfig.ResolveDatabase(_options.Configuration);
			if (_db.Value.Provider != FaolanDbProvider.Sqlite)
			{
				Console.Error.WriteLine("quest-playthrough plays on a copy of a SQLite database; the configured database is not SQLite.");
				return 1;
			}

			var source = new SqliteConnectionStringBuilder(_db.Value.Connection).DataSource;
			var only = arg != null && !arg.EndsWith(".tsv", StringComparison.OrdinalIgnoreCase)
				? arg.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(uint.Parse).ToHashSet()
				: null;

			var results = await QuestPlaythrough.Run(source, only, (done, total) =>
			{
				if (done % 250 == 0 || done == total)
					Console.Error.WriteLine($"  played {done}/{total}");
			});

			if (only != null)
			{
				foreach (var r in results)
					Console.WriteLine($"{r.QuestId} {r.Name}: {r.Outcome}{(r.Detail.Length > 0 ? $" - {r.Detail}" : "")}");
				return 0;
			}

			Console.WriteLine($"quest-playthrough: {results.Count} quest steps");
			foreach (var g in results.GroupBy(r => r.Outcome).OrderByDescending(g => g.Count()))
				Console.WriteLine($"  {g.Key,-22} {g.Count(),5}");

			var failed = results.Where(r => r.Failed).ToList();
			if (failed.Count > 0)
			{
				Console.WriteLine();
				Console.WriteLine("  failures by cause:");
				foreach (var g in failed.GroupBy(r => (r.Outcome, Cause: Cause(r.Detail))).OrderByDescending(g => g.Count()).Take(40))
					Console.WriteLine($"    {g.Count(),5}  {g.Key.Outcome,-22} {g.Key.Cause}  (e.g. {g.First().QuestId} {g.First().Name})");
			}

			var blocked = results.Where(r => r.Outcome == "blocked").ToList();
			if (blocked.Count > 0)
			{
				Console.WriteLine();
				Console.WriteLine("  blocked, by what is missing:");
				foreach (var g in blocked.GroupBy(r => Cause(r.Detail)).OrderByDescending(g => g.Count()).Take(20))
					Console.WriteLine($"    {g.Count(),5}  {g.Key}  (e.g. {g.First().QuestId} {g.First().Name})");
			}

			var path = arg ?? Path.Combine(Path.GetTempPath(), "quest-playthrough.tsv");
			var sb = new StringBuilder("quest_id\tquest\toutcome\tgoal_id\tdetail\n");
			foreach (var r in results)
				sb.Append($"{r.QuestId}\t{r.Name}\t{r.Outcome}\t{r.GoalId}\t{r.Detail}\n");
			await File.WriteAllTextAsync(path, sb.ToString());
			Console.WriteLine();
			Console.WriteLine($"  every result: {path}");
			return 0;

			// The detail with the quest's own ids and names taken out, so one cause groups across quests.
			static string Cause(string detail)
			{
				var s = System.Text.RegularExpressions.Regex.Replace(detail, @"goal \d+ \(([A-Za-z]+)[^)]*\)", "goal ($1)");
				return System.Text.RegularExpressions.Regex.Replace(s, @"\d+", "N");
			}
		}
	}
}
