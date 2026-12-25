using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Core.Database.Repositories
{
	public interface INpcRepository
	{
		Task<int> DeleteNpcSpawns(uint mapId, string name, float? x, float? y, float? z, float radius);

		// The roots of the NPC template's dialogue for one trigger, each with its opening screen loaded: talk roots
		// (`worldObjectId` null), the use-object root of that object, or the approach root. Several can share a trigger
		// and differ only by quest gate, so the caller picks (ConversationService.PickByLatestQuest).
		Task<ConversationEntry[]> GetConversationEntries(uint npcTemplateId, ConversationTrigger trigger, uint? worldObjectId);

		// The branches out of one screen, each with its destination screen loaded.
		Task<ConversationEdge[]> GetConversationEdges(uint fromNodeId);
		// One NPC's whole talk graph, bare: its talk roots and every branch out of its screens, with each screen's node
		// row (its ContentKey, the menu) but no screen content loaded. What the quest marker walks to find which of the
		// NPC's grants a player can reach.
		Task<(ConversationEntry[] Entries, ConversationEdge[] Edges)> GetConversationGraph(uint npcTemplateId);

		// The options the NPC stops offering once the player has a quest in a given state, whatever screen carries them.
		Task<ConversationOptionWithdrawal[]> GetConversationOptionWithdrawals(uint npcTemplateId);

		// The options the NPC offers only to a player who has taken a given quest.
		Task<ConversationOptionRequirement[]> GetConversationOptionRequirements(uint npcTemplateId);

		// The items the NPC hands over when the player picks this answer.
		Task<ConversationOptionItem[]> GetConversationOptionItems(uint npcTemplateId, uint optionId);

		// Whether the NPC draws its greeting line at random each time (RotatingGreeting).
		Task<bool> RotatesGreeting(uint npcTemplateId);

		// The NPC's screens that open the chat window on a talk, content loaded: every greeting captured, those no root
		// leads to included. A screen only a server-opened conversation starts on is left out.
		Task<ConversationNode[]> GetGreetingScreens(uint npcTemplateId);

		// The farewells of the NPC who says `nodeId`, content loaded: the screens of one line that close the window and that
		// "Goodbye" leads to. One no branch leads to counts; one only another answer leads to does not.
		Task<ConversationNode[]> GetFarewellScreens(uint nodeId);

		// The branches that option `optionId` takes out of the OTHER screens of the NPC who says `fromNodeId`, each with
		// its destination screen and the screen it leaves loaded: what the same answer does elsewhere in that NPC's
		// dialogue, and from which menu.
		Task<ConversationEdge[]> GetSameOptionEdgesElsewhere(uint fromNodeId, uint optionId);

		// The ContentKey of one screen (what it says and which options it offers), or null when it is not stored.
		Task<string?> GetConversationContentKey(uint nodeId);

		// One screen with its content loaded, or null when it is not stored.
		Task<ConversationNode?> GetConversationNode(uint nodeId);

		/// <summary>Every conversation node of an NPC type, as its id, content key and trade line, without packets.</summary>
		Task<(uint Id, string ContentKey, uint? TradeLineId)[]> GetConversationNodeKeys(uint npcTemplateId);

		// Whether any of the NPC's screens opens a hand-in's trade window (ConversationNode.TradeLineId).
		Task<bool> TakesHandInsByTrade(uint npcTemplateId);
		Task<Dictionary<uint, uint>> GetEscortHiddenNpcMap();

		// The NPC templates whose server-opened conversation is triggered by using world object `worldObjectId`.
		Task<uint[]> GetServerInitiatedConversationNpcs(uint worldObjectId);

		// The NPC templates whose server-opened conversation fires on approach rather than on using an object.
		Task<uint[]> GetApproachConversationNpcs();
		Task<ConanClass[]> GetImportedSpawnClasses(uint mapId);
		// A type by its name, skipping `except`: a summon resolves its creature by name, and a name can be shared by a
		// world creature it must never bring in (`Mini-Pet: Black Dragon` and the Black Dragon world boss).
		Task<NpcTemplate?> GetNpcByName(string name, IReadOnlyCollection<uint>? except = null);
		Task<NpcTemplate?> GetNpcByTemplateId(uint templateId);
		Task<NpcEncounter?> GetNpcEncounter(uint mapId, uint lureTemplateId);
		Task<NpcEncounter[]> GetNpcEncounters(uint mapId);

		// The triggered ambushes on `mapId` - the NPCs that appear only when a goal advances or an object is used. Read once
		// per zone load, both to arm the trigger and to skip the captured placements of those types.
		Task<NpcAmbush[]> GetNpcAmbushes(uint mapId);

		// The ambush a goal springs, or null. Keyed by the goal because that is what the progression engine holds.
		Task<NpcAmbush?> GetNpcAmbushForGoal(uint questDefinitionId, uint goalId);
		Task<NpcSpawnArea[]> GetNpcSpawnAreas(uint mapId);
		// MonsterData id -> the movement sets that model moves by, with both sets loaded. Read once per server: it is client
		// data and does not change while the server runs.
		Task<Dictionary<uint, MonsterMovement>> GetMonsterMovements();
		Task<NpcSpawn?> GetNpcSpawnByName(string name);
		Task<NpcSpawn[]> GetNpcSpawns(uint mapId, ConanClass? forClass);
		Task<NpcSpell[]> GetNpcSpellsByName(string name);
		Task<Dictionary<uint, uint[]>> GetQuestGatedNpcMap();
		Task<HashSet<uint>> GetStoryKillTargets();
		// NPC template -> every quest that template's dialogue grants, ascending. A giver is not one quest: Turach hands
		// out both "The Quarry" and "The Guard", Laranga both "The Blacksmith" and "The Barmaid", Cramaleico two more.
		// Returning one quest per NPC would make the other grants invisible: a two-quest giver could only ever turn one
		// of them in, and the marker over their head could only ever describe one of them.
		Task<Dictionary<uint, uint[]>> GetQuestGiverMap();
		// NPC template -> every quest whose goal targets that template - the quests that send a player to this NPC
		// rather than the ones it hands out. The two maps together are "which chains run through this NPC", which is
		// what the marker rule is actually about. Each entry carries the goal's map, where it pins the NPC: one template
		// stands on several maps (Mithrelle 9164 is in the Tortage volcano and in the line 379 talk goals elsewhere).
		Task<Dictionary<uint, QuestGoalTarget[]>> GetQuestGoalTargetMap();
		// The NPC templates that play `profession` - the client's own role tag, not a display-name match.
		Task<uint[]> GetNpcTemplatesByProfession(NpcProfession profession);
		Task<NpcSpawnArea[]> GetResolvedSpawnAreas(uint mapId);

		Task<Dictionary<uint, NpcSpawn[]>> GetAppearanceVariants(IReadOnlyCollection<uint> templateIds);

		Task<NpcScriptEvent[]> GetNpcScriptEvents(uint npcTemplateId);
		Task<Shop?> GetShopByTemplate(uint npcTemplateId);
		Task<int> GraduateSpawnArea(uint areaId);
		Task<int> LinkNpcSpawnsToArea(uint areaId, uint templateId, float selectedX, float selectedZ);
		Task<NpcSpawn[]> SearchNpcSpawns(string nameSubstring, int limit = 50);
		// The template of an NPC placed within `radius` (horizontal) of (x, z) on the map, the nearest one; null when none.
		Task<uint?> GetNpcTemplateNear(uint mapId, float x, float z, float radius);
		Task<bool> SetNpcSpawnAreaCreature(uint areaId, uint? templateId);
		Task<int> UnlinkNpcSpawnsFromArea(uint areaId);
	}

	public partial class DatabaseRepository
	{
		public async Task<int> DeleteNpcSpawns(uint mapId, string name, float? x, float? y, float? z, float radius)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			var lowered = (name ?? "").ToLowerInvariant();
			var query = ctx.NpcSpawns.Where(n => n.MapId == mapId && n.NpcTemplate != null && n.NpcTemplate.Name != null && n.NpcTemplate.Name.ToLower() == lowered);
			if (x is { } px && y is { } py && z is { } pz)
			{
				query = query.Where(n =>
					n.PositionX >= px - radius && n.PositionX <= px + radius && n.PositionY >= py - radius && n.PositionY <= py + radius && n.PositionZ >= pz - radius && n.PositionZ <= pz + radius);
			}

			return await query.ExecuteDeleteAsync();
		}

		// The roots of an NPC's dialogue for one trigger, each with its opening screen fully loaded.
		//
		// The trigger is stated by a column, so "which of Casilda's two server-opened conversations is this" is
		// answered by the key rather than by whichever row came back first. Keyed by the NPC's template, which is the
		// identity, rather than by its display name.
		public async Task<ConversationEntry[]> GetConversationEntries(uint npcTemplateId, ConversationTrigger trigger, uint? worldObjectId)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			return await ctx
				.ConversationEntries.Include(e => e.Node)
				.ThenInclude(n => n.Packets)
				.ThenInclude(p => p.Screens)
				.ThenInclude(s => s.Parameters)
				// Split, as every screen load here is: as one JOIN, a screen's ~10 parameters per string multiply against
				// its packets and strings, and a greeting took 200-330 ms (15 ms split) - the pause before an NPC
				// answers. The builders order packets, strings and parameters by Sequence, never by read order.
				.AsSplitQuery()
				.Where(e => e.NpcTemplateId == npcTemplateId && e.Trigger == trigger && e.TriggerWorldObjectId == worldObjectId)
				.ToArrayAsync();
		}

		// The branches out of one screen, each with its destination screen fully loaded - one round-trip per dialogue
		// pick.
		public async Task<ConversationEdge[]> GetConversationEdges(uint fromNodeId)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			return await ctx
				.ConversationEdges.Include(e => e.To)
				.ThenInclude(n => n.Packets)
				.ThenInclude(p => p.Screens)
				.ThenInclude(s => s.Parameters)
				.AsSplitQuery()
				.Where(e => e.FromNodeId == fromNodeId)
				.ToArrayAsync();
		}

		public async Task<(ConversationEntry[] Entries, ConversationEdge[] Edges)> GetConversationGraph(uint npcTemplateId)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			// The nodes ride along (no packets) for their ContentKey: the menu a screen displays is what lets a walk borrow
			// an option the captures never clicked on that screen, as the dialogue itself does.
			var entries = await ctx.ConversationEntries.AsNoTracking()
				.Include(e => e.Node)
				.Where(e => e.NpcTemplateId == npcTemplateId && e.Trigger == ConversationTrigger.Talk)
				.ToArrayAsync();
			var edges = await ctx.ConversationEdges.AsNoTracking()
				.Include(e => e.From)
				.Include(e => e.To)
				.Where(e => e.From.NpcTemplateId == npcTemplateId)
				.ToArrayAsync();
			return (entries, edges);
		}

		public async Task<ConversationOptionWithdrawal[]> GetConversationOptionWithdrawals(uint npcTemplateId)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			return await ctx.ConversationOptionWithdrawals.AsNoTracking().Where(w => w.NpcTemplateId == npcTemplateId).ToArrayAsync();
		}

		public async Task<ConversationOptionRequirement[]> GetConversationOptionRequirements(uint npcTemplateId)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			return await ctx.ConversationOptionRequirements.AsNoTracking().Where(r => r.NpcTemplateId == npcTemplateId).ToArrayAsync();
		}

		public async Task<ConversationOptionItem[]> GetConversationOptionItems(uint npcTemplateId, uint optionId)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			return await ctx.ConversationOptionItems.AsNoTracking().Where(i => i.NpcTemplateId == npcTemplateId && i.OptionId == optionId).ToArrayAsync();
		}

		public async Task<bool> RotatesGreeting(uint npcTemplateId)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			return await ctx.RotatingGreetings.AnyAsync(r => r.NpcTemplateId == npcTemplateId);
		}

		public async Task<ConversationNode[]> GetGreetingScreens(uint npcTemplateId)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			return await ctx
				.ConversationNodes.AsNoTracking()
				.Include(n => n.Packets)
				.ThenInclude(p => p.Screens)
				.ThenInclude(s => s.Parameters)
				.AsSplitQuery()
				.Where(n => n.NpcTemplateId == npcTemplateId && n.Packets.Any(p => p.SubOpcode == ConversationSubOpcode.KnubotOpenChatWindow))
				.Where(n => ctx.ConversationEntries.Any(e => e.NodeId == n.Id && e.Trigger == ConversationTrigger.Talk) || !ctx.ConversationEntries.Any(e => e.NodeId == n.Id))
				.ToArrayAsync();
		}

		public async Task<ConversationNode[]> GetFarewellScreens(uint nodeId)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			var npcTemplateId = ctx.ConversationNodes.Where(n => n.Id == nodeId).Select(n => n.NpcTemplateId);
			var closing = await ctx.ConversationNodes.AsNoTracking()
				.Where(n => npcTemplateId.Contains(n.NpcTemplateId) && n.ContentKey.EndsWith(",100:0") && n.TradeLineId == null && n.ClientScriptId == null)
				.Where(n => ctx.ConversationEdges.Any(e => e.ToNodeId == n.Id && e.OptionId == 0) || !ctx.ConversationEdges.Any(e => e.ToNodeId == n.Id))
				.Where(n => !ctx.ConversationEdges.Any(e => e.ToNodeId == n.Id && e.GrantQuestId != null) && !ctx.ConversationEntries.Any(e => e.NodeId == n.Id))
				.Select(n => new { n.Id, n.ContentKey })
				.ToArrayAsync();
			var ids = closing.Where(n => ConversationNode.IsFarewell(n.ContentKey)).Select(n => n.Id).ToArray();
			return await ctx
				.ConversationNodes.AsNoTracking()
				.Include(n => n.Packets)
				.ThenInclude(p => p.Screens)
				.ThenInclude(s => s.Parameters)
				.AsSplitQuery()
				.Where(n => ids.Contains(n.Id))
				.OrderBy(n => n.Id)
				.ToArrayAsync();
		}

		public async Task<ConversationEdge[]> GetSameOptionEdgesElsewhere(uint fromNodeId, uint optionId)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			var npcTemplateId = ctx.ConversationNodes.Where(n => n.Id == fromNodeId).Select(n => n.NpcTemplateId);
			return await ctx
				.ConversationEdges.Include(e => e.From)
				.Include(e => e.To)
				.ThenInclude(n => n.Packets)
				.ThenInclude(p => p.Screens)
				.ThenInclude(s => s.Parameters)
				.AsSplitQuery()
				.Where(e => e.OptionId == optionId && e.FromNodeId != fromNodeId && npcTemplateId.Contains(e.From.NpcTemplateId))
				.ToArrayAsync();
		}

		public async Task<string?> GetConversationContentKey(uint nodeId)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			return await ctx.ConversationNodes.Where(n => n.Id == nodeId).Select(n => n.ContentKey).SingleOrDefaultAsync();
		}

		public async Task<ConversationNode?> GetConversationNode(uint nodeId)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			return await ctx
				.ConversationNodes.Include(n => n.Packets)
				.ThenInclude(p => p.Screens)
				.ThenInclude(s => s.Parameters)
				.AsSplitQuery()
				.SingleOrDefaultAsync(n => n.Id == nodeId);
		}

		public async Task<(uint Id, string ContentKey, uint? TradeLineId)[]> GetConversationNodeKeys(uint npcTemplateId)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			var rows = await ctx.ConversationNodes.AsNoTracking()
				.Where(n => n.NpcTemplateId == npcTemplateId)
				.Select(n => new { n.Id, n.ContentKey, n.TradeLineId })
				.ToArrayAsync();
			return rows.Select(n => (n.Id, n.ContentKey, n.TradeLineId)).ToArray();
		}

		public async Task<bool> TakesHandInsByTrade(uint npcTemplateId)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			return await ctx.ConversationNodes.AnyAsync(n => n.NpcTemplateId == npcTemplateId && n.TradeLineId != null);
		}

		// The distinct NPCs whose server-opened conversation this world object triggers. Retail's city door is the
		// worked example: using it opens Casilda's farewell.
		//
		// It is also what ends her escort, with no extra data: the object that opens the escortee's farewell is the
		// object the escort was leading to. That keeps the escort's completion data-driven off the trigger we already
		// harvested rather than needing a hard-coded door or a new column on the goal.
		public async Task<uint[]> GetServerInitiatedConversationNpcs(uint worldObjectId)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			return await ctx
				.ConversationEntries.Where(e => e.Trigger == ConversationTrigger.UseWorldObject && e.TriggerWorldObjectId == worldObjectId)
				.Select(e => e.NpcTemplateId)
				.Distinct()
				.ToArrayAsync();
		}

		// The NPCs with an approach-triggered server conversation. Saddur's beach confrontation is the worked example -
		// walking up to him is what opens it. Small and static, so the caller caches it and the per-move check stays a
		// pure in-memory name test.
		public async Task<uint[]> GetApproachConversationNpcs()
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			return await ctx
				.ConversationEntries.Where(e => e.Trigger == ConversationTrigger.Approach)
				.Select(e => e.NpcTemplateId)
				.Distinct()
				.ToArrayAsync();
		}

		// Escortee NPCs that disappear once their escort quest is completed (the escort is over - they are not back at
		// the spawn). Keyed by the escortee's template id (the Escort goal's TrailingRefId) -> the escort quest id.
		// Data-driven from the Escort goals; generalises to any escort (e.g. Casilda 9411 -> 12407).
		public async Task<Dictionary<uint, uint>> GetEscortHiddenNpcMap()
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			var escorts = await ctx
				.QuestGoalDefinitions.Where(g => g.GoalType == QuestGoalType.Escort && g.TrailingRefId != 0)
				.Select(g => new
				{
					g.TrailingRefId,
					g.QuestDefinitionId
				})
				.Distinct()
				.ToListAsync();

			return escorts.GroupBy(x => x.TrailingRefId).ToDictionary(g => g.Key, g => g.First().QuestDefinitionId);
		}

		// The same include set as GetNpcByName, keyed by the type id - what a runtime spawn from a type needs (the
		// encounter boss has no NpcSpawn row, so she can only be looked up this way).
		public async Task<NpcTemplate?> GetNpcByTemplateId(uint templateId)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			return await ctx
				.NpcTemplates.Include(t => t.Spells)
				.Include(t => t.StatCore)
				.Include(t => t.Equipment)
				.ThenInclude(e => e.Item)
				.Include(t => t.Morphs)
				.FirstOrDefaultAsync(t => t.TemplateId == templateId);
		}

		public async Task<NpcEncounter?> GetNpcEncounter(uint mapId, uint lureTemplateId)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			return await ctx.NpcEncounters.FirstOrDefaultAsync(e => e.MapId == mapId && e.LureNpcTemplateId == lureTemplateId);
		}

		public async Task<NpcEncounter[]> GetNpcEncounters(uint mapId)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			return await ctx.NpcEncounters.Where(e => e.MapId == mapId).ToArrayAsync();
		}

		public async Task<NpcAmbush[]> GetNpcAmbushes(uint mapId)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			return await ctx.NpcAmbushes.Where(a => a.MapId == mapId).ToArrayAsync();
		}

		public async Task<NpcAmbush?> GetNpcAmbushForGoal(uint questDefinitionId, uint goalId)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			return await ctx.NpcAmbushes.FirstOrDefaultAsync(a => a.QuestDefinitionId == questDefinitionId && a.GoalId == goalId);
		}

		public async Task<NpcTemplate?> GetNpcByName(string name, IReadOnlyCollection<uint>? except = null)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			var lowered = name.ToLowerInvariant();
			var skipped = except?.ToList() ?? [];
			return await ctx
				.NpcTemplates.Include(t => t.Spells)
				.Include(t => t.StatCore)
				.Include(t => t.Equipment)
				.ThenInclude(e => e.Item)
				.Include(t => t.Morphs)
				.Where(t => t.Name.ToLower() == lowered && t.StatCore != null && !skipped.Contains(t.TemplateId))
				.FirstOrDefaultAsync();
		}

		public async Task<Dictionary<uint, MonsterMovement>> GetMonsterMovements()
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			return await ctx.MonsterMovements.AsNoTracking().Include(m => m.IdleMovementSet).Include(m => m.CombatMovementSet)
				.ToDictionaryAsync(m => m.MonsterDataId);
		}

		public async Task<NpcSpawnArea[]> GetNpcSpawnAreas(uint mapId)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			return await ctx.NpcSpawnAreas.Include(a => a.NpcTemplate).Where(a => a.MapId == mapId).ToArrayAsync();
		}

		public async Task<NpcSpawn?> GetNpcSpawnByName(string name)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();

			var lowered = name.ToLowerInvariant();
			return await ctx
				.NpcSpawns.Include(n => n.NpcTemplate)
				.ThenInclude(t => t.Spells)
				.Include(n => n.NpcTemplate)
				.ThenInclude(t => t.StatCore)
				.Include(n => n.Morphs)
				.Include(n => n.Equipment)
				.ThenInclude(e => e.Item)
				.Where(n => n.NpcTemplate.Name.ToLower() == lowered && n.NpcTemplate.StatCore != null)
				.FirstOrDefaultAsync();
		}

		// The classes a class-specific map (Map.ClassSpecific) actually has an imported population for - i.e. which
		// captures of it we hold. Empty means no class's copy has been imported at all. This is what the armory door
		// checks before teleporting: entering a class-specific playfield we have no set for would drop the player into
		// an empty room, so the gap is reported in-game instead (the same rule as an un-imported vendor).
		public async Task<ConanClass[]> GetImportedSpawnClasses(uint mapId)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			return await ctx
				.NpcSpawns.Where(n => n.MapId == mapId && n.ClassId != null)
				.Select(n => n.ClassId!.Value)
				.Distinct()
				.ToArrayAsync();
		}

		// `forClass` selects the population of a class-specific map (Map.ClassSpecific - the city armories): a spawn
		// stamped with another class is not part of that character's copy of the playfield, while class-agnostic spawns
		// (ClassId null - every ordinary map) always belong. Pass null for no class filter at all: the whole map, every
		// class, which is what an inspection/tooling caller wants and what the world entry must never ask for.
		// Deliberately not defaulted - a caller populating a live zone has to say whose copy it is building.
		public async Task<NpcSpawn[]> GetNpcSpawns(uint mapId, ConanClass? forClass)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			return await ctx
				.NpcSpawns.Include(n => n.Morphs)
				.Include(n => n.Equipment)
				.ThenInclude(e => e.Item)
				.Include(n => n.NpcTemplate)
				.ThenInclude(t => t.Spells)
				.Include(n => n.NpcTemplate)
				// The creature's ambient idle animations. Lazy loading is off, so without this every NPC reads an empty set
				// and stands to attention.
				.ThenInclude(t => t.AmbientAnimations)
				// The creature types this one walks with. Same reason as the line above - lazy loading is off, so without
				// this every follower reads an empty set and keeps its own path.
				.Include(n => n.NpcTemplate)
				.ThenInclude(t => t.Follows)
				.Include(n => n.NpcTemplate)
				.ThenInclude(t => t.Chatter)
				// And the bark's parameter slots, or the session slot never reaches the wire. Lazy loading is off, so
				// without this `NpcChatterColumns.ToBark` reads an empty `row.Parameters` and composes a remoteformat
				// carrying no `<parameter>` elements at all - which is a perfectly well-formed bark, so nothing throws. The
				// client then has nothing to substitute and renders the macro literally: "You should consider joining a
				// guild, {DetectedChar.name}!".
				.ThenInclude(c => c.Parameters)
				.Include(n => n.NpcTemplate)
				.ThenInclude(t => t.StatCore)
				.Include(n => n.PatrolNodes)
				.ThenInclude(pn => pn.Waypoints)
				// Words too - lazy loading is off, and PatrolNodeMapper throws on a short word set rather than
				// rebuilding a wrong record, so a missing Include would break every patrol.
				.Include(n => n.PatrolNodes)
				.ThenInclude(pn => pn.Words)
				.Where(n => n.MapId == mapId && (forClass == null || n.ClassId == null || n.ClassId == forClass))
				// Eight collection navigations off one root. As a single query that is one JOIN whose row count is their
				// product - every morph repeated once per equipment slot per spell per chatter line per patrol word - and
				// EF then dedups it client-side. It costs 2.3s to return Tortage beach's 95 spawns, which is the bulk of
				// the first-entry stall on a map (the zone load is memoized, so it is paid once per map per process).
				// Split, each collection is its own flat read.
				.AsSplitQuery()
				.ToArrayAsync();
		}

		public async Task<NpcSpell[]> GetNpcSpellsByName(string name)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			var lowered = name.ToLowerInvariant();
			return await ctx.NpcSpells.Where(s => s.NpcTemplate.Name.ToLower() == lowered).ToArrayAsync();
		}

		// NPC template id -> the quest ids that reveal it. Membership is the goal's own GatesTargetVisibility flag, not
		// "a Kill goal that happens to carry a target". The gate forces NoRespawn, so implying it from the target makes
		// every mechanically-resolved kill target hide its whole population and stop respawning - see
		// QuestGoalDefinition.GatesTargetVisibility.
		//
		// The flag decides which NPCs are gated; it does not decide which quests reveal them. Those are two questions,
		// and answering both with `GatesTargetVisibility` softlocks the Casilda chain: Scavenger Tuut is gated by 13479
		// "The Scavenger" (Kill, the flagged goal), but 13563 "The Scavenger's Key" (Loot) targets him too - and killing
		// him completes 13479, the only quest that reveals him. He is also NoRespawn, a story kill target that stays
		// dead. So the moment his loot bag goes (expiry, or a server restart - bags are live world state and are not
		// persisted), Tuut is invisible for good, the key unobtainable, and Casilda can never be freed.
		//
		// So an NPC is gated if any goal targeting it is flagged, and once gated it is revealed by every quest that
		// targets it - which is what "this NPC still has business with you" actually means. Widening only the reveal
		// set keeps the flag's original job intact: a mechanically-resolved kill target that nothing flags still gates
		// nothing, so it does not hide its population or stop respawning.
		//
		// Keyed by template, never by name. `Saddur` is two templates - 2993 on the Stygian Galley and 9500 on Tortage
		// Island - and goal 3490 flags the Tortage one, so keying the gate on the string would stamp GateQuestIds +
		// NoRespawn onto the galley Saddur as well, hiding an NPC on the intro playfield from every player not carrying
		// a Tortage Island quest they cannot have yet. A template is exactly one kind of NPC; a display name is
		// ambiguous in the world (`Halen van Dummy` is 27 of them). Both sides agree: the giver set reads the node's
		// NpcTemplateId, not its NpcName label.
		//
		// A goal whose target has not resolved to a template (TargetTemplateId null - 586 of them, naming NPCs on maps
		// that have not been imported) is simply not in this map. That is correct on both sides: it cannot gate an NPC
		// that does not exist here, and it cannot reveal one either. `SeedContentTests.EveryGatedGoal_ResolvesToATemplate`
		// keeps the flagged goals out of that bucket, since a flag on an unresolved goal would be silently inert.
		public async Task<Dictionary<uint, uint[]>> GetQuestGatedNpcMap()
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			var givers = (await ctx.ConversationEdges.Where(e => e.GrantQuestId > 0).Select(e => e.From.NpcTemplateId).Distinct().ToListAsync()).ToHashSet();

			var targeted = await ctx
				.QuestGoalDefinitions.Where(g => g.TargetTemplateId != null)
				.Join(ctx.QuestDefinitions, g => g.QuestDefinitionId, d => d.QuestId, (g, d) => new
				{
					TargetTemplateId = g.TargetTemplateId!.Value,
					d.QuestId,
					g.GatesTargetVisibility
				})
				.Distinct()
				.ToListAsync();

			var gated = targeted.Where(x => x.GatesTargetVisibility).Select(x => x.TargetTemplateId).ToHashSet();

			return targeted.Where(x => gated.Contains(x.TargetTemplateId) && !givers.Contains(x.TargetTemplateId))
				.GroupBy(x => x.TargetTemplateId)
				.ToDictionary(g => g.Key, g => g.Select(x => x.QuestId).Distinct().ToArray());
		}

		// The NPC templates a quest goal kills once (`QuestGoalDefinition.TargetStaysDead` -> WorldEntity.NoRespawn).
		// A separate question from the visibility gate above, and a separate query for that reason: as one column, a
		// quest-only target that must respawn - a repeatable or retryable quest - could not be expressed at all.
		//
		// No widening here, unlike the gate. The gate deliberately reveals a gated NPC to every quest that targets it;
		// staying dead is a property of the target, so it reads the flagged goals and nothing more. A goal whose target
		// has not resolved to a template is absent from both, which is right: it cannot pin down an NPC that does not
		// exist here.
		public async Task<HashSet<uint>> GetStoryKillTargets()
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			return (await ctx
					.QuestGoalDefinitions.Where(g => g.TargetStaysDead && g.TargetTemplateId != null)
					.Select(g => g.TargetTemplateId!.Value)
					.Distinct()
					.ToListAsync())
				.ToHashSet();
		}

		// Which quest each NPC template gives, derived from the dialogue graph's own grants. Keyed by template, like
		// everything else that routes off a click, because a display name is ambiguous in the world.
		public async Task<Dictionary<uint, uint[]>> GetQuestGiverMap()
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			var grants = await ctx
				.ConversationEdges.Where(e => e.GrantQuestId > 0)
				.Select(e => new
				{
					e.From.NpcTemplateId,
					e.GrantQuestId
				})
				.Distinct()
				.ToListAsync();
			return grants.GroupBy(g => g.NpcTemplateId).ToDictionary(g => g.Key, g => g.Select(x => x.GrantQuestId!.Value).OrderBy(q => q).ToArray());
		}

		/// <summary>
		///     Which quests each NPC template is a goal target of - the quests that will send a player to this NPC,
		///     as opposed to the ones it hands out itself (<see cref="GetQuestGiverMap" />).
		/// </summary>
		/// <remarks>
		///     The two together are "which quest chains run through this NPC", which is the relation the marker rule is
		///     about. The giver map alone is not it: measured over 34,837 marker packets, only 31% of the silver retail
		///     sent is on an NPC that grants anything at all, while 85% is on one some untouched quest's goal will send
		///     the player to. 38 of the 62 templates retail ever lit grant nothing.
		///     <para />
		///     Keyed by template and nothing else, deliberately. A goal also carries a <c>TargetName</c>, and matching on
		///     that would attach the relation to every NPC sharing a display name - "Halen van Dummy" is the internal
		///     name of 27 unrelated templates. A goal that names only a string is skipped here rather than resolved by
		///     name: an unattributable relation is better than a wrong one on 27 NPCs.
		/// </remarks>
		public async Task<Dictionary<uint, QuestGoalTarget[]>> GetQuestGoalTargetMap()
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			// Kill and loot targets are excluded, and that is measured rather than tidy-minded. A marker says "there is
			// something here for you"; a mob the quest sends you to kill is not that, and retail agrees without
			// exception - Saddur is 0x00 in all 76 of his marker packets and Scavenger Tuut in all 13, while both are
			// goal targets of the live Tortage chain. Including them puts 14 spurious silvers on the two of them.
			// The talk/deliver targets beside them (Bronwith "Report to Bronwith", Cavan "Give the Wolf Tails to
			// Cavan") are the shape this relation is for.
			var targets = await ctx
				.QuestGoalDefinitions.Where(g => g.TargetTemplateId != null && g.TargetTemplateId > 0
				                                 && g.GoalType != QuestGoalType.Kill && g.GoalType != QuestGoalType.LootFromNpc)
				.Select(g => new
				{
					Template = g.TargetTemplateId!.Value,
					g.QuestDefinitionId,
					g.MapId
				})
				.Distinct()
				.ToListAsync();
			return targets.GroupBy(t => t.Template).ToDictionary(g => g.Key,
				g => g.Select(x => new QuestGoalTarget(x.QuestDefinitionId, x.MapId)).Distinct().OrderBy(q => q.QuestId).ToArray());
		}

		// Which templates carry a role, straight off the client's own `NpcStats.profession_type`. This is what makes
		// "is the NPC I clicked an auctioneer" answerable for every auctioneer in the world rather than for the one
		// template a capture happened to see, and without matching on a display name that is a role rather than an
		// identity ("Trader" is four templates here and would be any NPC that shared the string).
		public async Task<uint[]> GetNpcTemplatesByProfession(NpcProfession profession)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			return await ctx
				.NpcStatCores.Where(c => c.ProfessionType == (uint)profession)
				.Select(c => c.NpcTemplateId)
				.ToArrayAsync();
		}

		/// <summary>
		///     The distinct harvested appearances of each given creature type - one placement per outfit, world-wide -
		///     for a spawner that has to dress an individual it has no placement for (the ambient pools).
		/// </summary>
		/// <remarks>
		///     Retail dresses the individuals of a type differently: the three captured beach Poachers wear three
		///     different kits and share only their leather legs. So the type's single default outfit is a uniform retail
		///     never fields, and a pool of eight needs the set of outfits to draw from.
		///     <para>
		///         Deduped by the kit itself (slot=template pairs), so twenty placements wearing the same thing offer
		///         one variant rather than twenty, and ordered by spawn id so the draw is stable across restarts.
		///     </para>
		/// </remarks>
		public async Task<Dictionary<uint, NpcSpawn[]>> GetAppearanceVariants(IReadOnlyCollection<uint> templateIds)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			var rows = await ctx
				.NpcSpawns.Include(s => s.Equipment)
				.ThenInclude(e => e.Item)
				.Include(s => s.Morphs)
				.AsSplitQuery()
				.Where(s => templateIds.Contains(s.NpcTemplateId) && (s.Equipment.Count > 0 || s.Morphs.Count > 0))
				.OrderBy(s => s.Id)
				.ToListAsync();

			return rows
				.GroupBy(s => s.NpcTemplateId)
				.ToDictionary(g => g.Key, g => g.GroupBy(Individual).Select(v => v.First()).ToArray());

			// What makes two placements the same person to look at and listen to: the worn kit and the voice. Voice is
			// part of the key rather than a detail, because retail rolls it per spawn independently of the gear - two
			// placements in identical armour with different voices are two variants, and keying on the kit alone would
			// throw one of them away.
			static string Individual(NpcSpawn s)
			{
				return string.Join(",", s.Equipment.OrderBy(e => e.Pos).Select(e => $"{e.Pos}={e.Template}")) + $"|v{s.VoiceSet}";
			}
		}

		// The scripted events this creature's dialogue fires - retail's `SendScryEvent` strings, e.g. Saddur's
		// `Fight`. Empty for the overwhelming majority of NPCs, which script nothing.
		//
		// The whole row, not just the string: what the server does about an event is its `Action` column, so a caller
		// that only got the text would be back to matching names in C#.
		public async Task<NpcScriptEvent[]> GetNpcScriptEvents(uint npcTemplateId)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			return await ctx.NpcScriptEvents.AsNoTracking().Where(e => e.NpcTemplateId == npcTemplateId).ToArrayAsync();
		}

		/// <summary>
		///     The ambient spawn-area pools and the creature type each one spawns.
		/// </summary>
		/// <remarks>
		///     The include set has to match what the type-built spawn body needs, because lazy loading is off: an
		///     appearance navigation that is not Included arrives empty and the builder emits a creature with no morph
		///     table and no worn equipment - every ambient NPC in the world rendered naked, whatever the type rows hold.
		/// </remarks>
		public async Task<NpcSpawnArea[]> GetResolvedSpawnAreas(uint mapId)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			return await ctx
				.NpcSpawnAreas.Include(a => a.NpcTemplate)
				.ThenInclude(t => t!.StatCore)
				.Include(a => a.NpcTemplate)
				.ThenInclude(t => t!.Spells)
				.Include(a => a.NpcTemplate)
				.ThenInclude(t => t!.Equipment)
				.ThenInclude(e => e.Item) // the builder reads the worn item's identity through this navigation
				.Include(a => a.NpcTemplate)
				.ThenInclude(t => t!.Morphs)
				.Include(a => a.Points)
				// Five collection navigations off one root would be returned as their product and deduped client-side.
				// Nothing here depends on the un-ordered read order.
				.AsSplitQuery()
				.Where(a => a.MapId == mapId && a.NpcTemplateId != null)
				.ToArrayAsync();
		}

		public async Task<Shop?> GetShopByTemplate(uint npcTemplateId)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			return await ctx.Shops.Include(s => s.Items).FirstOrDefaultAsync(s => s.NpcTemplateId == npcTemplateId);
		}

		public async Task<int> GraduateSpawnArea(uint areaId)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			return await ctx.NpcSpawns.Where(s => s.NpcSpawnAreaId == areaId).ExecuteDeleteAsync();
		}

		public async Task<int> LinkNpcSpawnsToArea(uint areaId, uint templateId, float selectedX, float selectedZ)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			var area = await ctx.NpcSpawnAreas.FindAsync(areaId);
			if (area == null)
				return 0;

			const float pad = 5f;
			const float sel = 2f;
			var toLink = await ctx
				.NpcSpawns.Where(s =>
					s.MapId == area.MapId && s.NpcTemplateId == templateId &&
					((s.PositionX >= area.BoundsMinX - pad && s.PositionX <= area.BoundsMaxX + pad && s.PositionZ >= area.BoundsMinZ - pad && s.PositionZ <= area.BoundsMaxZ + pad) ||
					 (s.PositionX >= selectedX - sel && s.PositionX <= selectedX + sel && s.PositionZ >= selectedZ - sel && s.PositionZ <= selectedZ + sel)))
				.ToListAsync();

			foreach (var s in toLink)
				s.NpcSpawnAreaId = areaId;
			await ctx.SaveChangesAsync();
			return toLink.Count;
		}

		public async Task<uint?> GetNpcTemplateNear(uint mapId, float x, float z, float radius)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			var near = await ctx.NpcSpawns.AsNoTracking()
				.Where(n => n.MapId == mapId && n.PositionX >= x - radius && n.PositionX <= x + radius && n.PositionZ >= z - radius && n.PositionZ <= z + radius)
				.Select(n => new { n.NpcTemplateId, n.PositionX, n.PositionZ })
				.ToListAsync();
			return near
				.Select(n => (n.NpcTemplateId, DistSq: (n.PositionX - x) * (n.PositionX - x) + (n.PositionZ - z) * (n.PositionZ - z)))
				.Where(n => n.DistSq <= radius * radius)
				.OrderBy(n => n.DistSq)
				.Select(n => (uint?)n.NpcTemplateId)
				.FirstOrDefault();
		}

		public async Task<NpcSpawn[]> SearchNpcSpawns(string nameSubstring, int limit = 50)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			var lowered = nameSubstring.ToLowerInvariant();
			return await ctx
				.NpcSpawns.Include(n => n.NpcTemplate)
				.ThenInclude(t => t.StatCore)
				.Where(n => n.NpcTemplate.Name.ToLower().Contains(lowered))
				.OrderBy(n => n.NpcTemplate.Name)
				.ThenBy(n => n.MapId)
				.Take(limit)
				.ToArrayAsync();
		}

		public async Task<bool> SetNpcSpawnAreaCreature(uint areaId, uint? templateId)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			return await ctx
				.NpcSpawnAreas.Where(a => a.Id == areaId)
				.ExecuteUpdateAsync(s => s
					.SetProperty(sp => sp.NpcTemplateId, templateId)
					.SetProperty(sp => sp.ResolvedBy, templateId.HasValue
						? SpawnResolutionSource.Manual
						: SpawnResolutionSource.None)) == 1;
		}

		public async Task<int> UnlinkNpcSpawnsFromArea(uint areaId)
		{
			await using var ctx = await _contextFactory.CreateDbContextAsync();
			return await ctx.NpcSpawns.Where(s => s.NpcSpawnAreaId == areaId).ExecuteUpdateAsync(s => s.SetProperty(sp => sp.NpcSpawnAreaId, (uint?)null));
		}
	}

	/// <summary>A quest whose goal sends the player to an NPC template, and the map the goal pins it on (null: none).</summary>
	public readonly record struct QuestGoalTarget(uint QuestId, uint? MapId);
}
