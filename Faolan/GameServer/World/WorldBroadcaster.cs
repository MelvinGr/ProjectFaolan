using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core;
using Faolan.Core.Constants;
using Faolan.Core.Database.Interfaces;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Network.Constants;
using Faolan.Core.Network.Protocol;
using Faolan.GameServer.Combat;
using Faolan.GameServer.Quest;
using Faolan.GameServer.Scripting;
using Faolan.GameServer.Wire;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     Who can see what, and the wire that follows from it. The interest pass decides which entities and world
	///     objects each player currently holds; this class turns that decision into packets - the spawn, the despawn,
	///     the move relay, the entry bursts - plus the "relay this record to everyone watching X" family every other
	///     broadcaster is built on.
	/// </summary>
	/// <remarks>
	///     <para>
	///         It reads the world model through <see cref="WorldSimulation" />, loads templates from the database, and
	///         frames every packet on the world conversation (<c>GameEndpoints.WorldSenderEndpoint</c>: sender is the
	///         world system 0x58, receiver the recipient's GameInterfaceType endpoint). The FA015807 body carries the
	///         subject's handle unchanged, so the recipient renders the subject as a separate entity.
	///     </para>
	///     <para>
	///         This class answers that one question and must not grow past it. What belongs elsewhere: what an NPC does
	///         (<see cref="NpcBroadcaster" />), the loot lifecycle (<see cref="LootBroadcaster" />), interacting with a
	///         world object (<see cref="WorldObjectService" />), the quest journal and its markers
	///         (<see cref="QuestBroadcaster" />) and the knockback (<c>Combat/KnockbackService</c>). The dependency on
	///         each is one-way: they call in here for a spawn or a despawn, nothing here calls out to them. The single
	///         deliberate exception is <c>QuestBroadcaster.SendQuestMarkerIfGiver</c>, which a streamed-in NPC needs.
	///     </para>
	/// </remarks>
	public sealed class WorldBroadcaster
	{

		// Dev visualization: when true, an NPC that resolves to an RDB spawn area has that area's label pushed as its
		// overhead nameplate (via SetNameIIR after spawn) so a manual creature-labelling pass can see which area it is in.
		// Off by default; toggled live by the `.togglenpcgroup` GM command (ToggleAreaLabels), with no config.
		//
		// Instance state, deliberately not static: this is a per-world-host toggle and this class is per-host, so a static
		// would be process-global - under `--role login --role realm=<id>` (or the all-in-one dev run) that means one GM's
		// debug nameplates following the other realm's players around.
		private bool _debugAreaLabels;

		private readonly IDatabaseRepository _database;
		private readonly ILogger _logger;

		// _tortageIntro is constructed before the broadcaster (it needs only the sim + DB), so the interest stream can
		// call into it (Casilda's captive pose on stream-in) without a construction cycle.
		private readonly TortageIntroService _tortageIntro;

		private readonly WorldSimulation _sim;

		// Handles for every runtime-spawned entity (loot bags here, NPCs, pets and ambient members on NpcBroadcaster).
		// The range and why it matters are documented on the allocator itself. Shared, and injected rather than built
		// here: a second counter would hand out colliding handles.
		private readonly RuntimeHandleAllocator _handles;

		// Ambient spawn-group pools. Owns the pool state and the spawning; the streaming of what it stands up is
		// NpcBroadcaster.MaintainAmbientPools. Shared with it, so injected - it is needed here only to seed a zone.
		private readonly AmbientPoolService _ambient;

		// Decides the quest-marker byte, the forced quest-item drop and a player's held-quest sets. Shared with
		// QuestBroadcaster (it caches the quest-giver and goal-target tables, so a second instance would duplicate
		// them), which is why it is injected rather than built here.
		private readonly QuestMarkerResolver _questMarkers;

		// The quest wire. One-way: this class calls in (a streamed-in NPC needs its '!' or '?'); it holds nothing here.
		private readonly QuestBroadcaster _quests;

		// Fills a zone with its NPCs and world objects on first entry. Loading is state; the streaming that follows
		// belongs here. Forwarded to below so callers keep one collaborator for a zone.
		private readonly ZonePopulationLoader _zones;

		// Encounter lure/boss swaps and quest ambushes. Forwarded to below: all three are port methods
		// (IWorldOutbound / IQuestOutbound), so the signature has to stay here even though the work does not.
		private readonly EncounterService _encounters;

		public WorldBroadcaster(WorldSimulation sim, IDatabaseRepository database, ILogger logger, TortageIntroService tortageIntro, ComboService combos,
			QuestMarkerResolver questMarkers, QuestBroadcaster quests, RuntimeHandleAllocator handles, AmbientPoolService ambient)
		{
			_handles = handles;
			_ambient = ambient;
			_sim = sim;
			_database = database;
			_logger = logger;
			_tortageIntro = tortageIntro;
			_questMarkers = questMarkers;
			_quests = quests;
			_zones = new ZonePopulationLoader(sim, database, database, combos, _ambient, logger);
			_encounters = new EncounterService(sim, database, _handles, combos, BroadcastEntityDespawn, logger);
		}

		/// <summary>
		///     Re-evaluates quest-gated NPC visibility for one player after their quest state changed (accept, advance or
		///     complete). Reloads their active-quest set, then runs an interest pass so newly-qualified gated NPCs spawn
		///     and no-longer-qualified ones despawn in place, with no player or NPC movement required.
		/// </summary>
		public async Task RefreshQuestVisibility(INetworkClient client)
		{
			var entity = _sim.PlayerWorldEntity(client);
			if (entity == null)
				return;

			await _questMarkers.LoadActiveQuestIds(entity);
			var events = InterestManager.ResolveMove(_sim.World.ZoneForEntity(entity), entity, WorldSimulation.PlayerInterestRange, true);
			await DispatchInterest(events, null, client, entity);
		}

		/// <summary>
		///     Re-runs one player's interest pass with nothing having changed on their side. The world tick calls it on a
		///     slow cadence so that entities which moved themselves are streamed in and out.
		/// </summary>
		/// <remarks>
		///     <para>
		///         Every other interest pass is driven by the player: BroadcastPlayerMove (they moved), BroadcastPlayerEntry
		///         (they arrived), RefreshQuestVisibility (their quests changed). Nothing is driven by the subject moving,
		///         and <c>BroadcastNpcMove</c> only sends to viewers who already hold the handle - so without this sweep, an
		///         NPC that walks out of range of a standing player freezes at its last rendered position and one that walks
		///         in stays invisible until the player next moves. A route walker travels its whole beat, up to 98
		///         waypoints in Old Tarantia, so this is the common case rather than a rare one.
		///     </para>
		///     <para>
		///         It cannot hang off the NPC's own move effect: a route walker emits no per-step effect at all - the beat
		///         is issued to the client once and walked there, with the server only advancing its model - so the entities
		///         most in need of this are exactly the ones with no move to hook.
		///     </para>
		///     <para>
		///         <c>moveBody: null</c> makes this Spawn/Despawn only; the movement itself rides BroadcastNpcMove or the
		///         issued patrol. The mover arguments are left null on purpose: they drive world-object streaming only, and
		///         a static object cannot walk into range.
		///     </para>
		///     <para>
		///         The gate on <c>WorldEntryDelivered</c> is required, not defensive. This is the one sender that reaches a
		///         client on nobody's schedule but the tick's, so it is the one that can reach a client that is still
		///         entering. World entry places the player in the zone - which is what makes them visible to this sweep -
		///         seconds before it flushes its own packets, and in that window the sweep would stream every in-range NPC
		///         to a client that has not yet been told which playfield it is in, stamped with the zone's minted fallback
		///         token instead of the map's. The client drops every one of them, and because the sweep seeds them into the
		///         player's Known set the entry burst then finds nothing in range and never corrects it: every NPC in the
		///         entry radius stays invisible for the whole session while remaining fully alive server-side.
		///         <c>Session.WorldEntered</c> is set well before the packets are built, so it is not the flag to gate on.
		///     </para>
		/// </remarks>
		public async Task ResolveInterest(INetworkClient client)
		{
			if (!client.Session.WorldEntryDelivered)
				return;

			var entity = _sim.PlayerWorldEntity(client);
			if (entity == null)
				return;

			var events = InterestManager.ResolveMove(_sim.World.ZoneForEntity(entity), entity, WorldSimulation.PlayerInterestRange, true);
			await DispatchInterest(events, null);
		}

		/// <summary>
		///     The world objects within interest range at entry, as ready-to-send records in the position retail puts them:
		///     early in the entry stream, before the snapshot.
		/// </summary>
		/// <remarks>
		///     Mirrors BuildEntryNpcBurst in seeding the known set, so the per-move pass afterwards streams only the delta.
		///     No despawns are possible on a fresh entry because the known set starts empty.
		/// </remarks>
		public (List<Rpc> Records, int Total) BuildEntryWorldObjects(INetworkClient client, WorldEntity player, IReadOnlySet<uint> quests)
		{
			var zone = _sim.World.ZoneForEntity(player);
			var (spawn, _) = InterestManager.ResolveWorldObjects(zone, player, WorldSimulation.PlayerInterestRange, quests);
			MarkQuestObjectEffectsPending(player, spawn);

			return ([.. spawn.Select(o => WorldObjectRpc(client, o, zone.PlayfieldToken))], zone.WorldObjects.Count);
		}

		/// <summary>
		///     How long after a quest-gated object is streamed its after-quest effect waits: the client must have built the
		///     object's visual, or it drops the change. A login's objects arrive on the loading screen; the next move a
		///     second and a half later finds them built.
		/// </summary>
		private static readonly TimeSpan QuestEffectSettleTime = TimeSpan.FromSeconds(1.5);

		// Records the quest-gated objects just streamed to this player, so the next settled move sends their effects. A
		// broken destructible is not one of them: its spawn already states it broken (LiveWorldObject.Look), and retail
		// sends nothing after it.
		private static void MarkQuestObjectEffectsPending(WorldEntity player, IEnumerable<LiveWorldObject> streamed)
		{
			foreach (var obj in streamed)
			{
				if (obj.Row.EffectQuestId == null)
					continue;

				if (player.Knowledge.PendingQuestObjectEffects.Count == 0)
					player.Knowledge.PendingQuestObjectEffectsSince = DateTimeOffset.UtcNow;
				player.Knowledge.PendingQuestObjectEffects.Add(obj.Handle);
			}
		}

		/// <summary>
		///     Sends the after-quest effects of the quest-gated objects streamed to this player since the last flush,
		///     once they have had time to build - the beach chain-wall dropping its collision for a player on or past the
		///     Casilda escort. Called on the player's moves; a no-op until something is pending and settled.
		/// </summary>
		/// <remarks>
		///     The quest-state change itself sends the effect when it happens in play
		///     (<c>QuestBroadcaster.ApplyQuestWorldEffects</c>); this covers an object the client receives while already
		///     holding the quest - a login, or walking back into range - where a change sent with the spawn is dropped
		///     and the wall stays solid.
		/// </remarks>
		public async Task FlushPendingQuestObjectEffects(INetworkClient client, WorldEntity player)
		{
			var pending = player.Knowledge.PendingQuestObjectEffects;
			if (pending.Count == 0 || DateTimeOffset.UtcNow - player.Knowledge.PendingQuestObjectEffectsSince < QuestEffectSettleTime)
				return;

			var zone = _sim.World.ZoneForEntity(player);
			foreach (var handle in pending)
			{
				if (!zone.TryGetWorldObject(handle, out var obj))
					continue;

				if (obj.Row.EffectQuestId is not { } quest)
					continue;

				if (!player.Knowledge.ActiveQuestIds.Contains(quest) && !player.Knowledge.CompletedQuestIds.Contains(quest))
					continue;

				// The one effect kind any row ships is SetKdTree to 0, the chain decor dropping its collision -
				// QuestBroadcaster.ApplyQuestWorldEffects reports and skips any other kind.
				if ((DynelVisualChange)obj.Row.EffectDynelState != DynelVisualChange.SetKdTree)
					continue;

				await WorldIir.Send(client, SimpleDynelVisualChangeCodec.Build(SimpleDynelVisualChanges.SetKdTree(WorldObjectColumns.TypeTagForClass(obj.SubOpcode), obj.Handle, 0)));
				_logger.LogInformation("Quest world effect: '{Obj}' 0x{Handle:X8} dropped its collision for {Player} (quest {Quest} held) after streaming in.", obj.Row.Name, obj.Handle, player.Name, quest);
			}

			pending.Clear();
		}

		/// <summary>
		///     Brings the player's rendered world objects in line with interest after a move: spawns what came into range,
		///     despawns what left.
		/// </summary>
		public async Task StreamWorldObjects(INetworkClient client, WorldEntity player)
		{
			var zone = _sim.World.ZoneForEntity(player);
			if (zone.WorldObjects.Count == 0)
				return;

			// On a move the entity's own set is current - BroadcastPlayerMove refreshes it immediately before this.
			var (spawn, despawn) = InterestManager.ResolveWorldObjects(zone, player, WorldSimulation.PlayerInterestRange, player.Knowledge.ActiveQuestIds);

			foreach (var obj in spawn)
				await client.SendAsync(WorldObjectRpc(client, obj, zone.PlayfieldToken));
			MarkQuestObjectEffectsPending(player, spawn);

			foreach (var handle in despawn)
			{
				// Despawn with the object's own class - a Character-classed quit silently misses a world object.
				var classWord = zone.TryGetWorldObject(handle, out var gone)
					? WorldObjectColumns.TypeTagForClass(gone.SubOpcode)
					: WorldObjectColumns.TypeTagForClass(0);
				await SendWorldDespawn(client, zone.PlayfieldToken, handle, classWord);
			}
		}

		// One static world object's FullUpdate, built from its columns and stamped with the live playfield token. The
		// carrier's [u32 len] belongs to the sender, so it is written here rather than by the codec.
		private static Rpc WorldObjectRpc(INetworkClient client, LiveWorldObject obj, uint playfieldToken)
		{
			return new Rpc(GameEndpoints.WorldSenderEndpoint, client.Endpoint(RpcInterfaces.GameInterfaceType), GameInterfaceMethods.DispatchPassBlob,
				// The door's look comes from the live object, not the row, so a door this zone has open streams open
				// (LiveWorldObject.Look). So does a destructible's health: 142 of the 193 shipped harvest nodes were captured mid-harvest, so
				// replaying the captured word would render most of a zone's nodes empty while the server holds them full.
				// And a broken destructible spawns as its break left it (LiveWorldObject.Look).
				s => s.WriteArrayUInt32Length(WorldObjectCodec.Build(obj.Row, obj.Handle, playfieldToken, obj.IsClosed, obj.Health, obj.Look)));
		}

		/// <summary>
		///     Relays a player's behavior (the BehaviorControlCenterIIR swing or cast animation) to every other player who
		///     can already see them, so the attack or cast renders on the other clients - the combat analogue of
		///     <see cref="BroadcastPlayerMove" />.
		/// </summary>
		/// <remarks>
		///     <paramref name="body" /> is the same BCC echo the actor's own client receives and already carries the actor's
		///     handle as instance; retail relays that exact body to nearby players, with only the frame receiver differing
		///     (the other-players-visible capture shows s2c BCC for other-player handles 0x1316xxx). Gated on the viewer's
		///     Known set so a still-loading client is not sent a behavior for a handle it has not built.
		/// </remarks>
		public async Task BroadcastBehaviorToViewers(INetworkClient actor, byte[] body)
		{
			var entity = _sim.PlayerWorldEntity(actor);
			if (entity == null || body == null)
				return;

			var zone = _sim.World.ZoneForEntity(entity);
			if (zone == null)
				return;

			foreach (var viewer in zone.Entities)
			{
				if (!viewer.IsPlayer || viewer.Handle == entity.Handle || viewer.Client == null)
					continue;
				if (!viewer.Knowledge.Known.Contains(entity.Handle))
					continue; // only players who already see the actor (their client has the handle)

				await WorldIir.Send(viewer.Client, body);
			}
		}

		/// <summary>
		///     Despawns a world-owned entity (a killed NPC, an expired loot bag) for every nearby player that actually
		///     holds it in their Known set, removing the handle as it goes. Uses the same n3ToClientQuit packet as a player
		///     despawn.
		/// </summary>
		/// <remarks>
		///     The Known guard is an invariant, not an optimisation: an n3ToClientQuit for a handle the recipient was never
		///     sent crashes the client (<c>pcDynel == null</c>), so a still-loading player in range of an entity it never
		///     received must not get a despawn for it. Interest is the sole NPC spawn path, which makes Known the
		///     authoritative record of what has been sent to a client, and this range-based world-tick path has to consult
		///     it exactly as the interest path does.
		/// </remarks>
		public async Task BroadcastEntityDespawn(WorldEntity entity)
		{
			foreach (var viewer in _sim.World.ZoneForEntity(entity).PlayersInRange(entity.Position, WorldSimulation.PlayerInterestRange))
			{
				if (viewer.Client != null && viewer.Knowledge.Known.Remove(entity.Handle))
					await SendWorldDespawn(viewer.Client, _sim.World.ZoneForEntity(viewer).PlayfieldToken, entity.Handle);
			}
		}

		/// <summary>
		///     Fades an entity out for every player in range (n3ToClientFadeIIR_t) - the graceful despawn used for loot
		///     bags, consumed or expired. Loot bags carry the 0xC87A typetag.
		/// </summary>
		/// <remarks>
		///     Both messages are required: the fade alone leaves the bag on screen. Retail's captured completion is
		///     <c>n3ToClientFade -> UpdateSimpleDynel</c>, where the fade makes the object go away gracefully and the update
		///     states that it is spent. A client that keeps the object keeps everything hanging off it, including whatever
		///     it draws on a lootable.
		/// </remarks>
		public async Task BroadcastEntityFade(WorldEntity entity)
		{
			if (entity.IsLoot)
				ScheduleLootBagQuit(entity);

			var fade = N3ToClientFadeCodec.Build(EntityClass.LootBag, entity.Handle);
			var consumed = UpdateSimpleDynelCodec.Build(entity.Handle);
			foreach (var viewer in _sim.World.ZoneForEntity(entity).PlayersInRange(entity.Position, WorldSimulation.PlayerInterestRange))
			{
				if (viewer.Client == null)
					continue;

				await viewer.Client.SendAsync(new Rpc(GameEndpoints.WorldSenderEndpoint, viewer.Client.Endpoint(RpcInterfaces.GameInterfaceType), GameInterfaceMethods.DispatchPassBlob,
					s => s.WriteArrayUInt32Length(fade)));
				await viewer.Client.SendAsync(new Rpc(GameEndpoints.WorldSenderEndpoint, viewer.Client.Endpoint(RpcInterfaces.GameInterfaceType), GameInterfaceMethods.DispatchPassBlob,
					s => s.WriteArrayUInt32Length(consumed)));
			}
		}

		/// <summary>
		///     How long after a loot bag's fade retail removes it: the median of the 1,703 fade-to-quit pairs in the corpus,
		///     which cluster between 3.5 s (10th percentile) and 4.0 s (90th).
		/// </summary>
		public static readonly TimeSpan LootBagQuitDelay = TimeSpan.FromSeconds(3.7);

		/// <summary>
		///     Removes a faded loot bag from every client that holds it, <see cref="LootBagQuitDelay" /> after the fade:
		///     the fade and the consumed visual alone leave the object, and with it the lootable sparkle and name, on every
		///     client that did not loot it. [V2: Hoxxling_mage-heraldofxotli_login_gameplay.tshark.json frame 1548, the
		///     bag's n3ToClientQuit after its fade at frame 1491]
		/// </summary>
		private void ScheduleLootBagQuit(WorldEntity bag)
		{
			if (bag.LootRecipients.Count == 0)
				return;

			var zone = _sim.World.ZoneForEntity(bag);
			var recipients = bag.LootRecipients.ToArray();
			bag.LootRecipients.Clear();
			Task.RunAfter(LootBagQuitDelay, () => WorldSimulation.RunInZone(zone, async () =>
			{
				foreach (var recipient in recipients)
				{
					// Only the same player object, still in this zone: a relogged player's new client never got the bag.
					if (recipient.Client != null && zone.TryGet(recipient.Handle, out var current) && ReferenceEquals(current, recipient))
						await SendWorldDespawn(recipient.Client, zone.PlayfieldToken, bag.Handle, EntityClass.LootBag);
				}
			}), _logger);
		}

		/// <summary>
		///     The defender's shield rose changed - an NPC engaged or its shift timer moved a guard, or a player moved one
		///     of theirs. Sends the CombatShieldIIR to every viewer that has the defender confirmed.
		/// </summary>
		/// <remarks>
		///     Gated on Confirmed rather than Known, the same rule the heartbeat uses: the rose is drawn on the dynel, so a
		///     still-loading client has nothing to draw it over. The owner is skipped when the defender is a player, because
		///     the client sets stat 0xA5 locally before sending it up and an echo would only re-apply what it already drew.
		/// </remarks>
		public async Task BroadcastShieldRose(WorldEntity entity)
		{
			ArgumentNullException.ThrowIfNull(entity);
			var record = CombatShieldCodec.Build(entity.Handle, entity.ShieldDistribution);

			foreach (var viewer in _sim.World.ZoneForEntity(entity).PlayersInRange(entity.Position, WorldSimulation.PlayerInterestRange))
			{
				if (viewer.Handle == entity.Handle)
					continue;

				if (viewer.Client != null && viewer.Knowledge.Confirmed.Contains(entity.Handle))
					await WorldIir.Send(viewer.Client, record);
			}
		}

		/// <summary>
		///     Sends records describing what an entity is doing to every viewer that can see it - the general form of the
		///     Broadcast* methods below, for a sequence that has no single name.
		/// </summary>
		/// <remarks>
		///     <para>
		///         The rule it serves: a record addressed to a subject, describing world-visible state, goes to everyone who
		///         can see that subject. Measured rather than assumed - in the two-client capture
		///         (<c>login_2-clients_group-trade-friend</c>, the only one with two game connections) every subject of
		///         <c>MoveTaskIIR</c> (12/12), <c>BehaviorControlCenterIIR</c> (11/11), <c>LookAtIIR</c> (8/8),
		///         <c>StatUpdateIIR</c> (9/9) and <c>StopIIR</c> (4/4) appears on both clients' streams. What is genuinely
		///         per-player is the player's own state - <c>FullPlayerCharacterIIR</c> 0/2, <c>FeedbackIIR</c> 0/2,
		///         <c>UpdateInventoryIIR</c> 0/2 - plus a despawn, which is per viewer by interest
		///         (<c>N3ToClientQuitIIR</c> 2/44). <c>--report broadcast-check</c> re-measures it.
		///     </para>
		///     <para>
		///         Not every record of a broadcast type is a broadcast: a <c>BehaviorControlCenterIIR</c> carrying an ack is
		///         a reply to the actor's own request, and the two-client capture contains no combat so it cannot speak for
		///         those. Use this when the record says what an entity did, not when it answers what a client asked.
		///     </para>
		/// </remarks>
		public async Task BroadcastEntityRecords(WorldEntity subject, params byte[][] records)
		{
			ArgumentNullException.ThrowIfNull(subject);
			ArgumentNullException.ThrowIfNull(records);

			foreach (var viewer in _sim.World.ZoneForEntity(subject).PlayersInRange(subject.Position, WorldSimulation.PlayerInterestRange))
			{
				if (viewer.Client == null || !viewer.Knowledge.Known.Contains(subject.Handle))
					continue;

				foreach (var record in records)
					await WorldIir.Send(viewer.Client, record);
			}
		}

		/// <summary>
		///     Sends a hit's record to every player who can see its <paramref name="target" />, except the
		///     <paramref name="attacker" />, whose own client is sent it directly.
		/// </summary>
		/// <remarks>
		///     Retail tells a bystander about another player's hit on an NPC with that player's <c>DamageResultIIR</c>
		///     and never with the NPC's health: in the 15-17 barbarian capture, all 74 hits by other players on NPCs reach
		///     the capturing client as a <c>DamageResultIIR</c>, and none brings a <c>StatUpdateIIR</c> for the NPC within
		///     a second.
		/// </remarks>
		public Task BroadcastHitToOtherViewers(WorldEntity target, WorldEntity? attacker, byte[] record)
		{
			return BroadcastToViewersOf(target, attacker?.Handle ?? 0, record);
		}

		/// <summary>
		///     Sends an NPC's attack on <paramref name="victim" />'s player to every other player who can see
		///     <paramref name="subjectHandle" />: the NPC itself for its attack records, the victim for the hit's
		///     <c>DamageResultIIR</c>. The victim is sent it directly.
		/// </summary>
		/// <remarks>
		///     Retail shows a bystander a creature's attack on another player exactly as it shows the victim: across the
		///     13-15, 15-17 and 17-18 barbarian captures, 199 of 201 NPC hits on other players reach the capturing client
		///     as the creature's own attack record naming the victim, beside the hit's <c>DamageResultIIR</c>. The attack
		///     record plays the creature's swing on the bystander's screen. Neither record moves the victim's health bar
		///     there: the client skips a <c>DamageResultIIR</c> whose source is a dynel it has loaded (<c>0x148bf20</c>),
		///     and applies the attack record's result to its own player only.
		/// </remarks>
		public Task BroadcastNpcAttackToViewers(INetworkClient victim, uint subjectHandle, byte[] record)
		{
			ArgumentNullException.ThrowIfNull(victim);
			ArgumentNullException.ThrowIfNull(record);

			var player = _sim.PlayerWorldEntity(victim);
			if (player == null)
				return Task.CompletedTask;

			if (subjectHandle == player.Handle)
				return BroadcastToViewersOf(player, player.Handle, record);

			return _sim.World.ZoneForEntity(player).TryGet(subjectHandle, out var subject)
				? BroadcastToViewersOf(subject, player.Handle, record)
				: Task.CompletedTask;
		}

		/// <summary>
		///     Sends <paramref name="record" /> to every player in range whose client has <paramref name="subject" />
		///     loaded, except <paramref name="exceptHandle" />.
		/// </summary>
		private async Task BroadcastToViewersOf(WorldEntity subject, uint exceptHandle, byte[] record)
		{
			foreach (var viewer in _sim.World.ZoneForEntity(subject).PlayersInRange(subject.Position, WorldSimulation.PlayerInterestRange))
			{
				if (viewer.Client == null || viewer.Handle == exceptHandle || !viewer.Knowledge.Known.Contains(subject.Handle))
					continue;

				await WorldIir.Send(viewer.Client, record);
			}
		}

		/// <summary>
		///     Relays a record about <paramref name="player" /> - a RegenIIR tick or a StatDamageIIR - to every other client
		///     that has them spawned, as retail does: a groupmate's 500 regen ticks and 388 health StatDamage records reach
		///     the capturing client in the 5-10 group capture.
		/// </summary>
		public Task RelayPlayerRecordToViewers(INetworkClient player, byte[] record)
		{
			return _sim.PlayerWorldEntity(player) is { } entity
				? BroadcastToViewersOf(entity, entity.Handle, record)
				: Task.CompletedTask;
		}

		/// <summary>
		///     A heal took <paramref name="player" />'s health from <paramref name="healthBefore" /> to full: states the
		///     absolute health to everyone who has them spawned. Does nothing for any other change.
		/// </summary>
		/// <remarks>
		///     Retail follows the heal that fills another player's health with a health <c>StatUpdateIIR</c> about them in
		///     9,972 of 10,028 captured cases, within 0.3 s. A watcher otherwise only adds up deltas, so a swing its client
		///     never played leaves its copy wrong; this is what puts it right.
		/// </remarks>
		public Task RelayFullHealthToViewers(INetworkClient player, EntityVitals vitals, uint healthBefore)
		{
			if (healthBefore >= vitals.MaxHealth || vitals.Health < vitals.MaxHealth || _sim.PlayerWorldEntity(player) is not { } entity)
				return Task.CompletedTask;

			var health = new CharacterStatBlock().SetRaw(CharacterStatId.HealthCurrent, vitals.Health * 100);
			return RelayPlayerRecordToViewers(player, StatUpdateCodec.Build(entity.Handle, health));
		}

		/// <summary>
		///     Puts a player who has just finished loading in play for every client that already has them spawned
		///     (CharInPlayIIR, addressed to the viewer and naming the player).
		/// </summary>
		/// <remarks>
		///     Those viewers were sent the player not in play (SimpleCharFullUpdateIIR.DefaultCoreCharIirHeader), and their
		///     client applies no hit and no stat update to a character until it is in play, so the player's health bar
		///     would stay full on their screen. Retail sends this record to the watching clients when a player who
		///     arrived loading comes into play (327 of the 363 such spawns across the retail corpus, 325 of them within a minute).
		/// </remarks>
		public Task BroadcastCharInPlay(WorldEntity player)
		{
			return BroadcastToViewersOf(player, player.Handle, CharInPlayCodec.Build(new CharInPlayIIR(player.Handle)));
		}

		/// <summary>
		///     On disconnect or logout: despawns the leaving player for everyone who could see them (n3ToClientQuit),
		///     before the entity is removed from the zone.
		/// </summary>
		/// <returns>
		///     The dispatch task, so the caller can fire and forget - the connection is going away. A no-op with no viewers.
		/// </returns>
		public Task BroadcastPlayerDespawn(WorldEntity leaver)
		{
			var events = InterestManager.ResolveRemove(_sim.World.ZoneForEntity(leaver), leaver);
			return DispatchInterest(events, null);
		}

		/// <summary>
		///     After world entry: spawns the entering player to nearby other players.
		/// </summary>
		/// <remarks>
		///     The entering player's own NPC set rides the entry burst (<see cref="BuildEntryNpcBurst" />) and is already in
		///     Known, so the interest pass streams no NPCs here and only the spawn-me-to-viewers half fires. Interest
		///     remains the sole path for the streamed delta as the player then walks.
		/// </remarks>
		public async Task BroadcastPlayerEntry(INetworkClient client)
		{
			// A player's record is built per send, so the precondition is a live entity, not a cached SpawnBody.
			var entity = _sim.PlayerWorldEntity(client);
			if (entity == null)
				return;

			var zone = _sim.World.ZoneForEntity(entity);

			// The burst NPCs are already in Known (BuildEntryNpcBurst), so includeNonPlayers here re-confirms them in
			// range without re-spawning; its real job at entry is spawning this player to nearby viewers.
			var events = InterestManager.ResolveMove(zone, entity, WorldSimulation.PlayerInterestRange, true, true);
			await DispatchInterest(events, null);
		}

		/// <summary>
		///     After a player's move: updates interest and broadcasts the resulting spawns and moves to nearby players.
		/// </summary>
		/// <param name="moveBody">
		///     The mover's own CharDCMove carrier verbatim, with only the env byte cleared, never a reconstruction. Retail
		///     relays a move byte-for-byte: across the corpus 9,438 of 9,932 c2s moves reappear s2c identical bar that byte,
		///     and in xxx_2clients_jumping all 35 do, to both clients. Relaying the bytes also keeps this end out of the
		///     flag-gated layout - how many rotation floats flag1 bit 4 implies, where a jump's acceleration vector sits
		///     (docs/re/chardcmove-grammar.md) - which a rebuild from parsed fields would have to know.
		/// </param>
		/// <param name="position">The accepted position, the same one the body carries. Drives interest only.</param>
		public async Task BroadcastPlayerMove(INetworkClient client, byte[] moveBody, Vector3 position)
		{
			var entity = _sim.PlayerWorldEntity(client);
			if (entity == null)
				return;

			// Advance the player's model position to where they actually are before computing interest; left frozen at the
			// entry point, only entities within range of that one spot would ever stream. This is also what makes other
			// players see this one at its live position.
			entity.Position = position;

			// includeNonPlayers: stream the zone's NPCs to this player as they move. The burst only renders the NPCs near
			// the entry point; this fills in the rest of the map. Burst NPCs are already in the player's Known set,
			// seeded at entry, so they are not re-spawned.
			var events = InterestManager.ResolveMove(_sim.World.ZoneForEntity(entity), entity, WorldSimulation.PlayerInterestRange, true);
			var spawns = 0;
			var despawns = 0;
			foreach (var ev in events)
			{
				if (ev.Recipient.Handle == entity.Handle && ev.Type == InterestEventType.Spawn)
					spawns++;
				else if (ev.Recipient.Handle == entity.Handle && ev.Type == InterestEventType.Despawn)
					despawns++;
			}

			if (spawns > 0 || despawns > 0)
			{
				_logger.LogInformation("Interest: {Player} at {Pos} -> streamed +{Spawns} / -{Despawns} entities (now knows {Known}).", entity.Name, entity.Position, spawns, despawns,
					entity.Knowledge.Known.Count);
			}

			await DispatchInterest(events, moveBody, client, entity);
		}

		public Task BroadcastSpellToViewers(INetworkClient caster, byte[] body)
		{
			return BroadcastIirToViewers(caster, body);
		}

		/// <summary>
		///     Sends one IIR body about <paramref name="actor" /> to every other player whose client already has the
		///     actor's handle. The actor never gets it.
		/// </summary>
		public async Task BroadcastIirToViewers(INetworkClient actor, byte[] body)
		{
			var entity = _sim.PlayerWorldEntity(actor);
			if (entity == null || body == null)
				return;

			var zone = _sim.World.ZoneForEntity(entity);
			if (zone == null)
				return;

			foreach (var viewer in zone.Entities)
			{
				if (!viewer.IsPlayer || viewer.Handle == entity.Handle || viewer.Client == null)
					continue;
				if (!viewer.Knowledge.Known.Contains(entity.Handle))
					continue; // only players who already see the caster (their client has the handle)

				await WorldIir.Send(viewer.Client, body);
			}
		}

		/// <summary>
		///     A player's stat change that other players must see. The mount is the clearest case: the ride buff is relayed
		///     by SendMagicBuffIir, but the client renders the horse from the StatUpd carrying Mount and MountMonsterScale, so
		///     without this the actor sits on a mount only on their own screen.
		/// </summary>
		/// <remarks>
		///     The stat body names the entity and the client argument only frames the receiver, so the same block is rebuilt
		///     per viewer, exactly as <see cref="BroadcastSpellToViewers" /> does with the ApplySpell body. Never relay for
		///     a handle the viewer's client has not built.
		/// </remarks>
		public async Task BroadcastStatsToViewers(INetworkClient actor, CharacterStatBlock stats)
		{
			var entity = _sim.PlayerWorldEntity(actor);
			if (entity == null)
				return;

			foreach (var viewer in _sim.World.ZoneForEntity(entity).Entities)
			{
				if (!viewer.IsPlayer || viewer.Handle == entity.Handle || viewer.Client == null)
					continue;
				if (!viewer.Knowledge.Known.Contains(entity.Handle))
					continue;

				await viewer.Client.SendAsync(GameWire.BuildStatUpdate(viewer.Client, stats, entity.Handle));
			}
		}

		/// <summary>
		///     Builds the in-range NPC spawns for the world-entry burst: the close NPCs retail ships before the client's
		///     first move (fr64-75 in the Hoxxling beach login capture), rather than dribbling them out as a post-load
		///     interest volley.
		/// </summary>
		/// <remarks>
		///     Each NPC is seeded into the entering player's Known set, so the interest layer
		///     (<see cref="BroadcastPlayerMove" />) streams only the delta as the player walks and never re-spawns or culls
		///     the initial set. Each handle is registered against its name and template for click routing, exactly as
		///     DispatchInterest does for a streamed spawn. The entering player is spawned to other viewers separately, by
		///     <see cref="BroadcastPlayerEntry" />.
		/// </remarks>
		/// <returns>
		///     The framed FA015807 records to append to the entry burst, plus the NPCs themselves - their quest markers and
		///     captive pose ride <see cref="SendEntryNpcFollowups" /> after the burst flush, because those are separate
		///     IIRs rather than spawn records.
		/// </returns>
		public async Task<(List<Rpc> Records, List<WorldEntity> Npcs)> BuildEntryNpcBurst(INetworkClient client)
		{
			var records = new List<Rpc>();
			var npcs = new List<WorldEntity>();

			// Gated on the player having a live entity, never on their SpawnBody: a player's record is rebuilt from live
			// state per send, so they never hold one, and the records built here are the NPCs' anyway.
			var entity = _sim.PlayerWorldEntity(client);
			if (entity == null)
				return (records, npcs);

			// Seed the player's active and completed quest set first so quest-gated NPCs are correctly included or
			// excluded in the burst from the very start.
			await _questMarkers.LoadActiveQuestIds(entity);

			var zone = _sim.World.ZoneForEntity(entity);
			var token = zone.PlayfieldToken;
			foreach (var npc in zone.EntitiesInRange(entity.Position, WorldSimulation.PlayerInterestRange, entity.Handle))
			{
				if (npc.IsPlayer || npc.IsLoot || npc.IsDead || npc.SpawnBody == null)
					continue;
				if (!npc.IsVisibleTo(entity))
					continue; // a quest-gated NPC the player does not qualify for yet - treat as not in range
				if (!entity.Knowledge.Known.Add(npc.Handle))
					continue; // already seeded (idempotent guard)

				if (npc.Name != null)
				{
					client.Session.SpawnedNpcNamesByHandle[npc.Handle] = npc.Name;
					client.Session.SpawnedNpcTemplatesByHandle[npc.Handle] = npc.NpcTemplateId;
				}

				NoteSentPosture(entity, npc);
				records.Add(BuildWorldSpawnRecord(client, npc, token));
				npcs.Add(npc);
			}

			return (records, npcs);
		}

		/// <summary>
		///     Resolves the playfield token a map's world entry will stamp, for a cross-map teleport's destination announce.
		/// </summary>
		/// <remarks>
		///     The map's real playfield-instance token is threaded through map change, spawn, world objects and the snapshot
		///     so they agree by construction. It is sourced per map from <c>Map.PlayfieldToken</c>: the value the client
		///     scopes the character to when it loads that playfield, and the key it uses for per-area behaviour such as
		///     mount permission - a wrong token makes Old Tarantia read as the no-mount Tortage beach. A found map with an
		///     un-captured token (0) falls back to the standard playfield token, because 0 is the documented "no per-map
		///     override" state that most maps are in, not a lookup failure.
		/// </remarks>
		/// <exception cref="InvalidOperationException">The map id does not exist.</exception>
		public async Task<uint> ResolveMapPlayfieldToken(uint mapId)
		{
			var map = await _database.GetMap(mapId) ?? throw new InvalidOperationException($"ResolveMapPlayfieldToken: map {mapId} not found");
			return map.PlayfieldToken != 0
				? map.PlayfieldToken
				: WorldState.DefaultPlayfieldToken;
		}

		/// <summary>
		///     The per-NPC follow-ups for the entry-burst NPCs (<see cref="BuildEntryNpcBurst" />): the quest markers and
		///     the Casilda captive pose that DispatchInterest sends right after a streamed spawn.
		/// </summary>
		/// <remarks>
		///     Sent after the burst flush, because these are separate IIRs rather than FA015807 spawn records, but still
		///     before the player starts moving.
		/// </remarks>
		public async Task SendEntryNpcFollowups(INetworkClient client, List<WorldEntity> burstNpcs)
		{
			foreach (var npc in burstNpcs)
			{
				// The quest-giver marker from this viewer's quest state: '!' available, '?' ready to turn in, or none. The
				// marker context is cached per character.
				await _quests.SendQuestMarkerIfGiver(client, npc);

				// A not-yet-freed Casilda streams in chained, in the captive struggle pose.
				if (npc.NpcTemplateId == TortageIntroService.CasildaTemplateId && client.Session.Character != null && !await _tortageIntro.IsCasildaFreed(client.Session.Character.Id))
					await _tortageIntro.SendCasildaPose(client, npc.Handle, true);

				// Dev nameplate override, gated on .togglenpcgroup.
				if (_debugAreaLabels && npc.OverheadNameOverride is { } overrideName)
					await SendSetName(client, npc.Handle, overrideName);
			}
		}

		/// <summary>
		///     `.togglenpcgroup`: flips the dev spawn-area nameplate labels for this world host, then re-applies them to
		///     every labelled NPC the caller already knows in their zone - pushing the area label when turning on, or
		///     restoring the plain creature name (which matches the client's LDB name) when turning off - so the toggle is
		///     visible without a re-stream. NPCs that stream in later pick it up in SendWorldSpawn.
		/// </summary>
		/// <returns>Whether labels are now on, and how many nameplates were re-applied.</returns>
		public async Task<(bool On, int Affected)> ToggleAreaLabels(INetworkClient client)
		{
			_debugAreaLabels = !_debugAreaLabels;
			var player = _sim.PlayerWorldEntity(client);
			var affected = 0;
			if (player != null)
			{
				foreach (var npc in _sim.World.ZoneForEntity(player).Entities)
				{
					if (npc.OverheadNameOverride is not { } label || !player.Knowledge.Known.Contains(npc.Handle))
						continue;

					await SendSetName(client, npc.Handle, _debugAreaLabels
						? label
						: npc.Name ?? "");
					affected++;
				}
			}

			return (_debugAreaLabels, affected);
		}

		/// <summary>
		///     Dispatches an entity interest pass and, for the moving or refreshing player, the static world-object pass.
		/// </summary>
		/// <remarks>
		///     The two passes are fused into one call on purpose. They are the same concern - bring this player's view in
		///     line with what is near them - but obey different known-set rules, and taking the player here is what stops a
		///     caller dispatching one half without the other.
		/// </remarks>
		/// <param name="moveBody">
		///     The mover's own move carrier, required to forward Move events. Null on entry, which produces only Spawn and
		///     Despawn events.
		/// </param>
		private async Task DispatchInterest(IReadOnlyList<InterestEvent> events, byte[]? moveBody, INetworkClient? mover = null, WorldEntity? moverEntity = null)
		{
			if (mover != null && moverEntity != null)
				await StreamWorldObjects(mover, moverEntity);

			foreach (var ev in events)
			{
				var recipient = ev.Recipient.Client;
				if (recipient == null)
					continue;

				switch (ev.Type)
				{
					// A player is spawnable when it has a live entity (its record is built per send); everything else
					// still needs its prepared body.
					case InterestEventType.Spawn when ev.Subject.IsPlayer || ev.Subject.SpawnBody != null:
					{
						// Register a streamed-in NPC's handle -> name + template so clicking it routes to the right
						// conversation/shop by the stable template key (the same map the world-burst spawns use; players
						// are not conversation targets).
						if (ev.Subject is { IsPlayer: false, IsLoot: false })
						{
							recipient.Session.SpawnedNpcNamesByHandle[ev.Subject.Handle] = ev.Subject.Name;
							recipient.Session.SpawnedNpcTemplatesByHandle[ev.Subject.Handle] = ev.Subject.NpcTemplateId;
						}

						await SendWorldSpawn(recipient, ev.Subject);

						// A mounted player's spawn record cannot show the mount: the client renders the horse from the
						// Mount and MountMonsterScale stats, so those are sent straight after the spawn. Without them, walking
						// up to a mounted player shows them on foot.
						if (ev.Subject is { IsPlayer: true, IsMounted: true, MountRideStat: > 0 })
						{
							await recipient.SendAsync(GameWire.BuildStatUpdate(recipient, new CharacterStatBlock
							{
								[CharacterStatId.Mount] = ev.Subject.MountRideStat,
								[CharacterStatId.MountMonsterScale] = ev.Subject.MountRideScale
							}, ev.Subject.Handle));
						}

						// A client never polls 0x2020 for another player, so a player handle is confirmed here instead.
						PlayerKnowledge.NotePlayerSpawnSent(ev.Recipient, ev.Subject);

						// When a quest-giver NPC enters view, set its marker from this viewer's quest state: '!'
						// available, '?' ready to turn in, or none active. Recomputed per entry, so it transitions as
						// the player accepts and completes.
						if (ev.Subject is { IsPlayer: false, IsLoot: false })
							await _quests.SendQuestMarkerIfGiver(recipient, ev.Subject);
						// A route walker's beat is armed here, not sent: retail lets the client settle the spawn before
						// handing it a timed walk (p50 4.02s between the two over 2,519 captured NPCs; only 3% inside
						// 0.1s), and sending both in the same instant makes a freshly-spawned NPC dash its first laps. The
						// tick fires the beat to everyone in range once the delay elapses - see
						// WorldState.RoutePatrolDelaySeconds.
						//
						// The client walks the beat, and the server's model walks the same polyline itself
						// (WorldState.WalkRoute) at the route's own captured speed, so the NPC's death pose, loot bag and
						// aggro land where the player saw it without costing a packet per 6 units.
						//
						// Known gap: the body is anchored at the entity's spawn, so a viewer arriving mid-lap is told to
						// start the walk from the beginning. Retail's own form carries [duration][remaining] - 535 of 759
						// captured multi-point patrol nodes do - which is presumably how it hands a late viewer the rest of
						// the beat.
						if (ev.Subject is { IsPlayer: false, Route.WalksRoute: true })
							ev.Subject.Route.RoutePatrolDelayRemaining = WorldState.RoutePatrolDelaySeconds;
						// A not-yet-freed Casilda streams in chained, in the captive struggle pose; once the player has
						// freed her she streams in normally and follows. Per viewer and per instance (the beach is Solo).
						if (ev.Subject is { IsPlayer: false, NpcTemplateId: TortageIntroService.CasildaTemplateId } && recipient.Session.Character != null &&
						    !await _tortageIntro.IsCasildaFreed(recipient.Session.Character.Id))
							await _tortageIntro.SendCasildaPose(recipient, ev.Subject.Handle, true);
						break;
					}

					case InterestEventType.Move when moveBody != null:
					{
						await SendWorldMove(recipient, moveBody);
						break;
					}

					case InterestEventType.Despawn:
					{
						await SendWorldDespawn(recipient, _sim.World.ZoneForEntity(ev.Recipient).PlayfieldToken, ev.Subject.Handle);
						break;
					}
				}
			}
		}

		/// <summary>
		///     Removes the subject from <paramref name="recipient" />'s view - the n3ToClientQuit despawn.
		/// </summary>
		/// <remarks>
		///     Stamped with the recipient's own instance playfield token (<c>ZoneForEntity(recipient).PlayfieldToken</c> at
		///     the call site): the burst's value for a replayed playfield, which is what the client learned at entry, else
		///     WorldState's minted fallback. The token-is-0 guard is defensive; ZoneFor always mints one.
		/// </remarks>
		internal Task SendWorldDespawn(INetworkClient recipient, uint playfieldToken, uint subjectHandle, uint classWord = EntityClass.Character)
		{
			var token = playfieldToken;
			if (token == 0)
			{
				_logger.LogDebug("World: skip despawn {Subject:X8} for a viewer (playfield token unknown).", subjectHandle);
				return Task.CompletedTask;
			}

			return recipient.SendAsync(new Rpc(GameEndpoints.WorldSenderEndpoint, recipient.Endpoint(RpcInterfaces.GameInterfaceType), GameInterfaceMethods.DispatchPassBlob,
				s => s.WriteArrayUInt32Length(N3ToClientQuitCodec.Build(subjectHandle, token, classWord))));
		}

		/// <summary>
		///     Sends one entity's spawn record to <paramref name="recipient" />.
		/// </summary>
		/// <param name="spawnAnimation">
		///     Marks this one delivery as an entrance: the NPC appeared just now, so the client plays its spawn-in clip
		///     rather than fading it in standing. True only on the respawn path, the one creation event in this world that
		///     retail's own rule would also flag.
		/// </param>
		internal async Task SendWorldSpawn(INetworkClient recipient, WorldEntity subject, bool spawnAnimation = false)
		{
			// A follower's formation bind goes out once, so a viewer streaming it in now never had it: forget the bind and
			// the follower's next step re-sends it.
			if (!subject.IsPlayer)
				subject.FormationBoundTo = null;

			if (!subject.IsPlayer)
				_logger.LogDebug("NpcMove spawn {Npc} 0x{Handle:X}: at ({X:F1},{Y:F1},{Z:F1})", subject.Name, subject.Handle, subject.Position.X, subject.Position.Y,
					subject.Position.Z);

			var playfieldToken = _sim.World.ZoneForEntity(subject).PlayfieldToken;

			// A player's record is rebuilt from live state, never spliced out of a cached one: a cached body would be
			// the FA015807 from that player's own world entry, so a viewer arriving later would be handed a description
			// of them as they were at login - their mount, equipment, level and vanity all frozen. Nothing here is
			// replayed: PlayerCharacterIirs builds the message from code and PlayerSpawnBuilder builds the record from
			// scratch, so calling them per send costs one equipment load and always describes the player as they are now.
			if (subject.IsPlayer)
			{
				var live = await BuildPlayerSpawnBody(subject, playfieldToken);
				if (live == null)
				{
					// No live session to describe. Reported rather than dropped silently: a player that cannot be built is
					// a player nobody can see.
					_logger.LogWarning("Spawn: cannot build a live record for player 0x{Handle:X8} ({Name}) - not sent.", subject.Handle, subject.Name);
					return;
				}

				await recipient.SendAsync(new Rpc(GameEndpoints.WorldSenderEndpoint, recipient.Endpoint(RpcInterfaces.GameInterfaceType), GameInterfaceMethods.DispatchPassBlob,
					s => s.WriteArrayUInt32Length(live)));
			}
			else
			{
				if (_sim.PlayerWorldEntity(recipient) is { } viewer)
					NoteSentPosture(viewer, subject);
				await recipient.SendAsync(BuildWorldSpawnRecord(recipient, subject, playfieldToken, spawnAnimation));
			}

			// Dev nameplate: the client draws an NPC's floating name from its template_id LDB name and ignores the
			// spawn-body `Name`, so overriding the visible name needs a SetNameIIR (0xADCE0CDA). Sent right after the
			// spawn, in TCP order, so the entity and its OverheadText exist before the name lands. Gated on the live
			// `.togglenpcgroup` toggle, so it never touches retail parity.
			if (_debugAreaLabels && subject.OverheadNameOverride is { } overrideName)
				await SendSetName(recipient, subject.Handle, overrideName);

			await SendActiveBuffsOnStreamIn(recipient, subject);
		}

		/// <summary>
		///     Re-states an entity's timed buffs to an observer that streams it into view mid-buff. The observer arrived
		///     after the cast, so they have no apply event to count from and would see no icon; re-sending the apply is
		///     what retail's absolute expiry stamp is for.
		/// </summary>
		/// <remarks>
		///     <para>
		///         The shape is measured (<c>--report buff-on-spawn</c>). Over 17,717 captured spawn bodies and 2,929
		///         applies there is exactly one such record, and it is unique in three independent ways at once, which is
		///         what makes one sighting enough to build from:
		///     </para>
		///     <code>
		///     NecroL80_..._login_spellweaving +135.5s   to 0x0215E80C (a character), spawned 0.00s earlier
		///     `Slayer of the Leviathus Spawn`  18,735,004 cs of 276,480,000 cs (6.8%)
		///     ApplyFrom = 0        - a character reference whose handle is zero: a caster, unspecified
		///     descriptor[3] = 0    - no caster named, so no caster level
		///     CastingLevel = 80    - the target's own level
		///     </code>
		///     <para>
		///         That zero-handle caster is not the same thing as the 11 casterless applies <c>ApplyNoCaster</c> covers.
		///         Those write a zero class word and no reference at all; this one writes the Character class and a zero
		///         instance behind it. The 54-byte data region is identical between the two forms, which is why the payload
		///         factory is shared, but the carrier is not - so <c>ApplyFrom</c> is <c>0u</c> here and <c>null</c> there,
		///         and passing <c>null</c> would build a record retail does not send.
		///     </para>
		///     <para>
		///         It is a separate <c>MagicBuffIIR</c> at the spawn, not a field of the spawn body: none of those 17,717
		///         bodies carries a buff list. <c>MagicBuffDatas.ApplyNowNoCaster</c> is already that form, so nothing new
		///         goes on the wire.
		///     </para>
		///     <para>
		///         It carries the remaining time rather than the base duration, and not via the stamp:
		///         <c>ApplyNowNoCaster</c> computes the stamp from the remaining time it is given, so the two agree.
		///         Sending the full duration and letting the stamp shorten it appears nowhere in the corpus.
		///     </para>
		///     <para>
		///         What one sighting does not settle is which buffs qualify: 1 of 2,929 says it is not every buff on every
		///         stream-in, and the one recorded is a 32-day title buff. Every timed buff the entity holds is sent, which
		///         is the narrowest useful rule - <c>ActiveBuffs</c> only ever holds self-buffs, so this is another player's
		///         own buffs and nothing else.
		///     </para>
		///     <para>
		///         A player's self-cast buff is the exception: it names the player as its own caster, in the same form the
		///         player's own apply takes, rather than the casterless form. That is what retail sends an onlooker for one
		///         (AssassinL23_..._login_buy_from_autionhouse fr1051/fr1055: another player's Shield of the Risen, 1h then
		///         10h, ApplyFrom = the player, Bool2 = 1, descriptor[3] = its level). Sent casterless, an onlooker drew no
		///         shield glow on the player in-client. World
		///         entry applies the shield before any viewer has the player's handle, so a viewer only ever learns of it
		///         here.
		///     </para>
		/// </remarks>
		private static async Task SendActiveBuffsOnStreamIn(INetworkClient recipient, WorldEntity subject)
		{
			if (subject.ActiveBuffs.IsEmpty)
				return;

			var now = DateTimeOffset.UtcNow;
			foreach (var (wireId, buff) in subject.ActiveBuffs.ToArray())
			{
				if (BuildStreamInApply(subject, wireId, buff, now) is not { } record)
					continue;

				await recipient.SendAsync(new Rpc(GameEndpoints.WorldSenderEndpoint, recipient.Endpoint(RpcInterfaces.GameInterfaceType),
					GameInterfaceMethods.DispatchPassBlob, s => s.WriteArrayUInt32Length(record)));
			}
		}

		/// <summary>
		///     The <c>MagicBuffIIR</c> body that re-states one of <paramref name="subject" />'s running buffs to an observer
		///     streaming it in, or null when the buff has no remaining time to state.
		/// </summary>
		/// <remarks>
		///     An untimed buff has no remaining time, and a nearly-expired one would arrive as a 0 that the client renders
		///     as a stuck icon; both are skipped rather than rounded. A player's self-cast buff names the player as caster
		///     (see <see cref="SendActiveBuffsOnStreamIn" />); anything else takes the casterless zero-handle form, since
		///     the observer may not have its caster's handle.
		/// </remarks>
		internal static byte[]? BuildStreamInApply(WorldEntity subject, uint wireId, ActiveBuff buff, DateTimeOffset now)
		{
			const uint UnspecifiedCaster = 0;

			if (buff.ExpiresAt is not { } expiresAt)
				return null;

			var remainingCs = (uint)Math.Max(0, (expiresAt - now).TotalSeconds * 100);
			if (remainingCs == 0)
				return null;

			var spellBase = MagicBuffIds.BaseOf(wireId);
			return subject.IsPlayer && buff.CasterHandle == subject.Handle
				? MagicBuffCodec.Build(subject.Handle, subject.Handle, wireId, MagicBuffDatas.ApplyNow(spellBase, remainingCs, subject.Level, casterIsPlayer: true))
				: MagicBuffCodec.Build(subject.Handle, UnspecifiedCaster, wireId, MagicBuffDatas.ApplyNowNoCaster(spellBase, remainingCs, subject.Level));
		}

		/// <summary>
		///     One player's FA015807 spawn record, built from their current state with the same two calls the world-entry
		///     path makes, so there is one construction path and no cached blob to go stale.
		/// </summary>
		/// <remarks>
		///     Position comes from the live entity, the authoritative one the simulation moves; rotation comes from the
		///     character row with the same degenerate-quaternion guard world entry uses, because the entity carries Euler
		///     angles and the record wants the quaternion.
		/// </remarks>
		/// <returns>
		///     Null only when the player has no live session left to describe, having disconnected mid-pass. Anything else
		///     that would stop the build throws.
		/// </returns>
		private async Task<byte[]?> BuildPlayerSpawnBody(WorldEntity subject, uint playfieldToken)
		{
			if (subject.Client?.Session.Character is not { } character)
				return null;

			// The character's worn set. An empty one is a naked character, not corruption: a worn item is an item
			// instance in container 101, so there is no equipment row whose absence could mean anything else.
			var worn = await _database.GetEquippedItems(character.Id);

			var rotation = character.Rotation.LengthSquared() > 0.0001f
				? character.Rotation
				: Quaternion.Identity;

			// The scaffold half of the record is built from the character's own rows (skills, feats, appearance model),
			// which the session character carries because every loader that produces one applies the same include set
			// (WithSessionNavigations). A loader that omits it fails the build here, and the failure lands on the
			// entering player rather than on the character whose rows are missing.
			//
			// The vitals in the record are the subject's live ceiling - the same value they see on their own sheet - so a
			// third party's health bar reads what its owner's does rather than a gear-less class curve.
			//
			// A subject already in play is sent in play, as retail sends another player; one still loading is sent not in
			// play, and BroadcastCharInPlay puts them in play for its viewers once the load is done.
			var header = PlayerKnowledge.IsInPlay(subject.Client!)
				? SimpleCharFullUpdateIIR.InPlayPlayerCoreCharIirHeader
				: SimpleCharFullUpdateIIR.DefaultCoreCharIirHeader;
			return PlayerSpawnBuilder.BuildFromScratch(character.Id, playfieldToken, subject.Position, rotation,
				PlayerCharacterIirs.ForCharacter(character, worn, subject.Vitals?.ToMaxStats()!), character,
				await _database.GetMorphTargetRegistry(), (await _database.GetClassAutotrainSchedules()).GetValueOrDefault(character.Class), header,
				await _database.GetTalentTreeFeatWireIds());
		}

		private static void NoteSentPosture(WorldEntity viewer, WorldEntity npc)
		{
			if (npc.Presentation.Seated)
				viewer.Knowledge.SentSeated.Add(npc.Handle);
			else
				viewer.Knowledge.SentSeated.Remove(npc.Handle);
		}

		private static Rpc BuildWorldSpawnRecord(INetworkClient recipient, WorldEntity subject, uint playfieldToken, bool spawnAnimation = false)
		{
			// A freed escortee is described by her freed body - the ordinary idle instead of the story pose, and walk
			// mode. `Following` is the physical form of "freed": chained to the post, or walking behind someone. The pose
			// the client holds comes from the spawn record and no later BCC registration replaces it, so without this she
			// keeps the chained struggle after her rescue.
			//
			// A respawn delivery carries the entrance-animation trigger; every other delivery of the same entity does not.
			// It is stamped before the transform patch because the re-encode rebuilds the record and would discard a patch
			// applied to the old bytes.
			var source = subject is { Following: true, FreedSpawnBody: not null }
				? subject.FreedSpawnBody
				: subject.SpawnBody;
			var body = spawnAnimation
				? NpcSpawnBuilder.WithSpawnAnimation(source)
				: (byte[])source.Clone();

			// An NPC streamed in mid-walk is built walking, the rest of its segment in the record's move-task slot, as
			// retail sends a moving NPC. Built standing, the client held it at the spawn point while the model walked on,
			// and the next segment snapped it the whole way - up to a wander hop's ~30u.
			if (NpcBroadcaster.WalkInFlight(subject) is { } walk)
				body = NpcSpawnBuilder.WithMoveTask(body, walk);

			body = WithStateOf(subject, body, ServerUptimeClock.Milliseconds);

			SpawnTransformPatch.WritePosition(body, subject.Position);
			// A creature turning on the spot as it waits is shown the way it faces now; its next turn is seconds away.
			if (subject.Idle != null)
				SpawnTransformPatch.WriteRotation(body, subject.Rotation);

			// Re-stamp the playfield-instance token to the live value at send time. The token baked into SpawnBody at map
			// load (NpcSpawnBuilder.TryBuildLive) is the zone's default token, but the client only registers - and then
			// polls with 0x2020 - a spawn whose playfield matches the one it loaded at world entry, and that live token is
			// not known until the player actually enters (docs/subsystems/mid-session-spawn-blocker.md part 3). A spawn
			// carrying the load-time token is dropped silently and never polled, so world entry never completes.
			SpawnTransformPatch.TryRewritePlayfield(body, playfieldToken);

			// The u32 carrier length belongs to the sender; SpawnBody is the bare record.
			return new Rpc(GameEndpoints.WorldSenderEndpoint, recipient.Endpoint(RpcInterfaces.GameInterfaceType), GameInterfaceMethods.DispatchPassBlob,
				s => s.WriteArrayUInt32Length(body));
		}

		/// <summary>
		///     A creature's spawn record with what its own casts have made of it by now: the target and task of its idle
		///     routine, and the buff it carries with the time it has left. Retail states all of it here and sends an arriving
		///     viewer nothing of a cast already in flight. [V3: ThothAmonIdleTests.ALateArrival_IsSentHimAsHeStands]
		/// </summary>
		internal static byte[] WithStateOf(WorldEntity subject, byte[] body, ulong nowMs)
		{
			// A creature with an idle routine is sent running, its idle animation at its start, until the opener of its life, which leaves its buff on it, and
			// in its type's own mode from then on. Retail announces the change to no one.
			// [V3: ThothAmonRoomTests.HisRespawn_IsRetailsRecord]
			if (subject is { Kit.Idle.Opener.BuffCentiseconds: > 0, Idle: null, SelfBuff: null, InCombat: false })
				body = NpcSpawnBuilder.AtLifeStart(body, SpawnPostIirs.MovementModeRun);
			if (subject.Idle?.TaskOf(subject) is { } task)
				body = NpcSpawnBuilder.WithMoveTask(NpcSpawnBuilder.WithTarget(body, subject.Handle), task);
			// Sitting is in the record, and a viewer it is sent to is told nothing more of it.
			if (subject.Presentation.Seated != subject.Presentation.SpawnsSeated)
				body = NpcSpawnBuilder.WithPosture(body, subject.Presentation.Seated);
			if (subject.SelfBuff?.InSpawn(subject.Handle, subject.Level, nowMs) is { } buff)
				body = NpcSpawnBuilder.WithBuff(body, buff);
			// An archer met mid-fight is described with what it holds, not with the bow it spawned with.
			if (subject is { SidearmDrawn: true, Sidearm: { } sidearm })
				body = NpcSpawnBuilder.WithWeapons(body, sidearm.Drawn());
			return body;
		}

		// Pushes a SetNameIIR (0xADCE0CDA) overriding the entity's floating nameplate - the in-world form
		// `SetNames.Nameplate` builds, where nameType 3 applies the name and refreshes the already-built OverheadText.
		// Used by the spawn path and the .togglenpcgroup toggle.
		private static Task SendSetName(INetworkClient recipient, uint handle, string name)
		{
			return recipient.SendAsync(new Rpc(GameEndpoints.WorldSenderEndpoint, recipient.Endpoint(RpcInterfaces.GameInterfaceType), GameInterfaceMethods.DispatchPassBlob,
				s => s.WriteArrayUInt32Length(SetNameCodec.Build(SetNames.Nameplate(handle, name)))));
		}

		// Forwards a player's move to `recipient`: the mover's own carrier bytes, with only the frame receiver differing,
		// which is exactly what retail relays (see BroadcastPlayerMove). The body already names the moving entity's
		// handle, so there is nothing per-recipient to rebuild; sending it verbatim also carries whatever the flag1
		// layout implies, the jump bit and its acceleration vector included, without this end having to understand it.
		private static Task SendWorldMove(INetworkClient recipient, byte[] moveBody)
		{
			return recipient.SendAsync(new Rpc(GameEndpoints.WorldSenderEndpoint, recipient.Endpoint(RpcInterfaces.GameInterfaceType), GameInterfaceMethods.DispatchPassBlob,
				s => s.WriteArrayUInt32Length(moveBody)));
		}

		// Zone population - the loading is ZonePopulationLoader's; these forward so a caller keeps one collaborator to
		// talk to about a zone.
		public Task EnsureZoneNpcs(uint mapId, uint instanceId, ConanClass forClass)
		{
			return _zones.EnsureZoneNpcs(mapId, instanceId, forClass);
		}

		public Task EnsureZoneWorldObjects(uint mapId, uint instanceId)
		{
			return _zones.EnsureZoneWorldObjects(mapId, instanceId);
		}

		public Task<string?> DescribeMissingClassImport(uint mapId, ConanClass forClass)
		{
			return _zones.DescribeMissingClassImport(mapId, forClass);
		}

		// Encounters and ambushes - the work is EncounterService's; these keep the port signatures.
		public Task<WorldEntity?> SwapEncounterLureForBoss(WorldEntity lure)
		{
			return _encounters.SwapEncounterLureForBoss(lure);
		}

		public Task<WorldEntity?> RestoreEncounterLure(WorldEntity boss)
		{
			return _encounters.RestoreEncounterLure(boss);
		}

		public void ScheduleQuestAmbush(INetworkClient client, NpcAmbush ambush)
		{
			_encounters.ScheduleAmbush(client, ambush);
		}

		public void ScheduleAmbush(INetworkClient client, NpcAmbush ambush)
		{
			_encounters.ScheduleAmbush(client, ambush);
		}

		public Task SummonMinions(WorldEntity summoner, WorldEntity target)
		{
			return _encounters.SummonMinions(summoner, target);
		}

		public Task RunBossStep(WorldEntity boss, BossStep step)
		{
			return _encounters.RunBossStep(boss, step);
		}

		/// <summary>Hands the night in Conarch Village and the pirates' boarding the quest side, which is built after this.</summary>
		public void BindNightQuests(INightQuests quests)
		{
			_encounters.Night.Quests = quests;
			_encounters.Pirates.Quests = quests;
		}

		/// <summary>The sheep a player has taken on come to follow them (<see cref="ConarchNight.BringSheep" />).</summary>
		public Task BringSheep(INetworkClient client)
		{
			return _sim.PlayerWorldEntity(client) is { } player ? _encounters.Night.BringSheep(_sim.World.ZoneForEntity(player), player) : Task.CompletedTask;
		}

		public Task TickEncounters(Zone zone, double deltaSeconds)
		{
			return _encounters.Tick(zone, deltaSeconds);
		}

		/// <summary>A player using a world object that may be Kun Whu's dagger; true when it was and its use is spent.</summary>
		public Task<bool> UseSacrificialDagger(WorldEntity player, uint worldObjectId)
		{
			return _encounters.Sacrifice.Use(player, worldObjectId);
		}

		/// <summary>A player using a world object that may be one of the Obsidian Basilisk's ballistas; true when it was.</summary>
		public bool UseBallista(WorldEntity player, uint worldObjectId)
		{
			return _encounters.Ballistas.Use(player, worldObjectId);
		}

		public Task RunWorldBossStep(Zone zone, WorldBossRun run, WorldBossStep step)
		{
			return _encounters.RunWorldBossStep(zone, run, step);
		}

		public Task SpawnDueDeathSpawn(Zone zone, BossDeathSpawn spawn, string boss)
		{
			return _encounters.SpawnDeathSpawn(zone, spawn, boss);
		}
	}
}
