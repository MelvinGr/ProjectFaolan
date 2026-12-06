using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database.Tables;
using Faolan.Importer.Cli;
using Faolan.Importer.Extractors;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Importer.Modules
{
	/// <summary>
	///     Where a quest hand-in's trade window opens: the line each captured <c>KnubotStartTrade</c> follows, stamped on
	///     every conversation node that speaks it (<see cref="ConversationNode.TradeLineId" />).
	/// </summary>
	/// <remarks>
	///     It declares no dependency on <c>conversations</c> for the reason <c>rdb-dialogue-scripts</c> gives: a
	///     dependency runs that module too, and its rebuild replaces the whole graph. It only stamps nodes and never
	///     clears one, so it is safe to run over a corpus smaller than the one the graph was built from. The rebuild
	///     re-inserts the nodes without the column, so re-run this module after one.
	/// </remarks>
	public sealed class ConversationTradesModule : IImportModule
	{
		public IReadOnlyList<string> DependsOn => [];

		public IReadOnlySet<WriteMode> SupportedModes => new HashSet<WriteMode>
		{
			WriteMode.Upsert
		};

		public ImportSource Source => ImportSource.Captures;
		public bool InDefaultSet => false;

		public string Description => "The line a quest hand-in's trade window follows (KnubotStartTrade), stamped on the conversation nodes, opt-in.";
		public string Name => "conversation-trades";

		public async Task<ImportResult> RunAsync(ImportContext ctx)
		{
			var lines = ctx.Captures.SelectMany(c => ConversationTradeExtractor.Extract(c.Packets)).ToList();
			var distinct = lines.ToHashSet();
			if (distinct.Count == 0)
				return new ImportResult("no KnubotStartTrade in these captures - nothing to stamp.");

			var category = uint.Parse(ConversationTradeExtractor.LineCategory, CultureInfo.InvariantCulture);
			var speaking = await ctx.Db.Set<ConversationScreen>().AsNoTracking()
				.Where(s => s.Category == category && distinct.Contains(s.ScreenId))
				.Select(s => new { s.ConversationNodeId, s.ScreenId })
				.ToListAsync();
			var byNode = speaking.GroupBy(s => s.ConversationNodeId).ToDictionary(g => g.Key, g => g.Min(s => s.ScreenId));

			var stamped = 0;
			foreach (var node in await ctx.Db.Set<ConversationNode>().Where(n => byNode.Keys.Contains(n.Id)).ToListAsync())
			{
				var line = byNode[node.Id];
				if (node.TradeLineId == line)
					continue;

				node.TradeLineId = line;
				stamped++;
			}

			await ctx.Db.SaveChangesAsync();
			var unplaced = distinct.Count(l => !speaking.Any(s => s.ScreenId == l));
			return new ImportResult($"{lines.Count} trade window(s) after {distinct.Count} distinct line(s); {byNode.Count} node(s) speak one, {stamped} newly stamped; " +
			                        $"{unplaced} line(s) on no stored node.");
		}
	}
}
