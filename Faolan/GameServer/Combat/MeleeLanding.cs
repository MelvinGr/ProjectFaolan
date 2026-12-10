using Faolan.Core.Network.Codecs.Combat;

namespace Faolan.GameServer.Combat
{
	/// <summary>
	///     What a player's melee swing did: whether it landed, and which of the defender's guard arcs it struck.
	/// </summary>
	/// <param name="Landed">False for an air swing or one the reach gate refused; nothing rides on it.</param>
	/// <param name="Arc">
	///     The defender's arc the swing met (<see cref="CombatShieldRose.ArcOf" />), or null when the target has no
	///     shield rose at all (a breakable world object).
	/// </param>
	public readonly record struct MeleeLanding(bool Landed, ShieldArc? Arc)
	{
		/// <summary>A swing that hit nothing.</summary>
		public static MeleeLanding Refused => new(false, null);
	}
}
