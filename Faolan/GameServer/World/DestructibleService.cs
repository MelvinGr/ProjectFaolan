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
	///     Breaking a destructible world object with melee: the Pict Huts of the Acheronian Ruins, the Mausoleum wall, the
	///     weak gates. The object is a <see cref="LiveWorldObject" /> whose geometry has a harvested
	///     <see cref="DestructibleType" />; what it looks like while it is hit, when it breaks and when it stands again is
	///     that type's visual steps, played as retail sent them.
	/// </summary>
	/// <remarks>
	///     Retail's order, an 18-20 barbarian capture's ten hut swings:
	///     <code>
	///     first landed hit   LockedToChanged(object -> the player) + the Hit steps
	///     every hit          the swing's ack names the object (class c879) and the damage; no DamageResult
	///     health reaches 0   LockedToChanged(object -> nobody) + the Break steps + the DestroyObject goal ticks
	///     ~60 s later        the Restore steps (the kind's harvested RespawnSeconds)
	///     </code>
	///     The other players watching see each hit as a <c>StatDamageIIR</c> on the object.
	///     A broken object refuses further swings until it is restored, and a locked one belongs to the player who
	///     locked it.
	/// </remarks>
	public sealed class DestructibleService
	{
		/// <summary>
		///     How far from an object's origin a swing still reaches it. Provisional: the swing's own reach
		///     (<see cref="CombatTargeting.SwingReach" />) plus room for the object's footprint, since a hut's origin is
		///     its centre and the player stands at its wall. Open work tracked in Gitea (destructible reach).
		/// </summary>
		public const float Reach = CombatTargeting.SwingReach + 4f;

		/// <summary>
		///     How long a broken object whose kind was never seen restored stays down: the Pict Hut's measured 60.2 s
		///     median. Only the hut was captured standing again; the Mausoleum wall, the weak gates and the cocoons were
		///     left behind broken, and leaving them down until a restart would lock every later player out of the goal.
		/// </summary>
		public const float FallbackRespawnSeconds = 60.2f;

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
		public bool CanHit(INetworkClient client, LiveWorldObject obj)
		{
			var player = _sim.PlayerWorldEntity(client);
			var characterId = client.Session.Character?.Id ?? 0;
			if (player == null || obj.IsBroken)
				return false;

			// A lock outlives nobody: the holder who walked off, logged out or died no longer keeps the object, and it
			// takes back its full health for whoever hits it next.
			var zone = _sim.World.ZoneForEntity(player);
			if (obj.LockedTo is { } owner && owner != characterId)
			{
				if (zone.PlayersInRange(obj.Position, Reach).Any(p => p.Client?.Session.Character?.Id == owner))
					return false;

				obj.LockedTo = null;
				obj.Health = obj.MaxHealth;
			}

			var distance = Vector3.Distance(player.Position, obj.Position);
			if (distance <= Reach)
				return true;

			_logger.LogInformation("Destructible: {Player}'s swing at '{Object}' 0x{Handle:X8} misses - {Distance:F1}u away, reach is {Reach}u.",
				client.Session.Character?.Name, obj.Row.Name, obj.Handle, distance, Reach);
			return false;
		}

		/// <summary>
		///     One landed swing of <paramref name="damage" /> on <paramref name="obj" />, after its ack has gone out: locks
		///     it on the first hit, breaks it when its health runs out, and credits the player's destroy goal.
		/// </summary>
		public async Task Hit(INetworkClient client, LiveWorldObject obj, uint damage, DamageSchool school)
		{
			var player = _sim.PlayerWorldEntity(client);
			var characterId = client.Session.Character?.Id ?? 0;
			if (player == null || characterId == 0)
				return;

			var zone = _sim.World.ZoneForEntity(player);
			if (obj.LockedTo == null)
			{
				obj.LockedTo = characterId;
				var told = await _objects.BroadcastDestructibleLock(zone, obj, characterId);
				_logger.LogDebug("Destructible: '{Object}' 0x{Handle:X8} locked to {Player}; told {Viewers} viewer(s).", obj.Row.Name, obj.Handle,
					client.Session.Character?.Name, told);
				await _objects.PlayDestructiblePhase(zone, obj, DestructiblePhase.Hit);
			}

			await _objects.BroadcastDestructibleDamage(zone, obj, characterId, damage, school);

			var health = obj.Health ?? obj.MaxHealth ?? 0;
			obj.Health = health > damage ? health - damage : 0;
			// The health bar: retail sends a melee attacker nothing past the ack, but the object's HealthCurrent stat is
			// what the client reads the bar from (the harvest nodes' shape), so without it the bar stays full.
			await _objects.BroadcastNodeHealth(client, obj, obj.Health.Value);
			_logger.LogDebug("Destructible: {Player} hit '{Object}' 0x{Handle:X8} for {Damage}; {Health}/{Max} left.", client.Session.Character?.Name, obj.Row.Name,
				obj.Handle, damage, obj.Health, obj.MaxHealth);
			if (obj.Health > 0)
				return;

			obj.IsBroken = true;
			await _objects.BroadcastDestructibleLock(zone, obj, 0);
			obj.LockedTo = null;
			await _objects.PlayDestructiblePhase(zone, obj, DestructiblePhase.Break);
			var seconds = obj.Breakable?.RespawnSeconds ?? FallbackRespawnSeconds;
			zone.ScheduleDestructibleRestore(obj, seconds);

			_logger.LogInformation("Destructible: {Player} broke '{Object}' 0x{Handle:X8}; it stands again in {Seconds:F1}s.", client.Session.Character?.Name, obj.Row.Name,
				obj.Handle, seconds);

			if (obj.Row.DisplayId is { } displayId)
				await _quests.AdvanceDestroyGoals(client, displayId);
		}
	}
}
