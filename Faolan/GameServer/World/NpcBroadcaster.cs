using System;
using System.Collections.Generic;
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
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.Core.Network.Codecs.World;
using Faolan.GameServer.Combat;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     What an NPC does, told to everyone who can see it: aggro, turning hostile, entering and leaving combat mode,
	///     its idle assert and ambient animation, its movement, patrol route and follow, its respawn and its scripted
	///     exit - plus putting a runtime NPC or pet into the world in the first place, and taking one back out.
	/// </summary>
	/// <remarks>
	///     The seam against <see cref="WorldBroadcaster" /> is not the subject - both are about a
	///     <see cref="WorldEntity" /> - but the question: the broadcaster answers who can see what, the interest pass
	///     and the spawn, despawn and move wire it produces, while this answers what the creature is doing. Nothing in
	///     the broadcaster calls in here, which is what makes the split one-way; this calls out for the three sends the
	///     visibility system owns.
	///     <para>
	///         <see cref="RuntimeHandleAllocator" /> is shared with the broadcaster rather than owned here: loot bags
	///         are minted there and NPCs, pets and ambient members here, so a second counter would hand out colliding
	///         handles.
	///     </para>
	/// </remarks>
	public sealed class NpcBroadcaster
	{
		/// <summary>
		///     The behaviour-control state ids from the client's own behaviour trees (RDB 1010203; see
		///     <c>CharacterStatId.CombatMode</c>): 4 is <c>Fighting</c>, which draws the weapon, and 1 is <c>Idle</c>,
		///     which sheathes it.
		/// </summary>
		/// <remarks>
		///     The captured beach melee mobs push <c>CombatMode = 4</c> on the tick before each mob's first swing. The
		///     sheathe value is 1 and not 0: no shipped tree declares state 0, so it is a value retail has no meaning
		///     for.
		/// </remarks>
		private const uint NpcCombatModeValue = 4;

		/// <inheritdoc cref="NpcCombatModeValue" />
		private const uint NpcIdleStateValue = 1;

		// A scripted exit's walk, timed from the farewell window closing - see ScheduleScriptedExit.
		private const int ScriptedExitMoveDelayMs = 4000;

		// From a scripted exit's quit to its follow-through (the player's teleport) - see ScheduleScriptedExit.
		private static readonly TimeSpan ScriptedExitFollowThroughDelay = TimeSpan.FromSeconds(0.6);

		private readonly AmbientPoolService _ambient;
		private readonly WorldBroadcaster _broadcaster;
		private readonly ComboService _combos;
		private readonly INpcRepository _database;
		private readonly RuntimeHandleAllocator _handles;
		private readonly ILogger _logger;
		private readonly WorldSimulation _sim;

		public NpcBroadcaster(WorldSimulation sim, INpcRepository database, WorldBroadcaster broadcaster, AmbientPoolService ambient, ComboService combos,
			RuntimeHandleAllocator handles, ILogger logger)
		{
			_sim = sim;
			_database = database;
			_broadcaster = broadcaster;
			_ambient = ambient;
			_combos = combos;
			_handles = handles;
			_logger = logger;
		}

		/// <summary>
		///     Make the NPC of the given template id in a map's zone follow, or stop following, the given player: the
		///     quest-driven escort companion trigger, as for Casilda after her rescue stage.
		/// </summary>
		/// <remarks>
		///     The escortee's template is the escort goal's <c>TrailingRefId</c>. See the private
		///     <c>SetNpcFollow</c> overload for the instance-aware zone resolution.
		/// </remarks>
		/// <returns>False when no such NPC is loaded in the zone.</returns>
		public bool SetNpcFollowByTemplate(uint mapId, uint templateId, uint playerHandle, bool follow)
		{
			return SetNpcFollow(mapId, playerHandle, follow, e => e.NpcTemplateId == templateId, $"template {templateId}");
		}

		/// <summary>
		///     A player entering the world mid-escort: the escortee resumes following them from her formation spot
		///     behind them, not from her spawn point.
		/// </summary>
		/// <remarks>
		///     Retail keeps the player's copy of the beach across a relog, so she is where they left her: the same handle,
		///     spawned 5-6u from the player with no walk in (two relogs mid-escort in the
		///     <c>session-20261207-211646</c> capture, frames 11696 and 12057). A Solo map here mints a fresh copy on
		///     every login and places her at her post, so without this she runs the length of the beach to catch up.
		///     Run before the entry burst, so her spawn record is built at the spot.
		/// </remarks>
		/// <returns>False when no such NPC is loaded in the player's zone.</returns>
		public bool ResumeEscortBeside(uint mapId, uint templateId, uint playerHandle)
		{
			var zone = _sim.World.ZonesForMap(mapId).FirstOrDefault(z => z.TryGet(playerHandle, out _));
			if (zone == null || !zone.TryGet(playerHandle, out var player))
				return false;

			var npc = zone.Entities.FirstOrDefault(e => !e.IsPlayer && e.NpcTemplateId == templateId);
			if (npc == null)
				return false;

			var spot = _sim.World.Grounded(mapId, WorldState.EscortSpot(player, WorldState.FollowOffset(npc)));
			npc.ResetMoveStream();
			npc.Position = spot;
			npc.MoveFrom = spot;
			npc.MoveTo = null;
			npc.Rotation = player.Rotation;
			npc.Route.SpawnPosition = spot;
			npc.Route.Returning = false;
			npc.Route.TargetLostAt = null;
			npc.FollowTargetHandle = playerHandle;
			_logger.LogInformation("Follow: {Name} 0x{Handle:X8} resumes the escort beside player 0x{Player:X8} at {Spot}.", npc.Name, npc.Handle, playerHandle, spot);
			return true;
		}

		/// <summary>
		///     An NPC engaged a target: push its aggro to every viewer in range that sees it - a hate-list update, a
		///     threat level, and the NPC's target lock - so the aggro is visible on the tick combat starts.
		/// </summary>
		/// <remarks>
		///     Additive to the combat-mode weapon draw, and gated with the rest of the combat simulation by the caller.
		///     The three records go out in retail's order: <c>NecroL80_..._login_combat</c> shows LockedToChanged arriving
		///     right after a hate-list and threat-level pair. LockedToChanged says who owns the creature,
		///     not whom it fights: it names a player, or the team (class 57001) when a team pulled it, and it does not
		///     change when the creature turns on somebody else.
		///     <para>
		///         It goes to viewers rather than only to the target, which is measured: in
		///         <c>login_2-clients_group-trade-friend</c> the same (npc, target) pair is sent on both clients'
		///         streams (frames 3146/3147 and 3394/3395) even though only one of them is the target. A
		///         single-client capture cannot tell those apart.
		///     </para>
		/// </remarks>
		public async Task BroadcastNpcAggro(WorldEntity npc, WorldEntity target)
		{
			if (target == null)
				return;

			// The hate and threat records are addressed to the target, not to the NPC: it is the player's threat list
			// that gains an entry, not the creature's. Measured over the whole corpus, 270 of 270 hate-list updates
			// carry the session player as the subject and name the other party as the target, and the threat level is
			// the player's on 681 of 712. Built the other way round they address a handle the client has no threat list
			// for, so it drops them - and with them the re-poll that follows, since retail's client answers this pair by
			// asking for the NPC's aggro status again and only then learns the creature turned hostile. That is how a
			// mob comes to attack a player while still drawing green and refusing to be attacked back.
			var hate = HateListUpdateCodec.Build(target.Handle, npc.Handle);
			// Retail opens with threat 0 and then 1 - an initialise followed by the first real level, both on the
			// player - and climbs from there as damage accrues, reaching 3 by the second swing in that fight.
			var threatOpen = ThreatLevelCodec.Build(target.Handle, 0, 1);
			var threat = ThreatLevelCodec.Build(target.Handle, 1, 1);
			// LockedToChanged is the record that is the NPC's: [npc] -> [owner], here always the player it engaged.
			var lockedTo = LockedToChangedCodec.Build(npc.Handle, target.Handle);

			foreach (var viewer in _sim.World.ZoneForEntity(npc).PlayersInRange(npc.Position, WorldSimulation.PlayerInterestRange))
			{
				if (viewer.Client != null && viewer.Knowledge.Known.Contains(npc.Handle))
				{
					await WorldIir.Send(viewer.Client, hate);
					await WorldIir.Send(viewer.Client, threatOpen);
					await WorldIir.Send(viewer.Client, threat);
					await WorldIir.Send(viewer.Client, lockedTo);
				}
			}
		}

		/// <summary>
		///     A player came onto the threat list of an NPC already fighting: put the NPC on that player's hate list and
		///     raise their threat level, which is what puts their client in combat.
		/// </summary>
		/// <remarks>
		///     It goes to that player alone, and once. Retail's hate records name the player whose client receives them
		///     (11,553 of 11,583 over the corpus), and in the threat meter captures they come as the player joins the list,
		///     not when the creature turns on them.
		/// </remarks>
		public static async Task SendNpcHate(WorldEntity npc, WorldEntity player)
		{
			if (player.Client == null)
				return;

			await WorldIir.Send(player.Client, HateListUpdateCodec.Build(player.Handle, npc.Handle));
			await WorldIir.Send(player.Client, ThreatLevelCodec.Build(player.Handle, 0, 1));
			await WorldIir.Send(player.Client, ThreatLevelCodec.Build(player.Handle, 1, 1));
		}

		/// <summary>
		///     Releases an NPC's aggro on the player it engaged, when it disengages or dies - the counterpart of
		///     <see cref="BroadcastNpcAggro" />.
		/// </summary>
		/// <remarks>
		///     The engage puts the NPC on the player's hate list and raises the player's threat level, and the client takes
		///     those as the player being in combat: with nothing taking them back, the player stayed in combat for good after
		///     a fight and every out-of-combat action ("prohibited while in combat") was refused. This takes the NPC off the
		///     hate list (count 0) and, once no other live NPC is still engaged on the player, drops the threat level to 0
		///     with the bool clear - the inverse of the 0/1 then 1/1 pair the engage opens with.
		///     <para>
		///         Retail's own release records are not in a capture this was written against, so their shape is the
		///         engage's mirrored, and verified in-client: the player leaves combat once the fight is over.
		///     </para>
		/// </remarks>
		/// <returns>True when this release took the player out of combat (no other live NPC is engaged on them).</returns>
		public async Task<bool> ReleaseNpcAggro(WorldEntity npc, WorldEntity target)
		{
			if (target == null)
				return false;

			var zone = _sim.World.ZoneForEntity(npc);
			var stillEngaged = zone.Entities.Any(e => !ReferenceEquals(e, npc) && !e.IsPlayer && !e.IsDead && e.InCombat
				&& (ReferenceEquals(e.AggroTarget, target) || e.Threat.Contains(target.Handle)));

			var unhate = HateListUpdateCodec.Build(target.Handle, npc.Handle, count: 0);
			var calm = stillEngaged ? null : ThreatLevelCodec.Build(target.Handle, 0, 0);

			var sentToTarget = false;
			foreach (var viewer in zone.PlayersInRange(npc.Position, WorldSimulation.PlayerInterestRange))
			{
				if (viewer.Client == null || !viewer.Knowledge.Known.Contains(npc.Handle))
					continue;

				await Send(viewer.Client);
				sentToTarget |= ReferenceEquals(viewer, target);
			}

			// The engaged player is the one whose combat state hangs on this, so it gets the release even when it has
			// walked out of the NPC's range (a leash is exactly that).
			if (!sentToTarget && target.Client != null)
				await Send(target.Client);

			_logger.LogInformation("Combat: {Npc} 0x{Npc:X8} released its aggro on {Player} ({State}).", npc.Name, npc.Handle, target.Name,
				stillEngaged ? "other NPCs still engaged - threat kept" : "threat 0, out of combat");
			return !stillEngaged;

			async Task Send(INetworkClient client)
			{
				await WorldIir.Send(client, unhate);
				if (calm != null)
					await WorldIir.Send(client, calm);
			}
		}

		/// <summary>
		///     A scripted exit: the NPC walks to a world object and goes through it - the object plays its open
		///     animation and the NPC leaves the world. Casilda's <c>RunToTortage</c> is the case it exists for: her escort
		///     is over, so she heads for the city gate and is gone.
		/// </summary>
		/// <remarks>
		///     Retail's beats, timed from the farewell window closing:
		///     <code>
		///     +4.0 s            a MoveTask carries her to the gate
		///     on arrival        n3ToClientQuit, then the gate's object_open
		///     +0.5 to 0.6 s     the player's teleport through the gate
		///     </code>
		///     The walk is in the two captures that carry it (<c>xxx_mage-necromancer_login_play1_beach-to-enter-tortage_city</c>
		///     frames 11419 close, 11438 move, 11446 quit + open; <c>xxx_mage-demo_login_play_beach-to-enter-tortage_city</c>
		///     10239, 10254, 10264), ending beside the gate at (744.6, 177.8, 669.1) and (743.7, 177.8, 668.8). The quit
		///     lands 1.2 s after the move there, which is the ~6-unit walk at her 5 u/s, and 4.9 to 5.6 s after the close
		///     across all five beach-to-city captures (<c>1-5 ranger</c> 15570 -> 15617, <c>1-10 barbarian</c> 19947 ->
		///     20002), with no player action in front of it. So the quit waits for the walk rather than a fixed delay: she
		///     stood down nearer or further than retail's, and a fixed delay drops her partway along a longer walk.
		///     <para>
		///         In all five the player's IntendedTeleport into the city follows her quit by 0.5 to 0.6 s (ranger
		///         15617 -> 15622, barbarian 20002 -> 20013). That step is the caller's
		///         (<paramref name="afterExit" />), since what going through the object means for the player is not this
		///         class's business.
		///     </para>
		///     <para>
		///         Scheduled rather than awaited: the caller is finishing a conversation, and holding its reply chain
		///         for four seconds would stall the window's own close.
		///     </para>
		/// </remarks>
		public void ScheduleScriptedExit(WorldEntity npc, LiveWorldObject exit, Func<Task>? afterExit = null)
		{
			ArgumentNullException.ThrowIfNull(npc);
			ArgumentNullException.ThrowIfNull(exit);
			var zone = _sim.World.ZoneForEntity(npc);

			// Each step runs on the NPC's zone loop, and only while the NPC is still in its zone: it may be gone by then -
			// the player zoned, the zone reloaded, or a second trigger fired - and an exit for an entity that has left is
			// dropped rather than broadcast against a stale handle.
			Task.RunAfter(ScriptedExitMoveDelayMs, () => _sim.RunInZoneOf(npc, async () =>
			{
				npc.ResetMoveStream(); // an untimed walk, paced by the client
				npc.MoveFrom = npc.Position;
				npc.Position = exit.Position;
				npc.Route.SpawnPosition = exit.Position; // she is not walked home from the gate meanwhile
				await BroadcastNpcMove(npc);

				var speed = npc.ClientSpeed > 0f ? npc.ClientSpeed : 5f;
				var walk = TimeSpan.FromSeconds(Vector3.Distance(npc.MoveFrom, exit.Position) / speed);
				Task.RunAfter(walk, () => _sim.RunInZoneOf(npc, async () =>
				{
					await _broadcaster.BroadcastEntityDespawn(npc);
					zone.Remove(npc.Handle);

					// The gate opens for her, after her quit as retail orders the two. The animation only: nothing goes
					// through it that needs the collision dropped.
					await BroadcastObjectAnimation(zone, exit, "object_open");
					_logger.LogInformation("Script: {Npc} reached its exit and left the world.", npc.Name);

					if (afterExit != null)
						Task.RunAfter(ScriptedExitFollowThroughDelay, () => WorldSimulation.RunInZone(zone, afterExit), _logger); // she has left the zone by then
				}), _logger);
			}), _logger);
		}

		/// <summary>The collision group of a creature that fights, on one that stood among the townsfolk; retail sends it twice.</summary>
		internal static byte[] TurnedHostileRecord(uint handle)
		{
			return StatCodec.Build(StatIirs.ForCharacter(handle, (uint)CharacterStatId.CarsGroup, NpcStatCore.MobCarsGroup, StatIirs.WorldObjectEnv));
		}

		/// <summary>
		///     An NPC that was standing in the world peaceful has turned on the player: restate its collision group to
		///     the mob one, for every viewer that already knows it.
		/// </summary>
		/// <remarks>
		///     This is what makes the flip real to the client. Without it the creature is hostile on the server only -
		///     it swings, the hate list arrives, the re-poll answers hostile - and the player still sees a peaceful
		///     nameplate and cannot hit back, because the creature's <c>CarsGroup</c> is still the townsfolk group it
		///     spawned in.
		///     <para>
		///         Measured rather than guessed: over all 134 captures every character <c>CarsGroup</c> record carrying
		///         the mob group belongs to one of the three captured Saddur fights - three captures, three handles, no
		///         other occurrence - and in all three the order is identical: a "Fight" scry event, then this record,
		///         then the hate list, then the client's own re-poll. It is the first thing retail sends on the flip.
		///     </para>
		///     <para>
		///         Two details are copied from the capture rather than reasoned out: the record is a character one
		///         carrying the world-object <c>env</c> byte (0x00 rather than the 0x01 characters normally take), and
		///         retail sends it twice, as two packets in one segment, in all three captures.
		///         [V0: why the second copy.]
		///     </para>
		/// </remarks>
		public async Task BroadcastNpcTurnedHostile(WorldEntity npc)
		{
			ArgumentNullException.ThrowIfNull(npc);
			var body = TurnedHostileRecord(npc.Handle);

			foreach (var viewer in _sim.World.ZoneForEntity(npc).PlayersInRange(npc.Position, WorldSimulation.PlayerInterestRange))
			{
				if (viewer.Client == null || !viewer.Knowledge.Known.Contains(npc.Handle))
					continue;

				await WorldIir.Send(viewer.Client, body);
				await WorldIir.Send(viewer.Client, body);
			}
		}

		/// <summary>
		///     An NPC engaged or disengaged combat: push the combat-mode stat to every viewer in range that sees it, so
		///     the client draws or sheathes the NPC's weapon.
		/// </summary>
		/// <remarks>
		///     Without it the NPC swings empty-handed: the swing animation plays but no weapon is in hand, because the
		///     client never put the NPC into combat stance. Entering sends <see cref="NpcCombatModeValue" /> and leaving
		///     sends <see cref="NpcIdleStateValue" />. Only viewers who already know the handle get it, as with
		///     <see cref="BroadcastNpcMove" />.
		/// </remarks>
		public async Task BroadcastNpcCombatMode(WorldEntity npc, bool inCombat)
		{
			var body = CombatModeBody(npc, inCombat);

			foreach (var viewer in _sim.World.ZoneForEntity(npc).PlayersInRange(npc.Position, WorldSimulation.PlayerInterestRange))
			{
				if (viewer.Client != null && viewer.Knowledge.Known.Contains(npc.Handle))
					await WorldIir.Send(viewer.Client, body);
			}
		}

		/// <summary>
		///     Re-assert an already-fighting NPC's combat mode to one viewer, when that viewer has just built its dynel.
		/// </summary>
		/// <remarks>
		///     <see cref="BroadcastNpcCombatMode" /> fires on the engage transition and only reaches viewers who already
		///     know the handle, so a mob that aggroed before the player could see it would never draw its weapon for
		///     that player and would swing empty-handed for the rest of the fight.
		///     <para>
		///         Measured, and a one-to-one match with what was on screen: over one five-pirate fight the server sent
		///         1,315 stat-update frames and exactly one went to an NPC - handle 0x65, the pirate the player had
		///         selected, which transitioned later through the retaliation path when its handle was already known.
		///         The other four aggroed by proximity on the tick the player arrived and are exactly the four
		///         rendering sheathed.
		///     </para>
		///     <para>
		///         Retail does not treat this as a one-shot either: over all 138 dumps (10,373 well-formed stat-update
		///         frames) there are 593 stat-20 records across 43 captures, and per capture and handle 25% are sent
		///         more than once, one of them 28 times.
		///     </para>
		/// </remarks>
		public static Task SendNpcCombatMode(INetworkClient client, WorldEntity npc)
		{
			return WorldIir.Send(client, CombatModeBody(npc, npc.InCombat));
		}

		private static byte[] CombatModeBody(WorldEntity npc, bool inCombat)
		{
			var stats = new CharacterStatBlock().Set(CharacterStatId.CombatMode, inCombat
				? NpcCombatModeValue
				: NpcIdleStateValue)
				// The mode switches with the fight - an NPC that walks its beat runs at its target, and runs home when it
				// leashes - so the client moves it at the speed the server steps it at (WorldEntity.CurrentMovementMode).
				.Set(CharacterStatId.CurrentMovementMode, npc.RunsFromWalk(inCombat || npc.Route.Returning));

			return StatUpdateCodec.Build(npc.Handle, stats);
		}

		/// <summary>
		///     The "this entity is alive and idling" assert: a short-form behaviour record naming the one fixed idle
		///     behaviour, sent to the client that has just confirmed building this NPC's dynel.
		/// </summary>
		/// <remarks>
		///     Once per entity per viewer, which is what retail does. Measured over the corpus
		///     (<c>--report ambient-animation</c>): 37,965 records over 7,969 actors, p50 one record per actor, p90 two.
		///     Retail asserts it as an entity comes into view and then stops. Streaming it as a per-NPC heartbeat
		///     instead reaches 119.6 records a second at one client in Old Tarantia.
		///     <para>
		///         The apparent continuous stream in the corpus is one actor in one capture - a necromancer's pet, which
		///         takes 1,250 of that capture's 1,353 records in bursts, 60 inside one second, with a p50 gap of
		///         0.000 s. What genuinely recurs for an ordinary NPC is the ambient animation, a different command -
		///         see <see cref="BroadcastNpcAmbientAnimation" />.
		///     </para>
		///     <para>
		///         Confirmed-gated by construction, the caller being the confirm, because a record for a handle the
		///         client knows but has not built crashes its loader on a null dynel.
		///     </para>
		/// </remarks>
		public static Task SendNpcIdleAssert(INetworkClient recipient, WorldEntity npc)
		{
			ArgumentNullException.ThrowIfNull(recipient);
			ArgumentNullException.ThrowIfNull(npc);

			return WorldIir.Send(recipient, BehaviorControlCenterCodec.Build(BehaviorAnimations.Heartbeat(npc.Handle, ++npc.HeartbeatTick)));
		}

		/// <summary>
		///     The NPC performs one of its creature's ambient idle animations: an emote record naming the animation the
		///     tick picked and its own length, so the client both plays it and knows how long it runs.
		/// </summary>
		/// <remarks>
		///     The same confirmed gating as <see cref="SendNpcIdleAssert" />, because the animation plays on the dynel
		///     and a still-loading viewer has nothing to play it on. A no-op when the tick picked nothing: a creature
		///     with no captured animations never gets here.
		/// </remarks>
		public async Task BroadcastNpcAmbientAnimation(WorldEntity npc)
		{
			ArgumentNullException.ThrowIfNull(npc);
			if (npc.Presentation.AmbientAnimationPicked is not { } animation)
				return;

			var record = BehaviorControlCenterCodec.Build(
				BehaviorAnimations.AmbientEmote(npc.Handle, animation.AnimationId, npc.NextBehaviorPhase(), animation.DurationCentiseconds));

			foreach (var viewer in _sim.World.ZoneForEntity(npc).PlayersInRange(npc.Position, WorldSimulation.PlayerInterestRange))
			{
				if (viewer.Client != null && viewer.Knowledge.Confirmed.Contains(npc.Handle))
					await WorldIir.Send(viewer.Client, record);
			}
		}

		/// <summary>
		///     The NPC sits down, gets up, or has its animation cut short (<see cref="BehaviorAnimations.SitDown" />,
		///     <see cref="BehaviorAnimations.StandUp" />). Getting up and cutting short both end on an idle assert, retail's
		///     last record before the walk or the fight.
		/// </summary>
		public async Task BroadcastNpcPosture(WorldEntity npc, WorldTickEffectType change)
		{
			ArgumentNullException.ThrowIfNull(npc);

			var records = new List<byte[]>(2);
			if (change == WorldTickEffectType.NpcSatDown)
				records.Add(BehaviorControlCenterCodec.Build(BehaviorAnimations.SitDown(npc.Handle, npc.NextBehaviorPhase())));
			else
			{
				if (change == WorldTickEffectType.NpcStoodUp)
					records.Add(BehaviorControlCenterCodec.Build(BehaviorAnimations.StandUp(npc.Handle, npc.NextBehaviorPhase())));
				records.Add(BehaviorControlCenterCodec.Build(npc is { InCombat: true, Body: NpcBody.Humanoid }
					? BehaviorAnimations.CombatIdle(npc.Handle, npc.NextBehaviorPhase())
					: BehaviorAnimations.Heartbeat(npc.Handle, npc.NextBehaviorPhase())));
			}

			foreach (var viewer in _sim.World.ZoneForEntity(npc).PlayersInRange(npc.Position, WorldSimulation.PlayerInterestRange))
			{
				if (viewer.Client == null || !viewer.Knowledge.Confirmed.Contains(npc.Handle))
					continue;

				foreach (var record in records)
					await WorldIir.Send(viewer.Client, record);
			}
		}

		/// <summary>
		///     What a viewer that has just built an NPC is told of its pose: the idle assert, and nothing when the record
		///     it built from already sat it down. Retail follows no seated spawn with an idle assert or a sit-down.
		/// </summary>
		/// <param name="sentSeated">
		///     Whether that record showed it seated. One that sat down or got up since then, before this viewer could be
		///     told, is caught up here.
		/// </param>
		public static async Task SendNpcPosture(INetworkClient recipient, WorldEntity npc, bool sentSeated)
		{
			ArgumentNullException.ThrowIfNull(npc);

			var seated = npc.Presentation.Seated;
			if (sentSeated && !seated)
				await WorldIir.Send(recipient, BehaviorControlCenterCodec.Build(BehaviorAnimations.StandUp(npc.Handle, npc.NextBehaviorPhase())));
			if (!sentSeated || !seated)
				await SendNpcIdleAssert(recipient, npc);
			if (seated && !sentSeated)
				await WorldIir.Send(recipient, BehaviorControlCenterCodec.Build(BehaviorAnimations.SitDown(npc.Handle, npc.NextBehaviorPhase())));
		}

		/// <summary>
		///     An NPC struck down by no player - a creature's spell killed it - dies for everyone who can see it: it drops
		///     its target, freezes in the death pose and plays its death behaviour, the three records a player's kill
		///     sends (CombatService.OnNpcKilled). The Dragon Cultists the Black Dragon's flames kill carry exactly these
		///     [V2: the Tarantia world boss capture, frame 50021].
		/// </summary>
		public async Task BroadcastNpcDeath(WorldEntity npc)
		{
			ArgumentNullException.ThrowIfNull(npc);
			var records = DeathRecords(npc);

			foreach (var viewer in _sim.World.ZoneForEntity(npc).PlayersInRange(npc.Position, WorldSimulation.PlayerInterestRange))
			{
				if (viewer.Client == null || !viewer.Knowledge.Known.Contains(npc.Handle))
					continue;

				foreach (var record in records)
					await WorldIir.Send(viewer.Client, record);
			}
		}

		/// <summary>The three records of a death no player dealt: the target drop, the pose, the death behaviour.</summary>
		internal static byte[][] DeathRecords(WorldEntity npc)
		{
			return
			[
				LookAtCodec.Build(LookAts.DropTarget(npc.Handle)),
				MoveTaskCodec.Build(DeathSequence.Pose(npc.Handle, npc.Position)),
				BehaviorControlCenterCodec.Build(DeathSequence.Bcc(npc.Handle, npc.DeathBehaviorId, ++npc.AttackSwingCounter, npc.DeathActivationTime))
			];
		}

		/// <summary>
		///     The companion-follow step, in the shape retail sends it: a mode-04 list whose second child binds the task
		///     to the leader, rather than the bare path <see cref="BroadcastNpcMove" /> sends for a chase.
		/// </summary>
		/// <remarks>
		///     A bare path is a line the client interpolates and then sits at the end of, so the server has to re-anchor
		///     it every few units and the NPC snaps between segments. The bound form hands the follow to the client,
		///     which then owns the position and the walk animation together.
		/// </remarks>
		public async Task BroadcastNpcFollow(WorldEntity npc, WorldEntity leader)
		{
			ArgumentNullException.ThrowIfNull(npc);
			ArgumentNullException.ThrowIfNull(leader);

			// Bound once, then left to the client. A follower re-sent a step every few units is re-placed by each one at
			// the server's position, and the client walks her at her own walk pace, slower than the server's step pace,
			// so every step landed ahead of her and she jumped forward at a regular beat - even with the steps timed. The
			// formation task (mode-07) binds her to the leader at an offset and the client walks her there itself, so
			// there is nothing left to re-place her; the server keeps stepping its model for quest and combat logic only.
			// An escort's bind is decided by the tick (TickEscort), which marks her bound as it queues this; only a
			// streamed follower's steps are filtered here.
			var escort = leader.IsPlayer; // an escort or a pet: the escort follow decides its bind
			if (!escort && npc.FormationBoundTo == leader.Handle)
			{
				TraceMove("follow-held", npc, npc.MoveFrom, npc.MoveEnd, npc.MoveSegmentSeconds);
				return;
			}

			npc.FormationBoundTo = leader.Handle;

			// An NPC-led formation takes its ring slot, and a player's follower its FollowOffset: a pet behind and to one
			// side, an escort straight behind. Retail's escort task (a path plus a mode-8 child) is no substitute: sent
			// once, the client walks the path and the mode-8 child only turns her to face the player, so she stops after
			// the first step. The formation's cost -
			// up close it copies the player's strafes and turns - is why an escort stands down to facing once the player
			// stops (WorldState's escort follow).
			//
			// The task's position is where the client is to start her from. An escort is bound from where she stands, which
			// the model holds exactly; a streamed follower's first step has already advanced the model, and the client
			// still has it at that step's start.
			var (ox, oz) = escort
				? WorldState.FollowOffset(npc)
				: WorldState.FollowFormationOffset(npc.Handle);
			var start = escort
				? npc.Position
				: npc.MoveFrom;
			TraceMove("formation", npc, start, leader.Position, 0f);
			var body = MoveTaskCodec.Build(new MoveTaskIIR(npc.Handle, start, MoveTaskNodes.Formation(leader.Handle, new Vector3(ox, 0f, oz))));

			foreach (var viewer in _sim.World.ZoneForEntity(npc).PlayersInRange(npc.Position, WorldSimulation.PlayerInterestRange))
			{
				if (viewer.Client != null && viewer.Knowledge.Known.Contains(npc.Handle))
					await WorldIir.Send(viewer.Client, body);
			}
		}

		/// <summary>
		///     An NPC moved a retail-sized segment - chasing a target, or returning home - so send its move task to
		///     every player in range that already sees it.
		/// </summary>
		/// <remarks>
		///     The tick's throttle only queues this once the NPC has covered a full broadcast segment, about six units,
		///     which is retail's chase step, so the client interpolates a real segment over time instead of receiving a
		///     one-unit snap every tick. Only viewers who know the handle get it; anyone else would receive a move for
		///     an entity they do not have.
		/// </remarks>
		public async Task BroadcastNpcMove(WorldEntity npc)
		{
			TraceMove("walk", npc, npc.MoveFrom, npc.MoveEnd, npc.MoveSegmentSeconds);
			// The mode-1 walk form, which the client interpolates over time, rather than the mode-2 transform, which is
			// a position set the client snaps to. The segment runs from MoveFrom to Position - the distance the
			// throttle accumulated - so the client renders the NPC where the server model has it, walking that segment,
			// rather than lagging behind a far-goal path while the model jumps into melee, which desynchronises: the
			// player takes hits from an NPC the client still shows mid-walk. The walk body's trailer must anchor at the
			// segment end; anchoring it at the start makes the walk net-zero.
			//
			// A streamed segment carries the time the server took to walk it (MoveSegmentSeconds), so the client covers it
			// in step with the server and the next segment lands as this one ends; a one-off hop is sent untimed.
			//
			// The segment that ends on the NPC's spawn closes with the turn to the spawn's facing (MoveTurn).
			var body = MoveTaskCodec.Build(MoveRecord(npc));

			foreach (var viewer in _sim.World.ZoneForEntity(npc).PlayersInRange(npc.Position, WorldSimulation.PlayerInterestRange))
			{
				if (viewer.Client != null && viewer.Knowledge.Known.Contains(npc.Handle))
					await WorldIir.Send(viewer.Client, body);
			}
		}

		/// <summary>
		///     Tell a viewer that has just built this NPC's dynel about the walk it is already on, from where it now is.
		/// </summary>
		/// <remarks>
		///     A segment is broadcast once, to the viewers that knew the NPC when it set off. A viewer that streams it in
		///     mid-walk is sent it standing, so without this the client held it there while the model walked on - a
		///     wander hop runs up to ~30u - and the NPC's next move snapped it the whole way. The rest of the walk is
		///     sent the way the segment was: timed for a streamed chase or return, untimed for a hop.
		/// </remarks>
		public static Task SendNpcWalkInFlight(INetworkClient client, WorldEntity npc)
		{
			return WalkInFlight(npc) is { } walk
				? WorldIir.Send(client, MoveTaskCodec.Build(new MoveTaskIIR(npc.Handle, npc.Position, walk)))
				: Task.CompletedTask;
		}

		/// <summary>
		///     The rest of the segment the NPC is walking, from where the model has it now; null when it is not walking
		///     one. Sent the way the segment was: timed for a streamed chase or return, untimed for a hop. The spawn record
		///     carries it too (<see cref="NpcSpawnBuilder.WithMoveTask" />), so the dynel is built already walking.
		/// </summary>
		public static MoveTaskNode? WalkInFlight(WorldEntity npc)
		{
			if (npc.SegmentEnd is not { } end || npc.IsDead)
				return null;

			var dx = end.X - npc.Position.X;
			var dz = end.Z - npc.Position.Z;
			var remaining = MathF.Sqrt(dx * dx + dz * dz);
			if (remaining < 0.05f)
				return null;

			return SegmentTask(npc, npc.Position, end, npc.MoveSegmentSeconds > 0f && npc.MoveSpeed > 0f
				? remaining / npc.MoveSpeed
				: 0f);
		}

		/// <summary>The record <see cref="BroadcastNpcMove" /> sends for the segment the NPC has just set off on.</summary>
		public static MoveTaskIIR MoveRecord(WorldEntity npc)
		{
			ArgumentNullException.ThrowIfNull(npc);
			return new MoveTaskIIR(npc.Handle, npc.MoveFrom, SegmentTask(npc, npc.MoveFrom, npc.MoveEnd, npc.MoveSegmentSeconds));
		}

		// The task that walks `npc` over a segment: timed when `seconds` is stated. The last leg home is retail's
		// `[path, turn]`, which is never timed.
		private static MoveTaskNode SegmentTask(WorldEntity npc, Vector3 from, Vector3 to, float seconds)
		{
			if (npc.MoveTurn is { } facing)
				return MoveTaskNodes.WalkHome(from, to, facing);

			return seconds > 0f
				? MoveTaskNodes.WalkTimed(from, to, seconds)
				: MoveTaskNodes.Walk(from, to);
		}

		/// <summary>
		///     An NPC in attack range of its target: bind its facing to the target with retail's mode-8 approach/face task,
		///     so the client turns it toward the target as the target moves around it.
		/// </summary>
		/// <remarks>
		///     Retail's chasing mobs carry this task naming the player - facing metadata rather than a mover, which is
		///     what makes them face and swing in place (docs/subsystems/combat.md). Without it the only facing the client
		///     had was the direction of the NPC's last walk segment, so a player who stepped round a mob was swung at by
		///     one facing the old way. Sent once per arrival (the tick tracks <c>FacingTargetHandle</c>); any later walk
		///     replaces it, and the next arrival re-binds.
		/// </remarks>
		public async Task BroadcastNpcFaceTarget(WorldEntity npc, WorldEntity target)
		{
			TraceMove("face", npc, npc.Position, target.Position, 0f);
			var body = MoveTaskCodec.Build(new MoveTaskIIR(npc.Handle, npc.Position, MoveTaskNodes.ApproachTarget(target.Handle)));

			foreach (var viewer in _sim.World.ZoneForEntity(npc).PlayersInRange(npc.Position, WorldSimulation.PlayerInterestRange))
			{
				if (viewer.Client != null && viewer.Knowledge.Known.Contains(npc.Handle))
					await WorldIir.Send(viewer.Client, body);
			}
		}

		/// <summary>
		///     An entity jumped: it is at a new position and did not walk there. The mode-02 form is retail's own for
		///     that, a step the client snaps to, which is why <see cref="BroadcastNpcMove" /> does not use it for the
		///     per-tick chase. Here the snap is the point.
		/// </summary>
		/// <remarks>
		///     This only reaches viewers who already hold the handle and are still in range of the destination. A jump
		///     large enough to leave someone's interest radius is not a move for them at all - it is a despawn, and for
		///     a player near the destination it is a spawn. <c>WorldSimulation.RelocateEntity</c> runs the interest pass
		///     that settles both; this call covers only the third case, the viewer who watches it go.
		/// </remarks>
		public async Task BroadcastEntitySnap(WorldEntity entity)
		{
			entity.FormationBoundTo = null; // a snap replaces the formation bind on the client
			TraceMove("snap", entity, entity.Position, entity.Position, 0f);
			ArgumentNullException.ThrowIfNull(entity);
			var body = MoveTaskCodec.Build(new MoveTaskIIR(entity.Handle, entity.Position, MoveTaskNodes.Rotate(entity.Position, entity.Rotation)));

			foreach (var viewer in _sim.World.ZoneForEntity(entity).PlayersInRange(entity.Position, WorldSimulation.PlayerInterestRange))
			{
				if (viewer.Client != null && viewer.Knowledge.Known.Contains(entity.Handle))
					await WorldIir.Send(viewer.Client, body);
			}
		}

		/// <summary>
		///     Re-issue a patrolling NPC's captured route to every in-range viewer that already sees it, so it keeps
		///     walking its loop. The tick fires this on each patrol cycle, as retail re-paths idle patrols.
		/// </summary>
		public async Task BroadcastNpcPatrol(WorldEntity npc)
		{
			TraceMove("patrol", npc, npc.Position, npc.Route.RouteWaypoint, 0f);
			foreach (var viewer in _sim.World.ZoneForEntity(npc).PlayersInRange(npc.Position, WorldSimulation.PlayerInterestRange))
			{
				if (viewer.Client != null && viewer.Knowledge.Known.Contains(npc.Handle))
					await SendPatrol(viewer.Client, npc);
			}
		}

		/// <summary>
		///     An NPC respawned, its timer having elapsed on the tick: re-render it for every player in range by
		///     re-sending its stored FA015807 spawn body, which the send re-frames and position-patches per recipient.
		/// </summary>
		/// <remarks>
		///     This is the only delivery that carries the spawn-animation flag. Retail sets it when the entity is
		///     created or recreated, measured by <c>--report spawn-animation</c>'s respawn test, which matches a death
		///     to the same template coming back at the same spot and finds 20 of 35 such respawns flagged against 8.1
		///     expected from those same templates' other first sightings. The cleanest lines are the solitary animals,
		///     where a positional match cannot pick up a pack-mate standing nearby: Panther 3/3 flagged against 1/68,
		///     Wild Cow 2/2 against 0/147, Wild Pig 1/1 against 0/83.
		///     <para>
		///         This deliberately under-sends relative to retail, which also flags 6 to 9% of ordinary first
		///         sightings - creatures that respawned before the player arrived and are still inside the window - and
		///         that cannot be reproduced without a duration the corpus does not contain, since the gap from death
		///         to delivery has an unmeasured respawn timer inside it. Flagging only the respawns a player witnesses
		///         is the justifiable subset, and it is the one that matters visually. It also avoids a rule keyed to
		///         "the entity was created recently", which would flag every NPC in the zone on the first login after a
		///         server start, because the world builds them all at load.
		///     </para>
		/// </remarks>
		public async Task BroadcastNpcRespawn(WorldEntity npc)
		{
			if (npc.SpawnBody == null)
				return;

			var records = RespawnRecords(npc);
			foreach (var viewer in _sim.World.ZoneForEntity(npc).PlayersInRange(npc.Position, WorldSimulation.PlayerInterestRange))
			{
				// Re-add to Known: the corpse's quit removed the handle, so the viewer no longer has it. Adding it
				// gates the spawn to viewers who need it and restores the invariant that Known means "was sent", so
				// the later move and combat broadcasts, which check Known, reach them.
				if (viewer.Client != null && viewer.Knowledge.Known.Add(npc.Handle))
				{
					await _broadcaster.SendWorldSpawn(viewer.Client, npc, spawnAnimation: true); // no route replay: the tick drives the wander
					foreach (var record in records)
						await WorldIir.Send(viewer.Client, record);
				}
			}
		}

		/// <summary>
		///     What follows the spawn record of a creature that has just come to life: its kit's
		///     <see cref="CreatureKit.SpawnAction" />, when it has one, then its current health, stamina and mana.
		/// </summary>
		/// <remarks>
		///     Retail restates the three pools within a second of 9,503 of 9,946 spawn records that carry the entrance flag
		///     over an idle animation at its start in run mode, and 345 of the rest are a creature removed again at once.
		///     The values are the spawn record's own, taken from it because it holds the hundredths that
		///     <see cref="EntityVitals" /> rounds off. [V3: ThothAmonRoomTests.HisRespawn_IsFollowedByRetailsRecords]
		/// </remarks>
		internal static IReadOnlyList<byte[]> RespawnRecords(WorldEntity npc)
		{
			ArgumentNullException.ThrowIfNull(npc);
			List<byte[]> records = [];
			if (npc.Kit?.SpawnAction is { } action)
				records.Add(BehaviorControlCenterCodec.Build(BehaviorAnimations.ScriptedBehavior(npc.Handle, BehaviorId.BccAction, action, 1)));
			if (npc.SpawnBody is { } body && SimpleCharFullUpdateCodec.Parse(body).Character?.Stats is { } stats)
				records.Add(StatUpdateCodec.Build(npc.Handle, new CharacterStatBlock()
					.SetRaw(CharacterStatId.HealthCurrent, stats.Health)
					.SetRaw(CharacterStatId.StaminaCurrent, stats.Stamina)
					.SetRaw(CharacterStatId.ManaCurrent, stats.Mana)));
			return records;
		}

		/// <summary>
		///     Ends a follower's follow where it stands: drops the follow, the formation bind and the facing bind, holds
		///     it on the spot, and broadcasts the StopIIR that releases the client's bind to the leader.
		/// </summary>
		/// <remarks>
		///     <para>
		///         Casilda at the city gate is the case: retail completes her escort on the gate use and stops her in the
		///         same burst, and the farewell window opens in the frame of a second StopIIR. Opening the window with
		///         her still bound in formation leaves the dialogue camera somewhere in the jungle.
		///         (<c>1-5 ranger</c> frames 15494-15532, <c>1-10 barbarian</c> 19870-19902, <c>1-5 priest of mitra</c>
		///         21963-22060.)
		///     </para>
		///     <para>
		///         Her home moves to where she stopped. A follower with no leader is otherwise a plain NPC away from its
		///         spawn, and the de-aggro return would walk her back across the jungle in the middle of her farewell.
		///     </para>
		/// </remarks>
		public async Task StandDownFollower(WorldEntity npc)
		{
			ArgumentNullException.ThrowIfNull(npc);
			if (npc.FollowTargetHandle == null)
				return;

			npc.FollowTargetHandle = null;
			npc.FacingTargetHandle = null;
			npc.ResetMoveStream(); // the formation and facing modes too
			npc.MoveFrom = npc.Position;
			npc.Route.SpawnPosition = npc.Position;
			npc.Route.Returning = false;
			npc.Route.TargetLostAt = null;
			await BroadcastNpcStop(npc);
			_logger.LogInformation("Follow: {Name} 0x{Handle:X8} stood down at {Pos}.", npc.Name, npc.Handle, npc.Position);
		}

		// A world object's base animation (object_open) to every player near enough to see it.
		private static async Task BroadcastObjectAnimation(Zone zone, LiveWorldObject obj, string animation)
		{
			var body = SimpleDynelVisualChangeCodec.Build(SimpleDynelVisualChanges.SetBaseAnim(WorldObjectColumns.TypeTagForClass(obj.SubOpcode), obj.Handle, animation));
			foreach (var viewer in zone.PlayersInRange(obj.Position, WorldSimulation.PlayerInterestRange))
			{
				if (viewer.Client?.Session.WorldEntered == true)
					await WorldIir.Send(viewer.Client, body);
			}
		}

		/// <summary>
		///     Walks a standing NPC to the point <paramref name="standOff" /> units short of <paramref name="target" />,
		///     on the line from where it stands, and returns how long the client takes to walk it there.
		/// </summary>
		/// <remarks>
		///     The walk is untimed on the wire and paced by the client at the NPC's own speed, so the returned time is the
		///     distance over <see cref="WorldEntity.ClientSpeed" />. An NPC already that close stays put: zero.
		/// </remarks>
		public async Task<TimeSpan> WalkToStandOff(WorldEntity npc, Vector3 target, float standOff)
		{
			ArgumentNullException.ThrowIfNull(npc);
			var flat = new Vector3(npc.Position.X - target.X, 0f, npc.Position.Z - target.Z);
			var distance = flat.Length();
			if (distance <= standOff + 0.5f)
				return TimeSpan.Zero;

			var along = flat / distance * standOff;
			var t = 1f - standOff / distance; // how far along her own height runs toward the target's
			var spot = new Vector3(target.X + along.X, npc.Position.Y + (target.Y - npc.Position.Y) * t, target.Z + along.Z);

			npc.ResetMoveStream(); // an untimed walk, paced by the client
			npc.MoveFrom = npc.Position;
			npc.Position = spot;
			npc.Route.SpawnPosition = spot; // she is not walked home from it meanwhile
			await BroadcastNpcMove(npc);

			var speed = npc.ClientSpeed > 0f ? npc.ClientSpeed : 5f;
			return TimeSpan.FromSeconds(Vector3.Distance(npc.MoveFrom, spot) / speed);
		}

		public async Task BroadcastNpcStop(WorldEntity npc)
		{
			npc.FormationBoundTo = null; // a stop replaces the formation bind on the client
			TraceMove("stop", npc, npc.MoveFrom, npc.MoveEnd, 0f);
			var facing = npc.MoveFrom.FaceTowards(npc.MoveEnd);
			var record = StopCodec.Build(npc.Handle, npc.MoveEnd, facing);

			foreach (var viewer in _sim.World.ZoneForEntity(npc).PlayersInRange(npc.Position, WorldSimulation.PlayerInterestRange))
			{
				if (viewer.Client != null && viewer.Knowledge.Known.Contains(npc.Handle))
					await WorldIir.Send(viewer.Client, record);
			}
		}

		/// <summary>
		///     Despawns a non-player entity by handle in the calling player's zone: the n3ToClientQuit removal to every
		///     player in range, and a drop from the model. The complement of <see cref="SpawnNpcForPlayer" />, and it
		///     works on burst NPCs and loot bags too.
		/// </summary>
		/// <returns>The removed entity, or null when the handle is unknown or belongs to a player.</returns>
		public async Task<WorldEntity?> DespawnEntityForPlayer(INetworkClient client, uint entityHandle)
		{
			var player = _sim.PlayerWorldEntity(client);
			if (player == null || !_sim.World.ZoneForEntity(player).TryGet(entityHandle, out var entity) || entity.IsPlayer)
				return null;

			foreach (var viewer in _sim.World.ZoneForEntity(player).PlayersInRange(entity.Position, WorldSimulation.PlayerInterestRange))
			{
				// Only despawn for a viewer that actually has this handle: a despawn for a handle the recipient was
				// never sent crashes it. The handle comes out of Known as it goes.
				if (viewer.Client != null && viewer.Knowledge.Known.Remove(entityHandle))
					await _broadcaster.SendWorldDespawn(viewer.Client, _sim.World.ZoneForEntity(viewer).PlayfieldToken, entityHandle);
			}

			_sim.World.Remove(entity);
			_logger.LogInformation("Despawn: removed {Name} 0x{Handle:X8} (by {Player}).", entity.Name, entityHandle, player.Name);
			return entity;
		}

		/// <summary>
		///     Ambient pool maintenance, called on a slow cadence from the simulation tick: keep each loaded zone's
		///     pools at their MaxCount.
		/// </summary>
		/// <remarks>
		///     A killed member fades and is removed at the end of its corpse sequence, dropping the pool's live count.
		///     One replacement per under-strength pool per pass is spawned at a free point and streamed to nearby
		///     players, so the cadence is itself the respawn delay.
		/// </remarks>
		public async Task MaintainAmbientPools(Zone zone)
		{
			// The service spawns the deficit and yields each member as it goes; the streaming is this method's.
			// Because Replenish is a lazy iterator, this keeps the spawn-then-send order rather than spawning every
			// pool's deficit up front.
			foreach (var (entity, _, pos) in _ambient.Replenish(zone))
			{
				foreach (var viewer in zone.PlayersInRange(pos, WorldSimulation.PlayerInterestRange))
				{
					if (viewer.Client != null && viewer.Knowledge.Known.Add(entity.Handle))
						await _broadcaster.SendWorldSpawn(viewer.Client, entity);
				}
			}
		}

		/// <summary>
		///     Make the given NPC follow the client's player, or stop following. The world tick then steps it toward
		///     the player and broadcasts a move task each step.
		/// </summary>
		/// <remarks>Used by the <c>.npcfollow</c> GM command and by the escort rescue trigger.</remarks>
		/// <returns>The NPC, or null when the handle is not a non-player entity in the caller's zone.</returns>
		public WorldEntity? SetNpcFollow(INetworkClient client, uint npcHandle, bool follow)
		{
			var player = _sim.PlayerWorldEntity(client);
			if (player == null || !_sim.World.ZoneForEntity(player).TryGet(npcHandle, out var npc) || npc.IsPlayer)
				return null;

			npc.FollowTargetHandle = follow
				? player.Handle
				: null;
			_logger.LogInformation("Follow: {Name} 0x{Handle:X8} {State} {Player}.", npc.Name, npcHandle, follow
				? "now follows"
				: "stopped following", player.Name);
			return npc;
		}

		/// <summary>
		///     Spawns a captured NPC, matched by name - the stable key - at the player's position and renders it for
		///     nearby players.
		/// </summary>
		/// <remarks>
		///     The body is built from typed columns as the map-load spawns are, then re-framed and position-patched per
		///     recipient by the send. When killable, the entity gets its vitals, level and hostility from its row
		///     exactly as the zone load does, so it joins combat and loot as a full world citizen.
		/// </remarks>
		/// <returns>The spawned entity, or null when no spawnable row matches the name.</returns>
		public async Task<WorldEntity?> SpawnNpcForPlayer(INetworkClient client, string npcName, bool killable = true)
		{
			var player = _sim.PlayerWorldEntity(client);
			if (player == null)
				return null;

			var npc = await _database.GetNpcSpawnByName(npcName);
			if (npc == null)
			{
				_logger.LogInformation("Spawn: no spawnable '{NpcTemplate}' template found.", npcName);
				return null;
			}

			var handle = _handles.Next(); // a fresh summoned-entity handle, which cannot collide with a player or NPC
			// Built wholly from columns. The send re-stamps the position and playfield token per recipient, so the
			// values baked in here are placeholders.
			var body = NpcSpawnBuilder.BuildLive(npc, handle, _sim.World.ZoneForEntity(player).PlayfieldToken);

			EntityVitals? vitals = null;
			if (killable)
			{
				var maxHealth = npc.Health > 0
					? npc.Health
					: CombatResolver.NpcMaxHealthForLevel(npc.Level);
				vitals = EntityVitals.ForNpc(maxHealth, npc.MaxMana, npc.MaxStamina);
			}

			var entity = WorldEntity.ForNpc(handle, player.MapId, player.Position, player.Rotation, npc.NpcTemplate.Name ?? npcName, vitals, npc.NpcTemplateId);
			entity.InstanceId = player.InstanceId; // spawn into the summoner's map instance - see SpawnPetForPlayer
			entity.Level = npc.Level;
			var wielded = NpcWeapon.WieldedBy(npc.NpcTemplate.StatCore, npc.Equipment);
			entity.RangedAttacker = NpcWeapon.IsRanged(wielded); // the combat kit, as in the zone-load path
			var npcBody = NpcBodies.Of(npc.NpcTemplate.StatCore, npc.Morphs.Count > 0);
			entity.Swing = NpcWeapon.Swing(wielded, npcBody);
			entity.Body = npcBody;
			entity.DeathBehaviorId = NpcBodies.DeathBehaviorId(npc.NpcTemplate.DeathBehaviorId, npcBody); // its own death, as in the zone-load path
			entity.DeathActivationTime = npc.NpcTemplate.DeathActivationTime;
			entity.AttackRange = NpcWeapon.AttackRange(wielded, WorldState.NpcMeleeRange);
			entity.MeleeComboId = await _combos.NpcMeleeComboId(wielded);
			entity.Sidearm = NpcSidearm.PickOne(await _combos.NpcSidearms(npc.NpcTemplateId, wielded));
			entity.ClassComboIds = await _combos.NpcClassComboIds(wielded, entity.Level, npc.NpcTemplate.StatCore?.ComboClass);
			entity.Disposition = npc.NpcTemplate.StatCore?.Disposition ?? WorldEntity.DispositionFriendly;
			entity.Hostile = killable && entity.Disposition == WorldEntity.DispositionHostile;
			entity.LootContainer = npc.NpcTemplate.LootContainerTemplateId; // drop this type's container on death
			entity.FactionId = npc.NpcTemplate.StatCore?.FactionId;
			entity.NpcType = npc.NpcTemplate.StatCore?.NpcType;
			entity.NpcFlags = npc.NpcTemplate.StatCore?.NpcFlags;
			entity.SpawnBody = body;
			entity.Route.NoRespawn = true; // a summoned NPC does not revive; it fades out after death

			// Load this NPC type's caster spells, as the zone-load path does, so a summoned caster casts instead of
			// only meleeing: the simulation's cast branch fires once the entity carries spells.
			if (entity.Name is { Length: > 0 } spellName)
			{
				foreach (var s in await _database.GetNpcSpellsByName(spellName))
					entity.Spells.Add(new NpcSpellCast(s.SpellId, NpcSpellEffectColumns.ToBuffData(s.SpellId, s.Duration, s.DescriptorSlot3, s.CastingLevel, s.FlagA, s.DescriptorSlot0, s.DescriptorSlot8)));
			}

			_sim.World.ZoneForEntity(player).Add(entity);

			foreach (var viewer in _sim.World.ZoneForEntity(player).PlayersInRange(player.Position, WorldSimulation.PlayerInterestRange))
			{
				// Register the spawn in the viewer's Known set. The follow and patrol move tasks are Known-gated, and the
				// client only renders a spawned model once a move task arrives at its position, so a directly spawned pet
				// or NPC that is not in Known sends its spawn record but never its move task, and stays invisible.
				if (viewer.Client != null && viewer.Knowledge.Known.Add(entity.Handle))
					await _broadcaster.SendWorldSpawn(viewer.Client, entity);
			}

			_logger.LogInformation("Spawn: spawned {NpcTemplate} 0x{Handle:X8} for {Player} at {Pos}.", entity.Name, handle, player.Name, player.Position);
			return entity;
		}

		/// <summary>
		///     Spawns a creature type at the player as a pet: no world placement row, the spawn record assembled from
		///     the type's own columns at the summoner's position and streamed to nearby viewers.
		/// </summary>
		/// <remarks>
		///     The owner assignment and the follow are the caller's. The builder throws if the type carries no lifted
		///     stat core, which is the fail-fast signal for un-lifted or partially imported data.
		/// </remarks>
		public async Task<WorldEntity?> SpawnPetForPlayer(INetworkClient client, NpcTemplate npcType)
		{
			var player = _sim.PlayerWorldEntity(client);
			if (player == null)
				return null;

			var handle = _handles.Next();
			// Bake the summoner's zone's 4-byte token: a zero token ships a 1-byte one and desyncs the client's version
			// read.
			var body = NpcSpawnBuilder.BuildFromType(npcType, handle, player.Position, player.Rotation, _sim.World.ZoneForEntity(player).PlayfieldToken);

			var level = npcType.StatCore?.Level ?? 0;
			var vitals = EntityVitals.ForNpcType(EntityVitals.TypeMaxHealth(npcType.StatCore), npcType.StatCore);
			var entity = WorldEntity.ForNpc(handle, player.MapId, player.Position, player.Rotation, npcType.Name, vitals, npcType.TemplateId);
			var wielded = NpcWeapon.WieldedBy(npcType.StatCore, npcType.Equipment);
			entity.RangedAttacker = NpcWeapon.IsRanged(wielded); // the combat kit comes from the type: a pet has no placement row
			var petBody = NpcBodies.Of(npcType);
			entity.Swing = NpcWeapon.Swing(wielded, petBody); // a Mutilator swings the creature rig's family
			entity.Body = petBody;
			entity.DeathBehaviorId = NpcBodies.DeathBehaviorId(npcType.DeathBehaviorId, petBody);
			entity.DeathActivationTime = npcType.DeathActivationTime;
			entity.AttackRange = NpcWeapon.AttackRange(wielded, WorldState.NpcMeleeRange);
			entity.MeleeComboId = await _combos.NpcMeleeComboId(wielded);
			entity.Sidearm = NpcSidearm.PickOne(await _combos.NpcSidearms(npcType.TemplateId, wielded));
			entity.ClassComboIds = await _combos.NpcClassComboIds(wielded, level, npcType.StatCore?.ComboClass);
			// The pet belongs to the summoner's map instance rather than the default one. Without this the pet's zone
			// lookup resolves a different zone and token from the player's, so the send re-stamps the wrong playfield
			// token and the client silently drops the spawn: no pet bar and no model.
			entity.InstanceId = player.InstanceId;
			entity.Level = level;
			entity.SpawnBody = body;
			entity.Route.NoRespawn = true;

			foreach (var s in npcType.Spells)
				entity.Spells.Add(new NpcSpellCast(s.SpellId, NpcSpellEffectColumns.ToBuffData(s.SpellId, s.Duration, s.DescriptorSlot3, s.CastingLevel, s.FlagA, s.DescriptorSlot0, s.DescriptorSlot8)));

			_sim.World.ZoneForEntity(player).Add(entity);
			foreach (var viewer in _sim.World.ZoneForEntity(player).PlayersInRange(player.Position, WorldSimulation.PlayerInterestRange))
			{
				// Register the spawn in the viewer's Known set. The follow and patrol move tasks are Known-gated, and the
				// client only renders a spawned model once a move task arrives at its position, so a directly spawned pet
				// or NPC that is not in Known sends its spawn record but never its move task, and stays invisible.
				if (viewer.Client != null && viewer.Knowledge.Known.Add(entity.Handle))
					await _broadcaster.SendWorldSpawn(viewer.Client, entity);
			}

			_logger.LogInformation("Pet: spawned creature type {Type} 0x{Handle:X8} for {Player}.", npcType.Name, handle, player.Name);
			return entity;
		}

		/// <summary>
		///     Resolves the player's own instance rather than the default one, then looks the NPC up in that copy.
		/// </summary>
		/// <remarks>
		///     A Solo-instanced map puts the player and their escortee in a private playfield copy, not the shared
		///     instance 0, so a default-instance lookup misses the escortee entirely and the follow silently does
		///     nothing.
		/// </remarks>
		private bool SetNpcFollow(uint mapId, uint playerHandle, bool follow, Func<WorldEntity, bool> match, string label)
		{
			var zone = _sim.World.ZonesForMap(mapId).FirstOrDefault(z => z.TryGet(playerHandle, out _));

			var npc = zone?.Entities.FirstOrDefault(e => !e.IsPlayer && match(e));
			if (npc == null)
				return false;

			npc.FollowTargetHandle = follow
				? playerHandle
				: null;
			_logger.LogInformation("Follow: {Label} {State} player 0x{Player:X8}.", label, follow
				? "now follows"
				: "stopped following", playerHandle);
			return true;
		}

		/// <summary>
		///     Issue the NPC's captured patrol route as a move task so the client walks it: retail drives idle patrol
		///     client-side, sending the route once per spawn or respawn rather than a step per tick.
		/// </summary>
		/// <remarks>
		///     The anchor is the NPC's live position, because the client's render gate requires the move task's position
		///     to match the spawn it was just sent; the waypoints are absolute captured world coordinates.
		/// </remarks>
		// One debug line per NPC movement record, so a jump seen in-client can be lined up against what was sent: a
		// segment that does not start where the last one ended, or one sent before the last one's time ran out.
		private void TraceMove(string kind, WorldEntity npc, Vector3 from, Vector3 to, float seconds)
		{
			if (_logger.IsEnabled(LogLevel.Debug))
				_logger.LogDebug("NpcMove {Kind} {Npc} 0x{Handle:X}: ({FX:F1},{FY:F1},{FZ:F1}) -> ({TX:F1},{TY:F1},{TZ:F1}) {Dist:F1}u {Seconds:F2}s at {Speed:F1}u/s (mode {Mode})",
					kind, npc.Name, npc.Handle, from.X, from.Y, from.Z, to.X, to.Y, to.Z, Vector3.Distance(from, to), seconds, npc.ClientSpeed, npc.MovementMode);
		}

		private static Task SendPatrol(INetworkClient recipient, WorldEntity npc)
		{
			if (!npc.Route.Patrols)
				return Task.CompletedTask;

			return WorldIir.Send(recipient, npc.Route.WalksRoute ? BuildRouteBody(npc) : npc.Route.PatrolBody);
		}

		/// <summary>The beat as this NPC is about to walk it, anchored where it now stands.</summary>
		/// <remarks>
		///     The captured patrol body is anchored at the entity's spawn, so re-issuing it at the end of a lap, or to a
		///     viewer arriving mid-beat, tells the client to restart the route from the beginning, which reads as the
		///     NPC teleporting back to the start. Rebuilding from the live position removes the jump.
		///     <para>
		///         A rebuild must supply the trailer's speed slot, which paces the walk; without it the client paces
		///         off something else and crawls. It is supplied as the walk speed
		///         (<see cref="WorldState.RouteWalkSpeed" />) rather than the captured scalar, which is not a ground
		///         speed and makes the fast-scalar beats sprint.
		///     </para>
		/// </remarks>
		private static byte[] BuildRouteBody(WorldEntity npc)
		{
			var ahead = PatrolRoute.FromHere(npc.Route.PatrolWaypoints, npc.Route.RouteIndex, npc.Route.RouteBackwards, npc.Route.RouteLoops);
			if (ahead.Count == 0)
				return npc.Route.PatrolBody;

			// The walk starts where the NPC is standing, so its live position is the path's first waypoint. Beginning
			// the path at the next waypoint instead leaves the client to cover the gap from wherever it has the NPC
			// onto the route before the timed walk begins, which it does at its own speed - the catch-up dash, visible
			// only on the first body after a spawn, since every later re-issue fires at a turnaround where the NPC is
			// already standing on that waypoint and the gap is zero.
			//
			// It also makes the duration below exact rather than approximate: it is the length of the path actually
			// sent, not of a path plus an approach leg the client paces separately.
			var path = new List<Vector3>(ahead.Count + 1) { npc.Position };
			path.AddRange(ahead);

			// State how long the walk takes, so the client is paced by time rather than by its own movement-speed
			// attribute, which for an NPC is its run speed and makes it sprint the beat and then stand through the
			// remainder.
			var seconds = PatrolRoute.TotalLength(npc.Position, ahead) / npc.Route.RouteSpeed;

			return MoveTaskCodec.Build(new MoveTaskIIR(npc.Handle, npc.Position,
				MoveTaskNodes.PatrolTimed(path, npc.Route.RouteSpeed, npc.Position, seconds, seconds)));
		}

		/// <summary>
		///     Puts a quest cutscene's scene-only actor into the world for the scene's player: built from its type at the
		///     scene's spot and facing, with no placement, and held by the scene (<see cref="WorldEntity.InScene" />) from
		///     the start. Null when the player has left the world or the type has no stat core to build from.
		/// </summary>
		/// <remarks>
		///     Sent straight to the player rather than left to the next interest pass, because the scene's next records
		///     (a behaviour, the script message naming it) go out in the same beat and are <c>Known</c>-gated: retail sends
		///     Strom's spawn, his BccAction and his StatUpdate in one frame (Visions, f86067). Nobody else is handed it: an
		///     actor in a scene is visible only to a viewer who already has it.
		/// </remarks>
		public async Task<WorldEntity?> SpawnSceneActor(INetworkClient client, uint npcTemplateId, Vector3 position, Quaternion facing)
		{
			if (_sim.PlayerWorldEntity(client) is not { } player)
				return null;

			var npcType = await _database.GetNpcByTemplateId(npcTemplateId);
			if (npcType?.StatCore == null)
			{
				_logger.LogWarning("Cutscene: actor type {Type} has no stat core to spawn from.", npcTemplateId);
				return null;
			}

			var zone = _sim.World.ZoneForEntity(player);
			var handle = _handles.Next();
			var entity = WorldEntity.ForNpc(handle, player.MapId, position, facing, npcType.Name, EntityVitals.ForNpcType(EntityVitals.TypeMaxHealth(npcType.StatCore), npcType.StatCore),
				npcType.TemplateId);
			entity.InstanceId = player.InstanceId; // the player's instance - see SpawnPetForPlayer
			entity.Level = npcType.StatCore.Level ?? 0;
			entity.SpawnBody = NpcSpawnBuilder.BuildFromType(npcType, handle, position, facing, zone.PlayfieldToken);
			entity.Route.NoRespawn = true;
			entity.InScene = true;
			entity.RestartBehaviorPhases();

			zone.Add(entity);
			if (player.Knowledge.Known.Add(handle))
				await _broadcaster.SendWorldSpawn(client, entity);

			_logger.LogInformation("Cutscene: spawned actor {Type} 0x{Handle:X8} for {Player}.", npcType.Name, handle, player.Name);
			return entity;
		}

		/// <summary>A scene-only actor leaves the world: quit for everyone who has it, and gone from the zone.</summary>
		public async Task RemoveSceneActor(WorldEntity actor)
		{
			await _broadcaster.BroadcastEntityDespawn(actor);
			_sim.World.Remove(actor);
		}
	}
}
