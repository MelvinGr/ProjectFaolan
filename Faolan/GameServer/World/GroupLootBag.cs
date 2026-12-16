using System.Collections.Generic;
using System.Linq;
using Faolan.Core.Network.Server.CsPlayerAgent;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     The group's claim on one loot bag: whose it is, under which rules, and the state of every slot those rules
	///     reserve. Lives on the bag's <see cref="WorldEntity.GroupLoot" />, null for a solo kill.
	/// </summary>
	/// <remarks>
	///     Session state only, like the bag itself. The members taking part are fixed when the bag drops (those near
	///     it), because a roll waits on every one of them: retail's bag 0x10ea stayed open with one vote missing until
	///     its rolls were cancelled.
	/// </remarks>
	public sealed class GroupLootBag
	{
		public GroupLootBag(GroupLootRules rules, IReadOnlyList<uint> eligible)
		{
			Rules = rules;
			Eligible = eligible;
		}

		public GroupLootRules Rules { get; }

		/// <summary>The members taking part, by character id (which is also their world handle).</summary>
		public IReadOnlyList<uint> Eligible { get; }

		/// <summary>The slots held back for need/greed rolls, by bag position.</summary>
		public SortedDictionary<int, ReservedSlot> Reserved { get; } = [];

		/// <summary>The need/greed popup has gone out; it goes out once, at the bag's first open.</summary>
		public bool RollsAnnounced { get; set; }

		/// <summary>The group's hold on the bag is over (its rolls were cancelled): whatever is left is anyone's.</summary>
		public bool Closed { get; set; }

		public bool IsEligible(uint characterId)
		{
			return Eligible.Contains(characterId);
		}

		/// <summary>Whether <paramref name="characterId" /> may take the item at <paramref name="position" /> right now.</summary>
		public bool CanTake(uint characterId, int position)
		{
			if (Closed)
				return true;

			// A free slot is any member's; a rolled one is nobody's until its roll settles, then its winner's.
			if (!Reserved.TryGetValue(position, out var slot))
				return IsEligible(characterId);

			return slot.Owner != 0 && slot.Owner == characterId;
		}
	}

	/// <summary>One rolled slot: its votes while the roll is open, then its owner.</summary>
	public sealed class ReservedSlot
	{
		/// <summary>The character the slot went to, 0 while undecided.</summary>
		public uint Owner { get; set; }

		public Dictionary<uint, NeedGreedVote> Votes { get; } = [];
	}

	/// <summary>One member's answer to a slot's roll. A pass has no roll.</summary>
	public sealed record NeedGreedVote(bool Pass, bool Need, uint Roll);
}
