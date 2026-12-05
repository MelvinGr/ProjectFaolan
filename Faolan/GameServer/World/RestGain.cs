namespace Faolan.GameServer.World
{
	/// <summary>
	///     What one rest tick adds to each vital, in the player-facing units <see cref="Combat.EntityVitals" /> holds.
	/// </summary>
	public readonly record struct RestGain(uint Health, uint Stamina, uint Mana);
}
