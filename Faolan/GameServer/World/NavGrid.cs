using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     The path planner for a moving NPC: whether it can walk straight to a point, and if not, the corners of a
	///     route round whatever is in the way.
	/// </summary>
	/// <remarks>
	///     <para>
	///         Retail routes its chasers. Over 14,099 short retail chase segments that end beside a player, 82% are a
	///         straight two-point path, and the rest carry 3-10 points that bend up to 9.6u off the straight line. The
	///         bends sit on fixed points: 68% of the corners lie exactly on a half-unit grid (no endpoint does), and 458
	///         of the 2,029 distinct corners recur across separate chases. That is a server-side nav graph, and the client
	///         does not ship it, so this plans its own over the walk surface (<see cref="IWalkSurface" />, the baked
	///         heightmap and collision mesh) on the same half-unit grid. <c>--report chase-paths</c> measures it
	///         against the captured paths.
	///     </para>
	///     <para>
	///         A* over grid points <see cref="CellSize" /> apart, eight-connected, where an edge is one
	///         <see cref="IWalkSurface.Step" /> and a diagonal also needs both of its orthogonal steps, so a route never
	///         cuts the corner of a wall. A node is keyed by its height band as well as its grid point, so a bridge and
	///         the trench under it are different places. The grid route is then pulled taut: a corner survives only
	///         where the straight walk from the previous one is blocked.
	///     </para>
	/// </remarks>
	public sealed class NavGrid(IWalkSurface surface)
	{
		/// <summary>The grid spacing, retail's: its corners sit on multiples of half a unit.</summary>
		public const float CellSize = 0.5f;

		/// <summary>How many nodes one plan may expand before it settles for the closest point it reached.</summary>
		/// <remarks>
		///     Ours. A detour round a building expands a few hundred; this bounds a plan into a dead end, which expands
		///     all of them (about 0.04 ms each on City of Tortage, <c>--report chase-paths</c>).
		/// </remarks>
		public const int MaxExpansions = 2500;

		/// <summary>How many grid steps <see cref="_steps" /> holds before it starts over.</summary>
		/// <remarks>Ours: a few tens of megabytes at most, and a busy map re-fills what it walks within a few plans.</remarks>
		private const int MaxCachedSteps = 400_000;

		/// <summary>How far outside the box spanned by the start and the goal a route may wander.</summary>
		/// <remarks>
		///     Ours, and generous: retail's longest measured bend is 9.6u off the straight line, but the way out of a
		///     trench can be its ramp 20u along it. <see cref="MaxExpansions" /> is what bounds the cost.
		/// </remarks>
		public const float SearchMargin = 32f;

		/// <summary>The height of one band of the node key, which separates stacked walkable layers.</summary>
		private const float LayerBand = 2f;

		/// <summary>
		///     How much closer to the goal a route that cannot reach it must end, for that partial route to be worth
		///     walking rather than standing put.
		/// </summary>
		private const float PartialGain = 1f;

		private static readonly float Sqrt2 = MathF.Sqrt(2f);

		// The answer to every grid step a plan has asked the surface, NaN for a blocked one, keyed by the node it was
		// taken from and the neighbour it goes to. The geometry never changes, so chasers in the same street share the
		// work. Plans run on several zones' loops at once, hence the concurrent map.
		private readonly ConcurrentDictionary<(uint Map, int X, int Z, int Layer, int Neighbour), float> _steps = new();

		private int _stepCount;

		private static readonly (int Dx, int Dz)[] Neighbours =
		[
			(1, 0), (-1, 0), (0, 1), (0, -1),
			(1, 1), (1, -1), (-1, 1), (-1, -1)
		];

		/// <summary>Whether there is anything to plan against on <paramref name="mapId" />.</summary>
		public bool Covers(uint mapId)
		{
			return surface.Covers(mapId);
		}

		/// <summary>
		///     Whether a walker at <paramref name="from" /> can walk the straight line to <paramref name="to" />, taken as
		///     steps no longer than <see cref="CellSize" />. Open on a map the surface does not cover.
		/// </summary>
		public bool CanWalk(uint mapId, Vector3 from, Vector3 to)
		{
			return WalkEnd(mapId, from, to) != null;
		}

		/// <summary>
		///     The height a walker at <paramref name="from" /> ends the straight line to <paramref name="to" /> at, taken
		///     as <see cref="CanWalk" /> takes it; null when the line is refused. <paramref name="from" />'s own height on a
		///     map the surface does not cover.
		/// </summary>
		/// <remarks>
		///     Where the line ends is not where it aims: under a deck, the line to a player standing on it walks to the
		///     ground beneath them.
		/// </remarks>
		public float? WalkEnd(uint mapId, Vector3 from, Vector3 to)
		{
			if (!surface.Covers(mapId))
				return from.Y;

			var dx = to.X - from.X;
			var dz = to.Z - from.Z;
			var steps = (int)MathF.Ceiling(MathF.Sqrt(dx * dx + dz * dz) / CellSize);
			var at = from;
			for (var i = 1; i <= steps; i++)
			{
				var t = (float)i / steps;
				var x = from.X + dx * t;
				var z = from.Z + dz * t;
				if (surface.Step(mapId, at, x, z) is not { } y)
					return null;

				at = new Vector3(x, y, z);
			}

			return at.Y;
		}

		/// <summary>
		///     Whether every step of <see cref="CellSize" /> from <paramref name="from" />, in all eight directions, is
		///     refused: a walker standing in a gap of the collision mesh, on a spot with a drop on every side, or inside a
		///     solid whose faces its own body test hits on the way out. False on a map the surface does not cover.
		/// </summary>
		public bool Boxed(uint mapId, Vector3 from)
		{
			if (!surface.Covers(mapId))
				return false;

			for (var dx = -1; dx <= 1; dx++)
			for (var dz = -1; dz <= 1; dz++)
			{
				if ((dx != 0 || dz != 0) && surface.Step(mapId, from, from.X + dx * CellSize, from.Z + dz * CellSize) != null)
					return false;
			}

			return true;
		}

		/// <summary>
		///     Whether walking the straight line from <paramref name="from" /> to <paramref name="to" /> anyway would go
		///     over a drop deeper than <see cref="TerrainService.MaxStepDrop" />: off a bridge, a wall top or a ledge.
		/// </summary>
		/// <remarks>
		///     A line <see cref="CanWalk" /> refuses for a wall or a steep climb is not a fall: walked anyway, the
		///     client stops the walker at the wall. One over a drop puts it at the bottom. The walk starts from the
		///     ground under <paramref name="from" />, so a walker the model already holds over a drop is not frozen
		///     there: every step from it would otherwise count as the fall it has already taken.
		/// </remarks>
		public bool FallsOff(uint mapId, Vector3 from, Vector3 to)
		{
			if (!surface.Covers(mapId))
				return false;

			var dx = to.X - from.X;
			var dz = to.Z - from.Z;
			var steps = (int)MathF.Ceiling(MathF.Sqrt(dx * dx + dz * dz) / CellSize);
			var at = surface.Land(mapId, from, from.X, from.Z) is { } ground ? new Vector3(from.X, MathF.Min(from.Y, ground), from.Z) : from;
			for (var i = 1; i <= steps; i++)
			{
				var t = (float)i / steps;
				var x = from.X + dx * t;
				var z = from.Z + dz * t;
				if (surface.Land(mapId, at, x, z) is not { } y)
					continue;

				if (at.Y - y > TerrainService.MaxStepDrop)
					return true;

				at = new Vector3(x, y, z);
			}

			return false;
		}

		/// <summary>
		///     The corners of a route from <paramref name="from" /> to within <paramref name="arriveWithin" /> of
		///     <paramref name="to" /> (horizontally), the last one where the route ends.
		/// </summary>
		/// <returns>
		///     The corners, in walking order. When the goal cannot be reached inside the search, the route to the point
		///     closest to it, with <paramref name="reached" /> false; null when not even that gets
		///     <see cref="PartialGain" /> closer, or the map is not covered.
		/// </returns>
		public List<Vector3>? Plan(uint mapId, Vector3 from, Vector3 to, float arriveWithin, out bool reached, int maxExpansions = MaxExpansions)
		{
			reached = false;
			if (!surface.Covers(mapId))
				return null;

			var arrive = MathF.Max(arriveWithin, CellSize);
			var minX = (int)MathF.Floor((MathF.Min(from.X, to.X) - SearchMargin) / CellSize);
			var maxX = (int)MathF.Ceiling((MathF.Max(from.X, to.X) + SearchMargin) / CellSize);
			var minZ = (int)MathF.Floor((MathF.Min(from.Z, to.Z) - SearchMargin) / CellSize);
			var maxZ = (int)MathF.Ceiling((MathF.Max(from.Z, to.Z) + SearchMargin) / CellSize);

			var nodes = new List<Node>();
			var index = new Dictionary<(int X, int Z, int Layer), int>();
			var open = new PriorityQueue<int, float>();

			var sx = (int)MathF.Round(from.X / CellSize);
			var sz = (int)MathF.Round(from.Z / CellSize);
			// The walker stands off the grid; its first point is the grid point under it, at the height it stands at.
			var startY = surface.Step(mapId, from, sx * CellSize, sz * CellSize) ?? from.Y;
			nodes.Add(new Node(sx, sz, startY, 0f, -1));
			index[(sx, sz, Layer(startY))] = 0;
			open.Enqueue(0, Heuristic(sx, sz, to));

			var best = 0;
			var bestH = Miss(nodes[0], to);
			var goal = -1;
			var expanded = 0;
			Span<bool> sideOpen = stackalloc bool[4];

			while (open.TryDequeue(out var current, out var priority) && expanded < maxExpansions)
			{
				var node = nodes[current];
				if (priority > node.G + Heuristic(node.X, node.Z, to) + 1e-3f)
					continue; // a stale entry: this node was reached more cheaply since

				var h = Miss(node, to);
				if (h <= arrive)
				{
					goal = current;
					break;
				}

				if (h < bestH)
				{
					bestH = h;
					best = current;
				}

				expanded++;
				var at = Position(node);
				// Whether each orthogonal step (+x, -x, +z, -z, the order of Neighbours) is open. They come first, so
				// the diagonals after them read their sides from here rather than stepping them again.
				sideOpen.Clear();
				for (var n = 0; n < Neighbours.Length; n++)
				{
					var (ndx, ndz) = Neighbours[n];
					var nx = node.X + ndx;
					var nz = node.Z + ndz;
					if (nx < minX || nx > maxX || nz < minZ || nz > maxZ)
						continue;

					// A diagonal needs both of its sides: otherwise it slips through the corner where two walls meet.
					if (ndx != 0 && ndz != 0 && !(sideOpen[ndx > 0 ? 0 : 1] && sideOpen[ndz > 0 ? 2 : 3]))
						continue;

					if (GridStep(mapId, node, at, n, nx, nz) is not { } ny)
						continue;

					if (n < 4)
						sideOpen[n] = true;

					var g = node.G + (ndx != 0 && ndz != 0
						? CellSize * Sqrt2
						: CellSize);
					var key = (nx, nz, Layer(ny));
					if (index.TryGetValue(key, out var known))
					{
						if (g >= nodes[known].G)
							continue;

						nodes[known] = nodes[known] with { G = g, Parent = current, Y = ny };
						open.Enqueue(known, g + Heuristic(nx, nz, to));
						continue;
					}

					index[key] = nodes.Count;
					nodes.Add(new Node(nx, nz, ny, g, current));
					open.Enqueue(nodes.Count - 1, g + Heuristic(nx, nz, to));
				}
			}

			if (goal < 0)
			{
				if (Miss(nodes[0], to) - bestH < PartialGain)
					return null;

				goal = best;
			}
			else
				reached = true;

			var route = new List<Vector3>();
			for (var i = goal; i >= 0; i = nodes[i].Parent)
				route.Add(Position(nodes[i]));
			route.Add(from);
			route.Reverse();
			return Taut(mapId, route);
		}

		// One step from a grid node to its neighbour `n`, through the cache.
		private float? GridStep(uint mapId, Node node, Vector3 at, int n, int nx, int nz)
		{
			var key = (mapId, node.X, node.Z, Layer(node.Y), n);
			if (_steps.TryGetValue(key, out var cached))
				return float.IsNaN(cached)
					? null
					: cached;

			var y = surface.Step(mapId, at, nx * CellSize, nz * CellSize);
			// Counted here rather than read off the map: ConcurrentDictionary.Count takes every lock it has.
			if (Interlocked.Increment(ref _stepCount) > MaxCachedSteps)
			{
				_steps.Clear();
				Interlocked.Exchange(ref _stepCount, 0);
			}

			_steps[key] = y ?? float.NaN;
			return y;
		}

		/// <summary>
		///     The grid route pulled taut: each corner is the last point the walk from the previous corner reaches in a
		///     straight line.
		/// </summary>
		private List<Vector3> Taut(uint mapId, List<Vector3> route)
		{
			var corners = new List<Vector3>();
			var anchor = 0;
			for (var i = anchor + 2; i < route.Count; i++)
			{
				if (CanWalk(mapId, route[anchor], route[i]))
					continue;

				anchor = i - 1;
				corners.Add(route[anchor]);
			}

			corners.Add(route[^1]);
			return corners;
		}

		/// <summary>
		///     How far a node is from the goal: its horizontal distance, plus the height between them beyond
		///     <see cref="ArriveHeight" />. On horizontal distance alone the ground under a deck was the deck: a chaser
		///     after a player on the raised walkway over the City of Tortage (4020) market stalls arrived beneath them
		///     and stood there.
		/// </summary>
		private static float Miss(Node n, Vector3 to)
		{
			return HorizontalTo(n, to) + MathF.Max(0f, MathF.Abs(n.Y - to.Y) - ArriveHeight);
		}

		/// <summary>
		///     The height a node may stand off the goal and still be at it: a melee mob's vertical reach
		///     (<see cref="WorldState.NpcMeleeVerticalReach" />), so a route ends where its walker can swing.
		/// </summary>
		public const float ArriveHeight = WorldState.NpcMeleeVerticalReach;

		private static int Layer(float y)
		{
			return (int)MathF.Floor(y / LayerBand);
		}

		private static Vector3 Position(Node n)
		{
			return new Vector3(n.X * CellSize, n.Y, n.Z * CellSize);
		}

		private static float HorizontalTo(Node n, Vector3 to)
		{
			var dx = n.X * CellSize - to.X;
			var dz = n.Z * CellSize - to.Z;
			return MathF.Sqrt(dx * dx + dz * dz);
		}

		// Octile distance: the exact cost of the cheapest eight-connected walk on open ground, so A* stays optimal.
		private static float Heuristic(int x, int z, Vector3 to)
		{
			var dx = MathF.Abs(x * CellSize - to.X);
			var dz = MathF.Abs(z * CellSize - to.Z);
			return MathF.Max(dx, dz) + (Sqrt2 - 1f) * MathF.Min(dx, dz);
		}

		private readonly record struct Node(int X, int Z, float Y, float G, int Parent);
	}
}
