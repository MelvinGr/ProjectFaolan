namespace Faolan.GameServer.World
{
	/// <summary>An effect an encounter has put on someone (<see cref="EncounterService" />), and how long it still runs.</summary>
	public sealed class EncounterEffect(uint on, uint caster, uint spell)
	{
		public uint On { get; } = on;

		public uint Caster { get; } = caster;

		public uint Spell { get; } = spell;

		public double Seconds { get; set; }
	}
}
