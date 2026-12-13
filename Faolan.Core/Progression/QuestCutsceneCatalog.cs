using System.Collections.Immutable;
using System.Linq;
using System.Numerics;

namespace Faolan.Core.Progression
{
	/// <summary>
	///     The in-world quest cutscene: reaching a goal's spot offers the player a Play/Skip question, and playing it runs
	///     a client-side camera script over live NPCs that the server walks through a measured choreography.
	/// </summary>
	/// <remarks>
	///     The client names the mechanism in the question's token, <c>playorskip(N)|cutscenetrigger(2)|&lt;script&gt;</c>:
	///     a region script on the playfield fires a cutscene trigger, and the server asks before it plays. The sequence,
	///     retail's and ours:
	///     <list type="number">
	///         <item>s2c <c>ScryScriptIIR PlayOrSkipQuestion</c> - the token, and an id pair the answer echoes.</item>
	///         <item>c2s <c>PlayOrSkipResultPlay</c> (or <c>…Skip</c>), echoing the pair.</item>
	///         <item>
	///             The goal is satisfied on the answer, Play or Skip, and the quest completes and chains on as usual. The
	///             quest's staged NPCs leave the player's view with it, except the scene's actors, which stay until the
	///             scene ends.
	///         </item>
	///         <item>
	///             s2c <c>GameActionListIIR</c> <c>StartClientSideScryScriptWithParams</c>: the camera script, with the
	///             live handles of the actors the script names (<c>Guard=50000:&lt;handle&gt;;Arias=…</c>).
	///         </item>
	///         <item>
	///             The server's own timeline: the actors' MoveTasks, emotes, and <c>ScriptMessage</c>s the client script
	///             waits on. Some steps wait instead for a <c>ScriptMessage</c> from the client.
	///         </item>
	///         <item>The actors leave the player's view (<c>N3ToClientQuit</c>) once the scene is over.</item>
	///     </list>
	///     The subtitles are the client's: it asks for each line with <c>PlayStockphraseAsSubtitle</c>, answered from
	///     <c>StockPhrases</c>.
	///     <para>
	///         One scene is captured, and nothing generalises its numbers: the token, the script, the actors and every
	///         waypoint are per-scene content read off that one window, which is why this is a catalog of measured rows,
	///         in the shape <see cref="VistaCatalog" /> keeps its one vista. A second row needs a second capture.
	///     </para>
	/// </remarks>
	public static class QuestCutsceneCatalog
	{
		/// <summary>The entity class the script params name an actor under: the character class, 0xC350.</summary>
		public const uint ActorEntityClass = 50000;

		/// <summary>
		///     The client message that ends the Arias scene's confrontation and starts the escort off. Retail's client sends
		///     it about 18.5 s after "ApproachArias", once its camera has played the lines out.
		/// </summary>
		public const string WalkCue = "Walk";

		/// <summary>Every scene we hold measured data for, by the goal that triggers it.</summary>
		public static readonly ImmutableDictionary<uint, QuestCutscene> Scenes = new[]
		{
			AriasIsTaken()
		}.ToImmutableDictionary(s => s.GoalId);

		/// <summary>The cutscene goal <paramref name="goalId" /> plays, or null when it plays none.</summary>
		public static QuestCutscene? ForGoal(uint goalId) => Scenes.GetValueOrDefault(goalId);

		/// <summary>
		///     Paranoia (11176) "Sneak after Arias", night Tortage (4022): two Red Hand Sentries and their leader confront
		///     Arias on the harbour docks and lead him away. Every value below is from a level 1-10 barbarian capture,
		///     frames 68324-68773, timed from the client's Play answer (frame 68325).
		/// </summary>
		/// <remarks>
		///     The escort sentries walk bound in formation behind their leader from the moment they are streamed in; the
		///     capture shows them following him with no MoveTask of their own until the scene stops them. That binding is
		///     the scene's own (stored per type, it walked every sentry on the docks after its neighbour), so the scene
		///     binds them as it starts.
		/// </remarks>
		private static QuestCutscene AriasIsTaken()
		{
			const string arias = "Arias", guard = "Guard", left = "EscortLeft", right = "EscortRight";
			var formation = new Quaternion(0f, -0.7098511f, 0f, -0.7043518f); // the leader's heading, carried by both escort stops

			return new QuestCutscene("Arias is taken", 1763, 4022,
				"<remoteformat token=\"playorskip(44)|cutscenetrigger(2)|RogueAriasRegionScript\" category=\"50023\" key=\"vgTh8&#36;t3N@Xp?btx)4CW\" knubot=\"0\"  ></remoteformat>",
				7068282, 13037953, 144554,
				[
					// In the order the script's params name them: "Guard=…;Arias=…".
					new QuestCutsceneActor(guard, 9548, new Vector3(1081.19f, 148.71413f, 796.347f), "Guard"),
					new QuestCutsceneActor(arias, 8289, new Vector3(1098.71f, 148.39223f, 786.001f), "Arias"),
					new QuestCutsceneActor(left, 9548, new Vector3(1080.2955f, 148.74335f, 796.79425f), null),
					new QuestCutsceneActor(right, 9548, new Vector3(1081.2749f, 148.65912f, 795.35059f), null)
				],
				[
					// The script starts, Arias walks to the water, and the escort falls in behind its leader (frame 68480).
					new(null, 0.25f, new SceneStartScript()),
					new(null, 0.25f, new SceneWalk(arias,
					[
						new ScenePathLeg(1.2507944f, [new(1098.71f, 148.39223f, 786.001f), new(1098.59f, 148.40076f, 787.246f)]),
						new ScenePathLeg(1.809301f, [new(1098.59f, 148.925f, 787.246f), new(1098.15f, 148.925f, 788.998f), new(1097.13f, 148.925f, 790.708f)])
					], null)),
					new(null, 0.25f, new SceneFollow(left, guard, new Vector3(-1f, 0f, -3.5f), 0)),
					new(null, 0.25f, new SceneFollow(right, guard, new Vector3(1f, 0f, -3.5f), 1)),

					// The leader sets off down the dock (frame 68499).
					new(null, 1.26f, new SceneWalk(guard,
					[
						new ScenePathLeg(5.205804f, [new(1081.19f, 148.71413f, 796.347f), new(1084.63f, 148.58156f, 792.442f)]),
						new ScenePathLeg(3.8998284f, [new(1084.63f, 148.688f, 792.442f), new(1088.14f, 148.688f, 790.778f), new(1092.92f, 148.688f, 790.671f)])
					], null)),

					// Arias stops at the water and looks round (frames 68507).
					new(null, 2.60f, new SceneFace(arias, new Vector3(1097.13f, 148.66833f, 790.708f), new Quaternion(0f, -0.6171115f, 0f, 0.7868757f))),
					new(null, 2.60f, new SceneMessage("Stop")),
					new(null, 2.60f, new SceneEmote(arias, 62225, 240)),

					// The leader closes the last few steps and squares up to him (frame 68534).
					new(null, 7.66f, new SceneWalk(guard,
						[new ScenePathLeg(3.093898f, [new(1092.92f, 148.38864f, 790.671f), new(1095.83f, 148.46844f, 791.719f)])],
						new SceneFacing(new Vector3(1095.83f, 148.46844f, 791.719f), new Quaternion(0f, 0.91159f, 0f, 0.411099f)))),

					// Everyone turns to the confrontation (frame 68549).
					new(null, 9.49f, new SceneFace(arias, new Vector3(1097.13f, 148.66833f, 790.708f), new Quaternion(0f, -0.43938652f, 0f, 0.89829814f))),
					new(null, 9.49f, new SceneStop(left, new Vector3(1092.3379f, 148.38199f, 792.74615f), formation)),
					new(null, 9.49f, new SceneFace(left, new Vector3(1092.3379f, 148.38199f, 792.74615f), new Quaternion(0f, 0.8340816f, 0f, 0.551641f))),
					new(null, 9.49f, new SceneStop(right, new Vector3(1092.3223f, 148.37288f, 790.7462f), formation)),
					new(null, 9.49f, new SceneFace(right, new Vector3(1092.3223f, 148.37288f, 790.7462f), new Quaternion(0f, 0.7099109f, 0f, 0.7042915f))),
					new(null, 9.49f, new SceneFace(guard, new Vector3(1095.83f, 148.46844f, 791.719f), new Quaternion(0f, 0.8982982f, 0f, 0.43938643f))),
					new(null, 9.49f, new SceneMessage("ApproachArias")),

					// The client's "Walk": Arias gives in and the three lead him off along the dock (frames 68587-68588).
					new(WalkCue, 0f, new SceneBehavior(arias, 41413)),
					new(WalkCue, 0f, new SceneFollow(arias, guard, new Vector3(0f, 0f, -2.5f), 2)),
					new(WalkCue, 0f, new SceneFollow(left, guard, new Vector3(-1f, 0f, -3.5f), 0)),
					new(WalkCue, 0f, new SceneFollow(right, guard, new Vector3(1f, 0f, -3.5f), 1)),
					new(WalkCue, 0f, new SceneWalk(guard,
					[
						new ScenePathLeg(2.6873622f, [new(1095.83f, 148.46844f, 791.719f), new(1098.51f, 148.66406f, 791.75f)]),
						new ScenePathLeg(16.913372f,
							[new(1098.51f, 149.057f, 791.75f), new(1115.4f, 149.057f, 791.947f), new(1120.35f, 149.057f, 796.419f), new(1130.23f, 149.057f, 804.806f)])
					], null)),

					// Out of sight: retail quits all four 18.0 s after the "Walk" (frame 68773).
					new(WalkCue, 18.0f, new SceneEnd())
				]);
		}
	}

	/// <summary>One in-world quest cutscene, as the capture states it.</summary>
	/// <param name="Name">For logs and documentation.</param>
	/// <param name="GoalId">The goal whose reach triggers the scene; it is satisfied on the player's answer.</param>
	/// <param name="MapId">The playfield the scene and its actors are on.</param>
	/// <param name="PlayOrSkipToken">The question's remoteformat, verbatim.</param>
	/// <param name="QuestionIdType">The first half of the id pair the question carries and the answer echoes.</param>
	/// <param name="QuestionIdInstance">Its second half.</param>
	/// <param name="ScryScriptId">The client-side scry script the scene starts.</param>
	/// <param name="Actors">
	///     The NPCs the scene moves, found live by type and placement. The ones the script names are handed to it in this
	///     order.
	/// </param>
	/// <param name="Steps">The server's timeline.</param>
	public sealed record QuestCutscene(
		string Name,
		uint GoalId,
		uint MapId,
		string PlayOrSkipToken,
		uint QuestionIdType,
		uint QuestionIdInstance,
		uint ScryScriptId,
		ImmutableArray<QuestCutsceneActor> Actors,
		ImmutableArray<QuestCutsceneStep> Steps)
	{
		/// <summary>The client messages that cue steps, beyond the scene's start.</summary>
		public ImmutableArray<string> Cues => [.. Steps.Select(s => s.Cue).OfType<string>().Distinct()];
	}

	/// <summary>One NPC a scene moves.</summary>
	/// <param name="Key">The scene's own name for it, which every step uses.</param>
	/// <param name="NpcTemplateId">Its type.</param>
	/// <param name="SpawnPosition">Its placement, which picks it out among the placements of its type.</param>
	/// <param name="ScriptParam">The name the client script knows it by, or null when the script does not name it.</param>
	public sealed record QuestCutsceneActor(string Key, uint NpcTemplateId, Vector3 SpawnPosition, string? ScriptParam);

	/// <summary>One step of a scene's timeline.</summary>
	/// <param name="Cue">The client message the step waits for, or null for the start of the scene.</param>
	/// <param name="AtSeconds">How long after its cue it runs.</param>
	/// <param name="Action">What it does.</param>
	public sealed record QuestCutsceneStep(string? Cue, float AtSeconds, SceneAction Action);

	/// <summary>What a scene step does.</summary>
	public abstract record SceneAction;

	/// <summary>Starts the scene's client-side script, naming its actors' live handles.</summary>
	public sealed record SceneStartScript : SceneAction;

	/// <summary>
	///     An actor walks a list of path legs, then optionally turns. Each leg carries its own trailer scalar as retail
	///     wrote it, which is not a value the points recompute.
	/// </summary>
	public sealed record SceneWalk(string Actor, ImmutableArray<ScenePathLeg> Legs, SceneFacing? Then) : SceneAction;

	/// <summary>One path leg: its trailer scalar and its points, the first being where the leg starts.</summary>
	public sealed record ScenePathLeg(float Scalar, ImmutableArray<Vector3> Points);

	/// <summary>A stand-and-face: where to stand and which way to look.</summary>
	public sealed record SceneFacing(Vector3 Position, Quaternion Facing);

	/// <summary>An actor turns where it stands.</summary>
	public sealed record SceneFace(string Actor, Vector3 Position, Quaternion Facing) : SceneAction;

	/// <summary>An actor walking in formation is stopped.</summary>
	public sealed record SceneStop(string Actor, Vector3 Position, Quaternion Facing) : SceneAction;

	/// <summary>An actor is bound in formation behind another, at an offset and a slot.</summary>
	public sealed record SceneFollow(string Actor, string Leader, Vector3 Offset, uint Slot) : SceneAction;

	/// <summary>An actor plays an emote for its own length.</summary>
	public sealed record SceneEmote(string Actor, uint AnimationId, uint DurationCentiseconds) : SceneAction;

	/// <summary>An actor runs a behaviour-control action.</summary>
	public sealed record SceneBehavior(string Actor, uint BehaviorId) : SceneAction;

	/// <summary>A <c>ScriptMessage</c> to the client script.</summary>
	public sealed record SceneMessage(string Text) : SceneAction;

	/// <summary>The scene is over: its actors leave the player's view and go home.</summary>
	public sealed record SceneEnd : SceneAction;
}
