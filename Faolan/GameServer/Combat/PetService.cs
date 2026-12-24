using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core;
using Faolan.Core.Constants;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Enums;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.Core.Network.Protocol;
using Faolan.GameServer.Wire;
using Faolan.GameServer.World;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.Combat
{
	/// <summary>
	///     A player's summoned pet: summon, the timed variant's extend-or-summon, and dismissal
	///     (docs/subsystems/summon-pet-decode.md).
	/// </summary>
	/// <remarks>
	///     All three are wire and world-model work over the broadcaster and the simulation. They are reached through
	///     <see cref="ISpellEffectOutbound" /> for the cast path and through the QueuePetCommand handler for the pet
	///     bar.
	/// </remarks>
	public sealed class PetService
	{
		// The types a world boss's summoning puts in the world, which no summon spell may resolve to.
		private static readonly uint[] WorldBossEventTypes = WorldBossEvents.TemplateIds.ToArray();

		private readonly WorldBroadcaster _broadcaster;
		private readonly CarriedPetHold _carried = new CarriedPetHold();
		private readonly NpcBroadcaster _npcs;
		private readonly INpcRepository _database;
		private readonly ILogger _logger;
		private readonly WorldSimulation _simulation;
		private readonly ICharacterStatRepository _stats;

		public PetService(INpcRepository database, ICharacterStatRepository stats, WorldSimulation simulation, NpcBroadcaster npcs, WorldBroadcaster broadcaster, ILogger logger)
		{
			_database = database;
			_stats = stats;
			_simulation = simulation;
			_npcs = npcs;
			_broadcaster = broadcaster;
			_logger = logger;
		}

		/// <summary>
		///     Whether the player has the pet points for one more pet costing <paramref name="cost" /> (see
		///     <see cref="PetPointBudget" />). A free pet, a player not yet in the world, and a player whose feats state no
		///     <c>PetPoints</c> cap always pass; the last is logged as a warning, since its cap has a source not held.
		/// </summary>
		public async Task<bool> HasPetPointsFor(INetworkClient client, uint cost)
		{
			if (cost == 0 || _simulation.PlayerWorldEntity(client) is not { } owner)
				return true;

			var inUse = PetPointBudget.InUse(_simulation.World.ZoneForEntity(owner).Entities, owner.Handle);
			var character = client.Session.Character;
			var cap = PetPointBudget.CapFrom(await CharacterStatBonuses.For(_stats, character));
			if (cap == null)
			{
				_logger.LogWarning("Summon not capped for {Player} ({Class}): the pet costs {Cost} point(s), {InUse} already out, and no feat states the "
				                   + "{Class}'s PetPoints cap. See PetPointBudget.", character.Name, character.Class, cost, inUse, character.Class);
				return true;
			}

			var fits = PetPointBudget.Fits(inUse, cost, cap);
			if (!fits)
				_logger.LogInformation("Summon refused for {Player}: {InUse} of {Cap} pet point(s) out, and the pet costs {Cost}.", client.Session.Character.Name, inUse, cap, cost);

			return fits;
		}

		/// <summary>
		///     The pet's stat update retail sends right after its owner-assign: its current vitals with its own point
		///     cost among them, in stat-id order (<c>HealthCurrent</c> 0x1B, <c>PetPoints</c> 0x1C8,
		///     <c>StaminaCurrent</c> 0x1F8, <c>ManaCurrent</c> 0x1FA).
		/// </summary>
		/// <remarks>
		///     Retail sends it for every pet, a free one included at 0: 473 of the 477 owner-assigns of a necromancer's own
		///     pets in the shared corpus are followed by one, its <c>PetPoints</c> equal to the assign's <c>f2</c> every
		///     time. 328 of them also carry <c>Scale</c> (0x168), a per-spawn render scale this server does not model, so
		///     the four-stat form is the one sent.
		/// </remarks>
		internal static CharacterStatBlock PetStatBlock(uint health, uint stamina, uint mana, uint pointCost)
		{
			return new CharacterStatBlock()
				.Set(CharacterStatId.HealthCurrent, health)
				.SetRaw(CharacterStatId.PetPoints, pointCost)
				.Set(CharacterStatId.StaminaCurrent, stamina)
				.Set(CharacterStatId.ManaCurrent, mana);
		}

		/// <summary>
		///     The owner's world connection is closing: take its pets out of the zone, and on a zone change hold them so
		///     the re-entry can bring them along (<see cref="CarriedPetHold" />).
		/// </summary>
		/// <remarks>
		///     Called before the owner leaves the zone. A pet left behind would stand ownerless in a zone its owner is no
		///     longer in, so a logout removes the pets as well - it just does not hold them.
		/// </remarks>
		public async Task TakePetsOut(WorldEntity owner, bool zoneChange)
		{
			var zone = _simulation.World.ZoneForEntity(owner);
			var pets = zone.Entities.Where(e => e.OwnerHandle == owner.Handle && !e.IsPlayer).ToList();
			if (pets.Count == 0)
			{
				if (zoneChange)
					_carried.Carry(owner.Handle, [], DateTimeOffset.UtcNow);
				return;
			}

			var now = DateTimeOffset.UtcNow;
			if (zoneChange)
			{
				var held = new List<CarriedPet>();
				foreach (var pet in pets.Where(p => p is { IsDead: false, PetReleased: false } && p.Name is { Length: > 0 } && (p.DespawnAt == null || p.DespawnAt > now)))
					held.Add(new CarriedPet(pet.Name, pet.PetIsCombat, pet.PetPointCost, pet.DespawnAt - now));
				_carried.Carry(owner.Handle, held, now);
			}

			foreach (var pet in pets)
			{
				await _broadcaster.BroadcastEntityDespawn(pet);
				_simulation.World.Remove(pet);
			}

			_logger.LogInformation("{Owner} left the zone: {Count} pet(s) taken out{Carried}.", owner.Name, pets.Count, zoneChange
				? ", held for the far side of the zone change"
				: "");
		}

		/// <summary>
		///     Brings the pets held over a zone change back out on the far side: each one summoned again, as retail does
		///     it, under a new handle with a fresh owner-assign, a timed pet keeping what it had left.
		/// </summary>
		public async Task RestoreCarriedPets(INetworkClient client)
		{
			var carried = _carried.Consume(client.Session.Character.Id, DateTimeOffset.UtcNow);
			foreach (var held in carried)
			{
				var pet = await SummonPetForPlayer(client, held.Template, held.Combat, held.PointCost);
				if (pet == null)
				{
					_logger.LogWarning("Zone change: pet '{Pet}' could not be brought along for {Player}: no spawnable type by that name.", held.Template, client.Session.Character.Name);
					continue;
				}

				if (held.Remaining is { } remaining)
					pet.DespawnAt = DateTimeOffset.UtcNow + remaining;
			}

			if (carried.Count > 0)
				_logger.LogInformation("Zone change: brought {Count} pet(s) along for {Player}.", carried.Count, client.Session.Character.Name);
		}

		/// <summary>
		///     Spawns the creature, binds it as a real pet by emitting the PetIIR owner-assign - which is what makes the
		///     client show the pet bar and send QueuePetCommand 0x205b - makes it follow, and marks the owner
		///     (docs/subsystems/summon-pet-decode.md).
		/// </summary>
		/// <param name="combat">Picks the PetIIR kind triple: combat or social.</param>
		/// <returns>Null when no spawnable template matches.</returns>
		public async Task<WorldEntity?> SummonPetForPlayer(INetworkClient client, string petTemplate, bool combat, uint pointCost = 0)
		{
			// Spawn the pet from its creature type (StatCore, Equipment and Morphs columns), with no world placement.
			// Fall back to the placement path only for a world-placed creature, so a creature whose stat core has not
			// been lifted to the type can still be summoned as a follower.
			// Never a world boss or its heralds: `Mini-Pet: Black Dragon` shares the Tarantia world boss's name.
			var npcType = await _database.GetNpcByName(petTemplate, WorldBossEventTypes);
			var entity = npcType != null
				? await _npcs.SpawnPetForPlayer(client, npcType)
				: await _npcs.SpawnNpcForPlayer(client, petTemplate);
			if (entity == null)
				return null;

			var owner = client.Session.Character.Id;
			entity.OwnerHandle = owner;
			entity.PetIsCombat = combat;
			// A social pet costs nothing against the cap: its kind triple carries 0, whatever the spell row says.
			entity.PetPointCost = combat
				? pointCost
				: 0;
			await client.SendAsync(new Rpc(GameEndpoints.WorldSenderEndpoint, client.Endpoint(RpcInterfaces.GameInterfaceType), GameInterfaceMethods.DispatchPassBlob, b =>
				b.WriteArrayUInt32Length(PetCodec.Build(PetBindings.Assign(owner, entity.Handle, combat
					// The pet's own point cost rides here: `f2` is what the client's pet-point bar counts, and
					// `pointCost` is the summoning spell's `SummonPointCost`. A pet with no spell behind it summons
					// at 0, which is the value retail's own social pets carry.
					? PetBindings.CombatKind(pointCost)
					: PetBindings.SocialKind)))));

			if (entity.Vitals is { } vitals)
				await GameWire.SendStatUpdate(client, PetStatBlock(vitals.Health, vitals.Stamina, vitals.Mana, entity.PetPointCost), entity.Handle);

			_npcs.SetNpcFollow(client, entity.Handle, true);
			return entity;
		}

		/// <summary>
		///     Summons a pet that lives for <paramref name="duration" />, or extends the one already out. A killed one
		///     is only a corpse on its way out, so it does not stand in the way of a new pet.
		/// </summary>
		/// <remarks>
		///     Frozen Hatred's fatality pet is the shape this serves - its in-client tooltip reads "the Frozen Hatred
		///     pet appears and is under your control for 60 seconds. If you already have a Frozen Hatred pet, the
		///     duration of the pet will increase by another 60 seconds. This timer is capped at 5 minutes." One field
		///     carries both halves: <c>DespawnAt</c> is pushed out on each fatality and clamped to the cap, and the
		///     world tick fades whatever it finds expired.
		/// </remarks>
		public async Task SummonTimedPetForPlayer(INetworkClient client, string petTemplate, TimeSpan duration, TimeSpan? cap, uint pointCost = 0)
		{
			var owner = _simulation.PlayerWorldEntity(client);
			if (owner == null)
				return;

			var now = DateTimeOffset.UtcNow;
			var existing = _simulation.World.ZoneForEntity(owner).Entities.FirstOrDefault(e => e.OwnerHandle == owner.Handle && e.Name == petTemplate && e is { DespawnAt: not null, IsDead: false, PetReleased: false });
			if (existing != null)
			{
				var extended = (existing.DespawnAt!.Value > now
					? existing.DespawnAt.Value
					: now) + duration;
				existing.DespawnAt = cap is { } ceiling && extended > now + ceiling
					? now + ceiling
					: extended;
				_logger.LogInformation("Timed pet '{Pet}' for '{Player}' extended to {Seconds:F0}s remaining (cap {Cap}).", petTemplate, client.Session.Character?.Name,
					(existing.DespawnAt.Value - now).TotalSeconds, cap is { } c
						? $"{c.TotalSeconds:F0}s"
						: "none");
				return;
			}

			var pet = await SummonPetForPlayer(client, petTemplate, true, pointCost);
			if (pet == null)
			{
				// No creature type by that name: say so rather than silently granting nothing - the buff that asked for
				// it is already on the player, so a missing template is a content gap, not a state.
				_logger.LogWarning("Timed pet '{Pet}' could not be summoned for '{Player}': no NPC type by that name.", petTemplate, client.Session.Character?.Name);
				return;
			}

			pet.DespawnAt = now + duration;
			_logger.LogInformation("Timed pet '{Pet}' summoned for '{Player}' for {Seconds:F0}s.", petTemplate, client.Session.Character?.Name, duration.TotalSeconds);
		}

		/// <summary>
		///     The pet bar's dismiss, in all three of its spellings (see <see cref="HandlePetCommand" />): retail's
		///     PetIIR mode-1 remove, then the n3ToClientQuit despawn.
		/// </summary>
		public async Task DismissPet(INetworkClient client, uint petHandle)
		{
			var owner = client.Session.Character.Id;
			await client.SendAsync(new Rpc(GameEndpoints.WorldSenderEndpoint, client.Endpoint(RpcInterfaces.GameInterfaceType), GameInterfaceMethods.DispatchPassBlob,
				b => b.WriteArrayUInt32Length(PetCodec.Build(PetBindings.Remove(owner, petHandle)))));

			var removed = await _npcs.DespawnEntityForPlayer(client, petHandle);
			_logger.LogInformation(removed != null
				? "Pet 0x{Pet:X8} dismissed (despawned)."
				: "Pet dismiss: no entity 0x{Pet:X8} in the player's zone.", petHandle);
		}

		/// <summary>
		///     QueuePetCommand (0x205B, GameCharAgent): the pet command bar. Body = [u32 type=0xC350][u32 petHandle]
		///     [u32 command].
		/// </summary>
		/// <remarks>
		///     <para>
		///         The command set is the client's own twelve - see <see cref="PetCommand" /> and
		///         docs/subsystems/summon-pet-decode.md for the derivation.
		///     </para>
		///     <para>
		///         Dismissal is retail's PetIIR mode-1 remove plus the n3ToClientQuit despawn. A pet assists its owner
		///         by default (<see cref="WorldState" />'s pet tick); Follow and Cease Fire hold its fire so it only
		///         follows, and Assist or Defend lift that. Attack-tag is logged and otherwise not acted on.
		///     </para>
		///     <para>
		///         All three dismissal codes are honoured, not just the captured one: <c>DismissFollower</c> (0x1F8) is
		///         what the corpus shows, but <c>Dismiss</c> and <c>AllDismiss</c> are the same act from the per-pet
		///         and all-pets bars, and answering only the captured spelling would leave the other two bars' buttons
		///         dead.
		///     </para>
		/// </remarks>
		internal async Task HandlePetCommand(INetworkClient client, Rpc packet, FaolanStream body)
		{
			body.ReadUInt32(); // type 0xC350
			var petHandle = body.ReadUInt32();
			var command = body.ReadUInt32<PetCommand>();
			_logger.LogInformation("QueuePetCommand from {Owner:X8}: pet 0x{Pet:X8}, command {Command}.", client.Session.Character.Id, petHandle, command);

			if (command is PetCommand.DismissFollower or PetCommand.Dismiss or PetCommand.AllDismiss)
			{
				await this.DismissPet(client, petHandle);
				return;
			}

			if (command is not (PetCommand.Follow or PetCommand.AllFollow or PetCommand.CeaseFire or PetCommand.Assist or PetCommand.AllAssist or PetCommand.Defend
			    or PetCommand.AllDefend) || _simulation.PlayerWorldEntity(client) is not { } owner)
				return;

			// An all-pets command reaches every pet the owner has out; a per-pet one only the pet it names.
			var hold = command is PetCommand.Follow or PetCommand.AllFollow or PetCommand.CeaseFire;
			var all = command is PetCommand.AllFollow or PetCommand.AllAssist or PetCommand.AllDefend;
			foreach (var pet in _simulation.World.ZoneForEntity(owner).Entities.Where(e => e.OwnerHandle == owner.Handle && !e.PetReleased && (all || e.Handle == petHandle)))
				pet.PetHoldFire = hold; // the world tick drops a held pet's fight on its next pass
		}
	}
}
