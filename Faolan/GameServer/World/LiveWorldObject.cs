using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Faolan.Core.Database.Interfaces;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Progression;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     A static world object as it exists in a loaded zone: its database row plus the wire handle this zone
	///     streamed it under.
	/// </summary>
	/// <remarks>
	///     The handle is live state, minted by <see cref="Zone.AllocateHandle" /> when the zone loads its objects, and
	///     must never become a column: it is session-volatile, so it cannot be a persistence key, and a captured handle
	///     does not even identify an object uniquely. A row is inert data; the handle belongs to the live copy of the
	///     map, the same way an NPC's does.
	/// </remarks>
	public sealed record LiveWorldObject(uint Handle, WorldObject Row)
	{
		public Vector3 Position => Row.Position;

		public uint SubOpcode => Row.SubOpcode;

		/// <summary>
		///     A harvest node's remaining health. Null for everything that is not a harvest node, so it doubles as
		///     "is this harvestable at all".
		/// </summary>
		/// <remarks>
		///     Live state rather than a column, for the same reason the handle is: it is per-loaded-zone. Retail
		///     streams each node with whatever health the shared world has left it at, and nodes regrow; neither the
		///     sharing nor a respawn timer is modelled, so a node starts full on every map load. That is a deliberate
		///     simplification - no respawn cadence has been measured.
		/// </remarks>
		public uint? Health { get; set; }

		/// <summary>
		///     The object's door state (proto field 12).
		/// </summary>
		/// <remarks>
		///     Live state for the same reason <see cref="Health" /> is: a capture is evidence of what a door was doing
		///     when the packet was sent, not of how it was placed - the map 4020 "Wharf Door" is captured closed in one
		///     session and open in another - which is why it has no column. Closed is the resting state, and what all
		///     2400 captured objects were streamed in. Nothing mutates it yet, because opening a door is not modelled,
		///     but the world owns the value, so wiring that up is a one-line change rather than a schema one.
		/// </remarks>
		public bool IsClosed { get; set; } = true;

		/// <summary>
		///     What this object does when it is broken, when a capture showed its kind breaking; null for everything
		///     that cannot be. A breakable object's <see cref="Health" /> is its spawn's own current health.
		/// </summary>
		public DestructibleType? Breakable { get; init; }

		/// <summary>The character a breakable object is locked to since the first hit landed; null while untouched.</summary>
		public uint? LockedTo { get; set; }

		/// <summary>True from the break until the object stands again.</summary>
		public bool IsBroken { get; set; }

		/// <summary>
		///     The full health its spawn states - the destructible trailer's max word (10000 for a Pict Hut). Null when
		///     the row carries no trailer.
		/// </summary>
		public uint? MaxHealth => TrailerWord(WorldObjectGeometryColumns.HealthMaxWord);

		/// <summary>
		///     How a spawn draws the object now: a broken one as its kind's Break steps left it, null (the row's own
		///     look) otherwise.
		/// </summary>
		/// <remarks>
		///     A spawn is the whole of what a late viewer learns - retail sends no visual change after a broken object's
		///     spawn - so the Break steps are folded into it: <c>SetBaseAnim</c> sets the resting animation,
		///     <c>SetKdTree</c> the collision mesh and <c>ChangeMesh</c> the mesh pair. The weak gate confirms the first
		///     two (see <see cref="WorldObjectLook" />); no broken spawn of a mesh-swapping kind (the Pict Hut) was
		///     captured, so its folded <c>ChangeMesh</c> rests on the kind's meaning - the spawn's geometry pair is the
		///     pair <c>ChangeMesh</c> replaces.
		/// </remarks>
		public WorldObjectLook? Look => IsBroken && Breakable != null ? Fold(DestructiblePhase.Break) : null;

		private WorldObjectLook Fold(DestructiblePhase phase)
		{
			var look = WorldObjectLook.Of(Row);
			foreach (var step in Breakable!.Steps.Where(st => st.Phase == phase).OrderBy(st => st.Sequence))
			{
				look = (DynelVisualChange)step.Kind switch
				{
					DynelVisualChange.SetBaseAnim => look with { BaseAnim = step.Name },
					DynelVisualChange.SetKdTree => look with { Kdtree = step.Word0 },
					DynelVisualChange.ChangeMesh => look with { GeometryAssetId = step.Word0, GeometryAssetType = step.Word1 },
					_ => look
				};
			}

			return look;
		}

		/// <summary>
		///     Whether the segment from <paramref name="from" /> to <paramref name="to" /> (world space) passes through
		///     the object's bounding box - the row's local <c>Bounds*</c> box, placed by its position and rotation.
		/// </summary>
		/// <remarks>
		///     The segment is carried into the object's frame (the inverse of its rotation about its origin) and tested
		///     against the axis-aligned local box with the slab method, so a wall turned on the map blocks along its
		///     own length rather than its world-axis extent.
		/// </remarks>
		public bool BoxBlocks(Vector3 from, Vector3 to)
		{
			var inverse = Quaternion.Inverse(Row.Rotation);
			var a = Vector3.Transform(from - Row.Position, inverse);
			var b = Vector3.Transform(to - Row.Position, inverse);
			var min = new Vector3(Row.BoundsMinX, Row.BoundsMinY, Row.BoundsMinZ);
			var max = new Vector3(Row.BoundsMaxX, Row.BoundsMaxY, Row.BoundsMaxZ);

			var d = b - a;
			float enter = 0f, exit = 1f;
			for (var axis = 0; axis < 3; axis++)
			{
				var origin = axis == 0 ? a.X : axis == 1 ? a.Y : a.Z;
				var delta = axis == 0 ? d.X : axis == 1 ? d.Y : d.Z;
				var lo = axis == 0 ? min.X : axis == 1 ? min.Y : min.Z;
				var hi = axis == 0 ? max.X : axis == 1 ? max.Y : max.Z;
				if (MathF.Abs(delta) < 1e-6f)
				{
					if (origin < lo || origin > hi)
						return false;

					continue;
				}

				var t1 = (lo - origin) / delta;
				var t2 = (hi - origin) / delta;
				if (t1 > t2)
					(t1, t2) = (t2, t1);
				enter = MathF.Max(enter, t1);
				exit = MathF.Min(exit, t2);
				if (enter > exit)
					return false;
			}

			return true;
		}

		private uint? TrailerWord(int ordinal)
		{
			return Row.Words.FirstOrDefault(w => w.Kind == WorldObjectWordKind.Trailer && w.Ordinal == ordinal)?.Value;
		}

		/// <summary>
		///     True while this node still has something to give. Health bottoms out at 1 in every capture rather than
		///     0, and the node despawns there, so exhausted is at or below the exhausted floor rather than zero.
		/// </summary>
		public bool IsHarvestable => HarvestCatalog.IsHarvestable(Row.DisplayCategory, Row.DisplayId) && (Health ?? HarvestCatalog.NodeMaxHealth) > HarvestCatalog.ExhaustedHealth;

		/// <summary>
		///     The quest gate travels with the row: an object no player quest reveals is absent entirely.
		/// </summary>
		public bool SpawnsFor(IReadOnlySet<uint> quests)
		{
			return Row.SpawnsFor(quests);
		}
	}
}
