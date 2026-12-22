using System.Collections.Generic;
using System.Collections.Immutable;
using Faolan.Core.Enums;

namespace Faolan.Core.Network.Constants
{
	/// <summary>
	///     The dance mode one race dance puts the player in: the <c>Transition</c> animation action, the BCC stance the
	///     transition enters, and the enter record's timing words per sex.
	/// </summary>
	public readonly record struct DanceStance(uint Action, uint Stance, DanceTiming Male, DanceTiming Female)
	{
		/// <summary>The enter record's timing words for a dancer of this sex.</summary>
		public DanceTiming TimingFor(Sex sex)
		{
			return sex == Sex.Female
				? Female
				: Male;
		}
	}

	/// <summary>
	///     The enter record's <c>CommandMessage.activation_time</c>, and its <c>recharge_time</c> where retail sends one.
	/// </summary>
	public readonly record struct DanceTiming(uint Activation, uint? Recharge = null);

	/// <summary>
	///     What a <c>Dance:</c> cast does: it puts the caster in their race's dance stance, the mode in which the
	///     direction keys play the dance combos (<c>Cimmerian_Dance_combo1..3</c>, ...) instead of attacks.
	/// </summary>
	/// <remarks>
	///     The spell itself carries nothing ("Enter Cimmerian dance mode.", no effect and no buff). Retail answers the
	///     cast with its begin and complete, then a seq-0x0010 <c>Transition</c> prepare record, the 2 s
	///     <c>DispatchLockTemplate</c>, and the <c>Transition</c> begin whose tail is <c>[stance][1][0][0][0]</c>: the new
	///     stance, then idle, the state it left. Leaving is the client's own <c>Transition</c> with the pair reversed.
	///     The timing words are the dance and the dancer's sex, whatever their race. Every enter record in the corpus agrees,
	///     43 records without an exception, the sex read from the dancer's own spawn (records per cell):
	///     <code>
	///     dance                        action  stance  male                 female
	///     Dance: Cimmerian   4307375  234786  0x5E    131           x7     79  x7
	///     Dance: Aquilonian  4307373  185063  0x5F    98, recharge 1 x2    67  x12
	///     Dance: Stygian     4307374  234788  0x60    139           x5     159 x3
	///     Dance: Khitan      4307372  234787  0x61    171           x5     159 x2
	///     </code>
	///     The male Aquilonian words come from two Aquilonian Folk Dancers, NPCs: no male player was captured dancing it.
	///     In the five other cells that hold both, NPCs and players carry the same words.
	/// </remarks>
	public static class DanceStances
	{
		private static readonly ImmutableDictionary<uint, DanceStance> BySpell = new Dictionary<uint, DanceStance>
		{
			[4307372] = new(234787, 0x61, new DanceTiming(171), new DanceTiming(159)), // Dance: Khitan
			[4307373] = new(185063, 0x5F, new DanceTiming(98, 1), new DanceTiming(67)), // Dance: Aquilonian
			[4307374] = new(234788, 0x60, new DanceTiming(139), new DanceTiming(159)), // Dance: Stygian
			[4307375] = new(234786, 0x5E, new DanceTiming(131), new DanceTiming(79)) // Dance: Cimmerian
		}.ToImmutableDictionary();

		/// <summary>The dance stance <paramref name="spellId" /> (a base spell id) enters, or null when it is not a race dance.</summary>
		public static DanceStance? ForSpell(uint spellId)
		{
			return BySpell.TryGetValue(spellId, out var stance)
				? stance
				: null;
		}
	}
}
