using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.GameServer.World;

namespace Faolan.GameServer.Combat
{
	/// <summary>
	///     Picks the secondary targets a melee swing cleaves into.
	/// </summary>
	/// <remarks>
	///     <para>
	///         An AoC swing damages an area in front of the attacker, not just the selected target - Funcom's own
	///         quickstart: "Your attacks deal damage in a small area in front of you. You'll always do more damage to
	///         your primary target, but you should be mindful of other nearby enemies!"
	///     </para>
	///     <para>
	///         The cone is attacker-centred rather than target-centred, so it never cleaves into a mob standing behind
	///         the target and away from the attacker. Facing comes off the move record's yaw-only quaternion
	///         (docs/re/chardcmove-grammar.md - <c>2*atan2(qy, qw)</c>, within 7.5 degrees of the travel direction on
	///         90% of sustained straight runs).
	///     </para>
	///     <para>
	///         The directional arc a swing is aimed at (left/overhead/right) and its shield mitigation are a separate
	///         mechanic, and independent of this: the direction picks which of the defender's guards you meet, this
	///         cone picks who you meet.
	///     </para>
	/// </remarks>
	public static class CombatTargeting
	{
		/// <summary>How far from the attacker a swing reaches, in world units.</summary>
		/// <remarks>
		///     <para>
		///         No shipped number states it (the client's tweak table carries no melee reach entry;
		///         <c>TWK_Selection_Radius</c> 10 is targeting, not damage), so it is measured: retail's acks say whether
		///         each player swing damaged its selected target, and the distance to that target falls off at 4u. Swings
		///         at a target within 45 degrees of the attacker's facing land 96-99% of the time out to 3u, 85% at
		///         3-3.5u, 82% at 3.5-4u and 36% at 4-4.5u (<c>--report melee-facing</c>, the 151-dump corpus). The
		///         residual hits past 4u are mostly chasing mobs whose tracked position is the destination of their walk
		///         rather than where they stood.
		///     </para>
		///     <para>
		///         It is a distance on the ground plane, because that is how it was measured, and on a slope a 3-D
		///         distance would make it shorter than retail's. Height is bounded on its own by the same number
		///         (<see cref="IsWithinReach" />), so a mob on a ledge above you stays out of reach.
		///     </para>
		///     <para>
		///         One number, deliberately: it bounds the swing itself - whether the selected target is reachable at all
		///         - as well as the cleave splash, because they are the same physical reach. Two constants would let a
		///         swing land on a primary the splash could not have touched.
		///     </para>
		/// </remarks>
		public const float SwingReach = 4f;

		// The cleave's reach is the swing's reach - see SwingReach. Its own name because the cleave call site reads
		// better for it, not because the two can differ.
		public const float DefaultCleaveReach = SwingReach;

		/// <summary>
		///     The half-angle of the swing's frontal arc, in degrees: a target more than this far off the attacker's
		///     facing is not hit.
		/// </summary>
		/// <remarks>
		///     Measured off retail's acks with the angle read when the ack arrives (when the server resolved the
		///     swing), targets 1-5u away: 94-98% of swings damage the selected target in every 5-degree bin out to 45,
		///     88% at 45-50, then 29% at 50-55 and 20-44% beyond (<c>--report melee-facing</c>). When such a swing does
		///     not damage the selected target, the ack lists no victim or only other mobs in front, never the target at
		///     zero, so it is not a miss roll: the swing simply did not meet it. The cleave cone uses the same arc.
		/// </remarks>
		public const float SwingHalfAngleDegrees = 50f;

		/// <summary>
		///     Half the arc of a spell's <c>ConeFormula</c> area. The arc is the element's own key 213 and is not
		///     imported into <c>SpellAreaEffects</c>, so this is the one every Demonologist `Waves of Flame` rank
		///     states (213 = 90, 212 = -45; <c>docs/rdb/spell-record-fields.md</c>). Cones with another arc (mount
		///     sweeps state 60-140) take this one until the column exists.
		/// </summary>
		public const float SpellConeHalfAngleDegrees = 45f;

		/// <summary>
		///     Inside this distance the target is in contact with the attacker and the facing test does not apply.
		/// </summary>
		/// <remarks>
		///     Measured on the ground plane: of retail's swings more than 50 degrees off the attacker's facing, 86% (44 of
		///     51) damage the selected target under 1u, against 26% (25 of 97) at 1-2u. The drop falls inside the one
		///     0.25u bin at 1u, both by the distance when the swing was sent and when the ack arrived, so the edge is a
		///     step in the data rather than position noise fading out (<c>--report melee-facing</c>, CONTACT-EDGE). The
		///     samples are small; the 15-degree CONTACT table shows the exemption covers behind the attacker too.
		/// </remarks>
		public const float ContactDistance = 1f;

		public const float DefaultCleaveHalfAngleDegrees = SwingHalfAngleDegrees;

		// Default cap on secondary (cleave) targets per swing, so a swing into a big pack doesn't nuke the whole zone.
		public const int DefaultMaxCleaveTargets = 4;

		/// <summary>
		///     The hostile, living NPCs a swing by <paramref name="attacker" /> cleaves into: entities inside the
		///     frontal cone, ordered nearest-first and capped to <paramref name="max" />.
		/// </summary>
		/// <remarks>
		///     Players, dead entities and non-hostile NPCs are excluded - quest-givers and vendors standing nearby must
		///     never take splash. The primary target is excluded here because it is the ack's first result; whether the
		///     swing meets it at all is <see cref="ResolveSwingReach" />, which holds it to the same arc.
		/// </remarks>
		/// <param name="named">
		///     The secondaries the client's own swing met, from its request (<see cref="BehaviorTailScan.SwingTargets" />):
		///     when given, only those can be cleaved. The client keeps a pending entry per target it named and shows a hit
		///     number only for those, so a victim it did not name takes the damage with no number; retail's ack stays
		///     inside the request's list on all but 4% of swings. Null keeps the cone alone.
		/// </param>
		public static IReadOnlyList<WorldEntity> CleaveTargets(Zone zone, WorldEntity attacker, WorldEntity? primary, float reach,
			float halfAngleDegrees, int max, IReadOnlyCollection<uint>? named = null)
		{
			if (zone == null || attacker == null || max <= 0)
				return [];

			var facing = Facing(attacker);
			// The zone query is a sphere; the reach is a cylinder (ground distance and height each up to reach), whose
			// farthest corner is reach * sqrt(2) away.
			return zone
				.EntitiesInRange(attacker.Position, reach * MathF.Sqrt(2f), attacker.Handle)
				.Where(e => e.Handle != primary?.Handle)
				.Where(e => named == null || named.Contains(e.Handle))
				.Where(e => e is { IsPlayer: false, Hostile: true, IsDead: false })
				.Where(e => IsWithinReach(attacker.Position, e.Position, reach))
				.Where(e => IsInFrontOf(attacker.Position, facing, e.Position, halfAngleDegrees))
				.OrderBy(e => GroundDistance(e.Position, attacker.Position))
				.Take(max)
				.ToList();
		}

		/// <summary>
		///     Whether a swing by <paramref name="attacker" /> can physically reach the target the client named, and
		///     why not when it cannot.
		/// </summary>
		/// <remarks>
		///     <para>
		///         The target handle is the client's, so this is the only thing bounding a melee swing: the client
		///         checks a spell's range itself and never sends an out-of-range cast, but it always sends the swing.
		///     </para>
		///     <para>
		///         The target must be resolved through <see cref="WorldState.ZoneForEntity" /> - the attacker's
		///         (MapId, InstanceId) - and not through <c>TryGetZone(MapId)</c>, which resolves the default instance
		///         only and so misses on any <c>MapInstanceMode.Solo</c> map such as Tortage Island (4010), leaving the
		///         guard open. <c>MeleeReachTests</c> pins that case.
		///     </para>
		///     <para>
		///         A target the attacker's zone cannot place is <see cref="MeleeReach.TargetNotInZone" />, not
		///         reachable: you cannot hit what the world cannot put next to you, and letting it through only buys a
		///         hit-react and a floating damage number for a hit the damage path refuses anyway. The caller
		///         distinguishes the two because the causes differ - too far is the player's doing, not-in-zone is a
		///         targeting or interest bug on the server's side.
		///     </para>
		///     <para>
		///         Selecting a target does not aim the swing: a target in reach but more than
		///         <see cref="SwingHalfAngleDegrees" /> off the attacker's facing is <see cref="MeleeReach.NotFacing" />,
		///         unless it is inside <see cref="ContactDistance" />. Retail's acks show both rules (see the constants).
		///     </para>
		/// </remarks>
		public static MeleeReach ResolveSwingReach(WorldState world, WorldEntity attacker, uint targetHandle, out float distance)
		{
			distance = 0f;
			if (world == null || attacker == null || !world.ZoneForEntity(attacker).TryGet(targetHandle, out var target))
				return MeleeReach.TargetNotInZone;

			distance = GroundDistance(attacker.Position, target.Position);
			if (!IsWithinReach(attacker.Position, target.Position, SwingReach))
				return MeleeReach.TooFar;

			return distance <= ContactDistance || IsInFrontOf(attacker.Position, Facing(attacker), target.Position, SwingHalfAngleDegrees)
				? MeleeReach.InReach
				: MeleeReach.NotFacing;
		}

		/// <summary>
		///     Whether <paramref name="point" /> is within a swing's <paramref name="reach" /> of
		///     <paramref name="from" />: on the ground plane, the way retail's reach was measured, and in height on its
		///     own, so a target on a ledge above or below is not reached.
		/// </summary>
		public static bool IsWithinReach(Vector3 from, Vector3 point, float reach)
		{
			return GroundDistance(from, point) <= reach && MathF.Abs(point.Y - from.Y) <= reach;
		}

		/// <summary>The distance between two points on the ground plane (X/Z), height ignored.</summary>
		public static float GroundDistance(Vector3 a, Vector3 b)
		{
			var dx = b.X - a.X;
			var dz = b.Z - a.Z;
			return MathF.Sqrt(dx * dx + dz * dz);
		}

		/// <summary>
		///     An entity's facing as a yaw in radians, measured from +Z toward +X - the convention
		///     <c>Vector3.FaceTowards</c> builds and the one the move records are decoded in.
		/// </summary>
		/// <remarks>
		///     The quaternion carries the half-angle, hence the factor of two. Reading (qy, qw) as a heading pair
		///     instead scatters the result by tens of degrees.
		/// </remarks>
		public static double Facing(WorldEntity entity)
		{
			return 2.0 * Math.Atan2(entity.Rotation.Y, entity.Rotation.W);
		}

		/// <summary>
		///     Whether <paramref name="point" /> lies inside the cone of half-angle
		///     <paramref name="halfAngleDegrees" /> around <paramref name="facing" /> (radians) at
		///     <paramref name="from" />.
		/// </summary>
		/// <remarks>
		///     Height is ignored: the swing is a compass arc, and a target standing on a step is still in front of you.
		/// </remarks>
		public static bool IsInFrontOf(Vector3 from, double facing, Vector3 point, float halfAngleDegrees)
		{
			var dx = point.X - from.X;
			var dz = point.Z - from.Z;
			if (dx == 0f && dz == 0f)
				return true; // standing inside the attacker: no bearing to read

			var bearing = Math.Atan2(dx, dz);
			var relative = Math.Atan2(Math.Sin(bearing - facing), Math.Cos(bearing - facing));
			return Math.Abs(double.RadiansToDegrees(relative)) <= halfAngleDegrees;
		}
	}

	/// <summary>
	///     Why a melee swing can or cannot land on the target the client named.
	/// </summary>
	/// <remarks>
	///     Only <see cref="InReach" /> lets the swing resolve. Both refusals must be answered as an air swing (the
	///     plain echo-ack) and never dropped: a silently refused action leaves the client waiting on a reply that
	///     never comes.
	/// </remarks>
	public enum MeleeReach
	{
		InReach,
		TooFar,

		/// <summary>In reach but outside the swing's frontal arc (<see cref="CombatTargeting.SwingHalfAngleDegrees" />).</summary>
		NotFacing,
		TargetNotInZone
	}
}
