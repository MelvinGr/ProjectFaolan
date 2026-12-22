using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Faolan.Importer.Audit;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Importer.Cli
{
	// `--report quest-audit` - can every quest step in the database be taken, played and turned in, and only in order?
	// DB-only (QuestAudit). The arg is either a comma list of quest ids, which prints those quests' findings in full, or
	// a path ending in .tsv to write every finding to; with no arg the table goes to the system temp dir.
	public static partial class ReportCli
	{
		private static async Task<int> QuestAuditReport(string? arg)
		{
			await using var db = OpenDb();
			var audit = await QuestAudit.Load(db);

			var only = arg != null && !arg.EndsWith(".tsv", StringComparison.OrdinalIgnoreCase)
				? arg.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(uint.Parse).ToHashSet()
				: null;
			var findings = audit.Run(only);
			var quests = await db.QuestDefinitions.AsNoTracking()
				.Select(q => new { q.QuestId, q.Name, Line = q.Line.Name })
				.ToDictionaryAsync(q => q.QuestId);

			if (only != null)
			{
				foreach (var id in only.Order())
				{
					var q = quests.GetValueOrDefault(id);
					Console.WriteLine($"{id} {q?.Name} [{q?.Line}]");
					var mine = findings.Where(f => f.QuestId == id).OrderByDescending(f => f.Severity).ToArray();
					if (mine.Length == 0)
						Console.WriteLine("  ok");
					foreach (var f in mine)
						Console.WriteLine($"  {f.Severity,-7} {f.Code,-28} {(f.GoalId is { } g ? $"goal {g}: " : "")}{f.Detail}");
				}

				return 0;
			}

			var worst = findings.GroupBy(f => f.QuestId).ToDictionary(g => g.Key, g => g.Max(f => f.Severity));
			Console.WriteLine($"quest-audit: {quests.Count} quest steps");
			Console.WriteLine($"  clean          {quests.Keys.Count(q => !worst.TryGetValue(q, out var s) || s == QuestFindingSeverity.Info)}");
			Console.WriteLine($"  blocked (data) {worst.Values.Count(s => s == QuestFindingSeverity.Blocked)}");
			Console.WriteLine($"  fail (logic)   {worst.Values.Count(s => s == QuestFindingSeverity.Fail)}");
			Console.WriteLine();
			Console.WriteLine("  code                          severity  quests");
			foreach (var code in findings.GroupBy(f => (f.Code, f.Severity)).OrderByDescending(g => g.Key.Severity).ThenByDescending(g => g.Select(f => f.QuestId).Distinct().Count()))
				Console.WriteLine($"  {code.Key.Code,-29} {code.Key.Severity,-9} {code.Select(f => f.QuestId).Distinct().Count()}");

			// The quests a player can actually be handed are where a logic failure costs a play session: list those first.
			var offered = findings.Where(f => f.Code != "no-grant").Select(f => f.QuestId).ToHashSet();
			offered.ExceptWith(findings.Where(f => f.Code == "no-grant").Select(f => f.QuestId));
			var failing = findings.Where(f => f.Severity == QuestFindingSeverity.Fail && offered.Contains(f.QuestId)).ToArray();
			if (failing.Length > 0)
			{
				Console.WriteLine();
				Console.WriteLine($"  logic failures on reachable quests ({failing.Select(f => f.QuestId).Distinct().Count()}):");
				foreach (var f in failing.OrderBy(f => f.QuestId).Take(60))
					Console.WriteLine($"    {f.QuestId,6} {quests.GetValueOrDefault(f.QuestId)?.Name,-32} {f.Code,-26} {f.Detail}");
				if (failing.Length > 60)
					Console.WriteLine($"    ... {failing.Length - 60} more in the table");
			}

			var path = arg ?? Path.Combine(Path.GetTempPath(), "quest-audit.tsv");
			var sb = new StringBuilder("quest_id\tquest\tline\tgoal_id\tseverity\tcode\tdetail\n");
			foreach (var f in findings.OrderBy(f => f.QuestId).ThenBy(f => f.GoalId))
			{
				var q = quests.GetValueOrDefault(f.QuestId);
				sb.Append($"{f.QuestId}\t{q?.Name}\t{q?.Line}\t{f.GoalId}\t{f.Severity}\t{f.Code}\t{f.Detail}\n");
			}

			await File.WriteAllTextAsync(path, sb.ToString());
			Console.WriteLine();
			Console.WriteLine($"  every finding: {path}");
			return 0;
		}
	}
}
