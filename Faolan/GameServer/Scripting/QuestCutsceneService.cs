using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.Dialogue;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Progression;
using Faolan.Core.Protobuf;
using Faolan.GameServer.Quest;
using Faolan.GameServer.Wire;
using Faolan.GameServer.World;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.Scripting
{
	/// <summary>
	///     Plays the in-world quest cutscenes of <see cref="QuestCutsceneCatalog" />: asks Play or Skip when the goal's
	///     spot is reached, and on Play runs the scene's timeline over its live actors.
	/// </summary>
	/// <remarks>
	///     The sequence and its evidence are on the catalog. The split of work: <c>QuestProgressionService</c> asks
	///     (<see cref="TryAsk" />) instead of solving a goal that has a scene; the listener routes the answer here
	///     (<see cref="OnScript" />), solves the goal, then calls <see cref="Begin" />. The goal is solved between the two
	///     because retail completes it on the answer, before the scene's first step, and the actors must be held
	///     (<see cref="WorldEntity.InScene" />) before that completion's visibility refresh would take them away.
	///     <para>
	///         The steps run on the actors' zone loop, not the player's: a scene that has started finishes even if its
	///         player logs out, so its actors are always released and sent home.
	///     </para>
	/// </remarks>
	/// <param name="sceneActors">
	///     Spawns and removes the scene-only actors (<see cref="SceneSpawn" />). Optional only so the tests that never spawn
	///     one need not build it; the container always supplies it.
	/// </param>
	public sealed partial class QuestCutsceneService(WorldSimulation sim, IQuestOutbound quests, ILogger logger, NpcBroadcaster? sceneActors = null,
		MountService? mounts = null, VolcanoEruptionService? eruption = null)
	{
		// The scene-only actors each playing scene has spawned, by the scene's name for them. Written and read on the
		// scene's zone loop only.
		private readonly ConcurrentDictionary<QuestCutsceneRun, Dictionary<string, uint>> _spawned = new();

		// Serves a conversation node into the dialogue window a scene held open: ConversationService's, bound when it is
		// built, since the dialogue side already depends on this one (BindDialogueResume).
		private Func<INetworkClient, uint, Task>? _resumeDialogue;

		/// <summary>
		///     Binds the one dialogue operation a scene needs, serving node N into the window it held open. Called once,
		///     where the conversation service is registered.
		/// </summary>
		internal void BindDialogueResume(Func<INetworkClient, uint, Task> resumeDialogue)
		{
			_resumeDialogue = resumeDialogue;
		}

		/// <summary>
		///     How far from an actor's placement the nearest live NPC of its type may be and still be that actor. The
		///     nearest is taken, not the first in range: the Arias escort's three sentries stand about a unit apart.
		/// </summary>
		internal const float ActorMatchRadius = 3f;

		/// <summary>
		///     A scene whose client never sends its cue is closed this long after it started, so its actors are not held
		///     forever. Retail's longest scene, Ulric and Quesado, runs 77 s from the answer to the actors' quit.
		/// </summary>
		internal static readonly TimeSpan SceneTimeout = TimeSpan.FromSeconds(120);

		// The scenes that have started and not ended. An end can come from the timeline or the timeout, and only the first
		// may release the actors; a step of an ended scene does nothing.
		private readonly ConcurrentDictionary<QuestCutsceneRun, WorldEntity> _live = new();

		/// <summary>
		///     Offers the cutscene of goal <paramref name="goalId" />, if it has one. True means the goal is now waiting on
		///     the player's answer and must not be solved yet.
		/// </summary>
		/// <remarks>
		///     The caller has already taken the goal out of the pending reach goals, so a true here must always leave a
		///     question open for it. An earlier question still unanswered is asked again: the run is replaced and the
		///     newest question is the one whose answer counts. While another scene plays, the goal is solved without
		///     its scene rather than left waiting on a question that was never sent.
		/// </remarks>
		public async Task<bool> TryAsk(INetworkClient client, uint goalId)
		{
			if (QuestCutsceneCatalog.ForGoal(goalId) is not { } scene || scene.DialogueTrigger != null)
				return false; // a dialogue answer asks that one (TryStartFromDialogue)

			// A scene its NPC's dialogue starts is not solved by the spot: reaching it arms the scene, and the line solves
			// the goal (PlayFromDialogue). Retail stood the player beside Kira's Crypt with goal 317 open until Raboz's
			// "I will.".
			if (scene.Dialogue != null)
			{
				client.Session.QuestCutscene ??= new QuestCutsceneRun(scene, ImmutableDictionary<string, uint>.Empty);
				logger.LogInformation("Cutscene: {Player} reached goal {Goal}; '{Scene}' waits for its dialogue line.", client.Session.Character.Name, goalId, scene.Name);
				return true;
			}

			if (client.Session.QuestCutscene is { Playing: true } playing)
			{
				logger.LogInformation("Cutscene: {Player} reached goal {Goal} while '{Playing}' plays; solved without '{Scene}'.", client.Session.Character.Name, goalId,
					playing.Scene.Name, scene.Name);
				return false;
			}

			client.Session.QuestCutscene = new QuestCutsceneRun(scene, ImmutableDictionary<string, uint>.Empty);
			await WorldIir.Send(client, BuildQuestion(client.Session.Character.Id, scene));
			logger.LogInformation("Cutscene: asked {Player} to play '{Scene}' (goal {Goal}).", client.Session.Character.Name, scene.Name, goalId);
			return true;
		}

		/// <summary>
		///     The player picked option <paramref name="answerIndex" /> in their open dialogue. True when that answer starts
		///     a scene (<see cref="QuestCutscene.DialogueTrigger" />): its client script group goes out in place of the next
		///     screen, and the dialogue waits in its open window until the scene hands it back
		///     (<see cref="SceneResumeDialogue" />). False leaves the answer to the conversation.
		/// </summary>
		/// <remarks>
		///     Only while the scene's quest is active, so a player who has done Visions and asks Nadini again gets her
		///     ordinary screen; and not while a scene plays or a reach goal's question is open. An earlier pick whose scene
		///     never got as far as playing (its client script never reported, or the question went unanswered) is
		///     replaced, so picking the answer again starts it again.
		/// </remarks>
		public async Task<bool> TryStartFromDialogue(INetworkClient client, uint answerIndex)
		{
			var session = client.Session;
			if (session.ConversationNodeId is not { } fromNodeId || answerIndex >= session.ConversationOptions.Count ||
			    QuestCutsceneCatalog.ForDialogue(fromNodeId, session.ConversationOptions[(int)answerIndex]) is not { DialogueTrigger: { } trigger } scene ||
			    session.QuestCutscene is { } prior && (prior.Playing || prior.Scene.DialogueTrigger == null) ||
			    sim.PlayerWorldEntity(client) is not { } player || player.MapId != scene.MapId ||
			    !player.Knowledge.ActiveQuestIds.Contains(trigger.QuestId))
				return false;

			session.QuestCutscene = new QuestCutsceneRun(scene, ImmutableDictionary<string, uint>.Empty) { Asked = false };
			await WorldIir.Send(client, BuildScriptGroupStart(session.Character.Id, trigger.ScriptGroupId));
			logger.LogInformation("Cutscene: {Player}'s answer to screen {Node} starts '{Scene}'; waiting for '{Cue}'.", session.Character.Name, fromNodeId, scene.Name,
				trigger.StartedCue);
			return true;
		}

		/// <summary>
		///     Sends goal <paramref name="goalId" />'s scene setup once, the first time the player is within its radius
		///     while the goal is open. Called on every move for each open reach goal; a goal without a setup costs one
		///     lookup.
		/// </summary>
		public async Task TrySetup(INetworkClient client, uint goalId, Vector3 position)
		{
			if (QuestCutsceneCatalog.ForGoal(goalId) is not { Setup: { } setup } scene ||
			    Vector3.DistanceSquared(position, setup.Center) > setup.Radius * setup.Radius ||
			    !client.Session.QuestCutsceneSetups.Add(goalId))
				return;

			foreach (var record in BuildSetup(client.Session.Character.Id, setup))
				await WorldIir.Send(client, record);
			logger.LogInformation("Cutscene: set up '{Scene}' for {Player} (goal {Goal}).", scene.Name, client.Session.Character.Name, goalId);
		}

		/// <summary>
		///     A <c>ScryScriptIIR</c> from a player who was offered a scene. Returns the goal to solve when it is the
		///     answer to the question; a <c>ScriptMessage</c> runs the steps it cues.
		/// </summary>
		public uint? OnScript(INetworkClient client, FaolanStream body)
		{
			body.ReadUInt32(); // the character entity class
			body.ReadUInt32(); // the player
			body.ReadByte(); // the framing flag
			var message = body.ReadProtobufUInt32Length<ProtoScryScriptIIR>();

			if (client.Session.QuestCutscene is not { } run)
				return null;

			switch (message.type)
			{
				case ProtoScryScriptIIR.Type.PlayOrSkipResultPlay:
				case ProtoScryScriptIIR.Type.PlayOrSkipResultSkip:
				{
					if (run.Playing || !run.Asked || run.Scene.Dialogue != null || message.IdParameter is not { } id || id.Type != run.Scene.QuestionIdType ||
					    id.Instance != run.Scene.QuestionIdInstance)
					{
						logger.LogWarning("Cutscene: {Player} answered a question that is not '{Scene}''s open one; ignored.", client.Session.Character.Name, run.Scene.Name);
						return null;
					}

					var play = message.type == ProtoScryScriptIIR.Type.PlayOrSkipResultPlay;
					var actors = play ? HoldActors(client, run.Scene) : null;
					client.Session.QuestCutscene = actors != null ? run with { Actors = actors } : null;
					logger.LogInformation("Cutscene: {Player} chose {Choice} for '{Scene}'{Note}.", client.Session.Character.Name, play ? "Play" : "Skip", run.Scene.Name,
						play && actors == null ? " - its actors are not free here, so nothing plays" : "");

					if (actors == null && !run.Scene.SkipSteps.IsEmpty)
						RunSkipSteps(client, run);
					if (run.Scene.SolvesGoalOnAnswer)
						return run.Scene.GoalId;

					// Nothing to solve, so nothing for the caller to do between the answer and the scene.
					Begin(client);
					return null;
				}

				case ProtoScryScriptIIR.Type.ScriptMessage when !run.Asked && run.Scene.DialogueTrigger is { } trigger && message.StringParameterOne == trigger.StartedCue:
				{
					// The client's script has started: now the question.
					var asked = run with { Asked = true };
					client.Session.QuestCutscene = asked;
					logger.LogInformation("Cutscene: {Player} sent '{Cue}'; asked to play '{Scene}'.", client.Session.Character.Name, trigger.StartedCue, run.Scene.Name);
					Task.RunAfter(TimeSpan.Zero, () => sim.RunInZoneOf(client, () => ToPlayer(client, BuildQuestion(client.Session.Character.Id, run.Scene))), logger);
					return null;
				}

				case ProtoScryScriptIIR.Type.ScriptMessage when run.Playing && !QuestCutsceneCatalog.IsCinematicCue(message.StringParameterOne) &&
				                                                run.Scene.Cues.Contains(message.StringParameterOne) && _live.TryGetValue(run, out var anchor):
				{
					logger.LogInformation("Cutscene: {Player} sent '{Cue}' in '{Scene}'.", client.Session.Character.Name, message.StringParameterOne, run.Scene.Name);
					Fire(client, run, anchor, message.StringParameterOne);
					return null;
				}

				default:
				{
					logger.LogDebug("Cutscene: unhandled script {Type} '{Token}' during '{Scene}'.", message.type, message.StringParameterOne, run.Scene.Name);
					return null;
				}
			}
		}

		/// <summary>Starts the scene the player chose to play, once its goal is solved. Does nothing for a Skip.</summary>
		public void Begin(INetworkClient client)
		{
			if (client.Session.QuestCutscene is not { Playing: true } run || sim.PlayerWorldEntity(client) is not { } player)
				return;

			var zone = sim.World.ZoneForEntity(player);
			if (!zone.TryGet(run.Actors.Values.First(), out var anchor))
				return;

			_live[run] = anchor;
			Schedule(client, run, anchor, null);
			Task.RunAfter(SceneTimeout, () => sim.RunInZoneOf(anchor, () => End(client, run, "timed out")), logger);
		}

		// Finds the scene's actors standing at their placements and holds them for it. Null when any is missing, dead,
		// out of the player's view, or already in a scene: a scene that cannot cast all its actors plays nothing.
		private Dictionary<string, uint>? HoldActors(INetworkClient client, QuestCutscene scene)
		{
			if (sim.PlayerWorldEntity(client) is not { } player || player.MapId != scene.MapId)
				return null;

			var zone = sim.World.ZoneForEntity(player);
			var cast = new Dictionary<string, WorldEntity>();
			foreach (var actor in scene.Actors)
			{
				var npc = zone.Entities.Where(e => !e.IsPlayer && e.NpcTemplateId == actor.NpcTemplateId && !e.IsDead && !cast.ContainsValue(e))
					.MinBy(e => Vector3.DistanceSquared(e.Route.SpawnPosition, actor.SpawnPosition));
				if (npc == null || Vector3.DistanceSquared(npc.Route.SpawnPosition, actor.SpawnPosition) > ActorMatchRadius * ActorMatchRadius || npc.InScene ||
				    !player.Knowledge.Known.Contains(npc.Handle))
					return null;
				cast[actor.Key] = npc;
			}

			foreach (var npc in cast.Values)
				npc.InScene = true;
			return cast.ToDictionary(c => c.Key, c => c.Value.Handle);
		}

		// The steps on one cue, run at their times. Steps that share a time run together, in catalog order, because the
		// order inside a beat is retail's (a stop before the turn, the script before the walk).
		private void Schedule(INetworkClient client, QuestCutsceneRun run, WorldEntity anchor, string? cue)
		{
			foreach (var beat in run.Scene.Steps.Where(s => s.Cue == cue).GroupBy(s => s.AtSeconds))
			{
				var steps = beat.ToList();
				Task.RunAfter(TimeSpan.FromSeconds(beat.Key), () => sim.RunInZoneOf(anchor, async () =>
				{
					foreach (var step in steps)
					{
						if (!_live.ContainsKey(run))
							return; // ended meanwhile
						await Run(client, run, anchor, step.Action);
					}
				}), logger);
			}
		}

		internal async Task Run(INetworkClient client, QuestCutsceneRun run, WorldEntity anchor, SceneAction action)
		{
			var zone = sim.World.ZoneForEntity(anchor);
			WorldEntity Actor(string key) => (run.Actors.TryGetValue(key, out var handle) || (_spawned.TryGetValue(run, out var spawned) && spawned.TryGetValue(key, out handle))) &&
			                                 zone.TryGet(handle, out var npc)
				? npc
				: throw new InvalidOperationException($"cutscene '{run.Scene.Name}' lost its actor {key}");

			switch (action)
			{
				case SceneStartScript:
				{
					await ToPlayer(client, BuildStartScript(client.Session.Character.Id, run.Scene, run.Actors));
					break;
				}

				case SceneWalk walk:
				{
					var npc = Actor(walk.Actor);
					var end = walk.Then?.Position ?? walk.Legs[^1].Points[^1];
					await ToViewers(zone, npc, BuildWalk(npc.Handle, walk));
					Place(npc, end, walk.Then?.Facing);
					break;
				}

				case SceneFace face:
				{
					var npc = Actor(face.Actor);
					await ToViewers(zone, npc, MoveTaskCodec.Build(new MoveTaskIIR(npc.Handle, face.Position, MoveTaskNodes.Rotate(face.Position, face.Facing))));
					Place(npc, face.Position, face.Facing);
					break;
				}

				case SceneStop stop:
				{
					var npc = Actor(stop.Actor);
					npc.FormationBoundTo = null;
					await ToViewers(zone, npc, StopCodec.Build(npc.Handle, stop.Position, stop.Facing));
					Place(npc, stop.Position, stop.Facing);
					break;
				}

				case SceneFollow follow:
				{
					var npc = Actor(follow.Actor);
					var leader = Actor(follow.Leader);
					npc.FormationBoundTo = leader.Handle;
					await ToViewers(zone, npc, MoveTaskCodec.Build(new MoveTaskIIR(npc.Handle, npc.Position, MoveTaskNodes.Formation(leader.Handle, follow.Offset, follow.Slot))));
					break;
				}

				case SceneEmote emote:
				{
					var npc = Actor(emote.Actor);
					await ToViewers(zone, npc, BehaviorControlCenterCodec.Build(BehaviorAnimations.AmbientEmote(npc.Handle, emote.AnimationId, npc.NextBehaviorPhase(), emote.DurationCentiseconds)));
					break;
				}

				case SceneBehavior behavior:
				{
					var npc = Actor(behavior.Actor);
					await ToViewers(zone, npc, BuildBehavior(npc.Handle, behavior.BehaviorId, npc.NextBehaviorPhase()));
					break;
				}

				case ScenePlayerStop:
				{
					if (sim.PlayerWorldEntity(client) is { } player)
						await ToPlayerAndWatchers(client, zone, player, StopCodec.Build(player.Handle, player.Position, player.Rotation));
					break;
				}

				case ScenePlayerFace face:
				{
					if (sim.PlayerWorldEntity(client) is { } player)
					{
						player.Rotation = face.Facing;
						await ToPlayerAndWatchers(client, zone, player, BuildPlayerFace(player.Handle, player.Position, face.Facing));
					}

					break;
				}

				case SceneMessage message:
				{
					await ToPlayer(client, ScryScriptCodec.Build(client.Session.Character.Id, message.Text));
					break;
				}

				case SceneStartGroup group:
				{
					await ToPlayer(client, BuildScriptGroupStart(client.Session.Character.Id, group.ScriptGroupId));
					break;
				}

				case SceneEffect effect:
				{
					var npc = Actor(effect.Actor);
					await ToViewers(zone, npc, RemusesMantises.EffectRecord(npc.Handle, GameActionInstanceId.Next(), effect.Effect, false));
					break;
				}

				case SceneCast cast:
				{
					var npc = Actor(cast.Actor);
					var phase = cast.Lands ? npc.CurrentBehaviorPhase : npc.NextBehaviorPhase();
					await ToViewers(zone, npc, BuildCast(npc.Handle, client.Session.Character.Id, cast, phase));
					break;
				}

				case SceneEnd:
				{
					await End(client, run, "finished");
					break;
				}

				case SceneActorMessage message:
				{
					await ToPlayer(client, BuildActorMessage(client.Session.Character.Id, message.Text, Actor(message.Actor).Handle));
					break;
				}

				case ScenePlayerDismount:
				{
					await ToPlayer(client, BuildDismount(client.Session.Character.Id));
					break;
				}

				case SceneSpawn spawn:
				{
					if (sceneActors == null)
						throw new InvalidOperationException($"cutscene '{run.Scene.Name}' spawns {spawn.Actor} with no actor spawner");
					if (await sceneActors.SpawnSceneActor(client, spawn.NpcTemplateId, spawn.Position, spawn.Facing) is { } npc)
						_spawned.GetOrAdd(run, _ => [])[spawn.Actor] = npc.Handle;
					break;
				}

				case SceneSetPos setPos:
				{
					var npc = Actor(setPos.Actor);
					await ToViewers(zone, npc, SetPosCodec.Build(npc.Handle, setPos.Position, setPos.Facing));
					Place(npc, setPos.Position, setPos.Facing);
					break;
				}

				case SceneQuit quit:
				{
					// A scene-spawned actor leaves the world; a placed one leaves the view and stays held until the end.
					var npc = Actor(quit.Actor);
					if (_spawned.TryGetValue(run, out var spawned) && spawned.Remove(quit.Actor))
					{
						await sceneActors!.RemoveSceneActor(npc);
						break;
					}

					npc.SceneQuit = true;
					foreach (var viewer in zone.PlayersInRange(npc.Position, WorldSimulation.PlayerInterestRange))
					{
						if (viewer.Client != null && viewer.Knowledge.Known.Remove(npc.Handle))
						{
							viewer.Knowledge.Confirmed.Remove(npc.Handle);
							await WorldIir.Send(viewer.Client, N3ToClientQuitCodec.Build(npc.Handle, sim.World.ZoneForEntity(viewer).PlayfieldToken));
						}
					}

					break;
				}

				case SceneResumeDialogue resume:
				{
					if (_resumeDialogue == null)
						throw new InvalidOperationException($"cutscene '{run.Scene.Name}' resumes a dialogue with no dialogue bound");
					await _resumeDialogue(client, resume.NodeId);
					break;
				}

				case ScenePlayerSetPos setPos:
				{
					if (sim.PlayerWorldEntity(client) is { } player)
					{
						PlacePlayer(player, setPos.Position, setPos.Facing);
						await ToPlayerAndWatchers(client, zone, player, SetPosCodec.Build(player.Handle, setPos.Position, setPos.Facing));
					}

					break;
				}

				case ScenePlayerWalk walk:
				{
					if (sim.PlayerWorldEntity(client) is { } player)
					{
						await ToPlayerAndWatchers(client, zone, player, BuildWalk(player.Handle, new SceneWalk("", walk.Legs, walk.Then)));
						PlacePlayer(player, walk.Then?.Position ?? walk.Legs[^1].Points[^1], walk.Then?.Facing ?? player.Rotation);
					}

					break;
				}

				case ScenePlayerBehavior behavior:
				{
					if (sim.PlayerWorldEntity(client) is { } player)
						await ToPlayerAndWatchers(client, zone, player, BuildBehavior(player.Handle, behavior.BehaviorId, client.Session.Commands.Next()));
					break;
				}

				case ScenePlayerTransition transition:
				{
					if (sim.PlayerWorldEntity(client) is { } player)
						await ToPlayerAndWatchers(client, zone, player, BuildPlayerTransition(player.Handle, transition, client.Session.Commands.Next()));
					break;
				}

				case ScenePlayerLeaveSubstate leave:
				{
					if (sim.PlayerWorldEntity(client) is { } player)
						await ToPlayerAndWatchers(client, zone, player, BuildLeaveSubstate(player.Handle, leave.SubstateId));
					break;
				}

				case SceneDismount:
				{
					// Retail sends the bare Mount 0 to a player on foot; a rider gets the whole dismount (the ride buff's end
					// twin, the stat to their viewers, the persisted mount cleared).
					if (sim.PlayerWorldEntity(client) is { IsMounted: true } && mounts != null)
						await mounts.Dismount(client);
					else if (client.Session.Character != null)
						await GameWire.SendStatUpdate(client, DismountStats, client.Session.Character.Id);
					break;
				}

				case SceneParticle particle:
				{
					await ToPlayer(client, BuildParticle(client.Session.Character.Id, particle, GameActionInstanceId.Next()));
					break;
				}

				case SceneVisualLocation visual:
				{
					var npc = Actor(visual.Actor);
					await ToViewers(zone, npc, BuildVisualLocation(npc.Handle, visual));
					break;
				}

				default:
				{
					if (!await RunDialogueSceneStep(client, run, anchor, zone, action))
						throw new InvalidOperationException($"cutscene action {action.GetType().Name} has no runner");
					break;
				}
			}
		}

		// Releases the actors and sends them home. The player loses them in the visibility refresh, since the quest that
		// staged them is done; anyone still watching them (another player on the quest) sees them back on their spots.
		private async Task End(INetworkClient client, QuestCutsceneRun run, string why)
		{
			if (!_live.TryRemove(run, out var anchor))
				return;

			var zone = sim.World.ZoneForEntity(anchor);

			// A scene-only actor its timeline never quit (a scene that timed out) leaves with the scene.
			if (_spawned.TryRemove(run, out var spawned))
			{
				foreach (var handle in spawned.Values)
				{
					if (zone.TryGet(handle, out var leftover))
						await sceneActors!.RemoveSceneActor(leftover);
				}
			}

			var home = run.Scene.ReturnsActorsHome;
			// An actor the scene let go of (SceneReleaseHostile) is no longer its to send home, and one it killed stays
			// where it fell.
			var state = EndState(run);
			var actors = run.Actors.Where(a => state?.Released.Contains(a.Key) != true).Select(a => zone.TryGet(a.Value, out var npc) ? npc : null).OfType<WorldEntity>()
				.ToList();
			foreach (var npc in actors)
			{
				npc.InScene = false;
				npc.SceneQuit = false;
				npc.FormationBoundTo = null;
				if (home && !npc.IsDead)
					Place(npc, npc.Route.SpawnPosition, npc.Route.SpawnRotation);
			}

			actors.RemoveAll(npc => npc.IsDead);
			if (state?.TakeClose() is { } close)
				await close();

			if (client.Session.QuestCutscene == run)
				client.Session.QuestCutscene = null;
			if (sim.PlayerWorldEntity(client) != null)
				await quests.RefreshQuestVisibility(client);

			foreach (var npc in home ? actors : [])
				await ToViewers(zone, npc, MoveTaskCodec.Build(new MoveTaskIIR(npc.Handle, npc.Position, MoveTaskNodes.Rotate(npc.Position, npc.Route.SpawnRotation))));

			logger.LogInformation("Cutscene: '{Scene}' for {Player} {Why}; its {Count} actor(s) are home.", run.Scene.Name, client.Session.Character?.Name, why, actors.Count);

			// A scene that timed out did not reach the end the eruption follows.
			if (run.Scene.Erupts && why == "finished")
				eruption?.StartAfterScene(client);
		}

		// A scene that does not play leaves the client waiting on what the scene would have sent (the dialogue it held
		// open, its music): the skip steps send those, in order, on the player's own loop.
		private void RunSkipSteps(INetworkClient client, QuestCutsceneRun run)
		{
			Task.RunAfter(TimeSpan.Zero, () => sim.RunInZoneOf(client, async () =>
			{
				if (sim.PlayerWorldEntity(client) is not { } player)
					return;
				foreach (var step in run.Scene.SkipSteps)
					await Run(client, run, player, step);
			}), logger);
		}

		// The model follows the scene: the actor is where the scene has sent it, standing.
		private static void Place(WorldEntity npc, Vector3 position, Quaternion? facing)
		{
			npc.ResetMoveStream();
			npc.Position = position;
			npc.MoveFrom = position;
			if (facing is { } f)
				npc.Rotation = f;
		}

		// The player follows the scene the same way: where it has put them, facing as it said.
		private static void PlacePlayer(WorldEntity player, Vector3 position, Quaternion facing)
		{
			player.Position = position;
			player.Rotation = facing;
		}

		private static Task ToPlayer(INetworkClient client, byte[] record)
		{
			return client.Session.Character == null ? Task.CompletedTask : WorldIir.Send(client, record);
		}

		// A record about the scene's player: to them, and to anyone else who has them in view.
		private static async Task ToPlayerAndWatchers(INetworkClient client, Zone zone, WorldEntity player, byte[] record)
		{
			await ToPlayer(client, record);
			foreach (var viewer in zone.PlayersInRange(player.Position, WorldSimulation.PlayerInterestRange))
			{
				if (viewer != player && viewer.Client != null && viewer.Knowledge.Known.Contains(player.Handle))
					await WorldIir.Send(viewer.Client, record);
			}
		}

		// To every player who has the actor: the scene's own player, and anyone else on the quest standing by.
		private static async Task ToViewers(Zone zone, WorldEntity npc, byte[] record)
		{
			foreach (var viewer in zone.PlayersInRange(npc.Position, WorldSimulation.PlayerInterestRange))
			{
				if (viewer.Client != null && viewer.Knowledge.Known.Contains(npc.Handle))
					await WorldIir.Send(viewer.Client, record);
			}
		}

		/// <summary>The Play/Skip question: <c>ScryScriptIIR PlayOrSkipQuestion</c> with the scene's token and id pair.</summary>
		internal static byte[] BuildQuestion(uint player, QuestCutscene scene)
		{
			return ScryScriptCodec.Build(player, scene.PlayOrSkipToken, (uint)ProtoScryScriptIIR.Type.PlayOrSkipQuestion, f6Field1: scene.QuestionIdType,
				f6Field2: scene.QuestionIdInstance);
		}

		/// <summary>A scene's setup: the asset preload with its remoteformat and id pair, then the script group it starts.</summary>
		internal static byte[][] BuildSetup(uint player, SceneSetup setup)
		{
			return
			[
				ScryScriptCodec.Build(player, setup.PreloadToken, (uint)ProtoScryScriptIIR.Type.PreloadAssets, f6Field1: setup.PreloadIdType,
					f6Field2: setup.PreloadIdInstance),
				ScryScriptCodec.Build(player, setup.ScriptGroupId * 2) // the builder takes the zigzag wire value
			];
		}

		/// <summary>
		///     The client script group a dialogue answer starts (<c>ScryScriptIIR StartScriptGroupOnClient</c>);
		///     <paramref name="scriptGroupId" /> is the timeline's id, which the wire carries zigzag-encoded.
		/// </summary>
		internal static byte[] BuildScriptGroupStart(uint player, uint scriptGroupId)
		{
			return ScryScriptCodec.Build(player, scriptGroupId * 2);
		}

		/// <summary>
		///     A <c>ScriptMessage</c> handing the client script an actor: the actor's live handle in the message's id pair,
		///     as <c>50000:&lt;handle&gt;</c>.
		/// </summary>
		internal static byte[] BuildActorMessage(uint player, string text, uint actorHandle)
		{
			return ScryScriptCodec.Build(player, text, (uint)ProtoScryScriptIIR.Type.ScriptMessage, f6Field1: QuestCutsceneCatalog.ActorEntityClass, f6Field2: actorHandle);
		}

		/// <summary>The player taken off their mount as a scene starts: a <c>StatUpdate</c> of Mount to 0.</summary>
		internal static byte[] BuildDismount(uint player)
		{
			return StatUpdateCodec.Build(player, new CharacterStatBlock { [CharacterStatId.Mount] = 0 });
		}

		/// <summary>An actor's cast at the player, beginning or landing.</summary>
		internal static byte[] BuildCast(uint handle, uint player, SceneCast cast, uint phase)
		{
			return BehaviorControlCenterCodec.Build(BehaviorAnimations.NpcMagicAttack(handle, player, cast.ActionId, phase, cast.SpellId, cast.Centiseconds, cast.Lead,
				cast.Lands ? NpcCastPhase.Complete : NpcCastPhase.Begin));
		}

		/// <summary>The player turned where they stand: a MoveTask rotate on their own handle.</summary>
		internal static byte[] BuildPlayerFace(uint player, Vector3 position, Quaternion facing)
		{
			return MoveTaskCodec.Build(new MoveTaskIIR(player, position, MoveTaskNodes.Rotate(position, facing)));
		}

		/// <summary>The camera script's start, naming the actors the script knows by their live handles.</summary>
		internal static byte[] BuildStartScript(uint player, QuestCutscene scene, IReadOnlyDictionary<string, uint> actors)
		{
			var parameters = scene.Actors.Where(a => a.ScriptParam != null)
				.Select(a => ScryScriptParam.Entity(a.ScriptParam!, QuestCutsceneCatalog.ActorEntityClass, actors[a.Key]))
				.ToList();
			var start = ScryScriptWithParamsCodec.Build(new ScryScriptWithParams(scene.ScryScriptId, parameters));
			return GameActionListCodec.Build(new GameActionListIIR(player, ScryScriptWithParamsCodec.StartTypeId, 0, start));
		}

		/// <summary>
		///     An actor's scripted walk: its legs, and the turn it ends on when it has one. A lone leg with no turn is sent
		///     as the path itself rather than a list of one (Mithrelle's walk back, a level 20-21 barbarian capture, frame
		///     101363).
		/// </summary>
		internal static byte[] BuildWalk(uint handle, SceneWalk walk)
		{
			if (walk.Legs.Length == 1 && walk.Then == null && !walk.EndsAtRest)
				return MoveTaskCodec.Build(new MoveTaskIIR(handle, walk.Legs[0].Points[0], MoveTaskNodes.ScriptedLeg(walk.Legs[0].Points, walk.Legs[0].Scalar)));

			var steps = walk.Legs.Select(l => MoveTaskNodes.ScriptedLeg(l.Points, l.Scalar)).ToList();
			if (walk.Then is { } then)
				steps.Add(MoveTaskNodes.ScriptedTurn(then.Position, then.Facing));
			else if (walk.EndsAtRest)
				steps.Add(MoveTaskNodes.BarePosition());
			return MoveTaskCodec.Build(new MoveTaskIIR(handle, walk.Legs[0].Points[0], MoveTaskNodes.Sequence(steps)));
		}

		/// <summary>The player dismounted: Mount 0, the one stat retail's <c>StatUpdate</c> carries.</summary>
		private static readonly CharacterStatBlock DismountStats = new() { [CharacterStatId.Mount] = 0 };

		/// <summary>
		///     The player's stance <c>Transition</c>: form 4 on slot 1, flags 0x18, the recharge and activation words, and
		///     the 20-byte tail opening with the stance pair.
		/// </summary>
		internal static byte[] BuildPlayerTransition(uint player, ScenePlayerTransition transition, uint phase)
		{
			return BehaviorControlCenterCodec.Build(BehaviorAnimations.Registration(player, (uint)BehaviorId.Transition, transition.ActionId, phase, 0x18, 0,
				field11: transition.Recharge, field12: transition.Activation, boundA: transition.FromStance, boundB: transition.ToStance));
		}

		/// <summary>Leaving a behaviour substate: BCC phase 0x0C with the substate id and nothing else.</summary>
		internal static byte[] BuildLeaveSubstate(uint player, uint substateId)
		{
			return BehaviorControlCenterCodec.Build(new BehaviorControlCenterIIR(player, LeaveSubstatePhase, 0, [], [], SubstateId: substateId));
		}

		/// <summary>The BCC phase that leaves a substate (BccIIR::ReadSubClass: 0x0B enters, 0x0C leaves).</summary>
		private const ushort LeaveSubstatePhase = 0x000C;

		/// <summary>A particle effect started for the player at a point, as one constructed game action.</summary>
		/// <summary>
		///     A <c>VisualLocation</c> game action on an actor: the frame is the actor's handle, the instance 0 and the seed
		///     the captured 9, as retail sends it.
		/// </summary>
		internal static byte[] BuildVisualLocation(uint handle, SceneVisualLocation visual)
		{
			return GameActionListCodec.Build(handle, new GameActionData(VisualLocationTypeId, 0, 0, visual.Values, GameActionDataCodec.CapturedSeed0x2f5), true);
		}

		/// <summary><c>e_Type_GC_GameAction_VisualLocation</c>.</summary>
		private const uint VisualLocationTypeId = 53228;

		internal static byte[] BuildParticle(uint player, SceneParticle particle, uint instanceId)
		{
			var tail = StartParticleEffectActionCodec.Build(new StartParticleEffectAction(particle.Effect, particle.Position));
			return GameActionListCodec.Build(new GameActionListIIR(player, StartParticleEffectActionCodec.TypeId, instanceId, tail));
		}

		/// <summary>A behaviour-control action on an actor (Arias giving in, behaviour 41413), in the registration form.</summary>
		internal static byte[] BuildBehavior(uint handle, uint behaviorId, uint phase)
		{
			return BehaviorControlCenterCodec.Build(BehaviorAnimations.Registration(handle, (uint)BehaviorId.BccAction, behaviorId, phase, 0x18, 0));
		}
	}
}
