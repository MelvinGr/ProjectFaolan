using System.Collections.Generic;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Core.Database.Tables
{
	/// <summary>
	///     A kind of breakable world object - a Pict Hut, a weak gate, a mausoleum wall - and what it looks like while
	///     it is hit, when it breaks and when it stands again.
	/// </summary>
	/// <remarks>
	///     <para>
	///         Keyed by the intact geometry every spawn of the kind carries (<see cref="WorldObject.GeometryAssetId" />),
	///         because the break is the kind's and not the placement's: the five Pict Huts of the Acheronian Ruins
	///         share mesh 221312 and play one identical sequence. Health is not here - each spawn states its own
	///         <c>(current, max)</c> pair in its destructible trailer, 10000 for a hut.
	///     </para>
	///     <para>
	///         Harvested from captures by the <c>destructibles</c> module, so a kind no capture saw broken has no row
	///         and cannot be broken: its visuals would be invented. A row with no
	///         <see cref="DestructiblePhase.Restore" /> steps was never captured standing up again and stays broken
	///         until its zone reloads.
	///     </para>
	/// </remarks>
	[PrimaryKey(nameof(GeometryAssetId))]
	public class DestructibleType
	{
		/// <summary>The intact mesh, the spawn's own geometry asset id.</summary>
		[DatabaseGenerated(DatabaseGeneratedOption.None)]
		public uint GeometryAssetId { get; set; }

		/// <summary>
		///     Seconds from the break to the restore steps: the median over the breaks seen restored (60.2 for the Pict Hut's six).
		///     Null when no restore was captured.
		/// </summary>
		public float? RespawnSeconds { get; set; }

		public virtual ICollection<DestructibleVisualStep> Steps { get; set; } = [];
	}

	/// <summary>Which moment of a break a <see cref="DestructibleVisualStep" /> belongs to.</summary>
	public enum DestructiblePhase : byte
	{
		/// <summary>
		///     The first landed hit, sent with <c>LockedToChangedIIR</c> locking the object to its attacker: a hut
		///     swaps to its burning mesh and catches fire.
		/// </summary>
		Hit = 0,

		/// <summary>
		///     Health ran out, sent with the lock released: the hut's ruin, the gate's collapse, the wall's opening.
		/// </summary>
		Break = 1,

		/// <summary><see cref="DestructibleType.RespawnSeconds" /> later: the object stands again.</summary>
		Restore = 2
	}

	/// <summary>
	///     One <c>SimpleDynelVisualChangeIIR</c> of a destructible's sequence, in send order.
	/// </summary>
	/// <remarks>
	///     The payload is kept in the codec's own two shapes - a name for the animation kinds, words for the rest -
	///     rather than as named columns, because each kind gives its words a different meaning (a mesh pair, a
	///     particle effect and its attachment point, a collision id). Up to six words: no destructible sequence
	///     uses the twelve- and sixteen-word kinds.
	/// </remarks>
	[PrimaryKey(nameof(GeometryAssetId), nameof(Phase), nameof(Sequence))]
	public class DestructibleVisualStep
	{
		public uint GeometryAssetId { get; set; }

		[ForeignKey(nameof(GeometryAssetId))]
		public virtual DestructibleType DestructibleType { get; set; } = null!;

		public DestructiblePhase Phase { get; set; }

		public int Sequence { get; set; }

		/// <summary>The <c>DynelVisualChange</c> kind.</summary>
		public uint Kind { get; set; }

		/// <summary>The animation name of a named kind (<c>object_breakingdown</c>); null otherwise.</summary>
		public string? Name { get; set; }

		public uint Word0 { get; set; }
		public uint Word1 { get; set; }
		public uint Word2 { get; set; }
		public uint Word3 { get; set; }
		public uint Word4 { get; set; }
		public uint Word5 { get; set; }
	}
}
