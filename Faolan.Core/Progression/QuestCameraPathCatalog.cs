using System.Collections.Immutable;
using System.Linq;

namespace Faolan.Core.Progression
{
	/// <summary>
	///     The quest camera paths: using a world object while a goal is open plays a client camera path over it, and the
	///     goal is solved when the path has run.
	/// </summary>
	/// <remarks>
	///     The sequence, retail's and ours, timed from the client's use (begin phase):
	///     <list type="number">
	///         <item>the ordinary use answer;</item>
	///         <item>
	///             <c>SimpleDynelVisualChangeIIR PlayActionAnim "action"</c> on the object (+0.12 s), then a
	///             <c>GameActionListIIR</c> starting the client script <see cref="ScriptId" /> with the path's parameters
	///             (+0.125 s), both to the player and to everyone who sees them, framed on the player;
	///         </item>
	///         <item>
	///             the goal, <see cref="QuestCameraPath.DurationSeconds" /> after the script starts. Nothing waits on the
	///             client: its <c>CinematicTransition</c> pair brackets the camera on its side, and the leave arrives about
	///             0.9 s after the goal.
	///         </item>
	///     </list>
	///     The goal's row is typed ReachArea, but retail solves it only on the use: in both captures the player stood
	///     about 14 units from its marker for 4-8 s after the grant and nothing fired. A goal listed here is therefore not
	///     tracked as a reach target.
	/// </remarks>
	public static class QuestCameraPathCatalog
	{
		/// <summary>The client's quest-module script that plays a named camera path (<c>questmodulelibraryclientside</c>).</summary>
		public const uint ScriptId = 28395;

		/// <summary>Every camera path we hold measured data for.</summary>
		public static readonly ImmutableArray<QuestCameraPath> Paths =
		[
			// The ship Naglfar (10293) "Tug the winch on the crane", Tortage (4020). Measured from two own uses (a level
			// 10-13 barbarian capture frames 90419-90457, a level 5-10 bear shaman capture frames 76447-76517) and one
			// bystander's; the goal follows the script by 8.10 s and 8.05 s.
			new("Naglfar's crate", 10293, 406, 4020, 487035433, "NaglfarDropCrate", 8)
		];

		/// <summary>The camera path using world object <paramref name="worldObjectId" /> plays, or null.</summary>
		public static QuestCameraPath? ForWorldObject(uint worldObjectId) => Paths.FirstOrDefault(p => p.WorldObjectId == worldObjectId);

		/// <summary>The camera path that owns goal <paramref name="goalId" />, or null.</summary>
		public static QuestCameraPath? ForGoal(uint goalId) => Paths.FirstOrDefault(p => p.GoalId == goalId);
	}

	/// <summary>One quest camera path.</summary>
	/// <param name="Name">For logs.</param>
	/// <param name="QuestId">The quest the goal belongs to.</param>
	/// <param name="GoalId">The goal the path solves once it has run.</param>
	/// <param name="MapId">The playfield of the object.</param>
	/// <param name="WorldObjectId">The <c>WorldObjects</c> row whose use plays it.</param>
	/// <param name="PathName">The client camera path (<c>CameraPathName</c>).</param>
	/// <param name="DurationSeconds">How long it runs (<c>CameraPathDuration</c>), and so how long until the goal.</param>
	public sealed record QuestCameraPath(string Name, uint QuestId, uint GoalId, uint MapId, uint WorldObjectId, string PathName, uint DurationSeconds);
}
