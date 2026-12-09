using System;
using System.Collections.Generic;
using System.Linq;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;

namespace Faolan.GameServer.Combat
{
	/// <summary>
	///     The client's fatality groups (RDB 1010219, imported as <see cref="FatalityGroup" /> rows), and the choice of
	///     which finisher a melee fatality plays.
	/// </summary>
	/// <remarks>
	///     <para>
	///         The server names the finisher in the killing swing's ack: middle words 6/7 of the hit-result block are the
	///         group's record id and the 1-based position of the entry in it (<c>BehaviorAcks.HitResultAck</c>). All
	///         41 melee fatalities in the three local barbarian captures (levels 1-15) name one of seven of these
	///         groups (3964217, 3964223, 3964226, 3964228, 3964229, 3964230, 3964232), and every position is within the
	///         entries that character's level qualified for: 3964223 at levels 10-15 names 1, 2 or 3 (minlevels 1, 1,
	///         5), 3964217 names only 1 or 2 (minlevels 1, 1, 30). No normal swing carries either word.
	///     </para>
	///     <para>
	///         Only <see cref="FatalityGroupKind.Generic" /> groups are drawn. <see cref="FatalityGroup.Criteria" /> is the
	///         weapon-class number <c>Combos.Criteria</c> also uses. 2H swords and 2H axes share 28 and the same
	///         character draws both the 2H-Sword and the 2H-Axe groups, so the choice goes by criteria, not by the
	///         weapon's name.
	///     </para>
	/// </remarks>
	public sealed class FatalityGroups
	{
		/// <summary>
		///     The finisher a fatality plays: the group's record id, the entry's 1-based position in it, and how long it
		///     holds its victim for this killer (<see cref="FatalityFinisher.FemaleSeconds" /> /
		///     <see cref="FatalityFinisher.MaleSeconds" />).
		/// </summary>
		public readonly record struct Pick(uint GroupId, uint Index, float Seconds);

		private readonly IReadOnlyList<FatalityGroup> _generic;

		/// <summary>Builds the catalog from the imported groups; the non-generic ones are left out.</summary>
		/// <exception cref="InvalidOperationException">
		///     A generic finisher has no length for one of the two bodies. The <c>rdb-fatalities</c> import refuses to
		///     write one, so this is a database that was edited or imported by something else.
		/// </exception>
		public FatalityGroups(IEnumerable<FatalityGroup> groups)
		{
			_generic = groups.Where(g => g.Kind == FatalityGroupKind.Generic)
				.Select(g => new FatalityGroup
				{
					Id = g.Id,
					Name = g.Name,
					Criteria = g.Criteria,
					OffhandCriteria = g.OffhandCriteria,
					Kind = g.Kind,
					Finishers = g.Finishers.OrderBy(f => f.Position).ToList()
				})
				.OrderBy(g => g.Id)
				.ToList();

			if (_generic.SelectMany(g => g.Finishers).FirstOrDefault(f => f.MaleSeconds == null || f.FemaleSeconds == null) is { } missing)
				throw new InvalidOperationException($"Fatality finisher {missing.GroupId}#{missing.Position} has no execution length; re-run the rdb-fatalities import.");
		}

		/// <summary>The groups an ordinary melee kill may draw from.</summary>
		public IReadOnlyList<FatalityGroup> Generic => _generic;

		/// <summary>How many of the group's finishers a character of <paramref name="level" /> qualifies for.</summary>
		/// <remarks>The finishers are in ascending <c>minlevel</c> (the import checks it), so these are a prefix.</remarks>
		public static int EligibleCount(FatalityGroup group, uint level)
		{
			return group.Finishers.Count(f => f.MinLevel <= level);
		}

		/// <summary>
		///     The fatality criteria of a weapon, from its <c>Items.SearchCategory</c>, or null for something that is not
		///     a weapon (an empty hand, a shield). The pairing is the one <c>Combos.Criteria</c> holds across all 744
		///     combo rows (docs/subsystems/combos.md).
		/// </summary>
		public static uint? CriteriaFor(uint? searchCategory)
		{
			return searchCategory switch
			{
				NpcWeapon.OneHandEdge  => 23,
				NpcWeapon.Polearm      => 25,
				NpcWeapon.Bow          => 26,
				NpcWeapon.OneHandBlunt => 27,
				NpcWeapon.TwoHandEdge  => 28,
				NpcWeapon.TwoHandBlunt => 29,
				NpcWeapon.Dagger       => 30,
				NpcWeapon.Crossbow     => 32,
				_                      => null
			};
		}

		/// <summary>
		///     The groups a wielder of these weapons can draw: those keyed by the main hand that either name no off hand
		///     or name the one held. A dual-wielder qualifies for both, and the captures show one character drawing
		///     the single 1H-Sword group and the two dual-sword groups in one session.
		/// </summary>
		public IReadOnlyList<FatalityGroup> For(uint? mainHandCategory, uint? offHandCategory)
		{
			if (CriteriaFor(mainHandCategory) is not { } main)
				return [];

			var off = CriteriaFor(offHandCategory);
			return _generic.Where(g => g.Criteria == main && (g.OffhandCriteria == null || g.OffhandCriteria == off)).ToList();
		}

		/// <summary>
		///     Draws the finisher: a group the weapons qualify for, then one of its entries the level qualifies for, with
		///     the length it plays for on the killer's body. Null when nothing qualifies (unarmed, a shield alone, no
		///     group for the weapon), and for a killer whose sex has no player skeleton.
		/// </summary>
		public Pick? Choose(uint? mainHandCategory, uint? offHandCategory, uint level, Sex sex, Random random)
		{
			if (sex is not (Sex.Male or Sex.Female))
				return null;

			var groups = For(mainHandCategory, offHandCategory).Where(g => EligibleCount(g, level) > 0).ToList();
			if (groups.Count == 0)
				return null;

			var group = groups[random.Next(groups.Count)];
			var finisher = group.Finishers.ElementAt(random.Next(EligibleCount(group, level)));
			return new Pick(group.Id, finisher.Position, (sex == Sex.Female ? finisher.FemaleSeconds : finisher.MaleSeconds)!.Value);
		}
	}
}
