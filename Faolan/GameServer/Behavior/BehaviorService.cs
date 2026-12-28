using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using Faolan.Core;
using Faolan.Core.Constants;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.Economy;
using Faolan.Core.Network.Codecs.Text;
using Faolan.Core.Network.Constants;
using Faolan.Core.Network.Protocol;
using Faolan.Core.Network.Server.ChatServer;
using Faolan.Core.Progression;
using Faolan.Core.Protobuf;
using Faolan.GameServer.Combat;
using Faolan.GameServer.Dialogue;
using Faolan.GameServer.Economy;
using Faolan.GameServer.Inventory;
using Faolan.GameServer.Quest;
using Faolan.GameServer.Scripting;
using Faolan.GameServer.Session;
using Faolan.GameServer.Wire;
using Faolan.GameServer.World;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.Behavior
{
	/// <summary>
	///     The client's action switch: <c>BehaviorControlCenterIIR</c> is how the player does a thing to a thing -
	///     attack, use a dynel, talk to / trade with a character, equip, mount, swap weapon sets - and this is the one
	///     place that reads the verb and the target and hands the pair to the service that owns the outcome.
	/// </summary>
	public sealed class BehaviorService
	{
		private readonly IChatServerDispatcher _agentServerDispatcher;
		private readonly WorldBroadcaster _broadcaster;
		private readonly BuffService _buffs;
		private readonly CastService _cast;
		private readonly CombatService _combat;
		private readonly ComboFinisher _comboFinisher;
		private readonly ComboService _combos;
		private readonly ConversationService _conversation;
		private readonly EconomyOutbound _economyOutbound;
		private readonly EquipmentService _equipment;
		private readonly ItemUseService _itemUse;
		private readonly LootService _loot;
		private readonly MountService _mounts;
		private readonly QuestProgressionService _questProgression;
		private readonly ShopService _shop;
		private readonly StanceService _stances;
		private readonly WorldSimulation _simulation;
		private readonly TeleportService _teleport;
		private readonly TradeService _trade;
		private readonly TradepostService _tradepost;
		private readonly TradeskillService _tradeskill;
		private readonly TravelOutbound _travelOutbound;
		private readonly VistaService _vista;
		private readonly WorldObjectService _worldObjects;
		private readonly ILogger _logger;
		private readonly IDatabaseRepository _database;

		/// <summary>
		///     The request form of a combo finisher's report (the u16 after the handle); a swing is 0x0003.
		/// </summary>
		private const ushort CompletionReportForm = 0x0002;

		// An NPC whose use plays a client scene rather than opening a dialogue (NpcUseSceneCatalog).
		private readonly QuestGoalSceneService _goalScenes;

		public BehaviorService(IChatServerDispatcher agentServerDispatcher, WorldBroadcaster broadcaster, BuffService buffs, CastService cast, CombatService combat,
			ComboFinisher comboFinisher, ComboService combos, ConversationService conversation, EconomyOutbound economyOutbound,
			EquipmentService equipment, ItemUseService itemUse, LootService loot, MountService mounts,
			QuestProgressionService questProgression, ShopService shop, StanceService stances, WorldSimulation simulation, TeleportService teleport, TradeService trade,
			TradepostService tradepost, TradeskillService tradeskill, TravelOutbound travelOutbound, VistaService vista, WorldObjectService worldObjects,
			ILogger logger, IDatabaseRepository database, QuestGoalSceneService goalScenes)
		{
			_goalScenes = goalScenes;
			_stances = stances;
			_agentServerDispatcher = agentServerDispatcher;
			_broadcaster = broadcaster;
			_buffs = buffs;
			_cast = cast;
			_combat = combat;
			_comboFinisher = comboFinisher;
			_combos = combos;
			_conversation = conversation;
			_economyOutbound = economyOutbound;
			_equipment = equipment;
			_itemUse = itemUse;
			_loot = loot;
			_mounts = mounts;
			_questProgression = questProgression;
			_shop = shop;
			_simulation = simulation;
			_teleport = teleport;
			_trade = trade;
			_tradepost = tradepost;
			_tradeskill = tradeskill;
			_travelOutbound = travelOutbound;
			_vista = vista;
			_worldObjects = worldObjects;
			_logger = logger;
			_database = database;
		}

		/// <summary>
		///     The BehaviorControlCenter (0x642CD3D6) inbound: by a wide margin the biggest thing the client sends on
		///     the world carrier - every action that goes through the command queue (attack swings, interacts, sit,
		///     mount, loot, emotes) arrives as one of its action types.
		/// </summary>
		public async Task HandleBehaviorControlCenter(INetworkClient client, Rpc packet, FaolanStream body, byte[] rawPayload)
		{
			// Head: [u32 entity class][u32 handle][u16 behaviorType] - the same head the registration form of this IIR
			// uses (docs/re/behaviorcontrolcenter-grammar.md calls that u16 `form`; it is 0x0004/0x0007 there). The u16
			// is really [u8 0][u8 behaviorType] feeding the client's own `BehaviorControlCenterIIR_c::ReadSubClass`
			// switch (FUN_005e24e0): types 2,3,4,5,7,10,0xF,0x10,0x12 go on to read [u32 commandId], while 6,8,9,0xD,0x11
			// are terminal and read nothing more. c2s census across the corpus: 1282x 0x0003, 187x 0x0002, 1x 0x0008 -
			// and that single 0x0008 packet is exactly 18 bytes, i.e. the head and nothing else, which is the case the
			// short-body bail below answers.
			body.ReadUInt32(); // EntityClass.Character (0xC350)
			body.ReadUInt32(); // the actor's handle
			var behaviorType = body.ReadUInt16();
			// A terminal form carries no commandId; reading one would throw EndOfStreamException, which ReceivedPacket
			// turns into a hard client.Stop() (disconnect).
			if (body.Length - body.Position < sizeof(uint))
			{
				_logger.LogDebug("Interact: terminal behaviorType 0x{BehaviorType:X4}, no commandId - ignoring.", behaviorType);
				return;
			}

			var actionType = body.ReadUInt32<BehaviorId>();
			var args = body.ReadProtobufUInt32Length<CommandMessage>();

			if (actionType == BehaviorId.SwapAlternateEquipmentCommand)
			{
				// The client's own form of the weapon-set swap (the button's is PerformSpecialAction 0x103,
				// StanceService.SwitchWeapons). Retail echo-acks it, then re-stamps the traded weapon cells; the record is
				// relayed to nearby viewers so they re-render the drawn weapons (the cross-player render channel is the
				// BCC command replication, Ghidra FUN_005e1c70 - the same path the combat swing/cast relay below uses;
				// the SetItemStat stamps are owner-only inventory bookkeeping, so they are not broadcast).
				// [V2: xxx_mage-necromancer_login_level14-19_20260806-1749_d fr589091 c2s -> fr589101 ack + fr589105 stamps]
				await CombatService.SendBehaviorEchoAck(client, rawPayload);
				await _stances.TradeWeaponSets(client);

				var swapRelay = BehaviorAcks.Relay(client.Session.Account!.ClientInstance, rawPayload, CombatService.CommandNumber(client, rawPayload));
				if (swapRelay != null)
					await _broadcaster.BroadcastBehaviorToViewers(client, BehaviorControlCenterCodec.Build(swapRelay));

				_logger.LogInformation("SwapAlternateEquipmentCommand: weapon sets traded. {Args}", args);
			}
			else if (actionType == BehaviorId.Tradeskill)
			{
				// Tradeskill. Its tail is not the [from][target] pair the rest of the switch reads, and it is not one
				// shape either: 0x27 is one registered command class carrying two operations, discriminated by the
				// tail's leading byte.
				//
				//   0x01  craft from a recipe          [u32 recipeId][u32 quantity]
				//   0x02  combine two inventory items  [u32 container][u32 charInstance][u32 slot] x2
				//
				// The args do not discriminate: bcc_action_id is 49340 on both and only commandqueue_client_id differs,
				// which matters because that is how MoveEquippedToFromInventory splits its directions.
				// [V2: ..._annotated_5 fr17374 (craft) and ..._annotated_8 fr8215 (socket)]
				TradeskillCommand? request = null;
				try
				{
					request = BehaviorTailScan.Tradeskill(body.ReadRemainingArray());
				}
				catch (CodecParseException e)
				{
					_logger.LogInformation("Tradeskill: unreadable tail ({Message}). {Args}", e.Message, args);
				}

				await CombatService.SendBehaviorEchoAck(client, rawPayload);

				// The ack is all retail sends. A tradeskill is a timed command-queue command - the client runs a ~5 s
				// progress bar off its own recipe data - and retail holds the grant for exactly that long, measured
				// server-side on both a craft and a socket. So this stages the transaction and the world tick completes
				// it; nothing is checked, taken or granted here.
				//
				// Retail answers a successful tradeskill and says nothing at all otherwise, so a refusal is silence for
				// both operations: the client keeps its window open rather than being told it worked.
				if (request != null)
				{
					var due = _tradeskill.Stage(client, request, DateTimeOffset.UtcNow);
					if (request.Action == TradeskillAction.Craft)
						_logger.LogInformation("Tradeskill: craft recipe {Recipe} x{Count}, completing at {Due:HH:mm:ss.fff}. {Args}", request.RecipeId, request.Count, due, args);
					else
						_logger.LogInformation("Tradeskill: socket {Container}[{Gem}] into [{Target}], completing at {Due:HH:mm:ss.fff}. {Args}", request.Target.Container, request.Gem.Slot,
							request.Target.Slot, due, args);
				}
			}
			else
			{
				// Not every action carries from/target after the args (e.g. TalkToNpc only has a short
				// trailer - the NPC handle lives in args.Target.Instance). Read defensively to avoid overrunning.
				var from = body.Length - body.Position >= sizeof(uint)
					? body.ReadUInt32()
					: 0; // fromid or slotid depending on actionType, see below
				var target = body.Length - body.Position >= sizeof(uint)
					? body.ReadUInt32()
					: 0;
				// Whatever the command form left over, decoded per actionType below (ground-target vec3, equip handle, ...).
				var actionTrailer = body.ReadRemainingArray();

				// Set by the one branch that absorbs a record rather than acting on it (the seated sit re-send); an
				// absorbed record is a client artefact, so there is nothing for a viewer to render either.
				var absorbed = false;

				switch (actionType)
				{
					case BehaviorId.Mount:
					{
						await HandleBccMount(client, rawPayload, args, from);

						break;
					}

					case BehaviorId.UseItem:
					{
						_logger.LogInformation("RightClickItem: container={Container} slot={Slot} {Args}", (ContainerKind)from, target, args);

						// Every behavior gets an echo-ack (docs/subsystems/combat.md rule 1); the item-use domain logic
						// lives in ItemUseService.UseInventoryItem. The used item is identified by its inventory location
						// - from = container (0x68 = backpack), target = slot - per the use_totem_of_origin capture (a
						// Totem of Origins recalls to the racial home city; that capture pins Stygian -> Khemi).
						await CombatService.SendBehaviorEchoAck(client, rawPayload);
						await _itemUse.UseInventoryItem(client, (ContainerKind)from, (int)target);

						break;
					}

					case BehaviorId.MagicAttack:
					{
						// A cast begin relays itself, ahead of its own complete; see CastService.HandleCast.
						if (await _cast.HandleCast(client, rawPayload, args, behaviorType, target, actionTrailer))
							absorbed = true;

						break;
					}

					case BehaviorId.CombatMelee or BehaviorId.CombatUnarmed or BehaviorId.CombatRanged when behaviorType == CompletionReportForm:
					{
						// A combo finisher's (or a landed unarmed swing's, or a shot's) report, not a swing: the client hands
						// back the swing's ack and waits for the answer (completion or abort) to close the command; until it
						// comes, it takes no other attack or ability. Resolving it as a swing would land the hit twice and
						// answer with a seq the client does not know, and its command queue fills
						// (BehaviorAcks.ComboCompletionAck). Not relayed either: viewers already saw the finisher, and a shot's
						// abort goes to them from SendComboReportAnswer.
						await _combat.SendComboReportAnswer(client, rawPayload, args.CommandqueueClientId);
						absorbed = true;

						break;
					}

					case BehaviorId.CombatMelee:
					{
						// The melee swing / auto-attack: ack the behavior + resolve the hit (see
						// SendNormalAttackResponse). The target is in the request args (SpellTarget.TargetHandle).
						await _buffs.BreakShieldOnAggression(client); // swinging a weapon is aggressive - drops the shield
						var targetHandle = args.Target?.Instance ?? 0;

						// The swing names its combo and step (CommandMessage.combo_id / combo_attack_num), so the runtime
						// reads them rather than matching directions. Every step is an ordinary damaging swing; the
						// finisher adds the combo's own spell, whose damage rides the finisher's swing as one hit
						// (ComboFinisher.RollDamage) and whose lasting half lands after it (ComboFinisher.Deliver).
						var combo = await _combos.TrackSwing(client, args);
						// The finisher only lands if the swing carrying it did, so a swing the reach gate refuses cannot
						// deliver the combo's spell. The step tracking above is deliberately still advanced on a miss:
						// the client counts the step it pressed either way, and desyncing the two ends would be worse.
						// A finisher's spell is rolled first: whether swing and spell together kill decides whether the
						// finisher is a fatality, which its ack has to announce. The spell lands with the hit, when the swing
						// connects; its stamina is spent at once, since the client gates the next combo on it.
						var finisherDamage = combo is { IsFinisher: true } ? await _comboFinisher.RollDamage(client, combo) : 0;
						var landing = await _combat.SendNormalAttackResponse(client, rawPayload, targetHandle, args.CommandqueueClientId, combo, finisherDamage,
							combo is { IsFinisher: true } ? () => _comboFinisher.Deliver(client, combo, targetHandle) : null);
						if (landing.Landed && combo is { IsFinisher: true })
							await _comboFinisher.SpendStamina(client, combo);
						// The swing's ack goes to the viewers itself, result block included; the generic relay would add a
						// second, bare one.
						absorbed = true;

						break;
					}

					case BehaviorId.CombatRanged:
					{
						// A bow or crossbow shot: a begin now and a complete when the shot's activation time has run (see
						// SendRangedAttackResponse). A ranged combo arrives as one request naming its combo, tracked and
						// finished the way a swing's is.
						await _buffs.BreakShieldOnAggression(client); // shooting is aggressive - drops the shield
						var combo = await _combos.TrackSwing(client, args);
						var finisherDamage = combo is { IsFinisher: true } ? await _comboFinisher.RollDamage(client, combo) : 0;
						await _combat.SendRangedAttackResponse(client, rawPayload, args.Target?.Instance ?? 0, args.ActivationTime, combo, finisherDamage,
							combo is { IsFinisher: true }
								? async victim =>
								{
									await _comboFinisher.SpendStamina(client, combo);
									await _comboFinisher.Deliver(client, combo, victim);
								}
								: null);
						// The shot sends its own begin and complete to the viewers; the generic relay would add a third,
						// bare begin that never completes.
						absorbed = true;

						break;
					}

					case BehaviorId.CombatUnarmed:
					{
						// Unarmed swing (empty main hand; behavior TypeIds 1089xx, ability id in the tail). An air
						// swing is answered with the plain echo-ack, a landed one with the hit ack an armed swing gets
						// (see SendUnarmedAttackResponse).
						await _buffs.BreakShieldOnAggression(client); // an unarmed swing is aggressive - drops the shield
						await _combat.SendUnarmedAttackResponse(client, rawPayload, args.CommandqueueClientId, args.Target?.Instance ?? 0);
						absorbed = true; // the swing's ack goes to the viewers itself, as an armed swing's does

						break;
					}

					case BehaviorId.Emote:
					{
						// Nothing to resolve server-side - an emote is pure animation; the relay below is what other
						// players see. Retail relays Emote heavily (24,764 foreign-actor records across 88 captures,
						// `--report bcc-relay`), which is mostly NPC ambient barks arriving at the player.
						_logger.LogInformation($"Emote: {args}");

						break;
					}

					case BehaviorId.UseDynel:
					{
						await HandleBccUseDynel(client, behaviorType, target, rawPayload);

						break;
					}

					case BehaviorId.UseCharacter:
					{
						await HandleBccUseCharacter(client, rawPayload, args, from, target);

						break;
					}

					case BehaviorId.Equip:
					{
						await HandleBccEquip(client, rawPayload, args, from, target, actionTrailer);

						break;
					}

					default:
					{
						_logger.LogInformation($"UNKNOWN-{actionType.ToHex()}: {args}");

						// Behaviour 1 while seated is the client asking to stand up: getting up is client-initiated,
						// never inferred from movement. Retail's sit capture, matched pairs:
						//   6829 c2s bId=1 seq=0x0003  ->  6837 s2c bId=1 seq=0x0004
						//   6830 c2s bId=1 seq=0x0002  ->  6838 s2c bId=1 seq=0x000F  ->  6844 s2c standup (bId=0x2A)
						// i.e. the same two-phase confirm the sit runs on behaviour 0x12, then the standup animation.
						// The seq mapping (3->4, 2->0x0F) lives in BehaviorAcks.AckSeq.
						if ((uint)actionType == 1 && client.Session.SeatedOnHandle is not null)
						{
							var requestSeq = rawPayload.Length >= 18
								? (ushort)((rawPayload[16] << 8) | rawPayload[17])
								: 0;
							await CombatService.SendBehaviorEchoAck(client, rawPayload);

							// The phase-2 confirm is what commits it; the standup animation follows the ack.
							if (requestSeq == 0x0002)
							{
								_logger.LogInformation("Sit: client asked to stand up (behaviour 1 phase 2) - answering and standing.");
								await _worldObjects.StandUp(client);
							}

							break;
						}

						// ...except a server-driven object-action animation while seated. The client re-sends the sit
						// behaviour (actionType 0x2A, carrying "chair_sit_calm") once it is seated; echoing that back
						// makes the client play the sit again, and its 2.6 s blend shows up as a progress bar that also
						// delays the standup. Retail emits chair_sit_calm exactly once per sit, s2c only, and never
						// echoes one back. The guard is scoped to being seated because the client does send 0x2A
						// otherwise (17 across the captures) and those are answered; a blanket skip would soft-lock
						// other object actions - the very thing the ack below exists to prevent.
						if (actionType == BehaviorId.ObjectInteraction && client.Session.SeatedOnHandle is not null)
						{
							_logger.LogInformation("Sit: absorbed the client's re-sent sit behavior (not echoed - it would replay the sit).");
							absorbed = true;

							break;
						}

						// The client cancels a pickup gather itself the moment the player moves: ObjectInteraction at phase
						// 0x0002, beside its move. The gather ends without paying, and retail answers with the abort
						// that drops the progress bar (BehaviorAcks.ObjectActionCancelAbort), not the echo-ack below.
						if (actionType == BehaviorId.ObjectInteraction && client.Session.GatheringPickupHandle is { } gathering
							&& rawPayload.Length >= 18 && ((rawPayload[16] << 8) | rawPayload[17]) == 0x0002)
						{
							client.Session.GatheringPickupHandle = null;
							await WorldIir.Send(client, BehaviorControlCenterCodec.Build(BehaviorAcks.ObjectActionCancelAbort(rawPayload, client.Session.Character.Id)));
							_logger.LogInformation("Pickup: gather on 0x{Handle:X8} cancelled by the client.", gathering);
							absorbed = true;

							break;
						}

						// The client drawing or sheathing for itself: a Transition whose tail opens with the stance pair
						// (4 -> 1 draws, 1 -> 4 sheathes), read above as from/target. Tracked so the server's own draw and
						// sheathe follow the weapon's real state; the ack below answers it as before.
						if (actionType == BehaviorId.Transition)
							_stances.ClientTransition(client, from, target);

						// An un-decoded behavior must still get the generic behavior echo-ack (docs/subsystems/combat.md
						// rule 1), or the client stays stuck in the action's start state forever (cast bar never
						// finishes, dodge never lands back to idle) and the player soft-locks until relog. Acking with
						// the request's Mode returns control even where the action's effect is not modelled.
						await CombatService.SendBehaviorEchoAck(client, rawPayload);

						break;
					}
				}

				// Relay by default. The cross-player render channel is the BCC command replication (Ghidra
				// FUN_005e1c70): the actor's behaviour record, re-framed to each nearby viewer, is what makes an action
				// visible to anyone but the actor. Retail relays a foreign actor's behaviour on 19 of the 23 ids the
				// corpus carries (`--report bcc-relay` splits s2c records by whether the actor is the recipient), so the
				// rule is inverted from an allowlist: everything relays unless the corpus says otherwise.
				//
				// Exactly one id earns the exclusion. `Mount` is 100 s2c records, every one an echo-ack, over 25
				// captures that all carried foreign BCC actors - and a miss needs that control, because a zero is
				// otherwise just "nobody else did it nearby". It also has a mechanism: the viewer's mount visual is the
				// ride buff + StatUpd(Mount, MountMonsterScale) that `MountService.SeatAndPersist` already broadcasts, so
				// relaying the BCC as well would double-send it.
				//
				// `Search` (n=4), `Climbing` (4) and `Tradeskill` (2) are zero-relay too and are deliberately not
				// excluded: at that n a zero is not a rule, and the base rate among ids that had a real opportunity is
				// 19 of 19. (`Tradeskill` never reaches this block anyway - it has its own branch above, as does the
				// weapon-set switch, which relays itself.)
				if (!absorbed && actionType is not BehaviorId.Mount)
				{
					var behaviorRelay = BehaviorAcks.Relay(client.Session.Character.Id, rawPayload, CombatService.CommandNumber(client, rawPayload));
					if (behaviorRelay != null)
						await _broadcaster.BroadcastBehaviorToViewers(client, BehaviorControlCenterCodec.Build(behaviorRelay));
				}
			}
		}

		private async Task HandleBccMount(INetworkClient client, byte[] rawPayload, CommandMessage args, uint from)
		{
			// SummonMount toggles (pressing the same button while mounted dismounts). Retail answers each press with ONE
			// behaviour reply - the seq-0x0004 echo of the press - and never a second one; where it goes is what the two
			// directions differ in (NecroL80_..._login_mount_move_dismount):
			//  - Mount: nothing at the press. The client plays the cast bar and the run-up on its own, and 545 ms later
			//    (SummonChannelMs; press frame 498 -> frame 520) retail sends the ride buff 0x31EB1500, the reply, then
			//    StatUpd(Mount=id, MountMonsterScale), in that order.
			//  - Dismount: the reply at once (press frame 1231 -> frame 1253), then the player stays mounted for the
			//    horse-runs-away animation and the end twin 0x31EB1501 + StatUpd(Mount=0) follow DismountChannelMs later
			//    (frame 1449). Clearing the mount stat at once would drop the player to run speed for the whole animation.
			// Only a press (seq 0x0003) is a command. A seq-0x0002 record on this behaviour is the client reporting back
			// on a command already answered - read as a press it re-toggles the mount behind the player's back. A second
			// reply per press (a 0x000A "channel complete") is not in retail's stream either: given one, the client
			// reports back on it and spins on the open command.
			// Retail sends no summon ApplySpell and no horse entity - the client animates it all. IsMounted lives on
			// the player WorldEntity; without the toggle the press re-mounts and the character sticks.
			//
			// Known cosmetic, accepted: during the dismount the character briefly dips into the floor and re-grounds at
			// animation end. It is not server-side - retail sends nothing extra during the dismount window (only this
			// end-twin + StatUpd), and both immediate and timer-deferred dismount show it. It is a client-side
			// ground/height recalculation on the mount->ground transition.
			var request = BehaviorControlCenterCodec.Parse(rawPayload.AsSpan(sizeof(uint)));
			if (request.Seq != MountPressSeq)
			{
				_logger.LogDebug("SummonMount: seq 0x{Seq:X4} report on command {Command} - not a press, nothing to do.", request.Seq, args.CommandqueueServerId);
				return;
			}

			var mount = await _database.GetMount(from) ?? throw new InvalidOperationException($"SummonMount: unknown mount id 0x{from:X8} (not in the Mounts catalog)");
			var playerEntity = _simulation.PlayerWorldEntity(client);
			var dismounting = playerEntity?.IsMounted ?? false;
			_logger.LogInformation("SummonMount: from=0x{From:X} -> {Mount} ({Action}). {Args}", from, mount.Spell.Name, dismounting
				? "dismount"
				: "mount", args);

			// The reply is numbered now, at the press, so it carries the number the command was given even when it
			// goes out after the channel.
			var reply = BehaviorControlCenterCodec.Build(BehaviorAcks.EchoAck(rawPayload, client.Session.Character.Id, CombatService.CommandNumber(client, rawPayload)));

			if (dismounting)
			{
				await WorldIir.Send(client, reply);
				// The horse runs away during the channel, then the unseat runs on the rider's zone loop (end-twin +
				// StatUpd(Mount=0), frame 1449) - not at all if they logged out meanwhile.
				Task.RunAfter(MountCatalog.DismountChannelMs, () => _simulation.RunInZoneOf(client, () => _mounts.Dismount(client)), _logger);
				return;
			}

			// The horse runs up during the channel, then the seat: the Ride buff, the mount line's recast locks, the
			// reply, and the Mount/MountMonsterScale pair (frame 520's order), the stats broadcast to viewers because the horse
			// renders from them, then persisted so it survives a relog or a no-mount trip.
			Task.RunAfter(MountCatalog.SummonChannelMs, () => _simulation.RunInZoneOf(client, () => _mounts.SeatAndPersist(client, mount, async () =>
			{
				await SendMountRecastLocks(client, mount.Spell);
				await WorldIir.Send(client, reply);
			})), _logger);
		}

		/// <summary>
		///     The summon's recast: one <c>DispatchLockTemplate</c> per mount spell the rider knows, each at the summon's
		///     own recast (5 s).
		/// </summary>
		/// <remarks>
		///     Every summon ends in <c>SetSpellLineRecastTime</c> on the mount line (GuiStackingLine 44224), so one summon
		///     greys every mount on the bar. Retail states it as a lock per KNOWN mount spell, not per spell on the line:
		///     the mount capture's frame 520 carries two, 0x3E3590 and 0x3E34F1, the two that character knows.
		/// </remarks>
		private async Task SendMountRecastLocks(INetworkClient client, Spell summon)
		{
			if (summon.RecastCentiseconds == 0)
				return;

			var seconds = summon.RecastCentiseconds / 100f;
			var line = summon.GuiStackingLine != 0
				? (await _database.SpellIdsOnLine(summon.GuiStackingLine)).ToHashSet()
				: [summon.Id];
			foreach (var known in await _database.GetCharacterSpells(client.Session.Character.Id))
			{
				if (line.Contains(known.SpellId))
					await client.SendAsync(new Rpc(GameEndpoints.LoginWorld201CSenderEndpoint, client.Endpoint(RpcInterfaces.GameCharInterfaceType),
						GameCharInterfaceMethods.DispatchLockTemplate, s => s.WriteArray(LockTemplateCodec.Build(known.SpellId, seconds))));
			}
		}

		/// <summary>The behaviour seq of a press: the client opening a new command (a report on an open one is 0x0002).</summary>
		private const ushort MountPressSeq = 0x0003;

		private async Task HandleBccUseDynel(INetworkClient client, ushort behaviorType, uint target, byte[] rawPayload)
		{
			// Using a world object - `target` is the object handle (its typetag, 0xC87A for loot bags,
			// rides in `from`). Dispatch on what the object does (its InteractAction, data-driven from
			// the DB): a zone-line teleports to another playfield; everything else (a SimpleDynel door
			// that opens, a loot bag) is handled by the open/loot path.
			var interaction = await _worldObjects.ResolveUseObject(client, target);

			_logger.LogInformation("UseDynel: phase 0x{Phase:X4} on 0x{Target:X8} (world object {Object}).", behaviorType, target, interaction.WorldObjectId);

			// Using this object may itself be an objective - "Unlock the Acheronian gate" is solved by using the gate,
			// not by walking up to it - and it goes ahead of the escort/teleport work because that is retail's order: in
			// the capture the goal ticks before anything else the use causes. Every phase may credit it, because a use
			// of the gate with the key in hand has arrived as one record that was not the begin phase; a satisfied goal
			// is skipped, so a two-phase click cannot tick it twice. Only the begin phase says "It is locked".
			if (interaction.WorldObjectId is { } objectiveObjectId)
				await _questProgression.AdvanceUseObjectGoals(client, objectiveObjectId, announceLock: behaviorType == 0x0003);

			// A use that plays a quest cutscene asks Play or Skip and does nothing else: For the King's blood supply is a
			// zone-line row, and retail neither sent the player through it nor opened it (QuestCutsceneCatalog). Only the
			// begin phase asks; the release phase of the same click finds the question already out and stops here too.
			if (interaction.WorldObjectId is { } sceneObjectId && QuestCutsceneCatalog.ForUseObject(sceneObjectId).Any()
			    && (behaviorType == 0x0003 ? await _questProgression.TryAskUseObjectCutscene(client, sceneObjectId) : client.Session.QuestCutscene != null))
				return;

			// Kun Whu's dagger takes the player who uses it under his room.
			if (interaction.WorldObjectId is { } daggerId && behaviorType == 0x0003 && _simulation.PlayerWorldEntity(client) is { } kneeling
			    && await _broadcaster.UseSacrificialDagger(kneeling, daggerId))
				return;

			// A ballista in the Obsidian Basilisk's courtyard; the use itself goes on as any other object's.
			if (interaction.WorldObjectId is { } ballistaId && behaviorType == 0x0003 && _simulation.PlayerWorldEntity(client) is { } gunner)
				_broadcaster.UseBallista(gunner, ballistaId);

			// A quest camera path (the Naglfar crane): its object animates and the client's camera script starts in the
			// use's own frame, and the goal follows once the path has run (QuestCameraPathCatalog).
			if (interaction.WorldObjectId is { } cameraObjectId && behaviorType == 0x0003 && QuestCameraPathCatalog.ForWorldObject(cameraObjectId) is { } cameraPath &&
			    await _questProgression.TryStartCameraPath(client, cameraPath, work => _simulation.RunInZoneOf(client, work)))
				await _worldObjects.PlayCameraPath(client, target, cameraPath);

			// Using this object ends any escort it is the destination of. Retail's order is exactly this - both
			// beach-to-city captures show the door use, then QuestGoal 12407/3544 1/1 and QuestIIR Active->Completed,
			// and only ~30 frames later Casilda's farewell window - so the goal is completed here, before the teleport,
			// rather than out of the conversation.
			//
			// Data-driven, not a hard-coded door: the escortee is whoever this object opens a server-initiated
			// conversation for (ConversationNode.TriggerWorldObjectId), because the object that plays the
			// escortee's farewell is by definition the place the escort was leading to. Costs one indexed
			// lookup on a door use and yields nothing for every ordinary door.
			var playedFarewell = false;
			if (interaction.WorldObjectId is { } usedObjectId && behaviorType == 0x0003)
			{
				foreach (var escortee in await _database.GetServerInitiatedConversationNpcs(usedObjectId))
				{
					// Gate on the escort actually being in progress. That is what separates the one door use
					// that ends it from every later use of the same door: the farewell plays once, and the zone
					// line behaves normally afterwards.
					if (!await _questProgression.HasActiveEscortGoal(client.Session.Character.Id, escortee))
						continue;

					await _questProgression.AdvanceEscortGoals(client, escortee);
					playedFarewell |= await _conversation.TryOpenTriggeredConversation(client, escortee, usedObjectId);
				}
			}

			// The use that plays the farewell does not teleport, and retail's does not either: in both beach-to-city
			// captures the door-use begin phase is followed by the escort completing and the conversation opening, and
			// then 1,200+ further packets with no playfield handoff at all. The farewell also opens with {hidegoodbye},
			// which pins the player until it is done - teleporting them mid-dialogue would strand the window on a map
			// the NPC is not on.
			//
			// The player does not enter Tortage by a second use either: the server takes them through after the
			// escortee's own exit (ConversationService.FollowThrough). In three of the five beach-to-city captures no
			// gate use reaches the server between her quit and the player's teleport (0.41-0.61 s later), and the gate
			// clicks during her farewell get no teleport (1-10 barbarian frames 19965 and 19976, 1-5 ranger 15589-15611).
			if (playedFarewell)
				return;

			// From the use that ends an escort until the escortee has gone through the object herself, the object does
			// not send the player through: her farewell and her exit come first, and her exit takes the player through
			// after her (WorldEntity.FarewellAtObjectId).
			if (interaction.WorldObjectId is { } farewellObjectId && _simulation.PlayerWorldEntity(client) is { } user
			    && _simulation.World.ZoneForEntity(user).Entities.Any(e => e.FarewellAtObjectId == farewellObjectId))
				return;

			// An object a quest keeps locked stays shut on both phases of the click - the begin phase above has already
			// said "It is locked". Opening the Acheronian Gate without its key reads as the objective solved while the
			// credit never comes and the key is still in Saddur's bag.
			if (interaction.WorldObjectId is { } lockedObjectId && await _questProgression.IsLockedByQuest(client.Session.Character.Id, lockedObjectId))
				return;

			// A quest-instance door stays shut for a player with no objective inside: retail answers the use with the
			// "door is closed" banner on the begin phase and sends nobody through (WorldObject.QuestEntryOnly).
			// A door that waits for a quest stays shut the same way until that quest is completed (WorldObject.EntryAfterQuestId).
			var characterId = client.Session.Character.Id;
			if (interaction.QuestEntryOnly && interaction.Teleport.DestMapId != 0 && !await _questProgression.HoldsQuestOnMap(characterId, interaction.Teleport.DestMapId)
			    || interaction.EntryAfterQuestId is { } openingQuest && !await _questProgression.HasCompletedQuest(characterId, openingQuest))
			{
				if (behaviorType == 0x0003)
					await GameWire.SendFeedback(client, new FeedbackLiteral(FeedbackXml.GenericAcgDoorClosed));
				return;
			}

			switch (interaction.Action)
			{
				case InteractAction.Teleport:
				case InteractAction.ProxyTeleport:
				{
					// The client sends a door-use as two BCC phases (begin 0x0003 then release 0x0002); retail teleports
					// only on the begin phase (Hoxxling inn: the IntendedTeleport follows the 0x0003 record). Acting on
					// both double-fires the teleport - a redundant relocation / extra loading flash. Ignore the release.
					if (behaviorType != 0x0003)
						break;

					// Hand the player off to the destination playfield - or, if this teleporter's
					// destination hasn't been captured yet, surface a message (like the missing-vendor
					// case) rather than a silent no-op.
					var dest = interaction.Teleport;
					var currentMap = _simulation.PlayerWorldEntity(client)?.MapId ?? client.Session.Character.MapId;
					if (dest.DestMapId == 0)
					{
						await _agentServerDispatcher.SendSystemMessage(client.Session.Character.Id,
							ChatMarkup.Color("red", $"Zone-line '{dest.DestinationName}' has no known destination yet."));
					}
					else if (await _broadcaster.DescribeMissingClassImport(dest.DestMapId, client.Session.Character.Class) is { } missingImport)
					{
						// The destination is a class-specific playfield (an armory) we hold no capture of for this
						// character's class - report it rather than teleporting into an empty, possibly exit-less room.
						await _agentServerDispatcher.SendSystemMessage(client.Session.Character.Id, ChatMarkup.Color("red", missingImport));
					}
					else if (dest.DestMapId == currentMap && dest.ArrivalPosition is { } samePos)
						// Same-playfield door (e.g. the Thirsty Dog Inn): relocate in place, no loading screen.
						await _simulation.RelocateSameMap(client, samePos, dest.ArrivalRotation);
					else if (dest.AcgPlayfieldClass != 0)
						// An instanced destination (the Tortage rowboat to White Sands). Retail raises its own bind box
						// - "this instance will be bound to you" - instead of teleporting, and the trip only runs when
						// the player accepts, which lands in the RequestACGTeleport handler. Checked before the travel
						// confirmation below: this destination has its own confirmation and must not get two.
						await _travelOutbound.SendAcgTeleportChoice(client, dest.DestMapId, dest.AcgPlayfieldClass, dest.ArrivalPosition);
					else if (await _database.GetMap(dest.DestMapId) is { TravelConfirmKey: { IsEmpty: false } } confirming)
						// Retail asks "Do you want to travel to <map>?" before entering this destination. The trip
						// resumes in HandleScryMessageBoxAnswer when the player confirms; a decline drops it.
						await _travelOutbound.SendTravelConfirmation(client, confirming, dest.ArrivalPosition);
					else
						await _teleport.DoTeleport(client.Session.Character.Id, dest.DestMapId, dest.ArrivalPosition);

					break;
				}

				case InteractAction.None:
				default:
				{
					// An object that starts a quest: the ack, then the grant. Once the quest is held the object falls
					// through to its ordinary use.
					if (behaviorType == 0x0003 && interaction.WorldObjectId is { } startObjectId &&
					    await _questProgression.TryStartFromObject(client, startObjectId, () => CombatService.SendBehaviorEchoAck(client, rawPayload)))
						break;

					// A quest-item pickup (QuestItemEffect dynel, e.g. a quarry Stone Brick): grant the node's own item
					// and play its harvest visual (the node stays, retail-style - the same brick is harvested again
					// seconds later in the corpus), but only while a collect goal wants that item
					// (ResolveCollectPickupItem returns null otherwise, so the brick is inert for a player without
					// Shipwrecked V). Handled here before the generic open path. The goal is advanced by the grant, not
					// here - GrantItemToBackpack ticks it, so a pickup counts exactly once.
					if (await _worldObjects.IsQuestPickup(client, target))
					{
						await StartPickupGather(client, target);
						break; // inert (no active collect quest) still swallows the use - don't open a window on a brick
					}

					// An achievement vista takes the whole interaction: it plays its own gesture + camera fly-through
					// and must not also run the door open-animation. Beside the harvest below because it is the same
					// shape - a column-driven object whose use is a whole scripted sequence. 0x0003 is the client's
					// begin phase, the same one the teleport branch above acts on - a use that arrives twice must not
					// start two scenes.
					if (behaviorType == 0x0003 && _worldObjects.VistaAt(client, target) is { } vista && await _vista.TryStartAchievementVista(client, vista))
						break;

					// A resource node is harvested, not opened: it yields a stack of its matching resource and must not
					// also play the door open-animation, so it takes the whole interaction. Handled here, beside the
					// quest-pickup above.
					if (_worldObjects.HarvestNodeAt(client, target) is { } node)
					{
						await _tradeskill.Harvest(client, node);
						break;
					}

					// Not a column-driven teleporter: a bench seats the player (the sit animation), else the
					// animated-door open path (DB world object by CapturedHandle), else the loot-bag window.
					if (await _worldObjects.TrySitOnObject(client, target))
						break;
					if (await _worldObjects.OpenWorldObject(client, target))
						break;

					// The use is acked before anything it opens, which is retail's order: all 219 captured loot-bag uses
					// are a lone begin (0x0003) answered by a UseDynel ack ahead of the NewCurrentLooter and the window
					// (a 1-10 barbarian capture, 4419 -> 4422). Unacked, the use stays pending in the client: it sends
					// the release (0x0002), re-sends it every 10 s, and starts no new use - the bag will not open again
					// - until it gives up. The release, should one come, gets its commit from the same echo (0x0F).
					await CombatService.SendBehaviorEchoAck(client, rawPayload);

					// A loot window opens on the begin phase only, as a teleport does: opening on a release raises the
					// window again after the player closed it, or after a take refused for a full backpack closed it
					// while the bag still holds what did not fit. The release of a bag already looted empty finds no
					// object either, and must not report it as an un-imported one.
					if (behaviorType != 0x0003)
						break;
					if (await _loot.OpenLootBag(client, target))
						break;

					// Unknown object: no bench/door/loot behavior. Surface the gap the same way as an
					// un-imported vendor/dialogue NPC (notify the player, never a silent no-op).
					// Float the bubble over the clicked object so the client shows it in place.
					var usedEntity = _simulation.PlayerWorldEntity(client);
					var usedName = usedEntity != null && _simulation.World.ZoneForEntity(usedEntity).TryGetWorldObject(target, out var usedObj)
						? usedObj.Row.Name
						: null;

					await _agentServerDispatcher.CharacterSay(target, $"({usedName ?? "object"}: not imported yet)",
						[client.Session.Character.Id]);

					break;
				}
			}
		}

		/// <summary>
		///     A quest pickup is gathered, not grabbed: the player kneels at the object under the pickup progress bar, and
		///     the item arrives when the gather ends.
		/// </summary>
		/// <remarks>
		///     Retail answers the use with the gather record and pays about three seconds later: the rolling pin's use at
		///     frame 42480, the gather at 42486, the item, the goal and the prop's fade at 42510 (a level 1-10 barbarian
		///     capture), the gather's own 3.2 s. Whether the item is wanted is asked twice - before the gather, so an
		///     inert object plays nothing, and again when it ends, since a pickup elsewhere may have filled the goal
		///     meanwhile.
		/// </remarks>
		private async Task StartPickupGather(INetworkClient client, uint target)
		{
			if (client.Session.GatheringPickupHandle == target)
				return; // the same use again while it runs

			if (await _questProgression.ResolveCollectPickupItem(client, _worldObjects.PickupItemAt(client, target)) is null)
				return;

			client.Session.GatheringPickupHandle = target;
			await WorldIir.Send(client, BehaviorControlCenterCodec.Build(BehaviorAnimations.PlayerGatherPickup(client.Session.Character.Id, target, client.Session.Commands.Next())));

			Task.RunAfter(TimeSpan.FromSeconds(BehaviorAnimations.PickupGatherSeconds), () => _simulation.RunInZoneOf(client, async () =>
			{
				if (client.Session.GatheringPickupHandle != target)
					return; // the player started on another object
				client.Session.GatheringPickupHandle = null;

				if (await _questProgression.ResolveCollectPickupItem(client, _worldObjects.PickupItemAt(client, target)) is not { } pickedItem)
					return;

				// The node is marked harvested only if something actually arrived: otherwise the pickup plays the whole
				// animation - fade out, "it grows back in 14s", regrow - and puts nothing in the bag. Both reasons a grant
				// can fail want the node left standing: a full backpack means try again after making room, and a
				// template we do not hold means this node can never pay out and should not pretend to.
				if (await _economyOutbound.GrantItemToBackpack(client, pickedItem) != null)
					await _worldObjects.MarkPickupHarvested(client, target);
				else
					await _agentServerDispatcher.SendSystemMessage(client.Session.Character.Id, "You cannot carry that.");
			}), _logger);
		}

		private async Task HandleBccUseCharacter(INetworkClient client, byte[] rawPayload, CommandMessage args, uint from, uint target)
		{
			// The clicked NPC's entity handle rides in the interact args (field 10 / field 2);
			// (TypeId, Mode, Field3) select the conversation node the client is requesting.
			var npcHandle = args.Target?.Instance ?? 0;
			_logger.LogInformation("TalkToNpc: from=0x{From:X}, target=0x{Target:X}, npcHandle=0x{NpcHandle:X}, args={Args}", from, target, npcHandle, args);

			// 0x16 is the generic "interact with a character", so the target decides what it means: an NPC opens its
			// conversation (below), a player is a trade request (capture f1251 -> f1260). A player's handle is its
			// character id, which is what makes the distinction this cheap.
			if (npcHandle != client.Session.Character.Id && await _database.GetCharacter(npcHandle) is { })
			{
				await CombatService.SendBehaviorEchoAck(client, rawPayload);
				await _trade.Request(client.Session.Character.Id, npcHandle);
				return;
			}

			// Vendor trade-open: when the clicked NPC is a shop vendor, retail answers the interact itself with the
			// trade-select echo + bare BCC echo + DispatchShopData riding this conversation (sell_items_to_trader
			// frames 1188-1193) - no knubot screens in between. Checked on the greeting click only (Field3 == 0, like
			// the captured open).
			//
			// The gate is a shop row for the clicked NPC's template, never its name: a display name is shared, so the
			// vendor templates (19265, ...) get their shop while the same-named conversation NPC Atraxus (template
			// 12236) does not and falls through to dialogue below. A non-vendor (a quest NPC, an un-imported vendor)
			// yields a null shop and must fall through too - breaking here would swallow the greeting and dialogue
			// would never open.
			if (npcHandle != 0 && args.CommandqueueServerId == 0 && client.Session.SpawnedNpcTemplatesByHandle.TryGetValue(npcHandle, out var vendorTemplate) &&
			    await _database.GetShopByTemplate(vendorTemplate) is { } vendorShop)
			{
				await _shop.HandleVendorTradeOpen(client, rawPayload, vendorShop, npcHandle);
				return;
			}

			// Auction-house open (the retail trigger for the Tradepost - the `.ah` GM command is only a bootstrap).
			// Retail opens the AH window when the player interacts with an auctioneer NPC (capture
			// `sell_items_to_trader-intract-with-auctionhouse`: FA015807 "Trader"); the player is standing next to the
			// auctioneer to click it, so their own position trivially satisfies the 15-unit client proximity check.
			//
			// Keyed by the client's own role tag, like the vendor branch above is keyed by template - never by the
			// display name "Trader", which is a role four templates play and so pins none of them. See
			// TradepostService.IsAuctioneerTemplate.
			if (npcHandle != 0 && args.CommandqueueServerId == 0 && client.Session.SpawnedNpcTemplatesByHandle.TryGetValue(npcHandle, out var auctioneerTemplate) &&
			    await _tradepost.IsAuctioneerTemplate(auctioneerTemplate) && _simulation.PlayerWorldEntity(client) is { } auctioneerPlayer)
			{
				await _tradepost.SendAuctionHouseOpen(client, auctioneerPlayer.Position);
				return;
			}

			// The client's follow-up to a talk click (Field3 != 0, seq 0x0002) is committed and opens nothing: retail
			// answers it with the commit (play2 capture frame 304 -> 307), and re-opening the greeting here would trigger
			// the dialogue a second time.
			if (args.CommandqueueServerId != 0)
			{
				await CombatService.SendBehaviorEchoAck(client, rawPayload);
				return;
			}

			// An NPC whose use plays a scene opens no window: retail answers with the use's begin and the scene's records, and
			// no abort, unlike the talk click below (Nephtammon, NpcUseSceneCatalog: all eight captured uses).
			if (_simulation.PlayerWorldEntity(client) is { } user && _simulation.World.ZoneForEntity(user).TryGet(npcHandle, out var used) && used is { IsPlayer: false } &&
			    NpcUseSceneCatalog.For(used.NpcTemplateId) != null)
			{
				await CombatService.SendBehaviorEchoAck(client, rawPayload);
				await _goalScenes.TryPlayUse(client, used);
				return;
			}

			// A talk click is answered with the begin and the abort ahead of the dialogue window (play2 capture frame
			// 298 -> 300). Unanswered, the client keeps the interaction pending and re-sends it later, re-opening the
			// conversation wherever the player has walked to.
			await CombatService.SendBehaviorEchoAck(client, rawPayload);
			await CombatService.SendBehaviorAbortEcho(client, rawPayload);

			// Real branching dialogue: replay the captured conversation node for the clicked NPC.
			if (await _conversation.TryReplayConversation(client, args.CommandqueueServerId, npcHandle))
				return;

			// An NPC the player uses a quest item on (a sick sailor and the cure) opens no window either.
			if (client.Session.SpawnedNpcTemplatesByHandle.TryGetValue(npcHandle, out var usedTemplate) && client.Session.SpawnedNpcNamesByHandle.TryGetValue(npcHandle, out var usedName) &&
			    await _questProgression.TryUseItemOnNpc(client, usedName, usedTemplate))
				return;

			// Beach login with no captured node for this (Mode, Field3): close the chat window so the
			// client doesn't hang waiting for a reply (the "advance a step -> chat locks, can't ESC"
			// bug). Conversation replay is coverage-bound, so an un-captured branch is expected.
			if (client.Session.WorldEntered || client.Session.EntryMode == WorldEntryMode.CreateWorld)
			{
				var routedName = client.Session.SpawnedNpcNamesByHandle.TryGetValue(npcHandle, out var rn)
					? rn
					: "<unmapped handle>";
				_logger.LogInformation(
					"TalkToNpc: no conversation node for npcHandle=0x{NpcTemplate:X} (name={Name}, typeId={TypeId}, mode={Mode}, field3={Field3}); closing the window.", npcHandle,
					routedName, args.BccActionId, args.CommandqueueClientId, args.CommandqueueServerId);

				// Surface the gap instead of silently closing. A greeting click that reaches here has neither an
				// imported shop (the vendor branch above did not match) nor an imported conversation node, and a
				// vendor-without-shop is indistinguishable from a plain talk NPC (the NPC carries no merchant flag), so
				// one bubble covers both. Sender = the NPC handle so the client floats it over the NPC; recipient = the
				// clicking player, because SayRecipients excludes the actor and would drop the clicker here.
				if (npcHandle != 0)
					await _agentServerDispatcher.CharacterSay(npcHandle, $"({routedName}: no dialogue or shop imported yet)", [client.Session.Character.Id]);

				await ConversationService.SendConversationClose(client, npcHandle); // close the clicked NPC's window (re-addresses the camera release)
			}
		}

		private async Task HandleBccEquip(INetworkClient client, byte[] rawPayload, CommandMessage args, uint from, uint target, byte[] actionTrailer)
		{
			// Bag slots are numbered from the top left and continue onto the next page.

			var direction = (MoveItemInInventoryDirection)args.BccActionId;
			switch (direction)
			{
				// Into-slot moves: tail = [srcBagCell][destEquipSlot][item][item][0][flags].
				// 42011 and 41843 are the same grammar reached through different windows.
				case MoveItemInInventoryDirection.InventoryToEquipped:
				case MoveItemInInventoryDirection.BagToEquipped:
				{
					var targetSlot = (CharacterEquipmentSlot)target;

					_logger.LogInformation($"{direction}: ({from} -> {targetSlot}) {args}");

					// The trailing struct (after from/target) carries the item's template handle as a big-endian uint32;
					// persist the equip into CharacterEquipment. Read by name out of the behaviour tail, which the codec
					// carries opaquely.
					var equipHandle = BehaviorTailScan.MovedItemHandle(actionTrailer);
					var movedItem = equipHandle != 0
						? await _database.GetItem(equipHandle)
						: null;
					ItemInstance? justBound = null;
					IReadOnlyList<EquipmentMove> displaced = [];
					var swapped = false;
					if (equipHandle != 0)
					{
						// A two-hander empties its off hand (and a one-hander into the off hand empties a worn
						// two-hander) before the equip itself, so what was in the way lands in the bag rather than staying
						// worn beside it. See EquipSlotResolver.Displaced for retail's sequence.
						var cleared = await _equipment.ClearSlotsFor(client, targetSlot, equipHandle, (int)from,
							await _economyOutbound.BackpackCapacity(client.Session.Character.Id));

						// No bag room for what is in the way: nothing moved and nothing is announced, since every part
						// of the reply below claims the equip happened. No capture shows retail refusing an equip for a
						// full bag, so the refusal carries no reply of its own.
						if (cleared == null)
							break;

						displaced = cleared;

						// Whatever is still worn in the target slot swaps into the bag cell the incoming item left.
						swapped = await _database.GetCharacterItemSlot(client.Session.Character.Id, ContainerKind.Equipped, (int)targetSlot) != null;
						justBound = await _equipment.PersistEquip(client, targetSlot, equipHandle, (int)from);

						// What is worn changed, so the live gear aggregate is stale - see RefreshStatBonuses.
						await _buffs.RefreshStatBonuses(client);
					}

					// Retail's reply: the behavior ack carrying the item's identity quad, then a prefix 0x68 0x201C entry
					// for each bag cell that changed - a displaced item's new cell, then the source cell when the target
					// slot was worn - then the prefix 0x65 entry on the destination slot. Capture frames 289-290
					// [V2: 1-10 barbarian.tshark.json frame 40652 - bag 20, then bag 19, then equipped 6].
					await CombatService.SendEquipMoveAck(client, rawPayload, movedItem!);
					foreach (var move in displaced)
						await WorldEntryService.Send0X201CEntry(client, GameEndpoints.LoginWorld201CSenderEndpoint, client.Endpoint(RpcInterfaces.GameCharInterfaceType), 0x00000068,
							(uint)move.ToSlot, 0x00160000u + ((uint)Environment.TickCount & 0xFFFF));
					if (swapped)
						await WorldEntryService.Send0X201CEntry(client, GameEndpoints.LoginWorld201CSenderEndpoint, client.Endpoint(RpcInterfaces.GameCharInterfaceType), 0x00000068,
							from, 0x00160000u + ((uint)Environment.TickCount & 0xFFFF));
					await WorldEntryService.Send0X201CEntry(client, GameEndpoints.LoginWorld201CSenderEndpoint, client.Endpoint(RpcInterfaces.GameCharInterfaceType), 0x00000065, target,
						0x00160000u + ((uint)Environment.TickCount & 0xFFFF));

					// ...and, when this equip bound the item, the cell's Flags word again with bit 26 set. This is
					// retail's own last message of the sequence:
					//   [V2: demol80-demonologist_login_gameplay_annotated_3.tshark.json 09:47:00.842 - after the two
					//    0x17 slot registrations, equipped(101) slot 2 stat 0 = 0x04000001, where the same item had
					//    arrived in the bag at 0x00000001 twelve seconds earlier]
					if (justBound != null)
						await WorldEntryService.SendItemBound(client, targetSlot, justBound);

					break;
				}

				// Out-of-slot moves: tail = [srcEquipSlot][destBagCell][0...].
				case MoveItemInInventoryDirection.EquippedToInventory:
				case MoveItemInInventoryDirection.EquippedToBag:
				{
					var fromSlot = (CharacterEquipmentSlot)from;

					_logger.LogInformation($"{direction}: ({fromSlot} -> {target}) {args}");

					// Unequip is identified by the source equip slot (the trailing handle is 0);
					// `target` is the bag cell the item lands in.
					await _equipment.PersistUnequip(client, fromSlot, (int)target);
					await _buffs.RefreshStatBonuses(client);

					// Retail's reply: the behavior ack with null identity + a 0x201C entry
					// (prefix 0x68, state 0). Capture frames 320-321.
					await CombatService.SendEquipMoveAck(client, rawPayload, null!);
					await WorldEntryService.Send0X201CEntry(client, GameEndpoints.LoginWorld201CSenderEndpoint, client.Endpoint(RpcInterfaces.GameCharInterfaceType), 0x00000068, 0,
						0x00160000u + ((uint)Environment.TickCount & 0xFFFF));

					break;
				}

				default:
				{
					_logger.LogInformation($"MoveEquippedToFromInventory: unknown direction={direction} {args}");

					break;
				}
			}
		}
	}
}
