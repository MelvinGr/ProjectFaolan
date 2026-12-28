using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core;
using Faolan.Core.Extensions;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.Dialogue;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Network.Constants;
using Faolan.Core.Progression;
using Faolan.Core.Protobuf;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.Scripting
{
	/// <summary>
	///     Plays the scenes of <see cref="QuestGoalSceneCatalog" /> behind their goal's solve, and the use scenes of
	///     <see cref="NpcUseSceneCatalog" />.
	/// </summary>
	/// <remarks>
	///     <c>QuestProgressionService</c> hands every satisfied goal to <see cref="Queue" />. The scene runs on the
	///     player's zone loop once the work that solved the goal has finished, so it follows the whole completion burst
	///     (the successor's grant, the spent item) as retail's does. A scene with an exit waits for the client's cue,
	///     which the listener routes to <see cref="OnScript" />; one whose cue never comes still moves the player on
	///     <see cref="ExitTimeout" /> after it started.
	///     <para>
	///         A spot scene is started by <see cref="CheckSpots" /> on the player's move and runs its beats on timers, each
	///         on the player's zone loop. The NPCs and objects it acts on are broadcast to everyone who sees them; the
	///         records about the player (the stops, the script) go to the player alone, as the goal scenes' do.
	///     </para>
	/// </remarks>
	public sealed class QuestGoalSceneService(WorldSimulation sim, TeleportService teleport, WorldBroadcaster broadcaster, ILogger logger)
	{
		/// <summary>How far from the player the event's NPC may stand and still be the one the scene is about.</summary>
		internal const float NpcMatchRange = 30f;

		/// <summary>
		///     How far from the player a spot scene's victim may stand. The decapitated slave stands 30 units down the
		///     corridor from the spot.
		/// </summary>
		internal const float VictimRange = 40f;

		/// <summary>
		///     The death behaviour's queue index the slave's death carried: his spawn's behaviour action was 1. Ours sends
		///     none at spawn, so the death continues his own counter instead.
		/// </summary>
		internal const uint CapturedVictimDeathCounter = 2;

		// The spot scenes each character has seen, so crossing the spot again plays nothing - retail's player crossed it
		// again with nothing played. Held for the server's lifetime, not persisted.
		private readonly ConcurrentDictionary<(uint CharacterId, QuestGoalScene Scene), byte> _seen = new();

		/// <summary>
		///     A scene whose client never sends its cue still moves the player on this long after it started. Retail's
		///     knockout ran 16.6 s from its start to the teleport.
		/// </summary>
		internal static readonly TimeSpan ExitTimeout = TimeSpan.FromSeconds(45);

		/// <summary>Plays goal <paramref name="goalId" />'s scene, if it has one, once the current work is done.</summary>
		public void Queue(INetworkClient client, uint questId, uint goalId)
		{
			if (QuestGoalSceneCatalog.For(questId, goalId) is not { } scene)
				return;

			Task.RunAfter(TimeSpan.Zero, () => sim.RunInZoneOf(client, () => Play(client, scene)), logger);
		}

		/// <summary>
		///     A <c>ScryScriptIIR</c> from a player whose scene waits for its cue. True when it was this scene's cue, which
		///     schedules the exit; the body is read either way.
		/// </summary>
		public bool OnScript(INetworkClient client, FaolanStream body)
		{
			body.ReadUInt32(); // the character entity class
			body.ReadUInt32(); // the player
			body.ReadByte(); // the framing flag
			var message = body.ReadProtobufUInt32Length<ProtoScryScriptIIR>();

			if (client.Session.QuestGoalScene is not { Exit: { } exit } scene || message.type != ProtoScryScriptIIR.Type.ScriptMessage ||
			    message.StringParameterOne != exit.Cue)
				return false;

			client.Session.QuestGoalScene = null;
			logger.LogInformation("Scene: {Player} sent '{Cue}' in '{Scene}'; moving on in {Seconds} s.", client.Session.Character.Name, exit.Cue, scene.Name,
				exit.AfterCue.TotalSeconds);
			Task.RunAfter(exit.AfterCue, () => sim.RunInZoneOf(client, () => Exit(client, scene, exit)), logger);
			return true;
		}

		/// <summary>
		///     Starts the spot scene at <paramref name="position" />, if there is one the player has not seen, whose quest
		///     they have active and whose victim is alive. Called on the player's move, on their zone loop.
		/// </summary>
		/// <param name="questActive">Whether this player has the quest active.</param>
		public async Task CheckSpots(INetworkClient client, WorldEntity player, Vector3 position, Func<uint, Task<bool>> questActive)
		{
			foreach (var scene in QuestGoalSceneCatalog.AtSpot(player.MapId, position))
			{
				var key = (client.Session.Character.Id, scene);
				if (_seen.ContainsKey(key))
					continue;

				var victim = scene.Victim is { } template ? FindVictim(player, template) : null;
				if (scene.Victim != null && victim == null)
					continue; // the scene is about him: with him dead or gone there is nothing to play

				if (!await questActive(scene.QuestId) || !_seen.TryAdd(key, 0))
					continue;

				await PlaySpot(client, player, scene, victim);
			}
		}

		/// <summary>Plays the use scene of <paramref name="npc" />, if it has one. True when one played.</summary>
		public async Task<bool> TryPlayUse(INetworkClient client, WorldEntity npc)
		{
			if (NpcUseSceneCatalog.For(npc.NpcTemplateId) is not { } scene)
				return false;

			foreach (var record in BuildUse(client.Session.Character.Id, scene))
				await WorldIir.Send(client, record);
			logger.LogInformation("Scene: {Player} used {Npc}, which plays '{Scene}'.", client.Session.Character.Name, npc.Name, scene.Name);
			return true;
		}

		private async Task Play(INetworkClient client, QuestGoalScene scene)
		{
			if (sim.PlayerWorldEntity(client) is not { } player)
				return;

			var self = client.Session.Character.Id;
			var npc = scene.Event is { } wanted
				? sim.World.ZoneForEntity(player).Entities
					.Where(e => !e.IsPlayer && e.NpcTemplateId == wanted.NpcTemplateId && (e.Position - player.Position).LengthSquared() <= NpcMatchRange * NpcMatchRange)
					.MinBy(e => (e.Position - player.Position).LengthSquared())
				: null;

			if (scene.Event is { } ev)
			{
				if (npc != null)
					await WorldIir.Send(client, BuildEvent(npc.Handle, self, ev, GameActionInstanceId.Next()));
				else
					logger.LogWarning("Scene: '{Scene}' raises '{Event}' on NPC {Npc}, but none is within {Range} of {Player}; the rest plays without it.", scene.Name,
						ev.EventString, ev.NpcTemplateId, NpcMatchRange, client.Session.Character.Name);
			}

			if (scene.PlayerScriptId is { } script)
				await WorldIir.Send(client, BuildPlayerScript(self, script));
			if (scene.ScriptGroupId is { } group)
				await WorldIir.Send(client, BuildScriptGroup(self, group));
			if (scene.StopPlayer)
				await WorldIir.Send(client, StopCodec.Build(player.Handle, player.Position, player.Rotation));
			if (scene.Emote is { } emote && npc != null)
				await WorldIir.Send(client, BuildEmote(npc.Handle, emote));

			logger.LogInformation("Scene: '{Scene}' plays for {Player} (quest {Quest} goal {Goal}).", scene.Name, client.Session.Character.Name, scene.QuestId, scene.GoalId);

			if (scene.Exit is not { } exit)
				return;

			client.Session.QuestGoalScene = scene;
			Task.RunAfter(ExitTimeout, async () =>
			{
				if (client.Session.QuestGoalScene != scene)
					return; // the cue came, and the exit is already on its way

				client.Session.QuestGoalScene = null;
				logger.LogInformation("Scene: '{Scene}' had no '{Cue}' from {Player}; moving on.", scene.Name, exit.Cue, client.Session.Character.Name);
				await sim.RunInZoneOf(client, () => Exit(client, scene, exit));
			}, logger);
		}

		private WorldEntity? FindVictim(WorldEntity player, uint template)
		{
			return sim.World.ZoneForEntity(player).Entities
				.Where(e => !e.IsPlayer && !e.IsDead && e.NpcTemplateId == template && (e.Position - player.Position).LengthSquared() <= VictimRange * VictimRange)
				.MinBy(e => (e.Position - player.Position).LengthSquared());
		}

		private async Task PlaySpot(INetworkClient client, WorldEntity player, QuestGoalScene scene, WorldEntity? victim)
		{
			var self = client.Session.Character.Id;

			// Retail's order: the stop where the player stands, then the script.
			if (scene.StopPlayer)
				await WorldIir.Send(client, StopCodec.Build(player.Handle, player.Position, player.Rotation));
			if (scene.PlayerScriptId is { } script)
				await WorldIir.Send(client, BuildPlayerScript(self, script));

			if (victim != null)
				victim.InScene = true; // the scene moves him now, not his own idle

			// Beats due at one time run in their listed order on one timer, as retail sends them in one frame.
			foreach (var due in scene.Beats.GroupBy(b => b.AtSeconds))
			{
				var beats = due.ToList();
				Task.RunAfter(TimeSpan.FromSeconds(due.Key), () => sim.RunInZoneOf(client, async () =>
				{
					foreach (var beat in beats)
						await RunBeat(client, scene, victim, beat.Action);
				}), logger);
			}

			logger.LogInformation("Scene: '{Scene}' plays for {Player} at the spot (quest {Quest} goal {Goal}){Victim}.", scene.Name, client.Session.Character.Name,
				scene.QuestId, scene.GoalId, victim == null ? "" : $", on {victim.Name} 0x{victim.Handle:X8}");
		}

		private async Task RunBeat(INetworkClient client, QuestGoalScene scene, WorldEntity? victim, SceneBeatAction action)
		{
			if (client.IsStopped || sim.PlayerWorldEntity(client) is not { } player)
				return;

			var self = client.Session.Character.Id;
			switch (action)
			{
				case SceneVictimRun run when victim is { IsDead: false }:
					await broadcaster.BroadcastEntityRecords(victim, QuestCutsceneService.BuildWalk(victim.Handle, new SceneWalk("victim", run.Legs, null)));
					break;

				case SceneVictimSelfKill kill when victim is { IsDead: false, Vitals: { } vitals }:
				{
					MarkScriptedDeath(victim, vitals, kill.At, out var pool);
					await broadcaster.BroadcastEntityRecords(victim, BuildSelfKill(victim.Handle, pool, kill.SpellId, kill.At, ++victim.AttackSwingCounter, victim.DeathBehaviorId,
						victim.DeathActivationTime));
					logger.LogInformation("Scene: '{Scene}': {Victim} 0x{Handle:X8} dies by his own spell {Spell}.", scene.Name, victim.Name, victim.Handle, kill.SpellId);
					break;
				}

				case SceneObjectEffect effect:
					await ToObjectViewers(player, effect.WorldObjectId,
						(tag, handle) => BuildObjectEffect(tag, handle, effect.EffectId, effect.Attractor), scene);
					break;

				case SceneObjectEffectStop stop:
					await ToObjectViewers(player, stop.WorldObjectId, BuildObjectEffectStop, scene);
					break;

				case ScenePlacePlayer place:
					player.Position = place.Position;
					player.Rotation = place.Facing;
					await WorldIir.Send(client, StopCodec.Build(player.Handle, place.Position, place.Facing));
					break;

				case SceneStopPlayerScript when scene.PlayerScriptId is { } script:
					await WorldIir.Send(client, BuildStopPlayerScript(self, script));
					break;
			}
		}

		/// <summary>
		///     The model follows a victim's scripted death: he dies where the run had him, at zero health, and his corpse
		///     runs the ordinary fade and respawn but drops no bag - retail's slave left none. No killer, so no experience
		///     and nobody's kill goal.
		/// </summary>
		/// <param name="pool">His health pool before the death, which the hit is measured against.</param>
		internal static void MarkScriptedDeath(WorldEntity victim, EntityVitals vitals, Vector3 at, out uint pool)
		{
			victim.ResetMoveStream();
			victim.Position = at;
			victim.MoveFrom = at;
			pool = vitals.MaxHealth;
			vitals.Health = 0;
			victim.DropsNoLoot = true;
			victim.MarkDead();
			victim.InScene = false;
		}

		// A world object's change, to every entered player near it - the object's state is the world's.
		private async Task ToObjectViewers(WorldEntity player, uint worldObjectId, Func<uint, uint, byte[]> build, QuestGoalScene scene)
		{
			var zone = sim.World.ZoneForEntity(player);
			if (zone.WorldObjects.FirstOrDefault(o => o.Row.Id == worldObjectId) is not { } obj)
			{
				logger.LogWarning("Scene: '{Scene}' names world object {Object}, which is not in {Player}'s zone.", scene.Name, worldObjectId, player.Name);
				return;
			}

			var record = build(WorldObjectColumns.TypeTagForClass(obj.SubOpcode), obj.Handle);
			foreach (var viewer in zone.PlayersInRange(obj.Position, WorldSimulation.PlayerInterestRange))
			{
				if (viewer.Client?.Session.WorldEntered == true)
					await WorldIir.Send(viewer.Client, record);
			}
		}

		/// <summary>The client script of Bisclavret's blow, and how long after his window closes it and the move come.</summary>
		/// <remarks>[V2: a level 41 barbarian's capture, frames 52066 to 52100: the close, 2.1 s to the script, 3.6 s to the move.]</remarks>
		internal const uint KnockoutScript = 0x42D135;

		private static readonly TimeSpan KnockoutScriptAfter = TimeSpan.FromSeconds(2.1), KnockoutMoveAfter = TimeSpan.FromSeconds(3.6);

		/// <summary>Knocks the player out: they wake in Conarch Village by night.</summary>
		public void KnockOut(INetworkClient client)
		{
			Task.RunAfter(KnockoutScriptAfter, () => sim.RunInZoneOf(client, () => WorldIir.Send(client, BuildPlayerScript(client.Session.Character.Id, KnockoutScript))), logger);
			Task.RunAfter(KnockoutMoveAfter, () => sim.RunInZoneOf(client, () => Travel(client, ConarchNightCatalog.Map, ConarchNightCatalog.Arrival)), logger);
		}

		/// <summary>Moves the player to another map.</summary>
		public Task Travel(INetworkClient client, uint mapId, Vector3 spot)
		{
			return client.IsStopped || client.Session.Character is not { } character ? Task.CompletedTask : teleport.DoTeleport(character.Id, mapId, spot);
		}

		private async Task Exit(INetworkClient client, QuestGoalScene scene, SceneTeleport exit)
		{
			if (client.IsStopped || client.Session.Character is not { } character)
				return;

			logger.LogInformation("Scene: '{Scene}' moves {Player} to map {Map}.", scene.Name, character.Name, exit.MapId);
			await teleport.DoTeleport(character.Id, exit.MapId, exit.Arrival);
		}

		/// <summary>The NPC's <c>SendScryEvent</c>, addressed to the player: a GameActionListIIR framed on the NPC.</summary>
		internal static byte[] BuildEvent(uint npc, uint player, SceneScryEvent ev, uint instance)
		{
			var tail = ScryEventActionCodec.Build(new ScryEventAction(ev.EventString, ev.Value, EntityClass.Character, player));
			return GameActionListCodec.Build(new GameActionListIIR(npc, ScryEventActionCodec.TypeId, instance, tail));
		}

		/// <summary>The client-side script on the player, as retail sends a scene's: template-loaded, with no instance.</summary>
		internal static byte[] BuildPlayerScript(uint player, uint scriptId)
		{
			return GameActionListCodec.Build(player, new GameActionData(ClientScryScripts.StartTypeId, 0, 0, [scriptId], GameActionDataCodec.CapturedSeed0x2f5), true);
		}

		/// <summary>The scene's client script stopped on the player, in the same template-loaded form as its start.</summary>
		internal static byte[] BuildStopPlayerScript(uint player, uint scriptId)
		{
			return GameActionListCodec.Build(player, new GameActionData(VistaScryActionCodec.StopTypeId, 0, 0, [scriptId], GameActionDataCodec.CapturedSeed0x2f5), true);
		}

		/// <summary>
		///     A victim's death by his own spell, in retail's frame order: the trap's hit (<see cref="WorldTrapService.BuildHit" />),
		///     the death pose where he stands, and the death behaviour.
		/// </summary>
		internal static byte[][] BuildSelfKill(uint victim, uint healthPool, uint spellId, Vector3 at, uint deathCounter, uint deathBehaviorId, uint? deathActivationTime)
		{
			return
			[
				..WorldTrapService.BuildHit(victim, healthPool, spellId),
				MoveTaskCodec.Build(DeathSequence.Pose(victim, at)),
				BehaviorControlCenterCodec.Build(DeathSequence.Bcc(victim, deathBehaviorId, deathCounter, deathActivationTime))
			];
		}

		/// <summary>A world object's particle effect, free of any position: the trap's flash at its attractor.</summary>
		internal static byte[] BuildObjectEffect(uint typeTag, uint handle, uint effectId, uint attractor)
		{
			return SimpleDynelVisualChangeCodec.Build(SimpleDynelVisualChanges.StartParticleEffect(typeTag, handle, effectId, attractor, 0f, Vector3.Zero));
		}

		/// <summary>A world object's particle effect stopped.</summary>
		internal static byte[] BuildObjectEffectStop(uint typeTag, uint handle)
		{
			return SimpleDynelVisualChangeCodec.Build(SimpleDynelVisualChanges.StopParticleEffect(typeTag, handle));
		}

		/// <summary>A client script group on the player (<c>StartScriptGroupOnClient</c>).</summary>
		internal static byte[] BuildScriptGroup(uint player, uint scriptGroupId)
		{
			return ScryScriptCodec.Build(player, scriptGroupId * 2); // the builder takes the zigzag wire value
		}

		/// <summary>The NPC's emote: a slot-5 behaviour registration.</summary>
		internal static byte[] BuildEmote(uint npc, SceneNpcEmote emote)
		{
			return BehaviorControlCenterCodec.Build(BehaviorAnimations.Registration(npc, 5, emote.BehaviorId, emote.Phase, 24, 0, field12: emote.ActivationTime));
		}

		/// <summary>A use scene's two records: the script group, then the message that cues it.</summary>
		internal static byte[][] BuildUse(uint player, NpcUseScene scene)
		{
			return
			[
				BuildScriptGroup(player, scene.ScriptGroupId),
				ScryScriptCodec.Build(player, scene.Message, (uint)ProtoScryScriptIIR.Type.ScriptMessage, f6Field1: EntityClass.Character, f6Field2: player)
			];
		}
	}
}
