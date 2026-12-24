using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Rdb;
using Faolan.GameServer.World;

namespace Faolan.GameServer.Combat
{
	/// <summary>
	///     What this caster's spell actually costs and how long it takes: the per-cast overrides a character's trained
	///     feats and live buffs put on a spell's own properties.
	/// </summary>
	/// <remarks>
	///     <para>
	///         One mechanism, two sources. The client states the identical record - GameAction kinds 53054
	///         <c>SpellStatModifier</c> and 53062 <c>SpellLineStatModifier</c>, the same four slots - on a feat
	///         (<c>FeatSpellStatModifier</c>) and on a spell (<c>SpellSpellStatModifier</c>). A feat that makes your
	///         Shock cheaper and a buff that makes your next Shock cheaper differ only in where the row was read from
	///         and how it reaches the caster, so they are folded here rather than in two engines.
	///     </para>
	///     <para>
	///         The catalog half is read whole and cached (1,571 rows the importer owns), the same shape and for the
	///         same reason as <see cref="SpellAreaCatalog" />: the lookup is on the cast path. The feat half is per
	///         character and is not cached here, because training changes it and it is one indexed query.
	///     </para>
	/// </remarks>
	public sealed class SpellModifierService
	{
		private readonly ICatalogRepository _catalog;
		private readonly ICharacterStatRepository _stats;
		private readonly PassiveSpells _passives;
		private readonly SemaphoreSlim _lock = new SemaphoreSlim(1, 1);

		// carrier spell -> its modifier rows, line -> member spells, and (carrier, sequence) -> the row's condition run,
		// all resolved once.
		private Dictionary<uint, SpellSpellStatModifier[]>? _byCarrier;
		private Dictionary<uint, uint[]>? _lineMembers;
		private Dictionary<(uint SpellId, int Sequence), ItemTemplateStatModifiers.Criterion[]>? _criteria;

		public SpellModifierService(ICatalogRepository catalog, ICharacterStatRepository stats, PassiveSpells passives)
		{
			_catalog = catalog;
			_stats = stats;
			_passives = passives;
		}

		/// <summary>
		///     The effective modifiers on <paramref name="spellId" /> for this caster: their trained feats, plus every
		///     live buff and known passive whose spell states a modifier aimed at it.
		/// </summary>
		/// <param name="activeBuffWireIds">
		///     The wire ids the buff registry is keyed by ((base &lt;&lt; 8) | rank); the catalog is keyed by the base.
		/// </param>
		/// <param name="trainedFeats">
		///     The caster's trained feats (wire ids), for the <c>HasFeat</c> / <c>HasNotFeat</c> gates that pick a
		///     passive's row for the trained rank. Null leaves those gates unevaluated, which lets every row through.
		/// </param>
		public async Task<SpellModifiers> For(uint characterId, IEnumerable<uint> activeBuffWireIds, uint spellId, IReadOnlySet<uint>? trainedFeats = null)
		{
			await EnsureCatalog();

			var absolute = new Dictionary<CharacterStatId, int>();
			var percent = new Dictionary<CharacterStatId, int>();

			// The feat half. A row is kept only if it aims at this spell - directly, or through a line this spell is a
			// rank of.
			foreach (var row in await _stats.GetCharacterFeatSpellStatModifiers(characterId))
				if (Targets(row.SpellId, row.SpellLineId, spellId))
					Fold(absolute, percent, row.StatId, row.Value, row.PercentHundredths);

			// The spell half, off the same catalog every cast reads: every live buff, and every passive the caster
			// knows. A passive is never on the buff bar (`Ring of Fire` is a spell its feat teaches), so reading only
			// the bar never reached its rows.
			var carriers = activeBuffWireIds.Select(id => id >> 8).ToHashSet();
			carriers.UnionWith(await _passives.KnownBy(characterId));
			foreach (var carrier in carriers)
			{
				if (!_byCarrier!.TryGetValue(carrier, out var rows))
					continue;

				foreach (var row in rows)
					if (Targets(row.TargetSpellId, row.TargetSpellLineId, spellId) && Holds(row, carriers, trainedFeats))
						Fold(absolute, percent, row.StatId, row.Value, row.PercentHundredths);
			}

			return new SpellModifiers(absolute, percent);
		}

		/// <summary>
		///     Convenience for the common caller shape: a live player entity carries its own buff registry.
		/// </summary>
		public Task<SpellModifiers> For(uint characterId, WorldEntity? entity, uint spellId)
		{
			return For(characterId, entity?.ActiveBuffs.Keys ?? [], spellId, entity?.TrainedFeats);
		}

		// Whether a row's own conditions hold. A passive states one row per feat rank and gates each on
		// `HasFeat <rank n>, HasNotFeat <rank n+1>`: `Ring of Fire`'s five -10..-50 rows on stat 447 would fold to
		// -150 and take Waves of Flame's 1 s interval to nothing, where the trained rank's row is the one that applies.
		private bool Holds(SpellSpellStatModifier row, IReadOnlySet<uint> running, IReadOnlySet<uint>? trainedFeats)
		{
			return !_criteria!.TryGetValue((row.SpellId, row.Sequence), out var run) ||
				CriteriaEvaluator.Permits(run, _ => null, null, out _, running.Contains, trainedFeats == null ? null : trainedFeats.Contains);
		}

		// Whether a modifier row aims at `spellId`. Exactly one of the two target columns is set - the kind says which
		// - and a line row covers every rank of the line at once, which is the point of the 53062 form.
		private bool Targets(uint? targetSpellId, uint? targetLineId, uint spellId)
		{
			if (targetSpellId is { } direct)
				return direct == spellId;

			return targetLineId is { } line && _lineMembers!.TryGetValue(line, out var members) && members.Contains(spellId);
		}

		// `Value` and `PercentHundredths` are alternatives, never a pair: the client's own tooltip builder renders them
		// through two different formatters, and exactly one is set on every shipped row. They therefore accumulate into
		// two separate totals rather than one number, and the caller decides how to combine them with the base.
		private static void Fold(Dictionary<CharacterStatId, int> absolute, Dictionary<CharacterStatId, int> percent,
			CharacterStatId stat, int? value, int? percentHundredths)
		{
			if (value is { } v)
				absolute[stat] = absolute.GetValueOrDefault(stat) + v;

			if (percentHundredths is { } p)
				percent[stat] = percent.GetValueOrDefault(stat) + p;
		}

		private async Task EnsureCatalog()
		{
			if (_byCarrier != null && _lineMembers != null && _criteria != null)
				return;

			await _lock.WaitAsync();
			try
			{
				_byCarrier ??= (await _catalog.GetSpellStatModifiers())
					.GroupBy(m => m.SpellId)
					.ToDictionary(g => g.Key, g => g.OrderBy(m => m.Sequence).ToArray());

				_lineMembers ??= (await _catalog.GetSpellLineMembers())
					.GroupBy(x => x.Line)
					.ToDictionary(g => g.Key, g => g.Select(x => x.SpellId).ToArray());

				_criteria ??= (await _catalog.GetSpellStatModifierCriteria())
					.GroupBy(c => (c.SpellId, c.Sequence))
					.ToDictionary(g => g.Key, g => g.OrderBy(c => c.Pos)
						.Select(c => new ItemTemplateStatModifiers.Criterion(c.CriterionId, c.Value, c.Operator)).ToArray());
			}
			finally
			{
				_lock.Release();
			}
		}
	}

	/// <summary>
	///     The folded modifiers on one spell for one caster: the absolute deltas and the relative ones, kept apart
	///     because the wire keeps them apart.
	/// </summary>
	public sealed class SpellModifiers
	{
		public static readonly SpellModifiers None = new SpellModifiers(new Dictionary<CharacterStatId, int>(), new Dictionary<CharacterStatId, int>());

		private readonly IReadOnlyDictionary<CharacterStatId, int> _absolute;
		private readonly IReadOnlyDictionary<CharacterStatId, int> _percent;

		internal SpellModifiers(IReadOnlyDictionary<CharacterStatId, int> absolute, IReadOnlyDictionary<CharacterStatId, int> percent)
		{
			_absolute = absolute;
			_percent = percent;
		}

		public bool IsEmpty => _absolute.Count == 0 && _percent.Count == 0;

		/// <summary>
		///     The relative delta on a stat, in hundredths of a percent (-10000 = -100%), or 0 for none.
		/// </summary>
		public int PercentHundredths(CharacterStatId stat)
		{
			return _percent.GetValueOrDefault(stat);
		}

		/// <summary>The absolute delta on a stat, in the stat's own wire units, or 0 for none.</summary>
		public int Absolute(CharacterStatId stat)
		{
			return _absolute.GetValueOrDefault(stat);
		}

		/// <summary>
		///     Applies both halves to a base value held in the column's units, clamped at zero.
		/// </summary>
		/// <remarks>
		///     <para>
		///         The absolute half's units are pinned by two independent sources that agree on every stat: the
		///         client's own divisor table (<see cref="StatDisplayScale" />, transcribed from
		///         <c>FUN_011197f0</c>/<c>FUN_01119ca0</c>) and the importer's field-to-column conversion. A modifier
		///         states its delta in the property-run field's units - the same units the column was built from - so
		///         the factor is whatever the importer already applies:
		///     </para>
		///     <list type="table">
		///         <item><c>294 Casting Time</c> to <c>CastTime</c> is <c>field * 10</c> ms, so the modifier is in
		///         centiseconds: the shipped -900..100 is -9.00 s..+1.00 s, and the client divides the same field by
		///         100 with no unit suffix.</item>
		///         <item><c>8 Duration</c> to <c>DurationMs</c> is <c>field * 10</c>, same reading.</item>
		///         <item><c>447 ChannelingInterval</c> to <c>ChannelingIntervalMs</c> is <c>field * 10</c> as well:
		///         <c>Ring of Fire</c>'s -10..-50 is -0.1 s..-0.5 s off Waves of Flame's 1 s.</item>
		///         <item><c>129</c>/<c>147</c>: the columns store the field raw as hundredths of a percent and the
		///         client draws <c>field / 100</c> with a <c>%</c>, so a modifier of 2750 is +27.50% and needs no
		///         conversion at all.</item>
		///         <item><c>347</c>/<c>348</c>: <c>SplashRadius</c>/<c>SplashDamage</c> are <c>field / 100f</c>;
		///         <c>349</c> and <c>132</c> are stored raw, and <c>349</c> is the checkable one - the client scales
		///         it by 1, and every shipped modifier is a small integer (1..20 targets).</item>
		///     </list>
		///     <para>
		///         Order: additive first, then relative. That is the client's own composition for a value carrying
		///         both - <c>FUN_014a9c10</c> forms <c>value + additive</c> and hands it to <c>FUN_014a9f90</c>, which
		///         multiplies. Assumed to hold for spell-property modifiers, which are a different applier; it only
		///         matters where a stat carries both halves at once, which no shipped carrier does.
		///     </para>
		/// </remarks>
		public int Apply(int baseValue, CharacterStatId stat)
		{
			// Clamped here rather than left to `ApplyPercent`, which only clamps when there is a percent to apply. A
			// -5000 absolute on a 1000 base has no relative half to pass through, and an unclamped sum would reach the
			// caller as a negative cast time or mana cost.
			var shifted = baseValue + Absolute(stat) * ColumnScale(stat);
			return shifted <= 0 ? 0 : ApplyPercent(shifted, stat);
		}

		/// <summary>
		///     Applies only the relative half to a base value, clamped at zero. Most callers want
		///     <see cref="Apply" />, which applies both halves.
		/// </summary>
		public int ApplyPercent(int baseValue, CharacterStatId stat)
		{
			var pct = PercentHundredths(stat);
			if (pct == 0 || baseValue == 0)
				return baseValue;

			var scaled = baseValue * (10000L + pct) / 10000L;
			return scaled <= 0 ? 0 : (int)scaled;
		}

		// The factor from a modifier's own units (the property-run field's) to the units the column holds. 1 wherever
		// the importer stores the field verbatim, which is all of them but the two centisecond-to-millisecond pairs.
		private static int ColumnScale(CharacterStatId stat)
		{
			return stat switch
			{
				CharacterStatId.CastingTimeSeconds => 10,
				CharacterStatId.Duration => 10,
				CharacterStatId.ChannelingInterval => 10,
				_ => 1
			};
		}
	}
}
