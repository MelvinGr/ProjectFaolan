using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Faolan.Core.Database.Tables;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Progression;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     The live world: one <see cref="Zone" /> per (map, instance), created on demand. The authoritative in-memory
	///     model the GameServer simulation is built on. A single instance is shared across the listener; entities are
	///     placed when a player/NPC enters a map and removed on disconnect/despawn. Map changes move an entity between
	///     zones.
	/// </summary>
	public sealed class WorldState
	{
		// Seconds between an aggroed NPC's swings.
		public const double NpcAttackInterval = 2.0;

		// Companion follow: how far behind the leading player a follower trails before it steps up (retail keeps the
		// follower ~one step behind; its MoveTasks track the player ~6-7u apart). A follower never leashes/aggros.
		public const float FollowStopRange = 4f;

		// The longest walk segment a chase, a return or a follow is sent as - retail's chase/follow stream is ~6-7u
		// steps, so a humanoid running at 7 u/s gets about one a second. A per-tick MoveTask flood is what the client
		// cannot interpolate (jitter/teleport).
		//
		// Do not lengthen this to thin out traffic: a broadcast segment is a straight line. At ~6u the chord tracks a
		// harvested polyline (median waypoint gap 5.8u), so the wire path is the street; at 25u (tried in-client) the
		// chord spans several waypoints and cuts through buildings. Idle patrol is not streamed at all - the route is
		// issued and the client walks it (see WalkRoute) - so this constant only ever paces a chase, a return or a
		// follow.
		public const float MoveBroadcastSegment = 6f;

		// When a segment in flight is replaced because its goal has moved: by more than this, horizontally, and no
		// sooner than SegmentReaimSeconds after it was sent. Ours - no capture pins them; they bound the packet rate
		// against a strafing target at two a second while keeping a chaser within a body's width of its slot.
		internal const float SegmentReaimDistance = 1.5f;

		internal const double SegmentReaimSeconds = 0.5;

		// Slack on the client's walk clock (WorldEntity.ClientWalkRemaining): a segment counts as walked once less than
		// this is left on it, so float error in the countdown cannot hold the next segment back a whole tick.
		internal const double ClientWalkEpsilon = 1e-3;

		/// <summary>
		///     The sight range, in world units, of an NPC whose spawn and type state no <c>SightSkill</c>: 15, the value
		///     most typed NPCs carry (345 of the 515 stat cores that state one). An aggressive NPC engages a player inside
		///     its <see cref="WorldEntity.SightRange" />.
		/// </summary>
		/// <remarks>
		///     Retail aggro sits on that number: over the 98 hate-list entries of a level 1-10 capture (Tortage Island and
		///     City of Tortage, whose mobs all carry <c>SightSkill</c> 15) the player stood a median 14.1u from the mob,
		///     59 of them inside 15u.
		/// </remarks>
		public const float NpcDefaultSightRange = 15f;

		/// <summary>
		///     An NPC's sight range: the spawn's own <c>SightSkill</c>, else its type's, else
		///     <see cref="NpcDefaultSightRange" />.
		/// </summary>
		public static float SightRangeFor(uint? spawnSightSkill, uint? typeSightSkill)
		{
			return spawnSightSkill is > 0 ? spawnSightSkill.Value
				: typeSightSkill is > 0 ? typeSightSkill.Value
				: NpcDefaultSightRange;
		}

		// The speed an NPC walks its idle beat at. Capture-measured by watching where retail's patrollers actually were
		// over time, not by reading a field.
		//
		// Retail re-issues a patrol anchored at the NPC's then-current position, so consecutive re-issues of one handle
		// give ground speed directly (anchor delta / elapsed). Over 9,944 such pairs, bucketed by how far apart the two
		// re-issues were - a longer window contains more of the NPC's dwell, which drags the average below its walking
		// speed, so the ceiling of the short windows is the number wanted:
		//
		//   6-10s apart   n=1308   p50 1.34   p90 1.99   p99 2.69
		//   10-20s apart  n=3579   p50 1.09   p90 2.14   p99 2.23
		//
		// Both bands cap out at ~2.2 u/s however the window is cut, which is what a walking speed looks like when it is
		// being averaged with pauses.
		//
		// This deliberately does not come from the patrol's own trailer scalar, which `MoveTaskNodes.Path` describes
		// as "the patrol speed inside a patrol list". Read as a ground speed that field is wrong: it runs median
		// 6.75 u/s over 759 captured multi-point patrol nodes (p10 2.57, p90 14.37, max 159), 3-15x the speed the same
		// NPCs are observed moving at (Old Tarantia's Watchmen carry 31.73, Gingers 20.12, while the Scholar's Spirit
		// carries 2.02 and Phocas 3.50). It is a real per-route number that means something - it is just not u/s over
		// the ground.
		public const float RouteWalkSpeed = 2.2f;

		// How long after a viewer streams an NPC in before its beat is issued. Retail's median gap between a creature's
		// spawn record and its first patrol (p50 4.02s over 2,519 captured NPCs; only 3% inside 0.1s).
		public const double RoutePatrolDelaySeconds = 4.0;

		// How long a route walker stands at the end of its beat before turning round. Retail patrols pause at the ends
		// rather than pivoting on the spot; the number is ours (no capture pins it), same as PatrolDwellSeconds.
		public const double RouteTurnaroundDwellSeconds = 3.0;

		// Line-of-sight tier 1 (cheap heuristic): the max vertical (Y/up) separation at which a hostile NPC will still
		// aggro a player. Aggro range is otherwise a 3D sphere, so without this an NPC aggros a player standing directly
		// above/below it - through a floor/ceiling or across a big drop. Gating on a vertical delta stops that with no
		// collision data; true wall/terrain occlusion (the RDB heightmap 1066611 / PhysX collision 1000012) is the
		// higher tier, applied in NearestPlayerInRange when the assets are available. ~6u is one storey.
		public const float NpcAggroVerticalRange = 6f;

		/// <summary>
		///     How many levels below a player a mob has to be before it no longer starts a fight with them on sight: the
		///     grey-name gap.
		/// </summary>
		/// <remarks>
		///     Measured with <c>--report aggro-levels</c> over every retail capture: of 211 times a player walked inside an
		///     aggressive mob's sight range with the mob 8 or more levels below, none drew aggro, while at 7 below
		///     retail still engaged (4 engagements, 3 of 38 passes) and closer gaps engaged 4-17% of passes. It is the
		///     same cut as the kill-reward grey rule (<c>AlternateAdvancementRules</c>: player level minus eight pays
		///     nothing). Only sight is gated: a grey mob still fights back when hit and still answers a packmate's call
		///     for help - the same captures show 7-11-below mobs joining the moment the player struck one of their pack.
		///     Once in a fight with a player, a grey mob keeps them as a target the way any other mob does.
		/// </remarks>
		public const uint NpcGreyLevelGap = 8;

		/// <summary>
		///     Whether <paramref name="npc" /> is too far below <paramref name="player" /> to aggro them on sight
		///     (<see cref="NpcGreyLevelGap" />). An unknown level (0) on either side never gates.
		/// </summary>
		internal static bool IgnoresByLevel(WorldEntity npc, WorldEntity player)
		{
			return npc.Level > 0 && player.Level > 0 && npc.Level + NpcGreyLevelGap <= player.Level;
		}

		// How close a chasing NPC actually walks up to its target (well inside NpcMeleeRange so it reaches contact and
		// stays comfortably in swing range, not hovering exactly on the swing boundary where a drifting target leaves
		// it perpetually a step away and never swinging). Must be < NpcMeleeRange.
		public const float NpcContactRange = 1.5f;

		// The radius of the ring attackers take their slots on, around the target. Measured off retail, and bracketed
		// rather than read off one number, because the corpus gives two estimates that lean opposite ways
		// (`--report melee-crowd`):
		//
		//   - the radius implied by each crowd's closest walking pair is a flat 0.96-1.08 over crowds of four to
		//     eight. That is an under-estimate: the arithmetic assumes evenly spaced occupants and real ones are not,
		//     so the closest pair is tighter than even spacing would give.
		//   - the measured distance from a walking crowd member to the player is a median 2.95u, p10 1.57u. That is an
		//     over-estimate: proximity is not aggro, so bystanders inside the sample radius pull it up.
		//
		// 1.5 sits between them, and it is `NpcContactRange` - the distance a chaser already stops at - so the slot
		// ring coincides with the stop ring instead of introducing a second number. What confirms the pick is that it
		// reproduces retail's neighbour spacing: 2.03u for three attackers against retail's measured 2.11, 1.33 for
		// five against 1.21, 0.84 for seven against 0.83.
		internal const float AttackerSlotRadius = NpcContactRange;

		// How far (horizontal) an NPC will chase from its spawn before giving up and returning home (so a player cannot
		// drag a mob across the whole zone). Once it disengages it keeps returning until home, ignoring re-aggro.
		// Retail's own number: `AIDefaults_MaximumChaseRadius` in the client's tuning sheet (RDB 1000516,
		// docs/rdb/client-tweak-table.md). Its two timer siblings are the two constants below.
		public const float NpcLeashRange = 45f;

		/// <summary>
		///     How far from its caster a summon placed at players (<see cref="CastSummonPlace.Players" />) looks for them:
		///     the raid rooms' span.
		/// </summary>
		public const float SummonPlayerReach = 60f;

		// How long a mob remembers who hit it, with no further hits: while this holds, its attacker is still its target
		// even from outside aggro range, so a mob shot from range chases the shooter. Retail's own number:
		// `AIDefaults_IrritationForgetPeriod` 4 (RDB 1000516) - "irritation" is the client's word for the hate an
		// attacker accrues, and forgetting it is exactly what this clock does.
		public const double NpcIrritationForgetSeconds = 4.0;

		// How long a mob that has lost its target keeps standing where the chase ended before turning for home. It is a
		// grace period, not a memory: a player who steps out of aggro range and straight back in is one engagement.
		// Retail's own number: `AIDefaults_ChaseDeaggroDelayTime` 5 (RDB 1000516).
		//
		// It does not gate the leash. Being dragged past `NpcLeashRange` turns the mob for home immediately - that is a
		// different decision ("this player has taken me too far") and delaying it would let a player camping the leash
		// edge keep re-aggroing.
		public const double NpcChaseDeaggroDelaySeconds = 5.0;

		/// <summary>
		///     How long a creature spent by its last cast (<see cref="CreatureKit.SpentAfterCasts" />) stays: a Whisperer
		///     orb's death follows its burst by half a second. [V2: the level 80 Slithering Chaos capture set, orb 0x62db1,
		///     frames 145616 and 145706.]
		/// </summary>
		public const double SpentDespawnSeconds = 0.5;

		/// <summary>
		///     How far a chaser has to move for it to count as getting somewhere; one that moves less than this in
		///     <see cref="NpcChaseDeaggroDelaySeconds" /> while chasing gives up.
		/// </summary>
		internal const float ChaseStuckDistance = 1f;

		// How long after the last hit the fight counts as still on for the anti-whittle full heal - below this a
		// damaged mob does not reset its health, above it the fight is over and it heals to full.
		//
		// Ours, not retail's: the tuning sheet says nothing about an anti-whittle rule, so there is no number to adopt.
		// It has to cover the gap between two casts of a slow spell (Smite is a 2 s cast on a 1 s recast) plus the walk
		// into range, so a ranged fight reads as one engagement rather than a series of first hits - at either retail
		// AI clock's value a heal would land mid-fight.
		public const double NpcAntiWhittleSeconds = 10.0;

		// How close (horizontal) an aggroed NPC must be to its target to swing; beyond this it chases.
		public const float NpcMeleeRange = 3f;

		/// <summary>How near its spawn point a walk has to end to count as ending on it.</summary>
		private const float HomeSpotEpsilon = 0.05f;

		/// <summary>
		///     How far above or below its target a melee NPC can be and still swing at it; beyond it, it is not in reach
		///     however close on the flat, and it chases instead.
		/// </summary>
		/// <remarks>
		///     Measured (`--report npc-reach-height`): of 10,207 physical hits retail's mobs landed on players within 5u on
		///     the flat, 10,205 had under 2u of height between them, and the other two, 2.7u and 2.9u, were 4.4u and 4.7u
		///     apart on the flat, outside melee range, so their positions were stale. Nothing lands in 2-2.5u, and this
		///     bound sits in that gap. Without it, pirates under the City of Tortage (4020) market walkway swung at a
		///     player on the walkway 4.5u above them.
		/// </remarks>
		public const float NpcMeleeVerticalReach = 2.5f;

		// The client's own `TWK_RangeCheckSlack` (1.25, from the tuning table via `--report rdb-tweaks`): how far
		// inside its weapon's range an archer stands, so a shot is not sitting exactly on the boundary where one step
		// of player movement would break it and restart the approach.
		public const float RangeCheckSlack = 1.25f;

		// A pet holds a tighter distance to its formation slot than a lone escort keeps to the player, so the fan-out
		// slots stay distinct (a 4u stop would let two pets share one slot).
		public const float PetFollowSlotStop = 1.5f;

		/// <summary>
		///     The calendar the world bosses are summoned on (the `WorldBosses` settings), or null when only the
		///     `.worldboss start` GM command summons one.
		/// </summary>
		public WorldBossCalendar? WorldBossCalendar { get; init; }

		/// <summary>
		///     How far from its owner a pet takes up the owner's fight. A mob further off than this is left alone, and a pet
		///     whose target has been dragged past it gives up and comes back to heel.
		/// </summary>
		public const float PetAssistRange = 30f;

		// The shared instance id every Shared map (and every pre-instancing call site) uses - one zone per map.
		public const uint DefaultInstance = 0;

		// The single playfield-instance token every burst-less world entry stamps - beach-derived, but threaded through
		// map-change / spawn / world-objects for every playfield so the client keeps the abilities tab (a token that
		// disagrees across those packets makes the client hide it). Shared so the cross-map teleport dest-announce can
		// carry the same value the destination's entry will stamp (WorldBroadcaster).
		public const uint DefaultPlayfieldToken = 0x004FE428;
		private const double ChatterChancePerCheck = 0.05;

		// Ambient bystander chatter: on each check a friendly/neutral NPC has a small chance to bark, so barks stay
		// sparse and staggered across NPCs rather than all firing at once. Cosmetic.
		internal const double ChatterCheckSeconds = 4.0;

		// How close a player must come for a detection bark to fire. Matched to `WorldSimulation.SayRangeUnits` (50u),
		// which is how far a bark carries: greeting someone who is too far to hear it would be worse than not greeting
		// them. Provisional - no shipped number states an NPC's detection radius, and the one annotated capture times a
		// crier line but does not pin the distance the player crossed to earn it.
		public const float GreetingRange = 50f;

		// The band a greeted player must leave before the NPC will greet them again - hysteresis, so a player loitering
		// on the greeting boundary is not greeted, forgotten and greeted again every few ticks. 1.5x the greeting
		// range; the exact factor is ours, only the fact that it must exceed GreetingRange matters.
		public const float GreetingForgetRange = GreetingRange * 1.5f;

		// How long a creature stands between two ambient idle animations, on top of the animation's own length.
		// Capture-measured over 22,696 consecutive pairs (`--report ambient-animation`): p10 0.1s, p50 2.2s, p90 19.0s.
		//
		// Drawn as an exponential with this median rather than uniformly, because the measured shape is one-sided - most
		// pauses are short and a few are long, which a uniform draw inverts into "usually a middling wait". The
		// exponential's own p90 is 7.3s against retail's 19.0s, so the tail is thinner than retail's: an NPC that
		// occasionally stands about for half a minute is not reproduced. The median is the common case and it is what
		// this matches.
		public const double AmbientAnimationPauseMedianSeconds = 2.2;

		// The chance a seated creature gets up rather than plays another seated animation, once it has played one. Retail
		// plays p50 2 between a sit-down and the stand-up (26 sits of one, 36 of two, 18 of three, 13 longer).
		private const double StandUpChance = 0.4;

		// The live zones keyed by (mapId, instanceId). A map can have several copies (instances): the default shared
		// instance plus any per-character Solo / per-party Group copies. DefaultInstance (0) is the shared copy every
		// Shared map uses, and what ZoneFor(mapId) resolves to.
		private readonly ConcurrentDictionary<(uint MapId, uint InstanceId), Zone> _zones = new ConcurrentDictionary<(uint MapId, uint InstanceId), Zone>();

		// Which copy of a map a team owns. Keyed by the team so every member routes to one zone; see TeamInstance for
		// why the entry is validated against the live zone rather than cleaned up on leave.
		private readonly ConcurrentDictionary<(uint TeamId, uint MapId, bool Epic), uint> _teamInstances = new ConcurrentDictionary<(uint TeamId, uint MapId, bool Epic), uint>();

		// Which copy of a minigame map a custom PvP match owns - both sides of the match land in it. Same live-zone
		// validation as the team dict above (MatchInstance).
		private readonly ConcurrentDictionary<(uint MatchId, uint MapId), uint> _matchInstances = new ConcurrentDictionary<(uint MatchId, uint MapId), uint>();

		// Server-side terrain (RDB heightmap), for the tier-2 aggro line-of-sight. Null = terrain unavailable (no
		// client RDB); the line-of-sight check then fails open, leaving the tier-1 vertical gate.
		private readonly TerrainService? _terrain;
		// Handed to each zone's loop, for the work that fails there with nobody awaiting it.
		private readonly ILogger? _logger;

		// Server-global monotonic allocator for playfield-instance tokens, mirroring retail's behaviour (a steadily
		// increasing per-instance id stamped into despawns; see protocol_despawn_n3toclientquit). Every Zone gets a
		// fresh token on creation. Seeded clear of the observed retail pools (~0x004F.. / ~0x01EA..) so a minted token
		// is recognisably ours in a capture.
		private uint _nextPlayfieldToken = 0x00A00000;

		// Routes a chase, a return home or a follow round what is in its way (NavGrid). Null without a walk surface,
		// which leaves every move a straight line.
		private readonly NavGrid? _nav;

		/// <param name="terrain">The baked terrain: ground snapping, line of sight and, through it, path planning.</param>
		/// <param name="logger">For work that fails on a zone's loop with nobody awaiting it.</param>
		/// <param name="walkSurface">
		///     The surface the path planner walks, when it is not <paramref name="terrain" />: a test's synthetic map.
		/// </param>
		public WorldState(TerrainService? terrain = null, ILogger? logger = null, IWalkSurface? walkSurface = null)
		{
			_terrain = terrain;
			_logger = logger;
			_nav = (walkSurface ?? terrain) is { } surface
				? new NavGrid(surface)
				: null;
		}

		/// <summary>Every live zone (every instance of every map).</summary>
		public IEnumerable<Zone> Zones => _zones.Values;

		/// <summary>Stops every zone's loop once the work already queued on it has run.</summary>
		public Task StopAsync()
		{
			return Task.WhenAll(_zones.Values.Select(z => z.StopAsync()));
		}

		// Mints the next playfield-instance token. Thread-safe (zones can be created from any connection).
		public uint NextPlayfieldToken()
		{
			return Interlocked.Increment(ref _nextPlayfieldToken);
		}

		// Adds the entity to the default shared instance of `mapId` (pre-instancing callers / tests). See the
		// instance-aware overload.
		public Zone Place(WorldEntity entity, uint mapId, Vector3 position, Quaternion rotation)
		{
			return Place(entity, mapId, DefaultInstance, position, rotation);
		}

		// Adds the entity to the (mapId, instanceId) zone with the given transform, removing it from its previous zone
		// if its map or instance changed. Returns the zone it now lives in so the caller can run interest queries
		// against it. The entity's MapId/InstanceId are updated to match - so every later ZoneForEntity lands in this
		// same copy.
		public Zone Place(WorldEntity entity, uint mapId, uint instanceId, Vector3 position, Quaternion rotation)
		{
			if ((entity.MapId != mapId || entity.InstanceId != instanceId) && _zones.TryGetValue((entity.MapId, entity.InstanceId), out var oldZone))
				oldZone.Remove(entity.Handle);

			entity.MapId = mapId;
			entity.InstanceId = instanceId;
			entity.Position = position;
			entity.Rotation = rotation;
			var zone = ZoneFor(mapId, instanceId);
			zone.Add(entity);
			return zone;
		}

		// Removes the entity from its current zone (disconnect / despawn).
		public void Remove(WorldEntity entity)
		{
			if (_zones.TryGetValue((entity.MapId, entity.InstanceId), out var zone))
				zone.Remove(entity.Handle);
		}

		/// <summary>
		///     Picks (or creates) the instance a player entering <paramref name="mapId" /> should join, given the map's
		///     instancing mode and the player's existing world entity (null on a fresh login). Same-map re-entry
		///     (respawn/teleport back) keeps the player's current copy; a fresh entry mints a private copy for a Solo map
		///     and joins the shared copy otherwise. The result is fed to <see cref="Place(WorldEntity, uint, uint, Vector3, Quaternion)" />.
		/// </summary>
		/// <remarks>
		///     <para>
		///         A Group map routes by the player's team: <paramref name="teamId" /> is the team they are in (null when
		///         solo), read across the CS seam by the caller. The whole party lands in one copy, a member arriving
		///         later joins it rather than minting a second, and a player entering a group map with no team gets a
		///         private copy of their own (a group map is always somebody's).
		///     </para>
		///     <para>
		///         Retail's own leave message is "You will be unable to return to this instance", so a group instance is
		///         not re-enterable once left. <see cref="TeamInstance" /> models the half of that which follows from
		///         held state - the binding is dropped once the copy is empty, so a party that all leaves cannot come
		///         back to that copy. It does not stop a single member who stepped out from rejoining while the others
		///         are still inside, which retail refuses; that needs the leave-side message box the server does not
		///         send.
		///     </para>
		/// </remarks>
		public uint ResolveEntryInstance(WorldEntity? existing, uint mapId, MapInstanceMode mode, uint? teamId = null, bool epic = false, uint? pvpMatchId = null)
		{
			// A started custom PvP match owns one copy of its minigame map, and every member - both sides - lands in
			// it, whatever the map's own mode says. Checked before the stay-in rule so a member already on the map (a
			// re-entry) still converges on the match's copy rather than keeping a pre-match one.
			if (pvpMatchId is { } match)
				return MatchInstance(match, mapId);

			// The stay-in rule only holds when the copy's difficulty matches the entry's: retail's captured epic
			// re-entry to the same map minted a fresh instance (consecutive playfield tokens), it did not reuse the
			// normal copy the player had just left.
			if (existing != null && existing.MapId == mapId && existing.InstanceId != DefaultInstance
			    && _zones.TryGetValue((mapId, existing.InstanceId), out var current) && current.IsEpic == epic)
				return existing.InstanceId; // already in a matching private copy of this same map - stay in it

			// An epic copy never shares a zone with normal players - a Shared-mode map's epic entry gets a private
			// copy (the captured epic Spider Caverns entry was solo with a fresh instance), and a team's epic copy is
			// bound separately from its normal one.
			if (epic && mode == MapInstanceMode.Shared)
				return teamId is { } epicTeam ? TeamInstance(epicTeam, mapId, true) : NextPlayfieldToken();

			return mode switch
			{
				MapInstanceMode.Solo => NextPlayfieldToken(),
				MapInstanceMode.Group => teamId is { } team ? TeamInstance(team, mapId, epic) : NextPlayfieldToken(),
				_ => DefaultInstance
			};
		}

		// The copy of `mapId` owned by custom PvP match `matchId` - the minigame twin of TeamInstance, with the same
		// empty-means-gone lifetime: an entry whose remembered zone has emptied mints a fresh copy.
		private uint MatchInstance(uint matchId, uint mapId)
		{
			if (_matchInstances.TryGetValue((matchId, mapId), out var existing)
			    && _zones.TryGetValue((mapId, existing), out var zone)
			    && zone.Entities.Any(e => e.IsPlayer))
				return existing;

			var minted = NextPlayfieldToken();
			_matchInstances[(matchId, mapId)] = minted;
			return minted;
		}

		// The copy of `mapId` owned by `teamId`, minted on the team's first entry and reused by every later member.
		//
		// The binding is only kept while the copy still holds somebody: an entry whose remembered zone has emptied
		// mints a fresh instance instead. That is the "empty = gone" lifetime, expressed as a lookup rather than as a
		// cleanup pass - a zone with no players in it is indistinguishable from one that was never created, so there is
		// nothing to tear down and no timer to get wrong.
		private uint TeamInstance(uint teamId, uint mapId, bool epic = false)
		{
			// The binding is per difficulty: a team's epic copy and its normal copy of one map are two different
			// zones, so joining "the team's instance" must not land an epic entrant among normal mobs.
			if (_teamInstances.TryGetValue((teamId, mapId, epic), out var existing)
			    && _zones.TryGetValue((mapId, existing), out var zone)
			    && zone.Entities.Any(e => e.IsPlayer))
				return existing;

			var minted = NextPlayfieldToken();
			_teamInstances[(teamId, mapId, epic)] = minted;
			return minted;
		}

		/// <summary>Whether <paramref name="instanceId" /> of <paramref name="mapId" /> is the copy owned by a team.</summary>
		/// <remarks>
		///     A team-owned copy's <c>PlayfieldProxy</c> carries <c>(0xDEA9, teamId)</c> in its owner slots where a
		///     personal one carries the character. Asked of the zone rather than of the player, so the answer is the
		///     same for every member and does not change when one of them leaves their team.
		/// </remarks>
		public uint? TeamOwning(uint mapId, uint instanceId)
		{
			foreach (var ((teamId, map, _), instance) in _teamInstances)
			{
				if (map == mapId && instance == instanceId)
					return teamId;
			}

			return null;
		}

		/// <summary>
		///     Advances the world model by <paramref name="deltaSeconds" /> and returns the wire-visible effects for the
		///     caller to broadcast: dead NPCs whose respawn delay elapsed (revived here - vitals + transform reset), loot
		///     bags whose lifetime expired, aggroed NPCs chasing (NpcMove effects, broadcast as MoveTask) and swinging at
		///     a nearby player, and the ambient behaviours. Player transforms are driven by Move packets, not the tick.
		///     The model stays network-free - it reports effects and the simulation turns them into packets.
		/// </summary>
		public IReadOnlyList<WorldTickEffect> Tick(double deltaSeconds)
		{
			List<WorldTickEffect> effects = [];
			foreach (var zone in _zones.Values)
				effects.AddRange(Tick(zone, deltaSeconds));

			return effects;
		}

		/// <summary>
		///     <see cref="Tick(double)" /> for one zone: what that zone's loop runs each tick, since each zone owns its
		///     state and advances on its own.
		/// </summary>
		public IReadOnlyList<WorldTickEffect> Tick(Zone zone, double deltaSeconds)
		{
			List<WorldTickEffect> effects = [];

			var chatterDue = zone.Chatter.Advance(deltaSeconds, out _);

			// The map's world boss summoning: its steps are carried out after the tick (WorldSimulation.TickZone). Its
			// boss has left the world once its corpse has faded out.
			if (zone.WorldBoss is { } worldBoss)
			{
				var bossEntity = worldBoss.Boss is { } boss && zone.TryGet(boss, out var found) ? found : null;
				worldBoss.Advance(deltaSeconds, bossEntity == null, DateTime.UtcNow, bossEntity is { IsDead: true });
			}

			foreach (var entity in zone.Entities)
			{
				if (entity.IsLoot)
				{
					if (entity.TickExpiry(deltaSeconds))
						effects.Add(new WorldTickEffect(entity, WorldTickEffectType.LootExpired));
					continue;
				}

				if (entity.IsPlayer)
					continue;

				// A summon with a lifetime (the Frozen Hatred fatality pet). Checked before the dead/respawn logic so
				// an expiring pet leaves cleanly rather than lingering as a corpse.
				if (entity.DespawnAt is { } despawnAt && DateTimeOffset.UtcNow >= despawnAt)
				{
					effects.Add(new WorldTickEffect(entity, WorldTickEffectType.TimedDespawn));
					continue;
				}

				// A dead NPC drops its loot bag at once, then lies there as a corpse for CorpseFadeSeconds before the
				// body fades and its handle is quit - retail's sequence, and the bag outlives the body rather than
				// replacing it. The corpse and respawn timers run independently off the same death; the corpse is
				// long gone (~33s) before the respawn (~150s) puts the creature back.
				if (entity.IsDead)
				{
					// Killed while engaged: death clears InCombat without the disengage path, so release the aggro on the
					// players it was fighting here, once, on the first tick of the corpse.
					entity.AggroTarget = null;
					foreach (var hated in entity.AggroSentTo)
						effects.Add(new WorldTickEffect(entity, WorldTickEffectType.NpcAggroReleased, hated));
					entity.AggroSentTo.Clear();

					AbortCast(zone, entity); // a cast that had not landed dies with its caster
					EndIdle(entity);
					entity.Presentation.EndPerformance(); // the death pose replaces whatever it was idling at

					// A raid boss's fight ends with its death, and what its death brings comes in.
					if (entity.BossFight != null)
					{
						entity.BossFight = null;
						if (entity.Kit?.Script?.DeathLine is { } lastWords)
							QueueBossStep(entity, new BossStep.Speak(lastWords));
						QueueBossStep(entity, new BossStep.Died());
					}

					switch (entity.TickCorpse(deltaSeconds))
					{
						case CorpseStage.Drop:
							effects.Add(new WorldTickEffect(entity, WorldTickEffectType.NpcCorpseLootDropped));
							break;
						case CorpseStage.Fade:
							effects.Add(new WorldTickEffect(entity, WorldTickEffectType.NpcCorpseFaded));
							break;
						case CorpseStage.Quit:
							effects.Add(new WorldTickEffect(entity, WorldTickEffectType.NpcCorpseQuit));
							// Summoned NPCs and ambient pool members do not revive: their corpse sequence is their
							// whole afterlife, so once it has run they leave the world instead of waiting out a
							// respawn timer they will never use.
							if (entity.Route.NoRespawn)
							{
								effects.Add(new WorldTickEffect(entity, WorldTickEffectType.NpcCorpseRemoved));
								// An encounter boss carries the lure it replaced. Once its corpse clears, put the
								// lure back where it stood so the encounter can fire again. Guarded so a corpse
								// cannot restore twice.
								if (entity is { Presentation.EncounterLureTemplateId: not null, Presentation.EncounterResetDone: false })
								{
									entity.Presentation.EncounterResetDone = true;
									effects.Add(new WorldTickEffect(entity, WorldTickEffectType.EncounterReset));
								}
							}

							break;
					}

					if (!entity.Route.NoRespawn && entity.TickRespawn(deltaSeconds))
					{
						entity.MinionsSummoned = false; // a new life calls its minions afresh, with every cast ready
						entity.CastCooldowns.Clear();
						entity.CastsMade.Clear();
						entity.KitPhase = 0;
						entity.CastGapRemaining = 0;
						effects.Add(new WorldTickEffect(entity, WorldTickEffectType.NpcRespawned));
					}

					continue;
				}

				// A victim being executed is still alive on paper, but it is the passive half of a paired fatality
				// animation until the deferred killing blow lands (CombatService.ScheduleFatalityKill): it must not
				// swing, cast, chase or walk out of the attacker's pose.
				if (entity.BeingExecuted)
					continue;

				// A knocked-back NPC is down (KnockbackService): it slides, lies there and gets up, and retail sends no move
				// or attack of its own until it is back on its feet. A cast it was winding up is called off, as retail
				// aborts the victim's in-flight action with the knockback.
				if (entity.KnockbackHoldSeconds > 0)
				{
					AbortCast(zone, entity);
					entity.KnockbackHoldSeconds = Math.Max(0, entity.KnockbackHoldSeconds - deltaSeconds);
					continue;
				}

				// Past here the entity is a live NPC.
				// Walk the segment the client is walking, alongside it, and send the stop an ended move was holding once
				// that segment is done.
				if (entity.ClientWalkRemaining > 0)
					entity.ClientWalkRemaining = Math.Max(0, entity.ClientWalkRemaining - deltaSeconds);
				AdvanceSegment(entity);
				FlushEndedMove(entity);
				entity.Presentation.TickClip(deltaSeconds);

				// A cutscene's actor is the scene's to move (QuestCutsceneService): nothing below may play an idle over its
				// choreography, pick a fight, or walk it home from where the scene has put it.
				if (entity.InScene)
				{
					StopPerforming(entity);
					continue;
				}

				// The ambient idle animation - a citizen leaning on a wall, scratching, looking round. Per-entity and
				// self-timed: the animation's own length plus the pause the creature stands for afterwards, because
				// retail never starts one before the last has finished.
				//
				// Only while standing and out of combat. That is retail's own split: 24,432 of the 25,750
				// attributable captured Emote records land on an actor with no MoveTask in the preceding 10s
				// (`--report ambient-animation`). Playing an idle over a walk would fight the walk animation anyway.
				// Never for a quest escortee: it is held in a scripted pose until its rescue (an idle played over
				// Casilda's captive pose replaces it), and it is walking behind the player afterwards, which the
				// standing gate already covers. Retail does animate her, but on combat events near the player rather
				// than on this self-timed rotation.
				// Never for a quest scene's actor either: the scene's client script plays its emotes on the actor locally
				// (For the King's `bccemote` 1576 and 1624 on Mithrelle), and an idle arriving mid-scene replaces them.
				// Retail sends Mithrelle no emote in the whole capture of that scene.
				if (!entity.IsQuestEscortee && !entity.InScene && entity.Presentation.TickAmbientAnimation(deltaSeconds))
				{
					if (!IsStanding(zone, entity))
					{
						StopPerforming(entity);
						entity.Presentation.ArmAmbientAnimation(AmbientAnimationPauseMedianSeconds); // busy - look again shortly
					}
					else
						PlayNextAmbient(entity);
				}

				// While engaged, the defender moves one shield to another arc every 5-12s (the captured cadence), so
				// the attacker has to keep re-aiming at the weakest arc. Per-entity timer, not a shared accumulator -
				// each captured NPC shifts on its own clock.
				if (entity.TickShieldShift(deltaSeconds, Random.Shared))
					effects.Add(new WorldTickEffect(entity, WorldTickEffectType.NpcShieldRose));

				// Ambient chatter: NPCs that have captured ambient bark lines occasionally speak, staggered by the
				// per-NPC random roll so they do not all bark at once. The processor picks a random line and sends
				// it to nearby players (cosmetic). NPCs without a captured ambient group stay silent.
				if (chatterDue && entity.Presentation.ChatterLines is { Length: > 0 } && Random.Shared.NextDouble() < ChatterChancePerCheck)
					effects.Add(new WorldTickEffect(entity, WorldTickEffectType.NpcChatter));

				// A detection bark is not on that clock. The crier greets a player he has noticed arrive, so the cue
				// is the arrival itself - one line per player per approach, addressed at them by name.
				if (entity.Presentation.GreetingLines is { Length: > 0 })
					DetectGreetings(zone, entity);

				// A creature's aura lands on the players round it while it fights, and for its whole life on a creature a
				// cast left behind.
				if (entity.Kit?.Aura is { } aura && (entity.InCombat || entity.DespawnAt != null))
				{
					entity.AuraCooldown -= deltaSeconds;
					if (entity.AuraCooldown <= 0)
					{
						entity.AuraCooldown += aura.CycleSeconds;
						effects.Add(new WorldTickEffect(entity, WorldTickEffectType.NpcAuraPulse));
					}
				}

				// So does what the buff of its last cast does, for as long as that buff runs.
				if (entity.BuffPulses is { } pulses)
				{
					var wait = pulses.Wait - deltaSeconds;
					if (!entity.InCombat || entity.IsDead)
						entity.BuffPulses = null;
					else if (wait > 0)
						entity.BuffPulses = pulses with { Wait = wait };
					else
					{
						effects.Add(new WorldTickEffect(entity, WorldTickEffectType.NpcBuffPulse));
						entity.BuffPulses = pulses.Left > 1 ? (pulses.Pulse, pulses.Left - 1, wait + pulses.Pulse.CycleSeconds) : null;
					}
				}

				// A raid boss's line to each player who comes near it, before its fight.
				if (entity.Kit?.Script?.Approach is { } approach && entity.BossFight == null)
					DetectApproaches(zone, entity, approach);

				// Companion follow: a "released" NPC (e.g. Casilda after her rescue) follows its leader - step toward
				// them and broadcast a MoveTask each step (ungated; not combat), the server-driven incremental
				// follow retail uses. Takes priority over patrol/aggro/leash. Clears when the leader leaves the zone
				// or logs out.
				if (entity.FollowTargetHandle is { } followTargetHandle)
				{
					StopPerforming(entity);
					// The leader may be an NPC: an ambient formation-follow is one creature bound to another
					// creature's movement. A dead NPC leader does drop the binding - a formation has nothing to hold
					// onto once its leader is a corpse.
					if (!zone.TryGet(followTargetHandle, out var leader) || (!leader.IsPlayer && leader.IsDead))
					{
						entity.FollowTargetHandle = null;
						if (entity.FormationBoundTo != null || entity.EscortFacing)
						{
							// An escort is never Moving, so EndMove below sends nothing: stand her down where she is,
							// releasing the client's bind to a leader who has gone.
							entity.MoveFrom = entity.Position;
							entity.MoveTo = null;
							entity.FormationBoundTo = null;
							entity.EscortFacing = false;
							effects.Add(new WorldTickEffect(entity, WorldTickEffectType.NpcStopped));
						}

						EndMove(entity, true);
						continue;
					}

					// A pet fights for its owner before it follows them; with nothing to fight it falls through to the
					// follow below.
					if (entity.OwnerHandle != null && leader.IsPlayer && TickPet(zone, entity, leader))
						continue;

					// Anything following a player - an escort like Casilda, or a pet - takes the escort follow: bound to
					// the player once, walked by the client, re-bound whenever the client may have lost it, and stood
					// down to face the player once they stop. A pet holds its own slot behind them (FollowOffset).
					//
					// An ambient formation follower steps toward a slot of its own instead, and for the same reason
					// retail spreads them: the four `Black Dragon Guard Patroller`s behind one captain each hold their
					// own corner of a 3x3 grid rather than standing in his back.
					var inFormation = !leader.IsPlayer;
					if (!inFormation)
					{
						TickEscort(entity, leader);
						continue;
					}

					var (ox, oz) = inFormation
						? FollowFormationOffset(entity.Handle)
						: (0f, 0f);
					var stop = inFormation
						? PetFollowSlotStop
						: FollowStopRange;
					var fdx = leader.Position.X + ox - entity.Position.X;
					var fdz = leader.Position.Z + oz - entity.Position.Z;
					var fdist = MathF.Sqrt(fdx * fdx + fdz * fdz);
					if (fdist > stop)
						StepAndStream(entity, fdx, fdz, fdist, stop, WorldTickEffectType.NpcFollow, leader);
					else
						// Caught up: let the segment in flight finish (it ends at the slot, facing the leader) but send no
						// StopIIR.
						//
						// A follower oscillates around FollowStopRange for as long as the player is walking - out of
						// range, step, back in range - so a Stop here would fire on every oscillation. Retail's
						// stream is bursts of Moves with no Stop between them (52 moves to 7 stops across the whole
						// capture, and none inside a burst); each Stop halts the client's walk and the next Move
						// restarts it, which plays the halt animation over and over while the server keeps
						// repositioning her.
						//
						// The Stop belongs to the follow ending - the leader-gone branch above still sends one - not
						// to her briefly catching up. With the task bound to the leader (mode-08) the client holds
						// its own position near them anyway.
						EndMove(entity, false);
					continue;
				}

				if (entity.Vitals == null)
					continue;

				// Scripted encounter: a lure is a harmless NPC that watches for an approaching player and, at two
				// measured distances, cries out and then swaps itself for a boss. Checked before the aggro block
				// because a lure is not hostile and would otherwise never look at players at all.
				if (entity.Presentation.EncounterBossTemplateId != null)
				{
					var approaching = NearestPlayerInRange(zone, entity, MathF.Max(entity.Presentation.EncounterBarkRadius, entity.Presentation.EncounterTriggerRadius), sight: false);
					if (approaching != null)
					{
						var edx = approaching.Position.X - entity.Position.X;
						var edz = approaching.Position.Z - entity.Position.Z;
						var edist = MathF.Sqrt(edx * edx + edz * edz);

						// The trigger wins when both are satisfied - a player who arrives inside the inner radius in
						// one step should spring the trap, not merely be shouted at.
						if (edist <= entity.Presentation.EncounterTriggerRadius)
						{
							effects.Add(new WorldTickEffect(entity, WorldTickEffectType.EncounterTrigger, approaching));
							continue; // the lure is about to be replaced; skip the rest of its tick
						}

						if (!entity.Presentation.EncounterBarked && edist <= entity.Presentation.EncounterBarkRadius)
						{
							entity.Presentation.EncounterBarked = true;
							effects.Add(new WorldTickEffect(entity, WorldTickEffectType.EncounterBark, approaching));
						}
					}
				}

				// Only hostile NPCs (mobs) aggro; talk-to NPCs (quest-givers/vendors) never attack.
				//
				// Being hit aggros too, not just proximity: `NearestPlayerInRange` alone would engage only someone
				// who walks inside its sight range, so a player attacking from further out - any ranged attack, and
				// any spell - would hit a mob that never engages, and an unengaged mob takes the `target == null`
				// branch below and revives to full.
				// Initiation and retaliation are separately gated. `Aggressive` decides whether walking past is
				// enough; `Hostile` alone is enough to fight back once hit, so a passive NPC (the Town Crier) is
				// unprovoked rather than inert - attack him and he still defends himself.
				//
				// A neutral (yellow) NPC never initiates but does fight back, the same as a passive hostile one. Retail
				// shows it across the captures: the player hit Spotted Snake, Guard of Acheron and Saddur, all
				// disposition 2, and each struck back (25, 28 and 30 hits on the player). Neutral stays out of
				// `Hostile` because that flag is also the splash and cleave target filter, which must not pull a
				// bystander into a fight; only being hit directly does.
				// A raid boss's fight runs on its own clock: the lines and waves its script times from the pull.
				if (entity is { BossFight: { } fight, Kit.Script: { } script })
				{
					fight.Advance(script, deltaSeconds, entity.BossSteps);
					fight.AdvanceHealth(script, HealthPercent(entity), deltaSeconds, entity.BossSteps);

					if (script.NextForm is { AfterSpellBaseId: null } form && !fight.FormChanged && HealthPercent(entity) <= form.BelowHealthPercent)
					{
						fight.FormChanged = true;
						entity.BossSteps.Enqueue(new BossStep.NextForm());
					}

					if (entity.BossSteps.Count > 0)
						effects.Add(new WorldTickEffect(entity, WorldTickEffectType.BossScriptSteps));
				}

				// This only says who would start a fight. Whom the creature then fights is its threat list's top.
				var target = entity.Hostile
					? (entity.Aggressive
						? NearestPlayerInRange(zone, entity, entity.SightRange)
						: null) ?? RecentAttackerOf(zone, entity)
					: entity.Disposition == WorldEntity.DispositionNeutral
						? RecentAttackerOf(zone, entity)
						: null;
				target = MostHated(zone, entity, target);

				// A world boss that executes its heralds goes after them first, nearest first, whoever is near it
				// (WorldBossEvent.ExecutesHeralds). Turning from the last of them to a player is its real engage, so the
				// player is then sent the aggro the herald never was.
				if (zone.WorldBoss is { Event.ExecutesHeralds: true } run && run.Boss == entity.Handle)
				{
					if (NextHeraldToExecute(zone, entity) is { } herald)
						target = herald;
					else if (target is { IsPlayer: true } && entity is { InCombat: true, AggroTarget: null })
					{
						entity.AggroTarget = target;
						// A null AggroTarget also follows a player's death while a pet held the boss (TurnOn), and the next
						// player may have been told already.
						if (!entity.AggroSentTo.Contains(target))
						{
							entity.AggroSentTo.Add(target);
							effects.Add(new WorldTickEffect(entity, WorldTickEffectType.NpcEnterCombat, target));
						}
					}
				}

				// A creature that owes a finisher goes after the target its mark landed on, and neither casts nor swings
				// until it strikes. The mark runs out on its own clock whether or not anyone is in sight.
				var executing = TickExecution(zone, entity, deltaSeconds);
				if (executing && zone.TryGet(entity.Execution!.VictimHandle, out var marked))
					target = marked;

				// The last player standing is under the room: the fight waits for them where it is.
				if (target == null && entity is { InCombat: true, BossFight: not null } && zone.Sacrifice is { Stage: SacrificeStage.Below })
				{
					AbortCast(zone, entity);
					EndMove(entity, true);
					continue;
				}

				// A rooted creature fights from its spawn and takes none of the movement below: no chase, no leash, no
				// wander, no walk home.
				if (entity.Rooted)
				{
					TickRooted(zone, entity, target);
					continue;
				}

				// Once in a fight it keeps the player it is fighting. The pick above is the rule for starting one - sight
				// range, the vertical band, line of sight, the grey-level gap - and re-run every tick it dropped a player
				// on the first tick any of those failed: a step down off a bridge, a pillar between them, a grey mob
				// unhit for NpcIrritationForgetSeconds. Retail's mobs do not let go like that (`--report aggro-drops`): in
				// every release of a living player across the corpus, the player had not hit the mob for at least 12 s,
				// and the mob was typically at its chase radius. A fight ends on the leash below, the player's death or
				// vanishing, or the player leaving the zone.
				if (target == null && entity.InCombat && entity.AggroTarget is { Invisible: false, Vitals.IsDead: false } held
				    && zone.TryGet(held.Handle, out _))
					target = held;

				var homeDx = entity.Route.SpawnPosition.X - entity.Position.X;
				var homeDz = entity.Route.SpawnPosition.Z - entity.Position.Z;
				var homeDist = MathF.Sqrt(homeDx * homeDx + homeDz * homeDz);

				// Leash: once led too far from its territory, disengage and keep returning home until arrived (ignoring
				// re-aggro) so a player hovering at the edge cannot ping-pong it. A returning NPC runs back, walker or
				// not (WorldEntity.CurrentMovementMode), then heals to full on arrival. Territory is spawn plus - for a
				// patroller - its route; measured against spawn alone, the wander and this check would fight over every
				// far anchor.
				// The player it was fighting is dead: with nobody left on its list the fight is won, so it goes home instead
				// of standing over the body until the player revives beside it and is picked up again. Its grudge goes too,
				// or RecentAttackerOf would re-engage the revived player from across the clearing.
				if (entity.AggroTarget is { Vitals.IsDead: true } || IsDeadPlayer(zone, entity.LastAttackerHandle))
				{
					if (IsDeadPlayer(zone, entity.LastAttackerHandle))
						entity.LastAttackerHandle = null;
					if (target == null && homeDist > NpcMeleeRange)
						entity.Route.Returning = true;
				}

				var wasReturning = entity.Route.Returning;
				if (!entity.Roams && entity.Route.BeyondLeash(entity.Position, homeDist, entity.Kit?.Leash ?? NpcLeashRange))
					entity.Route.Returning = true;

				// De-aggro return: when an NPC loses its target (the player left aggro range) while away from its
				// spawn, walk it back home instead of leaving it standing where the chase ended. Patrollers are
				// exempt - their route drives them; everyone else returns to origin (then heals on arrival, below).
				//
				// After NpcChaseDeaggroDelaySeconds, not immediately - retail's own `AIDefaults_ChaseDeaggroDelayTime`.
				// The mob holds its ground for the delay first, so a player who steps out of aggro range and straight
				// back in is one engagement rather than a chase, a turn for home, and a fresh aggro. The stamp is
				// cleared the moment it has a target again, so the delay only ever measures an uninterrupted absence.
				//
				// One that fought within NpcMeleeRange of its spawn still owes the last step back, after the same delay.
				var settle = false;
				if (target != null)
					entity.Route.TargetLostAt = null;
				else if ((homeDist > NpcMeleeRange || entity.HomeStepDue) && !entity.Route.Patrols && !entity.Route.Returning)
				{
					entity.Route.TargetLostAt ??= DateTimeOffset.UtcNow;
					if ((DateTimeOffset.UtcNow - entity.Route.TargetLostAt.Value).TotalSeconds >= NpcChaseDeaggroDelaySeconds)
					{
						if (homeDist > NpcMeleeRange)
							entity.Route.Returning = true;
						else
							settle = true;
					}
				}

				if (entity.Route.Returning)
				{
					AbortCast(zone, entity); // a caster turning for home calls its cast off
					// Turning for home switches a walker to run. Leaving combat says so with the mode update that
					// sheathes the weapon; one that had already left (the de-aggro delay) is told on its own, or the
					// client walks it home while the model runs it.
					if (!wasReturning && !entity.InCombat && entity.CurrentMovementMode != entity.MovementMode)
						effects.Add(new WorldTickEffect(entity, WorldTickEffectType.NpcExitCombat));
					SetCombat(entity, false); // disengaged: sheathe the weapon while running home
					entity.ArmAttackCooldown(NpcAttackInterval);
					entity.Route.RouteInterrupted = true; // walked off its beat - rejoin at the nearest waypoint after
					if (homeDist > NpcMeleeRange)
					{
						// The walk home also descends to the spawn's altitude. Movement otherwise keeps the entity's
						// current Y ("keep terrain Y"), which is right for a chase (the ground under the path) but
						// wrong here - the stray Y is whatever height it was led/wandered to, so the NPC would walk
						// the whole way home at that altitude and arrive floating above its spawn.
						StepAndStream(entity, homeDx, homeDz, homeDist, 0f, WorldTickEffectType.NpcMove, null!, entity.Route.SpawnPosition.Y);
						continue;
					}

					// It is still running home until the last step is walked. The client paces that step off the movement mode,
					// so the mode must not go back to a walk under it.
					if (!entity.Route.Patrols && StepHome(entity))
						continue;

					entity.Route.Returning = false;
					// A walker ran home; the mode update that sheathed it said run, so tell viewers it walks again.
					if (entity.CurrentMovementMode != entity.RunsFromWalk(true))
						effects.Add(new WorldTickEffect(entity, WorldTickEffectType.NpcExitCombat));
					// Home again - plant the spawn's altitude. The walk down closes the height gap in proportion to
					// the horizontal one, but it stops NpcMeleeRange short of the spawn, so that same fraction of the
					// gap would be left standing. Arriving is the point to be exact about it.
					entity.Position = new Vector3(entity.Position.X, entity.Route.SpawnPosition.Y, entity.Position.Z);
					entity.Vitals.ReviveToFull(); // home again
					if (entity.Route.Patrols)
						EndMove(entity, true); // its wander or beat takes over: stop once the last segment is walked
					continue;
				}

				if (target == null)
				{
					AbortCast(zone, entity);
					SetCombat(entity, false); // no target in range: disengage and sheathe
					entity.ArmAttackCooldown(NpcAttackInterval); // re-aggro should not swing instantly
					TickIdle(entity, homeDist);

					// A route walker resumes its beat here, and must not be stopped first - EndMove would close its
					// move stream every idle tick. It keeps one continuous walk instead, so the stop below is
					// for the wander and the chase, which genuinely end.
					if (entity.Route.WalksRoute)
					{
						if (entity.Vitals.Health < entity.Vitals.MaxHealth && !entity.InCombatWithin(NpcAntiWhittleSeconds))
							entity.Vitals.ReviveToFull();

						WalkRoute(entity);
						continue;
					}

					EndMove(entity, true); // stop if mid-chase
					// Disengaged with no one in range: heal back to full so it cannot be whittled from out of range.
					//
					// Only once the fight is genuinely over - "nobody stands next to me" is not the same as "nobody
					// is fighting me", and a mob shot from range must not heal between hits. NpcAntiWhittleSeconds
					// after the last hit is the test; keeping the mob chasing is a shorter, separate clock.
					if (entity.Vitals.Health < entity.Vitals.MaxHealth && !entity.InCombatWithin(NpcAntiWhittleSeconds))
						entity.Vitals.ReviveToFull();
					// A segment still in flight - a wander hop, or the end of a chase that has just let go - is being
					// walked at the top of the tick; the next hop waits for it.
					if (entity.SegmentEnd != null)
						continue;

					if (settle && StepHome(entity))
						continue;

					// Retail wander (capture-verified): a beach NPC drifts with a single short 2-point move to a
					// nearby anchor every ~25-60s - not a continuous client-walked route. The one segment is broadcast
					// up front and the client walks it at its own pace, the model alongside it (AdvanceSegment).
					if (entity.Route.Patrols && entity.Route.TickPatrolCycle(deltaSeconds) && !entity.Presentation.Performing)
					{
						// Ambient anti-stacking: an area-managed pool member (SpawnAreaId set) avoids drifting onto a
						// point another live entity already occupies (within ~2u, matching FreeAmbientPoint), so a pool
						// spreads across its area instead of piling up. Captured patrols (no SpawnAreaId) keep their route.
						Func<Vector3, bool>? occupied = entity.SpawnAreaId == null
							? null
							: pt =>
							{
								foreach (var other in zone.Entities)
								{
									if (ReferenceEquals(other, entity) || other.IsDead || other.IsLoot)
										continue;

									// A member still walking a hop is claiming where the hop ends.
									var at = other.SegmentEnd ?? other.Position;
									var odx = at.X - pt.X;
									var odz = at.Z - pt.Z;
									if (odx * odx + odz * odz < 4f)
										return true;
								}

								return false;
							};
						var hop = entity.Route.NextWanderPoint(entity.Position, occupied);
						entity.Route.ArmPatrolCycle();
						if (HorizontalDistance(entity.Position, hop) > 0.01f)
							EmitSegment(entity, hop, WorldTickEffectType.NpcMove, null, timed: false); // one untimed hop, paced by the client
					}

					continue;
				}

				// Engaged: a target is in aggro range and the mob is not leashing home. Draw the weapon on the
				// transition (the captured combat-mode stat) before the chase/swing, mirroring retail - the stat-20
				// update lands the tick the mob acquires its target, while it is still closing the distance. The
				// target rides the effect so the broadcaster can also push the aggro (HateList/ThreatLevel).
				// A fresh engagement calls the mob's allies in; one already fighting has called them already.
				if (!entity.InCombat && target.IsPlayer)
					CallForHelp(zone, entity, target);
				if (entity.Kit != null)
					EngageWithKit(zone, entity, target); // its minions, on the first lock
				SetCombat(entity, true, target);
				if (!executing)
					TurnOn(zone, entity, target);
				entity.Route.RouteInterrupted = true; // a chase leaves the beat; the walk rejoins at the nearest waypoint

				// Chase: if the target is beyond melee range, step toward it (horizontal plane; keep terrain Y). The move
				// is broadcast in retail-sized segments (StepAndStream throttle) so the client interpolates the run up
				// to the player smoothly; it swings once it arrives in melee range.
				// Each attacker chases its own slot on a ring around the target, not the target's exact point;
				// without the offset every attacker solves for the same sphere and they settle inside one body's
				// worth of space (five Tortage Pirates measured 0.03u-0.46u apart in-client, a distance retail
				// produces in 0.9% of cases).
				//
				// The geometry is retail's, measured rather than designed (`--report melee-crowd`, 25,638 NPC-NPC
				// pairs over 75 captures). Take each crowd's closest walking pair and divide it by the ring factor
				// `2*R*sin(pi/N)`, and the radius it implies is the same for every crowd size - 1.05, 1.03, 1.06,
				// 0.96, 1.08 for crowds of four to eight. That constancy is the finding: mobs packing in
				// opportunistically would imply a radius that falls away with N, and a ring is what holds it flat.
				var (slotX, slotZ) = AttackerSlotOffset(entity, target);
				var dx = target.Position.X + slotX - entity.Position.X;
				var dz = target.Position.Z + slotZ - entity.Position.Z;
				var horizontal = MathF.Sqrt(dx * dx + dz * dz);

				// The walk aims at the slot; the range check must still measure the target. They differ by up to
				// the ring radius, so reusing the slot distance would let a mob swing from out of range on one side
				// of the ring and refuse a legitimate swing on the other.
				var toTargetX = target.Position.X - entity.Position.X;
				var toTargetZ = target.Position.Z - entity.Position.Z;
				var targetDistance = MathF.Sqrt(toTargetX * toTargetX + toTargetZ * toTargetZ);

				// A kit caster casts whenever a cast is ready and the target is in its range, approach or not, and stands
				// still for it: the walk in flight is finished and stopped, and it turns to its target.
				if (!executing && TickCasts(zone, entity, target, targetDistance))
				{
					EndMove(entity, true);
					if (entity.FacingTargetHandle != target.Handle && entity.SegmentEnd == null)
					{
						entity.FacingTargetHandle = target.Handle;
						effects.Add(new WorldTickEffect(entity, WorldTickEffectType.NpcFaceTarget, target));
					}

					continue;
				}

				// A shielded boss stands where it is and strikes no one until its shield is down.
				if (entity.Shielded && entity.Kit is not { MovesShielded: true })
				{
					EndMove(entity, true);
					continue;
				}

				// How close this creature needs to be to attack, and how close it therefore walks. A melee mob keeps
				// the measured pair: swing range 3u, walk into contact at 1.5u so it visibly closes instead of
				// stopping a swing away. An archer stops at its weapon's own `Attack Range` - 17.5u for every
				// captured bow against a melee weapon's 2.0 - because a bow carrier walked into contact range fights
				// like a melee mob.
				//
				// The stand-off is the weapon range less the client's own `TWK_RangeCheckSlack` (1.25), so the shot
				// is inside range rather than exactly on the boundary, where a step of player movement would break
				// it and restart the approach.
				//
				// A pure caster (CreatureKit.StandOff) stands off the same way, at its longest cast's range.
				var standOff = entity.Kit is { StandOff: true, Casts.Count: > 0 };
				var holdRange = standOff
					? entity.Kit!.CastRange
					: entity.AttackRange;
				var attackRange = entity.RangedAttacker || standOff
					? holdRange
					: NpcMeleeRange;
				var walkTo = entity.RangedAttacker || standOff
					? MathF.Max(NpcContactRange, holdRange - RangeCheckSlack)
					: NpcContactRange;

				// A melee mob with too much height between it and its target is not in reach of it, however close on the
				// flat (NpcMeleeVerticalReach): it chases on, and the chase aims at the target's height (StepAndStream).
				if (!entity.RangedAttacker && !standOff && MathF.Abs(target.Position.Y - entity.Position.Y) > NpcMeleeVerticalReach)
					targetDistance = float.PositiveInfinity;

				// Already in attack range it holds its ground and lets the face bind below turn it, rather than shuffling
				// to its ring slot every time the target moves. Those shuffles are short walks that reverse the last one
				// (28 of the 36 reversals in one ape fight were under 3u), and a reversal made in combat starts the
				// client's walk-back, which a creature with no walk-back animation cannot play: the client logs
				// "HACK_WalkBackStart but animation is empty", the ape stalls, and the next segment snaps it. A walk
				// already in flight still finishes, so an approach still ends on the ring.
				if (entity.SegmentEnd == null)
					entity.FanningOut = false; // the sidestep has landed

				var chasing = (horizontal > walkTo || float.IsPositiveInfinity(targetDistance)) && targetDistance > attackRange;
				if (!chasing)
				{
					entity.ChaseStuckSeconds = 0;
					entity.ChaseAnchor = entity.Position;
				}

				if (chasing)
				{
					entity.FanningOut = false;
					StepAndStream(entity, dx, dz, horizontal, walkTo, WorldTickEffectType.NpcMove, target);
					entity.FacingTargetHandle = null; // the walk replaced the bind on the client: bind again on arrival

					// A chaser that gets nowhere - no route, the straight walk held at an edge, shuffling in place - gives
					// up after retail's chase de-aggro delay and walks home. It keeps its target for as long as the leash
					// allows, and the leash measures how far it has come, so without this a mob boxed in short of its
					// target stood there for as long as the player stayed out of reach. Progress is its own movement
					// (ChaseStuckDistance), not its target's distance: a mob keeping pace with a running player is moving.
					if (GotNowhere(entity, deltaSeconds))
						entity.Route.Returning = true;
				}
				// In swing range but standing inside another mob: one sidestep to the nearest free spot on the rings
				// around the target, then it holds again. Only once the step it is on has landed, so the spots the
				// others are walking to count as taken. With every spot in reach taken it stays where it is and
				// overlaps - a crowd bigger than the rings hold packs in rather than wandering off the fight.
				else if (!entity.RangedAttacker && !standOff && entity.SegmentEnd == null
				         && FanOutSpot(zone.Entities, entity, target,
					         to => _nav == null || _nav.CanWalk(entity.MapId, entity.Position, to)) is { } spot)
				{
					var sx = spot.X - entity.Position.X;
					var sz = spot.Z - entity.Position.Z;
					StepAndStream(entity, sx, sz, MathF.Sqrt(sx * sx + sz * sz), 0f, WorldTickEffectType.NpcMove, target);
					entity.FanningOut = entity.SegmentEnd != null;
					entity.FacingTargetHandle = null;
				}
				else
					// In position: the last approach segment ends at the slot (no StopIIR -
					// the swing/combat-mode draw plants it).
					EndMove(entity, false);

				// In attack range of the target: bind its facing to it, once - after this tick's walk segment, if any, so
				// the bind is the task the client is left holding. The walk only ever pointed the mob along its last
				// segment, so a player who stepped round it was swung at by a mob facing the old way. The client keeps a
				// mode-8 task's NPC turned toward the bound entity on its own. Measured on the target rather than on the
				// ring slot the mob walks to, because a mob is in range - and swinging - before it reaches its slot.
				//
				// Held while the client is still walking up: the bind replaces the walk in flight, so sent the moment the
				// server's model arrives it cuts the client's approach short and the NPC jumps the rest of the way.
				if (targetDistance <= attackRange && entity.FacingTargetHandle != target.Handle
				    && entity.SegmentEnd == null)
				{
					entity.FacingTargetHandle = target.Handle;
					effects.Add(new WorldTickEffect(entity, WorldTickEffectType.NpcFaceTarget, target));
				}

				if (targetDistance > attackRange || entity.FanningOut)
				{
					entity.WindUpAttack(deltaSeconds); // out of range or sidestepping: wind the swing up for arrival
					continue;
				}

				// In range and between casts: a pure caster waits for its next cast rather than swinging, and a world boss
				// waits for its mark rather than swinging at a herald (a swing lands only on a player or a pet).
				if (standOff || !(target.IsPlayer || target.IsCombatPet) || executing || entity.Shielded)
					continue;

				if (entity.TickAttackReady(deltaSeconds, NpcAttackInterval))
					// A caster NPC casts a spell on the same cadence; everyone else swings.
				{
					effects.Add(new WorldTickEffect(entity, entity.IsCaster
						? WorldTickEffectType.NpcCast
						: WorldTickEffectType.NpcAttack, target));
				}
			}

			return effects;

			// Flips an NPC's combat-engaged state and, on the transition, queues the combat-mode effect the broadcaster
			// turns into the stat-20 weapon draw/sheathe. No-op when already in that state, so it fires once per
			// engage/disengage.
			void SetCombat(WorldEntity e, bool inCombat, WorldEntity? target = null)
			{
				if (e.InCombat == inCombat)
					return;

				if (inCombat)
					EndIdle(e); // before the aggro goes out, as retail orders the pull
				e.InCombat = inCombat;
				if (inCombat)
					StopPerforming(e); // on its feet before it draws
				e.HomeStepDue |= inCombat && !e.Route.Patrols;
				e.FacingTargetHandle = null; // a fresh engage, or none: re-bind on the next arrival
				// Engaging remembers the player it hated, and disengaging hands that player to the exit effect so the
				// broadcaster can release the aggro it pushed on engage.
				if (inCombat)
				{
					e.AggroTarget = target is { IsPlayer: true } ? target : null;
					if (e.AggroTarget != null)
						e.AggroSentTo.Add(e.AggroTarget);
				}
				else
				{
					target = e.AggroTarget;
					e.AggroTarget = null;
					e.AggroSentTo.Remove(target!);
					foreach (var other in e.AggroSentTo)
						effects.Add(new WorldTickEffect(e, WorldTickEffectType.NpcAggroReleased, other));
					e.AggroSentTo.Clear();
					e.ForgetThreat();
				}

				effects.Add(new WorldTickEffect(e, inCombat
					? WorldTickEffectType.NpcEnterCombat
					: WorldTickEffectType.NpcExitCombat, target));

				// Each cast starts a fight on its FirstSeconds cooldown: a creature's opener comes as retail times it
				// after the pull, not the moment it engages. A cast still cooling from the last fight keeps its clock.
				if (inCombat && e.Kit is { } kit)
				{
					foreach (var cast in kit.Casts)
						e.CastCooldowns.TryAdd(cast, cast.OpeningCooldown);
					if (kit.Aura is { } aura && e.DespawnAt == null)
						e.AuraCooldown = aura.FirstSeconds;
				}

				// A raid boss's pull starts its fight and its pull line. The fight ending with the boss alive - the raid
				// dead or led off - takes its adds away and puts every cast back on its opener, so the next pull plays
				// the same.
				if (e.Kit?.Script is { } bossScript)
				{
					if (inCombat)
					{
						e.BossFight = new BossFight();
						if (bossScript.PullLine is { } pullLine)
							QueueBossStep(e, new BossStep.Speak(pullLine));
						if (bossScript.Doors is { ShutOnPull.Count: > 0 })
							QueueBossStep(e, new BossStep.Pulled());
					}
					else if (e.BossFight != null)
					{
						e.BossFight = null;
						e.CastCooldowns.Clear();
						e.CastsMade.Clear();
						e.KitPhase = 0;
						if (bossScript.WipeLine is { } wipeLine)
							QueueBossStep(e, new BossStep.Speak(wipeLine));
						QueueBossStep(e, new BossStep.Reset());
					}
				}

				// Engaging opens the defender's shield rose (and arms its first shift); disengaging closes it, so a
				// fresh fight starts on a fresh distribution the way each captured engagement does.
				if (inCombat)
				{
					e.OpenShieldRose(Random.Shared);
					effects.Add(new WorldTickEffect(e, WorldTickEffectType.NpcShieldRose, target));
				}
				else
				{
					e.ShieldDistribution = 0;
				}
			}

			// What is left of a creature's health, in percent; whole for one with no vitals.
			static double HealthPercent(WorldEntity e)
			{
				return e.Vitals is { MaxHealth: > 0 } vitals ? vitals.Health * 100.0 / vitals.MaxHealth : 100;
			}

			// Turns a creature already fighting onto the one its list now puts first, which sends nothing: no captured
			// switch of target carries a hate or lock record. What a client is told is that the creature hates its player,
			// once, when they come onto the list. A player left behind stays on the list and in the fight, unless they died:
			// then they are let go here.
			//
			// While it fights a pet, the player it last turned on stays its AggroTarget, unless they have died.
			void TurnOn(Zone z, WorldEntity e, WorldEntity target)
			{
				if (!e.InCombat || target is { IsPlayer: false, IsCombatPet: false })
					return;

				if (target.IsPlayer)
				{
					e.AggroTarget = target;
					Tell(target); // a forced engage can hold it on a player who is not on the list
				}
				else if (e.AggroTarget is { Vitals.IsDead: true })
					e.AggroTarget = null;

				foreach (var handle in e.Threat.Handles)
				{
					if (z.TryGet(handle, out var hated) && hated is { IsPlayer: true, Vitals.IsDead: false })
						Tell(hated);
				}

				foreach (var gone in e.AggroSentTo.Where(p => p.Vitals is { IsDead: true } || !z.TryGet(p.Handle, out _)).ToList())
				{
					e.AggroSentTo.Remove(gone);
					effects.Add(new WorldTickEffect(e, WorldTickEffectType.NpcAggroReleased, gone));
				}

				void Tell(WorldEntity player)
				{
					if (e.AggroSentTo.Contains(player))
						return;

					e.AggroSentTo.Add(player);
					effects.Add(new WorldTickEffect(e, WorldTickEffectType.NpcHatesPlayer, player));
				}
			}

			// The player or pet this creature fights: the one a forced engage holds it on, else the top of its threat list,
			// else `noticed`, whom this tick's sight or a fresh hit gave it. Null when it has nobody. A rooted creature
			// cannot go after the top of its list, so it takes the most hated it can reach. A fight always opens on a
			// player, whose client is then told of it; a pet can take the creature from the next tick on.
			WorldEntity? MostHated(Zone z, WorldEntity e, WorldEntity? noticed)
			{
				e.Threat.Advance(deltaSeconds);
				if (noticed is { IsPlayer: true })
					e.Threat.Notice(noticed.Handle);
				else if (!e.InCombat)
				{
					e.ForgetThreat(); // it holds no grudge outside a fight
					return noticed;
				}

				// The dead and the departed are off the list for good; an invisible player is only passed over.
				foreach (var handle in e.Threat.Handles.Where(h => !z.TryGet(h, out var on) || on.Vitals is { IsDead: true }).ToList())
					e.Threat.Remove(handle);

				if (e.ForcedTarget is { } forced)
				{
					if (DateTimeOffset.UtcNow < forced.Until && Foe(forced.Handle) is { } held)
						return held;
					e.ForcedTarget = null;
				}

				var reach = e.Rooted ? e.Kit!.Casts.Count > 0 ? e.Kit.CastRange : NpcMeleeRange : float.PositiveInfinity;
				var top = e.Threat.Top(h => Foe(h) is { } p && HorizontalDistance(e.Position, p.Position) <= reach, e.AggroTarget?.Handle);
				return top is { } most ? Foe(most) : noticed;

				WorldEntity? Foe(uint handle)
				{
					return z.TryGet(handle, out var p) && p is { Invisible: false, Vitals.IsDead: false } && !p.IsUnder(e) && (p.IsPlayer || (p.IsCombatPet && e.InCombat)) ? p : null;
				}
			}

			// Queues a step of a raid boss's script for the broadcaster.
			void QueueBossStep(WorldEntity e, BossStep step)
			{
				e.BossSteps.Enqueue(step);
				effects.Add(new WorldTickEffect(e, WorldTickEffectType.BossScriptSteps));
			}

			// A rooted creature's tick (WorldEntity.Rooted). It never moves, so everything the mobile path does with
			// distance - chase, leash, de-aggro walk home - collapses into "is the target in reach from here". Out of
			// reach it holds its fire and waits; with no target it disengages where it stands.
			void TickRooted(Zone z, WorldEntity e, WorldEntity? target)
			{
				if (e.AggroTarget is { Vitals.IsDead: true } || IsDeadPlayer(z, e.LastAttackerHandle))
					e.LastAttackerHandle = null;

				var reach = e.Kit!.Casts.Count > 0 ? e.Kit.CastRange : NpcMeleeRange;

				// Once engaged it keeps the player it hates for as long as they stay in its reach. Its sight range is
				// shorter than its spit, and a player who stops hitting it to fight its Feeders is no longer a recent
				// attacker either; the mobile path closes that gap by chasing, which a rooted creature cannot. Retail
				// keeps spitting at that player.
				if (target == null && e.InCombat && e.AggroTarget is { Invisible: false, Vitals.IsDead: false } held
				    && z.TryGet(held.Handle, out _) && HorizontalDistance(e.Position, held.Position) <= reach)
					target = held;

				if (target == null)
				{
					AbortCast(z, e);
					SetCombat(e, false);
					if (e.Vitals.Health < e.Vitals.MaxHealth && !e.InCombatWithin(NpcAntiWhittleSeconds))
						e.Vitals.ReviveToFull();
					return;
				}

				// A fresh engagement calls its allies in, the same as the mobile path.
				if (!e.InCombat && target.IsPlayer)
					CallForHelp(z, e, target);
				EngageWithKit(z, e, target);
				TurnOn(z, e, target);
				if (e.FacingTargetHandle != target.Handle)
				{
					e.FacingTargetHandle = target.Handle;
					effects.Add(new WorldTickEffect(e, WorldTickEffectType.NpcFaceTarget, target));
				}

				var distance = HorizontalDistance(e.Position, target.Position);
				if (TickCasts(z, e, target, distance) || e.Kit.StandOff)
					return;

				if (distance > NpcMeleeRange || MathF.Abs(target.Position.Y - e.Position.Y) > NpcMeleeVerticalReach)
				{
					e.WindUpAttack(deltaSeconds); // out of reach: the wait winds the swing up, as the mobile path does
					return;
				}

				if (e.TickAttackReady(deltaSeconds, NpcAttackInterval))
					effects.Add(new WorldTickEffect(e, e.IsCaster
						? WorldTickEffectType.NpcCast
						: WorldTickEffectType.NpcAttack, target));
			}

			// The idle routine of a creature that has one and stands at its spawn with nobody to fight.
			void TickIdle(WorldEntity e, float fromHome)
			{
				if (e.Kit?.Idle is not { } routine || fromHome > NpcMeleeRange || e.SegmentEnd != null || e.Moving)
					return;

				(e.Idle ??= new IdleRun()).Advance(routine, e, deltaSeconds);
				if (e.IdleSteps.Count > 0)
					effects.Add(new WorldTickEffect(e, WorldTickEffectType.NpcIdleSteps));
			}

			void EndIdle(WorldEntity e)
			{
				if (e.Idle is not { } run)
					return;

				e.Idle = null;
				e.IdleSteps.Enqueue(run.Interrupt(e));
				effects.Add(new WorldTickEffect(e, WorldTickEffectType.NpcIdleSteps));
			}

			// The first lock on a player: for a creature whose kit has them, its minions - retail spawns the Flesheater's
			// two Lesser Feeders in the same frame as its LockedToChanged. Then engage.
			void EngageWithKit(Zone z, WorldEntity e, WorldEntity target)
			{
				if (!e.InCombat && target.IsPlayer && e.Kit?.Summon != null && !e.MinionsSummoned)
				{
					e.MinionsSummoned = true;
					effects.Add(new WorldTickEffect(e, WorldTickEffectType.NpcSummonMinions, target));
				}

				SetCombat(e, true, target);
			}

			// The cast half of a kit creature's tick: land or call off the cast in flight, else begin the longest-overdue
			// ready cast the target is in range of. True while it is casting - the cast began or is still running - so the
			// caller neither moves it nor swings.
			//
			// A cast is a timed pair: the begin when it fires and the complete, with the damage, CastSeconds later. It lives
			// on the entity so the complete lands on a later tick rather than with the begin, which would cut the cast
			// animation off. Each spell may begin again CycleSeconds after its last begin (its cast time, then its own
			// recast), and the kit's CastGapSeconds spaces any two casts apart, which is what leaves a mixed caster time
			// to swing.
			bool TickCasts(Zone z, WorldEntity e, WorldEntity target, float targetDistance)
			{
				var kit = e.Kit;
				if (kit is not { Casts.Count: > 0 })
					return false;

				foreach (var spell in e.CastCooldowns.Keys.ToList())
					e.CastCooldowns[spell] -= deltaSeconds;
				e.CastGapRemaining -= deltaSeconds;

				if (e.CastInFlight is { } inFlight)
				{
					// Aimed at someone who has gone (logged out, zoned, died) or who has walked out of the spell's reach:
					// the cast is called off rather than landed.
					// A cast on the caster itself lands wherever its target has gone: it needs no reach to anyone.
					if (!z.TryGet(inFlight.TargetHandle, out var aimedAt) || !(aimedAt.IsPlayer || aimedAt.IsCombatPet || aimedAt.RitualFor == e.Handle || inFlight.Cast.AtBoss) || aimedAt.Vitals is { IsDead: true }
					    || (!inFlight.Cast.OnSelf && HorizontalDistance(e.Position, aimedAt.Position) > inFlight.Cast.Range + RangeCheckSlack))
					{
						AbortCast(z, e);
						return false;
					}

					var channelled = inFlight.Cast.CastSeconds - inFlight.SecondsToLand;
					inFlight.SecondsToLand -= deltaSeconds;

					// A channelled summon drops a set every EverySeconds of the cast, counted from its begin, rather than
					// one when it lands.
					if (inFlight.Cast.Summon is { EverySeconds: > 0 } channel)
					{
						var reached = Math.Min(inFlight.Cast.CastSeconds - inFlight.SecondsToLand, inFlight.Cast.CastSeconds);
						for (var drops = (int)(reached / channel.EverySeconds) - (int)(channelled / channel.EverySeconds); drops > 0; drops--)
							foreach (var spot in SummonSpots(z, e, aimedAt, inFlight.Cast, channel))
								QueueBossStep(e, new BossStep.Summon(channel, spot, channel.FromBegin ? reached : 0));
					}

					// Every tick the channel passes a whole interval lands one pulse on the players round the caster; an interval that ends
					// with the cast lands none [V2: Blood Draw drains at 2.5 and 5.0 s of its 7.5].
					if (inFlight.Cast.ChannelPulse is { IntervalSeconds: > 0 and var every })
					{
						var reached = Math.Min(inFlight.Cast.CastSeconds - inFlight.SecondsToLand, inFlight.Cast.CastSeconds - 0.001);
						var most = inFlight.Cast.ChannelPulse.MaxCasts ?? int.MaxValue;
						for (var pulses = Math.Min(most, (int)(reached / every)) - Math.Min(most, (int)(channelled / every)); pulses > 0; pulses--)
							effects.Add(new WorldTickEffect(e, WorldTickEffectType.NpcChannelPulse));
					}

					if (inFlight.SecondsToLand > 0 && inFlight.BreaksAfter <= inFlight.Cast.CastSeconds - inFlight.SecondsToLand)
					{
						AbortCast(z, e);
						return true;
					}

					if (inFlight.SecondsToLand > 0)
						return true;

					e.CastInFlight = null;
					e.CastResolved = inFlight;
					effects.Add(new WorldTickEffect(e, WorldTickEffectType.NpcCastAttackComplete, aimedAt));
					if (inFlight.Cast.Line is { } line)
						QueueBossStep(e, new BossStep.Speak(line));
					if (inFlight.Cast.Execution is { } finisher)
						e.Execution = new PendingExecution(aimedAt.Handle, finisher);
					if (kit.SpentAfterCasts && kit.Casts.All(c => c.MaxCasts <= e.CastsMade.GetValueOrDefault(c)))
						e.DespawnAt = DateTimeOffset.UtcNow.AddSeconds(SpentDespawnSeconds);
					foreach (var summon in new[] { inFlight.Cast.Summon, inFlight.Cast.AlsoSummon })
						if (summon is { EverySeconds: <= 0, FromBegin: false })
						{
							var drawn = summon.OneOf.Count > 0 ? summon with { TemplateId = summon.OneOf[Random.Shared.Next(summon.OneOf.Count)] } : summon;
							foreach (var spot in SummonSpots(z, e, aimedAt, inFlight.Cast, summon))
								QueueBossStep(e, new BossStep.Summon(drawn, spot));
						}

					if (inFlight.Cast.HealsBossPercent > 0)
						QueueBossStep(e, new BossStep.HealBoss(inFlight.Cast.HealsBossPercent, inFlight.Cast.HitSpellId ?? inFlight.Cast.SpellBaseId));
					if (kit.Script?.NextForm is { AfterSpellBaseId: { } last } && last == inFlight.Cast.SpellBaseId && e.BossFight is { FormChanged: false } changing)
					{
						changing.FormChanged = true;
						QueueBossStep(e, new BossStep.NextForm());
					}

					return true;
				}

				// A boss's fight moving it on to a later cast set: a cast new to the set opens on its own clock.
				if (kit.PhaseAt(e.BossFight?.Seconds ?? 0, HealthPercent(e)) is var phase && phase > e.KitPhase)
				{
					e.KitPhase = phase;
					foreach (var cast in kit.CastsIn(phase).Except(kit.CastsIn(phase - 1)))
						e.CastCooldowns[cast] = cast.OpeningCooldown;
				}

				if (e.CastGapRemaining > 0)
					return false;

				CreatureCastAttack? next = null;
				var overdue = double.MaxValue;
				foreach (var cast in kit.CastsIn(e.KitPhase))
				{
					var cooldown = e.CastCooldowns.GetValueOrDefault(cast);
					var waits = kit.KeepsClock && next is { IsFiller: false } && cast.IsFiller;
					var jumps = kit.KeepsClock && next is { IsFiller: true } && !cast.IsFiller;
					if (cast.WhileShielded != e.Shielded || cooldown > 0 || targetDistance > CastReach(cast) || waits || (cooldown >= overdue && !jumps) || cast.MaxCasts <= e.CastsMade.GetValueOrDefault(cast)
					    || cast.HealthGate(e.CastsMade.GetValueOrDefault(cast)) < HealthPercent(e) || (cast.AtBoss && BossOf(z, e) == null))
						continue;

					next = cast;
					overdue = cooldown;
				}

				if (next == null)
					return false;

				// The cooldown it went on at its last begin, less what is left of it, is the time since that begin.
				var made = e.CastsMade.GetValueOrDefault(next);
				var action = next.ActionFor(made, made == 0 ? 0 : next.CooldownAfter(made) - overdue);
				e.CastsMade[next] = made + 1;
				e.CastCooldowns[next] = next.CooldownAfter(e.CastsMade[next]) + (kit.KeepsClock && next.IntervalSeconds != null ? Math.Max(overdue, -kit.LongestFillerSeconds) : 0);
				e.CastGapRemaining = kit.CastGapSeconds;
				foreach (var follower in kit.CastsIn(e.KitPhase))
					if (follower.After.FirstOrDefault(a => a.SpellBaseId == next.SpellBaseId && e.CastsMade[next] >= a.From && e.CastsMade[next] % a.Every == 0) is { } after)
						e.CastCooldowns[follower] = after.Seconds;

				if (next.EachPlayer)
				{
					foreach (var player in z.PlayersInRange(e.Position, next.Range).Where(p => p.Vitals is not { IsDead: true }).ToList())
					{
						e.InstantCasts.Enqueue(new PendingCast(player.Handle, ++e.AttackSwingCounter, next));
						effects.Add(new WorldTickEffect(e, WorldTickEffectType.NpcInstantCast, player));
					}

					return true;
				}

				if (next.AtBoss && BossOf(z, e) is { } boss)
					target = boss;
				else if (next.AtRandomPlayer)
				{
					var near = z.PlayersInRange(e.Position, next.Range).Where(p => p is { Invisible: false, Vitals: not { IsDead: true } } && !p.IsUnder(e)).ToList();
					if (near.Count > 0)
						target = near[Random.Shared.Next(near.Count)];
				}

				var begun = action == next.ActionId ? next : next with { ActionId = action };
				if (next.Variants.Count > 0)
				{
					var drawn = e.BossFight?.VariantsDrawn ?? [];
					var left = next.Variants.Except(drawn).ToList();
					var spell = left.Count > 0 ? left[Random.Shared.Next(left.Count)] : next.Variants[Random.Shared.Next(next.Variants.Count)];
					drawn.Add(spell);
					begun = begun with { SpellBaseId = spell };
				}

				e.CastInFlight = new PendingCast(target.Handle, ++e.AttackSwingCounter, begun)
				{
					SecondsToLand = next.CastSeconds,
					BreaksAfter = next.BreaksAfterSeconds.Count > 0 ? next.BreaksAfterSeconds[Random.Shared.Next(next.BreaksAfterSeconds.Count)] : null
				};
				effects.Add(new WorldTickEffect(e, WorldTickEffectType.NpcCastAttackBegin, target));
				if (next.Summon is { FromBegin: true } opening)
					foreach (var spot in SummonSpots(z, e, target, next, opening))
						QueueBossStep(e, new BossStep.Summon(opening, spot));
				return true;
			}

			// The living boss an add came in for.
			static WorldEntity? BossOf(Zone z, WorldEntity add)
			{
				return add.WaveOf is { } handle && z.TryGet(handle, out var boss) && boss is { IsDead: false } ? boss : null;
			}

			// The finisher a landed mark is owed (CastExecution): it strikes once the creature is in melee reach of its
			// target and the least time has run, and the mark runs out with no strike once its debuff has. True while
			// the finisher is still owed and on the tick it strikes, so the caller neither casts nor swings. The mark on
			// a target the strike left standing ends when its time does.
			bool TickExecution(Zone z, WorldEntity e, double dt)
			{
				if (e.Execution is not { } owed)
					return false;

				owed.Seconds += dt;
				var inZone = z.TryGet(owed.VictimHandle, out var victim);
				var alive = inZone && victim!.Vitals is not { IsDead: true };
				var marked = owed.Seconds < owed.Finisher.MarkCentiseconds / 100.0;
				if (owed.Struck)
				{
					// The strike's own handler ended the mark on a target it killed.
					if (alive && marked)
						return false;

					e.Execution = null;
					if (alive)
						effects.Add(new WorldTickEffect(e, WorldTickEffectType.NpcExecutionLapsed, victim!));
					return false;
				}

				if (alive && owed.Seconds >= owed.Finisher.EarliestSeconds && HorizontalDistance(e.Position, victim!.Position) <= NpcMeleeRange
				    && MathF.Abs(victim.Position.Y - e.Position.Y) <= NpcMeleeVerticalReach)
				{
					owed.Struck = true;
					effects.Add(new WorldTickEffect(e, WorldTickEffectType.NpcExecutionStrike, victim));
					return true; // the strike is this tick's swing
				}

				if (alive && marked)
					return true;

				e.Execution = null;
				if (inZone)
					effects.Add(new WorldTickEffect(e, WorldTickEffectType.NpcExecutionLapsed, victim!));
				return false;
			}

			// Where a landed cast's summons appear: see CastSummonPlace.
			static IEnumerable<Vector3> SummonSpots(Zone z, WorldEntity caster, WorldEntity target, CreatureCastAttack cast, CastSummon summon)
			{
				switch (summon.Place)
				{
					case CastSummonPlace.Target:
						return [target.Position];
					case CastSummonPlace.Players:
						return z.PlayersInRange(caster.Position, SummonPlayerReach, caster.Handle)
							.Where(p => p.Vitals is not { IsDead: true } && !p.IsUnder(caster))
							.OrderBy(_ => Random.Shared.Next())
							.Take(summon.Count)
							.Select(p => p.Position)
							.ToList();
					case CastSummonPlace.Spots when summon.Spots.Count > 0:
						var first = (caster.CastsMade.GetValueOrDefault(cast) - 1) * summon.Count;
						return Enumerable.Range(first, summon.Count).Select(i => summon.Spots[i % summon.Spots.Count]).ToList();
					case CastSummonPlace.NearestSpots:
						return summon.Spots.OrderBy(s => HorizontalDistance(s, caster.Position)).Take(summon.Count).ToList();
					default:
						return [caster.Position];
				}
			}

			// How near the target must be for a cast to be worth beginning: its range for a cast at the target; for a
			// burst round the caster, its radius, since one the target stands outside hits no one it is fighting; and
			// anywhere for any other cast on itself (a tactic, a summon, a storm aimed at a spot of the room).
			static float CastReach(CreatureCastAttack cast)
			{
				if (!cast.OnSelf || cast.LandsOnTarget)
					return cast.Range > 0 ? cast.Range : float.MaxValue;

				return cast is { Area: > 0, AreaCenter: null } ? cast.Area : float.MaxValue;
			}

			// Calls off a cast attack still in flight. The abort closes the cast on the client of the player it was aimed
			// at; a cast dropped without one leaves that client showing it in progress for good.
			void AbortCast(Zone z, WorldEntity e)
			{
				if (e.CastInFlight is not { } inFlight)
					return;

				e.CastInFlight = null;
				e.CastResolved = inFlight;
				if (z.TryGet(inFlight.TargetHandle, out var aimedAt) && (aimedAt.IsPlayer || aimedAt.IsCombatPet))
					effects.Add(new WorldTickEffect(e, WorldTickEffectType.NpcCastAttackAbort, aimedAt));
			}

			// Queues a detection bark for every player who has just walked into `e`'s greeting range, and forgets the
			// ones who have walked back out of it. This is the whole difference between a greeting and ambient chatter:
			// the cue is a player arriving, so the line lands as you walk up instead of being said to an empty street
			// on a clock that runs whether anyone is there or not.
			//
			// The forget range is deliberately wider than the greeting range: with one radius a player standing right on
			// the boundary would be greeted, forgotten and greeted again every few ticks. The gap is hysteresis, not a
			// second concept.
			void DetectGreetings(Zone z, WorldEntity e)
			{
				foreach (var player in z.PlayersInRange(e.Position, GreetingForgetRange, e.Handle))
				{
					if (Vector3.Distance(player.Position, e.Position) > GreetingRange)
						continue; // inside the forget band but not yet close enough to greet - leave the state alone

					if (e.Presentation.GreetedPlayers.Add(player.Handle))
						effects.Add(new WorldTickEffect(e, WorldTickEffectType.NpcGreeting, player));
				}

				if (e.Presentation.GreetedPlayers.Count == 0)
					return;

				// Forget anyone who has left the band (or the zone entirely), so their next approach greets again.
				e.Presentation.GreetedPlayers.RemoveWhere(handle => !z.TryGet(handle, out var p)
				                                       || Vector3.Distance(p.Position, e.Position) > GreetingForgetRange);
			}

			// Counts how long each player has stood within the boss's approach radius, speaks its approach line to a
			// player once that time is up, and forgets a player who goes beyond the forget radius, so a return hears it
			// again.
			void DetectApproaches(Zone z, WorldEntity e, BossApproach approach)
			{
				foreach (var player in z.PlayersInRange(e.Position, approach.Radius, e.Handle))
				{
					if (player.Vitals is { IsDead: true } || e.ApproachHeard.Contains(player.Handle))
						continue;

					var inside = e.ApproachSeconds.GetValueOrDefault(player.Handle) + deltaSeconds;
					if (inside < approach.AfterSeconds)
					{
						e.ApproachSeconds[player.Handle] = inside;
						continue;
					}

					e.ApproachSeconds.Remove(player.Handle);
					e.ApproachHeard.Add(player.Handle);
					QueueBossStep(e, new BossStep.SpeakTo(player.Handle, approach.Line));
				}

				foreach (var handle in e.ApproachSeconds.Keys.Concat(e.ApproachHeard).ToList())
				{
					if (z.TryGet(handle, out var p) && Vector3.Distance(p.Position, e.Position) <= approach.ForgetRadius)
						continue;

					e.ApproachSeconds.Remove(handle);
					e.ApproachHeard.Remove(handle);
				}
			}

			// Moves `e` toward (dx,dz), stopping `stopShort` of it, as a stream of retail-sized walk segments (up to
			// MoveBroadcastSegment). Each segment is sent as it starts and walked by the model alongside the client
			// (AdvanceSegment), so the two agree on where the NPC is throughout; the next is planned when it ends, or
			// sooner when the goal has moved, and then starts where the client has the NPC. `moveType` is NpcMove
			// (chase/return) or NpcFollow (companion); `target` rides the effect (the aggro/leader the broadcaster wants).
			void StepAndStream(WorldEntity e, float dx, float dz, float dist, float stopShort, WorldTickEffectType moveType, WorldEntity target, float? targetY = null)
			{
				var fresh = !e.Moving;
				e.Moving = true;
				e.StopPending = false;

				// A chase aims at its target's height, not its own: aimed at its own, the walk to a player on the City of
				// Tortage (4020) market walkway went to the ground beneath them, which the straight line reaches, so the
				// planner was never asked and the ramp never taken. A chaser already under its target, close on the flat,
				// still has the height to go, so it is not there yet, and it aims at its target's spot itself rather than
				// stopping short of it: short of it is its own spot raised to the walkway, which is in the air.
				var chase = targetY == null && target is not null;
				var goalY = targetY ?? (chase ? target!.Position.Y : e.Position.Y);
				var climb = chase && MathF.Abs(goalY - e.Position.Y) > NavGrid.ArriveHeight;
				var reach = climb ? dist : MathF.Max(0f, dist - stopShort);
				if (reach <= 1e-3f && !climb)
					return;

				var goal = dist > 1e-3f
					? new Vector3(e.Position.X + dx / dist * reach, goalY, e.Position.Z + dz / dist * reach)
					: new Vector3(e.Position.X, goalY, e.Position.Z);

				// A segment in flight is replaced only when it is worth a packet: a fresh move (a chase cutting a wander
				// hop short), or a goal that has moved well off the one it was aimed at, and not more often than
				// SegmentReaimSeconds, so a target strafing in place does not turn the stream into a per-tick flood.
				if (!fresh && e.SegmentEnd != null
				    && (e.SegmentAge < SegmentReaimSeconds || HorizontalDistance(goal, e.SegmentGoal) <= SegmentReaimDistance))
					return;

				// Something in the way: head for the next corner of a route round it instead, as retail's chasers do. The
				// segment ends at the corner (or MoveBroadcastSegment short of it), and the next one heads for the corner
				// after.
				if (SteerAround(e, goal, chase))
				{
					var corner = e.NavCorners![0];
					var cx = corner.X - e.Position.X;
					var cz = corner.Z - e.Position.Z;
					var toCorner = MathF.Sqrt(cx * cx + cz * cz);
					var leg = MathF.Min(MoveBroadcastSegment, toCorner);
					var legY = e.Position.Y + (corner.Y - e.Position.Y) * leg / toCorner;
					e.SegmentGoal = goal;
					EmitSegment(e, Grounded(e.MapId, new Vector3(e.Position.X + cx / toCorner * leg, legY, e.Position.Z + cz / toCorner * leg), legY),
						moveType, target, timed: true);
					return;
				}

				if (reach <= 1e-3f)
					return; // under its target with no route up: nowhere on the flat to walk to

				var length = MathF.Min(MoveBroadcastSegment, reach);
				var y = targetY is { } destY
					? e.Position.Y + (destY - e.Position.Y) * length / reach
					: e.Position.Y;
				// A chase samples the ground at the height it would be at on the straight line to its target, so one
				// toward a player standing on a rock lands on the rock's top, not on the ground hidden under it.
				var nearY = targetY == null && target is not null
					? e.Position.Y + (target.Position.Y - e.Position.Y) * MathF.Min(1f, length / dist)
					: y;
				var end = Grounded(e.MapId, new Vector3(e.Position.X + dx / dist * length, y, e.Position.Z + dz / dist * length), nearY);
				e.SegmentGoal = goal;

				// The straight walk is the fallback for a goal too close to plan for, one the planner found no route
				// to, and the end of a route that stops short. None of those may walk off an edge: on the City of
				// Tortage (4020) trench bridge each of them put pirates in the trench, where the client drops them
				// while the model, its snap borrowing the deck's height, still had them on top. It holds instead, and
				// tries again next tick as the target moves.
				//
				// Except a mob on its way home that can take no step at all (NavGrid.Boxed): stranded on a strip of the
				// City of Tortage (4020) market ramp's collision top, a drop on every side, the planner finds no route
				// and the hold kept it there for good. Walking off the drop is the way out, and the client is sent an
				// ordinary walk home; the walk carries the spawn's height, so the model lands at the bottom with it.
				if (_nav != null && _nav.FallsOff(e.MapId, e.Position, end) && !(e.Route.Returning && _nav.Boxed(e.MapId, e.Position)))
					return;

				EmitSegment(e, end, moveType, target, timed: true);
			}

			// An escort following a player has two modes, because neither client task does the whole job.
			//
			// - Formation (mode-07), while the player is on the move: the client walks her to a spot behind them at her
			//   own pace. The formation is sent once and nothing re-places her. But a
			//   formation holds its offset exactly, so up close she copies every strafe and turn the player makes.
			// - Facing (mode-8), once the player has stood still long enough for her to arrive: she stands where she is
			//   and only turns to face them, until they walk EscortReleaseDistance from where she stood down.
			//
			// The server never sees where the client has put her, so the model walks her to the formation spot itself, at
			// the speed the client walks her (WorldEntity.ClientSpeed), and the switch to facing happens once the model has
			// her on the spot and the player has been still for EscortSettleSeconds. The facing task carries a position the
			// client places her at, so it lands where she already is.
			void TickEscort(WorldEntity e, WorldEntity leader)
			{
				if (Vector3.DistanceSquared(leader.Position, e.EscortLeaderLast) > EscortLeaderStillEpsilon * EscortLeaderStillEpsilon)
					e.EscortLeaderStillSeconds = 0;
				else
					e.EscortLeaderStillSeconds += deltaSeconds;
				e.EscortLeaderLast = leader.Position;

				if (e.EscortFacing)
				{
					// A pet stays put while its own slot behind the owner is within PetSlotSlack of where it stands, so
					// a step, a strafe or a turn on the spot does not walk it; an escort goes by how far the player has
					// walked from where she stood down.
					if (e.OwnerHandle != null
						? HorizontalDistance(e.Position, EscortSpot(leader, FollowOffset(e))) <= PetSlotSlack
						: HorizontalDistance(leader.Position, e.EscortAnchor) <= EscortReleaseDistance)
						return; // still close: the client keeps it turned toward the player

					// The player has walked off: back into formation, bound from where she stands.
					e.EscortFacing = false;
					e.FacingTargetHandle = null;
					e.FormationBoundTo = leader.Handle;
					effects.Add(new WorldTickEffect(e, WorldTickEffectType.NpcFollow, leader));
					return;
				}

				// In formation. Bind it if the client does not hold it (first tick, or a viewer has just streamed her in).
				if (e.FormationBoundTo != leader.Handle)
				{
					e.FormationBoundTo = leader.Handle;
					effects.Add(new WorldTickEffect(e, WorldTickEffectType.NpcFollow, leader));
				}

				// The model walks to the same spot the client is walking her to.
				var spot = EscortSpot(leader, FollowOffset(e));
				var dx = spot.X - e.Position.X;
				var dz = spot.Z - e.Position.Z;
				var dist = MathF.Sqrt(dx * dx + dz * dz);
				if (dist > 0.01f)
				{
					StepToward(e, dx, dz, dist, deltaSeconds, 0f, null, e.ClientSpeed);
					SnapToGround(e);
				}

				if (e.EscortLeaderStillSeconds < EscortSettleSeconds || dist > EscortSettledDistance)
					return;

				// Settled: stand her down at the spot and bind her facing to the player instead.
				e.Position = new Vector3(spot.X, e.Position.Y, spot.Z);
				e.EscortFacing = true;
				e.EscortAnchor = leader.Position;
				e.FormationBoundTo = null;
				e.FacingTargetHandle = leader.Handle;
				effects.Add(new WorldTickEffect(e, WorldTickEffectType.NpcFaceTarget, leader));
			}

			// Sends the segment Position -> `end` and starts both walks on it: the client's on receipt, the model's
			// (AdvanceSegment) at the client's speed for this NPC. `timed` states the walk's duration on the wire; a
			// wander hop goes untimed, as retail's do.
			void EmitSegment(WorldEntity e, Vector3 end, WorldTickEffectType moveType, WorldEntity? target, bool timed)
			{
				StopPerforming(e);
				e.MoveSpeed = e.ClientSpeed;
				var seconds = e.MoveSpeed > 0f
					? HorizontalDistance(e.Position, end) / e.MoveSpeed
					: 0f;

				// A stop queued earlier this tick (the last move ended, and the client has walked it out) is moot now this
				// walk replaces it - and harmful: the broadcaster builds the stop after the tick from MoveEnd, which is
				// about to be this segment's end, so the client would be put at the end of a walk it has not started and
				// then snapped back to its start.
				effects.RemoveAll(x => x.Type == WorldTickEffectType.NpcStopped && ReferenceEquals(x.Entity, e));
				e.StopPending = false;

				e.MoveFrom = e.Position; // the segment the broadcaster sends (MoveFrom -> MoveTo)
				e.MoveTo = end; // pinned: the model moves on before the broadcast goes out after the tick
				e.SegmentEnd = end;
				// A walk that ends on the NPC's own spawn, and is not after anyone, ends facing the spawn's way. A wanderer or
				// a route walker goes on from there, so it keeps the way it walks.
				e.MoveTurn = moveType == WorldTickEffectType.NpcMove && target == null && !e.Route.Patrols
				             && HorizontalDistance(end, e.Route.SpawnPosition) <= HomeSpotEpsilon
					? e.Route.SpawnRotation
					: null;
				e.SegmentAge = 0;
				e.MoveSegmentSeconds = timed && e.MoveTurn == null // the last leg home is never timed (MoveTaskNodes.WalkHome)
					? seconds
					: 0f;
				e.ClientWalkRemaining = seconds;
				e.FacingTargetHandle = null; // the walk segment replaces any facing bind on the client: re-bind in range
				effects.Add(new WorldTickEffect(e, moveType, target));
			}

			// The last step home of a mob within NpcMeleeRange of its spawn: onto the spawn point, closing with the turn to
			// the spawn's facing, and no StopIIR after it (`--report home-facing`). False when there is no step to make. A mob
			// already on the spot keeps the way it faces, as retail's do (level 21-22 barbarian, Pict Healer 0x12E45: let go
			// at yaw 153.5 on a spawn at 191.0, and still at 153.5 when it streams back in).
			bool StepHome(WorldEntity e)
			{
				e.Moving = false;
				e.StopPending = false;
				e.HomeStepDue = false;
				if (e.SegmentEnd != null && e.MoveTurn != null)
					return true; // the leg in flight already ends there

				var home = e.Route.SpawnPosition;
				if (HorizontalDistance(e.Position, home) <= HomeSpotEpsilon || _nav?.FallsOff(e.MapId, e.Position, home) == true)
					return false;

				EmitSegment(e, home, WorldTickEffectType.NpcMove, null, timed: false);
				return true;
			}

			// Walks the model along the segment in flight at the speed the client walks it, so a re-aim, a stop, a
			// death or a swing that interrupts it acts on the spot the client has the NPC at.
			void AdvanceSegment(WorldEntity e)
			{
				if (e.SegmentEnd is not { } end)
					return;

				e.SegmentAge += deltaSeconds;
				var dx = end.X - e.Position.X;
				var dz = end.Z - e.Position.Z;
				var dist = MathF.Sqrt(dx * dx + dz * dz);
				if (dist > 1e-3f)
				{
					StepToward(e, dx, dz, dist, deltaSeconds, 0f, end.Y, e.MoveSpeed);
					SnapToGround(e);
				}

				if (HorizontalDistance(e.Position, end) <= 1e-3f)
					e.SegmentEnd = null;
			}

			// Sends the StopIIR an ended move holds, once the client has walked the segment before it.
			void FlushEndedMove(WorldEntity e)
			{
				if (e.SegmentEnd != null || e.ClientWalkRemaining > ClientWalkEpsilon || !e.StopPending)
					return;

				e.StopPending = false;
				effects.Add(new WorldTickEffect(e, WorldTickEffectType.NpcStopped));
			}

			// Walks `e` along its harvested route - one waypoint at a time, in the order the route was captured in.
			//
			// A harvested route is a dense street-following polyline (median 5.8u between waypoints). Walking it in
			// order keeps every step on ground the retail NPC actually walked, with no collision data needed - the
			// route is the collision answer, sampled by whoever captured it; picking a random waypoint and moving there
			// in a straight line would go through the block rather than round it.
			//
			// The model advances with StepToward at the route's own speed; the client walks the beat it was issued (see
			// below). The waypoint's own Y is the target altitude, so a beat that climbs a staircase climbs it instead
			// of walking through the steps at the ground floor's height.
			void WalkRoute(WorldEntity e)
			{
				if (e.Route.RouteInterrupted)
				{
					e.Route.RejoinRouteAtNearest(e.Position); // chased or leashed off the beat: pick it up where it now stands

					// The beat goes to the client as a path from where the NPC stands, and the client walks it straight.
					// Off the beat where that line cannot be walked - a pirate that dropped its target on the trench
					// bridge's corner, with its beat on the far side of the drop - it first walks to the waypoint by the
					// planner, streamed the way a chase is, and the beat goes out once the line is clear. When the
					// streamed walk can make no move at all, the beat goes out anyway rather than leave it standing.
					var rejoin = e.Route.RouteWaypoint;
					var rejoinDistance = HorizontalDistance(e.Position, rejoin);
					if (_nav != null && rejoinDistance > NavArriveWithin && !_nav.CanWalk(e.MapId, e.Position, rejoin))
					{
						StepAndStream(e, rejoin.X - e.Position.X, rejoin.Z - e.Position.Z, rejoinDistance, 0f, WorldTickEffectType.NpcMove, null!, rejoin.Y);
						if (e.SegmentEnd != null)
							return;
					}
					e.Route.RouteReissueDue = true; // ...and the client's copy of the walk is now wrong, so re-issue it

					// The beat replaces the chase or return segment the client may still be walking, so that move is
					// over here too. Left running, the model walked the rest of the segment and the beat at once, and
					// the segment's held stop went out after the beat and halted it - both left the NPC drawn short of
					// the model, and the next segment snapped it on.
					e.ResetMoveStream();

					// And it goes out now. A turnaround pause left over from before the chase would hold the beat while
					// the client walked the old segment out, so the beat started back where the model had stopped.
					e.Route.ArmRouteDwell(0);
				}

				if (!e.Route.TickRouteDwell(deltaSeconds))
					return; // standing at a turnaround; the client is already holding the same pose

				// It finishes what it is doing there first, however long past the pause that runs: retail sends the next
				// path the moment the clip's stated length is up (the Drunken Pirate's 41279, 11.60 s, then the path 11.6 s
				// later), and a seated creature's straight after it stands up. The client plays a clip out over a walk, so
				// a beat sent sooner slides the NPC down the street in it.
				if (e.Presentation.Performing)
					return;

				// The beat is issued to the client as the captured multi-waypoint patrol and walked there - the server
				// does not stream it. Streaming it as 2-point chase segments would cost 19.3 MoveTask/s against retail's
				// 3.09/s corpus maximum, make the NPC run (the chase form carries no duration, so the client paces it off
				// its run attribute), and tug it back once per segment. Retail sends this form: of the 759 captured
				// multi-point patrol nodes, 535 carry [duration][remaining], where 423 of 425 two-point ones do not.
				// A viewer that just streamed this NPC in is told the beat a few seconds later, as retail does - see
				// RoutePatrolDelaySeconds. Sent with the spawn, the client dashes to reconcile.
				//
				// Until then that viewer has the NPC standing where the spawn put it, so the model stands there too.
				// Walking on would put it ~9u down the beat by the time the beat is sent, and the beat - anchored at the
				// model - would snap the NPC there, as would a chase if it aggroed first.
				if (e.Route.RoutePatrolDelayRemaining > 0)
				{
					e.Route.RoutePatrolDelayRemaining -= deltaSeconds;
					if (e.Route.RoutePatrolDelayRemaining > 0)
						return;

					e.Route.RoutePatrolDelayRemaining = 0;
					e.Route.RouteReissueDue = true;
				}

				if (e.Route.RouteReissueDue)
				{
					e.Route.RouteReissueDue = false;
					effects.Add(new WorldTickEffect(e, WorldTickEffectType.NpcPatrol));
				}

				// The model only - no broadcast. It advances at the route's speed so the server's idea of where the NPC
				// stands tracks what the client is rendering, which is what death-pose/loot/aggro need. A tick that
				// reaches a waypoint spends the rest of its time on the next leg, so the model covers exactly
				// RouteSpeed x time along the polyline: landing on a waypoint from short of it instead gained ~0.6u on
				// the client at every one, and down a long beat that lead snapped the NPC forward at the next segment.
				var remaining = deltaSeconds;
				while (remaining > 0)
				{
					var waypoint = e.Route.RouteWaypoint;
					var dx = waypoint.X - e.Position.X;
					var dz = waypoint.Z - e.Position.Z;
					var distance = MathF.Sqrt(dx * dx + dz * dz);
					if (distance > e.Route.RouteSpeed * remaining)
					{
						StepToward(e, dx, dz, distance, remaining, 0f, waypoint.Y, e.Route.RouteSpeed);
						return;
					}

					// Arrived. Land exactly on it (so the next leg starts from the polyline) and take the next waypoint;
					// pause only where the route turns round or a lap closes - and re-issue the beat there, since that
					// is where the client's own copy of the walk has run out.
					remaining -= distance / e.Route.RouteSpeed;
					e.Position = new Vector3(waypoint.X, waypoint.Y, waypoint.Z);
					if (e.Route.AdvanceRoute())
					{
						e.Route.ArmRouteDwell(RouteTurnaroundDwellSeconds);
						e.Route.RouteReissueDue = true;
						return;
					}
				}
			}

			// A pet assisting its owner, as the necromancer's Mutilators do in a level 5-10 bear shaman capture. Each pet
			// takes up the fight the moment the owner's target turns on them (weapon drawn: BccAction 16994 and combat
			// mode 4), runs in and binds its facing to that mob (the captured LookAt), and swings on the NPC clock - the
			// captured swings are 1.6-2.4 s apart, 2.0 s the mode, NpcAttackInterval's own value. When the mob dies the
			// pets sheathe (16984, combat mode 1) within a second and walk back to heel, until the owner's next fight.
			// Its hits put it on the mob's threat list (CombatService.ApplyNpcDamage), and a mob it tops turns on it.
			//
			// Returns true while the pet is busy fighting; false hands it back to the follow.
			bool TickPet(Zone z, WorldEntity pet, WorldEntity owner)
			{
				var target = pet.PetHoldFire
					? null
					: pet.PetTargetHandle is { } held && z.TryGet(held, out var current) && IsPrey(current)
						? current
						: z.EntitiesInRange(owner.Position, PetAssistRange, pet.Handle)
							.Where(IsPrey)
							.OrderBy(m => Vector3.DistanceSquared(m.Position, pet.Position))
							.FirstOrDefault();

				if (target == null)
				{
					if (pet.PetTargetHandle == null)
						return false;

					// The fight is over: sheathe, and let the escort follow bind the pet to its owner afresh.
					pet.PetTargetHandle = null;
					EndMove(pet, false);
					SetCombat(pet, false);
					pet.FormationBoundTo = null;
					pet.EscortFacing = false;
					return false;
				}

				if (pet.PetTargetHandle != target.Handle)
				{
					// A new fight, or the next mob after the last one died: the follow's client task is replaced by the
					// chase, so the follow must bind again once this ends.
					pet.PetTargetHandle = target.Handle;
					pet.FormationBoundTo = null;
					pet.EscortFacing = false;
					pet.FacingTargetHandle = null;
					SetCombat(pet, true); // no target: a pet's engage pushes no hate on the mob's victim
					pet.ArmAttackCooldown(NpcAttackInterval);
				}

				var dx = target.Position.X - pet.Position.X;
				var dz = target.Position.Z - pet.Position.Z;
				var dist = MathF.Sqrt(dx * dx + dz * dz);
				if (dist > NpcMeleeRange || MathF.Abs(target.Position.Y - pet.Position.Y) > NpcMeleeVerticalReach)
				{
					StepAndStream(pet, dx, dz, dist, NpcContactRange, WorldTickEffectType.NpcMove, target);
					pet.FacingTargetHandle = null;
					pet.WindUpAttack(deltaSeconds); // still out of reach: the run in winds the swing up for arrival
					return true;
				}

				EndMove(pet, false);
				if (pet.FacingTargetHandle != target.Handle && pet.SegmentEnd == null)
				{
					pet.FacingTargetHandle = target.Handle;
					effects.Add(new WorldTickEffect(pet, WorldTickEffectType.NpcFaceTarget, target));
				}

				if (pet.TickAttackReady(deltaSeconds, NpcAttackInterval))
					effects.Add(new WorldTickEffect(pet, WorldTickEffectType.PetAttack, target));
				return true;

				// A mob in the owner's fight: alive, nobody's pet, and either hating the owner or this pet, or last hit by
				// the owner while still engaged. Anything past PetAssistRange of the owner is not this pet's business.
				bool IsPrey(WorldEntity m)
				{
					return m is { IsPlayer: false, OwnerHandle: null, IsDead: false, InCombat: true }
					       && (m.AggroTarget == owner || m.LastAttackerHandle == owner.Handle || m.Threat.Contains(owner.Handle) || m.Threat.Contains(pet.Handle))
					       && HorizontalDistance(m.Position, owner.Position) <= PetAssistRange;
				}
			}

			// True once a mob has stayed within ChaseStuckDistance of where it last got somewhere for
			// NpcChaseDeaggroDelaySeconds: it has given up getting anywhere. The clock restarts either way.
			static bool GotNowhere(WorldEntity e, double deltaSeconds)
			{
				if (HorizontalDistance(e.Position, e.ChaseAnchor) > ChaseStuckDistance)
				{
					e.ChaseAnchor = e.Position;
					e.ChaseStuckSeconds = 0;
					return false;
				}

				if ((e.ChaseStuckSeconds += deltaSeconds) < NpcChaseDeaggroDelaySeconds)
					return false;

				e.ChaseStuckSeconds = 0;
				return true;
			}

			// The next thing an idling creature does: an animation on its feet, sitting down, a seated animation, or getting
			// up. The seated clips only make sense between the two transitions - without the sit-down they play from
			// standing, and without the stand-up the client keeps the creature seated through its next walk.
			void PlayNextAmbient(WorldEntity e)
			{
				var presentation = e.Presentation;
				var pause = ExponentialPause(AmbientAnimationPauseMedianSeconds);
				if (presentation is { Seated: true, SeatedClipsPlayed: > 0 } && Random.Shared.NextDouble() < StandUpChance)
				{
					StopPerforming(e);
					presentation.ArmAmbientAnimation(pause);
					return;
				}

				var choices = presentation.Seated
					? presentation.AmbientAnimations.Where(a => AmbientAnimations.IsSeated(a.AnimationId)).ToArray()
					: presentation.AmbientAnimations;
				if (AmbientAnimations.Pick(choices, Random.Shared) is not { } picked)
					return;

				double seconds;
				if (AmbientAnimations.IsSeated(picked.AnimationId) && !presentation.Seated)
				{
					seconds = BehaviorAnimations.SitDownCentiseconds / 100.0;
					presentation.SitDown(seconds);
					effects.Add(new WorldTickEffect(e, WorldTickEffectType.NpcSatDown));
				}
				else
				{
					seconds = picked.DurationCentiseconds / 100.0;
					presentation.AmbientAnimationPicked = picked;
					presentation.BeginClip(seconds);
					effects.Add(new WorldTickEffect(e, WorldTickEffectType.NpcAmbientAnimation));
				}

				presentation.ArmAmbientAnimation(seconds + pause);
			}

			// Puts `e` back on its feet with nothing playing, ahead of a move or a fight. A no-op when it is idle.
			void StopPerforming(WorldEntity e)
			{
				if (!e.Presentation.Performing)
					return;

				effects.Add(new WorldTickEffect(e, e.Presentation.Seated
					? WorldTickEffectType.NpcStoodUp
					: WorldTickEffectType.NpcAnimationCut));
				e.Presentation.EndPerformance();
			}

			// Ends `e`'s move (it reached its target / home / leader). The segment in flight is walked to its end - the
			// client is walking it too - and, when `stop`, a single StopIIR follows it (FlushEndedMove). No-op if `e` was
			// not moving, so an idle entity never re-emits a stop.
			void EndMove(WorldEntity e, bool stop)
			{
				if (!e.Moving)
					return;

				e.Moving = false;
				e.StopPending = stop;
				FlushEndedMove(e);
			}
		}

		// Advances the staged visual sequences running on static world objects and returns the steps that came due - a
		// harvested node's mesh swap, its collision drop, its regrowth.
		//
		// A separate pass from `Tick` because its subjects are separate: a `WorldTickEffect` is about a `WorldEntity`,
		// and a world object deliberately is not one (see Zone.WorldObjects). Squeezing an object into that record
		// would mean making its entity nullable for every existing effect.
		public IReadOnlyList<DueDynelVisualStep> TickVisualSequences(double deltaSeconds)
		{
			List<DueDynelVisualStep> steps = [];
			foreach (var zone in _zones.Values)
				steps.AddRange(zone.TickVisualSequences(deltaSeconds));

			return steps;
		}

		// The harvest nodes whose gathering-pin window ran out this tick, with the zone each one lives in.
		public IReadOnlyList<(Zone Zone, LiveWorldObject Node)> TickGatheringPins(double deltaSeconds)
		{
			List<(Zone, LiveWorldObject)> due = [];
			foreach (var zone in _zones.Values)
			{
				foreach (var node in zone.TickGatheringPins(deltaSeconds))
					due.Add((zone, node));
			}

			return due;
		}

		// Read-only lookup of the default shared instance; does not mint a zone for an untracked map.
		public bool TryGetZone(uint mapId, [MaybeNullWhen(false)] out Zone zone)
		{
			return _zones.TryGetValue((mapId, DefaultInstance), out zone);
		}

		// The default shared instance of a map (pre-instancing callers, tests, the burst-token resolve path).
		public Zone ZoneFor(uint mapId)
		{
			return ZoneFor(mapId, DefaultInstance);
		}

		// The (mapId, instanceId) zone, minting it (with a fresh wire token) if it does not exist yet.
		public Zone ZoneFor(uint mapId, uint instanceId)
		{
			return _zones.GetOrAdd((mapId, instanceId), key => new Zone(key.MapId, _logger)
			{
				InstanceId = key.InstanceId,
				PlayfieldToken = NextPlayfieldToken()
			});
		}

		// The zone the entity currently lives in - its (MapId, InstanceId) copy. The routing primitive every
		// broadcast/interest query uses so it reaches only the player's own instance.
		public Zone ZoneForEntity(WorldEntity entity)
		{
			return ZoneFor(entity.MapId, entity.InstanceId);
		}

		// Every live instance of a map (all copies), for observers (MCP) that want the whole map regardless of which
		// copy an entity is in.
		public IEnumerable<Zone> ZonesForMap(uint mapId)
		{
			foreach (var kvp in _zones)
			{
				if (kvp.Key.MapId == mapId)
					yield return kvp.Value;
			}
		}

		/// <summary>
		///     Social aggro: when <paramref name="caller" /> engages <paramref name="player" />, every aggressive ally that can
		///     see it joins the fight against the same player.
		/// </summary>
		/// <remarks>
		///     <para>
		///         An ally is an idle, living, hostile and <see cref="WorldEntity.Aggressive" /> NPC of the caller's side
		///         (<see cref="SameSide" />) standing within its own <see cref="WorldEntity.SightRange" /> of the caller, inside
		///         the vertical band and with line of sight to it. It joins by being handed the player as its attacker, so
		///         its own tick engages through <see cref="RecentAttackerOf" />, bounded by the leash like any other chase.
		///     </para>
		///     <para>
		///         Measured on a level 1-10 retail capture (Tortage Island, City of Tortage): every mob that joined within
		///         a second of another engaging shared its community and stood 2-14u from it (Pillagers, Bat Picts,
		///         Pirates, Slaves of Acheron); same-community mobs 15-19u away stayed put, and the unarmed Slaves of
		///         Acheron 3-6u away never joined - the passive mobs <see cref="WorldEntity.Aggressive" /> already marks.
		///         Joins later in a fight came 15-40u from the first engager after the chase had moved, which is the
		///         joiner seeing the player itself.
		///     </para>
		///     <para>
		///         One hop only: a mob that joins does not call its own allies, so engaging one mob pulls its
		///         neighbours rather than chaining across a whole camp.
		///     </para>
		/// </remarks>
		private void CallForHelp(Zone zone, WorldEntity caller, WorldEntity player)
		{
			var now = DateTimeOffset.UtcNow;
			if (caller.IsPlayer || caller.OwnerHandle != null || (now - caller.CalledToHelpAt).TotalSeconds < NpcIrritationForgetSeconds)
				return;

			foreach (var ally in zone.EntitiesInRange(caller.Position, CallForHelpScanRange, caller.Handle).ToArray())
			{
				if (ally.IsPlayer || ally.IsDead || ally.InCombat || ally.OwnerHandle != null || ally.Route.Returning)
					continue;
				if (!ally.Hostile || !ally.Aggressive || !SameSide(ally, caller) || !ally.IsVisibleTo(player))
					continue;
				if (HorizontalDistance(ally.Position, caller.Position) > ally.SightRange || MathF.Abs(ally.Position.Y - caller.Position.Y) > NpcAggroVerticalRange)
					continue;
				if (!HasLineOfSight(zone, ally.Position, caller.Position))
					continue;

				ally.LastAttackerHandle = player.Handle;
				ally.LastCombatAt = now;
				ally.CalledToHelpAt = now;
			}
		}

		/// <summary>
		///     Whether <paramref name="npc" /> is a city guard, who turns on a player attacking another. The disposition leaves
		///     out the few hostile types that share the guards' community.
		/// </summary>
		internal static bool IsCityGuard(WorldEntity npc)
		{
			return npc is { IsPlayer: false, OwnerHandle: null, Community: CriminalStatus.CityGuardCommunity, Disposition: WorldEntity.DispositionNeutral };
		}

		/// <summary>Whether the playfield has city guards at all, dead ones waiting to respawn included.</summary>
		internal static bool HasCityGuards(Zone zone)
		{
			return zone.Entities.Any(IsCityGuard);
		}

		/// <summary>The furthest a city guard is looked for: the widest <c>SightSkill</c> of any of them.</summary>
		private const float GuardScanRange = 35f;

		/// <summary>
		///     The living city guards who see <paramref name="attacker" /> hurt <paramref name="victim" />: those with the
		///     victim inside their own <see cref="WorldEntity.SightRange" /> and in view (<c>CrimeService</c> has the distances).
		/// </summary>
		internal IReadOnlyList<WorldEntity> CityGuardsSeeing(Zone zone, WorldEntity attacker, WorldEntity victim)
		{
			return zone.EntitiesInRange(victim.Position, GuardScanRange)
				.Where(g => IsCityGuard(g) && !g.IsDead && !g.Route.Returning && g.IsVisibleTo(attacker)
					&& HorizontalDistance(g.Position, victim.Position) <= g.SightRange && MathF.Abs(g.Position.Y - victim.Position.Y) <= NpcAggroVerticalRange
					&& HasLineOfSight(zone, g.Position, victim.Position))
				.ToArray();
		}

		/// <summary>Puts <paramref name="npc" /> on <paramref name="player" /> as if hit by them; its own tick then engages.</summary>
		internal static void SetUpon(WorldEntity npc, WorldEntity player)
		{
			npc.LastAttackerHandle = player.Handle;
			npc.LastCombatAt = DateTimeOffset.UtcNow;
		}

		/// <summary>
		///     The furthest an ally is looked for: the widest common <c>SightSkill</c>. An ally only joins inside its own
		///     sight range, so this only bounds the scan.
		/// </summary>
		internal const float CallForHelpScanRange = 20f;

		/// <summary>
		///     Whether two NPCs fight on one side: the same community, or - where neither states one - the same type.
		/// </summary>
		internal static bool SameSide(WorldEntity a, WorldEntity b)
		{
			return a.Community is { } c
				? c == b.Community
				: b.Community == null && a.NpcTemplateId != 0 && a.NpcTemplateId == b.NpcTemplateId;
		}

		// The player this mob is already fighting - whoever hit it last, while the combat memory holds - or null.
		//
		// This is the aggro source proximity cannot supply: a mob attacked from beyond its sight range has nobody "in
		// range" to engage, so without this it stays disengaged no matter how hard it is hit. It deliberately applies
		// none of NearestPlayerInRange's gates - not range, not line of sight, not the vertical band - because they all
		// answer "would this mob notice that player", and a mob that has been hit has already noticed. The leash is
		// what bounds the resulting chase, exactly as it bounds a proximity chase.
		//
		// Still honours `Invisible`, which is the one gate that is not about noticing: `.invisible` means "draw no
		// aggro" by GM fiat, and a GM who turns it on mid-fight should stop being chased.
		// Whether a handle names a player lying dead in this zone.
		private static bool IsDeadPlayer(Zone zone, uint? handle)
		{
			return handle is { } h && zone.TryGet(h, out var player) && player is { IsPlayer: true, Vitals.IsDead: true };
		}

		private static WorldEntity? RecentAttackerOf(Zone zone, WorldEntity npc)
		{
			if (npc.LastAttackerHandle is not { } attacker || !npc.InCombatWithin(NpcIrritationForgetSeconds))
				return null;

			return zone.TryGet(attacker, out var player) && player is { IsPlayer: true, Invisible: false } && player.Vitals is not { IsDead: true }
				? player
				: null;
		}

		/// <summary>
		///     The aggro eye-line: the map's terrain and baked collision, plus the zone's standing breakable objects,
		///     which the bake does not hold - a mob behind the Mausoleum wall does not see through it until it breaks.
		/// </summary>
		private bool HasLineOfSight(Zone zone, Vector3 from, Vector3 to)
		{
			return (_terrain == null || _terrain.HasLineOfSight(zone.MapId, from, to)) && !zone.BreakableBlocksSight(from, to);
		}

		/// <summary>The nearest living herald of the ritual that brought <paramref name="boss" /> in, or null.</summary>
		private static WorldEntity? NextHeraldToExecute(Zone zone, WorldEntity boss)
		{
			return zone.Entities.Where(e => e.RitualFor == boss.Handle && e.Vitals is not { IsDead: true })
				.OrderBy(e => HorizontalDistance(e.Position, boss.Position))
				.FirstOrDefault();
		}

		// The closest player within `range` of the NPC (its aggro target), or null if none. `sight` is the aggro question
		// and skips a player the NPC is too far below to notice (IgnoresByLevel); an encounter's trigger radius is not
		// aggro and passes false.
		private WorldEntity? NearestPlayerInRange(Zone zone, WorldEntity npc, float range, bool sight = true)
		{
			WorldEntity? nearest = null;
			var nearestDist = float.MaxValue;
			foreach (var player in zone.PlayersInRange(npc.Position, range))
			{
				if (player.Invisible) // .invisible: a hidden player draws no aggro
					continue;
				if (sight && IgnoresByLevel(npc, player)) // grey: the mob lets a player far above it walk by
					continue;
				if (player.Vitals is { IsDead: true }) // a corpse is not a target
					continue;
				if (!npc.IsVisibleTo(player)) // a quest-gated NPC (e.g. Scavenger Tuut) must not aggro/attack a player it
					continue; // was never streamed to - else the player takes hits from an invisible body
				if (MathF.Abs(player.Position.Y - npc.Position.Y) > NpcAggroVerticalRange) // line-of-sight tier 1: not through a floor/drop
					continue;

				var dist = Vector3.Distance(player.Position, npc.Position);
				// Line-of-sight tier 2/3: real occlusion - do not aggro a player behind a hill/ridge (terrain heightmap)
				// or a building wall (PhysX collision mesh). Skipped at point-blank range: a player standing on top of
				// the NPC must always aggro, so a thin triangle between two adjacent eye-points cannot wedge the mob
				// into never attacking. Beyond that the line-of-sight gate fails open when the assets are unavailable,
				// so it only ever removes false aggros the range + tier-1 vertical gate would have wrongly allowed.
				if (dist > NpcMeleeRange && !HasLineOfSight(zone, npc.Position, player.Position))
					continue;

				if (dist < nearestDist)
				{
					nearestDist = dist;
					nearest = player;
				}
			}

			return nearest;
		}

		// A deterministic per-attacker slot offset (X, Z) on the contact ring around the target, so several mobs on one
		// player fan out instead of converging on its exact point. The combat twin of `FollowFormationOffset`.
		//
		// Deterministic from the handle pair, and that is the design decision worth stating. A slot indexed by the
		// attacker's rank among the target's current attackers would spread more evenly, but the rank changes as mobs
		// join and die, so every attacker would re-solve for a new angle mid-fight - the jitter `FollowFormationOffset`
		// exists to avoid. Mixing the target's handle in as well is what keeps a creature from taking the same angle
		// against every target it ever fights, which a handle-only hash would.
		//
		// The offset is a ring position, not a displacement to add to the stop distance: the mob still walks until it
		// is `NpcContactRange` from the slot point, so its distance to the target stays inside melee range. Retail's
		// own crowd sits at a median 2.95u from the player (p10 1.57u), which brackets this.
		//
		// Two attackers can land on nearby angles - the sequence makes no spacing promise. That is accepted: it
		// degrades to a collision for that pair only. Retail overlaps sometimes too (0.9% of its walking pairs are
		// inside 0.5u), so an occasional close pair is not itself wrong.
		internal static (float X, float Z) AttackerSlotOffset(WorldEntity attacker, WorldEntity target)
		{
			// A golden-angle sequence, not a hash. `GoldenStep` is 2^32/phi, so reading `handle * GoldenStep` as a
			// fraction of a turn walks the circle in golden-ratio steps - the arrangement that keeps any prefix of the
			// sequence as evenly spread as it can be. That is the property this needs, because handles are allocated
			// sequentially: a wave of spawns gets consecutive handles, which is exactly the input an ordinary
			// scrambling hash handles worst (one put two of five consecutive attackers 0.42u apart).
			//
			// The target's handle is added as a rotation of the whole ring rather than mixed in per attacker: that
			// stops a creature taking the same angle against every target it ever fights, while leaving the attackers'
			// spacing relative to each other untouched.
			var angle = (attacker.Handle * GoldenStep + target.Handle * GoldenStep) / (float)uint.MaxValue * MathF.Tau;

			return (AttackerSlotRadius * MathF.Cos(angle), AttackerSlotRadius * MathF.Sin(angle));
		}

		// 2^32 / phi - the multiplier that turns a sequential id into a golden-angle position on the circle.
		private const uint GoldenStep = 2654435769;

		/// <summary>
		///     How far apart (horizontal) two mobs' centres must be before neither counts as standing inside the other.
		/// </summary>
		/// <remarks>
		///     <para>
		///         Inside retail's band: `--report melee-crowd` over the data repo's captures at commit a7eb98f (86
		///         captures with crowds, 63,408 walking NPC-NPC pairs crowding a player) puts the closest walking pair at
		///         a median 0.98u, 1.03u and 0.87u for crowds of seven, eight and nine, and 4.0% of walking pairs inside
		///         1.0u. A floor well above that would hold a big crowd wider than retail does; smaller crowds come out
		///         wider anyway, since a mob with room does not move.
		///     </para>
		///     <para>
		///         And no more than the rings allow: the spots of <see cref="FanOutRings" /> sit 0.93u apart on the inner
		///         ring and 0.94u on the outer, so a larger floor would have neighbouring spots block each other.
		///     </para>
		/// </remarks>
		internal const float NpcBodySpacing = 0.9f;

		/// <summary>
		///     The rings a crowded melee attacker fans out onto, as (radius, spots): both inside
		///     <see cref="NpcMeleeRange" />, so a sidestep never takes it out of the fight, with the spots on each ring
		///     at least <see cref="NpcBodySpacing" /> apart. Twenty-eight spots in all; a crowd bigger than that overlaps.
		/// </summary>
		/// <remarks>
		///     <para>
		///         The inner ring is the stop distance (<see cref="NpcContactRange" />). The outer one is set by the
		///         fight rather than fitted: 2.7u keeps it 0.3u inside <see cref="NpcMeleeRange" />, so a mob on it does
		///         not drift out of swing range, and 1.2u outside the inner ring, more than <see cref="NpcBodySpacing" />,
		///         so a spot on one never sits inside a spot on the other. Each ring holds as many spots as fit at that
		///         spacing (ten and eighteen).
		///     </para>
		///     <para>
		///         Retail agrees: the same melee-crowd run as <see cref="NpcBodySpacing" /> puts a walking crowd member a
		///         median 2.72u from its player (p10 1.40u, 30,197 samples in crowds of three or more).
		///     </para>
		/// </remarks>
		private static readonly (float Radius, int Spots)[] FanOutRings = [(NpcContactRange, 10), (2.7f, 18)];

		/// <summary>
		///     The longest sidestep a crowded attacker takes; a free spot further round the ring is left alone rather than
		///     walked to across the target.
		/// </summary>
		internal const float FanOutMaxStep = 4f;

		/// <summary>
		///     Where a melee attacker in swing range of <paramref name="target" /> should sidestep to, or null to hold
		///     where it stands.
		/// </summary>
		/// <remarks>
		///     <para>
		///         Null when nothing stands inside it: an attacker that is in range and has room stops and fights, wherever
		///         on the ring its approach ended. Otherwise the nearest spot on <see cref="FanOutRings" /> around the
		///         target that is at least <see cref="NpcBodySpacing" /> from every other body and within
		///         <see cref="FanOutMaxStep" />; null again when there is none, so a crowd too big for the rings packs in.
		///     </para>
		///     <para>
		///         Another mob counts where it is going, not where it is (<c>SegmentEnd ?? Position</c>): mobs tick one
		///         after another, so the first of two overlapping mobs steps away and the second, seeing the first's
		///         destination, finds it has room. Players are not bodies here; only living NPCs within a storey of it.
		///     </para>
		///     <para>
		///         A spot is taken only when <paramref name="walkable" /> says the sidestep to it can be walked: on a
		///         bridge or a wall top most of the ring hangs over the drop, and a sidestep is too short for the
		///         route planner, so without the check the City of Tortage (4020) trench-bridge pirates stepped off the
		///         deck into the trench.
		///     </para>
		/// </remarks>
		/// <param name="walkable">Whether the straight sidestep from where it stands to a spot can be walked; null takes every spot.</param>
		internal static Vector3? FanOutSpot(IEnumerable<WorldEntity> entities, WorldEntity self, WorldEntity target,
			Func<Vector3, bool>? walkable = null)
		{
			List<Vector3> others = [];
			foreach (var other in entities)
			{
				if (ReferenceEquals(other, self) || ReferenceEquals(other, target) || other.IsPlayer || other.IsDead
				    || other.IsLoot)
					continue;

				var at = other.SegmentEnd ?? other.Position;
				if (MathF.Abs(at.Y - self.Position.Y) <= NpcAggroVerticalRange
				    && HorizontalDistance(at, target.Position) <= NpcMeleeRange + NpcBodySpacing)
					others.Add(at);
			}

			if (!others.Exists(o => HorizontalDistance(o, self.Position) < NpcBodySpacing))
				return null;

			List<(float Step, Vector3 Spot)> free = [];
			foreach (var (radius, spots) in FanOutRings)
			{
				for (var i = 0; i < spots; i++)
				{
					var angle = MathF.Tau * i / spots;
					var spot = new Vector3(target.Position.X + radius * MathF.Cos(angle), self.Position.Y,
						target.Position.Z + radius * MathF.Sin(angle));
					var step = HorizontalDistance(spot, self.Position);
					if (step <= FanOutMaxStep && !others.Exists(o => HorizontalDistance(o, spot) < NpcBodySpacing))
						free.Add((step, spot));
				}
			}

			// The nearest free spot first; the walk check, the dear one, only until one passes.
			free.Sort((a, b) => a.Step.CompareTo(b.Step));
			foreach (var (_, spot) in free)
				if (walkable == null || walkable(spot))
					return spot;

			return null;
		}

		// A deterministic per-pet formation slot offset (X, Z) on a small ring around the leader, so multiple pets
		// following one player fan out instead of piling on the same spot. Derived from the entity handle so it is
		// stable across ticks (no per-tick jitter that would make the pet jitter in place): the handle picks an angle
		// around the circle and one of a few radius rings (so more than a ring's worth of pets do not collide).
		// How far behind the player an escort's formation spot is: inside retail's measured formation offsets, which put
		// a follower 1-4.5u behind its leader (Scruffy at 4.5, the patrollers' grid at 1 and 3).
		public const float EscortFormationDistance = 3f;

		// The escort's mode switch (TickEscort). She stands down once the player has been still this long and the model
		// has her on her spot, and goes back into formation once the player is this far from where she stood down.
		// The model walks her at the client's own speed for her, so "on her spot" in the model is on her spot on the
		// client; the short wait only keeps a player who pauses mid-walk from flipping her into facing and straight back.
		internal const double EscortSettleSeconds = 0.5;

		internal const float EscortSettledDistance = 0.5f;

		internal const float EscortReleaseDistance = 5f;

		// How far a settled pet's slot behind its owner may drift from where the pet stands before the pet walks back to
		// it. Inside this it holds its ground and only turns to face the owner.
		internal const float PetSlotSlack = 4f;

		// Leader movement under this per tick counts as standing still (client position jitter).
		private const float EscortLeaderStillEpsilon = 0.05f;

		// Where the formation puts a follower: its offset in the leader's frame, +X right and +Z forward (retail's
		// followers carry negative Z offsets to sit behind), turned by the leader's facing, a yaw from +Z toward +X
		// (Vector3.FaceTowards). The formation task carries the same offset, so this is where the client walks it.
		internal static Vector3 EscortSpot(WorldEntity leader, (float X, float Z) offset)
		{
			var yaw = 2.0 * Math.Atan2(leader.Rotation.Y, leader.Rotation.W);
			var (sin, cos) = ((float)Math.Sin(yaw), (float)Math.Cos(yaw));
			return new Vector3(leader.Position.X + offset.X * cos + offset.Z * sin, leader.Position.Y, leader.Position.Z - offset.X * sin + offset.Z * cos);
		}

		/// <summary>
		///     A player's follower's formation offset, in the leader's frame: an escort straight behind at
		///     <see cref="EscortFormationDistance" />, a pet in its own <see cref="PetFollowOffset" /> slot.
		/// </summary>
		internal static (float X, float Z) FollowOffset(WorldEntity follower)
		{
			return follower.OwnerHandle != null
				? PetFollowOffset(follower.Handle)
				: follower.FollowSlot ?? (0f, -EscortFormationDistance);
		}

		// A pet's slot behind its owner, so several pets fan out instead of stacking on one spot. The handle picks one of
		// PetSlotAngles, so pets summoned one after another (consecutive handles) land in different slots, and a second
		// round of slots sits further back.
		internal static (float X, float Z) PetFollowOffset(uint handle)
		{
			var slot = handle % (uint)PetSlotAngles.Length;
			var radius = EscortFormationDistance + handle / (uint)PetSlotAngles.Length % 2 * 1.5f;
			var angle = PetSlotAngles[slot] * MathF.PI / 180f;
			return (radius * MathF.Sin(angle), radius * MathF.Cos(angle));
		}

		// Bearings from the leader's forward, in degrees: straight behind first, then fanning out to either side.
		private static readonly float[] PetSlotAngles = [180f, 150f, 210f, 125f, 235f, 100f, 260f];

		internal static (float X, float Z) FollowFormationOffset(uint handle)
		{
			var angle = handle % 3600 * (MathF.PI / 1800f); // 0..2pi in 0.1 degree steps, deterministic per handle
			var radius = 3f + handle % 3; // 3 / 4 / 5u rings
			return (radius * MathF.Cos(angle), radius * MathF.Sin(angle));
		}

		// Whether `entity` is genuinely standing still this tick - the state an ambient idle animation belongs to.
		// Every way the tick can be moving or occupying it, in one place: mid-chase or mid-walk-home (`Moving`), engaged,
		// escorting/following, walking a captured beat (a route walker only stands at the ends of it), or with a player
		// close enough that this tick is about to make it chase.
		//
		// `Moving` alone is not enough: a route walk is model-only - it does not stream, so it never sets `Moving` -
		// and gating on that flag alone would have every patroller stopping to scratch itself while walking down the
		// street.
		private bool IsStanding(Zone zone, WorldEntity entity)
		{
			if (entity.Moving || entity.SegmentEnd != null || entity.InCombat || entity.Route.Returning || entity.FollowTargetHandle != null)
				return false;
			if (entity.Route.WalksRoute && !entity.Route.RouteDwelling && !entity.Presentation.Seated) // seated, it holds the walk
				return false;

			// An NPC that never initiates keeps idling while a player stands beside it - it is not about to fight, so
			// it has no reason to drop its ambient animation.
			return !entity.Hostile || !entity.Aggressive || NearestPlayerInRange(zone, entity, entity.SightRange) == null;
		}

		// A pause drawn from an exponential with the given median - the shape the measured ambient-animation gaps have
		// (mostly short, occasionally long). Clamped away from zero so a draw cannot schedule the next animation on the
		// same tick. See AmbientAnimationPauseMedianSeconds for the measurement and for what this does not reproduce.
		private static double ExponentialPause(double medianSeconds)
		{
			return Math.Max(0.1, -Math.Log(1.0 - Random.Shared.NextDouble()) * medianSeconds / Math.Log(2.0));
		}

		/// <summary>
		///     How far from an NPC's current height the ground may be and still be the ground it is walking on - the same 5 m
		///     the loot drop allows (<c>LootBroadcaster.MaxLootGroundSnap</c>), and for the same reason: past it the NPC is
		///     somewhere the outdoor heightmap does not describe (a cave, a building, under a bridge) and keeps its height.
		/// </summary>
		private const float NpcGroundSnapTolerance = 5f;

		// Puts a stepping NPC on what it stands on, when the baked terrain is loaded. Without it a chase, a follow or a
		// walk home keeps the altitude it started at, so a mob that chased a player up the beach dies a metre or two
		// inside the sand - corpse sunk, and before the loot drop learned to snap, its bag with it (Scavenger Tuut's key).
		// TerrainService.StandingHeight: the ground, or the top of a rock on it when that is nearer `nearY` - the height
		// the walk is heading for (a chase's target, by default `p.Y`) - so a mob chasing a player onto a rock climbs it
		// rather than stopping inside it. A no-op without terrain.
		// `p` put at the standing height under it, when there is one within NpcGroundSnapTolerance of `nearY`.
		internal Vector3 Grounded(uint mapId, Vector3 p, float? nearY = null)
		{
			var hint = nearY ?? p.Y;
			return _terrain?.StandingHeight(mapId, p.X, p.Z, hint, NpcGroundSnapTolerance) is { } ground && MathF.Abs(ground - hint) <= NpcGroundSnapTolerance
				? p with { Y = ground }
				: p;
		}

		// Below this, a move is a step into contact or a sidestep, never worth a route. Ours.
		private const float NavMinDistance = 1f;

		// How long after a plan that could not reach its goal the NPC walks straight before planning again. A plan into
		// a dead end expands its whole budget, and a target walking about on a bridge above a trench would otherwise cost
		// one every half second. Ours.
		private const long NavShortfallReplanMs = 2000;

		// A corner counts as walked once the NPC is this close to it.
		private const float NavCornerReached = 0.25f;

		// How close to its goal a route has to end. The goal is already the stopping point (the chase's contact range
		// is taken off before it), so this only absorbs the half-unit grid.
		private const float NavArriveWithin = 0.75f;

		// Whether `e` must head for the first of WorldEntity.NavCorners rather than walk straight at `goal`. A route is
		// planned once and kept while its goal stays within SegmentReaimDistance of where it was planned for, so a chase
		// across open ground pays one straight-line check per segment and a detour pays one plan.
		//
		// A route that cannot reach its goal is walked to its end, and then the NPC walks straight at the goal - the
		// behaviour without a planner - rather than standing. Standing would be right for a real dead end, but our walk
		// surface also blocks a few lines retail walked: over the corpus, 6 of 5,953 straight retail chase segments
		// get a route that ends short (--report chase-paths), and a chaser frozen there is worse than one that presses
		// on. In a trench, the route's end is already under the target, so the straight walk after it goes nowhere.
		private bool SteerAround(WorldEntity e, Vector3 goal, bool matchHeight = false)
		{
			// With matchHeight the goal's height is part of it: a walk that ends more than NavGrid.ArriveHeight above or
			// below it has not got there, however close on the flat.
			var heightToGo = matchHeight && MathF.Abs(goal.Y - e.Position.Y) > NavGrid.ArriveHeight;
			if (_nav == null || (HorizontalDistance(e.Position, goal) < NavMinDistance && !heightToGo))
			{
				e.ClearNavRoute();
				return false;
			}

			if (e.NavCorners != null && HorizontalDistance(goal, e.NavGoal) <= SegmentReaimDistance
			    && (!matchHeight || MathF.Abs(goal.Y - e.NavGoal.Y) <= NavGrid.ArriveHeight))
			{
				while (e.NavCorners.Count > 0 && HorizontalDistance(e.Position, e.NavCorners[0]) <= NavCornerReached)
					e.NavCorners.RemoveAt(0);
				if (e.NavCorners.Count > 0)
					return true;
			}

			// A plan that ended short spent much of its budget doing so: walk straight for a while, even toward a goal
			// that has moved, rather than paying it again every segment.
			if (e is { NavCorners.Count: 0, NavGoalUnreachable: true } && Environment.TickCount64 - e.NavPlannedAtMs < NavShortfallReplanMs)
				return false;

			e.ClearNavRoute();
			if (_nav.WalkEnd(e.MapId, e.Position, goal) is { } endY && (!matchHeight || MathF.Abs(endY - goal.Y) <= NavGrid.ArriveHeight))
				return false;

			// Null when nowhere is even a unit closer, as for an NPC that spawned inside a prop: it walks straight.
			var route = _nav.Plan(e.MapId, e.Position, goal, NavArriveWithin, out var reached) ?? [];
			route.RemoveAll(c => HorizontalDistance(e.Position, c) <= NavCornerReached);
			e.NavCorners = route;
			e.NavGoal = goal;
			e.NavGoalUnreachable = !reached;
			e.NavPlannedAtMs = Environment.TickCount64;
			return route.Count > 0;
		}

		internal static float HorizontalDistance(Vector3 a, Vector3 b)
		{
			var dx = a.X - b.X;
			var dz = a.Z - b.Z;
			return MathF.Sqrt(dx * dx + dz * dz);
		}

		private void SnapToGround(WorldEntity e)
		{
			e.Position = Grounded(e.MapId, e.Position);
		}

		// Advances `entity` one tick's worth toward (dx, dz) - a horizontal step at `speed` (keeping terrain Y),
		// `stopShort` leaves that many units short of the point (melee range when chasing, follow range when following);
		// 0 lands on it (returning home). Broadcasting is StepAndStream's and EmitSegment's, not this, so a
		// caller that wants the step broadcast must go through StepAndStream.
		// `targetY` closes the vertical gap over the same walk instead of keeping the current Y: the return home knows
		// the altitude it is walking to (the spawn's), so it descends smoothly rather than arriving and snapping.
		// `speed` is the ground speed: the NPC's WorldEntity.ClientSpeed, or a route's own walk speed for a beat.
		private static void StepToward(WorldEntity entity, float dx, float dz, float distance, double deltaSeconds, float stopShort, float? targetY,
			float speed)
		{
			var travel = MathF.Min((float)(speed * deltaSeconds), distance - stopShort);
			var y = entity.Position.Y;
			if (targetY is { } destY)
			{
				// Close the same fraction of the height gap as of the horizontal distance, so both land together.
				var remaining = distance - stopShort;
				y += (destY - y) * (remaining > 1e-4f ? MathF.Min(1f, travel / remaining) : 1f);
			}

			entity.Position = new Vector3(entity.Position.X + dx / distance * travel, y, entity.Position.Z + dz / distance * travel);
		}
	}
}
