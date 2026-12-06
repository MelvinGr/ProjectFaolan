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
	///     The quest item a goal uses up (<see cref="QuestGoalDefinition.SpentItemId" />), read off the captures where a
	///     quest-bag removal follows the goal's Satisfied: the Scavenger's Key that freeing Casilda spends.
	/// </summary>
	/// <remarks>
	///     A removal is skipped when it is some goal's own hand-over (a delivery or an unlock's key, which the server
	///     takes by those goals' rules) or when the item is one the goal itself acquires. It fills an empty column and
	///     never overwrites one, so it is safe over a corpus smaller than the one the goals were built from. Each stamp is
	///     printed so the pairing can be checked by eye.
	/// </remarks>
	public sealed class QuestSpentItemsModule : IImportModule
	{
		public IReadOnlyList<string> DependsOn => [];

		public IReadOnlySet<WriteMode> SupportedModes => new HashSet<WriteMode>
		{
			WriteMode.Upsert
		};

		public ImportSource Source => ImportSource.Captures;
		public bool InDefaultSet => false;

		public string Description => "The quest item a goal uses up (a quest-bag removal after its Satisfied), stamped on the goal, opt-in.";
		public string Name => "quest-spent-items";

		public async Task<ImportResult> RunAsync(ImportContext ctx)
		{
			var removals = ctx.Captures.SelectMany(c => QuestSpentItemExtractor.Extract(c.Packets)).ToList();
			if (removals.Count == 0)
				return new ImportResult("no quest-bag removal follows a goal in these captures - nothing to stamp.");

			var goals = await ctx.Db.Set<QuestGoalDefinition>().ToDictionaryAsync(g => (g.QuestDefinitionId, g.GoalId));
			var items = await ctx.Db.Set<Item>().AsNoTracking().Select(i => i.Id).ToHashSetAsync();

			// The item a goal takes by its own rule, or acquires: never a spending.
			bool OwnItem(QuestGoalDefinition goal, uint itemId)
			{
				return QuestProgress.DeliveryItemId(goal) == itemId || QuestProgress.RequiredHeldItemId(goal) == itemId || goal.QuestItemId == itemId ||
				       goal.TrailingRefId == itemId;
			}

			int handOvers = 0, unknown = 0, stamped = 0, kept = 0;
			var pairs = new HashSet<(uint, uint, uint)>();
			foreach (var r in removals)
			{
				if (r.After.Any(a => goals.TryGetValue(a, out var later) && OwnItem(later, r.ItemId)))
				{
					handOvers++;
					continue;
				}

				if (!goals.TryGetValue(r.Before, out var goal) || !items.Contains(r.ItemId) || OwnItem(goal, r.ItemId))
				{
					unknown++;
					continue;
				}

				if (!pairs.Add((goal.QuestDefinitionId, goal.GoalId, r.ItemId)))
					continue;

				if (goal.SpentItemId is { } present)
				{
					if (present != r.ItemId)
						ctx.Out.WriteLine($"  quest {goal.QuestDefinitionId} goal {goal.GoalId} already spends {present}; a capture shows {r.ItemId}, kept.");
					kept++;
					continue;
				}

				goal.SpentItemId = r.ItemId;
				stamped++;
				ctx.Out.WriteLine($"  quest {goal.QuestDefinitionId} goal {goal.GoalId} \"{goal.Name}\" spends item {r.ItemId}");
			}

			await ctx.Db.SaveChangesAsync();
			return new ImportResult($"{removals.Count} quest-bag removal(s) after a goal: {handOvers} hand-over(s), {unknown} the goal's own or unknown, " +
			                        $"{stamped} newly stamped, {kept} already stamped.");
		}
	}
}
