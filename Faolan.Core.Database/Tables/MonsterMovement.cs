using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Core.Database.Tables
{
	/// <summary>
	///     Which movement sets one MonsterData model (RDB 1010201) moves by: its <c>movementsetidle</c> (falling back to
	///     <c>movementset</c>) out of combat and its <c>movementsetcombat</c> in it. A spawn's <c>MonsterData</c> stat
	///     picks the row, so the server can step an NPC at the speed the client moves it.
	/// </summary>
	/// <remarks>
	///     Only models that name a movement set have a row; about half of the 1010201 records are static props and
	///     buildings that name none.
	/// </remarks>
	[PrimaryKey(nameof(MonsterDataId))]
	public class MonsterMovement
	{
		public uint MonsterDataId { get; set; }

		/// <summary>The out-of-combat set: <c>movementsetidle</c>, else <c>movementset</c>.</summary>
		public uint IdleMovementSetId { get; set; }

		/// <summary>The in-combat set: <c>movementsetcombat</c>, else the idle set.</summary>
		public uint CombatMovementSetId { get; set; }

		[ForeignKey(nameof(IdleMovementSetId))]
		public virtual MovementSet IdleMovementSet { get; set; } = null!;

		[ForeignKey(nameof(CombatMovementSetId))]
		public virtual MovementSet CombatMovementSet { get; set; } = null!;
	}
}
