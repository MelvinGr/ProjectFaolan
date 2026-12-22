namespace Faolan.Core.Enums
{
	/// <summary>
	///     Which of a character's two swappable weapon loadouts is currently drawn.
	/// </summary>
	/// <remarks>
	///     A character equips two weapon sets and toggles between them; each set is just a main plus off hand and can
	///     hold any weapons - the two sets are not inherently melee-versus-ranged (a warrior can run 1h+shield in one
	///     and a 2h in the other). Set 2 is commonly a ranged weapon (bow/crossbow plus ammo), which is why its slots
	///     are labelled RangedWeapon/Ammo, but that is the common case, not the meaning. Only the active set's weapon
	///     stats apply and only its weapons render as drawn.
	///     <para />
	///     Retail swaps by trading the sets' cells, not by flipping a flag: after a Switch Weapons press the items
	///     in 6/8 and 20/21 have changed places, so the drawn set is always the one in 6/8 and the server only ever
	///     uses <see cref="Primary" /> (EquipmentService.PersistWeaponSetSwap).
	/// </remarks>
	public enum WeaponSet
	{
		Primary = 0, // main_hand_left (slot 6) + off_hand_left (slot 8)
		Secondary = 1 // main_hand_right (slot 20) + off_hand_right (slot 21) - often, but not necessarily, ranged
	}
}
