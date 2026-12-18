using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Importer.Cli;
using Faolan.Core.Progression;
using Faolan.Importer.Extractors;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Importer.Modules
{
	// NPC-follows-NPC formation bindings, harvested from the captured mode-07 MoveTasks. Both ends are
	// resolved to creature names through the same capture's spawns, so the pair lands on NpcTemplate at both ends.
	public sealed class NpcFollowPairsModule : IImportModule
	{
		// No hard DependsOn (mirrors npc-death-behaviors): it attaches to whatever NpcTemplates exist, and
		// registration order sequences it after `npcs`. No-ops on an empty DB.
		public IReadOnlyList<string> DependsOn => [];

		public IReadOnlySet<WriteMode> SupportedModes => new HashSet<WriteMode>
		{
			WriteMode.Upsert,
			WriteMode.Overwrite
		};

		public ImportSource Source => ImportSource.Captures;

		public string Description => "NPC-follows-NPC formation bindings (captured mode-07 MoveTasks), keyed by template pair.";
		public string Name => "npc-follow-pairs";

		public async Task<ImportResult> RunAsync(ImportContext ctx)
		{
			// not Merge()'d to one leader per follower: a follower type legitimately has several leader types
			// (`Slave of Acheron` was captured behind both `Black Ring Hellsworn` and `Black Ring Defender`), and the
			// table is keyed to hold all of them.
			var harvested = ctx.Captures.SelectMany(c => NpcFollowPairExtractor.Extract(c.Packets))
				.Select(p => p with { OffsetX = 0, OffsetY = 0, OffsetZ = 0, Slot = 0 })
				.Distinct()
				.ToList();

			// name -> every template carrying it, for the pairs whose captured template ids do not resolve.
			var byName = (await ctx.Db.NpcTemplates.Where(t => t.Name != null).Select(t => new { t.TemplateId, t.Name }).ToListAsync())
				.GroupBy(t => t.Name!, StringComparer.OrdinalIgnoreCase)
				.ToDictionary(g => g.Key, g => (IReadOnlyList<uint>)g.Select(t => t.TemplateId).ToList(), StringComparer.OrdinalIgnoreCase);

			// A cutscene's escort walks in formation only inside its scene, which binds it itself (QuestCutsceneCatalog).
			// Its formation is in the captures all the same - two Red Hand Sentries and Arias behind a third - and stored
			// as a type pair it binds every placement of those types at zone load: the Paranoia dock guards walked after
			// each other onto the harbour roofs. So a pair whose two ends are both cast in a scene is the scene's.
			var sceneActors = QuestCutsceneCatalog.Scenes.Values.SelectMany(s => s.Actors).Select(a => a.NpcTemplateId).ToHashSet();

			var (wanted, unresolved) = Resolve(harvested, byName, sceneActors);

			// Delete+reinsert the harvested FOLLOWERS' rows - natural key, so a re-harvest must not churn ids. Only
			// the followers this run saw are cleared, so a narrower corpus does not drop a pair captured earlier.
			var touched = wanted.Select(w => w.Follower).ToHashSet();
			ctx.Db.NpcFollowPairs.RemoveRange(await ctx.Db.NpcFollowPairs.Where(f => touched.Contains(f.FollowerTemplateId)).ToListAsync());

			foreach (var (follower, leader) in wanted)
			{
				ctx.Db.NpcFollowPairs.Add(new Core.Database.Tables.NpcFollowPair
				{
					FollowerTemplateId = follower,
					LeaderTemplateId = leader
				});
			}

			await ctx.Db.SaveChangesAsync();
			return new ImportResult($"{harvested.Count} captured pair(s) -> {wanted.Count} template binding(s) over {touched.Count} follower type(s)"
			                        + (unresolved > 0 ? $"; {unresolved} naming a creature not in the DB" : "") + ".");
		}

		/// <summary>The template bindings a set of captured follow pairs stands for.</summary>
		/// <remarks>
		///     A pair binds the two template ids its spawns carried whenever both are in the DB: the spawn names its own
		///     type, so that is the creature the binding is a property of. The name is shared too widely to widen it -
		///     placeholder names ("Halen van Dummy", "Nobleman") sit on dozens of unrelated templates, and binding every
		///     one of them to every type of the leader's name would make one captured pair bind them all. Only a pair
		///     whose ids do not resolve (a spawn without one, or a type not imported) falls back to the name, binding
		///     every type of the follower's name to every type of the leader's; a fallback whose two names are equal
		///     binds nothing, since it would bind each of that name's types to all the others.
		/// </remarks>
		/// <param name="byName">Every template id per creature name, case-insensitive.</param>
		/// <param name="sceneActors">Template ids cast in a quest cutscene; a pair with both ends cast is the scene's.</param>
		/// <returns>The (follower, leader) template bindings, and how many pairs bound nothing.</returns>
		public static (HashSet<(uint Follower, uint Leader)> Wanted, int Unresolved) Resolve(IEnumerable<NpcFollowPair> harvested,
			IReadOnlyDictionary<string, IReadOnlyList<uint>> byName, IReadOnlySet<uint> sceneActors)
		{
			var templateIds = byName.Values.SelectMany(ids => ids).ToHashSet();
			var wanted = new HashSet<(uint Follower, uint Leader)>();
			var unresolved = 0;
			foreach (var pair in harvested)
			{
				if (!byName.TryGetValue(pair.Follower, out var followers) || !byName.TryGetValue(pair.Leader, out var leaders))
				{
					unresolved++;
					continue;
				}

				if (followers.Any(sceneActors.Contains) && leaders.Any(sceneActors.Contains))
					continue;

				if (templateIds.Contains(pair.FollowerTemplateId) && templateIds.Contains(pair.LeaderTemplateId))
				{
					if (pair.FollowerTemplateId != pair.LeaderTemplateId) // a creature does not follow itself
						wanted.Add((pair.FollowerTemplateId, pair.LeaderTemplateId));
					continue;
				}

				if (string.Equals(pair.Follower, pair.Leader, StringComparison.OrdinalIgnoreCase))
				{
					unresolved++;
					continue;
				}

				foreach (var f in followers)
				foreach (var l in leaders)
				{
					if (f != l)
						wanted.Add((f, l));
				}
			}

			return (wanted, unresolved);
		}
	}
}
