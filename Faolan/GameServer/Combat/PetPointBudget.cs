using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Faolan.Core.Enums;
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
	///     <para>
	///         The cap is enforced only where the owner's data states one. Pet Mastery and Demonologist are the only
	///         <c>PetPoints</c> sources held, yet other summons cost points: the Dark Templar's <c>Unearthly
	///         Apprentice</c> (2/4/6/8 by rank) and four summons no class owns (<c>Cacodemon</c>, <c>Corrupt Soul</c>,
	///         <c>General of the Dead</c>, <c>Undead Champion: Slaughter Wraith</c>). Retail Dark Templars do summon the
	///         apprentice, so their cap has a source this server does not hold, and reading "no source" as a cap of 0
	///         would refuse every such cast. An owner with no source is therefore not capped, and the caller says so
	///         in the log. Open work tracked in GitHub #135.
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
		///     <paramref name="inUse" /> already out. A free pet always fits, and so does any pet when
		///     <paramref name="cap" /> is null: the owner's data states no cap to hold it to.
		/// </summary>
		public static bool Fits(uint inUse, uint cost, int? cap)
		{
			return cost == 0 || cap is not { } stated || inUse + cost <= Math.Max(stated, 0);
		}

		/// <summary>
		///     The owner's cap from its stat totals: its <c>PetPoints</c> (0x1C8), or null when no source states one.
		///     A stated 0 stays 0; only an absent stat is null.
		/// </summary>
		public static int? CapFrom(IReadOnlyDictionary<CharacterStatId, int> stats)
		{
			return stats.TryGetValue(CharacterStatId.PetPoints, out var cap) ? cap : null;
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
