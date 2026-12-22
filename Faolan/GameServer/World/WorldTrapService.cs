using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Extensions;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Network.Constants;
using Faolan.Core.Progression;
using Faolan.GameServer.Scripting;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     Springs the traps of <see cref="WorldTrapCatalog" /> on the players who sprint into them: the trap's hit, which
	///     kills, and its flash.
	/// </summary>
	/// <remarks>
	///     <see cref="EnvironmentService" /> hands it every accepted move, on the player's zone loop. The hit takes the
	///     player's health to zero and the death tick does the rest (the death pose, the release screen, the death
	///     penalty), as for any other death. A trap rearms as its flash ends, separately in each instance of its map.
	/// </remarks>
	public sealed class WorldTrapService(WorldSimulation sim, ILogger logger)
	{
		/// <summary>The hit's damage: the victim's whole health pool, this many times over.</summary>
		internal const uint DamageFactor = 5;

		/// <summary>The magnitude word both captured Decapitation hits carry.</summary>
		internal const uint Magnitude = 33;

		/// <summary>The death-reason word both captured Decapitation hits carry.</summary>
		internal const uint DeathReason = 10;

		// The traps whose flash is playing, by instance: one is not sprung again until its flash ends.
		private readonly ConcurrentDictionary<(Zone Zone, uint WorldObjectId), byte> _firing = new();

		/// <summary>Springs any trap the player has sprinted into at <paramref name="position" />.</summary>
		public async Task OnPlayerMoved(INetworkClient client, WorldEntity player, Vector3 position)
		{
			if (!client.Session.IsSprinting || player.InScene || player.Vitals is not { IsDead: false } vitals)
				return;

			foreach (var trap in WorldTrapCatalog.At(player.MapId, position))
			{
				var zone = sim.World.ZoneForEntity(player);
				if (zone.WorldObjects.FirstOrDefault(o => o.Row.Id == trap.WorldObjectId) is not { } obj)
				{
					logger.LogWarning("Trap: '{Trap}' names world object {Object}, which is not in {Player}'s zone.", trap.Name, trap.WorldObjectId, player.Name);
					continue;
				}

				if (player.GodMode)
				{
					logger.LogInformation("Trap: {Player} sprinted into '{Trap}' - .godmode, so it does not fire.", player.Name, trap.Name);
					continue;
				}

				if (!_firing.TryAdd((zone, trap.WorldObjectId), 0))
					continue; // its flash from the last time is still playing

				var pool = vitals.MaxHealth;
				vitals.Health = 0;
				await ToPlayerAndViewers(client, player, zone, BuildHit(player.Handle, pool, trap.SpellId));

				var typeTag = WorldObjectColumns.TypeTagForClass(obj.SubOpcode);
				await ToObjectViewers(zone, obj.Position, QuestGoalSceneService.BuildObjectEffect(typeTag, obj.Handle, trap.EffectId, trap.Attractor));
				Task.RunAfter(TimeSpan.FromSeconds(trap.EffectSeconds), () => WorldSimulation.RunInZone(zone, async () =>
				{
					_firing.TryRemove((zone, trap.WorldObjectId), out _);
					await ToObjectViewers(zone, obj.Position, QuestGoalSceneService.BuildObjectEffectStop(typeTag, obj.Handle));
				}), logger);

				logger.LogInformation("Trap: {Player} sprinted into '{Trap}' on map {Map} and was killed by spell {Spell}.", player.Name, trap.Name, player.MapId, trap.SpellId);
				return; // one death is enough
			}
		}

		/// <summary>
		///     A trap's hit on <paramref name="victim" />, in retail's frame order: the damage (the whole pool five times
		///     over, death reason 10), with the victim as its own caster, then the cast on them.
		/// </summary>
		internal static byte[][] BuildHit(uint victim, uint healthPool, uint spellId)
		{
			var hit = new StatDamageIIR(victim, 0x00, 0, StatDamages.HealthStatId, 2, -(int)(healthPool * DamageFactor), 0, EntityClass.Character, victim, 1, spellId,
				Magnitude, DeathReason: DeathReason);
			return
			[
				StatDamageCodec.Build(hit),
				GameActionListCodec.Build(victim, CastNanoActions.Cast(spellId), true)
			];
		}

		// The player's own client, and every other one that knows them.
		private static async Task ToPlayerAndViewers(INetworkClient client, WorldEntity player, Zone zone, byte[][] records)
		{
			foreach (var viewer in zone.PlayersInRange(player.Position, WorldSimulation.PlayerInterestRange))
			{
				if (viewer.Client is not { } other || !other.Session.WorldEntered || (other != client && !viewer.Knowledge.Known.Contains(player.Handle)))
					continue;

				foreach (var record in records)
					await WorldIir.Send(other, record);
			}
		}

		// A world object's change, to every entered player near it - the object's state is the world's.
		private static async Task ToObjectViewers(Zone zone, Vector3 position, byte[] record)
		{
			foreach (var viewer in zone.PlayersInRange(position, WorldSimulation.PlayerInterestRange))
			{
				if (viewer.Client?.Session.WorldEntered == true)
					await WorldIir.Send(viewer.Client, record);
			}
		}
	}
}
