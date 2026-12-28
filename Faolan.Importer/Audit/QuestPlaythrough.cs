using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Extensions;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Economy;
using Faolan.Core.Network.Codecs.Quest;
using Faolan.Core.Network.Server.ChatServer;
using Faolan.Core.Protobuf;
using Faolan.GameServer.Economy;
using Faolan.GameServer.Progression;
using Faolan.GameServer.Quest;
using Faolan.GameServer.Scripting;
using Faolan.GameServer.World;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Faolan.Importer.Audit
{
	/// <summary>The outcome of playing one quest headless (<see cref="QuestPlaythrough" />).</summary>
	/// <param name="Outcome">
	///     <c>completes</c>; a logic failure: <c>early-complete</c>, <c>early-advance</c>, <c>goal-stuck</c>,
	///     <c>not-completed</c>, <c>successor-not-granted</c>, <c>grant-failed</c>, <c>crash</c>; <c>blocked</c> when an
	///     objective cannot fire for want of imported data (an item, a reach target, the target NPC type) or a server
	///     feature (faction ranks); <c>untyped</c> for a quest with a goal the engine has no trigger for, which is not played.
	/// </param>
	internal sealed record PlaythroughResult(uint QuestId, string Name, string Outcome, uint? GoalId, string Detail)
	{
		/// <summary>A logic failure: the quest has what it needs and still does not play.</summary>
		public bool Failed => Outcome is not ("completes" or "untyped" or "blocked");
	}

	/// <summary>
	///     Plays every quest through the server's own quest engine, headless, on a scratch copy of the database: grants it,
	///     fires each later-phase objective's trigger before the earlier ones are done (nothing may advance, and the quest
	///     may not complete), then fires every objective's trigger in play order and checks that each one lands, that the
	///     quest completes, and that its successor is granted.
	/// </summary>
	/// <remarks>
	///     <para>
	///         The triggers are the ones the world fires, called with what the world would pass: a kill of the goal's
	///         target type and name, a greeting of the talk target (and, where the NPC's own dialogue grants the
	///         successor, the answer that grants it), the item arriving in the bag for a loot, collect or use, the
	///         player standing at a reach goal's loaded target, the use of a world object (with its key, where a creature or the
	///         map's loot drops one), a select, an escort, a
	///         destroy. The engine's own gates decide the rest: the phase order, the delivery and key checks, the
	///         preconditions. A reach goal with a scene is answered with Play, as the client's answer would.
	///     </para>
	///     <para>
	///         What this does not check is whether a player can get there: the dialogue that offers the quest
	///         (<c>--report quest-audit</c>, <c>--report quest-conformance</c>) and whether the target is spawned. The
	///         player is level 80, so a level precondition never stops a goal.
	///     </para>
	/// </remarks>
	internal sealed class QuestPlaythrough
	{
		private const uint CharacterId = 0x0100F00D;
		private const string CharacterName = "Playthrough";

		// A count goal fires at most this many times before it is called stuck.
		private const int MaxFires = 1000;

		// The start of a reason Fire gives when the world cannot fire the trigger for want of data, not of logic.
		private const string Data = "data: ";

		private readonly DbContextOptions<DatabaseContext> _options;
		private readonly QuestProgressionService _service;
		private readonly IReadOnlyDictionary<uint, string> _npcNames;
		private readonly ILookup<uint, uint> _dialogueGrants;
		private readonly ILookup<uint, uint> _killCategories;
		private readonly IReadOnlySet<uint> _worldDrops;
		private readonly DatabaseRepository _database;

		private QuestPlaythrough(DbContextOptions<DatabaseContext> options, IReadOnlyDictionary<uint, string> npcNames, ILookup<uint, uint> dialogueGrants,
			ILookup<uint, uint> killCategories, IReadOnlySet<uint> worldDrops)
		{
			_options = options;
			_npcNames = npcNames;
			_dialogueGrants = dialogueGrants;
			_killCategories = killCategories;
			_worldDrops = worldDrops;

			var database = _database = new DatabaseRepository(new Factory(options));
			var outbound = new SilentQuestOutbound();
			var economy = new DatabaseEconomy(options);
			// The intro's scene steps run on the world simulation after a delay; with none here they fail in the
			// background and change no quest state.
			_service = new QuestProgressionService(database, outbound, economy, new TortageIntroService(database, null!, NullLogger.Instance), new ChatServerDispatcher(),
				new QuestRewardService(database, outbound, economy, (_, _) => Task.CompletedTask, NullLogger.Instance),
				new DailyChallengeService(database, NullLogger.Instance), new QuestCutsceneService(null!, outbound, NullLogger.Instance), NullLogger.Instance);
		}

		/// <summary>
		///     Plays the quests of the SQLite database at <paramref name="sourceDb" /> (all of them, or <paramref name="only" />)
		///     on a copy of it, which is deleted afterwards. The source is read, never written.
		/// </summary>
		public static async Task<List<PlaythroughResult>> Run(string sourceDb, IReadOnlySet<uint>? only = null, Action<int, int>? progress = null)
		{
			var copy = Path.Combine(Path.GetTempPath(), $"faolan-playthrough-{Path.GetRandomFileName()}.db");
			try
			{
				// The backup API rather than a file copy: the source runs in WAL mode, and a file copy would leave out
				// whatever still sits in its log.
				using (var source = new SqliteConnection($"Data Source={sourceDb};Mode=ReadOnly;Pooling=False"))
				using (var target = new SqliteConnection($"Data Source={copy};Pooling=False"))
				{
					source.Open();
					target.Open();
					source.BackupDatabase(target);
				}

				// Pooled: the engine opens a context per call, and a fresh connection each time is most of the run's cost.
				var options = DatabaseExtensions.BuildOptions(FaolanDbProvider.Sqlite, $"Data Source={copy}");
				List<QuestDefinition> quests;
				Dictionary<uint, string> names;
				ILookup<uint, uint> grants, killCategories;
				HashSet<uint> worldDrops;
				await using (var db = new DatabaseContext(options))
				{
					await SeedCharacter(db);
					quests = await db.QuestDefinitions.AsNoTracking().Include(q => q.Goals).OrderBy(q => q.QuestId).ToListAsync();
					names = await db.NpcTemplates.AsNoTracking().ToDictionaryAsync(t => t.TemplateId, t => t.Name);
					killCategories = (await db.KillCategoryMembers.AsNoTracking().ToListAsync()).ToLookup(m => m.CategoryId, m => m.NpcTemplateId);
					worldDrops = await db.NpcQuestDrops.AsNoTracking().Select(d => d.ItemTemplateId).Union(db.MapLootEntries.AsNoTracking().Select(l => l.ItemTemplateId)).ToHashSetAsync();
					grants = (await (from e in db.ConversationEdges.AsNoTracking()
							join n in db.ConversationNodes.AsNoTracking() on e.FromNodeId equals n.Id
							where e.GrantQuestId != null
							select new { n.NpcTemplateId, Quest = e.GrantQuestId!.Value }).Distinct().ToListAsync())
						.ToLookup(g => g.NpcTemplateId, g => g.Quest);
				}

				var player = new QuestPlaythrough(options, names, grants, killCategories, worldDrops);
				var results = new List<PlaythroughResult>();
				var todo = quests.Where(q => only == null || only.Contains(q.QuestId)).ToList();
				for (var i = 0; i < todo.Count; i++)
				{
					results.Add(await player.Play(todo[i]));
					progress?.Invoke(i + 1, todo.Count);
				}

				return results;
			}
			finally
			{
				using (var pooled = new SqliteConnection($"Data Source={copy}"))
					SqliteConnection.ClearPool(pooled);
				foreach (var file in new[] { copy, $"{copy}-wal", $"{copy}-shm" })
				{
					if (File.Exists(file))
						File.Delete(file);
				}
			}
		}

		private async Task<PlaythroughResult> Play(QuestDefinition def)
		{
			PlaythroughResult Result(string outcome, string detail, uint? goal = null) => new(def.QuestId, def.Name ?? "", outcome, goal, detail);

			var order = QuestProgress.InPlayOrder(def.Goals).ToList();
			if (order.Count == 0 || order.FirstOrDefault(g => g.GoalType == QuestGoalType.None) is { } untyped)
				return Result("untyped", order.Count == 0 ? "no goals" : $"goal {order.First(g => g.GoalType == QuestGoalType.None).GoalId} has no trigger type");

			await Reset();
			var client = new PlaythroughClient();
			try
			{
				if (await _service.Grant(client, def.QuestId, nameof(QuestPlaythrough)) == null || await StateOf(def.QuestId) != QuestState.Active)
					return Result("grant-failed", "the grant left the quest not active");

				// The turn-in cannot come first: each objective of a later phase, fired before the phases ahead of it are
				// done, must neither land nor complete the quest. An objective aimed at the same target as an earlier one is
				// left out: its trigger rightly lands the earlier one first, as The Barmaid's letter for Tina (phase 1) and
				// the Nadini question for her (phase 2) are both settled in one conversation.
				// Phase 0 is outside the quest's order (QuestProgress.PhaseOpen), so it is not one of the phases ahead.
				var firstPhase = order.Select(g => g.Phase).Where(p => p != 0).DefaultIfEmpty().Min();
				var early = 0;
				foreach (var goal in order.Where(g => g.Phase > firstPhase && !order.Any(e => e.Phase < g.Phase && SameTrigger(e, g))))
				{
					early++;
					await Fire(client, def, goal);
					if (await StateOf(def.QuestId) != QuestState.Active)
						return Result("early-complete", $"{Describe(goal)} (phase {goal.Phase}) completed the quest before phase {firstPhase} was done", goal.GoalId);
					if (await _service.GoalReached(CharacterId, def.QuestId, goal.GoalId))
						return Result("early-advance", $"{Describe(goal)} (phase {goal.Phase}) landed before phase {firstPhase} was done", goal.GoalId);
				}

				var scenes = 0;
				foreach (var goal in order)
				{
					if (await StateOf(def.QuestId) != QuestState.Active)
						break;
					if (await _service.GoalReached(CharacterId, def.QuestId, goal.GoalId))
						continue;

					var why = await Fire(client, def, goal);
					if (why == "scene")
					{
						scenes++;
						why = null;
					}

					if (await StateOf(def.QuestId) == QuestState.Active && !await _service.GoalReached(CharacterId, def.QuestId, goal.GoalId))
					{
						return why?.StartsWith(Data, StringComparison.Ordinal) == true
							? Result("blocked", $"{Describe(goal)}: {why[Data.Length..]}", goal.GoalId)
							: Result("goal-stuck", $"{Describe(goal)} (phase {goal.Phase}) did not land{(why != null ? $": {why}" : "")}", goal.GoalId);
					}
				}

				// The last objective completes the quest, whatever its kind.
				if (await StateOf(def.QuestId) == QuestState.Active)
					return Result("not-completed", "every objective landed and the quest is still active");

				if (def.NextQuestId is { } next && await StateOf(next) is not (QuestState.Active or QuestState.Completed))
					return Result("successor-not-granted", $"completed, but its successor {next} was not granted");

				return Result("completes", string.Join("; ", new[] { early > 0 ? $"{early} early trigger(s) refused" : "", scenes > 0 ? $"{scenes} scene(s) answered" : "" }.Where(s => s.Length > 0)));
			}
			catch (Exception e)
			{
				return Result("crash", $"{e.GetType().Name}: {e.Message.Split('\n')[0]}");
			}
		}

		/// <summary>
		///     Fires the trigger the world fires for <paramref name="goal" />, as many times as its count asks. Returns why
		///     it could not be fired as the world would, <c>"scene"</c> when a reach goal's scene was asked and answered,
		///     or null.
		/// </summary>
		private async Task<string?> Fire(PlaythroughClient client, QuestDefinition def, QuestGoalDefinition goal)
		{
			var template = goal.TargetTemplateId;
			var name = goal.TargetName ?? (template is { } t ? _npcNames.GetValueOrDefault(t) : null) ?? "";
			var count = Math.Clamp((int)goal.RequiredCount, 1, MaxFires);
			if (goal.RequiredRank != null || goal.RequiredRankTitle != null)
				return $"{Data}it needs faction rank {goal.RequiredRankTitle ?? goal.RequiredRank?.ToString()}, which the server does not resolve yet";

			async Task<string?> Repeat(Func<Task> trigger)
			{
				for (var i = 0; i < count && !await _service.GoalReached(CharacterId, def.QuestId, goal.GoalId) && await StateOf(def.QuestId) == QuestState.Active; i++)
					await trigger();
				return null;
			}

			switch (goal.GoalType)
			{
				case QuestGoalType.Kill:
				{
					var member = goal.TrailingCategory == QuestProgress.CreatureCategoryNameCategory
						? _killCategories[goal.TrailingRefId].Select(m => (uint?)m).FirstOrDefault()
						: null;
					if (template == null && goal.TargetName == null && member is { } creature)
						return await Repeat(() => _service.AdvanceKillGoals(client, creature, _npcNames.GetValueOrDefault(creature) ?? ""));

					var type = template ?? (goal.TrailingRefId > 0 ? goal.TrailingRefId : null);
					if (type == null && name.Length == 0)
						return "the goal names no target";
					if (template == null && goal.TargetName == null)
						return $"{Data}its target type {type} is not an imported NPC";
					return await Repeat(() => _service.AdvanceKillGoals(client, type, name));
				}

				case QuestGoalType.LootFromNpc:
					if (goal.QuestItemId is not { } loot)
						return "the goal names no item";
					return await Repeat(async () =>
					{
						if (!await GiveItem(loot))
							return;
						await _service.AdvanceLootGoals(client, name, loot, template);
					}) ?? (await Holds(loot) ? null : $"{Data}item {loot} is not an imported item");

				case QuestGoalType.TalkToNpc:
				{
					if (template == null && name.Length == 0)
						return "the goal names no NPC";
					var here = template is { } npc ? _dialogueGrants[npc].ToHashSet() : [];
					await _service.AdvanceTalkGoals(client, name, template, grantedHere: here);
					if (await StateOf(def.QuestId) == QuestState.Active && !await _service.GoalReached(CharacterId, def.QuestId, goal.GoalId)
					                                              && def.NextQuestId is { } next && here.Contains(next))
						await _service.AdvanceTalkGoals(client, name, template, finishing: next);
					return QuestProgress.IsDelivery(goal) && !await Holds(QuestProgress.DeliveryItemId(goal))
						? $"the delivery's item {QuestProgress.DeliveryItemId(goal)} is not in the bag"
						: null;
				}

				case QuestGoalType.SelectNpc:
					if (template is not { } selected)
						return "the goal names no NPC type";
					return await Repeat(() => _service.AdvanceSelectGoals(client, name, selected));

				case QuestGoalType.Escort:
					if (goal.TrailingRefId == 0)
						return "the goal names no escortee";
					return await Repeat(() => _service.AdvanceEscortGoals(client, goal.TrailingRefId));

				case QuestGoalType.CollectItem:
				{
					var item = goal.TrailingRefId;
					if (item == 0)
						return "the goal names no item";
					return await Repeat(async () =>
					{
						if (await GiveItem(item))
							await _service.AdvanceCollectGoals(client, item);
					}) ?? (await Holds(item) ? null : $"{Data}item {item} is not an imported item");
				}

				case QuestGoalType.UseItem:
				{
					var item = goal.TrailingRefId;
					if (item == 0)
						return "the goal names no item";
					if (!await Holds(item) && !await GiveItem(item))
						return $"{Data}item {item} is not an imported item";
					return await Repeat(() => _service.AdvanceUseGoals(client, item));
				}

				case QuestGoalType.UseWorldObject:
					if (goal.TargetWorldObjectId is not { } worldObject)
						return "the goal names no world object";
					// Each object counts once, so a goal wanting several needs that many of the named one's kind on its map.
					var objects = goal.RequiredCount > 1 && goal.MapId is { } onMap ? await _database.GetWorldObjects(onMap) : [];
					var kind = objects.FirstOrDefault(o => o.Id == worldObject)?.DisplayId;
					var uses = new Queue<uint>(objects.Where(o => kind is > 0 && o.DisplayId == kind).Select(o => o.Id).DefaultIfEmpty(worldObject));
					var needed = QuestProgress.RequiredHeldItemId(goal);
					return await Repeat(async () =>
						{
							if (!uses.TryDequeue(out var use))
								return;
							// The player brings a key the world drops; a use may have spent the last one.
							if (needed != 0 && _worldDrops.Contains(needed) && !await Holds(needed))
								await GiveItem(needed);
							await _service.AdvanceUseObjectGoals(client, use, false);
						})
					       ?? (needed != 0 && !await Holds(needed) ? $"the key, item {needed}, is not in the bag" : null);

				case QuestGoalType.DestroyObject:
					if (goal.TrailingRefId == 0)
						return "the goal names no object";
					return await Repeat(() => _service.AdvanceDestroyGoals(client, goal.TrailingRefId));

				case QuestGoalType.ReachArea:
				{
					var target = (await _service.LoadReachGoals(CharacterId)).Where(r => r.GoalId == goal.GoalId).Cast<ReachGoalTarget?>().FirstOrDefault();
					if (target is not { } spot)
						return $"{Data}no reach target is loaded for it (no map, marker or region)";
					if (Inside(spot) is not { } position)
						return "no point inside its target was found";

					var player = new WorldEntity(CharacterId, spot.MapId, true, CharacterName, client) { Position = position };
					await _service.CheckReachGoals(client, player, position);
					if (client.Session.QuestCutscene == null)
						return null;

					// The player answers Play: the answer solves the goal (GameServerListener's PlayOrSkip handling).
					client.Session.QuestCutscene = null;
					await _service.SolveGoal(client, goal.GoalId);
					return "scene";
				}

				default:
					return $"goal type {goal.GoalType} has no trigger here";
			}
		}

		// A point the engine's own test puts inside the target: its centre, else a search of the region's bounds.
		private static Vector3? Inside(ReachGoalTarget t)
		{
			if (t.Region is not { } region)
				return t.Center ?? new Vector3(t.X, 0, t.Z);

			var y = (region.MinY + region.MaxY) / 2;
			const int steps = 24;
			for (var i = 0; i <= steps; i++)
			for (var j = 0; j <= steps; j++)
			{
				// From the middle outward, so a convex region answers on the first try.
				var fx = 0.5f + (i % 2 == 0 ? 1 : -1) * (i / 2) / (float)steps;
				var fz = 0.5f + (j % 2 == 0 ? 1 : -1) * (j / 2) / (float)steps;
				var p = new Vector3(region.MinX + (region.MaxX - region.MinX) * fx, y, region.MinZ + (region.MaxZ - region.MinZ) * fz);
				if (QuestProgressionService.ReachedTarget(t, p))
					return p;
			}

			return null;
		}

		// Whether one world event fires both goals: the same kind of trigger on the same target.
		private static bool SameTrigger(QuestGoalDefinition a, QuestGoalDefinition b)
		{
			static object? Target(QuestGoalDefinition g) => g.GoalType switch
			{
				QuestGoalType.TalkToNpc or QuestGoalType.SelectNpc or QuestGoalType.Kill or QuestGoalType.LootFromNpc
					=> (object?)g.TargetTemplateId ?? g.TargetName?.ToLowerInvariant(),
				QuestGoalType.UseWorldObject => g.TargetWorldObjectId,
				_ => g.TrailingRefId
			};

			// A kill and a loot of the same NPC are one fight.
			static int Kind(QuestGoalType t) => t == QuestGoalType.LootFromNpc ? (int)QuestGoalType.Kill : (int)t;

			return Kind(a.GoalType) == Kind(b.GoalType) && Equals(Target(a), Target(b));
		}

		private static string Describe(QuestGoalDefinition goal)
		{
			return $"goal {goal.GoalId} ({goal.GoalType}{(goal.TargetName is { } n ? $" {n}" : "")})";
		}

		private async Task<QuestState?> StateOf(uint questId)
		{
			await using var db = new DatabaseContext(_options);
			return await db.CharacterQuests.AsNoTracking().Where(q => q.CharacterId == CharacterId && q.QuestId == questId).Select(q => (QuestState?)q.State)
				.FirstOrDefaultAsync();
		}

		private async Task<bool> Holds(uint itemId)
		{
			await using var db = new DatabaseContext(_options);
			return await db.ItemInstances.AnyAsync(i => i.OwnerCharacterId == CharacterId && i.TemplateId == itemId);
		}

		private async Task<bool> GiveItem(uint itemId)
		{
			return await DatabaseEconomy.Grant(_options, itemId, 1) != null;
		}

		// Each quest starts from nothing held: no quests, no goals, no items.
		private async Task Reset()
		{
			await using var db = new DatabaseContext(_options);
			await db.CharacterQuestGoals.Where(g => g.CharacterId == CharacterId).ExecuteDeleteAsync();
			await db.CharacterQuests.Where(q => q.CharacterId == CharacterId).ExecuteDeleteAsync();
			await db.ItemInstances.Where(i => i.OwnerCharacterId == CharacterId).ExecuteDeleteAsync();
		}

		private static async Task SeedCharacter(DatabaseContext db)
		{
			var account = await db.Accounts.Select(a => a.Id).FirstAsync();
			var realm = await db.Realms.Select(r => r.Id).FirstAsync();
			db.Characters.Add(new Character
			{
				Id = CharacterId, AccountId = account, RealmId = realm, MapId = Map.TortageBeachId, Name = CharacterName, Level = 80,
				Class = ConanClass.Barbarian, Race = Race.Cimmerian, Sex = Sex.Male
			});
			await db.SaveChangesAsync();
		}

		private static Character NewCharacter()
		{
			return new Character { Id = CharacterId, Name = CharacterName, Level = 80, Class = ConanClass.Barbarian, Race = Race.Cimmerian, Sex = Sex.Male };
		}

		/// <summary>The player's connection: a fresh session per quest, every send dropped.</summary>
		private sealed class PlaythroughClient : INetworkClient
		{
			public PlaythroughClient()
			{
				Session.Account = new Account { ClientInstance = CharacterId };
				Session.Character = NewCharacter();
			}

			public INetworkClientSession Session { get; } = new NetworkClientSession();
			public string IpAddress => "127.0.0.1";
			public bool IsStopped => false;
			public Task SendAsync(byte[] value, CancellationToken cancellationToken = default) => Task.CompletedTask;
			public void Start() { }
			public void Stop() { }
		}

		/// <summary>The quest packets, dropped: the playthrough reads the outcome from the database.</summary>
		private sealed class SilentQuestOutbound : IQuestOutbound
		{
			public Task ApplyQuestWorldEffects(INetworkClient client) => Task.CompletedTask;
			public void InvalidateReachGoals(INetworkClient client) { }
			public Task RefreshQuestMarkerFor(INetworkClient client, string npcName, uint? npcTemplateId = null) => Task.CompletedTask;
			public void ForgetQuestMarkers(uint characterId) { }
			public void ScheduleQuestAmbush(INetworkClient client, NpcAmbush ambush) { }
			public Task RefreshQuestVisibility(INetworkClient client) => Task.CompletedTask;
			public Task SendQuestFullUpdate(INetworkClient client, QuestDefinition def, uint? level = null, bool announce = false) => Task.CompletedTask;
			public Task SendQuestLogList(INetworkClient client, QuestDefinition trackedDef, IReadOnlyList<uint> activeQuestIds) => Task.CompletedTask;
			public Task SendQuestLogRemove(INetworkClient client, uint questLineId) => Task.CompletedTask;
			public Task SendQuestGoal(INetworkClient client, uint questId, uint goalId, QuestGoalUpdate update, uint openedStep = 2) => Task.CompletedTask;
			public Task SendQuestIir(INetworkClient client, uint questId, uint state) => Task.CompletedTask;

			public Task SendQuestRewardOffer(INetworkClient client, uint questId, IReadOnlyList<QuestRewardEntry> granted, IReadOnlyList<QuestRewardEntry> options,
				bool bagHasRoom) => Task.CompletedTask;

			public Task SendQuestRewardConfirm(INetworkClient client, uint questId) => Task.CompletedTask;
			public Task SendQuestRewardHeld(INetworkClient client, uint questId) => Task.CompletedTask;
			public bool SetNpcFollowByTemplate(uint mapId, uint templateId, uint playerHandle, bool follow) => false;
		}

		/// <summary>The bag, kept in the database the engine reads it from; every other economy packet is dropped.</summary>
		private sealed class DatabaseEconomy(DbContextOptions<DatabaseContext> options) : IEconomyOutbound
		{
			// Null when the item is not an imported item, as the real grant answers a bag it cannot fill.
			public static async Task<int?> Grant(DbContextOptions<DatabaseContext> options, uint itemTemplateId, uint count)
			{
				await using var db = new DatabaseContext(options);
				if (!await db.Items.AnyAsync(i => i.Id == itemTemplateId))
					return null;

				var slot = await db.ItemInstances.Where(i => i.OwnerCharacterId == CharacterId && i.Container == ContainerKind.Bag)
					.Select(i => (int?)i.Slot).MaxAsync() is { } last ? last + 1 : 0;
				db.ItemInstances.Add(new ItemInstance
				{
					OwnerCharacterId = CharacterId, Container = ContainerKind.Bag, Slot = slot, TemplateId = itemTemplateId, Count = Math.Max(1, count)
				});
				await db.SaveChangesAsync();
				return slot;
			}

			public Task<int?> GrantItemToBackpack(INetworkClient client, uint itemTemplateId, uint count = 1, int? preferredSlot = null, string? creatorName = null) =>
				Grant(options, itemTemplateId, count);

			public async Task<uint> TakeItemsFromInventory(INetworkClient client, uint itemTemplateId, uint count)
			{
				await using var db = new DatabaseContext(options);
				var taken = 0u;
				foreach (var instance in await db.ItemInstances.Where(i => i.OwnerCharacterId == CharacterId && i.TemplateId == itemTemplateId).ToListAsync())
				{
					var take = Math.Min(count - taken, Math.Max(1, instance.Count));
					taken += take;
					if (take >= Math.Max(1, instance.Count))
						db.ItemInstances.Remove(instance);
					else
						instance.Count -= take;
					if (taken >= count)
						break;
				}

				await db.SaveChangesAsync();
				return taken;
			}

			public Task<bool> HasRoomFor(INetworkClient client, IReadOnlyList<(uint TemplateId, uint Count)> items) => Task.FromResult(true);
			public Task SendAddItem(INetworkClient client, ContainerKind containerType, uint itemPos, ProtoInventoryGameEntry entry, uint feedback = 0) => Task.CompletedTask;
			public Task SendUpdateCash(INetworkClient client, ulong balanceTin, UpdateCashReason reason) => Task.CompletedTask;
			public Task<bool> TakeOffShackles(INetworkClient client, uint commandId) => Task.FromResult(false);
			public Task SendGemSocketed(INetworkClient client, ContainerKind container, uint targetSlot, ItemInstanceSocket socket, uint gemSlot) => Task.CompletedTask;
			public Task SendTradeskillComplete(INetworkClient client, uint recipeId) => Task.CompletedTask;
			public Task SendGuildBankData(INetworkClient client, ProtoInventoryGame vault) => Task.CompletedTask;
			public Task SendGuildBankMove(INetworkClient client, GuildBankMove move) => Task.CompletedTask;
			public Task<int?> TransferItemToCharacter(uint characterId, ItemInstance instance) => Task.FromResult<int?>(null);
		}

		private sealed class Factory(DbContextOptions<DatabaseContext> options) : IDbContextFactory<DatabaseContext>
		{
			public DatabaseContext CreateDbContext() => new(options);
			public Task<DatabaseContext> CreateDbContextAsync(CancellationToken ct = default) => Task.FromResult(new DatabaseContext(options));
		}
	}
}
