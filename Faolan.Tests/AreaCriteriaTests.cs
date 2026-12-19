using System.Collections.Generic;
using System.Linq;
using Faolan.Core.Database.Tables;
using Faolan.Core.Rdb;
using Faolan.GameServer.Combat;
using Xunit;

namespace Faolan.Tests
{
	// Which instant areas a cast applies (`CastService.AreasThatHold`), on the gates the catalog ships: a running-gate
	// behind selector 18 reads the cast's target, and a known spell is running for the caster only when it is a
	// passive (`PassiveSpells`).
	public class AreaCriteriaTests
	{
		private static ItemTemplateStatModifiers.Criterion C(uint op, uint value = 0)
		{
			return new ItemTemplateStatModifiers.Criterion(0, value, op);
		}

		private static SpellAreaEffect Area(uint sequence, uint effect)
		{
			return new SpellAreaEffect { SpellId = 215518, Sequence = sequence, Kind = 53088, EffectSpellId = effect, RadiusMetres = 3, Repeats = 1 };
		}

		// Rebuke (215518): 4882958 lands ungated, and its second stage 4887864 only on a target that already carries
		// either stage - `18, 91 4882958, 91 4887864, Or`.
		private static (SpellAreaEffect, IReadOnlyList<ItemTemplateStatModifiers.Criterion>)[] Rebuke()
		{
			return
			[
				(Area(0, 4887864), [C(18), C(91, 4882958), C(91, 4887864), C(3)]),
				(Area(1, 4882958), [])
			];
		}

		[Theory]
		[InlineData(new uint[0], new uint[] { 4882958 })]
		[InlineData(new uint[] { 4882958 }, new uint[] { 4887864, 4882958 })]
		[InlineData(new uint[] { 4887864 }, new uint[] { 4887864, 4882958 })]
		public void Rebuke_SecondStage_ReadsTheTarget(uint[] onTarget, uint[] landed)
		{
			var held = CastService.AreasThatHold(Rebuke(), _ => false, onTarget.Contains, _ => false, _ => null);

			Assert.Equal(landed, held.Select(a => a.EffectSpellId));
		}

		// The caster carrying the first stage is not the target carrying it.
		[Fact]
		public void Rebuke_TheCastersOwnBuffs_DoNotOpenTheSecondStage()
		{
			var held = CastService.AreasThatHold(Rebuke(), s => s == 4882958, _ => false, _ => false, _ => null);

			Assert.Equal([4882958u], held.Select(a => a.EffectSpellId));
		}

		// Life of Set's 3770009 area: `100, 93 231000, 91 4925125, And, 101 3074161, And` - the feat trained,
		// Triumphant Life of Set up, and Storm Blood NOT up.
		[Theory]
		[InlineData(false, true)]
		[InlineData(true, false)]
		public void LifeOfSet_NeedsStormBloodDown(bool stormBloodUp, bool applies)
		{
			(SpellAreaEffect, IReadOnlyList<ItemTemplateStatModifiers.Criterion>)[] runs =
			[
				(Area(4, 3770009), [C(100), C(93, 231000), C(91, 4925125), C(4), C(101, 3074161), C(4)])
			];
			var running = new HashSet<uint> { 4925125 };
			if (stormBloodUp)
				running.Add(3074161);

			var held = CastService.AreasThatHold(runs, running.Contains, _ => false, f => f == 231000, _ => null);

			Assert.Equal(applies, held.Count == 1);
		}

		// Knowing Storm Blood is not having it up: it is a castable (500 ms cast, 10 s buff), so only the buff bar
		// says it runs. Ring of Fire is a passive (no cast, 10 ms, no mana) and runs once known, whatever its recast.
		[Fact]
		public void OnlyAPassive_RunsByBeingKnown()
		{
			Assert.True(PassiveSpells.IsPassive(new Spell { Id = 4282304, CastTime = 0, DurationMs = 10, RecastCentiseconds = 6000 }));
			Assert.False(PassiveSpells.IsPassive(new Spell { Id = 3074161, CastTime = 500, DurationMs = 10000 }));
			Assert.False(PassiveSpells.IsPassive(new Spell { Id = 197064, CastTime = 1000, DurationMs = 14400000, ManaCost = 2, RecastCentiseconds = 1000 }));
			Assert.False(PassiveSpells.IsPassive(new Spell { Id = 279212, CastTime = 0, DurationMs = 0, ManaCost = 8, RecastCentiseconds = 800 }));
		}

		// Ring of Fire's rows for one stat, as the RDB states them: row n gated `93 <rank n>, 103 <rank n+1>, 4`, the
		// top one `93 <rank 5>` alone. Exactly one row holds for each trained rank, so the ranks never fold together.
		[Theory]
		[InlineData(1)]
		[InlineData(3)]
		[InlineData(5)]
		public void RingOfFire_TheTrainedRanksRowAlone_Holds(int rank)
		{
			const uint first = 1100600;
			var trained = Enumerable.Range(0, rank).Select(i => first + (uint)i).ToHashSet();
			var rows = Enumerable.Range(0, 5).Select(n => n < 4
				? new[] { C(93, first + (uint)n), C(103, first + (uint)n + 1), C(4) }
				: new[] { C(93, first + (uint)n) }).ToArray();

			var holding = rows.Select((run, n) => (run, n)).Where(r => CriteriaEvaluator.Permits(r.run, _ => null, null, out _, null, trained.Contains)).ToList();

			Assert.Equal(rank - 1, Assert.Single(holding).n);
		}
	}
}
