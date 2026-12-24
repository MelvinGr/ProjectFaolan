using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Core.Database.Tables
{
	// Which array a WorldObjectWord belongs to. Both live in one table because both are plain u32 sequences read
	// from the same record - the kind is what says where in it they sit.
	public enum WorldObjectWordKind : byte
	{
		// A node of the object's kd-tree/bounds node list, 6 words per node. Not kd-tree geometry: it is a
		// standing particle effect and where it stands -
		//
		//     [effect] [x*100] [y*100] [z*100] [rotation] [attractor]
		//
		// `effect` (ordinal 0) is an RDB 1010207 record - the particle-effect type. `attractor` (ordinal 5) is the
		// attachment point, the same slot `SimpleDynelVisualChangeCodec.StartParticleEffect` carries. 34 or 35 hangs the
		// effect on that bone and the position is the offset from it, almost always zero; 0 leaves it free-standing at
		// the position, the client's own `if (attractor < 1)` rule for the visual-change payload.
		//
		// The position (ordinals 1-3) is floats in world centimetres, the scale `StartParticleEffectActionCodec` uses.
		// With attractor 0 it is often the object's own position exactly; on the "Bounty Hunter Contract" of map 3020 it is
		// a point about 5 m away.
		//
		// `rotation` (ordinal 4) is a float in degrees, the field the visual-change payload carries under the same name. It
		// is 0 in nearly every captured node. Five destructibles with effect 714134 fill it, and there it is the yaw that
		// faces the effect to the middle of the ring they stand in, 0 looking along +z and 90 along +x.
		//
		// The list is live state. An object can gain and lose an effect while it stands, so a node seen in one capture is
		// not proof that the object always shows it.
		//
		// The order differs from the visual-change payload's `[effect][attractor][rotation][x][y][z]`: two layouts
		// over the same fields, not one layout read two ways.
		GeometryNode = 0,

		// The per-class trailer after the geometry record: 5 words for Destructible, 1 for Door and Climbing,
		// none for SimpleDynel. See WorldObjectGeometryCodec.
		Trailer = 1
	}

	// One 32-bit word of a [[WorldObject]]'s geometry record, in wire order. Keyed by the natural composite
	// (WorldObjectId, Kind, Ordinal) - like [[PatrolNodeWord]] - and cascade-deleted with its object.
	//
	// Replaces part of the KdTreeTail blob. Values stay raw u32 bits rather than floats: the node words'
	// types mix ids and floats (see GeometryNode) and the trailer's are only partly known,
	// and the record has to round-trip bit-for-bit.
	[PrimaryKey(nameof(WorldObjectId), nameof(Kind), nameof(Ordinal))]
	public class WorldObjectWord
	{
		public uint WorldObjectId { get; set; }

		[ForeignKey(nameof(WorldObjectId))]
		public virtual WorldObject WorldObject { get; set; } = null!;

		public WorldObjectWordKind Kind { get; set; }

		public uint Value { get; set; }

		public int Ordinal { get; set; }
	}
}
