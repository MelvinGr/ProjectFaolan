namespace Faolan.Core.Enums
{
	/// <summary>
	///     A character's standing under the PvP criminal system, as <c>CrimeIIR</c> states it. The client announces each
	///     with the message of the same name (<c>YouGainInnocent</c>, <c>YouGainFreePrey</c>, <c>YouGainCriminal</c>,
	///     <c>YouGainMurderer</c>).
	/// </summary>
	public enum CrimeState : uint
	{
		Innocent = 0,

		/// <summary>Too low level for the playfield: whoever attacks the character earns no murder points.</summary>
		FreePrey = 1,
		Criminal = 2,
		Murderer = 3
	}
}
