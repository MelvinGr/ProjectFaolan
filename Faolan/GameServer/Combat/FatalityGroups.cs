using System;
using System.Collections.Generic;
using System.Linq;

namespace Faolan.GameServer.Combat
{
	/// <summary>
	///     The client's fatality groups (RDB 1010219), and the choice of which finisher a melee fatality plays.
	/// </summary>
	/// <remarks>
	///     <para>
	///         Each <c>&lt;fatalitygroup&gt;</c> record names a main-hand weapon class (<c>criteria</c>), sometimes an
	///         off-hand one (<c>offhandcriteria</c>), and an ordered list of <c>&lt;fatality&gt;</c> entries. Each entry
	///         carries a paired <c>selftargetanimation</c> / <c>targetanimation</c> and a <c>minlevel</c>. The entries
	///         are listed in ascending <c>minlevel</c>, so the ones a character qualifies for are a prefix of the list.
	///     </para>
	///     <para>
	///         The server names the finisher in the killing swing's ack: middle words 6/7 of the hit-result block are the
	///         group's record id and the 1-based position of the entry in it (<c>BehaviorAcks.HitResultAck</c>). All
	///         41 melee fatalities in the three local barbarian captures (levels 1-15) name one of seven of these
	///         groups (3964217, 3964223, 3964226, 3964228, 3964229, 3964230, 3964232), and every position is within the
	///         entries that character's level qualified for: 3964223 at levels 10-15 names 1, 2 or 3 (minlevels 1, 1,
	///         5), 3964217 names only 1 or 2 (minlevels 1, 1, 30). No normal swing carries either word.
	///     </para>
	///     <para>
	///         <c>criteria</c> is the weapon-class number <c>Combos.Criteria</c> also uses. 2H swords and 2H axes
	///         share 28 and the same character draws both the 2H-Sword and the 2H-Axe groups, so the server picks by
	///         criteria, not by the weapon's name. The table leaves out the groups the generic choice never reaches: the
	///         stealth groups, the class-exclusive ones (Conqueror, Herald of Xotli), the level-80 Khitai variants and
	///         the three scripted specials (criteria 53).
	///     </para>
	/// </remarks>
	public static class FatalityGroups
	{
		/// <summary>One <c>&lt;fatalitygroup&gt;</c>: its record id, weapon classes and each entry's <c>minlevel</c>.</summary>
		public sealed record Group(uint Id, uint Criteria, uint? OffhandCriteria, byte[] MinLevels)
		{
			/// <summary>How many of the group's finishers a character of <paramref name="level" /> qualifies for.</summary>
			public int EligibleCount(uint level)
			{
				return MinLevels.Count(m => m <= level);
			}
		}

		/// <summary>The finisher a fatality plays: the group's record id and the entry's 1-based position in it.</summary>
		public readonly record struct Pick(uint GroupId, uint Index);

		// RDB 1010219, verbatim: record id, criteria, offhandcriteria, the entries' minlevels in record order.
		public static readonly IReadOnlyList<Group> All =
		[
			new(3964211, 24, null, [1, 1, 1, 30, 60, 80, 80]), // 1H-Axe
			new(3964213, 24, 24, [1, 1, 1, 30, 30, 60, 80]), // 1H-Axe_and_1H-Axe
			new(3964214, 24, 27, [1, 1, 1, 30, 30, 60, 80]), // 1H-Axe_and_1H-Blunt
			new(3964215, 24, 30, [1, 1, 1, 30, 30, 60, 80]), // 1H-Axe_and_1H-Dagger
			new(3964216, 24, 23, [1, 1, 1, 30, 30, 60, 80, 80]), // 1H-Axe_and_1H-Sword
			new(3964217, 27, null, [1, 1, 30, 60, 80, 80, 80]), // 1H-Blunt
			new(3964219, 27, 24, [1, 1, 30, 30, 60, 80, 80]), // 1H-Blunt_and_1H-Axe
			new(3964220, 27, 27, [1, 1, 30, 60, 80, 80]), // 1H-Blunt_and_1H-Blunt
			new(3964221, 27, 23, [1, 1, 30, 30, 60, 80, 80]), // 1H-Blunt_and_1H-Sword
			new(3964222, 30, 30, [1, 5, 30, 60, 80]), // 1H-Dagger_and_1H-Dagger
			new(3964223, 23, null, [1, 1, 5, 30, 30, 60, 60, 80, 80]), // 1H-Sword
			new(3964225, 23, 24, [1, 5, 30, 30, 30, 60, 60, 80, 80, 80]), // 1H-Sword_and_1H-Axe
			new(3964226, 23, 27, [1, 5, 30, 30, 60, 60, 80, 80, 80]), // 1H-Sword_and_1H-Blunt
			new(3964227, 23, 30, [1, 1, 5, 30, 30, 30, 60, 60, 60, 60, 80, 80, 80]), // 1H-Sword_and_1H-Dagger
			new(3964228, 23, 23, [1, 1, 5, 30, 30, 30, 30, 60, 60, 60, 60, 80, 80, 80, 80]), // 1H-Sword_and_1H-Sword
			new(3964229, 28, null, [1, 5, 30, 60, 60, 80]), // 2H-Axe
			new(3964230, 29, null, [1, 5, 5, 30, 60, 60, 80]), // 2H-Blunt
			new(3964231, 25, null, [1, 30, 60, 80]), // 2H-Polearm
			new(3964232, 28, null, [1, 5, 5, 30, 30, 60, 60, 80, 80]), // 2H-Sword
			new(3964235, 26, null, [1, 40, 80]), // Ranged-Bow
			new(3964236, 32, null, [1, 40, 80]), // Ranged-Crossbow
			new(3964777, 30, null, [1]), // 1H-Dagger
			new(4188947, 23, 30, [1, 1, 30, 60, 80, 80, 80]) // named 1H-Blunt_and_1H-Dagger, but its criteria is 23
		];

		/// <summary>
		///     How long each finisher holds its victim, in seconds: the duration retail puts in the victim's attach
		///     task (<c>MoveTaskNodes.ExecutionAttach</c>). It is the finisher's own: every captured execution of one
		///     (group, position) carries the same value - 3964228 #1 is 5.76 on all four, 3964223 #1 4.12 on all three -
		///     while the kill inside it lands anywhere from 0.1 to 4.3 s in. Measured over the 41 melee fatalities of the
		///     local barbarian captures; a finisher none of them played takes <see cref="DefaultExecutionSeconds" />.
		/// </summary>
		private static readonly Dictionary<(uint Group, uint Index), float> ExecutionSeconds = new()
		{
			[(3964217, 1)] = 7.12f,
			[(3964217, 2)] = 2.76f,
			[(3964223, 1)] = 4.12f,
			[(3964223, 2)] = 2.11f,
			[(3964223, 3)] = 4.17f,
			[(3964226, 1)] = 2.11f,
			[(3964226, 2)] = 4.17f,
			[(3964228, 1)] = 5.76f,
			[(3964228, 2)] = 2.11f,
			[(3964228, 3)] = 4.17f,
			[(3964229, 1)] = 6.28f,
			[(3964229, 2)] = 5.4f,
			[(3964230, 1)] = 3.72f,
			[(3964230, 2)] = 5.4f,
			[(3964230, 3)] = 4.04f,
			[(3964232, 1)] = 6.28f,
			[(3964232, 3)] = 2.72f
		};

		/// <summary>The median of the measured lengths, for a finisher no capture played.</summary>
		public const float DefaultExecutionSeconds = 4.17f;

		/// <summary>How long <paramref name="pick" />'s finisher holds its victim; see <see cref="ExecutionSeconds" />.</summary>
		public static float ExecutionLength(Pick pick)
		{
			return ExecutionSeconds.TryGetValue((pick.GroupId, pick.Index), out var seconds) ? seconds : DefaultExecutionSeconds;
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
		public static IReadOnlyList<Group> For(uint? mainHandCategory, uint? offHandCategory)
		{
			if (CriteriaFor(mainHandCategory) is not { } main)
				return [];

			var off = CriteriaFor(offHandCategory);
			return All.Where(g => g.Criteria == main && (g.OffhandCriteria == null || g.OffhandCriteria == off)).ToList();
		}

		/// <summary>
		///     Draws the finisher: a group the weapons qualify for, then one of its entries the level qualifies for.
		///     Null when nothing qualifies (unarmed, a shield alone, no group for the weapon).
		/// </summary>
		public static Pick? Choose(uint? mainHandCategory, uint? offHandCategory, uint level, Random random)
		{
			var groups = For(mainHandCategory, offHandCategory).Where(g => g.EligibleCount(level) > 0).ToList();
			if (groups.Count == 0)
				return null;

			var group = groups[random.Next(groups.Count)];
			return new Pick(group.Id, (uint)random.Next(1, group.EligibleCount(level) + 1));
		}
	}
}
