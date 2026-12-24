using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;

namespace Faolan.Core.Progression
{
	/// <summary>
	///     The scenes that follow a quest goal's solve: once retail has sent the goal's completion burst, it starts a client
	///     script on the player, raises a scry event on an NPC, or both, and some scenes end by moving the player on.
	/// </summary>
	/// <remarks>
	///     Unlike a <see cref="QuestCutsceneCatalog" /> scene there is no Play or Skip question and the goal does not wait
	///     for the scene: the goal is solved by its own trigger (a dialogue's <c>{resolvegoal}</c>, an object's use) and
	///     the scene rides behind its completion, in the same frame. The steps, in retail's order:
	///     <list type="number">
	///         <item>the <c>SendScryEvent</c> on the NPC (<see cref="QuestGoalScene.Event" />);</item>
	///         <item>the client script on the player (<see cref="QuestGoalScene.PlayerScriptId" />);</item>
	///         <item>the script group on the player (<see cref="QuestGoalScene.ScriptGroupId" />);</item>
	///         <item>the player stopped where they stand (<see cref="QuestGoalScene.StopPlayer" />);</item>
	///         <item>the NPC's emote (<see cref="QuestGoalScene.Emote" />);</item>
	///         <item>
	///             and, once the client reports the scene is over with a <c>ScriptMessage</c>, the move on
	///             (<see cref="QuestGoalScene.Exit" />).
	///         </item>
	///     </list>
	///     The scry event is keyed by the goal, not by the NPC (<c>NpcScriptEvents</c> holds every event an NPC fires, and
	///     fires them on any close of its window): Thut-Shotan's "Goodbye" must not knock the player out.
	///     <para>
	///         A scene with a <see cref="QuestGoalScene.Spot" /> is not played on the goal's solve but while its quest is
	///         active, when the player first reaches the spot, and runs a timeline of <see cref="QuestGoalScene.Beats" /> on a
	///         victim NPC, the room's objects and the player.
	///     </para>
	/// </remarks>
	public static class QuestGoalSceneCatalog
	{
		/// <summary>Every scene we hold measured data for.</summary>
		public static readonly ImmutableArray<QuestGoalScene> Scenes =
		[
			// "Blood Corruption" (13666), the Blessed Caves (3026): using the Lotus on the altar ("Murder Weapon") solves
			// goal 5997, the quest completes, 12176 is granted, the Lotus leaves the quest bag, and script group 3804489
			// (blessedcavecampath) starts in the same frame. The client brackets the 17.6 s camera with its
			// CinematicTransition pair and nothing else follows. A level 35 capture, frames 5452-5535.
			new("Blessed Caves camera path", 13666, 5997) { ScriptGroupId = 3804489 },

			// "[Halloween 2014] Thirst of the Serpent God" (19439), the Purple Carp Tavern in Khemi: Thut-Shotan's
			// "Take them now!" line resolves goal 14166, 19440 is granted, then in the same frame Thut-Shotan's
			// `Knockout` event, client script 5027510 (copy_of_halloween2014knockout) on the player, the player stopped
			// and Thut-Shotan's emote 62231. The client sends "End" 9.2 s later, and 7.4 s after that retail moves the
			// player into the Black Pyramid (Upper Floors) at its "AI_Entrance" spawn point, where 19440 is played. A
			// Halloween capture, frames 39970-40090: the arrival is where the player first appears there.
			new("Thut-Shotan's knockout", 19439, 14166)
			{
				Event = new SceneScryEvent(21903, "Knockout", 0x961),
				PlayerScriptId = 5027510,
				StopPlayer = true,
				Emote = new SceneNpcEmote(62231, 2, 160),
				Exit = new SceneTeleport("End", TimeSpan.FromSeconds(7.4), 3027, new Vector3(343.9f, 8.7f, 172.3f))
			},

			// "[Halloween 2014] Blood Erases..." (19440), the Black Pyramid: the dying slave's last line resolves goal
			// 14168, 19441 is granted, and the slave's `death` event follows in the same frame; the window closes 2 s
			// later. Nothing else is sent: the client plays the slave's end. The same capture, frames 47414-47431.
			new("The Victim of the Night's death", 19440, 14168) { Event = new SceneScryEvent(21927, "death", 0x962) },

			// "[Halloween 2014] Thirst of the Serpent God" (19443), the Black Pyramid (Upper Floors): walking down the
			// first corridor while the quest is active (its first goal, 14171, opens with the grant), the player is stopped at (54.5, 73.2) and client
			// script 5027935 (halloweencamerafordecap) starts. The slave standing in the corridor (21907) runs for the
			// far end, the "XX Coin" trap under the floor takes his head off with his own Decapitation (3976932), and
			// the player is put down facing the trap at (49.6, 94.9), where the client picks up once its camera is done.
			// The server ends the script 16 s in. A Halloween capture, frames 56157-56661: the trigger lies between the
			// player's last two positions, (53.8, 66.3) and (54.6, 73.0). The player crossed the spot again at frame 59269
			// with the slave dead, and nothing played.
			new("The slave's decapitation", 19443, 14171)
			{
				Spot = new SceneSpot(3027, new SceneTrigger(new Vector3(54.46704f, 10.741875f, 73.15659f), 5f, 2f)),
				Victim = 21907,
				PlayerScriptId = 5027935,
				StopPlayer = true,
				Beats =
				[
					new SceneBeat(1.999f, new SceneVictimRun(
					[
						new ScenePathLeg(2.7407153f, [new(56.84811f, 10.706f, 103.40167f), new(55.41703f, 10.714935f, 105.739075f)]),
						new ScenePathLeg(6.0562177f,
						[
							new(55.41703f, 10.818718f, 105.739075f), new(54.300766f, 10.818718f, 111.68372f), new(53.84677f, 10.818718f, 123.88932f),
							new(53.73877f, 10.818718f, 136.01878f), new(53.656986f, 10.818718f, 153.12639f), new(58.646587f, 10.818718f, 158.82082f),
							new(67.09122f, 10.818718f, 157.04552f), new(72.96563f, 10.818718f, 159.79855f), new(73.25471f, 10.818718f, 174.7918f)
						])
					])),
					new SceneBeat(4.767f, new SceneVictimSelfKill(3976932, new Vector3(53.836285f, 10.723198f, 124.36134f))),
					new SceneBeat(4.767f, new SceneObjectEffect(3300321870, 0x4CA5AB, 35)),
					new SceneBeat(5.086f, new ScenePlacePlayer(new Vector3(49.61119f, 10.8535f, 94.8737f), new Quaternion(0f, 0.05386886f, 0f, 0.99854803f))),
					new SceneBeat(6.755f, new SceneObjectEffectStop(3300321870)),
					new SceneBeat(16.023f, new SceneStopPlayerScript())
				]
			}
		];

		/// <summary>
		///     The scene that follows goal <paramref name="goalId" /> of quest <paramref name="questId" />'s solve, or null. A
		///     spot scene is never one: it is played on arrival, and the goal's later solve must not play it again.
		/// </summary>
		public static QuestGoalScene? For(uint questId, uint goalId) => Scenes.FirstOrDefault(s => s.Spot == null && s.QuestId == questId && s.GoalId == goalId);

		/// <summary>The spot scenes whose spot on <paramref name="mapId" /> holds <paramref name="position" />.</summary>
		public static IEnumerable<QuestGoalScene> AtSpot(uint mapId, Vector3 position) =>
			Scenes.Where(s => s.Spot is { } spot && spot.MapId == mapId && Inside(spot.Trigger, position));

		/// <summary>Inside the upright cylinder: within its radius horizontally and its half-height vertically.</summary>
		public static bool Inside(SceneTrigger trigger, Vector3 position)
		{
			var dx = position.X - trigger.Center.X;
			var dz = position.Z - trigger.Center.Z;
			return MathF.Abs(position.Y - trigger.Center.Y) <= trigger.HalfHeight && dx * dx + dz * dz <= trigger.Radius * trigger.Radius;
		}
	}

	/// <summary>One scene that follows a goal's solve; see <see cref="QuestGoalSceneCatalog" /> for the order of its steps.</summary>
	/// <param name="Name">For logs.</param>
	/// <param name="QuestId">The quest the goal belongs to.</param>
	/// <param name="GoalId">The goal whose solve starts the scene.</param>
	public sealed record QuestGoalScene(string Name, uint QuestId, uint GoalId)
	{
		/// <summary>The scry event raised on an NPC, or null.</summary>
		public SceneScryEvent? Event { get; init; }

		/// <summary>The client-side scry script started on the player (<c>StartClientSideScryScript</c>), or null.</summary>
		public uint? PlayerScriptId { get; init; }

		/// <summary>The client script group started on the player (<c>StartScriptGroupOnClient</c>), or null.</summary>
		public uint? ScriptGroupId { get; init; }

		/// <summary>Whether the player is stopped where they stand as the script starts.</summary>
		public bool StopPlayer { get; init; }

		/// <summary>The emote the event's NPC plays, or null. Needs <see cref="Event" />, which names the NPC.</summary>
		public SceneNpcEmote? Emote { get; init; }

		/// <summary>Where the scene moves the player once it is over, or null.</summary>
		public SceneTeleport? Exit { get; init; }

		/// <summary>
		///     Where the scene plays, or null for a scene that follows the goal's solve. A spot scene plays when the player
		///     first reaches the spot while the quest is active, once per character. Its goal names the beat of the quest
		///     it belongs to; it is not solved by the scene.
		/// </summary>
		public SceneSpot? Spot { get; init; }

		/// <summary>
		///     The NPC template the beats act on: the nearest live one within reach of the player. A spot scene with a victim
		///     plays only while one is alive, because the scene is about him.
		/// </summary>
		public uint? Victim { get; init; }

		/// <summary>What happens after the start, each beat timed from it.</summary>
		public ImmutableArray<SceneBeat> Beats { get; init; } = [];
	}

	/// <summary>A spot scene's trigger: an upright cylinder on a map.</summary>
	public sealed record SceneSpot(uint MapId, SceneTrigger Trigger);

	/// <summary>One beat of a spot scene, <paramref name="AtSeconds" /> after its start; beats at one time run in order.</summary>
	public sealed record SceneBeat(float AtSeconds, SceneBeatAction Action);

	/// <summary>What a beat does.</summary>
	public abstract record SceneBeatAction;

	/// <summary>The victim runs a scripted path, its legs as retail wrote them.</summary>
	public sealed record SceneVictimRun(ImmutableArray<ScenePathLeg> Legs) : SceneBeatAction;

	/// <summary>
	///     The victim kills himself with <paramref name="SpellId" /> where he stands at <paramref name="At" />: the damage,
	///     the cast, the death pose and the death behaviour, in one frame.
	/// </summary>
	public sealed record SceneVictimSelfKill(uint SpellId, Vector3 At) : SceneBeatAction;

	/// <summary>A world object (by its derived <c>WorldObject.Id</c>) starts a particle effect at a skeleton attractor.</summary>
	public sealed record SceneObjectEffect(uint WorldObjectId, uint EffectId, uint Attractor) : SceneBeatAction;

	/// <summary>A world object's particle effect stops.</summary>
	public sealed record SceneObjectEffectStop(uint WorldObjectId) : SceneBeatAction;

	/// <summary>The player is stopped at a new spot and facing, where the client resumes once the camera is done.</summary>
	public sealed record ScenePlacePlayer(Vector3 Position, Quaternion Facing) : SceneBeatAction;

	/// <summary>The scene's client script on the player (<see cref="QuestGoalScene.PlayerScriptId" />) is stopped.</summary>
	public sealed record SceneStopPlayerScript : SceneBeatAction;

	/// <summary>
	///     A <c>SendScryEvent</c> on the nearest live NPC of <paramref name="NpcTemplateId" />, addressed to the player.
	/// </summary>
	/// <param name="NpcTemplateId">The NPC that raises it.</param>
	/// <param name="EventString">The event, verbatim (<c>EventString</c>).</param>
	/// <param name="Value">
	///     The element's key-39 word. Per event, not a counter: every captured <c>Knockout</c> and <c>combat</c> carries
	///     0x961, the one <c>death</c> 0x962.
	/// </param>
	public sealed record SceneScryEvent(uint NpcTemplateId, string EventString, uint Value);

	/// <summary>An emote registration on the event's NPC: behaviour, command-queue phase and activation time.</summary>
	public sealed record SceneNpcEmote(uint BehaviorId, uint Phase, uint ActivationTime);

	/// <summary>
	///     The move that ends a scene: <paramref name="AfterCue" /> after the client's <c>ScriptMessage</c>
	///     <paramref name="Cue" />, to <paramref name="Arrival" /> on <paramref name="MapId" />.
	/// </summary>
	public sealed record SceneTeleport(string Cue, TimeSpan AfterCue, uint MapId, Vector3 Arrival);
}
