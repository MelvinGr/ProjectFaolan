using System.Collections.Generic;
using System.Linq;
using Faolan.Core.Enums;
using Faolan.Core.Rdb;

namespace Faolan.GameServer.Combat
{
	/// <summary>
	///     The rank ladders among one carrier's <c>CastNano</c> chain edges, and which of them have landed during one walk.
	/// </summary>
	/// <remarks>
	///     <para>
	///         An edge links to another when one of its spell-running gates (<c>MustHavePassiveAbilityRunning</c>, or
	///         operator 94 for the subject's buffs - <see cref="CriteriaEvaluator.IsSpellRunningGate" />) names the other's
	///         target (a gate naming the edge's own target, the top rung's refresh, is not a link). A ladder is a
	///         connected group of linked edges that forms one line: every rung names at most one rung below it, and at
	///         most one rung above names it. The edges of a ladder are alternatives, of which one lands per walk, and the
	///         rung that lands ends the rank below it. Every other edge, gated or not, lands as before.
	///     </para>
	///     <para>
	///         A ladder linked by operator 94 is per caster: its gates read the caster's own rungs on the subject, and a
	///         landing rung ends only those, leaving another player's stack of the same ladder alone
	///         (<see cref="CriteriaEvaluator.SpellRunningOperator" /> carries the counts). A 91 ladder reads and ends the
	///         subject's bar whoever cast the rung.
	///     </para>
	///     <para>
	///         Retail's wire bears both halves out across the corpus timelines: in 85 ladders, a rung landing while
	///         the rank below it is running ends that rank in the same frame 18,807 times and leaves it 71 times, and
	///         a frame that lands one ladder's rung for one subject lands one rung (66,049 frames) unless several procs
	///         share the frame. Blood Rage is the byte-checked case: Captchabarb_rogue-barbarian_login_level15-17
	///         fr3930 and fr3974.
	///     </para>
	///     <para>
	///         A group of linked edges that is not a line is left as a list that all lands. Those carriers are cumulative
	///         stacks, where each rank is gated on every rank below it (Gushing Wounds 1093503), two edges sharing the
	///         top (Nature's Revenge 1126096), and tracker/remover tables (Bleeding Puncture II 570683). Open work tracked
	///         in GitHub #172.
	///     </para>
	/// </remarks>
	internal sealed class RankLadders
	{
		private static readonly IReadOnlySet<uint> NoRungs = new HashSet<uint>();

		/// <summary>The ladder each edge is a rung of, or -1 for an edge that is not a rung.</summary>
		private readonly int[] _ladderOf;

		/// <summary>Each ladder's edge targets: the only spells a landing rung of that ladder may end.</summary>
		private readonly List<IReadOnlySet<uint>> _rungs = [];

		/// <summary>Whether each ladder is linked by operator 94, so reads and ends only the caster's own rungs.</summary>
		private readonly List<bool> _perCaster = [];

		/// <summary>The ladders a rung has landed from during this walk.</summary>
		private readonly HashSet<int> _landed = [];

		/// <param name="edges">The carrier's chain edges in stored order: each edge's target and its criterion run.</param>
		public RankLadders(IReadOnlyList<(uint Target, IReadOnlyList<ItemTemplateStatModifiers.Criterion> Run)> edges)
		{
			var count = edges.Count;
			_ladderOf = Enumerable.Repeat(-1, count).ToArray();

			var below = new List<int>[count];
			var above = new List<int>[count];
			var linksPerCaster = new bool[count];
			for (var i = 0; i < count; i++)
			{
				below[i] = [];
				above[i] = [];
			}

			for (var i = 0; i < count; i++)
			{
				var gates = edges[i].Run
					.Where(c => CriteriaEvaluator.IsSpellRunningGate(c.Operator))
					.ToLookup(c => c.Value, c => c.Operator);
				for (var j = 0; j < count; j++)
				{
					if (j == i || edges[j].Target == edges[i].Target || !gates.Contains(edges[j].Target))
						continue;

					below[i].Add(j);
					above[j].Add(i);
					if (gates[edges[j].Target].Contains(CriteriaEvaluator.SpellRunningOperator))
						linksPerCaster[i] = true;
				}
			}

			var seen = new bool[count];
			for (var start = 0; start < count; start++)
			{
				if (seen[start] || (below[start].Count == 0 && above[start].Count == 0))
					continue;

				var group = new List<int>();
				var pending = new Stack<int>([start]);
				while (pending.TryPop(out var edge))
				{
					if (seen[edge])
						continue;

					seen[edge] = true;
					group.Add(edge);
					foreach (var next in below[edge].Concat(above[edge]))
						pending.Push(next);
				}

				if (group.Any(e => below[e].Count > 1 || above[e].Count > 1))
					continue;

				var ladder = _rungs.Count;
				_rungs.Add(group.Select(e => edges[e].Target).ToHashSet());
				_perCaster.Add(group.Any(e => linksPerCaster[e]));
				foreach (var edge in group)
					_ladderOf[edge] = ladder;
			}
		}

		/// <summary>How many ladders the carrier's edges hold.</summary>
		public int Count => _rungs.Count;

		/// <summary>Whether edge <paramref name="edge" /> is a rung of some ladder.</summary>
		public bool IsRung(int edge)
		{
			return _ladderOf[edge] >= 0;
		}

		/// <summary>Whether edge <paramref name="edge" /> is a rung of a ladder that has already landed a rung this walk.</summary>
		public bool Skips(int edge)
		{
			return _ladderOf[edge] >= 0 && _landed.Contains(_ladderOf[edge]);
		}

		/// <summary>The targets of the ladder edge <paramref name="edge" /> is a rung of; empty for an edge that is not a rung.</summary>
		public IReadOnlySet<uint> RungsBeside(int edge)
		{
			return _ladderOf[edge] >= 0 ? _rungs[_ladderOf[edge]] : NoRungs;
		}

		/// <summary>
		///     Whether the ladder edge <paramref name="edge" /> is a rung of is linked by operator 94, so that a landing rung
		///     ends only the caster's own rungs on the subject; false for a 91 ladder, and for an edge that is not a rung.
		/// </summary>
		public bool IsPerCaster(int edge)
		{
			return _ladderOf[edge] >= 0 && _perCaster[_ladderOf[edge]];
		}

		/// <summary>Records that edge <paramref name="edge" /> landed, which closes its ladder for the rest of the walk.</summary>
		public void Landed(int edge)
		{
			if (_ladderOf[edge] >= 0)
				_landed.Add(_ladderOf[edge]);
		}
	}
}
