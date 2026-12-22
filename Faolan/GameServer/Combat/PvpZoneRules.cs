using System.Collections.Concurrent;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Enums;
using Faolan.Core.Rdb.Assets;
using Faolan.GameServer.World;

namespace Faolan.GameServer.Combat
{
	/// <summary>
	///     Where open-world PvP is allowed. On a PvP realm a player may fight another player anywhere except on a
	///     playfield whose PvP ruleset is the no-PvP one, and never a player still under Shield of the Risen; on any other
	///     realm only opponents of one started minigame match may (<see cref="CombatService" /> asks that half of the CS
	///     tier).
	/// </summary>
	/// <remarks>
	///     <para>
	///         The playfield's ruleset is the word <c>Map.PlayfieldFieldC</c>, the one <c>PlayfieldFIIR</c> sends and the
	///         client looks up in its ruleset table (RDB 1000510). Retail sends 7 (<see cref="PlayfieldPvpTable.NoPvpRuleset" />,
	///         every column zero) on the starting areas and the towns, 0 on open ground such as White Sands, the Tortage
	///         Underhalls (day) and Acheronian Ruins, and 6 on the siege playfields. The word comes from the client's
	///         playfield table (<c>rdb-playfield-pvp</c>), and every captured world entry agrees with it. Nobody can
	///         attack out of a no-PvP playfield at someone outside it.
	///     </para>
	///     <para>
	///         There is no safe radius around a respawn pad. The protection after a respawn is Shield of the Risen, which
	///         retail applies at the respawn and ends <see cref="BuffService.ShieldGraceSeconds" /> later or on the
	///         player's first attack: after the Bear Shaman's White Sands PvP death the player stood 6 to 21 m from the pad
	///         and the shield ended 22.2 s after the respawn, on the timer. The client's tweak table has no pad radius
	///         either. The attacker's own shield is no bar, because attacking breaks it.
	///     </para>
	/// </remarks>
	public sealed class PvpZoneRules(RealmType realmType, IDatabaseRepository database)
	{
		// Per map: whether its ruleset forbids PvP. Static game data, loaded once per map.
		private readonly ConcurrentDictionary<uint, Task<bool>> _noPvpMaps = new();

		/// <summary>Whether this realm allows PvP outside a minigame at all.</summary>
		public bool OpenWorld => realmType is RealmType.PvP or RealmType.PvP2 or RealmType.PvPByFaction;

		/// <summary>
		///     Whether <paramref name="attacker" /> may fight <paramref name="victim" /> in the open world: the realm allows
		///     it, neither stands on a no-PvP playfield, and the victim is not under Shield of the Risen.
		/// </summary>
		public async ValueTask<bool> AllowsOpenWorldFight(WorldEntity attacker, WorldEntity victim)
		{
			return OpenWorld && !await OnNoPvpPlayfield(attacker) && !await OnNoPvpPlayfield(victim) && !IsShielded(victim);
		}

		/// <summary>Whether <paramref name="entity" /> stands on a playfield whose ruleset forbids PvP.</summary>
		public async ValueTask<bool> OnNoPvpPlayfield(WorldEntity entity)
		{
			return await _noPvpMaps.GetOrAdd(entity.MapId, Load);
		}

		/// <summary>Whether a playfield sending <paramref name="rulesetWord" /> in its <c>PlayfieldFIIR</c> forbids PvP.</summary>
		public static bool IsNoPvpRuleset(uint rulesetWord)
		{
			return rulesetWord == PlayfieldPvpTable.NoPvpRuleset;
		}

		/// <summary>Whether <paramref name="entity" /> carries either Shield of the Risen.</summary>
		public static bool IsShielded(WorldEntity entity)
		{
			return entity.ActiveBuffs.Keys.Any(BuffService.IsShieldOfTheRisen);
		}

		private async Task<bool> Load(uint mapId)
		{
			// An unknown map is treated as no-PvP: with no row there is no ruleset to read.
			var map = await database.GetMap(mapId);
			return map == null || IsNoPvpRuleset(map.PlayfieldFieldC);
		}
	}
}
