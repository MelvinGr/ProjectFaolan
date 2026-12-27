using System;
using System.Collections.Generic;
using System.Linq;
using Faolan.Importer.Captures;

namespace Faolan.Importer.Extractors
{
	/// <summary>
	///     Tells a creature a fight dragged off its placement from one that is engaged where it stands, over every
	///     capture of a run.
	/// </summary>
	/// <remarks>
	///     Being engaged with a player (<see cref="NpcSpawnEntry.IsChasing" />) does not by itself mean being displaced:
	///     over the 540 dumps, 1,065 of the 2,559 spots a creature was engaged on are within 1u of an at-peace sighting
	///     of its type. A chase rarely ends on one bit-exact position twice, so an engaged creature counts as at home
	///     when its type was seen on that exact position
	///     <list type="bullet">
	///         <item>engaged with a different target, in any capture (88 spots, 81 of them near an at-peace sighting); or</item>
	///         <item>
	///             as the same creature with the same target at least <see cref="HeldFor" /> later. A shorter gap is one
	///             fight re-streamed as the viewer moves.
	///         </item>
	///     </list>
	///     A Wharf Rat Guttersnipe of the Tarantia Commons holds (610.753, 72.889, 804.556) for 37 minutes against two
	///     players, 21.9u from the nearest at-peace sighting of its type.
	/// </remarks>
	public sealed class ChaseFilter
	{
		/// <summary>How long one creature must hold a position against one target for the position to be its own.</summary>
		public static readonly TimeSpan HeldFor = TimeSpan.FromMinutes(2);

		private readonly HashSet<Spot> _held;

		private ChaseFilter(HashSet<Spot> held)
		{
			_held = held;
		}

		/// <param name="captures">Each capture with everything <see cref="NpcSpawnExtractor.Extract" /> found in it.</param>
		public static ChaseFilter Build(IEnumerable<(NamedCapture Capture, IReadOnlyList<NpcSpawnEntry> Spawns)> captures)
		{
			var engaged = new List<(Spot Spot, string Capture, uint Handle, uint Target, long Ticks)>();
			foreach (var (capture, spawns) in captures)
			{
				var npcHandles = spawns.Select(e => e.Handle).ToHashSet();
				engaged.AddRange(spawns.Where(e => e.TemplateId != 0 && e.PetOwner == 0 && e.IsChasing(npcHandles))
					.Select(e => (Spot.Of(e), capture.Name, e.Handle, e.EngagedWith, capture.Packets[e.SourceIndex].Ticks)));
			}

			return new ChaseFilter(engaged.GroupBy(s => s.Spot)
				.Where(spot => spot.Select(s => s.Target).Distinct().Count() > 1
				               || spot.GroupBy(s => (s.Capture, s.Handle)).Any(g => g.Max(s => s.Ticks) - g.Min(s => s.Ticks) >= HeldFor.Ticks))
				.Select(spot => spot.Key)
				.ToHashSet());
		}

		/// <summary>True when the creature's position is a chase snapshot rather than a placement.</summary>
		/// <param name="e">The sighting.</param>
		/// <param name="npcHandles">Every NPC handle the sighting's own capture spawned.</param>
		public bool IsDisplaced(NpcSpawnEntry e, IReadOnlySet<uint> npcHandles)
		{
			return e.IsChasing(npcHandles) && !_held.Contains(Spot.Of(e));
		}

		private readonly record struct Spot(uint MapId, uint TemplateId, float X, float Y, float Z)
		{
			public static Spot Of(NpcSpawnEntry e)
			{
				return new Spot(e.MapId, e.TemplateId, e.X, e.Y, e.Z);
			}
		}
	}
}
