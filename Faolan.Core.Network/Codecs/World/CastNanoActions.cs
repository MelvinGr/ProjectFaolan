namespace Faolan.Core.Network.Codecs.World
{
	/// <summary>
	///     The GameAction that casts a spell on its frame entity: <c>e_Type_GC_GameAction_CastNano</c> (53051), whose key
	///     list is the spell id (key 39) alone. A value factory for <see cref="GameActionListCodec" />.
	/// </summary>
	/// <remarks>
	///     A scripted death sends it in the template-loaded form, instance 0 and seed 9, framed on the entity the spell
	///     lands on: the slave's and the player's Decapitation (3976932) in a Halloween capture, frames 56222 and 56734.
	/// </remarks>
	public static class CastNanoActions
	{
		/// <summary>e_Type_GC_GameAction_CastNano (53051).</summary>
		public const uint TypeId = 0xCF3B;

		/// <summary>The template-loaded action that casts <paramref name="spellId" />.</summary>
		public static GameActionData Cast(uint spellId)
		{
			return new GameActionData(TypeId, 0, 0, [spellId], GameActionDataCodec.CapturedSeed0x2f5);
		}
	}
}
