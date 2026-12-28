using System.Collections.Generic;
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
	///         A scene with a <see cref="QuestCutscene.Dialogue" /> trigger asks nothing. Reaching its goal only arms it,
	///         and an NPC's dialogue answer plays it: the scry event, the goal's completion, then a client script group
	///         whose <c>CinematicTransition</c> enter and leave are the timeline's cues (<see cref="CinematicEnterCue" />,
	///         <see cref="CinematicLeaveCue" />).
	///     </para>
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

		/// <summary>
		///     The client script group Nadini's "What do the gods whisper, prophetess?" starts, which plays the Visions
		///     scene: the timeline's id (the wire carries it zigzag-encoded, 6545996).
		/// </summary>
		public const uint VisionsScriptGroupId = 3272998;

		/// <summary>
		///     The cue a scene step waits on to run when the client reports entering its cinematic
		///     (<c>CinematicTransition</c> with <c>bEntering</c> 1). Not a string the client sends: the angle brackets keep
		///     it out of the <c>ScriptMessage</c> cues.
		/// </summary>
		public const string CinematicEnterCue = "<cinematic enter>";

		/// <summary>The cue for the client leaving its cinematic (<c>CinematicTransition</c> with <c>bEntering</c> 0).</summary>
		public const string CinematicLeaveCue = "<cinematic leave>";

		/// <summary>The client script group Kira's Crypt starts (<c>StartScriptGroupOnClient</c>, frame 63763).</summary>
		public const uint KirasCryptScriptGroup = 1109669;

		/// <summary>Every scene we hold measured data for, by the goal that triggers it.</summary>
		public static readonly ImmutableDictionary<uint, QuestCutscene> Scenes = new[]
		{
			AriasIsTaken(),
			UlricAndQuesado(),
			Visions(),
			ForTheKing(),
			KirasCrypt(),
			UlfheoinnsBlessing()
		}.ToImmutableDictionary(s => s.GoalId);

		/// <summary>
		///     The scene a dialogue line starts: one whose <see cref="QuestCutscene.Dialogue" /> names this NPC type and one of
		///     the screens the line shows, or null.
		/// </summary>
		public static QuestCutscene? ForDialogue(uint npcTemplateId, IEnumerable<uint> screenIds)
		{
			var screens = screenIds as IReadOnlyCollection<uint> ?? [.. screenIds];
			return Scenes.Values.FirstOrDefault(s => s.Dialogue is { } d && d.NpcTemplateId == npcTemplateId && screens.Contains(d.ScreenId));
		}

		/// <summary>
		///     The goal whose solving brings the placement of <paramref name="npcTemplateId" /> at <paramref name="position" />
		///     on <paramref name="mapId" /> into the world (<see cref="QuestCutsceneActor.ShowsFromGoal" />), or null. A
		///     placement is the actor's when it stands within <paramref name="radius" /> of the actor's spawn.
		/// </summary>
		public static uint? RevealingGoal(uint mapId, uint npcTemplateId, Vector3 position, float radius)
		{
			return Scenes.Values.Where(s => s.MapId == mapId)
				.FirstOrDefault(s => s.Actors.Any(a => a.ShowsFromGoal && a.NpcTemplateId == npcTemplateId && Vector3.DistanceSquared(a.SpawnPosition, position) <= radius * radius))
				?.GoalId;
		}

		/// <summary>Whether <paramref name="cue" /> is one of the cinematic cues, which only the client's transition fires.</summary>
		public static bool IsCinematicCue(string? cue) => cue is CinematicEnterCue or CinematicLeaveCue;

		/// <summary>The cutscene goal <paramref name="goalId" /> plays, or null when it plays none.</summary>
		public static QuestCutscene? ForGoal(uint goalId) => Scenes.GetValueOrDefault(goalId);

		/// <summary>The scenes asked on using world object <paramref name="worldObjectId" /> (<see cref="QuestCutscene.TriggerWorldObjectId" />).</summary>
		public static IEnumerable<QuestCutscene> ForUseObject(uint worldObjectId) => Scenes.Values.Where(s => s.TriggerWorldObjectId == worldObjectId);

		/// <summary>
		///     The cutscene a dialogue answer starts: option <paramref name="optionId" /> picked on screen
		///     <paramref name="fromNodeId" />, or null when that answer starts none.
		/// </summary>
		public static QuestCutscene? ForDialogue(uint fromNodeId, uint optionId) =>
			Scenes.Values.FirstOrDefault(s => s.DialogueTrigger is { } t && t.OptionId == optionId && (t.FromNodeId == fromNodeId || t.AlsoFromNodeIds?.Contains(fromNodeId) == true));

		/// <summary>
		///     The last of Conarch Village by night (19287, map 1011): Ulfheoinn speaks of his blessing and takes the wolf's
		///     shape, and the fight follows (<c>ConarchNight</c>). From a level 41 barbarian capture, frames 102248-102553,
		///     timed from the Play answer (frame 102249).
		/// </summary>
		private static QuestCutscene UlfheoinnsBlessing()
		{
			const string ulfheoinn = "Ulfheoinn", growls = "sound_werewolf_growls";
			return new QuestCutscene("Ulfheoinn's blessing", 13908, ConarchNightCatalog.Map,
				"<remoteformat token=\"playorskip(27)|bossevent(13)|HalloweenConarchVillageEventController\" category=\"50023\" key=\"N-]Alx(_dk(x/Q&#39;cWDFE\" knubot=\"0\"  ></remoteformat>",
				8034252, 12911828, 0,
				[new QuestCutsceneActor(ulfheoinn, 21627, new Vector3(174.88057f, 97.37845f, 457.8592f), null)],
				[
					new(null, 0.1f, new SceneStartGroup(4998010)),
					new(null, 0.1f, new SceneActorMessage("StartCutscene", ulfheoinn)),
					new(null, 0.1f, new SceneEmote(ulfheoinn, 42120, 500)),
					new(null, 0.1f, new SceneEffect(ulfheoinn, growls)),
					new(null, 6.9f, new SceneEmote(ulfheoinn, 42145, 1020)),
					new(null, 17.8f, new SceneCast(ulfheoinn, 177217, 4995505, 400, 45, false)),
					new(null, 17.8f, new SceneEffect(ulfheoinn, growls)),
					new(null, 21.8f, new SceneCast(ulfheoinn, 177217, 4995505, 400, 45, true)),
					new(null, 27.4f, new SceneActorMessage("EndCutscene", ulfheoinn)),
					new(null, 27.5f, new SceneEnd())
				]);
		}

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

		/// <summary>
		///     Visions (11186) "Talk to Nadini", night Tortage (4022): the prophetess shows the player Strom finding the
		///     medallion. Every value below is from a level 20-21 barbarian capture, frames 86042-86308, timed from the
		///     client's Play answer (frame 86046).
		/// </summary>
		/// <remarks>
		///     Asked from Nadini's dialogue, not from a spot: the answer "What do the gods whisper, prophetess?" (LDB
		///     50001:5654) on her screen 3331887555 starts client script group 3272998 instead of serving the next screen,
		///     the client reports "NadiniVisionsStarted" once its script runs, and that is when the question goes out. The
		///     dialogue window stays open under the camera; the next screen's answers (node 3816096916, "Strom found the
		///     medallion.") go out 0.091 s after the client's "NadiniVisionsCamDone".
		///     <para>
		///         Retail solves goal 1774 86 s after the answer, on a later screen's <c>{resolvegoal}</c>, which the stored
		///         dialogue does not carry; here the answer solves it, as for every scene. Talking to Nadini does not, since
		///         that would complete the quest before the question is reachable. Nadini is turned but never moved or quit. Strom has no placement: he is spawned
		///         for the scene from his type (14163) and quit on the client's "NadiniVisionsKillStrom".
		///     </para>
		///     <para>
		///         No capture holds a Skip for this scene. A Skip resumes the dialogue at once and stops the scene's music,
		///         the two things the client is left waiting on; both are inferred.
		///     </para>
		/// </remarks>
		private static QuestCutscene Visions()
		{
			const string nadini = "Nadini", strom = "Strom";
			const string stromWalk = "NadiniVisionsStromWalk", killStrom = "NadiniVisionsKillStrom", camDone = "NadiniVisionsCamDone";
			const uint answersAfterTheVision = 3816096916; // "Strom found the medallion." | "Goodbye!"
			var nadiniSpot = new Vector3(1026.98633f, 161.13586f, 669.5564f);

			return new QuestCutscene("Visions", 1774, 4022,
				"<remoteformat token=\"playorskip(30)|nadinivision(5)|NadiniFix\" category=\"50023\" key=\"gT2k#Q.uc#qkzFf9Kh9n\" knubot=\"0\"  ></remoteformat>",
				1320518, 2334930, 0,
				[
					new QuestCutsceneActor(nadini, 806, nadiniSpot, null)
				],
				[
					// Nadini turns to the vision, the client script is handed her, and the player is dismounted (f86047-f86050).
					new(null, 0.076f, new SceneFace(nadini, nadiniSpot, new Quaternion(0f, 0.64278764f, 0f, 0.76604444f))),
					new(null, 0.076f, new SceneActorMessage("StartVisionsAction", nadini)),
					new(null, 0.085f, new ScenePlayerDismount()),

					// Strom appears in the vision, and the script is handed him (f86067, f86072).
					new(null, 5.095f, new SceneSpawn(strom, 14163, new Vector3(1033.80005f, 161.27446f, 670.70001f), new Quaternion(0f, 0.77714586f, 0f, -0.6293205f))),
					new(null, 5.095f, new SceneBehavior(strom, 41413)),
					new(null, 5.110f, new SceneActorMessage("StromInfo", strom)),

					// He walks, finds the medallion, and is gone (f86201, f86254).
					new(stromWalk, 7.088f, new SceneEmote(strom, 167861, 1784)),
					new(killStrom, 0.080f, new SceneQuit(strom)),

					// The camera hands back to the dialogue, and the music stops 10 s on (f86276, f86308).
					new(camDone, 0.091f, new SceneResumeDialogue(answersAfterTheVision)),
					new(camDone, 10.089f, new SceneMessage("StopNadinisVisionsBGM")),
					new(camDone, 10.089f, new SceneEnd())
				])
			{
				// The answer 76 ms before the script group (f86042, f86043); the question 76 ms after the client's report (f86044, f86045).
				// Her greeting's next screen (734490884) offers the same question; retail was only seen asking it one screen on.
				DialogueTrigger = new SceneDialogueTrigger(11186, 3331887555, 5654, VisionsScriptGroupId, "NadiniVisionsStarted", [734490884]),
				ReturnsActorsHome = false,
				SkipSteps = [new SceneResumeDialogue(answersAfterTheVision), new SceneMessage("StopNadinisVisionsBGM")]
			};
		}

		/// <summary>
		///     For the King (12564) "Replace virgin blood with Casilda's", Tortage Volcano (4015): the player pours Casilda's
		///     blood on the altar's supply, hides as Mithrelle comes for it and takes it to the altar, and the volcano
		///     erupts. Every value below is from a level 20-21 barbarian capture, frames 101208-102454, timed from the
		///     client's Play answer (frame 101218) or from the client message that cues the step.
		/// </summary>
		/// <remarks>
		///     The question is asked on the <b>use</b> of the blood supply, world object 2249715934, 16 ms after the use's
		///     echo, not on a reach: its token says so (<c>artifactused(3)</c>). The scene names no actor to a script and
		///     starts none; the volcano's client script group runs from the zone's entry, and the server answers its
		///     <c>ScriptMessage</c> cues. Two actors move: Mithrelle, held as usual, and the player, whom the server dismounts,
		///     puts on the scene's spot (<c>PlayerSwitch</c>), walks and animates. Mithrelle leaves the player's view on
		///     "SecondEruption" and is never sent home on the wire; nothing else is quit.
		///     <para>
		///         Retail ticks the goal 0.974 s after the answer and sends its first step at 0.087 s; here, as for every
		///         scene, the goal is solved on the answer. The eruption particles carry retail's own points, which differ
		///         between the two "eruption2-4" volleys, so the region script draws them; they are replayed as captured.
		///     </para>
		/// </remarks>
		private static QuestCutscene ForTheKing()
		{
			const string mithrelle = "Mithrelle";
			const string goHide = "GoHide", moveBack = "MoveBack", altarDance = "AltarDance", firstEruption = "FirstEruption", lateralRivers = "LateralRivers",
				upRiver = "UpRiver", secondEruption = "SecondEruption", downOnPlayer = "DownOnPlayer";
			var spot = new Vector3(537.11743f, 360.30893f, 406.65314f); // where the player stands to use the supply
			var hide = new Vector3(537.9851f, 360.29047f, 407.15854f); // the step aside they hide on
			var taken = new Vector3(536.137f, 360.65625f, 403.616f); // where Mithrelle takes the blood
			var crater = new Vector3(514.06f, 430.46f, 358.03f);

			return new QuestCutscene("For the King", 3758, 4015,
				"<remoteformat token=\"playorskip(28)|artifactused(3)|TheVolcanoControllScript\" category=\"50023\" key=\"5AP#jii-1k2f7%@Of2_a\" knubot=\"0\"  ></remoteformat>",
				914739, 1990227, 0,
				[
					new QuestCutsceneActor(mithrelle, 9164, new Vector3(556.349f, 366.93158f, 395.758f), null)
				],
				[
					// The answer: the player's stance transition, the dismount, the transition's end, then the player set on
					// the scene's spot as the client script switches to them (frames 101220-101237).
					new(null, 0.087f, new ScenePlayerTransition(48898, 35, 53, 1, 4)),
					new(null, 0.091f, new SceneDismount()),
					new(null, 0.618f, new ScenePlayerLeaveSubstate(60)),
					new(null, 0.985f, new ScenePlayerSetPos(spot, new Quaternion(0f, -0.986158f, 0f, 0.16580804f))),
					new(null, 0.985f, new SceneMessage("PlayerSwitch")),

					// "GoHide": the player crouches and steps aside, Mithrelle comes down for the blood (frames 101294-101346).
					new(goHide, 0.083f, new ScenePlayerBehavior(41413)),
					new(goHide, 0.083f, new SceneWalk(mithrelle,
					[
						new ScenePathLeg(4.0244946f, [new(556.349f, 366.93158f, 395.758f), new(552.352f, 366.88287f, 396.225f)]),
						new ScenePathLeg(11.884407f, [new(552.352f, 367.45f, 396.225f), new(542.472f, 360.983f, 395.652f), new(537.57f, 360.983f, 401.092f)])
					], null)),
					new(goHide, 0.104f, new ScenePlayerWalk([new ScenePathLeg(1.0043075f, [spot, hide])],
						new SceneFacing(hide, new Quaternion(0f, -0.881091f, 0f, 0.472947f)))),
					new(goHide, 1.440f, new ScenePlayerSetPos(hide, new Quaternion(0f, -0.959055f, 0f, 0.28322002f))),
					new(goHide, 1.440f, new SceneActorMessage("PlayerHide", mithrelle)),
					new(goHide, 1.440f, new ScenePlayerBehavior(41414)),
					new(goHide, 10.820f, new SceneWalk(mithrelle,
						[new ScenePathLeg(2.9024043f, [new(537.57f, 360.65625f, 401.092f), taken])],
						new SceneFacing(taken, new Quaternion(0f, -0.047884f, 0f, 0.998853f)))),
					new(goHide, 12.446f, new SceneSetPos(mithrelle, taken, new Quaternion(0f, 0.14027578f, 0f, 0.9901125f))),
					new(goHide, 12.446f, new SceneMessage("MithrelleTake")),

					// "MoveBack": she carries it back up toward her spot (frame 101363).
					new(moveBack, 0.081f, new SceneWalk(mithrelle,
					[
						new ScenePathLeg(14.780125f,
							[taken, new(547f, 363.40848f, 394f), new(550.5f, 366.1407f, 394f), new(553.25f, 366.89853f, 394.75f), new(556.349f, 366.93158f, 395.758f)])
					], null)),

					// "AltarDance": she is stopped on the way and put at the altar (frames 101389, 101391).
					// Retail's server answered "AltarDance" at once: the 0.082 s the capture shows is the round trip (its
					// server-stats ping is 0.074-0.085 s). The client's script plays her altar emote 0.1 s after sending the
					// cue, and a stop or move landing after that cancels it, so these go out on the cue.
					new(altarDance, 0f, new SceneStop(mithrelle, new Vector3(541.8256f, 360.64252f, 398.37384f), new Quaternion(0f, 0.9146035f, 0f, 0.40435198f))),
					new(altarDance, 0f, new SceneSetPos(mithrelle, new Vector3(571.8f, 386.64902f, 371.2f), Quaternion.Identity)),
					// At the altar she is sent a VisualLocation (frame 101425), 1.9 s before the client script pours the blood
					// on her (`special_mithrelle_pourblood`, 11.8 s after its "AltarDance").
					new(altarDance, 9.891f, new SceneVisualLocation(mithrelle, [1, 271954, 0, 0, 9600, 0xFFFFFFCE, 75, 20, 700])),

					// The eruptions (frames 101476-102342).
					new(firstEruption, 0.089f, new SceneParticle("special_volcano_erupt_loop", new Vector3(478.35f, 449.7f, 352.86f))),
					new(lateralRivers, 0.087f, new SceneParticle("environ_volcano_eruption1.particleeffect", new Vector3(578.11f, 359.88f, 398.96f))),
					new(lateralRivers, 0.290f, new SceneParticle("environ_volcano_eruption2.particleeffect", new Vector3(569.89f, 359.53f, 404.59f))),
					new(lateralRivers, 0.493f, new SceneParticle("environ_volcano_eruption3.particleeffect", new Vector3(561.87f, 358.89f, 402.74f))),
					new(lateralRivers, 0.797f, new SceneParticle("environ_volcano_eruption4.particleeffect", new Vector3(552.69f, 352.51f, 416.95f))),
					new(upRiver, 0.190f, new SceneParticle("environ_volcano_eruption1.particleeffect", new Vector3(578.11f, 359.88f, 398.96f))),
					new(upRiver, 0.392f, new SceneParticle("environ_volcano_eruption2.particleeffect", new Vector3(569.4f, 360.86f, 393.33f))),
					new(upRiver, 0.693f, new SceneParticle("environ_volcano_eruption3.particleeffect", new Vector3(559.84f, 366.52f, 382.02f))),
					new(upRiver, 1.202f, new SceneParticle("environ_volcano_eruption4.particleeffect", new Vector3(547.04f, 397.08f, 357.74f))),
					new(secondEruption, 0.092f, new SceneParticle("special_volcano_erupt_loop2", crater)),
					new(secondEruption, 0.092f, new SceneParticle("special_volcano_erupt_big", crater)),
					new(secondEruption, 0.097f, new SceneQuit(mithrelle)),

					// "DownOnPlayer": the player is thrown down and staggers off as the meteors fall (frames 102407-102454).
					new(downOnPlayer, 0.082f, new ScenePlayerBehavior(41413)),
					new(downOnPlayer, 3.092f, new ScenePlayerWalk([new ScenePathLeg(3.484545f, [hide, new(538.94763f, 360.2525f, 410.5073f)])], null)),
					new(downOnPlayer, 3.092f, new ScenePlayerBehavior(41414)),
					new(downOnPlayer, 4.110f, new SceneParticle("special_volcano_meteor.particleeffect", new Vector3(542.08f, 354.62f, 419.09f))),
					new(downOnPlayer, 4.514f, new SceneParticle("special_volcano_meteor.particleeffect", new Vector3(535.81f, 348.16f, 429.06f))),
					new(downOnPlayer, 4.715f, new SceneParticle("special_volcano_meteor.particleeffect", new Vector3(540.95f, 338.52f, 448.03f))),

					// The client's camera hands back 7.0 s after "DownOnPlayer" (frame 102519); retail sends nothing more.
					new(downOnPlayer, 7.0f, new SceneEnd())
				])
			{
				TriggerWorldObjectId = 2249715934,
				Erupts = true
			};
		}

		/// <summary>
		///     Kira's Crypt (10223) "Open Kira's Crypt" (goal 317), map 4565: Raboz cuts his hand to open the crypt, and the
		///     demon Glath-Gorleg (goal 2016's kill) comes out, strikes Raboz down and turns on the player. Every value below
		///     is from a level 21-22 barbarian capture, frames 63748-63878, the only capture of the scene.
		/// </summary>
		/// <remarks>
		///     No question: Raboz's "I will." (screen 15532, which carries the <c>CutHand</c> scry event) solves the goal and
		///     starts the scene, and the goal's ReachArea pin only arms it (<see cref="QuestCutscene.Dialogue" />). Retail
		///     streams the demon only from the answer, so he is an actor the goal reveals
		///     (<see cref="QuestCutsceneActor.ShowsFromGoal" />).
		///     <para>
		///         Three clocks drive it. The answer starts the script group; the client's <c>CinematicTransition</c> 1 (3.51 s
		///         after the answer) stops the player, closes the dialogue window and starts the server's fixed timeline; its
		///         <c>CinematicTransition</c> 0 (1.0 s after "CryptDone") ends it. Times on a cinematic cue are the capture's
		///         receive times less its 76 ms round trip, so they run from the moment the server read the transition. Each
		///         cinematic cue has a fallback for a client that never sends it.
		///     </para>
		///     <para>
		///         Raboz dies by script, with no damage, loot or experience; the demon takes the player on and is the ordinary
		///         Kill goal from there.
		///     </para>
		/// </remarks>
		private static QuestCutscene KirasCrypt()
		{
			const string raboz = "Raboz", demon = "GlathGorleg";
			const uint crypt = 2557592052; // the WorldObjects row of Kira's Crypt, ObjectId 222041
			const string enter = CinematicEnterCue, leave = CinematicLeaveCue;
			var rabozStand = new Vector3(250.45f, 11.825001f, 204.4f);
			var demonStand = new Vector3(248.17014f, 11.825001f, 202.25545f);

			return new QuestCutscene("Kira's Crypt", 317, 4565, "", 0, 0, 0,
				[
					new QuestCutsceneActor(raboz, 5102, new Vector3(249.414f, 11.825001f, 211.257f), null),
					new QuestCutsceneActor(demon, 5101, new Vector3(250.08089f, 11.825001f, 192.33133f), null) { ShowsFromGoal = true }
				],
				[
					// The answer: Raboz gives his hand (frame 63751), and the client script group starts (63763).
					new(null, 0f, new SceneBehavior(raboz, 41413)),
					new(null, 0.12f, new SceneStartScriptGroup(KirasCryptScriptGroup)),
					new(null, 6.0f, new SceneFallbackCue(enter)),

					// The client's camera has taken over: the player stands, the dialogue window shuts (63778), and Raboz walks
					// to the crypt door (63782).
					new(enter, 0.31f, new ScenePlayerStop()),
					new(enter, 0.31f, new ScenePlayerBoundTransition(71477, 10, 1, 0x48)),
					new(enter, 0.31f, new SceneCloseDialogue()),
					new(enter, 0.92f, new SceneWalk(raboz,
						[new ScenePathLeg(6.93483f, [new(249.414f, 11.825001f, 211.257f), rabozStand])],
						new SceneFacing(rabozStand, new Quaternion(0f, 0.99996f, 0f, -0.00873f)))),

					// At the door (63793), and the crypt opens two seconds later (63797).
					new(enter, 4.18f, new SceneFace(raboz, rabozStand, new Quaternion(0f, -0.999927818775177f, 0f, 0.012013040482997894f))),
					new(enter, 4.18f, new SceneMessage("RabozCamera1")),
					new(enter, 4.18f, new SceneHeldEmote(raboz, 42095)),
					new(enter, 6.19f, new SceneObjectAnimation(crypt, "object_open")),

					// The seal gives (63824-63825): the second camera, the crypt's collision goes, and Raboz is left on 1 health.
					new(enter, 18.20f, new SceneMessage("RabozCamera2")),
					new(enter, 18.20f, new SceneHeldEmote(raboz, 44659)),
					new(enter, 18.21f, new SceneObjectCollision(crypt, 0)),
					new(enter, 18.21f, new SceneHealth(raboz, 1)),

					// Glath-Gorleg runs out (63832-63833) and strikes Raboz (63836-63837); Raboz turns to him (63839).
					new(enter, 19.21f, new SceneBehavior(demon, 16985)),
					new(enter, 19.22f, new SceneWalk(demon, [new ScenePathLeg(10.106388f, [new(250.08089f, 11.825001f, 192.33133f), demonStand])], null) { EndsAtRest = true }),
					new(enter, 21.27f, new SceneTransition(demon, 16878, null, 4, 1)),
					new(enter, 21.28f, new SceneLookAt(demon, raboz)),
					new(enter, 21.28f, new SceneApproach(demon, raboz)),
					new(enter, 21.28f, new SceneSwing(demon, raboz, 195856, 84, 48, 0xCA, 3, 3, 22)),
					new(enter, 21.76f, new SceneLookAt(raboz, demon)),
					new(enter, 23.62f, new SceneMessage("CryptDone")),
					new(enter, 25.62f, new SceneFallbackCue(leave)),

					// The camera is done (63860-63861): Raboz falls, and the demon turns on the player.
					new(leave, 0.94f, new SceneScriptedDeath(raboz, 1032284393)),
					new(leave, 0.94f, new SceneReleaseHostile(demon)),
					new(leave, 0.95f, new SceneEnd())
				])
			{
				QuestId = 10223,
				Dialogue = new SceneDialogueLine(5102, 15532, "CutHand")
			};
		}
	}

	/// <summary>One in-world quest cutscene, as the capture states it.</summary>
	/// <param name="Name">For logs and documentation.</param>
	/// <param name="GoalId">
	///     The goal the scene belongs to: its reach asks the question, unless a dialogue answer does
	///     (<see cref="QuestCutscene.DialogueTrigger" />), and the answer satisfies it unless
	///     <see cref="QuestCutscene.SolvesGoalOnAnswer" /> is off.
	/// </param>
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

		/// <summary>
		///     The dialogue answer that starts the scene, when an answer rather than a reached spot asks the question; null
		///     for a reach goal's scene.
		/// </summary>
		public SceneDialogueTrigger? DialogueTrigger { get; init; }

		/// <summary>
		///     Whether the player's answer solves <see cref="GoalId" />. False when something later in the quest solves it,
		///     as Nadini's dialogue does after Visions.
		/// </summary>
		public bool SolvesGoalOnAnswer { get; init; } = true;

		/// <summary>
		///     Whether the placed actors are walked back and turned to their spawn facing when the scene ends. False when
		///     retail leaves them as the scene left them.
		/// </summary>
		public bool ReturnsActorsHome { get; init; } = true;

		/// <summary>
		///     What a Skip runs in place of the scene, at once and in order: what the client is left waiting on when the
		///     scene does not play (a held dialogue, the scene's music). Empty for a scene that leaves nothing waiting.
		/// </summary>
		public ImmutableArray<SceneAction> SkipSteps { get; init; } = [];

		/// <summary>
		///     The world object whose use asks the question, when the scene is asked on a use rather than on reaching a
		///     spot (<c>playorskip(N)|artifactused(3)|…</c>); null for a reach. Such a goal is never solved by proximity.
		/// </summary>
		public uint? TriggerWorldObjectId { get; init; }

		/// <summary>The volcano erupts once this scene has played to its end (<see cref="VolcanoEruption" />).</summary>
		public bool Erupts { get; init; }

		/// <summary>
		///     The dialogue line that starts the scene, for a scene retail starts from a conversation rather than a Play/Skip
		///     question; null for a question scene. Reaching the goal's spot then only arms the scene, and the line solves
		///     the goal and plays it.
		/// </summary>
		public SceneDialogueLine? Dialogue { get; init; }

		/// <summary>The quest <see cref="GoalId" /> belongs to, where the scene needs it (a goal-revealed actor); 0 otherwise.</summary>
		public uint QuestId { get; init; }
	}

	/// <summary>
	///     A scene asked from a dialogue answer: option <paramref name="OptionId" /> (its LDB id) picked on screen
	///     <paramref name="FromNodeId" /> while quest <paramref name="QuestId" /> is active. The answer starts client
	///     script group <paramref name="ScriptGroupId" /> (the timeline's id; the wire carries it zigzag-encoded) instead
	///     of serving the next screen, and the question goes out when the client's script reports
	///     <paramref name="StartedCue" />.
	/// </summary>
	public sealed record SceneDialogueTrigger(uint QuestId, uint FromNodeId, uint OptionId, uint ScriptGroupId, string StartedCue, uint[]? AlsoFromNodeIds = null);

	/// <summary>
	///     The dialogue line that starts a scene: the screen <paramref name="ScreenId" /> of NPC type
	///     <paramref name="NpcTemplateId" />, and the scry event <paramref name="EventString" /> it fires, which retail sends
	///     with the line as a <c>SendScryEvent</c> game action.
	/// </summary>
	public sealed record SceneDialogueLine(uint NpcTemplateId, uint ScreenId, string EventString);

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
	public sealed record QuestCutsceneActor(string Key, uint NpcTemplateId, Vector3 SpawnPosition, string? ScriptParam)
	{
		/// <summary>
		///     The actor's placement is streamed to a player only once the scene's goal is solved (on top of any quest gate
		///     the placement has): Glath-Gorleg is in the world for a player only from Raboz's answer on.
		/// </summary>
		public bool ShowsFromGoal { get; init; }
	}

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
	public sealed record SceneWalk(string Actor, ImmutableArray<ScenePathLeg> Legs, SceneFacing? Then) : SceneAction
	{
		/// <summary>
		///     Whether the list closes with a bare-position step where it has no turn. Retail's one-leg run of
		///     Glath-Gorleg out of the crypt carries one; the dock escort's two-leg walks do not, and nothing yet says
		///     which property of a walk decides it.
		/// </summary>
		public bool EndsAtRest { get; init; }
	}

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

	/// <summary>A client script group starts on the player (<c>StartScriptGroupOnClient</c>), by the id the timeline names.</summary>
	public sealed record SceneStartGroup(uint ScriptGroupId) : SceneAction;

	/// <summary>A named effect starts on an actor.</summary>
	public sealed record SceneEffect(string Actor, string Effect) : SceneAction;

	/// <summary>An actor's cast at the player, beginning or (<paramref name="Lands" />) landing.</summary>
	public sealed record SceneCast(string Actor, uint ActionId, uint SpellId, ushort Centiseconds, uint Lead, bool Lands) : SceneAction;

	/// <summary>The scene is over: its actors leave the player's view and go home.</summary>
	public sealed record SceneEnd : SceneAction;

	/// <summary>
	///     A <c>ScriptMessage</c> to the client script that hands it an actor: the actor's live handle rides the message's
	///     id pair as <c>50000:&lt;handle&gt;</c>.
	/// </summary>
	public sealed record SceneActorMessage(string Text, string Actor) : SceneAction;

	/// <summary>The player is taken off their mount: a <c>StatUpdate</c> of Mount to 0.</summary>
	public sealed record ScenePlayerDismount : SceneAction;

	/// <summary>
	///     A scene-only actor enters the world for the scene's player, spawned from its type at a spot and facing. It has
	///     no placement, and the scene quits it (<see cref="SceneQuit" />) or its end does.
	/// </summary>
	public sealed record SceneSpawn(string Actor, uint NpcTemplateId, Vector3 Position, Quaternion Facing) : SceneAction;

	/// <summary>A scene-spawned actor leaves the world (<c>N3ToClientQuit</c>) while the scene goes on.</summary>
	public sealed record SceneQuit(string Actor) : SceneAction;

	/// <summary>
	///     The dialogue the scene interrupted carries on: conversation node <paramref name="NodeId" /> is served into the
	///     window that stayed open, with no window-open and no camera shot of its own.
	/// </summary>
	public sealed record SceneResumeDialogue(uint NodeId) : SceneAction;

	/// <summary>An actor is put where it is to stand, facing as stated (<c>SetPos</c>).</summary>
	public sealed record SceneSetPos(string Actor, Vector3 Position, Quaternion Facing) : SceneAction;

	/// <summary>The player is put where the scene wants them, facing as stated (<c>SetPos</c>).</summary>
	public sealed record ScenePlayerSetPos(Vector3 Position, Quaternion Facing) : SceneAction;

	/// <summary>The player walks a list of path legs, then optionally turns: <see cref="SceneWalk" /> on their own handle.</summary>
	public sealed record ScenePlayerWalk(ImmutableArray<ScenePathLeg> Legs, SceneFacing? Then) : SceneAction;

	/// <summary>The player runs a behaviour-control action (<see cref="SceneBehavior" /> on their own handle).</summary>
	public sealed record ScenePlayerBehavior(uint BehaviorId) : SceneAction;

	/// <summary>
	///     The player enters a stance <c>Transition</c>: its action, its recharge and activation words, and the stance pair
	///     the 20-byte tail opens with (from, to).
	/// </summary>
	public sealed record ScenePlayerTransition(uint ActionId, uint Recharge, uint Activation, uint FromStance, uint ToStance) : SceneAction;

	/// <summary>The player leaves a behaviour substate (BCC phase 0x0C), which ends a transition the scene started.</summary>
	public sealed record ScenePlayerLeaveSubstate(uint SubstateId) : SceneAction;

	/// <summary>The player is set down off any mount (<c>StatUpdate</c> Mount 0).</summary>
	public sealed record SceneDismount : SceneAction;

	/// <summary>A particle effect starts at a point, for the player (<c>GameActionList</c> StartParticleEffect).</summary>
	public sealed record SceneParticle(string Effect, Vector3 Position) : SceneAction;

	/// <summary>
	///     An actor is sent a <c>VisualLocation</c> game action (53228) under its own handle, with the values of its keys
	///     193-201 in key order. What the keys mean is not decoded [V0: open]; the values are the capture's, and the same
	///     nine values reach ordinary NPCs elsewhere in the corpus.
	/// </summary>
	public sealed record SceneVisualLocation(string Actor, uint[] Values) : SceneAction;

	/// <summary>Starts a client script group (<c>ScryScriptIIR StartScriptGroupOnClient</c>) on its own, with no preload.</summary>
	public sealed record SceneStartScriptGroup(uint GroupId) : SceneAction;

	/// <summary>
	///     Runs the steps of <paramref name="Cue" /> as if the client had sent it, unless it already has: the fallback for a
	///     client that never reports its cinematic. A cue runs once either way.
	/// </summary>
	public sealed record SceneFallbackCue(string Cue) : SceneAction;

	/// <summary>Closes the dialogue window the scene's line left open, with the line's own close record.</summary>
	public sealed record SceneCloseDialogue : SceneAction;

	/// <summary>A transition behaviour on the player, with its activation time and its two bound words.</summary>
	public sealed record ScenePlayerBoundTransition(uint BehaviorId, uint? ActivationTime, uint BoundA, uint BoundB) : SceneAction;

	/// <summary>A transition behaviour on an actor, with its activation time and its two bound words.</summary>
	public sealed record SceneTransition(string Actor, uint BehaviorId, uint? ActivationTime, uint BoundA, uint BoundB) : SceneAction;

	/// <summary>An actor starts an emote it holds until something aborts it (<see cref="SceneScriptedDeath" />).</summary>
	public sealed record SceneHeldEmote(string Actor, uint AnimationId) : SceneAction;

	/// <summary>A world object, found by its <c>WorldObjects</c> row, takes a new base animation (<c>object_open</c>).</summary>
	public sealed record SceneObjectAnimation(uint WorldObjectId, string Animation) : SceneAction;

	/// <summary>A world object's collision is set to a kd-tree, 0 for none.</summary>
	public sealed record SceneObjectCollision(uint WorldObjectId, uint KdTree) : SceneAction;

	/// <summary>An actor's health is set outright, with no damage behind it. <c>Health</c> is the raw wire stat (×100 the display value).</summary>
	public sealed record SceneHealth(string Actor, uint Health) : SceneAction;

	/// <summary>An actor looks at another, or drops its target when <paramref name="Target" /> is null.</summary>
	public sealed record SceneLookAt(string Actor, string? Target) : SceneAction;

	/// <summary>An actor turns to and closes on another (MoveTask approach-target).</summary>
	public sealed record SceneApproach(string Actor, string Target) : SceneAction;

	/// <summary>
	///     An actor swings at another without damage: the swing's behaviour id and timings, and the result record's codes as
	///     the capture carries them.
	/// </summary>
	public sealed record SceneSwing(string Actor, string Target, uint SwingId, uint RechargeTime, uint ActivationTime, uint ResultType, uint ResultK1, uint ResultK2,
		uint ResultOutcome) : SceneAction;

	/// <summary>
	///     An actor dies by script: its held emote is aborted (with <paramref name="AbortAnimRandom" /> as the abort's field
	///     4), it drops its target, stops, and plays its death. No damage, loot, experience or kill counter.
	/// </summary>
	public sealed record SceneScriptedDeath(string Actor, uint AbortAnimRandom) : SceneAction;

	/// <summary>An actor leaves the scene and turns on the scene's player; the scene no longer sends it home.</summary>
	public sealed record SceneReleaseHostile(string Actor) : SceneAction;
}
