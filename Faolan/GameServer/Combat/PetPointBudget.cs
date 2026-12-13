using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Faolan.GameServer.World;

namespace Faolan.GameServer.Combat
{
	/// <summary>
	///     The pet-point cap: what a summoner's pets out cost, and whether one more fits.
	/// </summary>
	/// <remarks>
	///     <para>
	///         The cap is the owner's <c>PetPoints</c> stat (0x1C8), which no source but feats states: the necromancer's
	///         auto-trained <c>Pet Mastery</c> ladder gives 2 at level 5, 4 at 10, 6 at 15 and 8 at 20 (two ranks per
	///         step, the ladder keeping the higher), and the demonologist's <c>Demonologist</c> feat gives 4. The server
	///         never sends it - it is 0 in every captured login snapshot, the level-80 necromancer's included - because the
	///         client derives it from the same feats.
	///     </para>
	///     <para>
	///         A pet's cost is its summoning spell's <c>SummonPointCost</c>, stated twice on the wire: the PetIIR
	///         owner-assign's kind triple and the pet's own <c>PetPoints</c> stat. Over the contributed necromancer
	///         captures (Mutilators and Corruptors at 1 point each, levels 5-25) the most points out at once track the
	///         ladder: 2 at level 5, 4 at 14, 6 at 17-19, 8 at 20-23.
	///     </para>
	///     <para>
	///         The client refuses an over-cap summon on its own and seldom sends one, so this is the server-side half
	///         of a check the client already makes: a client that sends one anyway gets its cast aborted, which is how
	///         retail ends a cast that does not happen.
	///     </para>
	/// </remarks>
	public static class PetPointBudget
	{
		/// <summary>The points the given entities cost against <paramref name="ownerHandle" />'s cap: its live pets only.</summary>
		public static uint InUse(IEnumerable<WorldEntity> entities, uint ownerHandle)
		{
			return (uint)entities.Where(e => e.OwnerHandle == ownerHandle && !e.IsDead).Sum(e => (long)e.PetPointCost);
		}

		/// <summary>
		///     Whether a pet costing <paramref name="cost" /> fits under <paramref name="cap" /> with
		///     <paramref name="inUse" /> already out. A free pet always fits.
		/// </summary>
		public static bool Fits(uint inUse, uint cost, int cap)
		{
			return cost == 0 || inUse + cost <= Math.Max(cap, 0);
		}
	}

	/// <summary>One pet held across a zone change: enough to summon it again on the far side.</summary>
	/// <param name="Remaining">How long a timed pet had left; null for a pet that stays until dismissed.</param>
	public sealed record CarriedPet(string Template, bool Combat, uint PointCost, TimeSpan? Remaining);

	/// <summary>
	///     The pets a character had out when a zone change tore its world connection down, keyed by character id.
	/// </summary>
	/// <remarks>
	///     Retail brings the pets along: on the far side of the handoff, right after the owner's own spawn and buffs,
	///     each pet is spawned again under a new handle and re-bound with a PetIIR owner-assign - six Mutilators within
	///     0.2 s of the reconnect, 35 re-bound pets over the contributed necromancer captures, none preceded by a summon
	///     cast. The entity cannot simply move: it lives in the old zone, and the handle is session-volatile. The hold
	///     is the bridge, the same shape as <see cref="CarriedBuffHold" />, and like it is not persisted.
	/// </remarks>
	public sealed class CarriedPetHold
	{
		// A re-entry that never arrives (the client crashed mid-load) must not hand its pets to a much later login.
		private static readonly TimeSpan MaxHold = TimeSpan.FromMinutes(5);

		private readonly ConcurrentDictionary<uint, (DateTimeOffset At, IReadOnlyList<CarriedPet> Pets)> _held = new();

		/// <summary>Hold these pets for the character, replacing anything held before; an empty list clears it.</summary>
		public void Carry(uint characterId, IReadOnlyList<CarriedPet> pets, DateTimeOffset now)
		{
			if (pets.Count == 0)
				_held.TryRemove(characterId, out _);
			else
				_held[characterId] = (now, pets);
		}

		/// <summary>What is held for the character, removed from the hold. Empty when nothing is, or the hold went stale.</summary>
		public IReadOnlyList<CarriedPet> Consume(uint characterId, DateTimeOffset now)
		{
			return _held.TryRemove(characterId, out var held) && now - held.At <= MaxHold ? held.Pets : [];
		}
	}
}
