using System;
using System.Collections.Generic;
using System.Linq;
using Faolan.Core.Enums;
using Faolan.Core.Rdb;
using Faolan.GameServer.Combat;
using Xunit;

namespace Faolan.Tests
{
	// Which member of a rank table the chain picks. The ticket recorded it as "a pick, not a decode" -
	// `SpellChainWalk` took the walk's arrival order, which for `Furious Inspiration` is seq 0, which is rank 10.
	//
	// It is a decode after all, and the answer was on the elements the whole time: every edge of a rank table carries
	// a criterion run, and the run is `MustHavePassiveAbilityRunning <the rank BELOW it>`. Read in the order the
	// record stores them - highest rank first - the table is a one-rank-per-proc upgrade ladder. The importer had
	// simply never carried the criteria on these rows (`SpellAreaEffectCriterion` is what fixed that).
	//
	// The shape below is `Furious Inspiration`'s table (299074), verbatim from the shipped rows:
	//
	//     seq 0 -> 299064 (rank 10)  if [selector] Running(299064) [selector] Running(299073) Or
	//     seq 1 -> 299073 (rank  9)  if [selector] Running(299072)
	//     ...
	//     seq 8 -> 299066 (rank  2)  if [selector] Running(299065)
	//     seq 9 -> 299065 (rank  1)  if [selector] <operator 102, unnamed>
	//
	// Note what the top edge does that no other does: it ORs in itself, so a character already at rank 10 refreshes
	// rather than falling off the ladder. That asymmetry is the strongest single piece of evidence that this is an
	// upgrade ladder and not ten alternatives - there is nothing for it to mean otherwise.
	public class RankTableLadderTests
	{
		private const uint Rank10 = 299064, Rank9 = 299073, Rank8 = 299072, Rank7 = 299071, Rank6 = 299070;
		private const uint Rank5 = 299069, Rank4 = 299068, Rank3 = 299067, Rank2 = 299066, Rank1 = 299065;

		// The subject selector - operator 18, "dynamic-casts the target (else the user) and stores it as the subject".
		// It pushes nothing, which is why an evaluator that treated it as a condition would get every run below wrong.
		private const uint Selector = 18;
		private const uint Running = (uint)CriteriaOperator.MustHavePassiveAbilityRunning;
		private const uint Or = (uint)CriteriaOperator.Or;

		// Operator 102 - one of the unnamed `CriteriaYou`/`CriteriaTarget` family. Rank 1's gate, and the evaluator
		// lets an operator it cannot read through, which is what makes rank 1 the base case.
		private const uint UnnamedGate = 102;

		private static ItemTemplateStatModifiers.Criterion C(uint value, uint op)
		{
			return new ItemTemplateStatModifiers.Criterion(0, value, op);
		}

		// The table exactly as it ships, seq 0 first.
		private static readonly (uint Target, ItemTemplateStatModifiers.Criterion[] Run)[] Table =
		[
			(Rank10, [C(0, Selector), C(Rank10, Running), C(0, Selector), C(Rank9, Running), C(0, Or)]),
			(Rank9, [C(0, Selector), C(Rank8, Running)]),
			(Rank8, [C(0, Selector), C(Rank7, Running)]),
			(Rank7, [C(0, Selector), C(Rank6, Running)]),
			(Rank6, [C(0, Selector), C(Rank5, Running)]),
			(Rank5, [C(0, Selector), C(Rank4, Running)]),
			(Rank4, [C(0, Selector), C(Rank3, Running)]),
			(Rank3, [C(0, Selector), C(Rank2, Running)]),
			(Rank2, [C(0, Selector), C(Rank1, Running)]),
			(Rank1, [C(0, Selector), C(0, UnnamedGate)])
		];

		// The chain walk's rule, reduced to what this test is about: the first edge whose run permits it wins, and the
		// stacking line then refuses the rest. Mirrors `BuffService.ApplyChainedSpells`.
		private static uint? FirstApplied(IReadOnlySet<uint> running)
		{
			foreach (var (target, run) in Table)
			{
				if (CriteriaEvaluator.Permits(run, _ => null, null, out _, running.Contains))
					return target;
			}

			return null;
		}

		private static IReadOnlyList<(uint Target, IReadOnlyList<ItemTemplateStatModifiers.Criterion> Run)> Edges(
			(uint Target, ItemTemplateStatModifiers.Criterion[] Run)[] table)
		{
			return [.. table.Select(e => (e.Target, (IReadOnlyList<ItemTemplateStatModifiers.Criterion>)e.Run))];
		}

		// The chain walk as `BuffService.ApplyChainedSpells` runs it, minus the stacking line: a rung of a ladder that has
		// landed is skipped, every edge whose run permits it lands, and a landing rung closes its ladder.
		private static List<uint> Walk((uint Target, ItemTemplateStatModifiers.Criterion[] Run)[] table, IReadOnlySet<uint> running)
		{
			var ladders = new RankLadders(Edges(table));
			var landed = new List<uint>();
			for (var edge = 0; edge < table.Length; edge++)
			{
				if (ladders.Skips(edge) || !CriteriaEvaluator.Permits(table[edge].Run, _ => null, null, out _, running.Contains))
					continue;

				landed.Add(table[edge].Target);
				ladders.Landed(edge);
			}

			return landed;
		}

		// The Demonologist's Incinerate ladder (carrier 1148652), verbatim from the shipped rows. Its gates are operator
		// 94, the subject-side twin of 91: each stack requires the stack below on the mob, the top ORs in itself, and the
		// base rung is gated on the unnamed operator 97. Let through unevaluated, 94 sent every first cast to stack 5.
		private const uint TargetRunning = CriteriaEvaluator.SpellRunningOperator;
		private const uint Stack5 = 1148651, Stack4 = 1148650, Stack3 = 1148649, Stack2 = 1148648, Stack1 = 1148647;

		private static readonly (uint Target, ItemTemplateStatModifiers.Criterion[] Run)[] IncinerateTable =
		[
			(Stack5, [C(0, Selector), C(Stack5, TargetRunning), C(0, Selector), C(Stack4, TargetRunning), C(0, Or)]),
			(Stack4, [C(0, Selector), C(Stack3, TargetRunning)]),
			(Stack3, [C(0, Selector), C(Stack2, TargetRunning)]),
			(Stack2, [C(0, Selector), C(Stack1, TargetRunning)]),
			(Stack1, [C(0, Selector), C(566, 97)])
		];

		[Theory]
		[InlineData(new uint[0], Stack1)]
		[InlineData(new[] { Stack1 }, Stack2)]
		[InlineData(new[] { Stack2 }, Stack3)]
		[InlineData(new[] { Stack4 }, Stack5)]
		[InlineData(new[] { Stack5 }, Stack5)] // at the cap it refreshes
		public void Incinerate_ClimbsOneStackPerCast(uint[] running, uint expected)
		{
			Assert.Equal([expected], Walk(IncinerateTable, running.ToHashSet()));
		}

		[Fact]
		public void Incinerate_IsOneLadder_OfAllFiveStacks()
		{
			var ladders = new RankLadders(Edges(IncinerateTable));

			Assert.Equal(1, ladders.Count);
			Assert.Equal(new HashSet<uint> { Stack1, Stack2, Stack3, Stack4, Stack5 }, ladders.RungsBeside(0));
		}

		// The walk stops taking rungs once one lands because the edges form a ladder, which it reads off the gates
		// themselves rather than a stacking line: the Blood Rage ranks carry none, and every lower rank landed beside the
		// chosen one until this held (one icon per rank on the bar).
		[Fact]
		public void TheTable_IsOneLadder_AndAPlainChainHasNone()
		{
			var table = new RankLadders(Edges(Table));
			Assert.Equal(1, table.Count);
			Assert.All(Enumerable.Range(0, Table.Length), e => Assert.True(table.IsRung(e)));

			Assert.Equal(0, new RankLadders([(1u, []), (2u, [C(0, Selector), C(99, Running)])]).Count);
		}

		// A rung ends only the rank below it: another rung of its own ladder. Rank 11 of Blood Rage (4087166) is gated on
		// rank 10 running, on itself running and on an Insanity feat; it ends rank 10 and nothing else.
		[Fact]
		public void ALandingRung_EndsOnlyTheRankBelowIt()
		{
			var ladders = new RankLadders(Edges(BloodRageTable));
			var rank11 = Array.FindIndex(BloodRageTable, e => e.Target == 4087166);

			Assert.Equal(BloodRageRanks.ToHashSet(), ladders.RungsBeside(rank11));
			Assert.Equal([4087165u], BuffService.RungsReplaced(BloodRageTable[rank11].Run, 4087166, ladders.RungsBeside(rank11)));
		}

		// Outside a ladder a MustHavePassiveAbilityRunning gate is a precondition, not a rank being replaced.
		// Martyrdom's edge to Unwilling Sacrifice (4259926) is gated on the feat passive 4281452 running: no other edge
		// targets 4281452, so the edge is no rung, it has no ladder to end anything from, and the walk ends nothing.
		[Fact]
		public void APreconditionGate_IsNotARungToEnd()
		{
			var ladders = new RankLadders([(4259926u, [C(0, 100), C(4281452, Running)])]);

			Assert.False(ladders.IsRung(0));
			Assert.Empty(ladders.RungsBeside(0));
		}

		// Overwhelming Darkness (813138), verbatim: rungs 1-6 (seq 5 up to seq 0), then seq 6 `Impending Doom` (3962968)
		// with no criteria. Operator 24 is a stat test (stat 33045) the walk below lets through unevaluated.
		private static readonly (uint Target, ItemTemplateStatModifiers.Criterion[] Run)[] OverwhelmingDarkness =
		[
			(3962938, [C(0, Selector), C(3962934, Running), C(0, Selector), C(3962938, Running), C(0, Or)]),
			(3962934, [C(0, Selector), C(3962932, Running), C(0, Selector), C(33045, 24), C(0, 4)]),
			(3962932, [C(0, Selector), C(3962929, Running)]),
			(3962929, [C(0, Selector), C(3962898, Running)]),
			(3962898, [C(0, Selector), C(3962723, Running)]),
			(3962723, [C(0, Selector), C(20010, UnnamedGate)]),
			(3962968, [])
		];

		// The ladder is one choice and the edge after it is not part of it: Impending Doom lands beside whichever rank
		// the ladder picks, as it does when nothing is running.
		[Theory]
		[InlineData(new uint[0], 3962723u)]
		[InlineData(new uint[] { 3962898 }, 3962929u)]
		[InlineData(new uint[] { 3962938 }, 3962938u)]
		public void AMixedCarrier_LandsOneRung_AndItsOtherEdges(uint[] running, uint rung)
		{
			var ladders = new RankLadders(Edges(OverwhelmingDarkness));
			Assert.Equal(1, ladders.Count);
			Assert.False(ladders.IsRung(6));

			Assert.Equal([rung, 3962968u], Walk(OverwhelmingDarkness, running.ToHashSet()));
		}

		// Wrack (224597): the bottom rung, seq 3 -> 224596, carries no criteria, but seq 2's gate names it, so it is a rung
		// and not an edge that lands every time. "No criteria" alone does not say an edge is outside the ladder.
		private static readonly (uint Target, ItemTemplateStatModifiers.Criterion[] Run)[] Wrack =
		[
			(224595, [C(0, Selector), C(0, Selector), C(224595, Running), C(224594, Running), C(0, Or)]),
			(224594, [C(0, Selector), C(224593, Running)]),
			(224593, [C(0, Selector), C(224596, Running)]),
			(224596, [])
		];

		[Fact]
		public void AnUngatedBottomRung_IsStillARung()
		{
			var ladders = new RankLadders(Edges(Wrack));
			Assert.True(ladders.IsRung(3));

			Assert.Equal([224596u], Walk(Wrack, new HashSet<uint>()));
			Assert.Equal([224593u], Walk(Wrack, new HashSet<uint> { 224596 }));
		}

		// Bleeding Puncture II (570683), verbatim: trackers, a queued pair and a `Bonus Remover` twice. The remover's gate
		// names both trackers, so its edges do not form one line; that is no ladder, and every edge whose run permits it
		// lands as a list, as before ladders were read. Operator 101 is the negated running test, 0 a constant.
		private static readonly (uint Target, ItemTemplateStatModifiers.Criterion[] Run)[] BleedingPuncture =
		[
			(4617605, [C(0, 100), C(4617848, Running), C(4617847, Running), C(0, Or), C(0, 0), C(0, 4)]),
			(4617847, [C(0, 100), C(0, 0), C(4617529, Running), C(0, 4)]),
			(4617848, [C(0, 100), C(0, 0), C(4617528, Running), C(0, 4)]),
			(3155830, [C(0, 100), C(4294967295, 0), C(4617847, 101), C(0, 4)]),
			(4620781, [C(0, 100), C(4294967295, 0), C(4617847, Running), C(0, 4)]),
			(4673271, [C(0, 100), C(4617529, Running), C(4294967295, 0), C(0, 4)]),
			(4673270, [C(0, 100), C(4617528, Running), C(4294967295, 0), C(0, 4)]),
			(4617605, [C(0, 100), C(4294967295, 0)])
		];

		// Nature's Revenge (1126096): two edges share the top (`Nature's Blessing` 1126108 and rank 10 4940353 are both
		// gated on rank 9 1126107), so rank 9 has two rungs above it. Not one line, so not read as a ladder.
		private static readonly (uint Target, ItemTemplateStatModifiers.Criterion[] Run)[] NaturesRevengeTop =
		[
			(1126108, [C(0, 100), C(1126108, Running), C(1126107, Running), C(0, Or), C(3514444, 101), C(0, 4)]),
			(4940353, [C(0, 100), C(1126108, Running), C(1126107, Running), C(0, Or), C(3514444, 101), C(0, 4)]),
			(1126107, [C(0, 100), C(1126106, Running), C(3514444, 101), C(0, 4)]),
			(1126106, [C(0, 100), C(1126105, Running), C(3514444, 101), C(0, 4)])
		];

		[Fact]
		public void GatesThatDoNotFormOneLine_AreNoLadder()
		{
			Assert.Equal(0, new RankLadders(Edges(BleedingPuncture)).Count);
			Assert.Equal(0, new RankLadders(Edges(NaturesRevengeTop)).Count);
		}

		// Blood Rage's ladder (proc carrier 1093382), verbatim from the shipped rows: ranks 1-15, the top five gated on
		// the Insanity feats as well as on the rank below. Operator 100 is a subject selector, 93 HasFeat.
		private static readonly uint[] BloodRageRanks =
			[1093375, 1093379, 1093380, 4087095, 4087130, 4087161, 4087162, 4087163, 4087164, 4087165, 4087166, 4087167, 4087168, 4087169, 4087170];

		private static readonly (uint Target, ItemTemplateStatModifiers.Criterion[] Run)[] BloodRageTable =
		[
			(4087170, [C(0, 100), C(4087169, Running), C(4087170, Running), C(0, Or), C(122902, 93), C(0, 4)]),
			(4087169, [C(0, 100), C(4087168, Running), C(122902, 93), C(0, 4)]),
			(4087168, [C(0, 100), C(4087167, Running), C(4087168, Running), C(0, Or), C(122901, 93), C(0, 4)]),
			(4087167, [C(0, 100), C(4087166, Running), C(122901, 93), C(0, 4)]),
			(4087166, [C(0, 100), C(4087165, Running), C(4087166, Running), C(0, Or), C(122900, 93), C(0, 4)]),
			(4087165, [C(0, 100), C(4087164, Running), C(4087165, Running), C(0, Or)]),
			(4087164, [C(0, 100), C(4087163, Running)]),
			(4087163, [C(0, 100), C(4087162, Running)]),
			(4087162, [C(0, 100), C(4087161, Running)]),
			(4087161, [C(0, 100), C(4087130, Running)]),
			(4087130, [C(0, 100), C(4087095, Running)]),
			(4087095, [C(0, 100), C(1093380, Running)]),
			(1093380, [C(0, 100), C(1093379, Running)]),
			(1093379, [C(0, 100), C(1093375, Running)]),
			(1093375, [C(0, 100), C(514, UnnamedGate)])
		];

		// Proc after proc from nothing, the rank each one lands. Without Insanity the ladder stops at 10 and refreshes
		// there; each Insanity rank lifts the cap - "increases the maximum stack size of Blood Rage Stance to 11".
		[Theory]
		[InlineData(new uint[0], 10)]
		[InlineData(new uint[] { 122900 }, 11)]
		[InlineData(new uint[] { 122900, 122901 }, 13)]
		[InlineData(new uint[] { 122900, 122901, 122902 }, 15)]
		public void BloodRage_StacksToTen_UnlessInsanityIsTrained(uint[] feats, int expectedCap)
		{
			var trained = feats.ToHashSet();
			uint? running = null;
			for (var proc = 0; proc < 20; proc++)
			{
				var current = running;
				running = BloodRageTable.First(e => CriteriaEvaluator.Permits(e.Run, _ => null, null, out _, s => s == current, trained.Contains)).Target;
			}

			Assert.Equal(BloodRageRanks[expectedCap - 1], running);
		}

		// A character who has never proc'd it gets rank 1 - not rank 10, which is what arrival order gave.
		[Fact]
		public void AFreshSubject_GetsRankOne()
		{
			Assert.Equal(Rank1, FirstApplied(new HashSet<uint>()));
		}

		// ...and every rung after that is exactly one step up.
		[Theory]
		[InlineData(Rank1, Rank2)]
		[InlineData(Rank2, Rank3)]
		[InlineData(Rank3, Rank4)]
		[InlineData(Rank4, Rank5)]
		[InlineData(Rank5, Rank6)]
		[InlineData(Rank6, Rank7)]
		[InlineData(Rank7, Rank8)]
		[InlineData(Rank8, Rank9)]
		[InlineData(Rank9, Rank10)]
		public void EachProc_UpgradesByExactlyOneRank(uint held, uint expected)
		{
			Assert.Equal(expected, FirstApplied(new HashSet<uint> { held }));
		}

		// At the cap it refreshes rather than falling through to rank 1 - the top edge's `Or ITSELF` is the only
		// thing in the table that could produce that, and it does.
		[Fact]
		public void AtTheCap_ItRefreshesTheTopRank()
		{
			Assert.Equal(Rank10, FirstApplied(new HashSet<uint> { Rank10 }));
		}

		// The incumbent, stated so the change is legible: arrival order picks seq 0, which hands a rank-10 buff to
		// someone who has never proc'd the ability once.
		[Fact]
		public void ArrivalOrder_WouldHaveHandedOutTheTopRank()
		{
			Assert.Equal(Rank10, Table[0].Target);
			Assert.NotEqual(Table[0].Target, FirstApplied(new HashSet<uint>()));
		}

		// The subject selectors push nothing. If one contributed a stack entry the implicit and at the end would
		// conjoin it, and every run above would evaluate against a phantom operand - so this is the property the
		// whole ladder rests on, gated separately from the ladder itself.
		[Fact]
		public void ASubjectSelector_ContributesNoStackEntry()
		{
			// Selector alone: nothing on the stack, nothing to conjoin, so the element is unconditional.
			Assert.True(CriteriaEvaluator.Permits([C(0, Selector)], _ => null, null, out _, _ => false));

			// Selector plus a false condition must still be false - the selector must not have pushed a `true` that
			// an Or could have swallowed.
			Assert.False(CriteriaEvaluator.Permits([C(0, Selector), C(Rank1, Running)], _ => null, null, out _, _ => false));
		}

		// Without a buff-state predicate the operator is unevaluated and let through: every edge permitted, so arrival
		// order decides. Stated as a test because it is the regression to notice if the predicate ever stops being
		// threaded through.
		[Fact]
		public void WithoutTheBuffPredicate_EveryEdgeIsPermitted()
		{
			var permitted = Table.Count(t => CriteriaEvaluator.Permits(t.Run, _ => null, null, out _));

			Assert.Equal(Table.Length, permitted);
		}
	}
}
