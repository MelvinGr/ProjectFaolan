using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Enums;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.Dialogue;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Network.Constants;
using Faolan.Core.Progression;
using Faolan.GameServer.World;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.Scripting
{
	/// <summary>
	///     The scenes a dialogue line starts rather than a Play/Skip question (<see cref="QuestCutscene.Dialogue" />), and the
	///     steps only they use: the client's <c>CinematicTransition</c> as a cue, the deferred window close, world-object
	///     changes, and actors that fight, die and are let go.
	/// </summary>
	/// <remarks>
	///     The order, Kira's Crypt's: the line's text and its <c>SendScryEvent</c> go out with the answer
	///     (<see cref="BuildScryEvent" />), <c>QuestProgressionService</c> solves the goal (whose visibility refresh streams
	///     the actors the goal reveals), then <see cref="PlayFromDialogue" /> holds the actors and starts the timeline. The
	///     dialogue's own close waits for the client's camera (<see cref="SceneCloseDialogue" />).
	///     <para>
	///         A <c>CinematicTransition</c> during such a scene is the scene's (<see cref="OnCinematic" />), never the login
	///         handshake's: the listener routes it here before its entry-mode switch, so a mid-game transition does not
	///         re-arm the post-0x205F follow-up.
	///     </para>
	/// </remarks>
	public sealed partial class QuestCutsceneService
	{
		// The per-run state of a scene that needs one: what has fired, what is held, who was let go. Keyed like _live.
		private readonly ConcurrentDictionary<QuestCutsceneRun, SceneState> _states = new();

		/// <summary>
		///     Starts <paramref name="scene" /> from its dialogue line, once the line's goal is solved. False when it cannot
		///     cast its actors here (the caller then closes the window itself), or another scene is playing.
		/// </summary>
		/// <param name="closeDialogue">Sends the line's own window close, which the scene sends when the camera takes over.</param>
		public bool PlayFromDialogue(INetworkClient client, QuestCutscene scene, Func<Task> closeDialogue)
		{
			if (client.Session.QuestCutscene is { Playing: true } playing)
			{
				logger.LogInformation("Cutscene: '{Scene}' is not played for {Player} while '{Playing}' plays.", scene.Name, client.Session.Character.Name, playing.Scene.Name);
				return false;
			}

			if (client.Session.QuestCutscene?.Scene == scene)
				client.Session.QuestCutscene = null; // the arm is spent either way

			if (HoldActors(client, scene) is not { } actors)
			{
				logger.LogInformation("Cutscene: '{Scene}' for {Player} has no free cast here; the goal is solved without it.", scene.Name, client.Session.Character.Name);
				return false;
			}

			var run = new QuestCutsceneRun(scene, actors);
			_states[run] = new SceneState(closeDialogue);
			client.Session.QuestCutscene = run;
			Begin(client);
			if (!_live.ContainsKey(run))
			{
				// Begin found no anchor: give the actors back rather than hold them for a scene that never runs.
				_states.TryRemove(run, out _);
				client.Session.QuestCutscene = null;
				var zone = sim.PlayerWorldEntity(client) is { } player ? sim.World.ZoneForEntity(player) : null;
				foreach (var handle in actors.Values)
				{
					if (zone?.TryGet(handle, out var npc) == true)
						npc.InScene = false;
				}

				return false;
			}

			logger.LogInformation("Cutscene: {Player}'s line started '{Scene}'.", client.Session.Character.Name, scene.Name);
			return true;
		}

		/// <summary>
		///     The client's <c>CinematicTransition</c>: true when a playing scene takes it as a cue, in which case nothing
		///     else may act on it.
		/// </summary>
		public bool OnCinematic(INetworkClient client, bool entering)
		{
			if (client.Session.QuestCutscene is not { Playing: true } run || !_live.TryGetValue(run, out var anchor))
				return false;

			var cue = entering ? QuestCutsceneCatalog.CinematicEnterCue : QuestCutsceneCatalog.CinematicLeaveCue;
			if (!run.Scene.Cues.Contains(cue))
				return false;

			logger.LogInformation("Cutscene: {Player}'s client {Direction} the cinematic in '{Scene}'.", client.Session.Character.Name, entering ? "entered" : "left",
				run.Scene.Name);
			Fire(client, run, anchor, cue); // the player's packet is on its zone's loop, which is the actors' too
			return true;
		}

		// Runs a cue's steps; a scene with state runs each cue once, so a client cue and its fallback cannot both play it.
		private void Fire(INetworkClient client, QuestCutsceneRun run, WorldEntity anchor, string cue)
		{
			if (_states.TryGetValue(run, out var state) && !state.Fired.Add(cue))
				return;
			Schedule(client, run, anchor, cue);
		}

		// The state of a run that is ending, taken out of the map.
		private SceneState? EndState(QuestCutsceneRun run)
		{
			return _states.TryRemove(run, out var state) ? state : null;
		}

		private async Task<bool> RunDialogueSceneStep(INetworkClient client, QuestCutsceneRun run, WorldEntity anchor, Zone zone, SceneAction action)
		{
			WorldEntity Actor(string key) => zone.TryGet(run.Actors[key], out var npc)
				? npc
				: throw new InvalidOperationException($"cutscene '{run.Scene.Name}' lost its actor {key}");

			var state = _states.GetValueOrDefault(run);
			switch (action)
			{
				case SceneStartScriptGroup group:
				{
					await ToPlayer(client, ScryScriptCodec.Build(client.Session.Character.Id, group.GroupId * 2)); // the builder takes the zigzag wire value
					return true;
				}

				case SceneFallbackCue fallback:
				{
					if (state != null && !state.Fired.Contains(fallback.Cue))
						logger.LogInformation("Cutscene: {Player}'s client never sent '{Cue}' in '{Scene}'; going on without it.", client.Session.Character?.Name, fallback.Cue,
							run.Scene.Name);
					Fire(client, run, anchor, fallback.Cue);
					return true;
				}

				case SceneCloseDialogue:
				{
					if (state?.TakeClose() is { } close)
						await close();
					return true;
				}

				case ScenePlayerBoundTransition transition:
				{
					if (sim.PlayerWorldEntity(client) is { } player)
						await ToPlayerAndWatchers(client, zone, player,
							BehaviorControlCenterCodec.Build(SceneBehaviors.Transition(player.Handle, transition.BehaviorId, player.NextBehaviorPhase(), transition.ActivationTime,
								transition.BoundA, transition.BoundB)));
					return true;
				}

				case SceneTransition transition:
				{
					var npc = Actor(transition.Actor);
					await ToViewers(zone, npc,
						BehaviorControlCenterCodec.Build(SceneBehaviors.Transition(npc.Handle, transition.BehaviorId, npc.NextBehaviorPhase(), transition.ActivationTime, transition.BoundA,
							transition.BoundB)));
					return true;
				}

				case SceneHeldEmote emote:
				{
					var npc = Actor(emote.Actor);
					var phase = npc.NextBehaviorPhase();
					if (state != null)
						state.HeldEmotes[emote.Actor] = (emote.AnimationId, phase);
					await ToViewers(zone, npc, BehaviorControlCenterCodec.Build(SceneBehaviors.EmoteHeld(npc.Handle, emote.AnimationId, phase)));
					return true;
				}

				case SceneObjectAnimation animation:
				{
					if (SceneObject(client, zone, animation.WorldObjectId) is { } obj)
						await ToPlayer(client, BuildObjectAnimation(obj.Handle, obj.SubOpcode, animation.Animation));
					return true;
				}

				case SceneObjectCollision collision:
				{
					if (SceneObject(client, zone, collision.WorldObjectId) is { } obj)
						await ToPlayer(client, BuildObjectCollision(obj.Handle, obj.SubOpcode, collision.KdTree));
					return true;
				}

				case SceneHealth health:
				{
					var npc = Actor(health.Actor);
					// The step's value is the raw wire stat (retail's Raboz drops to raw 1, a hundredth of a point), which
					// the display-unit vitals cannot hold: they keep the lowest live value instead.
					npc.Vitals.Health = Math.Min(Math.Max(health.Health / 100, 1), npc.Vitals.MaxHealth);
					await ToViewers(zone, npc, BuildHealth(npc.Handle, health.Health));
					return true;
				}

				case SceneLookAt look:
				{
					var npc = Actor(look.Actor);
					var target = look.Target is { } key ? Actor(key).Handle : 0;
					npc.FacingTargetHandle = target == 0 ? null : target;
					await ToViewers(zone, npc, BuildLookAt(npc.Handle, target));
					return true;
				}

				case SceneApproach approach:
				{
					var npc = Actor(approach.Actor);
					await ToViewers(zone, npc, BuildApproach(npc.Handle, npc.Position, Actor(approach.Target).Handle));
					return true;
				}

				case SceneSwing swing:
				{
					var npc = Actor(swing.Actor);
					await ToViewers(zone, npc, BuildSwing(npc.Handle, Actor(swing.Target).Handle, swing, npc.NextBehaviorPhase()));
					return true;
				}

				case SceneScriptedDeath death:
				{
					var npc = Actor(death.Actor);
					if (npc.IsDead)
						return true;

					// Retail's order (frame 63860): the held emote is cut off, the target dropped, the body stopped where it
					// stands, then the death. No damage record: the health it had left simply ends.
					if (state != null && state.HeldEmotes.Remove(death.Actor, out var held))
						await ToViewers(zone, npc, BehaviorControlCenterCodec.Build(SceneBehaviors.EmoteAbort(npc.Handle, held.Animation, held.Phase, death.AbortAnimRandom)));
					npc.FacingTargetHandle = null;
					await ToViewers(zone, npc, LookAtCodec.Build(LookAts.DropTarget(npc.Handle)));
					await ToViewers(zone, npc, MoveTaskCodec.Build(DeathSequence.Pose(npc.Handle, npc.Position)));
					await ToViewers(zone, npc, BuildScriptedDeath(npc.Handle, npc.DeathBehaviorId, npc.NextBehaviorPhase(), npc.DeathActivationTime));
					npc.Vitals.Health = 0;
					npc.MarkDead();
					logger.LogInformation("Cutscene: {Actor} dies by script in '{Scene}'.", death.Actor, run.Scene.Name);
					return true;
				}

				case SceneReleaseHostile release:
				{
					// The scene lets it go with the player as the one it remembers fighting, so the world tick's own aggro
					// takes it from here: hate list, weapon drawn, the chase and the swings (frames 63858-63878).
					var npc = Actor(release.Actor);
					state?.Released.Add(release.Actor);
					npc.InScene = false;
					npc.FormationBoundTo = null;
					if (sim.PlayerWorldEntity(client) is { } player)
					{
						npc.LastAttackerHandle = player.Handle;
						npc.LastCombatAt = DateTimeOffset.UtcNow;
					}

					logger.LogInformation("Cutscene: {Actor} leaves '{Scene}' and turns on {Player}.", release.Actor, run.Scene.Name, client.Session.Character?.Name);
					return true;
				}

				default:
					return false;
			}
		}

		// A world object of the scene, by its row, when the scene's player has it: a visual change for an object the client
		// was never streamed would land on nothing.
		private static LiveWorldObject? SceneObject(INetworkClient client, Zone zone, uint worldObjectId)
		{
			var obj = zone.WorldObjects.FirstOrDefault(o => o.Row.Id == worldObjectId);
			return obj != null && client.Session.Character != null ? obj : null;
		}

		/// <summary>The <c>SendScryEvent</c> a dialogue line fires: the event on the player, framed on the NPC who says it.</summary>
		internal static byte[] BuildScryEvent(uint npcHandle, uint player, string eventString, uint instance)
		{
			var tail = ScryEventActionCodec.Build(new ScryEventAction(eventString, ScryEventActionCodec.CapturedKey39, EntityClass.Character, player));
			return GameActionListCodec.Build(new GameActionListIIR(npcHandle, ScryEventActionCodec.TypeId, instance, tail));
		}

		/// <summary>A world object takes a new base animation.</summary>
		internal static byte[] BuildObjectAnimation(uint handle, uint objectClass, string animation)
		{
			return SimpleDynelVisualChangeCodec.Build(SimpleDynelVisualChanges.SetBaseAnim(WorldObjectColumns.TypeTagForClass(objectClass), handle, animation));
		}

		/// <summary>A world object's collision set to a kd-tree, 0 for none.</summary>
		internal static byte[] BuildObjectCollision(uint handle, uint objectClass, uint kdTree)
		{
			return SimpleDynelVisualChangeCodec.Build(SimpleDynelVisualChanges.SetKdTree(WorldObjectColumns.TypeTagForClass(objectClass), handle, kdTree));
		}

		/// <summary>An actor's current health, alone.</summary>
		internal static byte[] BuildHealth(uint handle, uint rawHealth)
		{
			return StatUpdateCodec.Build(handle, new CharacterStatBlock().SetRaw(CharacterStatId.HealthCurrent, rawHealth));
		}

		/// <summary>An actor looking at another, or dropping its target for 0.</summary>
		internal static byte[] BuildLookAt(uint handle, uint target)
		{
			return LookAtCodec.Build(target == 0 ? LookAts.DropTarget(handle) : LookAts.Select(handle, target));
		}

		/// <summary>An actor turning to and closing on another where it stands.</summary>
		internal static byte[] BuildApproach(uint handle, System.Numerics.Vector3 at, uint target)
		{
			return MoveTaskCodec.Build(new MoveTaskIIR(handle, at, MoveTaskNodes.ApproachTarget(target)));
		}

		/// <summary>An actor's swing at another, with the scene's result codes and no damage.</summary>
		internal static byte[] BuildSwing(uint attacker, uint victim, SceneSwing swing, uint counter)
		{
			var result = new BehaviorAcks.HitResult(victim, 0, swing.ResultType, swing.ResultK1, swing.ResultK2, Outcome: swing.ResultOutcome);
			return BehaviorControlCenterCodec.Build(SceneBehaviors.UnarmedSwing(attacker, victim, swing.SwingId, counter, swing.RechargeTime, swing.ActivationTime, result));
		}

		/// <summary>The death of an actor the scene kills: its type's death animation at its own length.</summary>
		internal static byte[] BuildScriptedDeath(uint handle, uint deathBehaviorId, uint counter, uint? activationTime)
		{
			return BehaviorControlCenterCodec.Build(DeathSequence.Bcc(handle, deathBehaviorId, counter, activationTime));
		}

		private sealed class SceneState(Func<Task>? close)
		{
			private Func<Task>? _close = close;

			/// <summary>The cues that have run.</summary>
			public HashSet<string> Fired { get; } = [];

			/// <summary>Each actor's held emote and the phase it began on, which its abort repeats.</summary>
			public Dictionary<string, (uint Animation, uint Phase)> HeldEmotes { get; } = [];

			/// <summary>The actors the scene has let go of.</summary>
			public HashSet<string> Released { get; } = [];

			/// <summary>The dialogue close, once: whoever takes it sends it.</summary>
			public Func<Task>? TakeClose()
			{
				var close = _close;
				_close = null;
				return close;
			}
		}
	}
}
