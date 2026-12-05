using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Faolan.Core.Database.Tables;

namespace Faolan.Importer.Extractors
{
	// Splits an NPC's CONDITION-VARYING screens apart, from the captures alone.
	//
	// The problem it solves: a screen's identity is (NpcTemplateId, TypeId, AnswerPath) plus its quest gate, and
	// without a gate every variant of one greeting collapses to a single key. `ConversationExtractor.Merge` then picks
	// between them by packet count - so two genuinely different screens are treated as one screen captured better or
	// worse, and the longer wins, silently. That is how Turach's and Laranga's fresh-character greetings were lost:
	// Turach's root is three different answer sets depending on chain stage, and only the last one survived.
	//
	// The gate is not hand-written: the captured quest state at the greeting (`ConversationWalk.QuestStates` - every
	// quest the capture has seen a full-update or a state flip for, in its latest state) is the discriminator. A
	// hand-kept table keyed on capture file names would silently drop any screen from a capture nobody had listed.
	//
	// But gating every entry on its state would be wrong: greet a vendor while some unrelated quest happens to be
	// active and the vendor's greeting becomes conditional on it. So the split is CONFLICT-DRIVEN - a group is only
	// gated when its entries actually disagree about what the screen says. An NPC captured consistently stays
	// unconditional, which is nearly all of them.
	public static class ConversationVariants
	{
		// The LDB references a screen carries, in order: `<remoteformat... category="C"... id="I">` in any order of
		// attributes. This is the SIGNATURE - what the screen says and what it offers.
		private static readonly Regex Reference = new Regex(
			"<(?:remoteformat|localized)[^>]*?\\bcategory=\"?(\\d+)\"?[^>]*?\\bid=\"?(\\d+)\"?|" + "<(?:remoteformat|localized)[^>]*?\\bid=\"?(\\d+)\"?[^>]*?\\bcategory=\"?(\\d+)\"?",
			RegexOptions.Compiled);

		// Assigns a quest gate to the entries that need one, and returns the whole set for Merge.
		//
		// `report` receives one line per group that was split, and one per group that conflicts but could not be split
		// (its variants share the same captured quest state - most often a variant gated on something that is not
		// quest state at all, like the [MALE]/[FEMALE] answer pair). Those are left to Merge's existing packet-count
		// tiebreak rather than dropped: the goal is to import the bulk and hand-correct the tail, not to be
		// exhaustive.
		//
		// `questsTargeting` maps an NPC template to the quests with a goal aimed at it. Among the gates a variant could
		// take, one of those wins: the screen that changes when the player owes this NPC something is about that quest,
		// not about whatever else was active. The Blacksmith's "I found some items in the empty stalls" greeting was
		// captured with both Stingers and Fangs (12260) and A New Value (14030) active, and only 14030's three goals are
		// his; gated on the lower id, the hand-in never showed for a player on 14030 alone.
		public static List<ConversationWalk> SplitConflicts(IReadOnlyList<ConversationWalk> all, ICollection<string>? report = null,
			IReadOnlyDictionary<uint, HashSet<uint>>? questsTargeting = null)
		{
			var result = new List<ConversationWalk>(all.Count);
			// Grouped by the NPC's template, not its name - same reason as Merge's: two same-named different
			// NPCs must not have their variants compared against each other. Same fallback chain, shared so the two
			// groupings cannot disagree.
			var groups = all.GroupBy(e => (
				Identity: ConversationExtractor.WalkIdentity(e),
				e.TypeId, e.AnswerPath, e.TriggerWorldObjectId,
				// The map too: day and night Tina are one template saying different things, and comparing them as
				// variants of one screen invents a quest gate for what is a difference of place.
				e.MapId));

			foreach (var group in groups)
			{
				// An entry that already carries a gate was classified deliberately (the server-opened conversations,
				// which ConversationExtractor gates on the quest beat they belong to); leave it exactly as it is.
				var ungated = group.Where(e => e.ConditionQuestId == null).ToList();
				result.AddRange(group.Where(e => e.ConditionQuestId != null));
				if (ungated.Count == 0)
					continue;

				// One screen, captured consistently - one unconditional row, as before.
				var classes = ungated.GroupBy(Signature).ToList();
				if (classes.Count < 2)
				{
					result.AddRange(ungated);
					continue;
				}

				var ownQuests = group.First().NpcTemplateId is { } template && questsTargeting?.TryGetValue(template, out var targeting) == true
					? targeting
					: [];
				var (gates, unsplit) = Discriminate(classes, ownQuests);

				// The quest state is not the only condition retail varies a screen on. When it cannot tell the variants
				// apart, try the GREETING count: an NPC says a full welcome the first time you open his window and a
				// terse line every time after ("Hello.{social greet}" -> "What now?"). Only taken when the flag splits
				// the group cleanly and unanimously - two classes, one
				// captured only on a first meeting and one only on a repeat - because a flag that merely correlates
				// would put a gate on the wire that the captures do not support.
				if (gates.Count == 0 && SplitsOnGreetingCount(classes))
				{
					var first = classes.First(c => !c.First().RepeatGreeting);
					var repeat = classes.First(c => c.First().RepeatGreeting);
					report?.Add($"{group.Key.Identity} '{group.Key.AnswerPath}': 2 variants split on GREETING COUNT "
					            + $"(first meeting {first.Key}, repeat {repeat.Key})");

					result.AddRange(first.Select(e => e with { RequiresRepeatGreeting = false }));
					result.AddRange(repeat.Select(e => e with { RequiresRepeatGreeting = true }));
					continue;
				}

				var shared = unsplit > 0
					? $"; {unsplit} share a captured state and are left to Merge's packet-count tiebreak"
					: "";

				report?.Add(gates.Count == 0
					? $"{group.Key.Identity} '{group.Key.AnswerPath}': {classes.Count} variants, none the captured quest state can tell apart "
					  + "- keeping the richest"
					: $"{group.Key.Identity} '{group.Key.AnswerPath}': {classes.Count} variants split on quest state ("
					  + string.Join(", ", classes.Select(c => gates.TryGetValue(c.Key, out var g)
						  ? $"{g.Quest} {g.State}"
						  : "fallback")) + ")" + shared);

				foreach (var c in classes)
				{
					if (!gates.TryGetValue(c.Key, out var gate))
					{
						result.AddRange(c); // the least-informed variant is what a player with no chain progress gets
						continue;
					}

					foreach (var e in c)
						result.Add(e with
						{
							ConditionQuestId = gate.Quest,
							ConditionQuestState = gate.State
						});
				}
			}

			return result;
		}

		// Whether the greeting count is what tells this group apart: exactly two variants, every capture of one taken on
		// a first meeting and every capture of the other on a REPEAT. Anything looser - three variants, or a class the
		// corpus caught both ways - is a correlation rather than the condition, and is left to the packet-count
		// tiebreak with the report saying so.
		private static bool SplitsOnGreetingCount(List<IGrouping<string, ConversationWalk>> classes)
		{
			return classes.Count == 2
			       && classes.All(c => c.Select(e => e.RepeatGreeting).Distinct().Count() == 1)
			       && classes[0].First().RepeatGreeting != classes[1].First().RepeatGreeting;
		}

		// Picks one (quest, state) gate per signature class, plus how many classes the captured state could not tell
		// apart from the one before them.
		//
		// The classes are ordered by how much of the player's quest state the capture knew - a variant seen deep in a
		// chain knows more quests than the one a fresh character got - and the LEAST-informed class becomes the
		// unconditional fallback. Every other class is gated on a (quest, state) pair its captures agree on and that no
		// less-or-equally-informed class carries. Two variants late in the same chain can therefore end up with gates
		// that both pass at once (Casilda's escort greeting is 12407 Active; her later ones add 12369/12373 on top of a
		// still-active 12407); the runtime resolves that by serving the variant gated on the quest the player accepted
		// most recently, which is the beat they are actually on (ConversationService.PickConversationScreen).
		//
		// A class with no pair left INHERITS the previous class's gate rather than failing the whole group. Those two
		// are the same screen as far as the captures can say - most often one capture of it carried a trailing close
		// window and the other did not - so handing both the same gate lets Merge keep the richer, which is exactly the
		// old behaviour, without dropping the gates every other variant in the group had earned.
		private static (Dictionary<string, (uint Quest, QuestState State)> Gates, int Unsplit) Discriminate(List<IGrouping<string, ConversationWalk>> classes,
			IReadOnlySet<uint> ownQuests)
		{
			// A capture that never showed us a quest state says nothing about which variant this is, so it cannot
			// contribute pairs; a class of nothing BUT such entries can only ever be the fallback.
			var pairs = classes.ToDictionary(c => c.Key, Agreed);
			var reach = classes.ToDictionary(c => c.Key, c => c.Max(e => e.QuestStates?.Count ?? 0));
			var ordered = classes.Select(c => c.Key).OrderBy(k => reach[k]).ThenBy(k => k, System.StringComparer.Ordinal).ToList();

			var gates = new Dictionary<string, (uint Quest, QuestState State)>();
			var unsplit = 0;
			for (var i = 1; i < ordered.Count; i++)
			{
				var key = ordered[i];
				// Absent from every class the runtime would otherwise confuse this one with: the fallback and everything
				// less informed. A more-informed class is allowed to share the pair - it carries a gate of its own that
				// is strictly later in the chain, and the most-recent-quest rule prefers it.
				var blocked = ordered.Take(i).SelectMany(k => Carried(classes.First(c => c.Key == k))).ToHashSet();
				// active first: a conditioned variant is about the quest the player is on, and that is also the gate the
				// runtime's most-recent-quest tiebreak can order. Gating Casilda's 12369 greeting on "10238 Completed"
				// (equally true, and the lowest id available) would be true from far earlier in the chain and would lose
				// the tiebreak to a later quest, serving the wrong line.
				// Then a quest whose goals are aimed at this NPC (see SplitConflicts), then the lowest id.
				var pick = pairs[key].Where(p => !blocked.Contains(p))
					.OrderBy(p => p.State == QuestState.Active ? 0 : 1)
					.ThenBy(p => ownQuests.Contains(p.Quest) ? 0 : 1)
					.ThenBy(p => p.Quest)
					.ToList();
				if (pick.Count == 0)
				{
					unsplit++;
					if (gates.TryGetValue(ordered[i - 1], out var inherited))
						gates[key] = inherited;

					continue;
				}

				gates[key] = pick[0];
			}

			return (gates, unsplit);
		}

		// The (quest, state) pairs every informative capture of this variant agrees on. Intersecting rather than
		// unioning is what keeps a pair that one walk happened to carry (an unrelated quest the player picked up) from
		// being read as the thing that selects the variant.
		private static HashSet<(uint Quest, QuestState State)> Agreed(IGrouping<string, ConversationWalk> c)
		{
			HashSet<(uint, QuestState)>? agreed = null;
			foreach (var e in c)
			{
				if (e.QuestStates is not { Count: > 0 } states)
					continue;

				var here = states.Select(kv => (kv.Key, kv.Value)).ToHashSet();
				if (agreed == null)
					agreed = here;
				else
					agreed.IntersectWith(here);
			}

			return agreed ?? [];
		}

		// Every pair any capture of this variant carried - what it may not be confused with.
		private static HashSet<(uint Quest, QuestState State)> Carried(IGrouping<string, ConversationWalk> c)
		{
			return c.SelectMany(e => e.QuestStates ?? new Dictionary<uint, QuestState>()).Select(kv => (kv.Key, kv.Value)).ToHashSet();
		}

		// What the screen says, as its ordered LDB references.
		//
		// Deliberately not the packet bytes or their count. Two captures of the same screen differ routinely - a
		// dropped packet, unrelated traffic interleaved into the run - and comparing raw would manufacture a conflict
		// at almost every key. The LDB reference list is stable across those and is exactly the thing that differs when
		// the screen is genuinely a different one: Turach's roots share the same "Aye?" line and differ only in the
		// answers they offer.
		private static string Signature(ConversationWalk entry)
		{
			var refs = new List<string>();
			foreach (var packet in entry.Packets)
			{
				foreach (Match m in Reference.Matches(Encoding.Latin1.GetString(packet)))
					refs.Add(m.Groups[1].Success
						? $"{m.Groups[1].Value}:{m.Groups[2].Value}"
						: $"{m.Groups[4].Value}:{m.Groups[3].Value}");
			}

			return string.Join(",", refs);
		}
	}
}
