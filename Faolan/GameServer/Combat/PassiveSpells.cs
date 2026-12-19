using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;

namespace Faolan.GameServer.Combat
{
	/// <summary>
	///     Which spells are passives, and which of them a character knows - the spells a
	///     <c>MustHavePassiveAbilityRunning</c> gate and a passive's stat modifiers read as running without a buff.
	/// </summary>
	/// <remarks>
	///     <para>
	///         A passive is taught by a feat and never cast or put on the buff bar. <c>Ring of Fire</c> (4282304) is
	///         the case: cast time 0, a 10 ms duration and no mana cost, the shape of 113 feat-taught spells. A recast
	///         does not separate them: 83 of the 113 state one, <c>Ring of Fire</c>'s own 6000 among them, so the
	///         rule does not read it. A castable a character knows is not running while it is down - <c>Storm Blood</c>
	///         (500 ms cast, 10 s buff), the 4-hour Mitra prayers - so knowing a spell counts only for a passive. No
	///         <c>ClassSpells</c> row has the passive shape.
	///     </para>
	///     <para>
	///         The test per spell is cached for the process: the catalog is the importer's, and a cast asks it for
	///         every spell the caster knows.
	///     </para>
	/// </remarks>
	public sealed class PassiveSpells
	{
		/// <summary>The duration every feat-taught passive states, in ms.</summary>
		public const uint PassiveDurationMs = 10;

		private readonly ICatalogRepository _catalog;
		private readonly ICharacterProgressionRepository _progression;
		private readonly ConcurrentDictionary<uint, bool> _isPassive = new ConcurrentDictionary<uint, bool>();

		public PassiveSpells(ICatalogRepository catalog, ICharacterProgressionRepository progression)
		{
			_catalog = catalog;
			_progression = progression;
		}

		/// <summary>The passive rule over one catalog row.</summary>
		public static bool IsPassive(Spell spell)
		{
			return spell.CastTime == 0 && spell.DurationMs is > 0 and <= PassiveDurationMs && spell.ManaCost == 0;
		}

		/// <summary>The passives among the spells <paramref name="characterId" /> knows.</summary>
		public async Task<IReadOnlySet<uint>> KnownBy(uint characterId)
		{
			var known = new HashSet<uint>();
			foreach (var row in await _progression.GetCharacterSpells(characterId))
				if (await IsPassive(row.SpellId))
					known.Add(row.SpellId);

			return known;
		}

		private async Task<bool> IsPassive(uint spellId)
		{
			if (_isPassive.TryGetValue(spellId, out var cached))
				return cached;

			var passive = await _catalog.GetSpell(spellId) is { } spell && IsPassive(spell);
			_isPassive[spellId] = passive;
			return passive;
		}
	}
}
