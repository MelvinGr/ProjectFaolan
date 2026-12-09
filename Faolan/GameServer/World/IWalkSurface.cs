using System.Numerics;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     The ground an NPC walks on, as the path planner (<see cref="NavGrid" />) asks about it: one short step at a
	///     time.
	/// </summary>
	/// <remarks>
	///     <see cref="TerrainService" /> answers it from the baked heightmap and collision mesh. Tests answer it from a
	///     synthetic map, which is why the planner takes this rather than the service.
	/// </remarks>
	public interface IWalkSurface
	{
		/// <summary>
		///     Whether there is anything to plan against on <paramref name="mapId" />. Without it every step is open and
		///     the planner leaves movement as a straight line.
		/// </summary>
		bool Covers(uint mapId);

		/// <summary>
		///     The height a walker standing at <paramref name="from" /> lands at after one short step to
		///     (<paramref name="x" />, <paramref name="z" />), or null when it cannot take that step: a rise too steep to
		///     climb, a drop too deep to step down, or collision geometry in the way of its body.
		/// </summary>
		float? Step(uint mapId, Vector3 from, float x, float z);

		/// <summary>
		///     The height a walker standing at <paramref name="from" /> comes down at, at (<paramref name="x" />,
		///     <paramref name="z" />), whatever the step limits and collision say: where it would end up if it walked
		///     there anyway. Null off the grid.
		/// </summary>
		float? Land(uint mapId, Vector3 from, float x, float z);
	}
}
