using System;
using System.Collections.Generic;
using System.Linq;
using Faolan.Importer.Captures;
using Faolan.Importer.Extractors;

namespace Faolan.Importer.Cli
{
	// `--report quest-kill-credit [--report-arg <quest>]`: which NPC types retail counted for each kill objective, from
	// the goal tick each kill was sent with, and which it did not count while the objective was open. The evidence
	// behind the quest-kill-categories module; a category goal's non-members show in the last column.
	public static partial class ReportCli
	{
		private static void QuestKillCredits(IReadOnlyList<NamedCapture> captures, string? arg)
		{
			var only = uint.TryParse(arg, out var quest) ? quest : (uint?)null;
			var rows = QuestKillCreditExtractor.Merge(captures.SelectMany(c => QuestKillCreditExtractor.Extract(c.Packets)).Where(c => only == null || c.QuestId == only));
			Console.WriteLine($"=== quest kill credit over {captures.Count} capture(s) ===");
			Console.WriteLine("quest\tgoal\ttemplate\tnpc\tcounted\tnot counted");
			foreach (var r in rows)
				Console.WriteLine($"{r.QuestId}\t{r.GoalId}\t{r.TemplateId}\t{r.Name}\t{r.Kills}\t{r.Uncounted}");
		}
	}
}
