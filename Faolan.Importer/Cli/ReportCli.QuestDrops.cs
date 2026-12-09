using System;
using System.Collections.Generic;
using System.Linq;
using Faolan.Importer.Captures;
using Faolan.Importer.Extractors;

namespace Faolan.Importer.Cli
{
	// `--report quest-drops`: which NPC templates retail saw drop which quest-typed items, and how often - the evidence
	// behind the npc-quest-drops module and the drop rule in LootBroadcaster.DropCorpseLoot.
	//
	// The rate is measured over the kills between a capture's first and last drop of the item off that template
	// (NpcKillLootExtractor.QuestDrops says why); the kills outside that stretch are printed apart. With
	// `--report-arg <template>` it also lists that template's kills in order, `*` marking a quest item in the bag.
	public static partial class ReportCli
	{
		private static void QuestDrops(IReadOnlyList<NamedCapture> captures, IReadOnlySet<uint> questItems, IReadOnlyDictionary<uint, string> itemNames, string? arg)
		{
			var perCapture = new List<IReadOnlyList<NpcKillLoot>>();
			foreach (var c in captures)
			{
				var loot = NpcKillLootExtractor.Extract(c.Packets);
				perCapture.Add(loot);
				if (uint.TryParse(arg, out var only))
					foreach (var k in loot.Where(k => k.TemplateId == only))
						Console.WriteLine($"  {c.Name}: {k.Name} bag={k.HasBag} items=[{string.Join(", ", k.Items.Select(i => questItems.Contains(i) ? $"*{i}" : i.ToString()))}]");
			}

			var rows = NpcKillLootExtractor.QuestDrops(perCapture, questItems);
			Console.WriteLine($"=== quest drops over {captures.Count} capture(s): {perCapture.Sum(l => l.Count)} NPC kill(s), {perCapture.Sum(l => l.Count(k => k.HasBag))} with a matched bag ===");
			Console.WriteLine($"{"template",9} {"npc",-28} {"item",8} {"item name",-26} drops/kills  rate  max/bag  (kills outside)");
			foreach (var r in rows.OrderBy(r => r.NpcName))
				Console.WriteLine($"{r.TemplateId,9} {r.NpcName,-28} {r.ItemTemplateId,8} {itemNames.GetValueOrDefault(r.ItemTemplateId, "?"),-26} {r.Drops,5}/{r.Kills,-5} {100.0 * r.Drops / r.Kills,5:0}%  {r.MaxPerBag,7}  ({r.Outside})");

			Console.WriteLine($"all pairs: {rows.Sum(r => r.Drops)} drop(s) over {rows.Sum(r => r.Kills)} kill(s) while the goal was open");
		}
	}
}
