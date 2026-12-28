using System;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network;
using Faolan.GameServer.Combat;
using Faolan.GameServer.Quest;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     Breaking a destructible world object: the Pict Huts of the Acheronian Ruins, the Mausoleum wall, the
	///     weak gates. The object is a <see cref="LiveWorldObject" /> whose geometry has a harvested
	///     <see cref="DestructibleType" />; what it looks like while it is hit, when it breaks and when it stands again is
	///     that type's visual steps, played as retail sent them.
	/// </summary>
	/// <remarks>
	///     Retail's order, to everyone watching the object (18-20 barbarian, ten hut swings; 10-13 barbarian, another
	///     player's hut seen from outside):
	///     <code>
	///     every landed hit   the swing's ack names the object (class c879) and the damage; no DamageResult
	///                        StatIIR HealthCurrent (the object's new health)
	///     the first hit      ... then LockedToChanged(object -> the player) and the Hit steps (fr75678/75683)
	///     health reaches 0   StatIIR HealthCurrent 0, LockedToChanged(object -> nobody), the DestroyObject goal,
	///                        then the Break steps (fr75712-75716)
	///     RespawnSeconds on  the Restore steps, then StatIIR HealthCurrent at full (fr77920)
	///     </code>
	///     A shot states its hit the same way. A spell states it in a <c>StatDamageIIR</c> on the object in place of the
	///     health [V3: EyesOfSetTests.ABrokenEyesRecords_GoOutAsRetailSentThem].
	///     No <c>StatDamageIIR</c> reaches the watchers of a melee hit: the one capture of another player's swings on a
	///     hut (10-13 fr6877/6879, 7204/7208) carries none. A broken object refuses further swings, and a kind with no
	///     captured restore stays broken until its zone reloads (<see cref="DestructibleType" />). A locked object
	///     belongs to the player who locked it until it breaks.
	/// </remarks>
	public sealed class DestructibleService
	{
		/// <summary>
		///     How far from an object's origin a swing still reaches it. Provisional: room for the object's footprint
		///     on top of a swing's reach (<see cref="CombatTargeting.SwingReach" />), since a hut's origin is its centre
		///     and the player stands at its wall. Not measured against the captured hut swings. Open work tracked in #59.
		/// </summary>
		public const float Reach = 12f;

		/// <summary>
		///     A swing's damage on the scale a destructible's health is on. The combat model works in display units
		///     (an NPC's health is its wire <c>Life</c> / 100, and melee damage is sized to it), while an object's health
		///     is its spawn trailer's wire words - 10000 for a Pict Hut, 18500 for the Mausoleum wall - and retail's ack
		///     states the hit on that scale too (6721 on a hut, 18-20 barbarian). So the damage is scaled up by the
		///     health stat's own display scale, not left to chip a wire-sized pool a hundredth at a time.
		/// </summary>
		public static uint WireDamage(uint displayDamage)
		{
			return displayDamage * CharacterStatId.HealthMax.GetScale();
		}

		private readonly ILogger _logger;
		private readonly WorldObjectService _objects;
		private readonly QuestProgressionService _quests;
		private readonly WorldSimulation _sim;

		public DestructibleService(WorldSimulation sim, WorldObjectService objects, QuestProgressionService quests, ILogger logger)
		{
			_sim = sim;
			_objects = objects;
			_quests = quests;
			_logger = logger;
		}

		/// <summary>
		///     The breakable object <paramref name="handle" /> names in the player's zone, or null when the handle is not
		///     one - an NPC or a plain world object. A broken one still resolves, so its swing is refused rather than read as a swing at an NPC.
		/// </summary>
		public LiveWorldObject? Resolve(INetworkClient client, uint handle)
		{
			var player = _sim.PlayerWorldEntity(client);
			if (player == null || !_sim.World.ZoneForEntity(player).TryGetWorldObject(handle, out var obj))
				return null;

			return obj.Breakable != null ? obj : null;
		}

		/// <summary>
		///     Whether the player's swing can land on <paramref name="obj" />: within <see cref="Reach" />, not broken, and
		///     not locked to someone else.
		/// </summary>
		/// <param name="farReach">
		///     How far a shot or a spell carries, over the ground: the Eyes of Set hang 21.5 units up and were broken from
		///     12.7 to 16.2 units away on the floor, with bows that reach 20. Null for a swing.
		/// </param>
		public bool CanHit(INetworkClient client, LiveWorldObject obj, float? farReach = null)
		{
			var player = _sim.PlayerWorldEntity(client);
			var characterId = client.Session.Character?.Id ?? 0;
			if (player == null || obj.IsBroken || obj.LockedTo is { } owner && owner != characterId)
				return false;

			var distance = farReach == null ? Vector3.Distance(player.Position, obj.Position) : WorldState.HorizontalDistance(player.Position, obj.Position);
			var reach = farReach ?? Reach;
			if (distance <= reach)
				return true;

			_logger.LogInformation("Destructible: {Player}'s attack on '{Object}' 0x{Handle:X8} misses - {Distance:F1}u away, reach is {Reach}u.",
				client.Session.Character?.Name, obj.Row.Name, obj.Handle, distance, reach);
			return false;
		}

		/// <summary>
		///     One landed swing of <paramref name="damage" /> on <paramref name="obj" />, after its ack has gone out: states
		///     the new health, locks the object on the first hit, breaks it when its health runs out, and credits the
		///     player's destroy goal - in retail's order (see the class remarks).
		/// </summary>
		/// <param name="spell">The record a spell's hit is stated by, in place of the object's new health.</param>
		public async Task Hit(INetworkClient client, LiveWorldObject obj, uint damage, byte[]? spell = null)
		{
			var player = _sim.PlayerWorldEntity(client);
			var characterId = client.Session.Character?.Id ?? 0;
			if (player == null || characterId == 0)
				return;

			var zone = _sim.World.ZoneForEntity(player);
			var health = obj.Health ?? obj.MaxHealth ?? 0;
			obj.Health = health > damage ? health - damage : 0;
			if (spell != null)
				await WorldObjectService.BroadcastToViewers(zone, obj, spell);
			else
				await _objects.BroadcastNodeHealth(client, obj, obj.Health.Value);
			_logger.LogDebug("Destructible: {Player} hit '{Object}' 0x{Handle:X8} for {Damage}; {Health}/{Max} left.", client.Session.Character?.Name, obj.Row.Name,
				obj.Handle, damage, obj.Health, obj.MaxHealth);

			if (obj.LockedTo == null)
			{
				obj.LockedTo = characterId;
				var told = await WorldObjectService.BroadcastDestructibleLock(zone, obj, characterId);
				_logger.LogDebug("Destructible: '{Object}' 0x{Handle:X8} locked to {Player}; told {Viewers} viewer(s).", obj.Row.Name, obj.Handle,
					client.Session.Character?.Name, told);
				await WorldObjectService.PlayDestructiblePhase(zone, obj, DestructiblePhase.Hit);
			}

			if (obj.Health > 0)
				return;

			obj.IsBroken = true;
			await WorldObjectService.BroadcastDestructibleLock(zone, obj, 0);
			obj.LockedTo = null;
			if (obj.Row.DisplayId is { } displayId)
				await _quests.AdvanceDestroyGoals(client, displayId);
			await WorldObjectService.PlayDestructiblePhase(zone, obj, DestructiblePhase.Break);

			if (obj.Breakable?.RespawnSeconds is { } seconds)
			{
				zone.ScheduleDestructibleRestore(obj, seconds);
				_logger.LogInformation("Destructible: {Player} broke '{Object}' 0x{Handle:X8}; it stands again in {Seconds:F1}s.", client.Session.Character?.Name,
					obj.Row.Name, obj.Handle, seconds);
			}
			else
			{
				_logger.LogInformation("Destructible: {Player} broke '{Object}' 0x{Handle:X8}; its kind was never captured standing again, so it stays down.",
					client.Session.Character?.Name, obj.Row.Name, obj.Handle);
			}
		}
	}
}
