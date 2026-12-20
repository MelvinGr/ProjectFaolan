using System.Collections.Generic;
using System.Collections.Immutable;
using System.Numerics;

namespace Faolan.Core.Progression
{
	/// <summary>
	///     The world's traps: a world object that kills a player who sprints past it, with its own spell and a flash of
	///     its particle effect. Each is a server-side script retail never names on the wire; the trap object, the spell
	///     and the effect are what it shows.
	/// </summary>
	/// <remarks>
	///     A trap is no quest's: it fires on anyone, quest or not. It differs from a <c>MapHazard</c> in what it reads
	///     (the player's sprint as well as their position) and in what it sends (a hit naming its spell, and the
	///     object's flash for everyone near it), where a hazard region applies a spell or a fixed damage on entry.
	/// </remarks>
	public static class WorldTrapCatalog
	{
		/// <summary>
		///     The Black Pyramid's decapitation trap (server script <c>halloweendecaptrap</c>), the "XX Coin" in the
		///     floor of the first corridor, the one the slave of "[Halloween 2014] Thirst of the Serpent God" (19443) dies
		///     on.
		/// </summary>
		/// <remarks>
		///     <para>
		///         One capture shows it fire on a player, 12.6 s after it killed the slave: the player's move at
		///         (54.14, 10.72, 121.50), 4.68 units out, with sprint on (move flag <c>0x3A</c>, speed 8.5), brought the
		///         hit 73 ms later. The sprinting move before it, 6.37 units out, did not, so the radius lies between the
		///         two. The same player later ran straight across it at ordinary speed (flag <c>0x1A</c>, 5.3; samples 4.02
		///         and 3.95 units either side of the coin) and nothing fired. Sprinting is what sets it off, as the slave's
		///         run did.
		///     </para>
		///     <para>
		///         Its hit is the slave's (Decapitation, the whole pool five times over, death reason 10), and its flash
		///         plays 2.0 s both times before the stop. It fired twice 12.6 s apart, so it rearms within that; this
		///         server rearms it as its flash ends.
		///     </para>
		/// </remarks>
		public static readonly WorldTrap Decapitation = new("Decapitation trap", 3027, 3300321870,
			new SceneTrigger(new Vector3(54.038105f, 10.671057f, 126.18079f), 5.5f, 2f), 3976932, 0x4CA5AB, 35, 1.99f);

		private static readonly ImmutableArray<WorldTrap> All = [Decapitation];

		/// <summary>Every trap on <paramref name="mapId" /> whose trigger holds <paramref name="position" />.</summary>
		public static IEnumerable<WorldTrap> At(uint mapId, Vector3 position)
		{
			foreach (var trap in All)
			{
				if (trap.MapId == mapId && QuestGoalSceneCatalog.Inside(trap.Trigger, position))
					yield return trap;
			}
		}
	}

	/// <summary>A trap: the world object it is, where it fires, and what it does.</summary>
	/// <param name="WorldObjectId">The trap's <c>WorldObject</c> row, whose live handle its flash is sent on.</param>
	/// <param name="Trigger">Where a sprinting player sets it off.</param>
	/// <param name="SpellId">The spell its hit names.</param>
	/// <param name="EffectId">The particle effect it flashes when it fires.</param>
	/// <param name="Attractor">The attractor the flash plays at.</param>
	/// <param name="EffectSeconds">How long the flash plays before its stop; the trap rearms then.</param>
	public sealed record WorldTrap(string Name, uint MapId, uint WorldObjectId, SceneTrigger Trigger, uint SpellId, uint EffectId, uint Attractor, float EffectSeconds);
}
