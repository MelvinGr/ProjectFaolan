using System;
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
			new("The Victim of the Night's death", 19440, 14168) { Event = new SceneScryEvent(21927, "death", 0x962) }
		];

		/// <summary>The scene that follows goal <paramref name="goalId" /> of quest <paramref name="questId" />, or null.</summary>
		public static QuestGoalScene? For(uint questId, uint goalId) => Scenes.FirstOrDefault(s => s.QuestId == questId && s.GoalId == goalId);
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
	}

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
