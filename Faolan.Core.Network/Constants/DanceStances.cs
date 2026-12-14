using System.Collections.Generic;
using System.Collections.Immutable;

namespace Faolan.Core.Network.Constants
{
	/// <summary>
	///     The dance mode one race dance puts the player in: the <c>Transition</c> animation action, the BCC stance the
	///     transition enters, and the enter record's activation word (<c>CommandMessage.activation_time</c>).
	/// </summary>
	public readonly record struct DanceStance(uint Action, uint Stance, uint Activation);

	/// <summary>
	///     What a <c>Dance:</c> cast does: it puts the caster in their race's dance stance, the mode in which the
	///     direction keys play the dance combos (<c>Cimmerian_Dance_combo1..3</c>, ...) instead of attacks.
	/// </summary>
	/// <remarks>
	///     The spell itself carries nothing ("Enter Cimmerian dance mode.", no effect and no buff). Retail answers the
	///     cast with its begin and complete, then a seq-0x0010 <c>Transition</c> prepare record, the 2 s
	///     <c>DispatchLockTemplate</c>, and the <c>Transition</c> begin whose tail is <c>[stance][1][0][0][0]</c>: the new
	///     stance, then idle, the state it left. Leaving is the client's own <c>Transition</c> with the pair reversed.
	///     Every own-player sighting agrees:
	///     <code>
	///     Dance: Cimmerian   4307375  234786  0x5E   79   1-10 barbarian f67780-67781, 10-13 barbarian f14391-14392, 5-10 bear shaman f32899-32901
	///     Dance: Aquilonian  4307373  185063  0x5F   67   1-5 priest of Mitra f16056-16057
	///     Dance: Stygian     4307374  234788  0x60  139   multiclass unarmed-punches f5787-5788
	///     Dance: Khitan      4307372  234787  0x61  171   multiclass level21-80_a f39249-39251 (another player, relayed)
	///     </code>
	///     [V0: the activation word is the enter animation's length and can vary by character: a relayed Cimmerian dance
	///     in a NecroL80 capture carries 131 rather than 79. The per-race value here is the one the recorded characters
	///     carry; what selects the other is not decoded.]
	/// </remarks>
	public static class DanceStances
	{
		private static readonly ImmutableDictionary<uint, DanceStance> BySpell = new Dictionary<uint, DanceStance>
		{
			[4307372] = new(234787, 0x61, 171), // Dance: Khitan
			[4307373] = new(185063, 0x5F, 67), // Dance: Aquilonian
			[4307374] = new(234788, 0x60, 139), // Dance: Stygian
			[4307375] = new(234786, 0x5E, 79) // Dance: Cimmerian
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
