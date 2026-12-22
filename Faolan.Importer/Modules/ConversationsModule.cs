using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Importer.Captures;
using Faolan.Importer.Cli;
using Faolan.Importer.Extractors;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Importer.Modules
{
	/// <summary>
	///     NPC dialogue trees, condition-tagged per capture then folded into one graph.
	/// </summary>
	/// <remarks>
	///     Overwrite (the default, as Upsert falls back to it) rebuilds the whole graph from the captures given: the fold
	///     is a global partition over every harvested walk - which screens merge, and which need a Discriminator, is
	///     decided by comparing them against each other - and the merge rule ("the most complete capture of a screen
	///     wins") runs inside it. That is correct only over a corpus that is a superset of the one that built the table.
	///     Insert adds what the given captures hold to the stored graph and changes nothing, but for moving a stored
	///     map-less root onto the map a capture shows it on (<see cref="ConversationImportOps.AppendConversations" />),
	///     for adding new captures when the corpus that built the graph is not at hand.
	/// </remarks>
	public sealed class ConversationsModule : IImportModule
	{
		// Conversation nodes FK NpcTemplateId (NpcsModule) and GrantQuestId (QuestsModule) - both must import
		// first so the references resolve (FK is enforced on every provider; no import-time deferral).
		// A root keeps its TriggerWorldObjectId only when the object is stored (WorldObjectsModule), and the variant
		// split prefers the gate of a quest aimed at the NPC, which is a goal's TargetTemplateId: quest-wiring resolves
		// most of those. Running before either, a run would gate and wire on what the previous run stored, and the next
		// run would add the roots this one should have.
		public IReadOnlyList<string> DependsOn => [nameof(NpcsModule), nameof(QuestsModule), nameof(WorldObjectsModule), nameof(QuestWiringModule)];

		public IReadOnlySet<WriteMode> SupportedModes => new HashSet<WriteMode>
		{
			WriteMode.Overwrite,
			WriteMode.Insert
		};

		public ImportSource Source => ImportSource.Captures;

		public string Description => "NPC dialogue graph: content-addressed screens + explicit option edges (whole-corpus rebuild; --mode conversations=insert appends).";
		public string Name => "conversations";

		public async Task<ImportResult> RunAsync(ImportContext ctx)
		{
			// The variant split runs over the whole corpus rather than per capture: a screen is only a conflict
			// relative to the other captures of it, and an NPC's states usually come from different dumps.
			var extracted = ctx.Captures
				.SelectMany(c => ConversationExtractor.Extract(c.Packets))
				.ToList();
			var variants = new List<string>();
			// Which quests send the player to each NPC, so a variant's gate is that NPC's own quest where there is one.
			var questsTargeting = (await ctx.Db.QuestGoalDefinitions.AsNoTracking()
					.Where(g => g.TargetTemplateId != null)
					.Select(g => new { Template = g.TargetTemplateId!.Value, g.QuestDefinitionId })
					.ToListAsync())
				.GroupBy(g => g.Template)
				.ToDictionary(g => g.Key, g => g.Select(x => x.QuestDefinitionId).ToHashSet());
			var split = ConversationVariants.SplitConflicts(extracted, variants, questsTargeting);
			foreach (var line in variants)
				ctx.Out.WriteLine($"[conversations] {line}");

			var conversations = ConversationExtractor.Merge(split);
			var append = ctx.ModeFor(Name) == WriteMode.Insert;
			var result = append
				? await ConversationImportOps.AppendConversations(ctx.Db, conversations)
				: await ConversationImportOps.ImportConversations(ctx.Db, conversations, ctx.Force);
			foreach (var line in result.Report)
				ctx.Out.WriteLine($"[conversations] {line}");

			// The roots harvested before the map was recorded, for an NPC on more than one map: see PlaceMaplessRoots.
			var (placed, duplicates, left) = await ConversationImportOps.PlaceMaplessRoots(ctx.Db);
			ctx.Out.WriteLine($"[conversations] map-less roots: {placed} given a map, {duplicates} dropped as copies of a mapped root, {left} of multi-map NPCs left on every map");

			var held = result.Protected > 0 ? $", {result.Protected} left as hand-verified" : "";

			return new ImportResult(append
				? $"{conversations.Count} harvested walks appended {result.Nodes} new screens, {result.Edges} new option edges, {result.Entries} new roots."
				: $"{conversations.Count} harvested walks folded to {result.Nodes} screens, {result.Edges} option edges, {result.Entries} roots{held}.");
		}
	}
}
