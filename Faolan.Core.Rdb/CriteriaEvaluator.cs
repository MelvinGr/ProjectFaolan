using System;
using System.Collections.Generic;
using Faolan.Core.Enums;

namespace Faolan.Core.Rdb
{
	/// <summary>
	///     Evaluates a GameAction element's criteria - the <c>[id][value][operator]</c> run that says under what
	///     condition the element applies (<c>docs/re/criteria-grammar.md</c>).
	/// </summary>
	/// <remarks>
	///     <para>
	///         This is the client's own machine, not a re-invention: <c>CriteriaItem_t::CheckCriteria</c> walks the
	///         run in order against a boolean stack, and there are three kinds of operator - a comparison evaluates
	///         <c>subject.stat &lt;op&gt; value</c> and pushes the result, a logic operator pops one or two and pushes
	///         the combination, and a subject selector re-points which entity the following comparisons read from and
	///         pushes nothing. Leftovers are ANDed, which the client states outright when it logs "Implicitly ANDing
	///         all criteria!".
	///     </para>
	///     <para>
	///         An operator this does not know evaluates to true, and that is a deliberate choice. <c>CriteriaOperator</c>
	///         names ~40 of the 201 the switch handles, covering 63.4% of the catalog's sightings; the rest are
	///         numbers. Treating an unevaluable condition as false would silently drop effects that apply today, which
	///         is a regression dressed as a fix - treating it as true reproduces today's behaviour for those elements
	///         while making the named ones correct. The <c>unevaluated</c> out-parameter counts them so the gap is
	///         visible rather than assumed away.
	///     </para>
	///     <para>
	///         Subject selectors are honoured as far as switching, not as resolving: 18/19/26/100 re-point at the user
	///         and 116 at a dynel the subject names, and this only models the user/target pair it is given. A selector
	///         it cannot resolve leaves the subject unchanged, which is the same conservative direction.
	///     </para>
	/// </remarks>
	public static class CriteriaEvaluator
	{
		/// <summary>
		///     Whether the run permits the element to apply. An empty run is unconditional - most elements carry none.
		/// </summary>
		/// <param name="criteria">The element's triples, in wire order.</param>
		/// <param name="caster">Reads a stat off the entity that applied the element. Never null.</param>
		/// <param name="target">Reads a stat off the entity it is applied to; falls back to <paramref name="caster" />.</param>
		/// <param name="unevaluated">How many operators this build could not evaluate, and therefore let through.</param>
		/// <param name="hasRunning">
		///     Whether the subject currently has a given spell running - what <c>MustHavePassiveAbilityRunning</c>
		///     asks, and the one operator in the named set that is not a stat read. Null means the caller cannot
		///     answer, and the operator then falls through to the unevaluated path exactly as an unnamed one does.
		/// </param>
		/// <param name="hasFeat">
		///     Whether the subject has trained a feat (wire id) - what <c>HasFeat</c> / <c>HasNotFeat</c> ask. Null means
		///     the caller cannot answer, and both operators then fall through to the unevaluated path.
		/// </param>
		/// <param name="targetHasRunning">
		///     The same question as <paramref name="hasRunning" />, asked of the target: what a running-gate reads once
		///     selector 18 has made the target the subject (<c>Rebuke</c>'s second stage is gated
		///     <c>18, 91 4882958, 91 4887864, Or</c>). Null keeps every running-gate on <paramref name="hasRunning" />,
		///     which is what a caller whose subject and target are one entity passes.
		/// </param>
		/// <param name="hasOwnRunning">
		///     Whether the subject carries a given spell <em>from the caster</em> - what <see cref="SpellRunningOperator" />
		///     asks. Null falls back to whichever of <paramref name="hasRunning" /> and <paramref name="targetHasRunning" /> the
		///     selected subject reads, for a caller with no caster to tell apart.
		/// </param>
		public static bool Permits(IReadOnlyList<ItemTemplateStatModifiers.Criterion> criteria, Func<CharacterStatId, int?> caster,
			Func<CharacterStatId, int?>? target, out int unevaluated, Func<uint, bool>? hasRunning = null, Func<uint, bool>? hasFeat = null,
			Func<uint, bool>? targetHasRunning = null, Func<uint, bool>? hasOwnRunning = null)
		{
			unevaluated = 0;
			if (criteria.Count == 0)
				return true;

			target ??= caster;
			var subject = caster;
			var running = hasRunning;
			var stack = new Stack<bool>();

			foreach (var c in criteria)
			{
				switch ((CriteriaOperator)c.Operator)
				{
					// ---- logic: pops, pushes, takes no operand ----
					case CriteriaOperator.And when stack.Count >= 2:
						stack.Push(stack.Pop() & stack.Pop());
						continue;
					case CriteriaOperator.Or when stack.Count >= 2:
						stack.Push(stack.Pop() | stack.Pop());
						continue;
					case CriteriaOperator.Not when stack.Count >= 1:
						stack.Push(!stack.Pop());
						continue;
					case CriteriaOperator.True:
						stack.Push(true);
						continue;
					case CriteriaOperator.False:
						stack.Push(false);
						continue;

					// The client logs "Too few entries!" and fails the whole run rather than guessing; an
					// under-flowing expression is malformed data, so mirror that instead of inventing an operand.
					case CriteriaOperator.And:
					case CriteriaOperator.Or:
					case CriteriaOperator.Not:
						return false;

					// ---- the buff-state operator ----
					//
					// `MustHavePassiveAbilityRunning` names a spell in its `value` slot, not a stat value, and asks
					// whether the subject is carrying it. It is what a rank table's edges are gated on - each edge
					// requires the rank below it - so without this one case a ten-edge ladder reads as ten
					// unconditional alternatives and the walk picks whichever it reaches first.
					case CriteriaOperator.MustHavePassiveAbilityRunning when running != null:
						stack.Push(running(c.Value));
						continue;

					// ---- the feat operators ----
					//
					// The value is a wire feat id. Blood Rage's rank table gates its ranks 11-15 on the Insanity feats
					// (122900-122902), whose own description is "increases the maximum stack size of Blood Rage Stance
					// to 11"; let through unevaluated, every barbarian climbed to 15.
					case CriteriaOperator.HasFeat when hasFeat != null:
						stack.Push(hasFeat(c.Value));
						continue;
					case CriteriaOperator.HasNotFeat when hasFeat != null:
						stack.Push(!hasFeat(c.Value));
						continue;

					// ---- comparisons: `subject.stat <op> value` ----
					//
					// A comparison whose stat the subject cannot supply is unevaluated, not false. Reading an absent
					// stat as 0 would make `Larger` fail and silently drop an effect that applies today - a regression
					// wearing the shape of a fix, and the same mistake as failing an unknown operator closed.
					// `TargetStat` is the one that reads the other entity.
					case CriteriaOperator.Equal:
					case CriteriaOperator.Unequal:
					case CriteriaOperator.Less:
					case CriteriaOperator.Larger:
					case CriteriaOperator.LargerSecondForm:
					case CriteriaOperator.BitAnd:
					case CriteriaOperator.BitOr:
					case CriteriaOperator.TargetStat:
					{
						var read = (CriteriaOperator)c.Operator == CriteriaOperator.TargetStat ? target : subject;
						if (read((CharacterStatId)c.Id) is not { } value)
						{
							unevaluated++;
							stack.Push(true);
							continue;
						}

						stack.Push((CriteriaOperator)c.Operator switch
						{
							CriteriaOperator.Equal or CriteriaOperator.TargetStat => value == (int)c.Value,
							CriteriaOperator.Unequal => value != (int)c.Value,
							CriteriaOperator.Less => value < (int)c.Value,
							CriteriaOperator.BitAnd => (value & (int)c.Value) != 0,
							CriteriaOperator.BitOr => (value | (int)c.Value) != 0,
							_ => value > (int)c.Value
						});
						continue;
					}

					default:
						// A selector re-points the subject and pushes nothing - it is not a condition, so it must not
						// contribute a stack entry.
						//
						// Selector 18 is the target (the client's code dynamic-casts the target, else the user); the
						// stat comparisons keep reading the caster, as they always have, and only the running-gates
						// follow it, and only when the caller can answer for the target.
						if (SubjectSelectors.Contains(c.Operator))
						{
							subject = caster;
							running = c.Operator == TargetSelector && targetHasRunning != null ? targetHasRunning : hasRunning;
							continue;
						}

						if (c.Operator == SpellRunningOperator && (hasOwnRunning ?? running) is { } own)
						{
							stack.Push(own(c.Value));
							continue;
						}

						if (c.Operator == SpellNotRunningOperator && running != null)
						{
							stack.Push(!running(c.Value));
							continue;
						}

						unevaluated++;
						stack.Push(true);
						continue;
				}
			}

			// "Implicitly ANDing all criteria": whatever is left on the stack is the answer, conjoined.
			foreach (var value in stack)
			{
				if (!value)
					return false;
			}

			return true;
		}

		/// <summary>
		///     The operators that re-point which entity the following comparisons read from and push nothing
		///     (<c>docs/re/criteria-operators.tsv</c>). They are why half the catalog's criteria carry no operand.
		/// </summary>
		private static readonly HashSet<uint> SubjectSelectors = [18, 19, 26, 100, 116];

		/// <summary>The subject selector that names the target rather than the user.</summary>
		private const uint TargetSelector = 18;

		/// <summary>
		///     Operator 94: the subject is carrying the spell named in <c>value</c>, cast by the caster asking - the
		///     per-caster twin of <see cref="CriteriaOperator.MustHavePassiveAbilityRunning" />, which reads the subject's
		///     bar whoever put the spell there.
		/// </summary>
		/// <remarks>
		///     Unnamed in the client (one of the <c>92/94/95/96/97/101/102</c> "you/target requirement" family, whose
		///     branches carry no string of their own), so it is a constant here rather than a <c>CriteriaOperator</c>
		///     member, which holds only names the client states. The reading rests on the catalog: all 73 of its
		///     sightings in the spell-element criteria are preceded by subject selector 18 (the target), and every one
		///     of the 38 distinct values is a spell id. It gates the Demonologist's Incinerate ladder (1148652: stack
		///     n+1 requires stack n on the target), the same rank-table shape operator 91 gates on the caster.
		///     <para />
		///     The caster half rests on the corpus timelines: a 94-gated rung landing ends the caster's own other rung on
		///     that target 1219 times and never keeps it, but ends another player's rung only 76 times and keeps it 1841
		///     times, while a 91-gated rung ends a rung from anyone else 2278 times against 1. A player with no Incinerate
		///     on a mob lands stack 1 beside another player's stack (Spicytruffle_mage-demonologist_login_level80_a
		///     fr54235, with the capturing player's stack 5 up until fr54388).
		/// </remarks>
		public const uint SpellRunningOperator = 94;

		/// <summary>
		///     Operator 101: the subject is <em>not</em> carrying the spell named in <c>value</c> - the negation of
		///     <see cref="CriteriaOperator.MustHavePassiveAbilityRunning" />.
		/// </summary>
		/// <remarks>
		///     Unnamed in the client, like <see cref="SpellRunningOperator" />; the reading rests on the catalog. Of its 1558
		///     sightings in the spell-element criteria, 702 sit on an element whose sibling gates the same value on operator
		///     91, which makes the pair two alternatives: <c>Waves of Flame (Rank 4)</c> (1148662) states its cone at 5 m
		///     under <c>101 Ring of Fire</c> and at 8 m under <c>91 Ring of Fire</c> (4282304, "increasing the damage dealt
		///     and the size of the cone"), and <c>Petrifying Gaze</c> (4379678) states the same pair. The commonest
		///     multi-operator run, <c>100 91 101 4</c>, reads "has A and not B".
		/// </remarks>
		public const uint SpellNotRunningOperator = 101;

		/// <summary>
		///     Whether an operator asks "is the subject carrying spell <c>value</c>" - <c>MustHavePassiveAbilityRunning</c>
		///     or <see cref="SpellRunningOperator" />. A rank table's edges are gated on one of the two.
		/// </summary>
		public static bool IsSpellRunningGate(uint op)
		{
			return op == (uint)CriteriaOperator.MustHavePassiveAbilityRunning || op == SpellRunningOperator;
		}
	}
}
