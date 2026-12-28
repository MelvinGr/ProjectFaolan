using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Network.Server.CsPlayerAgent;
using Faolan.Core.Progression;
using Faolan.Core.Protobuf;
using Faolan.GameServer.Progression;
using Faolan.GameServer.Quest;
using Faolan.GameServer.World;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.Combat
{
	/// <summary>
	///     Combat domain logic: resolves melee swings and spell casts into damage, drives the NPC kill lifecycle
	///     (despawn and scheduled respawn via the world model), tracks kill-objective quest progress, and builds the
	///     combat wire packets (the BehaviorControlCenter ack, DamageResult, Energy and the vitals stat block). A kill
	///     decides how much XP it is worth and hands it to <see cref="LevelUpService" />; the level curve and the ding
	///     burst live there.
	/// </summary>
	/// <remarks>
	///     Reads and writes the world model through <see cref="WorldSimulation" />, broadcasts world-visible effects
	///     through <see cref="WorldBroadcaster" />, and frames its own packets on the world conversation. Vitals resolve
	///     from the world model, which is their only owner: a handle that does not resolve there is refused and
	///     reported, never backed by invented per-session state (such a fallback silently absorbs every hit on a
	///     target outside the player's zone view).
	/// </remarks>
	public sealed class CombatService
	{
		/// <summary>
		///     The blast radius (world units) a ground-targeted AoE damages around its reticle position, for a spell the
		///     client states none for.
		/// </summary>
		/// <remarks>
		///     The per-spell radius is <c>Spell.AreaRadius</c> - the <c>Radius</c> key of the spell's area-targeting
		///     GameAction element - and 1,023 of the 20,848 spells carry one. This is the fallback for the rest (Deathly
		///     Blizzard among them: a stated channel interval but no stated area). 5 m is where the client's own
		///     distribution centres (5 m x201, 6 m x160, 4 m x86).
		/// </remarks>
		public const float GroundAoeRadiusUnits = 5f;

		// The channel tick interval (ms) for a channeled spell the client states none for. The per-spell value is
		// `Spell.ChannelingIntervalMs` (RDB field 447 `ChannelingInterval`, 516 spells); this is the fallback only.
		private const int GroundAoeTickIntervalMs = 1500;

		// The stat a spell-damage StatDamageIIR reports against (retail's outgoing spell hits use statId 0x0a in the
		// casting-combat capture). Distinct from the melee DamageResult path: the client renders a spell hit's number
		// from StatDamage (the same IIR that renders incoming DoT numbers on the player), not DamageResult.
		private const uint SpellDamageStatId = 0x0A;

		// Per-session store for entities not in the world model; model NPCs and players keep their vitals on their
		// WorldEntity, which is the single source of truth. In-memory, never persisted.
		private readonly CombatState _combat = new CombatState();

		private readonly FatalityService _fatality; // the fatality burst on a killing blow
		private readonly FactionService _factions; // Khitai reputation, awarded on a kill
		private readonly ICatalogRepository _catalog;
		private readonly ICharacterRepository _characters;
		private readonly ICharacterStatRepository _stats;

		// Content:KillStreaks - whether a kill chain is tracked and announced at all. Read once at construction, not
		// per kill: it is a content switch for the server, not per-session state.
		private readonly bool _killStreaks;

		// A kill hands its XP here and the service owns everything downstream - the level curve, the ding burst, the
		// level-gated ability/spell unlocks and the persistence. One-directional: combat drives progression, never the
		// reverse.
		private readonly LevelUpService _levelUp;

		// The AA pool is the second thing a kill advances. A separate service for the same reason LevelUpService is
		// one - what a kill decides is the amount, and what the amount then does is not combat's business.
		private readonly AlternateAdvancementService _alternateAdvancement;
		private readonly FreshKillService? _freshKills;
		private readonly ILogger _logger;
		private readonly QuestProgressionService _questProgression;

		private readonly WorldSimulation _sim;

		// The PvP gate and the match scoreboard both live on the CS tier (PvpMatchService owns the match), so a swing
		// at another player asks across this seam whether it is allowed before it lands - and tells it about the kill
		// afterwards. Never a direct reference to that listener: the relationship is mutual.
		private readonly ICsPlayerAgentDispatcher _csPlayerAgent;

		// Open-world PvP on a PvP realm, where PvpZoneRules allows it. Null where a host does not supply it: then only
		// minigame opponents may fight.
		private readonly PvpZoneRules? _pvpZones;

		// The day's kill counter, and what a player's death pays whoever killed them. Null where a host does not supply
		// them: then a kill moves neither.
		private readonly DailyChallengeService? _dailies;
		private readonly PvpKillService? _pvpKills;

		// The law an attack on a player breaks. Null where a host does not supply it: then none does.
		private readonly CrimeService? _crime;

		// Attack procs rolled on a landed melee hit. Null where a host does not supply it: then nothing procs.
		private readonly ProcService? _procs;

		// World-visible records (a death, an animation) go to everyone who can see the subject, not just to the client
		// whose action caused them. See WorldBroadcaster.BroadcastEntityRecords for the measurement behind that.
		private readonly WorldBroadcaster _outbound;
		private readonly BuffTickService _buffTicks;

		// Re-applies the live buffs on top of a reseed (ReseedFromMaxStats).
		private readonly BuffStatEffects _buffStats;
		private readonly DestructibleService _destructibles;

		// The spell's own stated hit, so a cast's damage is the spell's rather than the level's. Same catalog the
		// self-heal path reads (`BuffService`) - a heal and a nuke are one mechanism with opposite signs.
		private readonly SpellPoolEffects _poolEffects;

		public CombatService(WorldSimulation sim, ICatalogRepository catalog, ICharacterRepository characters, ICharacterStatRepository stats, QuestProgressionService questProgression, ILogger logger,
			LevelUpService levelUp, AlternateAdvancementService alternateAdvancement, FatalityService fatality, FactionService factions, WorldBroadcaster outbound, ICsPlayerAgentDispatcher csPlayerAgent,
			SpellPoolEffects poolEffects, BuffTickService buffTicks, DestructibleService destructibles, BuffStatEffects buffStats, bool killStreaks,
			PvpZoneRules? pvpZones = null,
			ProcService? procs = null,
			DailyChallengeService? dailies = null,
			PvpKillService? pvpKills = null,
			FreshKillService? freshKills = null,
			CrimeService? crime = null)
		{
			_crime = crime;
			_freshKills = freshKills;
			_dailies = dailies;
			_pvpKills = pvpKills;
			_pvpZones = pvpZones;
			_procs = procs;
			_destructibles = destructibles;
			_buffStats = buffStats;
			_poolEffects = poolEffects;
			_buffTicks = buffTicks;
			_csPlayerAgent = csPlayerAgent;
			_outbound = outbound;
			_killStreaks = killStreaks;
			_factions = factions;
			_fatality = fatality;
			_sim = sim;
			_catalog = catalog;
			_characters = characters;
			_stats = stats;
			_questProgression = questProgression;
			_logger = logger;
			_levelUp = levelUp;
			_alternateAdvancement = alternateAdvancement;
		}


		/// <summary>
		///     The damage the spell's own template states, in display units, or 0 where it states none.
		/// </summary>
		/// <remarks>
		///     This is what makes one spell differ from another: `Ice Strike (Rank 6)` states -16300..-18950 on
		///     health, which is the <i>163-189.5 points of Health</i> the client's own tooltip renders, while
		///     `Ice Strike (Rank 2)` states -4300..-5000. 2,149 shipped spells carry such a row. `SpellPoolEffects`
		///     resolves the level band and then the ramp inside it, so a level-80 caster gets the level-80 number.
		///     <para />
		///     Negative is damage - the template states a pool move, and the same table's positive rows are the heals
		///     `BuffService` applies to the caster. A spell whose health row is positive is a heal and deals no damage
		///     here, which is why the sign is filtered rather than taken as an absolute value.
		///     <para />
		///     The roll runs the stated range end to end, like a weapon's min..max in <c>ResolveMeleeDamage</c>.
		/// </remarks>
		private async Task<int> SpellStatedHit(uint spellId, uint casterLevel, int rollPercent)
		{
			return StatedHit(await _poolEffects.ForSpellBase(spellId, casterLevel), casterLevel, rollPercent);
		}

		/// <summary>
		///     Whether a spell states a health hit of its own - a negative health pool row, flat or percent. A channelled
		///     area castable that states none (Waves of Flame) did all its damage through its areas; one that does
		///     (Grip of Death, three health hits beside its 5 m area) still lands them on its target.
		/// </summary>
		public async Task<bool> StatesOwnHit(uint spellId, uint casterLevel)
		{
			return StatesHit(await _poolEffects.ForSpellBase(spellId, casterLevel));
		}

		/// <summary>The rule of <see cref="StatesOwnHit" /> over the effects themselves.</summary>
		public static bool StatesHit(IReadOnlyList<SpellPoolEffects.PoolEffect> effects)
		{
			return effects.Any(e => e.Pool == CharacterStatId.HealthCurrent && e.Amount < 0);
		}

		/// <summary>
		///     The damage-half of a spell's stated pool effects, as a pure function of them - split from its caller so
		///     the rule is testable against the shipped catalog without a world, a client or a database.
		/// </summary>
		public static int StatedHit(IReadOnlyList<SpellPoolEffects.PoolEffect> effects, uint casterLevel, int rollPercent)
		{
			var total = 0;
			var statesDamage = false;
			foreach (var effect in effects)
			{
				// `max` only matters to a percent-of-pool effect, and a percent of the target's pool is not a number
				// this path can know before it has a target - so a percent row states nothing here and falls through
				// to the placeholder rather than resolving against 0.
				if (effect.Pool != CharacterStatId.HealthCurrent || effect.IsPercent)
					continue;

				// The sign is the stored amount's, read before the hundredths division: `Intense Heat` states -42 (0.42
				// points), which divides to 0 and would otherwise read as "states nothing".
				if (effect.Amount < 0)
					statesDamage = true;

				var rolled = effect.Rolled(0, casterLevel, rollPercent);
				if (rolled < 0)
					total += -rolled;
			}

			// A spell that states a hit below one point still states one: 0 here hands the caller's `20 + level*5`
			// placeholder a spell whose own number is a fraction, which is how a level-5 Demonologist's Incinerate splash
			// hit for 45 beside a 39-46 point Fires of Gehenna. Retail lands the fraction itself (Incinerate (1)'s splash
			// sends -20 and -27 hundredths); rounding up to 1 is a limit of this server's whole-point health pools.
			return statesDamage ? Math.Max(1, total) : total;
		}

		/// <summary>
		///     Channeled ground AoE: ticks damage over the channel duration so the client sees a floating number each
		///     tick, as retail's Deathly Blizzard does over its ~10.5 s channel (casting-combat capture: one
		///     DamageResultIIR per target, ~1-2 s apart).
		/// </summary>
		/// <remarks>
		///     The spell's damage is spread across the ticks and the blast area is re-checked each tick. Stops early when
		///     the cast is interrupted (<c>ActiveCastToken</c> bumped by a move or the client's cancel) or the player
		///     disconnects. Fire-and-forget from cast begin.
		/// </remarks>
		public async Task ChannelGroundAoe(INetworkClient client, uint casterHandle, Vector3 target, uint spellId, int channelMs, uint castToken)
		{
			var casterLevel = client.Session.Character.Level;
			var total = CombatResolver.ResolveSpellDamage(spellId, casterLevel, _sim.PlayerWorldEntity(client)?.MagicDamageFor(spellId) ?? 0,
				_sim.PlayerWorldEntity(client)?.SpellBoost(spellId) ?? 0, await SpellStatedHit(spellId, casterLevel, Random.Shared.Next(101)));

			// The client states the cadence: RDB field 447 `ChannelingInterval`. Corroborated where the two sources
			// overlap - Deathly Blizzard's 2,500 ms, Waves of Flame's 1,000 and Resting's 500 are each exactly what
			// the captured StatDamage gaps measure independently (Spell.DotIntervalMs). Only a spell the client states
			// none for falls back to the constant.
			var spell = await _catalog.GetSpell(spellId);
			var intervalMs = spell?.ChannelingIntervalMs > 0
				? (int)spell.ChannelingIntervalMs
				: GroundAoeTickIntervalMs;
			var tickCount = Math.Max(1, channelMs / intervalMs);
			var perTick = Math.Max(1, total / tickCount);

			try
			{
				for (var tick = 0; tick < tickCount; tick++)
				{
					await Task.Delay(intervalMs);
					if (client.IsStopped)
						return; // disconnected
					if (client.Session.ActiveCastToken != castToken)
						return; // interrupted (moved / cancelled) - stop ticking

					// The channel runs off the zone (CastService spawns it), so each tick's damage is posted to the caster's
					// zone loop, between that zone's handlers and its tick.
					await _sim.RunInZoneOf(client, () => ApplyAoeTick(client, casterHandle, target, spellId, perTick));
				}

				_logger.LogInformation("Ground AoE channel spell 0x{Spell:X} at {Pos}: {Ticks} ticks of {Dmg} each.", spellId, target, tickCount, perTick);
			}
			catch (Exception ex)
			{
				_logger.LogWarning(ex, "Ground AoE channel failed.");
			}
		}

		/// <summary>
		///     Reseeds the live entity's three pools (max and current) for a character whose max has just changed, and
		///     hands the vitals back so the caller can push them.
		/// </summary>
		/// <remarks>
		///     Every path that changes a max has to do this and then send <see cref="EntityVitals.ToVitalsBlock" />.
		///     Both halves matter: the live entity owns its own maxima, so skipping the reseed leaves the world tick
		///     pushing the stale max straight back; and the max ids only ever reach the client when something sends
		///     them, so skipping the push leaves the client's bar on whatever it was seeded with at world entry (a
		///     current pushed alone can render above the max).
		///     <para>
		///         It rebuilds through <see cref="EntityVitals.FromCharacter" /> with the same gear, feat and class base
		///         that world entry folds in, not from the persisted <see cref="CharacterMaxStats" /> alone. Reseeding
		///         from the bare persisted row drops every bonus the character is carrying, so a level-up would hand
		///         back a max below the one world entry computed.
		///     </para>
		/// </remarks>
		public async Task<EntityVitals> ReseedFromMaxStats(INetworkClient client)
		{
			var character = client.Session.Character;
			var statBonuses = await CharacterStatBonuses.For(_stats, character);
			var classBase = await _stats.GetClassAttributeBase(character.Class, character.Level);
			var seeded = EntityVitals.FromCharacter(character, statBonuses, classBase);
			var vitals = _sim.GetOrAddPlayerVitals(client);

			vitals.ReseedMaxFrom(seeded);

			// The next buff or gear sync rebases off the entity's cached inputs, so they have to move with the reseed.
			// The seed is gear-only, so the live buffs are folded back in at once - an attribute buff's share of the
			// pools and of MagicDamageFor would otherwise be missing until the next buff or gear change - and the pools
			// are refilled on the buffed maxima, as the reseed promises.
			if (_sim.PlayerWorldEntity(client) is { } entity)
			{
				entity.RestateStatInputs(classBase, statBonuses);
				await _buffStats.Sync(entity);
				vitals.ReviveToFull();
			}

			return vitals;
		}

		/// <summary>
		///     The <c>.kill</c> GM command: kills an NPC target outright by applying its full remaining health as damage,
		///     so it runs the normal death lifecycle (vitals push, corpse and loot, XP, kill-quest advance). No-op if the
		///     target is not a live NPC in the killer's zone.
		/// </summary>
		public Task KillNpc(INetworkClient client, uint targetHandle)
		{
			var target = ResolveNpcVitals(client, targetHandle, out _);

			return target == null
				? Task.CompletedTask // not a live NPC in the killer's zone - the resolver already said so
				: ApplyNpcDamage(client, targetHandle, (int)target.Health, ".kill command");
		}

		/// <summary>
		///     Resolves an instant ground-targeted AoE - a single blast on completion. Empty ground is a no-op, as in
		///     retail. Channeled AoEs go through <see cref="ChannelGroundAoe" /> instead so they tick.
		/// </summary>
		public async Task ResolveGroundAoe(INetworkClient client, uint casterHandle, Vector3 target, uint spellId)
		{
			var casterLevel = client.Session.Character.Level;
			var damage = CombatResolver.ResolveSpellDamage(spellId, casterLevel, _sim.PlayerWorldEntity(client)?.MagicDamageFor(spellId) ?? 0,
				_sim.PlayerWorldEntity(client)?.SpellBoost(spellId) ?? 0, await SpellStatedHit(spellId, casterLevel, Random.Shared.Next(101)));
			var count = await ApplyAoeTick(client, casterHandle, target, spellId, damage);
			_logger.LogInformation("Ground AoE spell 0x{Spell:X} at {Pos}: hit {Count} target(s) for {Damage} each.", spellId, target, count, damage);
		}

		/// <summary>
		///     Resolves an offensive cast: applies the damage to the target's live vitals (a StatUpdate moves the health
		///     bar) and shows the spell hit's floating number via StatDamage (see <see cref="SendSpellDamageNumber" />).
		///     The ApplySpell VFX is broadcast by the caller.
		/// </summary>
		/// <param name="extraPercentHundredths">
		///     A caller-supplied boost on top of the caster's own spell-line feat boost.
		/// </param>
		public async Task ResolveOffensiveCast(INetworkClient client, uint casterHandle, uint targetHandle, uint spellId, int extraPercentHundredths = 0,
			SpellModifiers? modifiers = null)
		{
			var caster = _sim.PlayerWorldEntity(client);
			caster?.LastCombatAt = DateTimeOffset.UtcNow; // casting at a target -> in combat
			var damage = await RollOffensiveSpellDamage(client, spellId, extraPercentHundredths, modifiers);
			if (caster != null && _sim.World.ZoneForEntity(caster).TryGet(targetHandle, out var struck) && struck.Kit is { MostPerHit: { } most })
				damage = (int)Math.Min(damage, most);

			await ApplySpellDamage(client, targetHandle, casterHandle, damage, spellId, $"spell {spellId} from 0x{casterHandle:X8}");
		}

		/// <summary>
		///     Rolls an offensive spell's damage for this caster: the spell's stated hit scaled by the caster's magic
		///     damage and boosts, then the spell's crit. The number a cast lands (<see cref="ResolveOffensiveCast" />)
		///     and the payload a combo finisher's swing carries (<see cref="ComboFinisher.RollDamage" />).
		/// </summary>
		/// <param name="extraPercentHundredths">
		///     A caller-supplied boost on top of the caster's own spell-line feat boost. The combo finisher passes the
		///     whole-combo damage its feats grant, which is a property of the combo rather than of the spell and so
		///     cannot be read off the caster here.
		/// </param>
		public async Task<int> RollOffensiveSpellDamage(INetworkClient client, uint spellId, int extraPercentHundredths = 0, SpellModifiers? modifiers = null)
		{
			var caster = _sim.PlayerWorldEntity(client);
			var casterLevel = client.Session.Character.Level;
			var damage = CombatResolver.ResolveSpellDamage(spellId, casterLevel, caster?.MagicDamageFor(spellId) ?? 0, (caster?.SpellBoost(spellId) ?? 0) + extraPercentHundredths,
				await SpellStatedHit(spellId, casterLevel, Random.Shared.Next(101)));

			// A spell can crit: the client's own catalog states a per-spell chance and a per-spell damage bonus (RDB
			// 147/129) on ~1,225 records each, and the caster's Critical Rating adds to both on the melee curve. A spell
			// whose record states no chance does not crit; nothing is invented for the 20,278 that say nothing. Like a
			// melee crit this is not a distinct wire flag - retail conveys it by the larger number alone.
			var spell = await _catalog.GetSpell(spellId);

			// A trained feat or a live buff can move the spell's own crit numbers before the caster's rating is added.
			// `Spell Critical Chance` (147) and `Spell Critical Damage` (129) are the two commonest stats in the
			// spell-scoped modifier table (269 and 340 rows). Both are already in the column's own hundredths, which is
			// the unit `SpellModifiers.Apply` expects.
			var mods = modifiers ?? SpellModifiers.None;
			var spellCritChance = (uint)mods.Apply((int)(spell?.CriticalChanceHundredths ?? 0), CharacterStatId.SpellCriticalChance);
			var spellCritDamage = (uint)mods.Apply((int)(spell?.CriticalDamageHundredths ?? 0), CharacterStatId.SpellCriticalDamage);

			var critChanceHundredths = CombatResolver.SpellCritChanceHundredths(spellCritChance, caster?.CriticalRating ?? 0);
			if (critChanceHundredths > 0 && Random.Shared.Next(SpellCritRollScale) < critChanceHundredths)
				damage = CombatResolver.ApplySpellCritDamage(damage, spellCritDamage, caster?.CriticalDamageRating ?? 0);

			return damage;
		}

		/// <summary>
		///     The number a landed melee swing states: the swing (after its crit) plus what it carries - a combo
		///     finisher's spell damage, zero on any other swing - through the defender's guard on the struck arc.
		/// </summary>
		/// <remarks>
		///     One number, because retail states a finisher as one hit: its ack result and its DamageResult carry the
		///     whole damage (Cunning Strike I, 1-10 barbarian fr18574/18585: 40.43 against an 8.23 plain swing) and no
		///     StatDamage of the combo's spell follows. The guard is the last thing the sum meets, so the finisher's
		///     whole damage takes the rose's step, as retail's finisher hits measure (<c>--report combo-rose</c>).
		/// </remarks>
		public static uint LandedMeleeDamage(uint swingAfterCrit, int finisherDamage, uint defenderRose, ShieldArc arc, bool pvp)
		{
			return CombatShieldRose.ApplyArcMitigation(swingAfterCrit + (uint)Math.Max(0, finisherDamage), defenderRose, arc, pvp);
		}

		/// <summary>
		///     Sends a melee swing's ack to the attacker and to every player who can see them, and remembers what a combo
		///     finisher's report is answered from (<see cref="SendComboReportAnswer" />): the command id, the ack's tail,
		///     when the request arrived and the swing's <c>activation_time</c>.
		/// </summary>
		/// <remarks>
		///     A bystander gets the attacker's own ack, result block and all: in the 15-17 barbarian capture, each of the 74
		///     hits by another player on an NPC reaches the capturing client as that player's seq-0x0004 Combat:Melee
		///     record naming the NPC, about half a second ahead of its <c>DamageResultIIR</c> (frame 11988 before 12002).
		///     An air swing's ack is the plain echo, so a viewer gets what the generic relay would have sent.
		/// </remarks>
		private async Task SendMeleeAck(INetworkClient client, uint commandId, long requestTimestamp, BehaviorControlCenterIIR ack)
		{
			var session = client.Session;
			session.LastMeleeAckCommandId = commandId;
			session.LastMeleeAckTail = ack.Tail;
			session.LastShotCommandNumber = 0;
			session.LastMeleeRequestTimestamp = requestTimestamp;
			var args = ack.Args.FromProtobuf<CommandMessage>();
			session.LastMeleeActivationCentiseconds = args.ActivationTime;
			session.LastMeleeRechargeCentiseconds = args.RechargeTime;
			var body = BehaviorControlCenterCodec.Build(ack);
			await SendWorldPacket(client, body);
			await _outbound.BroadcastBehaviorToViewers(client, body);
		}

		/// <summary>
		///     Sends a player's hit number (<c>DamageResultIIR</c>) to the attacker and to every other player who can see
		///     the target, which is how their clients learn of the hit (<see cref="WorldBroadcaster.BroadcastHitToOtherViewers" />).
		/// </summary>
		private async Task SendHitNumber(INetworkClient client, uint targetHandle, uint attackerHandle, uint displayDamage, DamageSchool school)
		{
			var attacker = _sim.PlayerWorldEntity(client);
			WorldEntity? target = null;
			if (attacker != null && _sim.World.ZoneForEntity(attacker).TryGet(targetHandle, out target) && target.Shielded)
				return;

			await SendDamageNumber(client, targetHandle, attackerHandle, displayDamage, school);
			if (attacker != null && target != null)
				await _outbound.BroadcastHitToOtherViewers(target, attacker, DamageResultCodec.Build(targetHandle, attackerHandle, displayDamage * VitalsWireScale, school));
		}

		/// <summary>
		///     Answers a combo finisher's report (a form-0x0002 Combat:Melee, Combat:Unarmed or Combat:Ranged record),
		///     closing the command in the client's queue: retail's completion once the finisher's <c>activation_time</c>
		///     has run since its request, its abort before then (<see cref="BehaviorAcks.ComboCompletionAck" />), and the
		///     report echoed once the <c>recharge_time</c> has run as well (<see cref="BehaviorAcks.ExpiredReportEcho" />).
		///     The report is not a swing: nothing is resolved, damaged or cast again.
		/// </summary>
		/// <remarks>
		///     <para>
		///         A report for a command this server did not just ack is logged and left unanswered rather than given a
		///         tail retail never pairs with it. This server acks a swing as it arrives, so the report follows its ack.
		///     </para>
		///     <para>
		///         An aborted shot or swing does not land. In the corpus none of the 49 shots with a result that were aborted ahead of
		///         their complete dealt the begin's damage, where 511 of 512 completed ones did, and the complete never
		///         follows the abort; for swings see <see cref="BehaviorAcks.ComboReportAbort" />. A shot's abort also goes to the viewers, whose clients hold the shooter mid-draw until the
		///         shot closes: retail sends them 2,085 of these, 1,822 with no complete before, and never the completion.
		///     </para>
		///     <para>
		///         A completed shot's complete precedes the completion, as in all 8 captured pairs, so a complete (or a swing's
		///         hit) that is due but has not run yet is run here first.
		///     </para>
		/// </remarks>
		public async Task SendComboReportAnswer(INetworkClient client, byte[] rawPayload, uint commandId)
		{
			var session = client.Session;
			if (session.LastMeleeAckCommandId != commandId || session.LastMeleeAckTail is not { } tail)
			{
				_logger.LogWarning("Combo report for command {Command} does not follow its ack (last melee ack: command {Last}); left unanswered.",
					commandId, session.LastMeleeAckCommandId);
				return;
			}

			var elapsed = Stopwatch.GetElapsedTime(session.LastMeleeRequestTimestamp);
			var completed = elapsed >= TimeSpan.FromMilliseconds(session.LastMeleeActivationCentiseconds * 10.0);
			var animRandom = (uint)Random.Shared.Next();

			if (completed)
			{
				await LandPendingHit(client, commandId);
				var recharge = session.LastMeleeRechargeCentiseconds;
				var expired = recharge != 0 && elapsed >= TimeSpan.FromMilliseconds((session.LastMeleeActivationCentiseconds + recharge) * 10.0);
				await SendWorldPacket(client, BehaviorControlCenterCodec.Build(expired
					? BehaviorAcks.ExpiredReportEcho(rawPayload, session.Character.Id)
					: BehaviorAcks.ComboCompletionAck(rawPayload, session.Character.Id, animRandom, tail, session.LastShotCommandNumber)));
				return;
			}

			session.PendingHits.Remove(commandId);
			var abort = BehaviorAcks.ComboReportAbort(rawPayload, session.Character.Id, animRandom, tail, session.LastShotCommandNumber);
			if (abort.BehaviorId == (uint)BehaviorId.CombatRanged)
				await SendShotRecord(client, abort);
			else
				await SendWorldPacket(client, BehaviorControlCenterCodec.Build(abort));
		}

		/// <summary>
		///     The melee swing / auto-attack (Combat:Melee, BehaviorId 0x0F). Retail's response sequence (the strickenbla
		///     combat capture) is: a BehaviorControlCenterIIR acking the behavior (the client blocks on it - without it
		///     the swing stalls), then a DamageResultIIR hit.
		/// </summary>
		/// <remarks>
		///     <para>
		///         The ack header echoes the request (instance, behaviorId, args) with the sequence incremented; its
		///         81-byte result tail is the capture's layout with the live actor=player and the computed damage in the
		///         damage slot (the v1/v3/v5 metadata constants are templated - only v4 == the swing damage is decoded).
		///     </para>
		///     <para>
		///         The result-block ack is the targeted-hit variant: its actor=player slot makes the client play a
		///         hit-react (the blood/impact animation) on whoever the block names - the player. An air swing (no
		///         target selected) must therefore get the plain echo-ack with no result block, exactly like the unarmed
		///         air swing, or the player visibly bleeds when swinging at nothing.
		///     </para>
		/// </remarks>
		/// <returns>
		///     Whether the swing landed, so the caller can gate what rides on it - the combo finisher in particular,
		///     which is a separate op in the inbound handler and must not deliver the combo's spell on a refused swing -
		///     and the defender's arc it struck.
		/// </returns>
		/// <param name="finisherDamage">
		///     A combo finisher's spell damage (<see cref="ComboFinisher.RollDamage" />), which rides this swing's ack and
		///     DamageResult as part of one number (<see cref="LandedMeleeDamage" />), and so counts towards whether the
		///     finisher kills and is a fatality; zero on any other swing.
		/// </param>
		/// <param name="onLanded">
		///     Runs once the hit has landed, after its damage: a combo finisher's spell. Not run when the target is gone by
		///     then. An execution runs it at the ack, while the victim is still held for the killing blow.
		/// </param>
		public async Task<MeleeLanding> SendNormalAttackResponse(INetworkClient client, byte[] rawPayload, uint targetHandle, uint mode = 0, ComboSwing? combo = null,
			int finisherDamage = 0, Func<Task>? onLanded = null)
		{
			// rawPayload = [bodyLen u32][subop u32][c350 u32][instance u32][seq u16][behaviorId u32][argsLen u32][args][reqTail]
			if (rawPayload.Length < 26)
				return MeleeLanding.Refused;

			var requestTimestamp = Stopwatch.GetTimestamp();
			var instance = client.Session.Character.Id;

			// Retail's ack echoes the request args with field 3, the player's command number, inserted.
			var phase = CommandNumber(client, rawPayload);

			// Only hit a real enemy: an attack with no target selected (or one that resolves to the player's own
			// handle) must not hit the player. An air swing gets the plain echo-ack (no result block) so the client
			// plays no hit-react on the player, matching the unarmed air-swing path - retail's air swing is the bare
			// ack and nothing more.
			targetHandle = await SwingTarget(client, targetHandle);
			var hasEnemyTarget = targetHandle != 0 && targetHandle != instance;
			// A breakable world object (a Pict Hut, the Mausoleum wall) is not a world entity, so it has its own reach
			// and its own hit; see DestructibleService.
			var breakable = hasEnemyTarget ? _destructibles.Resolve(client, targetHandle) : null;
			if (!hasEnemyTarget || (breakable != null ? !_destructibles.CanHit(client, breakable) : !WithinMeleeReach(client, targetHandle)))
			{
				await SendMeleeAck(client, mode, requestTimestamp, BehaviorAcks.EchoAck(rawPayload, instance, phase));
				return MeleeLanding.Refused;
			}

			var level = client.Session.Character.Level;
			// Melee damage is the equipped main-hand weapon's roll scaled by the attacker's Strength and the level gap to
			// the target (CombatResolver.ResolveMeleeDamage, fitted to retail). No imported weapon damage falls back to
			// the level curve.
			var weapon = await _stats.GetEquippedWeaponDamage(client.Session.Character.Id);
			var attackerEntity = _sim.PlayerWorldEntity(client);
			attackerEntity?.LastCombatAt = DateTimeOffset.UtcNow; // attacking -> in combat (halts HP/mana regen)
			// The attacker's own instance, never TryGetZone(MapId): that resolves the default instance only, so in a
			// solo-instanced map (Tortage) the defender would never be found - no level gap, and its rose never mitigates.
			WorldEntity? defenderEntity = null;
			if (attackerEntity != null && _sim.World.ZoneForEntity(attackerEntity).TryGet(targetHandle, out var defender))
				defenderEntity = defender;

			var damage = (uint)CombatResolver.ResolveMeleeDamage(weapon?.Min, weapon?.Max, level, Random.Shared.Next(101),
				attackerEntity?.AttributeScore(CharacterStatId.Strength) ?? 0, defenderEntity?.Level ?? 0);

			// What the player's trained feats do to this combo attack. A combo's opening and finishing weapon attacks
			// each carry their own damage and critical-chance bonus (GameAction 53250 `ChangeInheritedWeaponAttack`) -
			// "Fierce Opening" is +30% on every combo's opener, "Brutal Blows" is +10% crit chance on Overreach's
			// finisher. A plain swing is not part of a combo and takes neither.
			var comboBonus = combo != null ? attackerEntity?.ComboBonus(combo.Combo.Id) ?? ComboFeatBonus.None : ComboFeatBonus.None;
			damage = (uint)CombatResolver.ApplyPercentBonus((int)damage, comboBonus.SwingDamagePercentHundredths(combo?.IsOpener == true, combo?.IsFinisher == true));

			// Roll a critical hit off the player's Critical Rating; a crit scales the damage by the base 1.5x plus their
			// Critical Damage Rating. A crit is not a distinct wire flag: across all captured DamageResults the `type`
			// field is the attacker's damage school (constant per attacker; the player's physical melee is always
			// type 3), the two trailing fields are always 0, and there is no crit indicator. Retail conveys a crit
			// purely by the larger number, so the player's melee type (3) is sent either way.
			var criticalRating = (uint)Math.Max(0, (attackerEntity?.CriticalRating ?? 0) + comboBonus.CriticalRating(combo?.IsOpener == true, combo?.IsFinisher == true));
			// The swing's damage before the crit and the defender's guard: what a cleave's secondaries take their share
			// of, each rolling its own crit and meeting its own guard (CombatResolver.SplashDamageFactor).
			var swingDamage = damage;
			var crit = CombatResolver.IsCriticalHit(criticalRating, Random.Shared.Next(100));
			if (crit)
				damage = (uint)CombatResolver.ApplyCritDamage((int)damage, attackerEntity?.CriticalDamageRating ?? 0);

			// Directional combat: the swing comes from one of the client's five zones, and the defender's shield rose
			// says how many of its three guards cover the arc that zone belongs to. An unguarded arc takes 20% more, a
			// triple-stacked one 66% less - the client's own Combat_PvE{0..3}ShieldBonus table. The defender's rose is
			// read off whatever the handle resolves to, NPC or player alike (a player's is set by the client and
			// relayed by HandlePlayerShieldRose), and a player defender switches the table to the PvP column, which is
			// the gentler one (-0.15/-0.30 where PvE mitigates -0.33/-0.66).
			//
			// A swing is always directed. The direction ability in the request tail is only how a plain swing states
			// it: word 5 is absent on 107 of the 515 captured player swings, and every one of those result records
			// still carries a direction code (0xCA x58, 0xCB x22, 0xC9 x8). For a combo step the direction is the key
			// the player pressed to reach it, which the catalog states - `ComboSwing.Direction`, off `Combo.Actions`.
			//
			// The fallback is only for a combo with no directional grammar at all (a reactive/magic marker, a `Thrust`
			// step). One draw is spent on both the mitigation and the ack, so the wire and the damage agree on every
			// swing.
			if (breakable != null)
			{
				// An object has no shield rose and no fatality; the ack names it by its own class, and it takes the
				// damage itself (no DamageResult goes to the attacker - 18-20 barbarian, ten hut swings).
				var objectSwing = CombatShieldRose.SwingDirectionOf(BehaviorTailScan.AbilityId(BehaviorControlCenterCodec.Parse(rawPayload.AsSpan(sizeof(uint))).Tail), combo);
				var objectDamage = DestructibleService.WireDamage(damage + (uint)Math.Max(0, finisherDamage));
				await SendMeleeAck(client, mode, requestTimestamp, BehaviorAcks.HitResultAck(rawPayload, instance, phase, targetHandle, objectDamage, objectSwing,
					comboStep: combo is { StepCount: > 1 }, destructible: true));
				LandAtImpact(client, mode, rawPayload, async () =>
				{
					if (!breakable.IsBroken)
						await _destructibles.Hit(client, breakable, objectDamage);
					if (onLanded != null)
						await onLanded();
				});
				return new MeleeLanding(true, null);
			}

			var requestTail = BehaviorControlCenterCodec.Parse(rawPayload.AsSpan(sizeof(uint))).Tail;
			var swingDirection = CombatShieldRose.SwingDirectionOf(BehaviorTailScan.AbilityId(requestTail), combo);
			var swingArc = CombatShieldRose.ArcOf(swingDirection);
			damage = Taken(defenderEntity, LandedMeleeDamage(damage, finisherDamage, defenderEntity?.ShieldDistribution ?? 0, swingArc, defenderEntity?.IsPlayer == true), out var absorbed);
			var splash = ResolveSplash(client, targetHandle, swingDamage, swingArc, criticalRating, attackerEntity?.CriticalDamageRating ?? 0,
				BehaviorTailScan.SwingTargets(requestTail));
			const DamageSchool school = DamageSchool.Crushing; // the player's physical-melee damage school (capture-derived)

			// A killing combo finisher may be a fatality, and the client has to hear it here, in the finisher's ack,
			// to play the execution: see AnnounceFatality.
			var execution = await AnnounceFatality(client, combo, attackerEntity, defenderEntity, damage);

			// 1) BehaviorControlCenterIIR ack - releases the swing. The record (header, echoed args, the result block
			// naming the victim and then each cleave secondary) is BehaviorAcks.HitResultAck's. Its damage is on the wire
			// scale, like the DamageResult's: retail's captured acks state the hit x100 (0x16B0, BehaviorAcksTests).
			await SendMeleeAck(client, mode, requestTimestamp, BehaviorAcks.HitResultAck(rawPayload, instance, phase, targetHandle, damage * VitalsWireScale, swingDirection,
				comboStep: combo is { StepCount: > 1 }, splash: [.. splash.Select(s => new BehaviorAcks.SplashHit(s.Victim.Handle, s.Damage * VitalsWireScale, s.Absorbed * VitalsWireScale))],
				fatality: execution is { } fatal ? new BehaviorAcks.FatalityMark(fatal.Pick.GroupId, fatal.Pick.Index) : null,
				finisher: combo is { IsFinisher: true }, school: combo != null ? (uint)school : null, absorbed: absorbed * VitalsWireScale));

			if (execution is { } started)
			{
				// The execution's killing blow waits for the animation; the cleave around it does not, as in retail
				// (13-15 barbarian fr14388: the fatal ack's own hits on the second guard land at once).
				ScheduleFatalityKill(client, defenderEntity!, damage, school, started.Spot);
				await ApplySplash(client, instance, splash);
				if (onLanded != null)
					await onLanded();
				return new MeleeLanding(true, swingArc);
			}

			// 2) At the impact: the target's live vitals (world-authoritative), its DamageResultIIR (crits are just a
			// bigger number, same school) and the kill lifecycle on death. A melee fatality is decided at the ack above,
			// so a kill reaching here is an ordinary one.
			LandAtImpact(client, mode, rawPayload, async () =>
			{
				if (StillHittable(client, defenderEntity))
				{
					await ApplyDamage(client, targetHandle, (int)damage, $"melee from 0x{instance:X8}",
						() => SendHitNumber(client, targetHandle, instance, damage, school), fatality: false, hitInAck: true);

					// The procs the player's running buffs hang off a weapon hit (Blood Rage, Reaver Stance).
					if (_procs != null)
						await _procs.OnWeaponHit(client, targetHandle);

					if (onLanded != null)
						await onLanded();
				}

				// Cleave: the swing also hits the hostile NPCs in front of the attacker, for their reduced share.
				await ApplySplash(client, instance, splash);
			});

			// No EnergyIIR follows: it carries the sprint pool, not stamina (EnergyCodec), and no retail hit carries one
			// after a hit.
			return new MeleeLanding(true, swingArc);
		}

		/// <summary>
		///     Runs a melee swing's hit when the swing connects: the request's own <c>activation_time</c> after its ack.
		/// </summary>
		/// <remarks>
		///     <para>
		///         Retail acks a swing at once and sends the hit's <c>DamageResultIIR</c>, and a kill's death records with it,
		///         when the swing connects. The request states that moment in centiseconds (CommandMessage field 12), as a
		///         bow shot's does: over 6,939 armed and unarmed hits in four captures (1-10, 13-15 and 15-17 barbarian,
		///         1-12 ranger) the median delay is 1.0 times it - 0.52 s on 52, 0.64 s on 64, 1.12 s on 112.
		///     </para>
		///     <para>
		///         The client applies the ack's damage itself, and skips a <c>DamageResultIIR</c> whose attacker it can see (FUN_0148bf20).
		///         A death sent with the ack therefore reaches it ahead of the killing hit, whose number then never shows
		///         [V0: inferred, not traced in the client].
		///     </para>
		///     <para>
		///         On the attacker's zone loop, and not at all once they have left the world or their client's early report
		///         has aborted the swing (<see cref="SendComboReportAnswer" />).
		///     </para>
		/// </remarks>
		private void LandAtImpact(INetworkClient client, uint commandId, byte[] rawPayload, Func<Task> land)
		{
			client.Session.PendingHits[commandId] = land;
			var args = BehaviorControlCenterCodec.Parse(rawPayload.AsSpan(sizeof(uint))).Args.FromProtobuf<CommandMessage>();
			Task.RunAfter(MeleeImpactDelay(args.ActivationTime), () => _sim.RunInZoneOf(client, () => LandPendingHit(client, commandId)), _logger);
		}

		/// <summary>How long after its ack a melee swing connects, from the request's activation_time in centiseconds.</summary>
		/// <remarks>
		///     The value is the client's own, so it is capped: no captured swing states more than 1.7 s. A request that
		///     states none takes <see cref="DefaultSwingCentiseconds" />.
		/// </remarks>
		internal static TimeSpan MeleeImpactDelay(uint activationCentiseconds)
		{
			return TimeSpan.FromMilliseconds(10 * Math.Min(activationCentiseconds == 0 ? DefaultSwingCentiseconds : activationCentiseconds, MaxSwingCentiseconds));
		}

		// The commonest captured swing length, and a ceiling above the longest one (170).
		private const uint DefaultSwingCentiseconds = 52;
		private const uint MaxSwingCentiseconds = 300;

		// Whether a swing's victim can still take the hit when the swing connects: something else may have killed it, or
		// it (or the attacker) may have left the zone, since the ack.
		private bool StillHittable(INetworkClient client, WorldEntity? victim)
		{
			return victim is { IsDead: false } && _sim.PlayerWorldEntity(client) is { } attacker
				&& _sim.World.ZoneForEntity(attacker).TryGet(victim.Handle, out var present) && ReferenceEquals(present, victim);
		}

		/// <summary>
		///     Decides whether this swing executes its victim and, when it does, opens the execution on the killer's
		///     screen: the <see cref="FatalityService.ExecutionBuff" /> and a cleared selection, which retail sends ahead
		///     of the finisher's ack in the same frame (1-10 barbarian fr6544, 13-15 barbarian fr14388). Returns the
		///     finisher for the ack and the spot the corpse will lie at, or null for an ordinary swing.
		/// </summary>
		/// <remarks>
		///     Only a combo finisher that will kill an NPC qualifies: all 41 melee fatalities in the three local barbarian
		///     captures are on a finisher (the ack carries <c>combo_attack_num</c>), and every one is the victim's last
		///     swing. A plain swing that kills never is one, so the melee kill path does not roll the old burst-only
		///     fatality either (<see cref="ApplyNpcDamage" />'s <c>fatality</c>).
		///     <para>
		///         An execution needs the killer's world entity, because the corpse lies at the killer's position at the
		///         ack (<see cref="ScheduleFatalityKill" />). A killer without one gets an ordinary kill rather than an
		///         execution posed at a stand-in spot.
		///     </para>
		/// </remarks>
		/// <param name="damage">The finisher's whole damage: the swing's and its combo spell's.</param>
		private async Task<MeleeExecution?> AnnounceFatality(INetworkClient client, ComboSwing? combo, WorldEntity? killer, WorldEntity? victim, uint damage)
		{
			if (combo is not { IsFinisher: true } || _fatality == null)
				return null;

			if (victim is not { IsPlayer: false, BeingExecuted: false, Vitals: { IsDead: false } vitals } || vitals.Health > damage)
				return null;

			var character = client.Session.Character;
			var (mainHand, offHand) = await _stats.GetEquippedWeaponCategories(character.Id);
			if (await _fatality.ChooseMelee(character.Level, character.Sex, mainHand, offHand, Random.Shared) is not { } pick)
				return null;

			if (killer == null)
			{
				_logger.LogWarning("Fatality dropped: '{Killer}' has no world entity to pose {Victim} 0x{Handle:X8} at; the kill lands as an ordinary one.",
					character.Name, victim.Name, victim.Handle);
				return null;
			}

			victim.BeingExecuted = true;
			await _fatality.AnnounceExecution(client);
			client.Session.SelectedTargetHandle = null;
			await SendWorldPacket(client, LookAtCodec.Build(LookAts.Select(character.Id, 0)));

			// The victim is pinned to its executioner for the finisher's length, ahead of the ack as in retail's frame
			// (buff, deselect, this, ack). Broadcast: everyone watching sees the pair line up.
			await _outbound.BroadcastEntityRecords(victim,
				MoveTaskCodec.Build(new MoveTaskIIR(victim.Handle, victim.Position, MoveTaskNodes.ExecutionAttach(character.Id, pick.Seconds))));

			_logger.LogInformation("Fatality: '{Killer}' executes {Victim} 0x{Handle:X8} with finisher {Index} of group {Group}.", character.Name, victim.Name, victim.Handle,
				pick.Index, pick.GroupId);

			return new MeleeExecution(pick, killer.Position);
		}

		/// <summary>
		///     An execution announced in a finisher's ack: the finisher it plays and the killer's position at the ack,
		///     where the victim's corpse is laid.
		/// </summary>
		private readonly record struct MeleeExecution(FatalityGroups.Pick Pick, Vector3 Spot);

		/// <summary>
		///     Lands an execution's killing blow once the animation has played: the victim's damage number, the fatality
		///     burst and its death, in retail's order (the two Fatality buffs ahead of the killing DamageResult, 1-10
		///     barbarian fr6561).
		/// </summary>
		/// <remarks>
		///     The blow always kills: the victim was lethal when the ack was sent, and <see cref="WorldEntity.BeingExecuted" />
		///     kept everything else off it since. Run on the victim's zone rather than the killer's, so a killer who
		///     disconnects mid-execution still releases the victim (alive) instead of leaving it frozen.
		/// </remarks>
		/// <param name="executionSpot">
		///     The killer's position at the ack. The corpse lies where the executioner stood when the execution began:
		///     across the 37 captured executions retail's death pose sits at distance 0.00 from the killer's position at
		///     the ack on 33, even where the killer had shuffled 0.2-0.4 units by the kill.
		/// </param>
		private void ScheduleFatalityKill(INetworkClient client, WorldEntity victim, uint damage, DamageSchool school, Vector3 executionSpot)
		{
			Task.RunAfter(FatalityService.MeleeKillDelay, () => _sim.RunInZoneOf(victim, async () =>
			{
				if (!victim.BeingExecuted)
					return;

				if (client.IsStopped || victim.Vitals is not { IsDead: false } vitals)
				{
					victim.BeingExecuted = false;
					return;
				}

				var instance = client.Session.Character.Id;
				var blow = Math.Max(damage, vitals.Health);
				victim.BeingExecuted = false;

				// The execution put the victim on the executioner's attractor, so its corpse lies at the executioner's
				// spot, not the victim's own (see executionSpot).
				victim.Position = executionSpot;

				await ApplyNpcDamage(client, victim.Handle, (int)blow, $"fatality from 0x{instance:X8}",
					() => SendDamageNumber(client, victim.Handle, instance, damage, school), fatality: true);
			}), _logger);
		}

		// A spell crit rolls in hundredths of a percent, not whole percents like a swing: the modal per-spell chance
		// is 2.50%, which a 0..99 roll cannot express.
		private const int SpellCritRollScale = 10000;

		/// <summary>
		///     The unarmed swing (behaviour 0x11, empty main hand; behavior TypeIds 1089xx, ability id in the tail). An
		///     air swing - no target, out of reach, or a request naming no direction ability - is answered with the plain
		///     echo-ack and nothing more (combat capture 2026-06-12). A landed swing is answered with the same hit ack an armed swing gets, under the unarmed
		///     behaviour id: the result block naming the victim, with the request's direction ability echoed in middle
		///     word 5 (1-5 ranger fr6947 -> fr6949, Overhead 769099 and result type 0xCB).
		/// </summary>
		/// <remarks>
		///     The damage is the measured rose-neutral punch (<see cref="CombatResolver.ResolveUnarmedDamage" />), met by
		///     the defender's shield rose against the swing's arc as an armed swing's is: retail's punches step through the
		///     same x1.2 / x1.0 / x0.67 / x0.34 table. A punch hits its target alone: of 703 landed retail punches none
		///     lists a second victim (multiclass_login_unarmed-punches_level1-80), where the same corpus's armed swings
		///     list one on 31% of swings. A completion report the client sends after the ack is answered by
		///     <see cref="SendComboReportAnswer" />, which re-sends this ack's tail.
		/// </remarks>
		public async Task SendUnarmedAttackResponse(INetworkClient client, byte[] rawPayload, uint mode, uint targetHandle)
		{
			if (rawPayload.Length < 26)
				return;

			var requestTimestamp = Stopwatch.GetTimestamp();
			var instance = client.Session.Character.Id;
			var phase = CommandNumber(client, rawPayload);

			// An unarmed swing reaches no further than an armed one; out of reach it is indistinguishable from an air
			// swing.
			targetHandle = await SwingTarget(client, targetHandle);
			var hasEnemyTarget = targetHandle != 0 && targetHandle != instance;
			var breakable = hasEnemyTarget ? _destructibles.Resolve(client, targetHandle) : null;
			var abilityId = BehaviorTailScan.AbilityId(BehaviorControlCenterCodec.Parse(rawPayload.AsSpan(sizeof(uint))).Tail);
			if (breakable != null)
			{
				// No capture holds an unarmed swing at a destructible, so it keeps the echo-ack and hits the object.
				await SendMeleeAck(client, mode, requestTimestamp, BehaviorAcks.EchoAck(rawPayload, instance, phase));
				if (_destructibles.CanHit(client, breakable))
				{
					var objectDamage = DestructibleService.WireDamage((uint)CombatResolver.ResolveUnarmedDamage(client.Session.Character.Level));
					LandAtImpact(client, mode, rawPayload, () => breakable.IsBroken ? Task.CompletedTask : _destructibles.Hit(client, breakable, objectDamage));
				}

				return;
			}

			if (!hasEnemyTarget || !WithinMeleeReach(client, targetHandle))
			{
				await SendMeleeAck(client, mode, requestTimestamp, BehaviorAcks.EchoAck(rawPayload, instance, phase));
				return;
			}

			// The swing's direction is the ability the request names. Every captured unarmed request names one (744:
			// Overhead 308, Upper Left 238, Upper Right 198), so one that names none has no captured hit form to answer
			// with: it gets the captured air-swing reply, which keeps the client's command queue moving.
			if (CombatShieldRose.DirectionFor(abilityId) is not { } direction)
			{
				_logger.LogWarning("Unarmed swing names no direction ability (ability {AbilityId}); answered as an air swing.", abilityId);
				await SendMeleeAck(client, mode, requestTimestamp, BehaviorAcks.EchoAck(rawPayload, instance, phase));
				return;
			}

			var attackerEntity = _sim.PlayerWorldEntity(client);
			WorldEntity? defenderEntity = null;
			if (attackerEntity != null && _sim.World.ZoneForEntity(attackerEntity).TryGet(targetHandle, out var defender))
				defenderEntity = defender;

			var damage = Taken(defenderEntity, CombatShieldRose.ApplyArcMitigation((uint)CombatResolver.ResolveUnarmedDamage(client.Session.Character.Level),
				defenderEntity?.ShieldDistribution ?? 0, CombatShieldRose.ArcOf(direction), defenderEntity?.IsPlayer == true), out var absorbed);

			await SendMeleeAck(client, mode, requestTimestamp, BehaviorAcks.HitResultAck(rawPayload, instance, phase, targetHandle, damage * VitalsWireScale, direction,
				behavior: BehaviorId.CombatUnarmed, directionAbility: abilityId, absorbed: absorbed * VitalsWireScale));

			LandAtImpact(client, mode, rawPayload, async () =>
			{
				if (StillHittable(client, defenderEntity))
					await SendSwingDamage(client, instance, targetHandle, damage);
			});
		}

		/// <summary>
		///     A player's bow or crossbow shot (Combat:Ranged, behaviour 0x10): the begin record at once, then, when the
		///     shot's activation time has run, the complete, the damage number and the damage itself.
		/// </summary>
		/// <remarks>
		///     <para>
		///         The client holds the draw until the complete arrives, so every shot gets both records - a refused one
		///         (no target, out of range, dead) with an empty result list, as retail's air shot has (1-5 ranger
		///         fr18830/fr18840). Answered with a bare echo, the ranger stays frozen mid-draw.
		///     </para>
		///     <para>
		///         The complete waits the request's own activation_time (centiseconds): retail's lands 0.79 s after a plain
		///         shot that states 81 and 1.32 s after a combo shot that states 135, and its DamageResult follows it
		///         (fr18733 -> fr18737). Retail's ranged DamageResult states school 2, Piercing, on every captured shot.
		///     </para>
		///     <para>
		///         The damage is the ranged model's, not a swing's: the weapon, Dexterity and Combat Rating
		///         (<see cref="CombatResolver.ResolveRangedDamage" />), then the crit and the defender's shield rose
		///         together (<see cref="CombatResolver.LandedRangedDamage" />).
		///     </para>
		/// </remarks>
		/// <param name="activationCentiseconds">The request's activation_time; zero takes <see cref="DefaultShotCentiseconds" />.</param>
		/// <param name="onLanded">Runs after a landed shot's damage, with the victim's handle: a combo finisher's spell.</param>
		/// <returns>Whether the shot will land, unless the client's report aborts it first (<see cref="SendComboReportAnswer" />).</returns>
		public async Task<bool> SendRangedAttackResponse(INetworkClient client, byte[] rawPayload, uint targetHandle, uint activationCentiseconds, ComboSwing? combo = null,
			int finisherDamage = 0, Func<uint, Task>? onLanded = null)
		{
			if (rawPayload.Length < 26)
				return false;

			var requestTimestamp = Stopwatch.GetTimestamp();
			var instance = client.Session.Character.Id;
			var phase = CommandNumber(client, rawPayload);
			var request = BehaviorControlCenterCodec.Parse(rawPayload.AsSpan(sizeof(uint)));
			var commandId = request.Args.FromProtobuf<CommandMessage>().CommandqueueClientId;
			var abilityId = BehaviorTailScan.AbilityId(request.Tail);
			var direction = CombatShieldRose.SwingDirectionOf(abilityId, combo);
			var isCombo = combo != null;
			var activation = activationCentiseconds == 0 ? DefaultShotCentiseconds : activationCentiseconds;

			targetHandle = await SwingTarget(client, targetHandle);
			var attackerEntity = _sim.PlayerWorldEntity(client);
			WorldEntity? defenderEntity = null;
			if (attackerEntity != null && targetHandle != 0 && targetHandle != instance && _sim.World.ZoneForEntity(attackerEntity).TryGet(targetHandle, out var defender))
				defenderEntity = defender;

			if (_destructibles?.Resolve(client, targetHandle) is { } breakable && _destructibles.CanHit(client, breakable, RangedReach))
			{
				await ShootObject(client, rawPayload, breakable, phase, commandId, requestTimestamp, activation, direction, isCombo, finisherDamage);
				return false; // nothing of a combo's lasts on an object
			}

			if (attackerEntity == null || defenderEntity is not { IsDead: false } || Vector3.Distance(attackerEntity.Position, defenderEntity.Position) > RangedReach)
			{
				_logger.LogInformation("Combat: {Player}'s shot at 0x{Target:X8} does not land ({Reason}).", client.Session.Character.Name, targetHandle,
					defenderEntity == null ? "no target in the zone" : defenderEntity.IsDead ? "target is dead" : "out of range");
				await BeginShot(client, commandId, phase, requestTimestamp, activation,
					BehaviorAcks.RangedHitAck(rawPayload, instance, phase, BehaviorAnimations.RangedBeginSeq, 0, 0, direction, isCombo),
					() => SendShotRecord(client, BehaviorAcks.RangedHitAck(rawPayload, instance, phase, BehaviorAnimations.RangedCompleteSeq, 0, 0, direction, isCombo)));
				return false;
			}

			attackerEntity.LastCombatAt = DateTimeOffset.UtcNow; // attacking -> in combat (halts HP/mana regen)
			var weapon = await _stats.GetEquippedWeaponDamage(instance);
			var neutral = CombatResolver.ResolveRangedDamage(weapon?.Min, weapon?.Max, client.Session.Character.Level, Random.Shared.Next(101),
				attackerEntity.AttributeScore(CharacterStatId.Dexterity), attackerEntity.CombatRating, defenderEntity.Level);
			var critBonus = CombatResolver.IsRangedCriticalHit(attackerEntity.CriticalRating, Random.Shared.Next(10_000))
				? CombatResolver.RangedCritBonus(attackerEntity.CriticalDamageRating)
				: 0;
			var damage = Taken(defenderEntity, CombatResolver.LandedRangedDamage(neutral, critBonus, finisherDamage, defenderEntity.ShieldDistribution, CombatShieldRose.ArcOf(direction),
				defenderEntity.IsPlayer), out var absorbed);

			await BeginShot(client, commandId, phase, requestTimestamp, activation,
				BehaviorAcks.RangedHitAck(rawPayload, instance, phase, BehaviorAnimations.RangedBeginSeq, targetHandle, damage * VitalsWireScale, direction, isCombo,
					absorbed: absorbed * VitalsWireScale), async () =>
			{
				await SendShotRecord(client, BehaviorAcks.RangedHitAck(rawPayload, instance, phase, BehaviorAnimations.RangedCompleteSeq,
					targetHandle, damage * VitalsWireScale, direction, isCombo, isCombo ? (uint)Random.Shared.Next() : null, absorbed: absorbed * VitalsWireScale));
				if (!defenderEntity.Shielded)
					await SendDamageNumber(client, targetHandle, instance, damage, DamageSchool.Piercing);
				await ApplyDamage(client, targetHandle, (int)damage, $"shot from 0x{instance:X8}", fatality: false, hitInAck: true);
				if (onLanded != null)
					await onLanded(targetHandle);
			});
			return true;
		}

		/// <summary>A shot at a breakable object: the pair of records naming it, then the hit on it as the second goes out.</summary>
		private async Task ShootObject(INetworkClient client, byte[] rawPayload, LiveWorldObject obj, uint phase, uint commandId, long requestTimestamp, uint activation,
			SwingDirection direction, bool isCombo, int finisherDamage)
		{
			var instance = client.Session.Character.Id;
			var attacker = _sim.PlayerWorldEntity(client)!;
			attacker.LastCombatAt = DateTimeOffset.UtcNow;
			var weapon = await _stats.GetEquippedWeaponDamage(instance);
			var level = client.Session.Character.Level;
			var damage = DestructibleService.WireDamage((uint)Math.Max(0, finisherDamage + (int)CombatResolver.ResolveRangedDamage(weapon?.Min, weapon?.Max, level, Random.Shared.Next(101),
				attacker.AttributeScore(CharacterStatId.Dexterity), attacker.CombatRating, 0)));

			await BeginShot(client, commandId, phase, requestTimestamp, activation, Record(BehaviorAnimations.RangedBeginSeq), async () =>
			{
				await SendShotRecord(client, Record(BehaviorAnimations.RangedCompleteSeq, isCombo ? (uint)Random.Shared.Next() : null));
				if (!obj.IsBroken)
					await _destructibles.Hit(client, obj, damage);
			});

			BehaviorControlCenterIIR Record(ushort seq, uint? animRandom = null)
			{
				return BehaviorAcks.RangedHitAck(rawPayload, instance, phase, seq, obj.Handle, damage, direction, isCombo, animRandom, destructible: true);
			}
		}

		/// <summary>
		///     A spell landing on a breakable object: its hit and nothing else, as no effect is put on one.
		/// </summary>
		/// <returns>Whether the target is one, in reach or not.</returns>
		public async Task<bool> StrikeObject(INetworkClient client, uint casterHandle, uint targetHandle, uint spellId, SpellModifiers? modifiers = null)
		{
			if (_destructibles?.Resolve(client, targetHandle) is not { } obj)
				return false;

			var spell = await _catalog.GetSpell(spellId);
			if (!_destructibles.CanHit(client, obj, Math.Max(RangedReach, spell?.Range ?? 0)))
				return true;

			var damage = DestructibleService.WireDamage((uint)await RollOffensiveSpellDamage(client, spellId, 0, modifiers));
			if (damage > 0)
				await _destructibles.Hit(client, obj, damage, StatDamageCodec.Build(StatDamages.OnObject(targetHandle, damage, (DamageSchool)SpellDamageStatId, casterHandle)));
			return true;
		}

		/// <summary>
		///     Sends a shot's begin and lands the shot once its <c>activation_time</c> has run, unless the client's report
		///     aborts it first. Remembers what that report is answered from, as <see cref="SendMeleeAck" /> does for a swing
		///     (<see cref="SendComboReportAnswer" />): the command id and number, the begin's tail, when the request arrived
		///     and the activation time.
		/// </summary>
		/// <param name="land">Sends the complete and deals the shot's damage.</param>
		private async Task BeginShot(INetworkClient client, uint commandId, uint commandNumber, long requestTimestamp, uint activationCentiseconds,
			BehaviorControlCenterIIR begin, Func<Task> land)
		{
			var session = client.Session;
			session.PendingHits[commandId] = land;
			session.LastShotCommandNumber = commandNumber;
			session.LastMeleeAckCommandId = commandId;
			session.LastMeleeAckTail = begin.Tail;
			session.LastMeleeRequestTimestamp = requestTimestamp;
			session.LastMeleeActivationCentiseconds = activationCentiseconds;
			session.LastMeleeRechargeCentiseconds = begin.Args.FromProtobuf<CommandMessage>().RechargeTime;
			await SendShotRecord(client, begin);
			Task.RunAfter(TimeSpan.FromMilliseconds(10 * activationCentiseconds), () => _sim.RunInZoneOf(client, () => LandPendingHit(client, commandId)), _logger);
		}

		/// <summary>Lands a shot or swing that is still due; nothing when it has landed or was aborted.</summary>
		private static Task LandPendingHit(INetworkClient client, uint commandId)
		{
			return client.Session.PendingHits.Remove(commandId, out var land)
				? land()
				: Task.CompletedTask;
		}

		/// <summary>
		///     Sends one record of a shot to the shooter and to every player who can see them. Viewers need both records
		///     as much as the shooter does: given the begin alone, their client holds the shooter mid-draw.
		/// </summary>
		/// <remarks>
		///     Retail sends a bystander the shooter's own records, begin and complete, result block and all: the dumps
		///     carry 5,254 begins and 5,125 completes of Combat:Ranged whose actor is another player than the one
		///     capturing (Captchabarb fr63739 -> fr63749 among them), shaped like the shooter's own.
		/// </remarks>
		private async Task SendShotRecord(INetworkClient client, BehaviorControlCenterIIR record)
		{
			var body = BehaviorControlCenterCodec.Build(record);
			await SendWorldPacket(client, body);
			await _outbound.BroadcastBehaviorToViewers(client, body);
		}

		/// <summary>
		///     How far a shot reaches: the bow's AttackRange, 2000 (x100) on every bow in the item table; crossbows state
		///     1800. The client checks its own weapon's range before it sends a shot, so this only bounds a request the
		///     client should not have sent.
		/// </summary>
		private const float RangedReach = 20f;

		/// <summary>A plain bow shot's activation_time, for a request that states none: 81 on all 18 captured plain shots.</summary>
		private const uint DefaultShotCentiseconds = 81;

		/// <summary>
		///     Spends the caster's mana for a cast and pushes the caster's own StatUpdate so the mana bar drops - the
		///     spell/mana analogue of the melee swing's stamina cost. Mana rides the vitals stat block. The cost is the spell's own RDB percentage of the pool.
		///     No-op if the player has no mana pool, or if the spell costs nothing.
		/// </summary>
		public async Task SpendCasterMana(INetworkClient client, uint spellId, SpellModifiers? modifiers = null)
		{
			var player = _sim.GetOrAddPlayerVitals(client);
			if (player.MaxMana == 0)
				return;

			var spell = await _catalog.GetSpell(spellId);

			// A trained feat or a live buff can make the spell cheaper - "Mana Cost" is the stat these records aim at
			// most (217 of its 228 shipped rows are relative, 11 absolute). `ManaCost` stores the property-run field
			// verbatim, so an absolute modifier on it needs no conversion. Applied to the raw cost before the
			// percent-of-pool resolve, so a spell whose cost is itself a percentage is scaled rather than
			// double-converted.
			var raw = (ushort)(modifiers ?? SpellModifiers.None).Apply(spell?.ManaCost ?? 0, CharacterStatId.ManaCost);
			var cost = CombatResolver.ResolveSpellManaCost(raw, player.MaxMana, spell?.ManaCostIsPercent ?? false);
			if (cost == 0)
				return;

			player.ApplyManaDelta(-(int)cost);
			await SendStatUpdate(client, player.ToCurrentsBlock(), client.Session.Character.Id); // a cast moves a pool: currents-only form
		}

		/// <summary>
		///     Spends the stamina a completed melee combo costs and pushes the player's own vitals so the bar drops - the
		///     combo twin of <see cref="SpendCasterMana" />. The cost comes from ComboService (the client's own formula);
		///     this half is only the deduction plus the push, which is why it takes a number rather than a combo. No-op
		///     for a free combo or a player with no stamina pool.
		/// </summary>
		public async Task SpendComboStamina(INetworkClient client, uint cost)
		{
			if (cost == 0)
				return;

			var player = _sim.GetOrAddPlayerVitals(client);
			if (player.MaxStamina == 0)
				return;

			player.Stamina = cost >= player.Stamina ? 0 : player.Stamina - cost;
			await SendStatUpdate(client, player.ToCurrentsBlock(), client.Session.Character.Id);
		}

		/// <summary>
		///     Applies the damage half of one of a spell's area effects - "apply spell X to up to N entities within R
		///     metres of the caster". Only hostile, living NPCs are hit; friendly and neutral bystanders are spared, the
		///     same rule melee splash follows.
		/// </summary>
		/// <remarks>
		///     <para>
		///         The two shapes share this entirely and differ only in who calls it: an instant area
		///         (<c>SpellAreaEffect.PeriodCentiseconds == 0</c>) is applied once, by the cast path; an aura
		///         (period > 0) is applied by the world tick, every period, for as long as the buff that owns it is up
		///         (`Gangrenous Stench` is a 25 s self-buff whose aura hits a 7 m radius every 4 s).
		///     </para>
		///     <para>
		///         The damage is the effect spell's, not the castable's: 221070 is the thing you press (cast time, mana,
		///         recast) and 221069 is the thing that lands. Resolving the castable here would apply the wrong
		///         record's numbers - and for a pure carrier like `Life Leech`, no numbers at all.
		///     </para>
		///     <para>
		///         Centred on the source rather than a reticle, which is what "Hostile Self Centered Area Spell" means
		///         in the client's own targeting-mode line; a ground-targeted blast is <see cref="ResolveGroundAoe" />
		///         and keeps its reticle.
		///     </para>
		///     <para>
		///         Landing the effect itself on each victim - the icon, the DoT, its own areas - is
		///         <c>WorldSimulation.ApplyAreaEffect</c>, which is why this answers who was hit rather than how many.
		///         That split keeps the buff registry with the world model, which owns it.
		///     </para>
		/// </remarks>
		public async Task<IReadOnlyList<uint>> ApplySpellArea(INetworkClient client, uint sourceHandle, uint effectSpellId, float radius, uint maxTargets, float? coneHalfAngleDegrees = null)
		{
			var player = _sim.PlayerWorldEntity(client);
			if (player == null || radius <= 0)
				return [];

			var casterLevel = client.Session.Character.Level;
			var damage = CombatResolver.ResolveSpellDamage(effectSpellId, casterLevel, player.MagicDamageFor(effectSpellId), player.SpellBoost(effectSpellId),
				await SpellStatedHit(effectSpellId, casterLevel, Random.Shared.Next(101)));

			// The area radiates from whoever holds it, and that is not always the player: a chained effect re-emits an
			// area from the infected mob (Gangrenous Stench's 221069 spreads 221068 to everything within 4 m of the mob
			// it is ticking on), and centring that on the caster would spray it from the wrong point.
			//
			// A source that does not resolve in the player's own zone reaches nobody rather than falling back to the
			// player: an emitter in another instance is not a reason to blast the area out of the player instead. The
			// player themselves is the one exception, since a caster is not always in the zone's entity table.
			var zone = _sim.World.ZoneForEntity(player);
			var source = zone.TryGet(sourceHandle, out var holder)
				? holder
				: sourceHandle == player.Handle
					? player
					: null;

			if (source == null)
				return [];

			// The cap the client renders as "up to N targets" (SpellAreaEffect.MaxTargets). 0 = the element stated
			// none, so everything in range is hit - not "nothing", which is what treating 0 as the cap would mean.
			// Same gate as melee splash and the ground blast: `Hostile`, not merely "not friendly", or an aura sweeps
			// up neutral bystanders (yellow-name civilians) that a sword swing beside them would spare.
			//
			// A cone (`ConeFormula`) is the same circle cut to the arc in front of the source, read off its facing at
			// this moment, so a channelled cone follows the caster as they turn.
			//
			// A player in the area is a victim when the caster may fight them - the same `MayFight` rule a targeted hit
			// meets (a PvP zone, a minigame opponent, never a groupmate), so Waves of Flame burns an enemy player in
			// the cone and spares everyone else. The caster is never their own victim, even when the area radiates from
			// a mob they infected.
			var facing = CombatTargeting.Facing(source);
			var victims = new List<uint>();
			foreach (var e in zone.EntitiesInRange(source.Position, radius, sourceHandle))
			{
				if (maxTargets > 0 && victims.Count >= maxTargets)
					break;

				if (e.IsDead || e.Handle == player.Handle)
					continue;

				if (coneHalfAngleDegrees is { } half && !CombatTargeting.IsInFrontOf(source.Position, facing, e.Position, half))
					continue;

				if (e.IsPlayer ? !await MayFight(client, e) : !e.Hostile)
					continue;

				victims.Add(e.Handle);
			}

			// The number rides the damage funnel's onDamaged, as a targeted cast's does, so it lands ahead of the vitals
			// and death records. Sent after them, the client is told a corpse took damage after its death pose, and the
			// victim stood at 0 health with its hostility gone. It names the player as the caster even when the area
			// radiates from an infected mob: the player is who the kill is credited to, and a StatDamage naming another
			// NPC as the source is a mob-on-mob hit as far as the client is concerned.
			foreach (var handle in victims)
				await ApplySpellDamage(client, handle, player.Handle, damage, effectSpellId, $"area effect {effectSpellId} from 0x{sourceHandle:X8}");

			return victims;
		}

		/// <summary>
		///     <c>/inflict &lt;damage&gt;</c>, retail's own direct-damage lever ("inflicts damage of the specified damage
		///     type on your target"). Routed through the same <see cref="ApplyDamage" /> a cast or a DoT uses, so a GM
		///     blow that finishes the mob runs the whole kill lifecycle - XP, corpse and loot, kill-quest credit - rather
		///     than leaving a 0 hp entity standing. Works on a player target too, via the player branch.
		/// </summary>
		public async Task ApplyGmDamage(INetworkClient client, uint targetHandle, int damage, uint casterHandle)
		{
			if (damage <= 0)
				return;

			await ApplyDamage(client, targetHandle, damage, $"GM /inflict from 0x{casterHandle:X8}",
				() => SendDamageNumber(client, targetHandle, casterHandle, (uint)damage));
		}

		/// <summary>
		///     A pet's swing landing on the mob it is assisting its owner against. It runs the owner's damage funnel, so a
		///     pet's killing blow pays the owner the experience, corpse and kill credit, and the floating number comes
		///     from the pet. A pet's kill is never a fatality: retail's 1,908 kills by someone else's blow, mostly pets,
		///     carry 7 (<see cref="FatalityService.SpellChancePercent" />).
		/// </summary>
		public async Task ApplyPetHit(INetworkClient owner, uint targetHandle, uint petHandle, int damage)
		{
			if (damage <= 0)
				return;

			await ApplyDamage(owner, targetHandle, damage, $"pet 0x{petHandle:X8}", () => SendDamageNumber(owner, targetHandle, petHandle, (uint)damage), fatality: false,
				petHandle: petHandle);
		}

		/// <summary>
		///     One DoT tick against a non-player entity - the bleed a player's debuff leaves on a mob. Runs through the
		///     same damage funnel a cast does, so a tick that finishes the mob runs the whole kill lifecycle (XP,
		///     corpse/loot, kill-quest credit) and credits the player who applied the debuff.
		/// </summary>
		/// <remarks>
		///     A positive delta (a heal-over-time) is a no-op here: NPC pools have no heal path, and re-using the damage
		///     one with a flipped sign would resurrect a corpse mid-lifecycle.
		/// </remarks>
		public async Task ApplyNpcDotTick(INetworkClient client, uint npcHandle, uint casterHandle, int delta, uint spellId)
		{
			if (delta >= 0)
				return;

			await ApplySpellDamage(client, npcHandle, casterHandle, -delta, spellId, $"DoT from spell {spellId} (0x{casterHandle:X8})");
		}

		private async Task<int> ApplyAoeTick(INetworkClient client, uint casterHandle, Vector3 target, uint spellId, int tickDamage)
		{
			var player = _sim.PlayerWorldEntity(client);
			if (player == null)
				return 0;

			// Per-spell where the client states one (Spell.AreaRadius); GroundAoeRadiusUnits otherwise.
			var spell = await _catalog.GetSpell(spellId);
			var radius = spell?.AreaRadius > 0
				? spell.AreaRadius
				: GroundAoeRadiusUnits;

			// The same gate melee splash uses (CombatTargeting.CleaveTargets) - "vendors standing nearby must never
			// take splash" applies no less to a blast than to a sword. `Hostile` rather than "not friendly": neutral
			// (disposition 2) covers 386 templates, 279 of them yellow-name civilians, and a blast dropped in a town
			// centre must spare them as a swing does. `IsDead` keeps corpses from taking ticks. A player is a victim
			// when the caster may fight them, as in ApplySpellArea.
			var victims = new List<uint>();
			foreach (var e in _sim.World.ZoneForEntity(player).EntitiesInRange(target, radius, casterHandle))
			{
				if (e.IsDead || e.Handle == player.Handle)
					continue;

				if (e.IsPlayer ? await MayFight(client, e) : e.Hostile)
					victims.Add(e.Handle);
			}

			// The number goes through onDamaged so it precedes the death records (see ApplySpellArea).
			foreach (var handle in victims)
				await ApplySpellDamage(client, handle, casterHandle, tickDamage, spellId, $"AoE spell {spellId} from 0x{casterHandle:X8} at {target}");

			return victims.Count;
		}

		/// <summary>
		///     The handle a swing lands on. A swing at a destructible may or may not name it in its args: the 18-20
		///     barbarian's swings at a hut name <c>0000C879 000044E2</c> (fr101559, fr101590), while the 15-17
		///     barbarian's swings at the Mausoleum wall carry no <c>SpellTarget</c> (fr91605 select, fr91607 swing) yet
		///     lock and break it, the client naming the object only in the <c>LookAtIIR</c> that selects it. So a swing
		///     with no target falls back to the selection - but only when the selection is a breakable object, since an
		///     empty target at an NPC is the air swing it looks like.
		///     <para>
		///         A player the attacker may not fight (<see cref="ApplyDamage" />'s PvP rule) is no target at all. The
		///         client applies a hit's result block itself, so a reply naming that player would empty their bar on every
		///         screen while the server, which refuses the damage, keeps them at full health: they never die and never
		///         regenerate, because by the server's count nothing was lost. As no target the swing is an air swing.
		///     </para>
		/// </summary>
		private async ValueTask<uint> SwingTarget(INetworkClient client, uint targetHandle)
		{
			var target = targetHandle == 0 && client.Session.SelectedTargetHandle is { } selected and not 0 && _destructibles.Resolve(client, selected) != null
				? selected
				: targetHandle;

			if (PlayerTarget(client, target) is { } victim && !await MayFight(client, victim))
			{
				_logger.LogInformation("Combat: {Player}'s attack on player '{Victim}' is an air swing - PvP is not allowed here.",
					client.Session.Character.Name, victim.Name);
				return 0;
			}

			return target;
		}

		/// <summary>
		///     Whether the player behind <paramref name="client" /> may fight <paramref name="victim" />: as opponents of
		///     one started minigame match, or in the open world of a PvP realm where <see cref="PvpZoneRules" /> allows it,
		///     when the two are not in one group.
		/// </summary>
		/// <remarks>
		///     Groupmates never fight in the open world. In the Bear Shaman's White Sands capture the two players were
		///     grouped on entry and fought only after one left the group (<c>LeaveTeam</c>, then <c>RemoveFromGroupIIR</c>
		///     for both, then the first attack nine seconds later).
		/// </remarks>
		private async ValueTask<bool> MayFight(INetworkClient client, WorldEntity victim)
		{
			var attackerId = client.Session.Character.Id;
			if (_csPlayerAgent.ArePvpMatchOpponents(attackerId, victim.Handle))
				return true;

			if (_csPlayerAgent.TeamIdOf(attackerId) is { } team && _csPlayerAgent.TeamIdOf(victim.Handle) == team)
				return false;

			return _pvpZones != null && _sim.PlayerWorldEntity(client) is { } attacker && await _pvpZones.AllowsOpenWorldFight(attacker, victim);
		}

		/// <summary>
		///     Whether the swing can reach its named target: within reach, and inside the swing's frontal arc unless in
		///     contact. The target handle is the client's and nothing else bounds it, so both are checked here.
		/// </summary>
		/// <remarks>
		///     <para>
		///         Melee is the only range the server has to own. The client checks a spell's range itself and never
		///         sends an out-of-range cast (confirmed in-client: spells are checked client side, melee is always
		///         sent), so a server-side spell gate would guard a door the client already holds shut.
		///     </para>
		///     <para>
		///         An out-of-reach or out-of-arc swing is answered as an air swing - the same plain echo-ack a swing
		///         with no target gets - rather than dropped: that shape is captured and the client handles it, whereas silently
		///         refusing an action the client thinks it made leaves it waiting on a reply.
		///     </para>
		///     <para>
		///         The reach (<see cref="CombatTargeting.SwingReach" />) and the arc
		///         (<see cref="CombatTargeting.SwingHalfAngleDegrees" />) are measured off retail's acks. The geometry and the zone resolution live in
		///         <see cref="CombatTargeting.ResolveSwingReach" />, which is pure and tested; this is only the session
		///         half. The refusal is logged at Information on purpose: the file log of a play session is where the
		///         evidence for a non-biting gate has to appear.
		///     </para>
		/// </remarks>
		private bool WithinMeleeReach(INetworkClient client, uint targetHandle)
		{
			var attacker = _sim.PlayerWorldEntity(client);
			var name = client.Session.Character?.Name ?? "<no character>";
			if (attacker == null)
			{
				// Not in the world model at all (create-editor connection, or a swing racing world entry). Nothing to
				// measure from, and nothing downstream could apply the hit either.
				_logger.LogWarning("Combat: {Player} swung at 0x{Target:X8} with no live world entity - refusing the swing.", name, targetHandle);

				return false;
			}

			switch (CombatTargeting.ResolveSwingReach(_sim.World, attacker, targetHandle, out var distance))
			{
				case MeleeReach.InReach:
				{
					return true;
				}

				case MeleeReach.TooFar:
				{
					_logger.LogInformation("Combat: {Player}'s swing at 0x{Target:X8} misses - {Distance:F1}u away, reach is {Reach}u.",
						name, targetHandle, distance, CombatTargeting.SwingReach);

					return false;
				}

				case MeleeReach.NotFacing:
				{
					_logger.LogInformation("Combat: {Player}'s swing at 0x{Target:X8} misses - not facing it ({Distance:F1}u away, arc is +/-{Arc} degrees).",
						name, targetHandle, distance, CombatTargeting.SwingHalfAngleDegrees);

					return false;
				}

				default:
				{
					_logger.LogWarning("Combat: {Player} swung at 0x{Target:X8}, which is not in their zone - refusing the swing. " +
					                   "The client is attacking something the server cannot place, which is a targeting/interest bug, not a combat one.", name, targetHandle);

					return false;
				}
			}
		}

		/// <summary>
		///     Melee cleave: an AoC swing damages "a small area in front of you" (Funcom's own quickstart), not just the
		///     selected target and not a ball around it. Picks the hostile, living NPCs inside the attacker's frontal
		///     cone (<see cref="CombatTargeting.CleaveTargets" />) and resolves what each takes: its share of the
		///     swing's <paramref name="swingDamage" /> (<see cref="CombatResolver.ApplySplash" />), then its own critical
		///     roll and its own guard against the swing's <paramref name="arc" />.
		/// </summary>
		/// <remarks>
		///     "You'll always do more damage to your primary target" (the same quickstart), and retail's acks measure how
		///     much more: see <see cref="CombatResolver.SplashDamageFactor" />. The direction picks which of each
		///     defender's guards you meet; the cone picks who you meet. Nothing is sent here: the caller lists the
		///     victims in the swing's ack and then lands them with <see cref="ApplySplash" />.
		/// </remarks>
		/// <param name="arc">The swing's arc, which each secondary's own guard meets.</param>
		/// <param name="criticalRating">The attacker's Critical Rating for this swing, or null for a swing that cannot crit.</param>
		/// <param name="named">
		///     The secondaries the client's request names; only those are cleaved (<see cref="CombatTargeting.CleaveTargets" />).
		///     Null for a caller with no request to read.
		/// </param>
		private IReadOnlyList<(WorldEntity Victim, uint Damage, uint Absorbed)> ResolveSplash(INetworkClient client, uint primaryHandle, uint swingDamage, ShieldArc arc,
			uint? criticalRating, uint criticalDamageRating, IReadOnlyCollection<uint>? named = null)
		{
			// ZoneForEntity, not TryGetZone(MapId): the latter resolves the default instance only and cleave would do
			// nothing in an instanced playfield.
			var player = _sim.PlayerWorldEntity(client);
			if (player == null)
				return [];

			var zone = _sim.World.ZoneForEntity(player);
			zone.TryGet(primaryHandle, out var primary);
			var victims = CombatTargeting.CleaveTargets(zone, player, primary, CombatTargeting.DefaultCleaveReach,
				CombatTargeting.DefaultCleaveHalfAngleDegrees, CombatTargeting.DefaultMaxCleaveTargets, named);

			var hits = new List<(WorldEntity, uint, uint)>(victims.Count);
			foreach (var victim in victims)
			{
				var share = CombatResolver.ApplySplash((int)swingDamage, victims.Count);
				if (criticalRating is { } rating && CombatResolver.IsCriticalHit(rating, Random.Shared.Next(100)))
					share = CombatResolver.ApplyCritDamage(share, criticalDamageRating);

				var damage = Taken(victim, CombatShieldRose.ApplyArcMitigation((uint)share, victim.ShieldDistribution, arc), out var absorbed);
				hits.Add((victim, damage, absorbed));
			}

			return hits;
		}

		/// <summary>
		///     What a hit takes from its target: nothing from one behind a shield (<see cref="WorldEntity.Shielded" />), whose <see cref="WorldEntity.Absorbed" /> it goes to. The
		///     client applies the damage a swing's ack states by itself, so the ack has to say so too.
		/// </summary>
		/// <param name="absorbed">What the ack states the shield took: zero unless the target's kit <see cref="CreatureKit.StatesAbsorbed" />.</param>
		internal static uint Taken(WorldEntity? target, uint damage, out uint absorbed)
		{
			absorbed = target is { Shielded: true, Kit.StatesAbsorbed: true } ? damage : 0;
			if (target is not { Shielded: true })
				return Math.Min(damage, target?.Kit?.MostPerHit ?? damage);

			target.Absorbed += damage;
			return 0;
		}

		/// <summary>
		///     Lands a cleave's secondaries, resolved by <see cref="ResolveSplash" />: each gets its own DamageResultIIR
		///     floating number (retail sends one per secondary, as well as listing it in the ack) and runs the full
		///     damage/kill lifecycle.
		/// </summary>
		private async Task ApplySplash(INetworkClient client, uint instance, IReadOnlyList<(WorldEntity Victim, uint Damage, uint Absorbed)> splash)
		{
			foreach (var (victim, damage, _) in splash)
			{
				if (StillHittable(client, victim))
					await ApplyNpcDamage(client, victim.Handle, (int)damage, $"melee cleave from 0x{instance:X8}",
						() => victim.Shielded ? Task.CompletedTask : SendDamageNumber(client, victim.Handle, instance, damage, DamageSchool.Crushing), fatality: false, hitInAck: true);
			}
		}

		/// <summary>
		///     The damage funnel. A target handle is an NPC or another player, and only the second needs a permission
		///     question, so the split is here rather than repeated in the callers (melee, cleave, spell, DoT tick, ground
		///     AoE, area effect, <c>.kill</c>).
		/// </summary>
		/// <remarks>
		///     A player target that is not a legal PvP opponent is refused here, with its own log line. Letting it fall
		///     through to <see cref="ApplyNpcDamage" /> would refuse it too - the NPC resolver rejects a player entity -
		///     but would report a targeting/interest bug for what is really a rules answer.
		/// </remarks>
		/// <param name="onDamaged">
		///     The caller's own damage record (the floating number) - the spell path's StatDamage. It runs between the
		///     fatality roll and the vitals/death records because that is where retail puts it: in Stickienecro's
		///     ice-strike fatality the victim's StatDamage is idx 542, after the burst (535-538) and before the death
		///     pose (546) and BccIIR (549).
		/// </param>
		/// <param name="fatality">Passed through to <see cref="ApplyNpcDamage" />.</param>
		/// <param name="hitInAck">Passed through to <see cref="ApplyNpcDamage" />.</param>
		/// <param name="petHandle">Passed through to <see cref="ApplyNpcDamage" />.</param>
		/// <param name="onAbsorbed">Passed through to <see cref="ApplyNpcDamage" />.</param>
		private async Task ApplyDamage(INetworkClient client, uint targetHandle, int damage, string cause, Func<Task>? onDamaged = null, bool? fatality = null,
			bool hitInAck = false, uint? petHandle = null, Func<Task>? onAbsorbed = null)
		{
			if (PlayerTarget(client, targetHandle) is not { } victim)
			{
				await ApplyNpcDamage(client, targetHandle, damage, cause, onDamaged, fatality, hitInAck, petHandle, onAbsorbed);
				return;
			}

			if (!await MayFight(client, victim))
			{
				_logger.LogInformation("Combat: {Player}'s hit on player '{Victim}' is refused - PvP is not allowed here.",
					client.Session.Character?.Name ?? "<no character>", victim.Name);

				return;
			}

			await ApplyPlayerDamage(client, victim, damage, cause, onDamaged, hitInAck);
		}

		// The target as a live player in the attacker's own zone, or null when it is not one. Resolved through
		// ZoneForEntity like every other target lookup here - TryGetZone(MapId) would answer the default instance and
		// so miss every minigame match, which is the one place this is reached from.
		private WorldEntity? PlayerTarget(INetworkClient client, uint targetHandle)
		{
			var attacker = _sim.PlayerWorldEntity(client);
			return attacker != null && _sim.World.ZoneForEntity(attacker).TryGet(targetHandle, out var target) && target is { IsPlayer: true }
				? target
				: null;
		}

		// Player-versus-player damage. The shape mirrors the NPC-hits-player path rather than the NPC-damage one,
		// because the victim is a live session with a health bar of its own: they get the incoming floating number, and
		// after a hit no attack record carried, their own vitals push, while the attacker gets the target's bar move (its
		// outgoing number was already sent by the caller, like every other hit).
		//
		// The death is not finished here on purpose. A dead player's release screen, buff strip and death penalty are
		// the world tick's (TickPlayerDeaths), which fires off `vitals.IsDead` whatever emptied the bar - so a PvP kill
		// takes exactly the same route as a mob kill, a fall or lava, and there is no second death sequence to keep in
		// step. What is this path's own is the scoreboard: the career counters and the match's kill credit.
		internal async Task ApplyPlayerDamage(INetworkClient attackerClient, WorldEntity victim, int damage, string cause, Func<Task>? onDamaged, bool hitInAck)
		{
			var victimClient = victim.Client;
			var victimCharacter = victimClient?.Session.Character;
			if (victimClient == null || victimCharacter == null)
				return; // not connected to this listener - nothing to move and nobody to tell

			var vitals = victim.Vitals ??= EntityVitals.FromCharacter(victimCharacter, victim.GearBonuses, victim.ClassBase);
			if (vitals.IsDead)
				return; // already down; ignore overkill until they release

			if (victim.GodMode)
				return; // .godmode: the swing lands and animates, the damage does not

			var attacker = _sim.PlayerWorldEntity(attackerClient);
			var attackerCharacter = attackerClient.Session.Character;

			// Attribute the death to the killer, never to the victim: the client's ResurrectView goes into
			// wave-respawn mode iff the killer resolves to the local player, and a PvP death must release instantly
			// like every other.
			victim.LastAttackerHandle = attacker?.Handle ?? victim.LastAttackerHandle;

			// Both are in combat, whatever dealt the damage: an area effect or a pet reaches here with no swing or cast of
			// the attacker's to say so.
			var now = DateTimeOffset.UtcNow;
			victim.LastCombatAt = now;
			attacker?.LastCombatAt = now;
			PvpKillService.NoteHit(victim, attackerClient.Session.Character.Id);

			// An attack record reaches both players, and each client takes its damage off the victim's bar itself at the hit
			// frame, which is when this runs. An absolute health beside it is lowered by the same hit again and the next one
			// raises the bar back, which reads as the victim regenerating mid-fight (see EntityVitals.ApplySwingHit).
			if (hitInAck)
				vitals.ApplySwingHit(damage, now, TimeSpan.Zero);
			else
				vitals.ApplyHealthDelta(-damage);

			if (onDamaged != null)
				await onDamaged();

			// The victim's screen: the incoming number floating on them, then their own health bar when it is owed. That is
			// exactly what IWorldOutbound.PushVitals does (a currents-only block addressed at their own handle) - it
			// is spelled out here rather than reached through the listener because this service frames its own combat
			// packets and does not hold that port.
			await SendDamageNumber(victimClient, victim.Handle, attacker?.Handle ?? 0, (uint)Math.Max(0, damage), DamageSchool.Crushing);
			if (PinsHealthAfterHit(hitInAck) || vitals.IsDead)
			{
				await SendStatUpdate(victimClient, vitals.ToCurrentsBlock(now), victim.Handle);

				// And the attacker's: the target's bar moving, the same push a hit on an NPC sends them.
				await SendStatUpdate(attackerClient, vitals.ToCurrentsBlock(now), victim.Handle);
			}

			// The hit is the crime, whether or not it kills. A minigame opponent is fair game.
			var offence = _crime != null && attacker != null && !_csPlayerAgent.ArePvpMatchOpponents(attackerCharacter.Id, victimCharacter.Id)
				&& await _crime.OnPlayerHit(attackerClient, attacker, victim);

			if (!vitals.IsDead)
				return;

			_logger.LogInformation("Combat: {Killer} killed player {Victim} ({Cause}).", attackerCharacter.Name, victimCharacter.Name, cause);

			if (_pvpKills != null)
				await _pvpKills.Credit(victimClient, victim, killingBlow: true);

			if (offence)
				await _crime!.OnPlayerKilled(attackerClient);

			// And the match's own scoreboard, which may end it on the score limit.
			await _csPlayerAgent.CreditPvpMatchKill(attackerCharacter.Id, victimCharacter.Id);
		}

		/// <param name="fatality">
		///     Whether a kill by this hit is a fatality: null rolls for it (a spell kill, which retail announces with the
		///     burst alone), true is an execution landing (<see cref="ScheduleFatalityKill" />), false is an ordinary
		///     melee or pet kill.
		/// </param>
		/// <param name="hitInAck">
		///     The hit was stated in the attacker's swing ack (a melee, unarmed or cleave result record), which the client
		///     applies to the target's health itself. Retail sends no health update after such a hit: across ~2,800
		///     distinct player melee hits on NPCs in the corpus none is followed by a <c>StatUpdateIIR</c> stat 27 for the
		///     target, the only one being an Evade reset to full (1-10 barbarian fr97569). A pin of our own on top of the
		///     client's application made a melee mob's bar jump up by roughly one hit mid-fight in-client; the likely
		///     reading [V0: inferred, not traced in the client] is that the pin lands before the swing's impact applies the
		///     ack's damage, so the hit is taken twice and the next pin lifts it back. A lethal hit sends none either: 387 of
		///     398 captured killing hits put no health update on the victim. Its number follows the death records.
		/// </param>
		/// <param name="petHandle">The pet that dealt it, whose threat it then is; null when the player did.</param>
		/// <param name="onAbsorbed">The caller's record of a hit a shield took, sent for a creature whose kit <see cref="CreatureKit.StatesAbsorbed" />.</param>
		private async Task ApplyNpcDamage(INetworkClient client, uint targetHandle, int damage, string cause, Func<Task>? onDamaged = null, bool? fatality = null,
			bool hitInAck = false, uint? petHandle = null, Func<Task>? onAbsorbed = null)
		{
			var target = ResolveNpcVitals(client, targetHandle, out var npcEntity);
			if (target == null)
				return; // unresolvable target - already reported by the resolver

			if (target.IsDead)
				return; // already dead this life; ignore overkill until it respawns

			// Being hit puts the mob in combat with whoever hit it. The world tick reads both: the handle is the aggro
			// source proximity cannot give it (a caster/archer standing outside the mob's sight range), and the timestamp is
			// what stops the anti-whittle full-heal from resetting a mob mid-fight.
			if (npcEntity != null)
			{
				var attacker = _sim.PlayerWorldEntity(client);
				npcEntity.LastAttackerHandle = attacker?.Handle ?? npcEntity.LastAttackerHandle;
				npcEntity.LastCombatAt = DateTimeOffset.UtcNow;
				if (npcEntity.Kit is { MostPerHit: { } most })
					damage = (int)Math.Min(damage, most);
				if (npcEntity.Kit is { NotesStrikers: true } && attacker != null && petHandle == null)
					npcEntity.Strikers.Add(attacker.Handle);
				if (npcEntity.FightsBack && (petHandle ?? attacker?.Handle) is { } source)
					npcEntity.Threat.AddDamage(source, damage, byPet: petHandle != null, petHandle == null ? attacker!.HateModifier : 0);
			}

			// A shield takes the whole hit. No health update follows: retail sent none for 1,246 hits on three shielded
			// bosses [V2: the Jade Citadel and Kun Whu raid captures].
			if (npcEntity is { Shielded: true })
			{
				npcEntity.Absorbed += damage;
				if (npcEntity.Kit is { StatesAbsorbed: true } && onAbsorbed != null)
					await onAbsorbed();
				return;
			}

			// A victim mid-execution dies to the execution's own blow and nothing else: a finisher's combo spell, a DoT
			// tick or another player's hit may still hurt it, but finishing it would cut the paired animation short.
			if (npcEntity is { BeingExecuted: true } && damage >= target.Health)
				damage = (int)target.Health - 1;

			target.ApplyHealthDelta(-damage);

			// A lethal blow's fatality burst goes out before the client is told the target is dead - not merely before
			// the death records. Retail's kill window never carries a health-to-zero update ahead of the burst: in
			// Stickienecro's ice-strike fatality the victim's only damage record is the StatDamage at idx 542, after
			// the three ApplySpells at 535-538, and the death pose (546) and death BccIIR (549) follow that. A client
			// told the mob is dead first has already chosen how it dies before it learns the kill was a fatality.
			// An execution's victim is posed dead before anything says it took damage. Retail's kill frame after an
			// execution is the target drop, the death pose, the death BCC, then the burst and the killing DamageResult
			// last (1-10 barbarian fr80348, and the 37 captured executions); a client told the victim is at zero health
			// first kills it out of the execution and leaves the corpse standing.
			if (fatality == true && target.IsDead && npcEntity != null)
			{
				await OnNpcKilled(client, targetHandle, npcEntity, cause);
				if (_fatality != null)
					await _fatality.EmitBurst(client, _sim.PlayerWorldEntity(client), npcEntity);
				if (onDamaged != null)
					await onDamaged();
				await SendStatUpdate(client, target.ToCurrentsBlock(), targetHandle);
				return;
			}

			// A killing hit the ack carried: the target drop, the pose, the death BCC and then the hit's DamageResult, in
			// one frame (388 of 398 captured kills), with the experience behind them.
			if (hitInAck && target.IsDead && npcEntity != null)
			{
				await OnNpcKilled(client, targetHandle, npcEntity, cause, onDamaged);
				return;
			}

			if (target.IsDead && _fatality != null && npcEntity != null && fatality == null)
			{
				await _fatality.OnKill(client, _sim.PlayerWorldEntity(client), npcEntity);
			}

			if (onDamaged != null)
				await onDamaged();

			// A hit moves a pool, so retail's currents-only form is what goes out here - unless the swing ack already
			// carried the hit to the client (see hitInAck).
			if (PinsHealthAfterHit(hitInAck))
				await SendStatUpdate(client, target.ToCurrentsBlock(), targetHandle);

			if (target.IsDead)
				await OnNpcKilled(client, targetHandle, npcEntity!, cause);
		}

		/// <summary>
		///     Whether a hit is followed by a <c>StatUpdateIIR</c> pinning the target's health. Not when
		///     the swing ack already carried the hit, which the client applies itself, a killing one included - see
		///     <c>hitInAck</c> on <see cref="ApplyNpcDamage" />.
		/// </summary>
		internal static bool PinsHealthAfterHit(bool hitInAck)
		{
			return !hitInAck;
		}

		// A kill's share of the killer's advancement: the XP the creature is worth, handed to the progression service
		// (which owns the level curve, the ding burst and the persistence), plus the PvE kill counter, which is this
		// path's alone. What a kill decides is the amount - `KillExperienceRules.KillXp`, off the killer's level, the
		// creature's level and tier, the chain count this kill reached and the killer's XP buffs; what that amount then does to the
		// character is not combat's business.
		private async Task AwardKillXp(INetworkClient killer, WorldEntity npc, uint chainCount)
		{
			var character = killer.Session.Character;

			// The sheet's kill counter. Persisted here rather than at autosave because a kill is earned once, and a
			// crash between the kill and the save would lose it - the same reason the XP is. This is the NPC counter,
			// not the PvP one: the slot the snapshot sends as `PvPTotalKills` (0x290) is a PvP career total.
			// `AwardKillXp` is reached only for a creature kill - it takes the NPC's level - so every increment here
			// is PvE by construction.
			character.NpcKills++;
			await _characters.SetCharacterNpcKillCounts(character.Id, character.NpcKills, character.NpcDeaths);

			// Retail pushes the Fresh Kill count first, then the day's kill counter, then the kill's experience.
			var xp = KillExperienceRules.KillXp(character.Level, npc.Level, chainCount, npc.NpcType,
				await _buffStats.KillXpBonus(_sim.PlayerWorldEntity(killer)));
			// The Fresh Kill quarter is taken on the buffed amount; no capture spends one under an XP buff, so that order is an assumption.
			if (_freshKills != null && await _freshKills.TrySpend(killer, npc.Level, npc.NpcType, DateTimeOffset.UtcNow))
				xp = FreshKillRules.WithBonus(xp);

			// The day's kill counter ticks on the kills that pay experience, just ahead of the experience push.
			if (_dailies != null)
				await _dailies.RecordMonsterKill(killer, character.Id, DateTimeOffset.UtcNow);

			await _levelUp.ApplyXp(killer, xp);

			// The alternate-advancement pool is the other thing a kill feeds, and it is the one that keeps filling once
			// the level bar cannot - retail pays AA xp only at the level cap. The service decides whether this kill
			// pays at all; combat's part is that the killing blow is what attributes it.
			await _alternateAdvancement.AwardKillXp(killer, npc.Level, npc.NpcType, npc.NpcFlags);
		}

		/// <summary>
		///     Whose kill goals a death advances: the killer's, and those of every team member near enough to share its loot.
		/// </summary>
		/// <remarks>
		///     In a level 80 raid capture goal 14367 (quest 19558) is Satisfied for the capturing player as the boss dies
		///     (202.4-202.8 s), the last hit on it dealt by a member of that player's team. No capture measures the range,
		///     or shows whether a raid's other teams are credited.
		/// </remarks>
		internal static INetworkClient[] KillCreditedTo(INetworkClient killer, IReadOnlyList<uint> team, IEnumerable<WorldEntity> nearby)
		{
			return [killer, .. nearby.Where(p => p.Client != null && p.Client != killer && team.Contains(p.Handle)).Select(p => p.Client!)];
		}

		/// <summary>A creature its own spell killed, as <paramref name="killer" />'s kill; see <see cref="IWorldOutbound.CreditCreatureDeath" />.</summary>
		public Task CreditCreatureDeath(INetworkClient killer, WorldEntity npc, string cause)
		{
			return OnNpcKilled(killer, npc.Handle, npc, cause);
		}

		// An NPC was killed by `killer`: a model NPC is marked dead (starting its respawn timer), despawned for nearby
		// players (the tick respawns it), and awards the killer XP. A non-model NPC (no world entity) is just dropped
		// from the session store.
		// `afterDeathRecords` runs between the death BCC and the experience: a weapon kill's damage number.
		private async Task OnNpcKilled(INetworkClient killer, uint targetHandle, WorldEntity npcEntity, string cause, Func<Task>? afterDeathRecords = null)
		{
			if (npcEntity != null)
			{
				// MarkDead starts the corpse + respawn timers. The killing blow already pushed health=0 vitals
				// (ApplyNpcDamage), so the client plays the death animation on the still-rendered creature; the world
				// tick then drops its loot bag beside it (NpcCorpseLootDropped), fades the body out half a minute later
				// and respawns the creature much later still. No despawn here: that would pop the corpse before the
				// death animation can play.
				npcEntity.MarkDead();
				// Record the killer so the corpse's loot bag is owned by them (the allowed looter), not whoever is in
				// range - retail's NewAllowedLooterIIR is a loot-permission grant.
				npcEntity.LastAttackerHandle = killer.Session.Character.Id;

				// The fatality burst is not sent here. It goes out in ApplyNpcDamage, ahead of the killing blow's own
				// vitals push: retail's ordering is burst -> the victim's damage -> death pose -> death BccIIR, in 37 of
				// 37 captured fatalities, and the client cannot pick a finisher for a corpse it was already told is
				// dead. A melee execution is the exception: its finisher was named in the ack, and its burst follows
				// these death records (ApplyNpcDamage's fatality == true branch).

				// The health=0 StatUpdate alone does not play the death animation. Retail drives an NPC death with a
				// death-pose MoveTask (type 0x06, freezes the corpse in place) + a death-behavior BccIIR (behaviorId
				// 41877) on the dying handle - every NPC kill in NecroL80_..._casting-combat carries exactly this pair,
				// and no SimpleCharKilledBy (that record is player-death-only, driving the local release/resurrect
				// UI). The dying mob drops its target first (retail sends this LookAtIIR on 95% of captured kills,
				// Stickienecro idx 545, between the killing damage and the pose); then the pose freezes the corpse.
				//
				// Nothing needs flushing first: the tick sends each walk segment as it starts and walks the model along
				// it, so the pose's position is where the client already has the creature. Retail keeps the two in
				// agreement too: 250 of 267 captured death poses sit at distance 0.00 from the end of that handle's
				// preceding MoveTask.

				// Broadcast, not sent to the killer alone. A death is world-visible: everyone watching the creature
				// must see it drop its target, freeze in its death pose and play its death animation, or it stands
				// there alive-looking for every other player until it fades. Measured in the two-client capture - every
				// subject of `LookAtIIR` (8/8), `MoveTaskIIR` (12/12, the mode-6 poses among them) and
				// `BehaviorControlCenterIIR` (11/11) reaches both clients. See BroadcastEntityRecords.
				//
				// The BCC's field3 is the dying NPC's own behaviour counter, not a "death variant" - so its death takes
				// the next index after its last swing, which is exactly the 5 -> 6 -> 6(abort) -> 7 progression one
				// captured NPC's records walk. `AttackSwingCounter` is the same counter its swing acks number
				// themselves with, so death simply continues it.
				//
				// The buffs on it end between the target drop and the pose, where retail ends them (see
				// BuffTickService.EndBuffsOnDeath): a debuff's visual otherwise stays on the corpse.
				await _outbound.BroadcastEntityRecords(npcEntity, LookAtCodec.Build(LookAts.DropTarget(targetHandle)));
				await _buffTicks.EndBuffsOnDeath(npcEntity);
				await _outbound.BroadcastEntityRecords(npcEntity,
					MoveTaskCodec.Build(DeathSequence.Pose(targetHandle, npcEntity.Position)),
					BehaviorControlCenterCodec.Build(DeathSequence.Bcc(targetHandle, npcEntity.DeathBehaviorId, ++npcEntity.AttackSwingCounter, npcEntity.DeathActivationTime)));
				if (afterDeathRecords != null)
					await afterDeathRecords();

				// The chain goes out before the experience, as retail sends it: the kill's XP carries the chain bonus of
				// the count this very kill reached (ChainKillIIR then the Exp push, in one frame).
				var chainCount = await AnnounceKillChain(killer);
				await AwardKillXp(killer, npcEntity, chainCount);
				// Khitai reputation. A no-op for every base-game NPC - the faction ids are Khitai's and a creature with
				// no `NpcStatCore.FactionId` moves nothing.
				await _factions.AwardForKill(killer, npcEntity.FactionId);

				_logger.LogInformation("Combat: NPC {Name} 0x{Target:X8} killed ({Cause}); loot drops now, corpse fades in {Fade}s, {Fate}.", npcEntity.Name, targetHandle, cause,
					WorldEntity.CorpseFadeSeconds, npcEntity.Route.NoRespawn
						? "then it leaves the world (no respawn)"
						: $"respawns in {npcEntity.Route.RespawnDelaySeconds}s");
				// A kill advances/completes any matching kill goal. A chained stage (e.g. Casilda's 13479) completes and
				// supersedes to the next stage; a quest with no successor completes. Matched by the stable target template
				// id (the goal's TrailingRefId), then by creature category, name as fallback.
				foreach (var credited in KillCreditedTo(killer, _csPlayerAgent.TeamMembersOf(killer.Session.Character.Id),
					         _sim.World.ZoneForEntity(npcEntity).PlayersInRange(npcEntity.Position, WorldSimulation.PlayerInterestRange)))
					await _questProgression.AdvanceKillGoals(credited, npcEntity.NpcTemplateId, npcEntity.Name);
				return;
			}

			_logger.LogInformation("Combat: entity 0x{Target:X8} killed ({Cause}); not in world model, no respawn.", targetHandle, cause);
			_combat.Remove(targetHandle);
		}

		/// <summary>
		///     The NPC's authoritative live vitals: the world-model entity's, which is also returned so the caller can
		///     run its death lifecycle.
		/// </summary>
		/// <remarks>
		///     Returns null when the handle does not resolve to a live NPC in the player's zone, and the caller must
		///     treat that as a refusal. Conjuring per-session vitals instead would spend the damage on a phantom the
		///     world never sees - a target that has left the player's zone view would take no real damage while its
		///     floating numbers read off the phantom - with nothing logged and nothing thrown. Inventing state to avoid
		///     reporting a failed lookup is exactly what the no-silent-fallback rule forbids.
		/// </remarks>
		private EntityVitals? ResolveNpcVitals(INetworkClient client, uint targetHandle, out WorldEntity? npcEntity)
		{
			var player = _sim.PlayerWorldEntity(client);
			if (player != null && _sim.World.ZoneForEntity(player).TryGet(targetHandle, out npcEntity) && npcEntity is { IsPlayer: false })
				return npcEntity.Vitals;

			npcEntity = null;
			_logger.LogError("Combat: no live NPC for target handle 0x{Handle:X8} in {Player}'s zone - refusing to apply damage. " +
				"The client is attacking something the server cannot find, which is a targeting/interest bug, not a combat one.",
				targetHandle, client.Session.Character?.Name ?? "<no character>");

			return null;
		}

		/// <summary>
		///     The floating number + combat-log line for a spell hit on an NPC. Retail carries spell damage on
		///     StatDamageIIR - the LockedToChanged -> StatDamage -> ApplySpell bundle, with no DamageResult
		///     (casting-combat capture) - so a spell hit must use StatDamage, not the melee DamageResult (which the client
		///     only floats after a BCC attack behavior arms the target). Mirrors the incoming DoT-tick StatDamage on the
		///     player: statValue = the target's resulting health, delta = -damage, caster = the player. Call after the
		///     damage is applied so the health is the post-hit value.
		/// </summary>
		/// <remarks>
		///     <paramref name="spellId" /> is already a base id - it comes off the cast trailer, which carries the bare
		///     `Spells` key (`HandleBccCastSpell` shifts it to wire form only for `ApplySpell`), and every other use in
		///     this class treats it as one (`GetSpell(spellId)`, `MagicDamageFor(spellId)`). Shifting it again hands the
		///     client an id it cannot load ("Resource 1040005:14321 does not exist in any available RDB sources"), and
		///     the spell's own GameActions - the recast setter among them - are lost with it.
		///     <para>
		///         The same record goes to every other player who can see the target. Retail relays it: across the
		///         multi-player dumps a bystander receives other players' spell and DoT StatDamage on NPCs (the
		///         <c>Spicytruffle</c> demonologist dump carries 419 naming another character as the caster, the
		///         <c>NecroL80</c> dumps a groupmate's 32-point ticks on a mob). The client applies its delta to the
		///         target's health itself, so this one record is both the number and the bar on a bystander's screen;
		///         sent to the caster alone, everyone else saw the mob untouched until it died.
		///     </para>
		/// </remarks>
		private async Task SendSpellDamageNumber(INetworkClient client, uint npcHandle, uint casterHandle, int damage, uint spellId)
		{
			// A PvP target is asked for first, and quietly: ResolveNpcVitals refuses a player entity by design and
			// reports it as a targeting bug, so going through it for a legal opponent would log an error on every
			// spell hit of a minigame.
			var vitals = PlayerTarget(client, npcHandle)?.Vitals ?? ResolveNpcVitals(client, npcHandle, out _);

			// Only ever reached from ApplyNpcDamage's onDamaged, which already resolved the same handle - so a null
			// here means the target vanished between the hit and its number, and a floating number read off nothing
			// is worse than none.
			if (vitals == null)
				return;

			var record = StatDamageRecord(npcHandle, vitals.Health, -damage, SpellDamageStatId, casterHandle, spellId); // already a base id - see the remarks
			await SendWorldPacket(client, record);

			var attacker = _sim.PlayerWorldEntity(client);
			if (attacker != null && _sim.World.ZoneForEntity(attacker).TryGet(npcHandle, out var target))
				await _outbound.BroadcastHitToOtherViewers(target, attacker, record);
		}

		/// <summary>A spell's hit through the damage funnel, with the record that states it: what it took, or what a shield took of it.</summary>
		private Task ApplySpellDamage(INetworkClient client, uint targetHandle, uint casterHandle, int damage, uint spellId, string cause)
		{
			return ApplyDamage(client, targetHandle, damage, cause, () => SendSpellDamageNumber(client, targetHandle, casterHandle, damage, spellId),
				onAbsorbed: () => SendAbsorbedSpell(client, targetHandle, casterHandle, damage, spellId));
		}

		private async Task SendAbsorbedSpell(INetworkClient client, uint targetHandle, uint casterHandle, int damage, uint spellId)
		{
			var attacker = _sim.PlayerWorldEntity(client);
			if (attacker == null || !_sim.World.ZoneForEntity(attacker).TryGet(targetHandle, out var target) || target.Vitals is not { } vitals)
				return;

			// Each one takes its hundredth of a point, so the value stated falls by one a spell.
			target.AbsorbedSpells++;
			var record = StatDamageCodec.Build(StatDamages.Absorbed(targetHandle, vitals.Health * VitalsWireScale - target.AbsorbedSpells, (uint)damage * VitalsWireScale, (DamageSchool)SpellDamageStatId,
				casterHandle, spellId, client.Session.Character.Level));
			await SendWorldPacket(client, record);
			await _outbound.BroadcastHitToOtherViewers(target, attacker, record);
		}

		// The hit side of a punch: DamageResultIIR + the target's live-vitals application (the retail post-ack pair of
		// the armed swing path). No cleave: a retail punch hits its target alone.
		private async Task SendSwingDamage(INetworkClient client, uint instance, uint targetHandle, uint damage)
		{
			await ApplyDamage(client, targetHandle, (int)damage, $"unarmed from 0x{instance:X8}",
				() => SendHitNumber(client, targetHandle, instance, damage, DamageSchool.Crushing), fatality: false, hitInAck: true); // player physical melee
		}

		/// <summary>
		///     The number a record answering the client's request <paramref name="rawPayload" /> carries in field 3: the
		///     number of the command it belongs to (<see cref="BehaviorCommandNumbers" />). A follow-up report (seq 0x0002)
		///     hands back the number its command was given, and is answered under that number; a new request takes the
		///     player's next number, once, so its ack, its relay to viewers and anything that later closes it all agree.
		/// </summary>
		public static uint CommandNumber(INetworkClient client, byte[] rawPayload)
		{
			var request = BehaviorControlCenterCodec.Parse(rawPayload.AsSpan(sizeof(uint)));
			var args = request.Args.FromProtobuf<CommandMessage>();
			if (request.Seq == FollowUpReportSeq && args.ShouldSerializeCommandqueueServerId())
				return args.CommandqueueServerId;

			return client.Session.Commands.ForClientCommand(args.CommandqueueClientId);
		}

		/// <summary>The request form of a follow-up report on an open command (a completion report, a cancel).</summary>
		private const ushort FollowUpReportSeq = 0x0002;

		/// <summary>
		///     The generic "every behavior gets an echo-ack" reply (docs/subsystems/combat.md rule 1) for an Interact
		///     request with no special result block - the air-swing path uses it, and so does a plain item-use
		///     (RightClickItem, e.g. the Totem of Origin). Field 3 is the command's number (<see cref="CommandNumber" />).
		///     No-op for a malformed (too-short) payload.
		/// </summary>
		public static Task SendBehaviorEchoAck(INetworkClient client, byte[] rawPayload)
		{
			if (rawPayload.Length < 26)
				return Task.CompletedTask;

			var instance = client.Session.Character.Id;
			return SendWorldPacket(client, BehaviorControlCenterCodec.Build(BehaviorAcks.EchoAck(rawPayload, instance, CommandNumber(client, rawPayload))));
		}

		/// <summary>
		///     The abort twin of <see cref="SendBehaviorEchoAck" /> under the same command number: see
		///     <c>BehaviorAcks.AbortEcho</c>. No-op for a malformed (too-short) payload.
		/// </summary>
		public static Task SendBehaviorAbortEcho(INetworkClient client, byte[] rawPayload)
		{
			if (rawPayload.Length < 26)
				return Task.CompletedTask;

			return SendWorldPacket(client, BehaviorControlCenterCodec.Build(BehaviorAcks.AbortEcho(rawPayload, client.Session.Character.Id, CommandNumber(client, rawPayload))));
		}

		/// <summary>
		///     The channel-complete twin of <see cref="SendBehaviorEchoAck" />: the record that closes the cast bar when
		///     a server-timed channel ends (a spell cast, both directions of the mount toggle). Same request echo,
		///     emitted as form 0x000A - see <c>BehaviorAcks.ChannelCompleteAck</c> for why callers must not reach that
		///     form by patching the request's bytes. It closes the command the begin opened, so it carries the begin's
		///     number (retail: the same number as the actor's previous record on 258 of 275 channel ends).
		/// </summary>
		public static Task SendBehaviorChannelCompleteAck(INetworkClient client, byte[] rawPayload)
		{
			if (rawPayload.Length < 26)
				return Task.CompletedTask;

			return SendWorldPacket(client, BehaviorControlCenterCodec.Build(BehaviorAcks.ChannelCompleteAck(rawPayload, client.Session.Character.Id,
				CommandNumber(client, rawPayload))));
		}

		/// <summary>
		///     Sends the cast-interrupt abort BccAck: the state=0x0007 reply to the client's cast-cancel that drops the
		///     cast bar, cancels the animation and pops the "Interrupted" text client-side. Built from the stored cast
		///     begin args + the incoming cancel payload (behaviorId + tail). It closes the cast, so it carries the number
		///     the cast's begin was given (<paramref name="beginCommandId" /> is the begin's client command id).
		/// </summary>
		public static Task SendCastInterruptAbort(INetworkClient client, byte[] beginArgs, byte[] cancelPayload, uint beginCommandId)
		{
			var instance = client.Session.Character.Id;
			return SendWorldPacket(client, BehaviorControlCenterCodec.Build(BehaviorAcks.CastInterruptAbort(beginArgs, cancelPayload, instance,
				client.Session.Commands.ForClientCommand(beginCommandId))));
		}

		/// <summary>
		///     The abort for a cast the server opened (rest) - see <c>BehaviorAcks.ServerCastInterruptAbort</c> for why
		///     it cannot share the splice of <see cref="SendCastInterruptAbort" />.
		/// </summary>
		public static Task SendServerCastInterruptAbort(INetworkClient client, byte[] beginArgs, byte[] cancelPayload, uint clientCommandId)
		{
			var instance = client.Session.Character.Id;
			return SendWorldPacket(client, BehaviorControlCenterCodec.Build(BehaviorAcks.ServerCastInterruptAbort(beginArgs, cancelPayload, instance, clientCommandId)));
		}

		/// <summary>
		///     The combat-damage record for a hit (DamageResultIIR): a player's outgoing swing, or an NPC's hit on the
		///     player (target=player, attacker=NPC) so the player sees the hit number and not just the bar move.
		/// </summary>
		/// <remarks>
		///     <para>
		///         `DamageResultIIR.damage` is the target's health drain, on the x100 wire scale - not a floating number
		///         that happens to accompany the health move, but the move itself. The client subtracts this field
		///         from its own health, which is why a `StatUpdateIIR` never lowers the player's own bar however
		///         correct it is: the client is authoritative downward and this is what it listens to. Retail's own
		///         arithmetic, off `Hoxxling_..._gameplay` frames 7354-7432 on the player's own handle: the
		///         DamageResults between two StatDamage records sum exactly to the difference of their statValues
		///         (786 + 33 == 15531 - 14712; 559 + 33 == 14712 - 14120), so both are in the same units as stat 27.
		///         Across 1,657 hits in 23 captures, retail sends a health packet on a minority of them (StatUpdate
		///         24.8%, StatDamage 16.1%) because the damage number carries it. Passing a display number here would
		///         drain one hundredth of a hit point per swing and leave the bar visibly frozen.
		///     </para>
		/// </remarks>
		/// <param name="school">
		///     The attacker's damage school (not a hit result - see <c>CombatEffectBuilder</c>). Defaults to Piercing,
		///     the school of the captured NPC melee hit (fr 6514), a stand-in until per-NPC/per-weapon schools are
		///     modelled; player-melee callers pass Crushing.
		/// </param>
		public static Task SendDamageNumber(INetworkClient client, uint targetHandle, uint attackerHandle, uint displayDamage, DamageSchool school = DamageSchool.Piercing)
		{
			return SendWorldPacket(client, DamageNumberRecord(targetHandle, attackerHandle, displayDamage, school));
		}

		/// <summary>The <c>DamageResultIIR</c> <see cref="SendDamageNumber" /> sends, for a display-scale damage.</summary>
		public static byte[] DamageNumberRecord(uint targetHandle, uint attackerHandle, uint displayDamage, DamageSchool school = DamageSchool.Piercing)
		{
			return DamageResultCodec.Build(targetHandle, attackerHandle, displayDamage * VitalsWireScale, school);
		}

		/// <summary>
		///     Acks an equip/unequip move (Interact 0x09) and appends the 0x201C bookkeeping entry retail sends with it:
		///     prefix 0x65 + state = the destination equip slot for a move into a slot, prefix 0x68 + state 0 for a move
		///     out of one (combat capture frames 289-290/320-321/375-376).
		/// </summary>
		public static async Task SendEquipMoveAck(INetworkClient client, byte[] rawPayload, Item movedItem)
		{
			if (rawPayload.Length < 26)
				return;

			await SendWorldPacket(client, BehaviorControlCenterCodec.Build(BehaviorAcks.EquipMoveAck(rawPayload, client.Session.Character.Id, CommandNumber(client, rawPayload),
				movedItem)));
		}

		/// <summary>
		///     Sends the NPC counter-attack animation ack to the player it hit: a BehaviorControlCenterIIR with actor =
		///     the NPC handle (the "second BccAck", docs/subsystems/combat.md), so the client plays the NPC's swing + the
		///     player's hit-react. Visual only - the authoritative HP move rides the world-tick StatUpdate, so the damage
		///     here is just the floating combat number. The animation/result params are capture-typical (not
		///     semantically decoded); the swing counter increments per NPC swing to mirror the per-actor counter the
		///     capture carries.
		/// </summary>
		/// <param name="direction">
		///     The zone the mob swung from. It must be the same draw the mitigation spent: the result record's type word
		///     is that direction on the wire, so the client is told what the player actually took. It is the five-zone
		///     <see cref="SwingDirection" /> rather than the three-arc <c>ShieldArc</c> because retail's mobs use all
		///     five and the arc is only the guard that covers it.
		/// </param>
		/// <param name="comboId">
		///     The `combo_npc_generic_*` row this swing performs, 0 for a plain one. It rides the same `combo_id` field a
		///     player's combo swing uses, which is what makes the client play the combo's animation and name it in the
		///     combat log rather than showing a generic hit.
		/// </param>
		public static async Task SendNpcAttackAnimation(INetworkClient client, uint npcHandle, uint damage, uint swingCounter, SwingDirection direction, uint comboId, NpcSwing swing,
			uint? targetHandle = null)
		{
			foreach (var body in NpcAttackRecords(targetHandle ?? client.Session.Character.Id, npcHandle, damage, swingCounter, direction, comboId, swing))
				await SendWorldPacket(client, body);
		}

		/// <summary>
		///     The records of one NPC attack on <paramref name="playerHandle" />, in send order (see
		///     <see cref="SendNpcAttackAnimation" />): one for a melee swing, a begin and a complete for a shot. Every
		///     player who sees the NPC gets the same records the victim does.
		/// </summary>
		public static IReadOnlyList<byte[]> NpcAttackRecords(uint playerHandle, uint npcHandle, uint damage, uint swingCounter, SwingDirection direction, uint comboId, NpcSwing swing)
		{
			// The hit result's damage is on the wire scale (display x100), like the DamageResult's.
			damage *= VitalsWireScale;
			// args.f1 (bcc_action_id) is the swing animation, not an ability id (an ability id there plays the player's
			// hit-react and audio but leaves the NPC body un-animated). It comes from the NPC's swing family and the
			// direction drawn, so the animation and the result's direction code agree; an id outside the creature's
			// family plays nothing at all (NpcSwing).
			var resultType = BehaviorAcks.SwingDirectionCode(direction);
			var action = swing.ActionFor(direction);
			if (swing.Behavior != BehaviorId.CombatRanged)
				return [BehaviorControlCenterCodec.Build(BehaviorAnimations.NpcAttackAck(npcHandle, playerHandle, damage, action, swingCounter,
					BehaviorAnimations.NpcMeleeAckSeq, swing.Behavior, resultType: resultType, comboId: comboId))];

			// A shot is two records - begin then complete - carrying the same swing counter, the same combo and a
			// byte-identical tail. The begin alone leaves the client with a half-finished action; the melee behaviour
			// plays a sword swing for a bow.
			return [..new[] { BehaviorAnimations.RangedBeginSeq, BehaviorAnimations.RangedCompleteSeq }.Select(sequence => BehaviorControlCenterCodec.Build(
				BehaviorAnimations.NpcAttackAck(npcHandle, playerHandle, damage, action, swingCounter, sequence, BehaviorId.CombatRanged, RangedFlags, RangedRechargeTime,
					RangedActivationTime, resultType, comboId: comboId)))];
		}

		// What a captured NPC shot carries in the three args melee sets differently: flags 24 (357 of 424), recharge
		// 83 and activation 81 (365 each) - the modal values, chosen the same way melee's 24/64/56 were.
		private const uint RangedFlags = 24;
		private const uint RangedRechargeTime = 83;
		private const uint RangedActivationTime = 81;

		/// <summary>
		///     One phase of a creature's cast attack (<see cref="BehaviorAnimations.NpcMagicAttack" />), to the player it
		///     is aimed at.
		/// </summary>
		public static Task SendNpcCastAttack(INetworkClient client, uint npcHandle, uint targetHandle, CreatureCastAttack cast, uint counter, NpcCastPhase phase)
		{
			return SendWorldPacket(client, NpcCastAttackRecord(npcHandle, targetHandle, cast, counter, phase));
		}

		/// <summary>The record of one phase of a creature's cast attack; see <see cref="SendNpcCastAttack" />.</summary>
		public static byte[] NpcCastAttackRecord(uint npcHandle, uint targetHandle, CreatureCastAttack cast, uint counter, NpcCastPhase phase)
		{
			if (cast.AtSpot is { } spot)
				return BehaviorControlCenterCodec.Build(BehaviorAnimations.NpcGroundCast(npcHandle, cast.ActionId, counter, cast.SpellBaseId,
					cast.ActivationCentiseconds, cast.Lead, spot, phase == NpcCastPhase.Abort));

			return BehaviorControlCenterCodec.Build(BehaviorAnimations.NpcMagicAttack(npcHandle, targetHandle, cast.ActionId, counter, cast.SpellBaseId,
				cast.ActivationCentiseconds, cast.Lead, phase));
		}

		/// <summary>
		///     Sends a caster NPC's spell cast to the player it targets: the ApplySpell (MagicBuffIIR) framed from the NPC
		///     handle (applyFrom = npc, applyTo = player), built from the NPC's NpcSpell row - the counterpart of the
		///     melee <see cref="SendNpcAttackAnimation" />. The HP move rides the caller's PushVitals; this is the cast
		///     packet/effect.
		/// </summary>
		public static Task SendNpcSpellCast(INetworkClient client, uint npcHandle, NpcSpellCast spell)
		{
			var playerHandle = client.Session.Character.Id;
			var body = MagicBuffCodec.Build(playerHandle, npcHandle, spell.SpellId, spell.Payload);
			return SendWorldPacket(client, body);
		}

		/// <summary>
		///     Retail's per-tick vitals regen (RegenIIR): a compact [+hp][+mana][+stamina] delta the client adds to the
		///     current bars, x100 wire scale. Lets the bars regen smoothly without pushing a full StatUpdate block every
		///     tick.
		/// </summary>
		public static Task SendRegen(INetworkClient client, uint handle, int healthDelta, int manaDelta, int staminaDelta)
		{
			return SendWorldPacket(client, RegenRecord(handle, healthDelta, manaDelta, staminaDelta));
		}

		/// <summary>The RegenIIR record <see cref="SendRegen" /> sends, for relaying the same tick to others.</summary>
		public static byte[] RegenRecord(uint handle, int healthDelta, int manaDelta, int staminaDelta)
		{
			return RegenCodec.Build(handle, healthDelta, manaDelta, staminaDelta);
		}

		/// <summary>
		///     A StatDamageIIR - the health effect of a hit, a DoT tick or a HoT. Effect slot 1 is the typical value in
		///     the captures.
		/// </summary>
		/// <remarks>
		///     The delta is the whole packet. The client's apply (`StatDamageIIR_t` vtable slot 2, `FUN_008d5960`)
		///     writes health as <c>SetStat(statId, GetStat(statId) + record.delta)</c> (008d5b2d..008d5b5d): `statValue`
		///     is not read at all, and the delta is the only field that moves a bar. Both are stated because retail
		///     states both, and the corpus pins their scale to each other: `statValue` equals the same handle's
		///     `StatUpdateIIR` stat 27 exactly (diff 0 on twelve handles, up to 92 records each), and moves by exactly
		///     `delta` across 1,015 consecutive pairs. Stat 27 is a x100 vitals stat (`StatDisplayScale`; wire 428500
		///     draws as 4285 HP), so both fields are x100 and neither may carry a display number - a display delta
		///     against a wire-scale pool leaves the bar visibly frozen. The scaling is done here, beside the health it
		///     has to agree with, so no caller can restate it.
		/// </remarks>
		/// <param name="displayHealth">The target's health after the hit, in the display units every live <see cref="EntityVitals" /> is in.</param>
		/// <param name="displayDelta">The signed change, in those same display units. Negative for damage.</param>
		public static Task SendStatDamage(INetworkClient client, uint targetHandle, uint displayHealth, int displayDelta, uint type, uint casterHandle, uint spellBaseId)
		{
			return SendWorldPacket(client, StatDamageRecord(targetHandle, displayHealth, displayDelta, type, casterHandle, spellBaseId));
		}

		/// <summary>The StatDamageIIR record <see cref="SendStatDamage" /> sends, for relaying the same change to others.</summary>
		public static byte[] StatDamageRecord(uint targetHandle, uint displayHealth, int displayDelta, uint type, uint casterHandle, uint spellBaseId)
		{
			return StatDamageCodec.Build(StatDamages.Combat(targetHandle, displayHealth * VitalsWireScale, displayDelta * (int)VitalsWireScale, (DamageSchool)type, casterHandle, 1,
				spellBaseId));
		}

		/// <summary>The record of a creature's cast landing: <see cref="StatDamages.CreatureSpell" />, from display units.</summary>
		public static byte[] CreatureSpellRecord(uint targetHandle, uint displayHealth, int displayDelta, uint type, uint casterHandle, uint spellBaseId, uint casterLevel)
		{
			return StatDamageCodec.Build(StatDamages.CreatureSpell(targetHandle, displayHealth * VitalsWireScale, displayDelta * (int)VitalsWireScale, (DamageSchool)type, casterHandle,
				spellBaseId, casterLevel));
		}

		// The x100 the client keeps its vitals in. It divides only when it draws, so every vitals number on the wire
		// is pre-multiplied - see CharacterStatId.GetScale / StatDisplayScale, which recovers the same factor from the
		// client's own tooltip divisor.
		private const uint VitalsWireScale = 100;

		// Pushes a StatUpdate stat block to the client (shared wire builder on World.VitalsPacket).
		private static Task SendStatUpdate(INetworkClient client, CharacterStatBlock stats, uint entityHandle)
		{
			return client.SendAsync(VitalsPacket.BuildStatUpdate(client, stats, entityHandle));
		}

		// Puts a bare 0x2000 record on the world conversation. Delegates to WorldIir so this file does not hold its own
		// DispatchPassBlob sender - see WorldIir's header for why that matters.
		private static Task SendWorldPacket(INetworkClient client, byte[] record)
		{
			return WorldIir.Send(client, record);
		}

		// The on-screen kill chain. Retail sends `ChainKillIIR` on the player's own handle carrying the running count,
		// and the whole grammar is measured off the corpus (`--report chain-kill`, 67 records):
		//   * counts are 2 (x32) and 3 (x3) and never 1 - the first kill starts a chain silently;
		//   * every non-zero is closed by a 0 (32 of 32) about 9s later - the window, WorldEntity.ChainKillWindowSeconds;
		//   * escalations (2 -> 3) arrive inside that window, at 1.36-7.83s.
		// The closing 0 is the world tick's job (WorldSimulation.TickKillChains); this is the kill side.
		//
		// The chain is a live announcement and nothing else: 0 of the 67 arrivals coincide with a move of stats 106 /
		// 1000069 / 1000070, which are the persisted daily kill counters the client's stat-name table names.
		//
		// Returns the chain count this kill reached (1 for a kill that starts a chain or when chains are off), which
		// is what the kill's experience bonus reads.
		private async Task<uint> AnnounceKillChain(INetworkClient killer)
		{
			// Content:KillStreaks off means the chain is never started, which is the whole feature off in one place:
			// the tick's closing 0 (WorldSimulation.TickKillChains) can only fire for a chain a kill registered here,
			// so there is nothing left for it to close.
			if (!_killStreaks)
				return 1;

			var player = _sim.PlayerWorldEntity(killer);
			if (player?.RegisterKillInChain(DateTimeOffset.UtcNow) is not { } count)
				return 1;

			await SendWorldPacket(killer, ChainKillCodec.Build(player.Handle, count));
			return count;
		}
	}
}
