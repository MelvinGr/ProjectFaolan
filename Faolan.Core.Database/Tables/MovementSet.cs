using Microsoft.EntityFrameworkCore;

namespace Faolan.Core.Database.Tables
{
	/// <summary>
	///     One client movement set (RDB 1010205): the ground speeds, in units per second, a creature moves at in each
	///     movement mode. The client advances an NPC along a MoveTask path at <c>movementset[mode]</c>, so these are the
	///     speeds the server's own position model must step at to stay where the client draws the NPC.
	/// </summary>
	/// <remarks>
	///     Keyed by the RDB id, which is what a MonsterData's <c>movementset*</c> attributes name. Every one of the 55
	///     shipped sets carries <c>basewalkspeed</c>, <c>baserunspeed</c> and <c>basesprintspeed</c>.
	/// </remarks>
	[PrimaryKey(nameof(Id))]
	public class MovementSet
	{
		public uint Id { get; set; }

		/// <summary>The set's <c>name</c> attribute (<c>Default Movementset</c>, <c>Combat Movementset</c>, ...).</summary>
		public string Name { get; set; } = string.Empty;

		/// <summary><c>basewalkspeed</c>: the speed in movement mode 1.</summary>
		public float WalkSpeed { get; set; }

		/// <summary><c>baserunspeed</c>: the speed in movement mode 2.</summary>
		public float RunSpeed { get; set; }

		/// <summary><c>basesprintspeed</c>: the speed in movement mode 3.</summary>
		public float SprintSpeed { get; set; }
	}
}
