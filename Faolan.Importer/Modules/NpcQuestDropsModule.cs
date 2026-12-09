using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Importer.Cli;
using Faolan.Importer.Extractors;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Importer.Modules
{
	/// <summary>
	///     Which NPC types drop which quest items, with the drop evidence (<see cref="NpcQuestDrop" />): each captured kill
	///     paired with the loot bag it dropped (<see cref="NpcKillLootExtractor" />), kept to the quest-typed items.
	/// </summary>
	/// <remarks>
	///     Additive: insert adds only the pairs the table lacks; upsert also refreshes a known pair's counts, but only
	///     upward, so a run over fewer captures than the table was built from never shrinks the evidence. A pair whose
	///     NPC template or item is not in the database is skipped and counted (the npcs and items modules add them).
	/// </remarks>
	public sealed class NpcQuestDropsModule : IImportModule
	{
		public IReadOnlyList<string> DependsOn => [nameof(ItemsModule), nameof(NpcsModule)];

		public IReadOnlySet<WriteMode> SupportedModes => new HashSet<WriteMode>
		{
			WriteMode.Insert,
			WriteMode.Upsert
		};

		public ImportSource Source => ImportSource.Captures;
		public bool InDefaultSet => false;

		public string Description => "Which NPC types drop which quest items, and how often, from captured kills and their bags (opt-in).";
		public string Name => "npc-quest-drops";

		public async Task<ImportResult> RunAsync(ImportContext ctx)
		{
			var questItems = await ctx.Db.Items.AsNoTracking().Where(i => i.Type == ItemType.Quest).Select(i => i.Id).ToHashSetAsync();
			var templates = await ctx.Db.NpcTemplates.AsNoTracking().Select(t => t.TemplateId).ToHashSetAsync();
			var evidence = NpcKillLootExtractor.QuestDrops(ctx.Captures.Select(c => NpcKillLootExtractor.Extract(c.Packets)), questItems);
			var existing = await ctx.Db.NpcQuestDrops.ToDictionaryAsync(d => (d.NpcTemplateId, d.ItemTemplateId));
			var upsert = ctx.ModeFor(Name) == WriteMode.Upsert;

			int added = 0, raised = 0, unknown = 0;
			foreach (var e in evidence)
			{
				if (!templates.Contains(e.TemplateId))
				{
					unknown++;
					ctx.Out.WriteLine($"  skipped: NPC template {e.TemplateId} ({e.NpcName}) is not in the database");
					continue;
				}

				if (existing.TryGetValue((e.TemplateId, e.ItemTemplateId), out var row))
				{
					if (!upsert || e.Kills <= row.Kills && e.MaxPerBag <= row.MaxPerBag)
						continue;

					if (e.Kills > row.Kills)
						(row.Kills, row.Drops) = ((uint)e.Kills, (uint)e.Drops);
					row.MaxPerBag = System.Math.Max(row.MaxPerBag, (uint)e.MaxPerBag);
					raised++;
					continue;
				}

				ctx.Db.NpcQuestDrops.Add(new NpcQuestDrop
				{
					NpcTemplateId = e.TemplateId,
					ItemTemplateId = e.ItemTemplateId,
					Kills = (uint)e.Kills,
					Drops = (uint)e.Drops,
					MaxPerBag = (uint)e.MaxPerBag
				});
				added++;
				ctx.Out.WriteLine($"  {e.NpcName} ({e.TemplateId}) drops item {e.ItemTemplateId}: {e.Drops}/{e.Kills} kill(s), up to {e.MaxPerBag} per bag");
			}

			await ctx.Db.SaveChangesAsync();
			return new ImportResult($"{evidence.Count} (NPC, quest item) pair(s) seen: {added} added, {raised} refreshed, {unknown} skipped (NPC template unknown).");
		}
	}
}
