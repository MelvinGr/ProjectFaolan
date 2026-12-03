using Faolan.Core.Database.Tables;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     One movement set's ground speeds (RDB 1010205), in units per second. The client moves an NPC along a MoveTask
	///     at <c>movementset[mode]</c>, so the server steps its model at the same number to keep its idea of where the
	///     NPC stands on top of what the client draws.
	/// </summary>
	/// <remarks>
	///     Retail's own NPCs move at these numbers. Its chasers close at ~6.9 u/s (median over 207 clear-locomotion
	///     samples), the humanoid combat set's run of 7. Casilda's 52 follow MoveTasks in one capture chain end to start,
	///     so their path is her ground track: over the 29 pairs where the player was moving, she covers a median
	///     4.94 u/s, the idle set's run of 5. A model stepped at any other speed than the client's drifts away from the
	///     NPC the client draws, and every segment the server then sends snaps it to where the model has got to.
	/// </remarks>
	public readonly record struct MovementSpeeds(float Walk, float Run, float Sprint)
	{
		/// <summary>
		///     <c>Default Movementset</c> (RDB 1010205/12509), the idle set of the humanoid models: the speeds for an NPC
		///     whose model has no imported set.
		/// </summary>
		public static readonly MovementSpeeds DefaultIdle = new MovementSpeeds(2.2f, 5.0f, 8.0f);

		/// <summary><c>Combat Movementset</c> (RDB 1010205/12661), the humanoid models' combat set, likewise.</summary>
		public static readonly MovementSpeeds DefaultCombat = new MovementSpeeds(2.2f, 7.0f, 8.0f);

		public static MovementSpeeds From(MovementSet set) => new MovementSpeeds(set.WalkSpeed, set.RunSpeed, set.SprintSpeed);

		/// <summary>
		///     The forward speed for a movement mode, as the client's speed switch reads it: 1 and 4 walk, 3 sprints,
		///     anything else runs (2 and 5; see docs/re/movetask-grammar.md).
		/// </summary>
		public float For(uint mode) => mode switch
		{
			1 or 4 => Walk,
			3 => Sprint,
			_ => Run
		};
	}
}
