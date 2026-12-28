using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Faolan.Core.Helpers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     One map's live entity registry: every player and NPC currently in that map, keyed by wire handle.
	/// </summary>
	/// <remarks>
	///     Answers the spatial queries interest management needs - who is near a point - so a movement or spawn reaches
	///     only nearby players. Range scans are linear, which is correct and cheap at the entity counts a beach-scale
	///     map carries; a uniform grid is the optimisation once they grow.
	/// </remarks>
	public sealed class Zone
	{
		private readonly ConcurrentDictionary<uint, WorldEntity> _entities = new ConcurrentDictionary<uint, WorldEntity>();

		// Created on first use rather than with the zone: WorldState mints zones through ConcurrentDictionary.GetOrAdd,
		// whose factory can run twice under contention, and the discarded copy must not leave a loop running.
		private readonly Lazy<WorkLoop> _loop;

		// 1 while a tick is queued or running on the loop, so a slow tick is not queued again behind itself.
		private int _tickPending;

		/// <summary>
		///     Which copy (instance) of <see cref="MapId" /> this zone is. Together with <see cref="MapId" /> it is the
		///     zone's identity key in <see cref="WorldState" />.
		/// </summary>
		/// <remarks>
		///     Instance 0 is the default shared copy; a Solo or Group map mints a non-zero id per copy. Distinct from
		///     <see cref="PlayfieldToken" />: the instance id is the stable routing key, while the playfield token is
		///     the value the client learned from the entry burst. Solo copies share one burst token, which is harmless
		///     because a client only ever sees its own instance.
		/// </remarks>
		public uint InstanceId { get; set; }

		/// <summary>Whether this copy is the map's epic difficulty, stamped at entry from the player's travel-box pick.</summary>
		/// <remarks>
		///     It changes routing - an epic copy never shares with a normal one - and the MapChange's class word
		///     (0xCABC rather than 0xC79C). The content is deliberately the normal map's until the epic tuning is
		///     modelled; measured so far, roughly 8x health on non-minion mobs - see <c>NpcSpawnExtractor</c>'s
		///     epic-window note.
		/// </remarks>
		public bool IsEpic { get; set; }

		private uint _nextHandle;

		public uint MapId { get; }

		public IReadOnlyCollection<WorldEntity> Entities => _entities.Values.ToArray();

		public int Count => _entities.Count;

		/// <summary>
		///     The per-playfield-instance token stamped into every despawn so the client scopes the removal to this
		///     playfield.
		/// </summary>
		/// <remarks>
		///     <see cref="WorldState" /> mints one on zone creation as a fallback; for a replayed playfield the burst's
		///     own token - the value woven into the 0x737A6DF9 snapshot tail, which is the one the client actually
		///     learned - overrides it via <c>PlayfieldTokenScan.TryExtract</c>.
		/// </remarks>
		public uint PlayfieldToken { get; set; }

		/// <summary>
		///     The map's static world objects: props, doors, climbing vines and destructibles, loaded once per zone by
		///     <c>ZonePopulationLoader.EnsureZoneWorldObjects</c> rather than re-queried per world entry.
		/// </summary>
		/// <remarks>
		///     They are deliberately not <see cref="WorldEntity" /> instances: they do not move, think, fight or tick,
		///     so putting ~1000 inert props in the entity map would buy nothing and cost the simulation a pass over all
		///     of them. What they do need is interest streaming, which is why they live on the zone - see
		///     <see cref="WorldObjectsInRange" />. A loot bag is the exception and is a <see cref="WorldEntity" />,
		///     because it has a lifecycle (open, expire, fade), which is the state that earns entity-hood.
		/// </remarks>
		public IReadOnlyList<LiveWorldObject> WorldObjects { get; set; } = [];

		// The staged visual sequences currently running on this zone's objects - a harvested node fading out, swapping
		// its mesh, and growing back. Keyed by handle so a second harvest of the same node replaces its sequence
		// instead of interleaving two of them.
		private readonly ConcurrentDictionary<uint, DynelVisualSequence> _visualSequences = new ConcurrentDictionary<uint, DynelVisualSequence>();

		/// <summary>
		///     The zone's owner: every handler, tick and timer that touches this zone's state runs here, one at a time
		///     (see <see cref="WorkLoop" />).
		/// </summary>
		public WorkLoop Loop => _loop.Value;

		/// <summary>The cadence of the ambient NPC chatter checks, advanced by this zone's own tick.</summary>
		public TickAccumulator Chatter { get; } = new TickAccumulator(WorldState.ChatterCheckSeconds);

		/// <summary>The world boss this zone's map summons, set when its NPCs load; null on a map with none.</summary>
		public WorldBossRun? WorldBoss { get; set; }

		/// <summary>The player giving themselves up to Kun Whu's dagger here, or null (<see cref="KunWhuSacrifice" />).</summary>
		public SacrificeTrip? Sacrifice { get; set; }

		/// <summary>The Oracle Manifestations that have come here (<see cref="OracleManifestations" />).</summary>
		public ManifestationRun Manifestations { get; set; } = new();

		/// <summary>The ballistas loosed at the Obsidian Basilisk here (<see cref="BasiliskBallistas" />), and its blood pools so far.</summary>
		public List<BallistaShot> BallistaShots { get; } = [];

		/// <inheritdoc cref="BallistaShots" />
		public int BloodPools { get; set; }

		/// <summary>The Imp's garden here, or null while it is not being fought (<see cref="ImpGarden" />).</summary>
		public GardenRun? Garden { get; set; }

		/// <summary>The Zodiac here, or null before its pull (<see cref="ZodiacSeasons" />).</summary>
		public ZodiacRun? Zodiac { get; set; }

		/// <summary>The mirages Yah Chieng has left the room to, or null while he is there (<see cref="YahChiengMirages" />).</summary>
		public MirageRun? Mirages { get; set; }

		/// <summary>The mantises caged round Remuses' room and how his fight goes, or null before the first tick (<see cref="RemusesMantises" />).</summary>
		public MantisRun? Mantises { get; set; }

		/// <summary>The Protectors the Eyes of Set have called and those they drain (<see cref="EyesOfSet" />).</summary>
		public EyeRun Eyes { get; } = new();

		/// <summary>The fire in the Black Castle's trapped hall and the plates held down, or null before the first tick (<see cref="FireTraps" />).</summary>
		public FireRun? Fire { get; set; }

		/// <summary>The night in Conarch Village here, or null before its player is in (<see cref="ConarchNight" />).</summary>
		public NightRun? Night { get; set; }

		/// <summary>The pirates boarding the player's ship here, or null before they are in (<see cref="PirateAmbush" />).</summary>
		public BoardingRun? Boarding { get; set; }

		/// <summary>The effects an encounter has put on someone here, each with what is left of it.</summary>
		public List<EncounterEffect> EncounterEffects { get; } = [];

		/// <summary>The bosses' death spawns here still waiting out their delay.</summary>
		public PendingDeathSpawns DeathSpawns { get; } = new();

		public Zone(uint mapId, ILogger? logger = null)
		{
			MapId = mapId;
			_loop = new Lazy<WorkLoop>(() => new WorkLoop($"Zone {MapId}/{InstanceId}", logger ?? NullLogger.Instance)
			{
				Owner = this
			});
		}

		/// <summary>Claims the next tick; false while the previous one is still queued or running.</summary>
		public bool TryBeginTick()
		{
			return Interlocked.CompareExchange(ref _tickPending, 1, 0) == 0;
		}

		public void EndTick()
		{
			Volatile.Write(ref _tickPending, 0);
		}

		/// <summary>Stops the loop, if the zone ever started one, once its queued work has run.</summary>
		public Task StopAsync()
		{
			return _loop.IsValueCreated
				? _loop.Value.StopAsync()
				: Task.CompletedTask;
		}

		/// <summary>
		///     Starts (or restarts) an object's harvest visual sequence. The caller has already sent its opening
		///     fade-out; this schedules everything that follows.
		/// </summary>
		public void StartVisualSequence(LiveWorldObject obj)
		{
			_visualSequences[obj.Handle] = new DynelVisualSequence(obj);
		}

		/// <summary>
		///     Advances every running sequence by <paramref name="deltaSeconds" /> and yields the steps that came due.
		/// </summary>
		public IEnumerable<DueDynelVisualStep> TickVisualSequences(double deltaSeconds)
		{
			foreach (var sequence in _visualSequences.Values)
			{
				foreach (var step in sequence.Advance(deltaSeconds))
					yield return new DueDynelVisualStep(this, sequence.Object, step);

				if (sequence.IsFinished)
					_visualSequences.TryRemove(sequence.Object.Handle, out _);
			}

			foreach (var (handle, (obj, secondsLeft)) in _destructibleRestores)
			{
				if (secondsLeft - deltaSeconds > 0)
				{
					_destructibleRestores[handle] = (obj, secondsLeft - deltaSeconds);
					continue;
				}

				_destructibleRestores.TryRemove(handle, out _);
				yield return new DueDynelVisualStep(this, obj, DynelVisualStep.DestructibleRestore);
			}
		}

		// The broken destructibles waiting to stand again, each with the seconds left. Keyed by handle, like the
		// visual sequences.
		private readonly ConcurrentDictionary<uint, (LiveWorldObject Object, double SecondsLeft)> _destructibleRestores = new ConcurrentDictionary<uint, (LiveWorldObject, double)>();

		/// <summary>A destructible broke: it stands again in <paramref name="seconds" /> (its kind's respawn time).</summary>
		public void ScheduleDestructibleRestore(LiveWorldObject obj, double seconds)
		{
			_destructibleRestores[obj.Handle] = (obj, seconds);
		}

		/// <summary>
		///     How long a harvest node keeps its "being gathered" map pin after the last swing on it.
		/// </summary>
		/// <remarks>
		///     Retail restores the node's own kind 10-15 s after the last health drop of a bout (10 s on 7 of 16 bouts,
		///     never sooner), counted from the last swing rather than the first, so a bout of four swings holds the pin
		///     for roughly 40 s.
		/// </remarks>
		public const double GatheringPinSeconds = 10.0;

		/// <summary>How long a door opened by use stands open before it closes itself.</summary>
		/// <remarks>
		///     Retail closes it 15.4-15.7 s after the open on 60 of the 63 open/close pairs in the corpus, across doors
		///     and gates (median 15.48 s); the City of Tortage (4020) West Gate closes 15.4-15.5 s after each of its
		///     opens. It is not universal: the other three, all King Conan's Throne Room (map 2040), close at about
		///     10 s, and this closes that door at 15.5 s too. The open time is per object: a row that states its own
		///     (<c>WorldObject.OpenSeconds</c>, the Strong Gate's) overrides this.
		/// </remarks>
		public const double DoorOpenSeconds = 15.5;

		/// <summary>How long after its open animation an opened door's collision drops.</summary>
		/// <remarks>
		///     Retail plays <c>object_open</c> first and sends the kd-tree 0 after it: across the corpus the drop follows
		///     78 of 93 opens within 3 s, at a median 0.44 s (p10 0.31 s, p90 0.51 s). The 15 corpus closes of objects
		///     without collision send no kd-tree record at all.
		/// </remarks>
		public const double DoorCollisionDropSeconds = 0.44;

		// The opened doors whose second step is still to come, each with the seconds left: the collision drop of a common
		// door, or the `object_open` that ends a transition door's `object_opening`. Keyed by handle, like the doors.
		private readonly ConcurrentDictionary<uint, (LiveWorldObject Door, double SecondsLeft)> _collisionDrops = new ConcurrentDictionary<uint, (LiveWorldObject, double)>();

		// The doors standing open, each with the seconds left before it closes. Keyed by handle, so opening an open door
		// restarts its countdown rather than queueing a second close.
		private readonly ConcurrentDictionary<uint, (LiveWorldObject Door, double SecondsLeft)> _openDoors = new ConcurrentDictionary<uint, (LiveWorldObject, double)>();

		/// <summary>A door was opened: start, or restart, its countdown to closing, and arm its second step.</summary>
		/// <remarks>
		///     A transition door (<c>WorldObject.OpeningSeconds</c>) dropped its collision with the use itself, so its
		///     second step is the <c>object_open</c> that ends the transition rather than the drop.
		/// </remarks>
		public void MarkOpen(LiveWorldObject door)
		{
			_openDoors[door.Handle] = (door, door.Row.OpenSeconds ?? DoorOpenSeconds);
			if (door.Row.OpeningSeconds is { } opening)
				_collisionDrops.TryAdd(door.Handle, (door, opening));
			else if (!door.CollisionDropped && door.Row.Kdtree != 0)
				_collisionDrops.TryAdd(door.Handle, (door, DoorCollisionDropSeconds));
		}

		/// <summary>
		///     Counts every pending collision drop down by <paramref name="deltaSeconds" /> and yields the doors whose drop
		///     is due, removing them.
		/// </summary>
		public IEnumerable<LiveWorldObject> TickDoorCollisionDrops(double deltaSeconds)
		{
			foreach (var (handle, (door, left)) in _collisionDrops)
			{
				var remaining = left - deltaSeconds;
				if (remaining > 0)
				{
					_collisionDrops[handle] = (door, remaining);
					continue;
				}

				if (_collisionDrops.TryRemove(handle, out _))
					yield return door;
			}
		}

		/// <summary>
		///     Counts every open door down by <paramref name="deltaSeconds" /> and yields the ones due to close, removing
		///     them.
		/// </summary>
		public IEnumerable<LiveWorldObject> TickOpenDoors(double deltaSeconds)
		{
			foreach (var (handle, (door, left)) in _openDoors)
			{
				var remaining = left - deltaSeconds;
				if (remaining > 0)
				{
					_openDoors[handle] = (door, remaining);
					continue;
				}

				if (_openDoors.TryRemove(handle, out _))
					yield return door;
			}
		}

		// The harvest nodes currently showing the gathering pin, each with the seconds left before its own kind comes
		// back. Keyed by handle, like the visual sequences, so every swing resets the countdown rather than queueing a
		// second one.
		private readonly ConcurrentDictionary<uint, (LiveWorldObject Node, double SecondsLeft)> _gatheringPins = new ConcurrentDictionary<uint, (LiveWorldObject, double)>();

		/// <summary>A swing landed on the node: start, or extend, its gathering pin.</summary>
		/// <returns>
		///     Whether the node was not already showing the pin - the one case it has to go on the wire. A further
		///     swing inside the window only restarts the countdown and sends nothing, which is what retail does: 23 of
		///     23 un-flagged swings in the corpus landed on a node already at <c>ResourceGatheringActive</c>.
		/// </returns>
		public bool MarkGathering(LiveWorldObject node)
		{
			var isNew = !_gatheringPins.ContainsKey(node.Handle);
			_gatheringPins[node.Handle] = (node, GatheringPinSeconds);
			return isNew;
		}

		/// <summary>
		///     Counts every gathering pin down by <paramref name="deltaSeconds" /> and yields the nodes whose window
		///     ran out, removing them.
		/// </summary>
		public IEnumerable<LiveWorldObject> TickGatheringPins(double deltaSeconds)
		{
			foreach (var (handle, (node, left)) in _gatheringPins)
			{
				var remaining = left - deltaSeconds;
				if (remaining > 0)
				{
					_gatheringPins[handle] = (node, remaining);
					continue;
				}

				if (_gatheringPins.TryRemove(handle, out _))
					yield return node;
			}
		}

		/// <summary>
		///     The static world objects within <paramref name="range" /> of <paramref name="position" /> - the interest
		///     query for streaming props as a player walks.
		/// </summary>
		/// <remarks>A linear scan, like the entity queries: adequate at map scale, with a grid as the optimisation.</remarks>
		public IEnumerable<LiveWorldObject> WorldObjectsInRange(Vector3 position, float range)
		{
			foreach (var obj in WorldObjects)
			{
				if (Vector3.Distance(obj.Position, position) <= range)
					yield return obj;
			}
		}

		/// <summary>
		///     Whether a standing breakable object - the Mausoleum wall, a Pict Hut, a weak gate - hides
		///     <paramref name="to" /> from <paramref name="from" />. A broken one does not: it is rubble, open, or gone.
		/// </summary>
		/// <remarks>
		///     The baked collision is the map's static geometry and holds no dynel, so a wall that a player can break
		///     would otherwise be see-through to every mob behind it. Tested at eye height with the terrain check's
		///     three rays (<see cref="TerrainService.EyeHeight" />, <see cref="TerrainService.ShoulderHalfWidth" />): an
		///     object hides a body only when the centre ray and both shoulder rays meet it, so a cocoon-sized object
		///     does not wall off a sightline.
		/// </remarks>
		public bool BreakableBlocksSight(Vector3 from, Vector3 to)
		{
			var eyeFrom = new Vector3(from.X, from.Y + TerrainService.EyeHeight, from.Z); // `from with { ... }` would parse as a query
			var eyeTo = new Vector3(to.X, to.Y + TerrainService.EyeHeight, to.Z);
			var dx = to.X - from.X;
			var dz = to.Z - from.Z;
			var horizontal = MathF.Sqrt(dx * dx + dz * dz);
			var side = horizontal < 1e-3f ? Vector3.Zero : new Vector3(-dz / horizontal, 0, dx / horizontal) * TerrainService.ShoulderHalfWidth;

			foreach (var obj in WorldObjects)
			{
				if (obj.Breakable == null || obj.IsBroken)
					continue;

				if (obj.BoxBlocks(eyeFrom, eyeTo) && obj.BoxBlocks(eyeFrom + side, eyeTo + side) && obj.BoxBlocks(eyeFrom - side, eyeTo - side))
					return true;
			}

			return false;
		}

		/// <summary>The object a client-supplied wire handle refers to.</summary>
		/// <remarks>
		///     The only way back from a handle to a row: the handle is minted by this zone, so nothing else can
		///     resolve it.
		/// </remarks>
		public bool TryGetWorldObject(uint handle, [MaybeNullWhen(false)] out LiveWorldObject obj)
		{
			obj = null;
			foreach (var candidate in WorldObjects)
			{
				if (candidate.Handle != handle)
					continue;

				obj = candidate;
				return true;
			}

			return false;
		}

		/// <summary>
		///     Forgets a world object - the GM delete of a prop - so the zone stops streaming it without a reload.
		/// </summary>
		public void RemoveWorldObject(uint handle)
		{
			WorldObjects = [.. WorldObjects.Where(o => o.Handle != handle)];
		}

		/// <summary>Mints the next free wire handle for something this zone streams - an NPC or a static object.</summary>
		/// <remarks>
		///     One counter serves both: they share the client's handle space, so separate sequences could hand the same
		///     handle to a prop and a creature, and the second spawn would replace the first. The counter stays well
		///     below 0x02000000, where the client's own instance handles live - a player's handle is its character id,
		///     for example 0x0802E5D4.
		/// </remarks>
		public uint AllocateHandle()
		{
			return Interlocked.Increment(ref _nextHandle);
		}

		public void Add(WorldEntity entity)
		{
			_entities[entity.Handle] = entity;
		}

		/// <summary>
		///     Entities within <paramref name="range" /> of <paramref name="position" /> in three dimensions, excluding
		///     <paramref name="excludeHandle" /> - typically the source itself.
		/// </summary>
		public IEnumerable<WorldEntity> EntitiesInRange(Vector3 position, float range, uint? excludeHandle = null)
		{
			foreach (var entity in _entities.Values)
			{
				if (excludeHandle.HasValue && entity.Handle == excludeHandle.Value)
					continue;

				if (Vector3.Distance(entity.Position, position) <= range)
					yield return entity;
			}
		}

		/// <summary>
		///     Players within <paramref name="range" /> of <paramref name="position" /> - the broadcast recipients for
		///     a move, spawn or chat line.
		/// </summary>
		public IEnumerable<WorldEntity> PlayersInRange(Vector3 position, float range, uint? excludeHandle = null)
		{
			return EntitiesInRange(position, range, excludeHandle).Where(e => e.IsPlayer);
		}

		public bool Remove(uint handle)
		{
			return _entities.TryRemove(handle, out _);
		}

		public bool TryGet(uint handle, [MaybeNullWhen(false)] out WorldEntity entity)
		{
			return _entities.TryGetValue(handle, out entity);
		}
	}
}
