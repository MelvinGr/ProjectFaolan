using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Rdb;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     Lands a spell's threat changes on the creature it hit: the taunts, detaunts and forced engages the client's own
	///     spell records state (<see cref="SpellHateEffect" />).
	/// </summary>
	public class SpellThreatService
	{
		/// <summary>
		///     The threat kind a taunt adds and that fades. The client only gives an index; this one is Goad's, whose
		///     1,000,000 is the size of the temporary threat raid taunts add. [V0: matched by size, not traced]
		/// </summary>
		private const int TauntHateType = 6;

		private const int EveryHateType = -1;

		private readonly ICatalogRepository _database;
		private readonly SemaphoreSlim _lock = new SemaphoreSlim(1, 1);
		private readonly ILogger _logger;
		private Dictionary<uint, Change[]>? _bySpell;

		public SpellThreatService(ICatalogRepository database, ILogger logger)
		{
			_database = database;
			_logger = logger;
		}

		/// <summary>Applies <paramref name="spellBase" />'s threat changes for <paramref name="caster" /> to the creature it landed on.</summary>
		public async Task Land(WorldEntity? caster, WorldEntity? victim, uint spellBase)
		{
			if (caster is not { IsPlayer: true } || victim is not { IsPlayer: false, OwnerHandle: null, IsDead: false })
				return;
			if (!victim.FightsBack)
				return;
			if (!(await Changes()).TryGetValue(spellBase, out var changes))
				return;

			var angered = false;
			foreach (var change in changes)
			{
				if (!CriteriaEvaluator.Permits(change.Criteria, id => StatOf(caster, id), id => StatOf(victim, id), out _,
					    spell => caster.ActiveBuffs.Keys.Any(id => id >> 8 == spell), caster.TrainedFeats.Contains))
					continue;

				angered |= Apply(victim.Threat, victim, caster.Handle, change.Effect, change.DurationMs);
			}

			_logger.LogDebug("Spell {Spell} moved {Player}'s threat on {Npc} (0x{Handle:X8}) to {Threat:F0}.", spellBase, caster.Name, victim.Name, victim.Handle,
				victim.Threat.Total(caster.Handle));

			// A taunt is an attack: it starts the fight as a hit would, from outside the creature's sight too.
			if (!angered)
				return;
			victim.LastAttackerHandle = caster.Handle;
			victim.LastCombatAt = DateTimeOffset.UtcNow;
		}

		/// <returns>Whether the change turns the creature's anger towards the caster rather than away.</returns>
		internal static bool Apply(ThreatList threat, WorldEntity victim, uint caster, SpellHateEffect effect, uint durationMs)
		{
			switch (effect.Kind)
			{
				case GameActionTypes.HateValueAdd:
					threat.Add(caster, effect.Amount, effect.HateType == TauntHateType);
					return effect.Amount > 0;

				case GameActionTypes.HateModify:
				{
					// The percentage left: Detaunt (-25%) states 75 and Taunt (+25%) 125. The negative ones state the
					// change instead (Dark Meditation's -50 is the 50% its castable Misdirection promises).
					var factor = (effect.Amount < 0 ? 100 + effect.Amount : effect.Amount) / 100.0;
					threat.Scale(caster, factor,
						lasting: effect.HateType != TauntHateType,
						temporary: effect.HateType is EveryHateType or TauntHateType);
					return false;
				}

				case GameActionTypes.HatelistStepUp:
					threat.StepUp(caster);
					return true;

				case GameActionTypes.HatelistStepDown:
					threat.StepDown(caster);
					return false;

				case GameActionTypes.HatelistStepToTop:
					threat.StepToTop(caster);
					return true;

				// Forced Engage holds the creature on the soldier for the 3.5 s its record runs. The same element also sits
				// on spells with no duration, where there is no time to hold it for.
				case GameActionTypes.OverrideMostHatedTarget when durationMs > 0:
					threat.Notice(caster);
					victim.ForcedTarget = (caster, DateTimeOffset.UtcNow.AddMilliseconds(durationMs));
					return true;

				// AddComboHate is stored but not applied: whether its amount is threat or a percentage is not decoded.
				default:
					return false;
			}
		}

		private static int? StatOf(WorldEntity entity, CharacterStatId stat)
		{
			return stat switch
			{
				CharacterStatId.Level => (int)entity.Level,
				CharacterStatId.HealthCurrent => (int?)entity.Vitals?.Health,
				_ => entity.BuffedStats.TryGetValue(stat, out var value) ? (int)value : null
			};
		}

		private async Task<Dictionary<uint, Change[]>> Changes()
		{
			if (_bySpell != null)
				return _bySpell;

			await _lock.WaitAsync();
			try
			{
				if (_bySpell != null)
					return _bySpell;

				var criteria = (await _database.GetSpellHateEffectCriteria()).ToLookup(c => (c.SpellId, c.Sequence),
					c => new ItemTemplateStatModifiers.Criterion(c.CriterionId, c.Value, c.Operator));
				var bySpell = new Dictionary<uint, Change[]>();
				foreach (var spell in (await _database.GetSpellHateEffects()).GroupBy(h => h.SpellId))
				{
					var durationMs = (await _database.GetSpell(spell.Key))?.DurationMs ?? 0;
					bySpell[spell.Key] = [.. spell.Select(h => new Change(h, durationMs, [.. criteria[(h.SpellId, h.Sequence)]]))];
				}

				return _bySpell = bySpell;
			}
			finally
			{
				_lock.Release();
			}
		}

		private sealed record Change(SpellHateEffect Effect, uint DurationMs, ItemTemplateStatModifiers.Criterion[] Criteria);
	}
}
