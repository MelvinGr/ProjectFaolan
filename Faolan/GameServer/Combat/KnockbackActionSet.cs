namespace Faolan.GameServer.Combat
{
	/// <summary>
	///     The animations one skeleton plays when knocked back (<see cref="NpcBodies.KnockbackActions" />): the stagger
	///     action, its tail lead and optional activation, then the recovery action and its activation, and how long the body
	///     is down: the time from the knockback until it may move or attack again.
	/// </summary>
	public sealed record KnockbackActionSet(uint StaggerAction, uint StaggerLead, uint? StaggerActivation, uint RecoverAction, uint RecoverActivation, double DownSeconds);
}
