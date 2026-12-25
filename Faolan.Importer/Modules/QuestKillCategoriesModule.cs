using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database.Tables;
using Faolan.Core.Network.Codecs.Quest;
using Faolan.Importer.Cli;
using Faolan.Importer.Extractors;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Importer.Modules
{
	/// <summary>
	///     Which NPC types belong to the creature categories kill objectives name (<see cref="KillCategoryMember" />),
	///     from the captured kills that advanced such a goal (<see cref="QuestKillCreditExtractor" />).
	/// </summary>
	/// <remarks>
	///     Additive: insert adds only the pairs the table lacks; upsert also raises a known pair's kill count, never lowers
	///     it, so a run over fewer captures than the table was built from loses nothing.
	/// </remarks>
	public sealed class QuestKillCategoriesModule : IImportModule
	{
		public IReadOnlyList<string> DependsOn => [nameof(NpcsModule), nameof(QuestsModule)];

		public IReadOnlySet<WriteMode> SupportedModes => new HashSet<WriteMode>
		{
			WriteMode.Insert,
			WriteMode.Upsert
		};

		public ImportSource Source => ImportSource.Captures;
		public bool InDefaultSet => false;

		public string Description => "Which NPC types count for a kill objective that names a creature category, from the captured kills that advanced one (opt-in).";
		public string Name => "quest-kill-categories";

		public async Task<ImportResult> RunAsync(ImportContext ctx)
		{
			var categories = await ctx.Db.QuestGoalDefinitions.AsNoTracking()
				.Where(g => g.TrailingCategory == QuestProgress.CreatureCategoryNameCategory && g.TrailingRefId > 0)
				.ToDictionaryAsync(g => (g.QuestDefinitionId, g.GoalId), g => g.TrailingRefId);
			var templates = await ctx.Db.NpcTemplates.AsNoTracking().Select(t => t.TemplateId).ToHashSetAsync();
			var existing = await ctx.Db.KillCategoryMembers.ToDictionaryAsync(m => (m.CategoryId, m.NpcTemplateId));
			var upsert = ctx.ModeFor(Name) == WriteMode.Upsert;

			var evidence = QuestKillCreditExtractor.Merge(ctx.Captures.SelectMany(c => QuestKillCreditExtractor.Extract(c.Packets)))
				.Where(c => c.Kills > 0 && categories.ContainsKey((c.QuestId, c.GoalId)))
				.GroupBy(c => (Category: categories[(c.QuestId, c.GoalId)], c.TemplateId))
				.Select(g => (g.Key.Category, g.Key.TemplateId, g.First().Name, Kills: (uint)g.Sum(c => c.Kills)))
				.ToList();

			int added = 0, raised = 0, unknown = 0;
			foreach (var (category, template, name, kills) in evidence)
			{
				if (!templates.Contains(template))
				{
					unknown++;
					ctx.Out.WriteLine($"  skipped: NPC template {template} ({name}) is not in the database");
				}
				else if (existing.TryGetValue((category, template), out var row))
				{
					if (!upsert || kills <= row.Kills)
						continue;

					row.Kills = kills;
					raised++;
				}
				else
				{
					ctx.Db.KillCategoryMembers.Add(new KillCategoryMember { CategoryId = category, NpcTemplateId = template, Kills = kills });
					added++;
					ctx.Out.WriteLine($"  category {category}: {name} ({template}), {kills} counted kill(s)");
				}
			}

			await ctx.Db.SaveChangesAsync();
			return new ImportResult($"{evidence.Count} (category, NPC) pair(s) seen: {added} added, {raised} refreshed, {unknown} skipped (NPC template unknown).");
		}
	}
}
