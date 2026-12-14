using System;
using System.Threading.Tasks;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.Core.Network.Constants;
using Faolan.GameServer.Combat;
using Faolan.GameServer.Wire;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     Getting on and off a mount.
	/// </summary>
	/// <remarks>
	///     Three paths reach it - the summon or dismount channel the client asks for, the re-seat on world entry into a
	///     mount-allowed map, and the involuntary dismount the world tick forces on a hit that throws the rider, a
	///     death or a no-mount area - and all three send the same two things: the Ride buff and the <c>Mount</c> and
	///     <c>MountSpeed</c> stat pair. Writing the seating out per path is what produces a horse that renders for its
	///     rider and for nobody else, because only one of them carries the viewer broadcast.
	/// </remarks>
	public sealed class MountService
	{
		private readonly WorldBroadcaster _broadcaster;
		private readonly BuffService _buffs;
		private readonly ICatalogRepository _catalog;
		private readonly ICharacterRepository _characters;
		private readonly ILogger _logger;
		private readonly WorldSimulation _sim;

		public MountService(WorldSimulation sim, ICatalogRepository catalog, ICharacterRepository characters, BuffService buffs, WorldBroadcaster broadcaster, ILogger logger)
		{
			_sim = sim;
			_catalog = catalog;
			_characters = characters;
			_buffs = buffs;
			_broadcaster = broadcaster;
			_logger = logger;
		}

		/// <summary>
		///     Seats the player on <paramref name="mount" />: the Ride buff, the stat pair, and the live entity's mount
		///     state. <paramref name="broadcastToViewers" /> pushes the same stats to onlookers - the horse renders from
		///     them, so a viewer who never gets them sees an unmounted player running at mount speed.
		/// </summary>
		/// <param name="afterRideBuff">
		///     Sent between the Ride buff and the stat pair: the summon's command reply, which retail puts exactly there
		///     (mount capture frame 520: ride buff, behaviour reply, StatUpd).
		/// </param>
		public async Task Seat(INetworkClient client, Mount mount, bool broadcastToViewers, Func<Task>? afterRideBuff = null)
		{
			var self = client.Session.Character.Id;
			var rideBuff = await RideBuffOf(mount.Id);
			await _buffs.SendMagicBuffIir(client, self, self, rideBuff, MountCatalog.RideBuffPayload(rideBuff >> 8, BuffService.CasterLevel(client)));
			if (afterRideBuff != null)
				await afterRideBuff();

			var stats = new CharacterStatBlock
			{
				[CharacterStatId.Mount] = mount.CreatureId,
				[CharacterStatId.MountSpeed] = MountCatalog.MountSpeed
			};
			await GameWire.SendStatUpdate(client, stats, self);
			if (broadcastToViewers)
				await _broadcaster.BroadcastStatsToViewers(client, stats);

			var entity = _sim.PlayerWorldEntity(client);
			entity?.IsMounted = true;
			entity?.MountRideStat = mount.CreatureId; // so a viewer arriving later can be told
			entity?.MountRideBuff = rideBuff;
			entity?.MountDamageTaken = 0; // a fresh mount soaks its own beating before it throws you
		}

		/// <summary>
		///     Seats the player and persists the mount, so it survives a relog or a trip through a no-mount area.
		/// </summary>
		public async Task SeatAndPersist(INetworkClient client, Mount mount, Func<Task>? afterRideBuff = null)
		{
			await Seat(client, mount, true, afterRideBuff);
			client.Session.Character.MountId = mount.Id;
			await _characters.SaveCharacterMount(client.Session.Character.Id, mount.Id);
		}

		/// <summary>
		///     Takes the player off their mount and clears the persisted one, so world entry does not re-seat a mount
		///     they no longer have. A no-op when they are not mounted.
		/// </summary>
		/// <remarks>
		///     The voluntary dismount key press, a hit that throws the rider, and the respawn after a death all reach
		///     it.
		/// </remarks>
		public async Task Dismount(INetworkClient client)
		{
			var character = client.Session.Character;
			var entity = _sim.PlayerWorldEntity(client);
			if (entity?.IsMounted != true && character?.MountId == null)
				return;

			var self = character.Id;
			var rideBuff = entity is { MountRideBuff: > 0 }
				? entity.MountRideBuff
				: character.MountId is { } mountId
					? await RideBuffOf(mountId)
					: 0;
			// The ride buff's end twin: the 26-byte record with an empty payload (mount capture frame 1449), which also
			// takes the buff out of the live registry. Sending the end id through ApplySpell instead builds a full apply
			// record for it, which the client does not read as the end of the ride.
			if (rideBuff != 0)
				await _buffs.SendBuffRemoval(client, self, self, rideBuff);
			var stats = new CharacterStatBlock
			{
				[CharacterStatId.Mount] = 0
			};
			await GameWire.SendStatUpdate(client, stats, self);
			await _broadcaster.BroadcastStatsToViewers(client, stats);

			entity?.IsMounted = false;
			entity?.MountRideStat = 0;
			entity?.MountRideBuff = 0;
			entity?.MountDamageTaken = 0;

			character.MountId = null;
			await _characters.SaveCharacterMount(self, null);
		}

		/// <summary>
		///     Re-seats the character's persisted mount on world entry, if the destination map allows mounts. Silent
		///     when they have none, when the map forbids it, or when the row is missing.
		/// </summary>
		public async Task<bool> RestoreOnWorldEntry(INetworkClient client, uint mountId, Map? map, uint mountAllowedFlag)
		{
			if (((map?.PlayfieldFlags ?? 0) & mountAllowedFlag) == 0)
				return false;

			var mount = await _catalog.GetMount(mountId);
			if (mount == null)
				return false;

			// Entry-time seating does not broadcast: the player is the only one in the burst, and every viewer who
			// later streams them in is told from WorldEntity.MountRideStat, which Seat stamps.
			await Seat(client, mount, false);
			_logger.LogInformation("Restored mount {Mount} for {Name} on map {Map}.", mount.Spell.Name, client.Session.Character.Name, client.Session.Character.MapId);
			return true;
		}

		/// <summary>The mount's own "Mounted" buff as a wire id (base &lt;&lt; 8): the one its summon spell names.</summary>
		private async Task<uint> RideBuffOf(uint mountId)
		{
			var rideBuff = await _catalog.GetMountRideBuff(mountId) ??
				throw new InvalidOperationException($"Mount {mountId}: its summon spell names no ride buff (no CastNano effect on the spell row).");
			return rideBuff << 8;
		}
	}
}
