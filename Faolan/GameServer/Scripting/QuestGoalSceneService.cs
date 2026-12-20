using System;
using System.Linq;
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
	/// </remarks>
	public sealed class QuestGoalSceneService(WorldSimulation sim, TeleportService teleport, ILogger logger)
	{
		/// <summary>How far from the player the event's NPC may stand and still be the one the scene is about.</summary>
		internal const float NpcMatchRange = 30f;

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
