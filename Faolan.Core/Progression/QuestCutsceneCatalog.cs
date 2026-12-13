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
	///         Nothing generalises a scene's numbers: the token, the script, the actors, every waypoint and, where the
	///         server's own region script decides it, the spot that asks are per-scene content read off one capture
	///         window, which is why this is a catalog of measured rows, in the shape <see cref="VistaCatalog" /> keeps
	///         its one vista. A new row needs a capture of its scene.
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

		/// <summary>
		///     The client message that ends the Ulric and Quesado scene: its script sends it once Quesado's last line has
		///     played, about 73.5 s after the Play answer.
		/// </summary>
		public const string LeaveCue = "Leave";

		/// <summary>Every scene we hold measured data for, by the goal that triggers it.</summary>
		public static readonly ImmutableDictionary<uint, QuestCutscene> Scenes = new[]
		{
			AriasIsTaken(),
			UlricAndQuesado()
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

		/// <summary>
		///     The Traitor (11179) "Eavesdrop on Quesado", night Tortage (4022): from a balcony above the alley the player
		///     overhears Ulric and Quesado fall out over Strom's money. Every value below is from a level 1-10 barbarian
		///     capture, frames 73966-74413, timed from the client's Play answer (frame 74143).
		/// </summary>
		/// <remarks>
		///     The server moves nobody: the two stand on their placements, and the client's camera script and subtitles are
		///     the whole scene. The server stops the player and turns them toward the alley as the script starts (frame
		///     74182), and quits Ulric and Quesado 3.24 s after the client's "Leave" (frame 74406; Quesado follows 1.2 s
		///     later in the capture, both here).
		///     <para>
		///         The ask is not the goal's 40-unit marker circle. No client trigger volume covers the spot, so it is the
		///         server's region script, and the capture bounds it: the question went out the moment the player stepped
		///         off the ladder onto the balcony at (970.9, 163.4, 667.5), while the roof above, 5.9 units from there,
		///         and the alley below never asked. The setup, the scene's asset preload and a short client cinematic, went
		///         out 18 s earlier, as the player crossed from 13.1 to 12.4 units of that spot on the roof.
		///     </para>
		/// </remarks>
		private static QuestCutscene UlricAndQuesado()
		{
			const string ulric = "Ulric", quesado = "Quesado";
			var balcony = new Vector3(970.8961f, 163.37308f, 667.4793f);

			return new QuestCutscene("Ulric and Quesado", 1767, 4022,
				"<remoteformat token=\"playorskip(36)|setup(2)|UlricAndQuesado\" category=\"50023\" key=\"P?&#36;MLl/6H@Gj8&#39;0dxJWz\" knubot=\"0\"  ></remoteformat>",
				7068269, 13094238, 144807,
				[
					// In the order the script's params name them: "Ulric=…;Quesado=…".
					new QuestCutsceneActor(ulric, 8068, new Vector3(960.779f, 153.75566f, 670.793f), "Ulric"),
					new QuestCutsceneActor(quesado, 5642, new Vector3(959.107f, 153.72246f, 670.389f), "Quesado")
				],
				[
					// The script starts, and the player is stopped and turned toward the alley (frames 74177-74182).
					new(null, 0.1f, new SceneStartScript()),
					new(null, 0.1f, new ScenePlayerStop()),
					new(null, 0.1f, new ScenePlayerFace(new Quaternion(0f, -0.62307298f, 0f, 0.78216362f))),

					// The client's "Leave": the two leave the player's view (frame 74406).
					new(LeaveCue, 3.24f, new SceneEnd())
				])
			{
				// Retail asked 36 ms after the first position the player sent standing on the thatch at the ladder's foot
				// (f74141, then the question at f74142); none of the ladder's own positions above it, the last 2.1 units
				// across at the foot (f74131), and not the step off it 0.8 units up (f74132), was asked.
				Trigger = new SceneTrigger(balcony, 1.5f, 0.5f),
				Setup = new SceneSetup(balcony, 12.75f,
					"<remoteformat token=\"playorskip(52)|setup(2)|UlricAndQuesado\" category=\"50023\" key=\"YcR+y!gP^0/&#36;]valnK!6\" knubot=\"0\"  ></remoteformat>",
					7068269, 13093209, 3737422)
			};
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

		/// <summary>
		///     Where the question is asked, when the server's region script measures it rather than the goal's marker
		///     circle; null for the marker.
		/// </summary>
		public SceneTrigger? Trigger { get; init; }

		/// <summary>The scene's setup, sent once as the player draws near the trigger, or null for none.</summary>
		public SceneSetup? Setup { get; init; }
	}

	/// <summary>
	///     A short upright cylinder the player must be inside: the measured spot, how far across from it still counts
	///     (<paramref name="Radius" />), and how far above or below (<paramref name="HalfHeight" />). The height bound is
	///     what keeps a ladder that passes over the spot from asking while the player is still on it.
	/// </summary>
	public sealed record SceneTrigger(Vector3 Center, float Radius, float HalfHeight);

	/// <summary>
	///     A scene's setup: the <c>ScryScriptIIR PreloadAssets</c> with its own remoteformat and id pair, then the client
	///     script group it starts (<c>StartScriptGroupOnClient</c>), sent once when the player is within
	///     <paramref name="Radius" /> of <paramref name="Center" /> while the goal is open. <paramref name="ScriptGroupId" /> is
	///     the group id as the timeline names it; the wire carries it zigzag-encoded.
	/// </summary>
	public sealed record SceneSetup(Vector3 Center, float Radius, string PreloadToken, uint PreloadIdType, uint PreloadIdInstance, uint ScriptGroupId);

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

	/// <summary>The player is stopped where they stand, facing as they were.</summary>
	public sealed record ScenePlayerStop : SceneAction;

	/// <summary>The player is turned where they stand.</summary>
	public sealed record ScenePlayerFace(Quaternion Facing) : SceneAction;

	/// <summary>An actor runs a behaviour-control action.</summary>
	public sealed record SceneBehavior(string Actor, uint BehaviorId) : SceneAction;

	/// <summary>A <c>ScriptMessage</c> to the client script.</summary>
	public sealed record SceneMessage(string Text) : SceneAction;

	/// <summary>The scene is over: its actors leave the player's view and go home.</summary>
	public sealed record SceneEnd : SceneAction;
}
