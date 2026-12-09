using System;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Constants;
using Faolan.Core.Crypt;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.Dialogue;
using Faolan.Core.Network.Constants;
using Faolan.GameServer.Combat;
using Faolan.GameServer.Economy;
using Faolan.GameServer.Inventory;
using Faolan.GameServer.Session;
using Faolan.GameServer.Wire;
using Faolan.GameServer.World;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.CreateFlow
{
	/// <summary>
	///     Hands a new character its class's improvised weapon when the beach intro ends, and puts it on for them a few
	///     seconds later if they have not done so themselves.
	/// </summary>
	/// <remarks>
	///     <para>
	///         The weapon is not part of the gear a character is created in (CharacterCreationService dresses it in the
	///         slave outfit and the manacles only), because retail does not show it during the beach cutscene. Retail's
	///         sequence, the same in a level 1-10 barbarian and a level 1-5 priest of Mitra capture:
	///     </para>
	///     <code>
	///     c2s IntroDone (the beach cutscene's)
	///     s2c StartFixed3d, then the weapon's DispatchAddItem into bag cell 0             (same frame)
	///     IntroDone + 7.0 s:
	///       weapon still in the bag -> s2c server equip (BehaviorControlCenter 42011, flags 8) to main-weapon slot 6,
	///                                  then the Equipped-slot DispatchSetItemStat           (priest, frame 2518)
	///       s2c StartScriptGroupOnClient 3863579                                           (both captures)
	///     </code>
	///     <para>
	///         The barbarian equipped the oar by hand 6.4 s in, which retail answered as any player equip; its
	///         StartScriptGroupOnClient still came at IntroDone + 7.0 s, so the group is timed from the intro rather
	///         than triggered by the equip, and the auto-equip is skipped when the weapon has already left the bag.
	///     </para>
	/// </remarks>
	public sealed class StarterWeaponService
	{
		/// <summary>Retail's gap from the beach IntroDone to the auto-equip: 7.0 s in both captures.</summary>
		public static readonly TimeSpan AutoEquipDelay = TimeSpan.FromSeconds(7.0);

		/// <summary>
		///     The client script group retail starts at IntroDone + 7 s, after the weapon is worn: group 3863579, given
		///     here as the zigzag wire value <see cref="ScryScriptCodec.Build(uint, uint)" /> takes (2 x 3863579; the
		///     captured field 3 is <c>b6 d0 d7 03</c>). Retail sends nothing else to the script system between IntroDone's
		///     StartFixed3d and this group.
		/// </summary>
		public const uint WeaponWornScriptGroup = 7727158;

		private readonly IEconomyOutbound _economy;
		private readonly ICharacterInventoryRepository _inventory;
		private readonly EquipmentService _equipment;
		private readonly BuffService _buffs;
		private readonly WorldSimulation _simulation;
		private readonly ILogger _logger;

		public StarterWeaponService(IEconomyOutbound economy, ICharacterInventoryRepository inventory, EquipmentService equipment, BuffService buffs, WorldSimulation simulation,
			ILogger logger)
		{
			_economy = economy;
			_inventory = inventory;
			_equipment = equipment;
			_buffs = buffs;
			_simulation = simulation;
			_logger = logger;
		}

		/// <summary>
		///     Puts the class's starting weapon in the bag and arms the delayed auto-equip. Called on the beach cutscene's
		///     IntroDone, right after StartFixed3d.
		/// </summary>
		public async Task HandOver(INetworkClient client)
		{
			var character = client.Session.Character;
			uint? weapon = null;
			if (StartingData.StartingWeapon.TryGetValue(character.Class, out var template))
			{
				// Only ever once: a character that already holds its weapon anywhere (a replayed IntroDone, a relog into
				// the beach) is not handed a second one.
				if ((await _inventory.GetCharacterItems(character.Id)).Any(i => i.TemplateId == template))
					_logger.LogInformation("Starter weapon: {Name} already holds item {Template}; not handing over another.", character.Name, template);
				else if (await _economy.GrantItemToBackpack(client, template, preferredSlot: 0) != null)
					weapon = template;
			}
			else
			{
				// A class no create capture shows armed. Said out loud, because it reads the same as a refused grant.
				_logger.LogInformation("Starter weapon: no starting weapon is known for class {Class}; {Name} starts unarmed.", character.Class, character.Name);
			}

			Task.RunAfter(AutoEquipDelay, () => _simulation.RunInZoneOf(client, () => FinishIntro(client, weapon)), _logger);
		}

		/// <summary>
		///     The IntroDone + 7 s step: wears the weapon if it is still in the bag and the main-weapon slot is free, then
		///     starts the client script group retail sends at that moment.
		/// </summary>
		private async Task FinishIntro(INetworkClient client, uint? weapon)
		{
			var character = client.Session.Character;
			if (weapon is { } template)
				await AutoEquip(client, character.Id, template);

			await CreateFlowWire.SendScry(client, ScryScriptCodec.Build(character.Id, WeaponWornScriptGroup));
		}

		private async Task AutoEquip(INetworkClient client, uint characterId, uint template)
		{
			const CharacterEquipmentSlot slot = CharacterEquipmentSlot.MainWeapon;

			// The player got there first, or moved the weapon somewhere else: either way it is theirs to place now.
			var held = (await _inventory.GetCharacterItems(characterId, ContainerKind.Bag)).Where(i => i.TemplateId == template).MinBy(i => i.Slot);
			if (held?.Template == null || await _inventory.GetCharacterItemSlot(characterId, ContainerKind.Equipped, (int)slot) != null)
				return;

			// Retail's order: the equip behaviour, which moves the item on the client, then the Equipped-slot entry.
			// A record the server starts on the player: it takes the player's next command number (field 3), off the
			// counter the acks of the client's own commands share, so the two never collide.
			var commandId = client.Session.Commands.Next();
			await WorldIir.Send(client, BehaviorControlCenterCodec.Build(BehaviorAnimations.ServerEquip(characterId, commandId, (uint)held.Slot, (uint)slot, template,
				AcgHash.ForWire(template, held.Template.Hash), held.Template.Key)));

			var justBound = await _equipment.PersistEquip(client, slot, template, held.Slot);
			await _buffs.RefreshGearBonuses(client);
			await WorldEntryService.Send0X201CEntry(client, GameEndpoints.LoginWorld201CSenderEndpoint, client.Endpoint(RpcInterfaces.GameCharInterfaceType), 0x00000065, (uint)slot,
				0x00160000u + ((uint)Environment.TickCount & 0xFFFF));
			if (justBound != null)
				await WorldEntryService.SendItemBound(client, slot, justBound);

			_logger.LogInformation("Starter weapon: put {Item} on {Name} (bag[{Cell}] -> {Slot}).", held.Template.Name, client.Session.Character.Name, held.Slot, slot);
		}
	}
}
