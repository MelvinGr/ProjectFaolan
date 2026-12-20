using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Core.Database.Tables
{
	// A triggered ambush: an NPC that does not stand in the world at all until a player advances a particular quest
	// goal or uses a particular world object, at which point it appears and attacks them. The third trigger shape, alongside
	// quest-gated visibility (the NPC is there, only some players see it) and the proximity lure
	// (`NpcEncounter` - the NPC is there and turns into something else).
	//
	// Decoded from `xxx_mage-necromancer_login_play2_tortage_city_first-quests`: picking up the first Quarry
	// Stonebrick for quest 12371 ("Get 3 stone bricks") grants the item at t=315.6 and a `Bat Demon` spawns at
	// t=318.6, 3.6 u from the brick, arriving with the player already on its hate list. It is the only genuine
	// mid-session NPC spawn in that capture - every other NPC arrives in the world-entry stream - and it despawns
	// again at t=372.9.
	//
	// Hand-authored, not harvested, exactly as `NpcEncounter` is: nothing on the wire states the trigger or the
	// delay, so they are read off one capture's timeline and written here.
	//
	// The object trigger: using the Acheronian Ruins (4025) Strong Gate springs Tapah. In the level 21-22 barbarian
	// capture the gate's use (frame 41010) carries his spawn at (349.8, 44.6, 151.2) in the same frame, with the user
	// already on his hate list (41027); the level 20-21 capture springs him on the same spot (38257). He is a demon
	// boss, not a gate guard - another Tapah stands at (413.4, 39.5, 180.6) and streams before the gate is ever used.
	//
	// Keyed by (map, ambusher type) rather than by the trigger, because the load path's question is "does this
	// placement belong to an ambush?" - a `NpcSpawns` row for an ambusher is a harvest of a sprung ambush, not a
	// creature that stands there, and the population loader skips it on that lookup (`Covers`). Keying by the trigger
	// would make that a scan.
	[PrimaryKey(nameof(MapId), nameof(NpcTemplateId))]
	public class NpcAmbush
	{
		public uint MapId { get; set; }

		[ForeignKey(nameof(MapId))]
		public virtual Map Map { get; set; } = null!;

		// What springs. A type, not a placement - it is spawned from its stat core the way an encounter boss is.
		public uint NpcTemplateId { get; set; }

		[ForeignKey(nameof(NpcTemplateId))]
		public virtual NpcTemplate NpcTemplate { get; set; } = null!;

		// The goal whose first advance springs it (12371 / 3495 - "Get 3 stone bricks"). Only the first: the captured
		// session picks up all three bricks and gets exactly one Bat Demon. Null for an object-triggered ambush; a row
		// has exactly one trigger, the goal or `TriggerWorldObjectId`.
		public uint? QuestDefinitionId { get; set; }

		[ForeignKey(nameof(QuestDefinitionId))]
		public virtual QuestDefinition? QuestDefinition { get; set; }

		public uint? GoalId { get; set; }

		[ForeignKey(nameof(GoalId))]
		public virtual QuestGoalDefinition? Goal { get; set; }

		// The world object whose use springs it - only a use that opens it from closed, so the Strong Gate gives one
		// Tapah per opening rather than one per click on a gate already standing open.
		public uint? TriggerWorldObjectId { get; set; }

		[ForeignKey(nameof(TriggerWorldObjectId))]
		public virtual WorldObject? TriggerWorldObject { get; set; }

		// How long after the goal advances the body arrives. The trigger effects are immediate at the pickup and the
		// NPC follows ~3 s later - two distinct steps, not one spawn.
		public float DelaySeconds { get; set; }

		// How far from the player it lands, in world units. Retail anchors on the interacted object (3.6 u from the
		// brick); we anchor on the player standing at it, which is the same spot to within the interaction range.
		public float AnchorDistance { get; set; }

		// Where it lands, when retail puts it on a fixed spot rather than beside the player: Tapah arrives at the same
		// point in both captured openings of the Strong Gate, 18 u from the gate. Null (all three) anchors on the
		// player by `AnchorDistance`.
		public float? SpotX { get; set; }
		public float? SpotY { get; set; }
		public float? SpotZ { get; set; }

		/// <summary>How far from <see cref="SpotX" />/<see cref="SpotZ" /> a placement of this type counts as a harvest of the spring.</summary>
		/// <remarks>
		///     Wide enough for the spot to absorb a capture that caught the ambusher a step off it, and far short of the
		///     70 u to the Tapah who really stands in the Ruins, so a fixed-spot ambush hides only its own harvests.
		/// </remarks>
		public const float SpotRadius = 10f;

		/// <summary>Whether a placement of <paramref name="templateId" /> at (x, z) is a harvest of this ambush firing.</summary>
		/// <remarks>
		///     An ambush with no fixed spot claims every placement of its type: it springs wherever the player stands, so
		///     its type never stands anywhere. A fixed-spot ambush claims only the placements on its spot, because its
		///     type may also be a creature in its own right elsewhere on the map.
		/// </remarks>
		public bool Covers(uint mapId, uint templateId, float x, float z)
		{
			if (templateId != NpcTemplateId)
				return false;
			if (SpotX is not { } sx || SpotZ is not { } sz)
				return true;

			var dx = x - sx;
			var dz = z - sz;
			return mapId == MapId && dx * dx + dz * dz <= SpotRadius * SpotRadius;
		}
	}
}
