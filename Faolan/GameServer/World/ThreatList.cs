using System;
using System.Collections.Generic;
using System.Linq;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     Who a creature hates and how much: one entry per attacker, the highest total being the one it fights.
	/// </summary>
	/// <remarks>
	///     <para>
	///         The rules are read off retail's own threat meter (<c>ThreatMeterDataIIR</c>, level 80 raids and world
	///         bosses): the boss's target holds the highest total in 2,108 of 2,129 snapshots, and it turns as soon as
	///         somebody passes the target, with no margin. Healing adds nothing.
	///     </para>
	///     <para>
	///         Amounts are in the wire's hundredths, the unit the meter and the client's hate effects both use: one point
	///         of displayed damage is <see cref="ThreatPerDamage" />.
	///     </para>
	///     <para>
	///         An entry has two parts. The lasting part is damage and everything else that stays; the temporary part is a
	///         taunt's, and fades (<see cref="Advance" />).
	///     </para>
	/// </remarks>
	public sealed class ThreatList
	{
		/// <summary>
		///     Threat per displayed point of a player's damage. Retail's per-player totals run at a median 0.96 threat per
		///     hundredth, spread by hate modifiers this server does not apply.
		/// </summary>
		public const double ThreatPerDamage = 100;

		/// <summary>A pet's share of <see cref="ThreatPerDamage" />: 0.25 measured on magic hits, 0.242 on physical.</summary>
		public const double PetShare = 0.25;

		/// <summary>What is left of a taunt's threat after one second: the median step of the undisturbed fades in the raid captures.</summary>
		public const double TemporaryKeptPerSecond = 0.80;

		// What being noticed is worth: enough to be on the list, never enough to outweigh a hit.
		private const double NoticedThreat = 1;

		private readonly Dictionary<uint, Entry> _entries = [];

		public int Count => _entries.Count;

		/// <summary>Everyone on the list.</summary>
		public IReadOnlyCollection<uint> Handles => _entries.Keys;

		public bool Contains(uint handle)
		{
			return _entries.ContainsKey(handle);
		}

		/// <summary>The handle's whole threat, 0 when it is not on the list.</summary>
		public double Total(uint handle)
		{
			return _entries.TryGetValue(handle, out var entry) ? entry.Total : 0;
		}

		/// <summary>Puts a handle on the list without giving it any real threat: the creature has seen it.</summary>
		public void Notice(uint handle)
		{
			if (!_entries.ContainsKey(handle))
				_entries[handle] = new Entry { Lasting = NoticedThreat };
		}

		/// <summary>Records a hit, in displayed points.</summary>
		/// <param name="hateModifier">
		///     The attacker's <see cref="WorldEntity.HateModifier" />. The modifiers add up and scale the hit once: a captured
		///     player with two +5% buffs gained exactly 1.100 threat per point.
		/// </param>
		public void AddDamage(uint handle, int damage, bool byPet = false, int hateModifier = 0)
		{
			if (damage > 0)
				Add(handle, damage * ThreatPerDamage * (byPet ? PetShare : 1) * Math.Max(0, 1 + hateModifier / 100.0), temporary: false);
		}

		/// <summary>Adds or, with a negative amount, takes away threat. Neither part goes below zero.</summary>
		public void Add(uint handle, double amount, bool temporary)
		{
			if (!_entries.TryGetValue(handle, out var entry))
			{
				if (amount <= 0)
					return; // nothing to lose, and losing threat is no reason to be noticed
				_entries[handle] = entry = new Entry();
			}

			if (temporary)
				entry.Temporary = Math.Max(0, entry.Temporary + amount);
			else
				entry.Lasting = Math.Max(0, entry.Lasting + amount);
		}

		/// <summary>Scales a handle's threat: 0.5 halves it, 0 clears it but leaves the handle on the list.</summary>
		public void Scale(uint handle, double factor, bool lasting = true, bool temporary = true)
		{
			if (!_entries.TryGetValue(handle, out var entry))
				return;

			factor = Math.Max(0, factor);
			if (lasting)
				entry.Lasting *= factor;
			if (temporary)
				entry.Temporary *= factor;
		}

		/// <summary>Puts a handle just above everyone else.</summary>
		public void StepToTop(uint handle)
		{
			RaiseAbove(handle, _entries.Where(e => e.Key != handle).Select(e => e.Value.Total).DefaultIfEmpty(0).Max());
		}

		/// <summary>Moves a handle one place up the list, just above the entry that was next above it.</summary>
		public void StepUp(uint handle)
		{
			var mine = Total(handle);
			var above = _entries.Where(e => e.Key != handle && e.Value.Total >= mine).Select(e => e.Value.Total).ToList();
			RaiseAbove(handle, above.Count == 0 ? 0 : above.Min());
		}

		/// <summary>Moves a handle one place down the list, just below the entry that was next below it.</summary>
		public void StepDown(uint handle)
		{
			if (!_entries.TryGetValue(handle, out var entry))
				return;

			var below = _entries.Where(e => e.Key != handle && e.Value.Total <= entry.Total).Select(e => e.Value.Total).ToList();
			if (below.Count == 0)
				return; // already last

			entry.Lasting = Math.Max(0, below.Max() - NoticedThreat);
			entry.Temporary = 0;
		}

		public void Remove(uint handle)
		{
			_entries.Remove(handle);
		}

		public void Clear()
		{
			_entries.Clear();
		}

		/// <summary>Fades the temporary threat.</summary>
		public void Advance(double seconds)
		{
			if (_entries.Count == 0)
				return;

			var kept = Math.Pow(TemporaryKeptPerSecond, seconds);
			foreach (var entry in _entries.Values)
			{
				if (entry.Temporary > 0)
					entry.Temporary = entry.Temporary * kept is var left and >= 1 ? left : 0;
			}
		}

		/// <summary>
		///     The most hated handle <paramref name="eligible" /> accepts, or null. A tie stays with
		///     <paramref name="current" />, so two players on equal threat do not trade the creature back and forth.
		/// </summary>
		public uint? Top(Func<uint, bool> eligible, uint? current = null)
		{
			uint? top = null;
			var best = double.NegativeInfinity;
			foreach (var (handle, entry) in _entries)
			{
				if (entry.Total < best || (entry.Total == best && handle != current) || !eligible(handle))
					continue;

				top = handle;
				best = entry.Total;
			}

			return top;
		}

		private void RaiseAbove(uint handle, double threat)
		{
			if (!_entries.TryGetValue(handle, out var entry))
				_entries[handle] = entry = new Entry();
			if (entry.Total <= threat || entry.Total <= 0)
				entry.Lasting = threat + NoticedThreat - entry.Temporary;
		}

		private sealed class Entry
		{
			public double Lasting { get; set; }
			public double Temporary { get; set; }
			public double Total => Lasting + Temporary;
		}
	}
}
