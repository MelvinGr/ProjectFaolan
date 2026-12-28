using Faolan.Core.Cli;
using Faolan.Core.Database.Interfaces;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Network;
using Faolan.Core.Network.Server.ChatServer;
using Faolan.Core.Network.Server.CsPlayerAgent;
using Faolan.GameServer.Apprentice;
using Faolan.GameServer.Behavior;
using Faolan.GameServer.Combat;
using Faolan.GameServer.CreateFlow;
using Faolan.GameServer.Dialogue;
using Faolan.GameServer.Economy;
using Faolan.GameServer.Feats;
using Faolan.GameServer.Gm;
using Faolan.GameServer.Inventory;
using Faolan.GameServer.Progression;
using Faolan.GameServer.Quest;
using Faolan.GameServer.Scripting;
using Faolan.GameServer.Session;
using Faolan.GameServer.Wire;
using Faolan.GameServer.World;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer
{
	// The realm's world services, registered in the container rather than constructed by GameServerListener.
	//
	// The order of these lines is documentation only: MS.DI resolves by type, so nothing depends on the sequence. It
	// is kept in dependency order because it is the only place the layering of this graph is legible, so a new
	// registration belongs where its dependencies already are rather than at the bottom.
	//
	// A factory lambda appears here for exactly two reasons, and both are stated at each site: a constructor argument
	// that is a value off IConfiguration, or a single-op delegate seam. Two factories additionally run a bind - the
	// post-construction wiring that resolves a genuine cycle - at the moment the service that answers it comes into
	// being, which is the earliest correct point and keeps it out of the listener.
	public static class GameServerRealmServices
	{
		public static IServiceCollection AddRealmGameServer(this IServiceCollection services, HostRealm realm)
		{
			// The bare `ILogger` every service below takes, realm-tagged so a multi-realm deployment can tell two
			// realms' lines apart in one log. Deliberately not `ILogger<T>`: per-service categories would drop the
			// realm tag and churn the file-logger filters.
			//
			// It must never be registered globally, because any other container-resolved type asking for a non-generic
			// ILogger would silently inherit this realm category. Two things keep that contained: it is registered only
			// when this process hosts a realm, and `ListenerLoggerConventionTests` fails if a listener starts taking a
			// bare ILogger.
			services.AddSingleton<ILogger>(sp => sp.GetRequiredService<ILoggerFactory>()
				.CreateLogger($"{typeof(GameServerListener).FullName}-{realm.Id}"));

			// The listener's own live connections, shared with the wire collaborators that answer "send to this
			// character" (EconomyOutbound, TeleportService, QuestShareOutbound, ApprenticeOutbound). It is registered
			// rather than owned by ServerBase precisely so those four can be resolved without reaching into it.
			services.AddSingleton<ConnectionRegistry>();
			services.AddSingleton<TagService>();

			// The read half of the CS dispatcher, which the shared dispatcher already satisfies; MS.DI does not infer
			// that. (The repository's slices are forwarded where the repository is registered, ConfigureFaolanDatabase.)
			services.AddSingleton<ICsPlayerAgentProvider>(sp => sp.GetRequiredService<ICsPlayerAgentDispatcher>());

			// --- the world model, and the leaves it reads -------------------------------------------------------
			// TerrainService takes a configured directory, so it is a factory rather than a plain registration.
			services.AddSingleton(sp => new TerrainService(sp.GetRequiredService<IConfiguration>().ContentTerrainDir, sp.GetRequiredService<ILogger>()));
			services.AddSingleton<SpellAreaCatalog>();
			// The world model and the player registry are registered in their own right because two collaborators share
			// them: WorldSimulation, and PlayerDeathService - which must not hold the simulation, so what it is handed
			// is the state rather than a reference back to its owner.
			services.AddSingleton(sp =>
			{
				var config = sp.GetRequiredService<IConfiguration>();
				return new WorldState(sp.GetService<TerrainService>(), sp.GetRequiredService<ILogger>())
				{
					WorldBossCalendar = config.WorldBossesEnabled ? new WorldBossCalendar((int)config.WorldBossesWindowDays, (int)config.WorldBossesStartHourUtc) : null
				};
			});
			services.AddSingleton<PlayerRegistry>();
			services.AddSingleton<PvpKillService>();
			services.AddSingleton<CrimeService>();
			services.AddSingleton<PlayerDeathService>();
			services.AddSingleton<SpellThreatService>();
			services.AddSingleton<BuffTickService>();
			services.AddSingleton<NpcCombatService>();
			services.AddSingleton<WorldSimulation>();
			services.AddSingleton<CharacterSessionFence>();
			services.AddSingleton<PlayerPersistenceService>();
			services.AddSingleton<TortageIntroService>();
			services.AddSingleton<ComboService>();

			// --- the world's wire, split by the question each answers ---------------------------------------------
			services.AddSingleton<QuestMarkerResolver>();
			services.AddSingleton<QuestBroadcaster>();
			services.AddSingleton<RuntimeHandleAllocator>();
			services.AddSingleton<AmbientPoolService>();
			services.AddSingleton<WorldBroadcaster>();
			services.AddSingleton<NpcBroadcaster>();
			services.AddSingleton<QuestOutbound>();
			services.AddSingleton<IQuestOutbound>(sp => sp.GetRequiredService<QuestOutbound>());
			services.AddSingleton<WorldObjectService>();
			services.AddSingleton<TeleportService>();

			// The GM-bendable game clock every GameTime send reads (world entry's and the `.time` replies).
			services.AddSingleton<RealmClock>();

			// What the trained feats resolve to in combat: loaded at world entry, refreshed by a feat train or reset.
			services.AddSingleton<TrainedFeatState>();

			// World entry - the ready bursts, the snapshot, the spawn poll. The create flow below takes it as an
			// ordinary dependency, which is what keeps the graph free of a bound seam into the listener.
			services.AddSingleton<WorldEntryService>();

			// The alternate-advancement pools and the perk-token wallet. It takes only the progression slice plus a
			// logger, so it has no wire port of its own - AA adds no messages, it rides feedback, stat and
			// token-amount. It sits here rather than beside LevelUpService, where it belongs by subject, because the
			// create flow below is its first consumer and this file's order is where the graph's layering is legible.
			services.AddSingleton<AlternateAdvancementService>();

			// The create flow needs one op it does not own: the enter-world handoff is TeleportService's, as a
			// single-op seam here. The economy port answers the one world-side script it receives, ShacklesOff.
			services.AddSingleton<CharacterCreationService>();
			services.AddSingleton(sp => new CreateFlowService(sp.GetRequiredService<ILogger>(), sp.GetRequiredService<IDatabaseRepository>(),
				sp.GetRequiredService<WorldSimulation>(), sp.GetRequiredService<WorldEntryService>(), sp.GetRequiredService<CharacterCreationService>(), async client =>
				{
					var teleport = sp.GetRequiredService<TeleportService>();
					await teleport.SendChangeMapPrep(client, Map.TortageBeachId, Map.NewPlayerSpawnSpawnPoint.Position, 0x32);
					await teleport.SendWorldHandoff(client);
				}, sp.GetRequiredService<AlternateAdvancementService>(), sp.GetRequiredService<IEconomyOutbound>(), sp.GetRequiredService<StarterWeaponService>()));

			// --- progression + economy ------------------------------------------------------------------------
			services.AddSingleton<LevelUpOutbound>();
			services.AddSingleton<ILevelUpOutbound>(sp => sp.GetRequiredService<LevelUpOutbound>());
			services.AddSingleton<LevelUpService>();
			services.AddSingleton<EconomyOutbound>();
			services.AddSingleton<IEconomyOutbound>(sp => sp.GetRequiredService<EconomyOutbound>());
			services.AddSingleton<TradeOutbound>();
			services.AddSingleton<ITradeOutbound>(sp => sp.GetRequiredService<TradeOutbound>());
			services.AddSingleton<TradeService>();
			// The XP payout is a single-op seam onto LevelUpService (a quest award is a second source of XP, not a
			// second copy of the ding burst - see LevelUpService's header).
			services.AddSingleton(sp => new QuestRewardService(sp.GetRequiredService<IDatabaseRepository>(), sp.GetRequiredService<IQuestOutbound>(),
				sp.GetRequiredService<IEconomyOutbound>(), sp.GetRequiredService<LevelUpService>().ApplyXp, sp.GetRequiredService<ILogger>()));
			services.AddSingleton<DailyChallengeService>();
			// The volcano's eruption after For the King: the cutscene service starts it when the scene ends.
			services.AddSingleton<VolcanoEruptionService>();
			services.AddSingleton<FreshKillService>();
			// The in-world quest cutscenes: a reach goal's Play/Skip question and the scene that follows. Before the quest
			// services, which ask it; it reaches the quest side only through the quest port.
			services.AddSingleton<QuestCutsceneService>();
			// The scenes behind a goal's solve (QuestGoalSceneCatalog) and an NPC's use scene; the quest services queue them.
			services.AddSingleton<QuestGoalSceneService>();
			// Bind: the post-grant collect-goal tick. EconomyOutbound is built above the quest services and needs one op
			// back from them, so it is wired the moment that op's owner exists.
			services.AddSingleton(sp =>
			{
				var progression = new QuestProgressionService(sp.GetRequiredService<IDatabaseRepository>(), sp.GetRequiredService<IQuestOutbound>(),
					sp.GetRequiredService<IEconomyOutbound>(), sp.GetRequiredService<TortageIntroService>(), sp.GetRequiredService<IChatServerDispatcher>(),
					sp.GetRequiredService<QuestRewardService>(), sp.GetRequiredService<DailyChallengeService>(), sp.GetRequiredService<QuestCutsceneService>(),
					sp.GetRequiredService<ILogger>(), sp.GetRequiredService<QuestGoalSceneService>());
				sp.GetRequiredService<EconomyOutbound>().BindCollectGoals(progression.AdvanceCollectGoals);
				sp.GetRequiredService<WorldBroadcaster>().BindNightQuests(progression);
				return progression;
			});
			// Who in a group gets what from a bag one of them earned; the drop asks it before the bag streams.
			services.AddSingleton<GroupLootService>();
			// What dropped: after the quest services, because a kill's bag carries the quest items its killer still needs.
			services.AddSingleton<LootBroadcaster>();
			// Breaking a hut or a wall credits a destroy goal, so it follows the quest services; combat swings into it.
			services.AddSingleton<DestructibleService>();

			// --- spells, buffs, combat --------------------------------------------------------------------------
			services.AddSingleton<PassiveSpells>();
			services.AddSingleton<SpellModifierService>();
			services.AddSingleton<BuffStatEffects>();
			services.AddSingleton<SpellPoolEffects>();
			services.AddSingleton<BuffService>();
			// The feat proc engine - reads the entity's resolved procs and fires through BuffService.
			services.AddSingleton<ProcService>();
			services.AddSingleton<PetService>();
			services.AddSingleton<SpellEffectOutbound>();
			services.AddSingleton<ISpellEffectOutbound>(sp => sp.GetRequiredService<SpellEffectOutbound>());
			services.AddSingleton<KnockbackService>();
			services.AddSingleton<SpellEffectService>();
			services.AddSingleton(sp => new FatalityService(sp.GetRequiredService<ILogger>(), sp.GetRequiredService<ISpellEffectOutbound>(),
				sp.GetRequiredService<SpellEffectService>(), sp.GetRequiredService<IDatabaseRepository>(), sp.GetRequiredService<DailyChallengeService>()));
			// The faction standing push is a static send, so the seam names it directly rather than an instance.
			services.AddSingleton(sp => new FactionService(sp.GetRequiredService<IDatabaseRepository>(), sp.GetRequiredService<ILogger>(),
				GameWire.SendFactionStanding));
			// Open-world PvP follows the hosted realm's type.
			services.AddSingleton(sp => new PvpZoneRules(sp.GetRequiredService<HostRealm>().Type, sp.GetRequiredService<IDatabaseRepository>()));
			// The kill-streak table is a configured value; the bind re-seeds the level-up port's max-stat recompute.
			services.AddSingleton(sp =>
			{
				var combat = new CombatService(sp.GetRequiredService<WorldSimulation>(), sp.GetRequiredService<ICatalogRepository>(),
					sp.GetRequiredService<ICharacterRepository>(), sp.GetRequiredService<ICharacterStatRepository>(),
					sp.GetRequiredService<QuestProgressionService>(), sp.GetRequiredService<ILogger>(), sp.GetRequiredService<LevelUpService>(),
					sp.GetRequiredService<AlternateAdvancementService>(), sp.GetRequiredService<FatalityService>(), sp.GetRequiredService<FactionService>(), sp.GetRequiredService<WorldBroadcaster>(),
					sp.GetRequiredService<ICsPlayerAgentDispatcher>(), sp.GetRequiredService<SpellPoolEffects>(), sp.GetRequiredService<BuffTickService>(),
					sp.GetRequiredService<DestructibleService>(), sp.GetRequiredService<BuffStatEffects>(), sp.GetRequiredService<IConfiguration>().ContentKillStreaks,
					sp.GetRequiredService<PvpZoneRules>(), sp.GetRequiredService<ProcService>(), sp.GetRequiredService<DailyChallengeService>(),
					sp.GetRequiredService<PvpKillService>(), sp.GetRequiredService<FreshKillService>(), sp.GetRequiredService<CrimeService>());
				sp.GetRequiredService<LevelUpOutbound>().BindReseed(combat.ReseedFromMaxStats);
				return combat;
			});
			services.AddSingleton<CastService>();
			services.AddSingleton<EnergyService>();
			services.AddSingleton<SpellweaveOutbound>();
			services.AddSingleton<ISpellweaveOutbound>(sp => sp.GetRequiredService<SpellweaveOutbound>());
			services.AddSingleton<SpellweaveService>();
			services.AddSingleton<ComboFinisher>();

			// --- travel, dialogue, teams ------------------------------------------------------------------------
			services.AddSingleton<TravelOutbound>();
			services.AddSingleton<ITravelOutbound>(sp => sp.GetRequiredService<TravelOutbound>());
			services.AddSingleton<TravelService>();
			// Bind: a quest cutscene that holds a dialogue open hands it back through the conversation's own screen path.
			services.AddSingleton(sp =>
			{
				var conversation = ActivatorUtilities.CreateInstance<ConversationService>(sp);
				sp.GetRequiredService<QuestCutsceneService>().BindDialogueResume(conversation.ResumeInOpenWindow);
				return conversation;
			});
			services.AddSingleton<QuestShareOutbound>();
			services.AddSingleton<IQuestShareOutbound>(sp => sp.GetRequiredService<QuestShareOutbound>());
			services.AddSingleton<QuestSharingService>();
			services.AddSingleton<ApprenticeOutbound>();
			services.AddSingleton<IApprenticeOutbound>(sp => sp.GetRequiredService<ApprenticeOutbound>());
			services.AddSingleton<ApprenticeService>();
			services.AddSingleton<StockConversationService>();

			// --- inventory + economy services -------------------------------------------------------------------
			services.AddSingleton<LootService>();
			services.AddSingleton(sp => new KeepAliveService(sp.GetRequiredService<WorldSimulation>().MetricsFor));
			services.AddSingleton<ShortcutBarService>();
			services.AddSingleton<EquipmentService>();
			// The create flow's beach-intro weapon hand-over: a grant, then a delayed server equip.
			services.AddSingleton<StarterWeaponService>();
			services.AddSingleton<ShopService>();
			services.AddSingleton<BankService>();
			services.AddSingleton<TradepostService>();
			services.AddSingleton<GuildBankService>();
			services.AddSingleton<TradeskillService>();
			services.AddSingleton<ClaimService>();
			// Single-op seams: a feat's world reload is a teleport, a feat that teaches grants a spell or an ability, and a feat's stat
			// effects are re-read the way an equip re-reads gear.
			services.AddSingleton(sp => new FeatService(sp.GetRequiredService<ICharacterProgressionRepository>(), sp.GetRequiredService<ICatalogRepository>(), sp.GetRequiredService<ILogger>(),
				sp.GetRequiredService<IChatServerDispatcher>(), (id, map, pos) => sp.GetRequiredService<TeleportService>().DoTeleport(id, map, pos),
				GameWire.SendLearnSpell, GameWire.SendForgetSpell, (client, ability) => GameWire.SendAddSpecialAbility(client, ability), GameWire.SendRemoveSpecialAbility,
				sp.GetRequiredService<AlternateAdvancementService>(), sp.GetRequiredService<TrainedFeatState>(),
				sp.GetRequiredService<BuffService>().RefreshStatBonuses));
			services.AddSingleton<SkillPointService>();

			// --- mounts + the environment -----------------------------------------------------------------------
			services.AddSingleton<MountService>();
			services.AddSingleton(sp => new EnvironmentOutbound(sp.GetRequiredService<BuffService>(), sp.GetRequiredService<MountService>().Dismount));
			services.AddSingleton<IEnvironmentOutbound>(sp => sp.GetRequiredService<EnvironmentOutbound>());
			services.AddSingleton<WorldTrapService>();
			services.AddSingleton<EnvironmentService>();

			// The player stances (search, hide, rest, the weapon draw/sheathe); the tick draws and sheathes through it.
			services.AddSingleton<StanceService>();

			// --- the tick's whole outbound surface, composed once everything it reaches exists -------------------
			services.AddSingleton(sp => new WorldOutbound(sp.GetRequiredService<WorldBroadcaster>(), sp.GetRequiredService<NpcBroadcaster>(),
				sp.GetRequiredService<LootBroadcaster>(), sp.GetRequiredService<WorldObjectService>(), sp.GetRequiredService<BuffService>(),
				sp.GetRequiredService<CombatService>(), sp.GetRequiredService<TradeskillService>(), sp.GetRequiredService<PlayerRegistry>(), sp.GetRequiredService<StanceService>(),
				sp.GetRequiredService<MountService>().Dismount));
			services.AddSingleton<IWorldOutbound>(sp => sp.GetRequiredService<WorldOutbound>());

			// The achievement vistas and item use.
			services.AddSingleton<MovementService>();
			services.AddSingleton<LoginHandshakeService>();
			services.AddSingleton<VistaService>();
			services.AddSingleton<ItemUseService>();

			// The `.command` GM table and handlers - last, because a GM command can reach nearly every service above.
			services.AddSingleton<BehaviorService>();
			services.AddSingleton<GmCommandService>();

			return services;
		}
	}
}
