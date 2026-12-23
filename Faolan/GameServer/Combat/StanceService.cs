using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Constants;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.Economy;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.Core.Network.Constants;
using Faolan.Core.Network.Protocol;
using Faolan.GameServer.Inventory;
using Faolan.GameServer.Wire;
using Faolan.GameServer.World;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.Combat
{
	/// <summary>
	///     The player stances - search, sneak/hide and the rest cast - which is what retail answers a
	///     PerformSpecialAction press with.
	/// </summary>
	public sealed class StanceService(WorldSimulation simulation, WorldBroadcaster broadcaster, ICharacterStatRepository stats, BuffService buffs, EquipmentService equipment, ILogger logger)
	{
		/// <summary>
		///     The barbarian's Blood Rage Stance button (PerformSpecialAction 0x1A, <c>Abilities.Slot</c> 26 of ability
		///     1093383).
		/// </summary>
		public const uint BloodRageStanceAction = 0x1A;

		/// <summary>
		///     The barbarian's Reaver Stance button (PerformSpecialAction 0x19, <c>Abilities.Slot</c> 25 of ability
		///     1093359).
		/// </summary>
		public const uint ReaverStanceAction = 0x19;

		/// <summary>Blood Rage: the 24 h stance buff 1093373, carrying the attack procs (<c>SpellProc</c>), on button 1093383.</summary>
		internal static readonly BarbarianStance BloodRage = new(1093373, 1093383);

		/// <summary>
		///     Reaver Stance: the 24 h stance buff 1093353, whose six <c>AddProc</c> elements mirror Blood Rage's and proc
		///     1093358, on button 1093359.
		/// </summary>
		internal static readonly BarbarianStance Reaver = new(1093353, 1093359);

		private static readonly BarbarianStance[] BarbarianStances = [BloodRage, Reaver];

		private const double StanceLockSeconds = 5;

		/// <summary>
		///     A barbarian stance button: answered as <see cref="PlanPress" /> lays out, and ignored while the last stance
		///     change still locks the buttons - retail answered nothing to a Reaver press 4.6 s into the lock and answered
		///     the next one, 5.7 s in.
		///     [V2: Captchabarb_rogue-barbarian_login_level29-30.tshark.json fr4329 lock -> fr4405 press, no answer ->
		///     fr4421 press, fr4422 answer]
		/// </summary>
		/// <remarks>
		///     A stance buff is a self-buff like any other, so it is persisted for a relog and re-applied at world entry,
		///     where <see cref="BuffService.RestoreBuffs" /> sends the stance's <c>CombatFlags</c> just ahead of it, as
		///     retail does (Captchabarb_rogue-barbarian_login_level15-17 fr775). Its procs fire from
		///     <see cref="ProcService.OnWeaponHit" />.
		/// </remarks>
		public Task PressBarbarianStance(INetworkClient client, uint action)
		{
			return action == ReaverStanceAction
				? Press(client, Reaver)
				: Press(client, BloodRage);
		}

		private async Task Press(INetworkClient client, BarbarianStance pressed)
		{
			if (client.Session.Character is not { } character || simulation.PlayerWorldEntity(client) is not { } player)
				return;

			var now = DateTimeOffset.UtcNow;
			if (now < player.StanceLockedUntil)
			{
				logger.LogInformation("Stance: {Character} pressed a stance button while it is locked - no answer.", character.Name);
				return;
			}

			BarbarianStance? running = null;
			foreach (var stance in BarbarianStances)
			{
				if (player.ActiveBuffs.ContainsKey(stance.Spell << 8))
					running = stance;
			}

			foreach (var step in PlanPress(pressed, running, player.StanceCombatFlags))
			{
				switch (step.Kind)
				{
					case StanceStepKind.Stat:
						await WorldIir.Send(client, StatCodec.Build(StatIirs.ForCharacter(character.Id, (uint)step.Stat, step.Value, StanceStatEnv)));
						if (step.Stat == CharacterStatId.CombatFlags)
							player.StanceCombatFlags = step.Value;
						break;
					case StanceStepKind.EndBuff:
						if (player.ActiveBuffs.TryGetValue(step.Value << 8, out var buff))
							await buffs.SendBuffRemoval(client, character.Id, buff.CasterHandle, step.Value << 8);
						break;
					case StanceStepKind.ApplyBuff:
						await buffs.ApplySpell(client, character.Id, character.Id, step.Value << 8);
						break;
					case StanceStepKind.Lock:
						await client.SendAsync(new Rpc(GameEndpoints.LoginWorld201CSenderEndpoint, client.Endpoint(RpcInterfaces.GameCharInterfaceType),
							GameCharInterfaceMethods.DispatchLockTemplate, s => s.WriteArray(LockTemplateCodec.Build(step.Value, (float)StanceLockSeconds))));
						break;
					case StanceStepKind.EndProcProducts:
						await buffs.EndProcProducts(client, step.Value);
						break;
				}
			}

			player.StanceLockedUntil = now.AddSeconds(StanceLockSeconds);
			logger.LogInformation("Stance: {Character} pressed {Pressed}; {Outcome}.", character.Name, pressed.Spell,
				running == pressed ? "left it" : running is { } left ? $"left {left.Spell} for it" : "entered it");
		}

		/// <summary>
		///     What retail answers a barbarian stance press with, in order. Every case ends with the 5 s lock on both
		///     stance buttons, the pressed one first.
		///     <list type="bullet">
		///         <item>
		///             No stance on: <c>CombatStance</c> cleared and set to the stance spell, <c>CombatFlags</c> 8, the
		///             stance buff. A <c>CombatFlags</c> left set by a stance that ended without a press is cleared first.
		///             [V2: Captchabarb_rogue-barbarian_login_level13-15.tshark.json fr16733]
		///             [V2: Captchabarb_rogue-barbarian_login_level20-21.tshark.json Blood Rage ended without a press at
		///             fr13429 -> fr13955 opens with 0x40E = 0]
		///             [V2: Captchabarb_rogue-barbarian_login_level29-30.tshark.json fr4309 -> fr4329 the same for Reaver,
		///             while fr4639 and fr5251, after a press left the stance, do not]
		///         </item>
		///         <item>
		///             The pressed stance on: it is left - <c>CombatStance</c> cleared, the buff ended, <c>CombatFlags</c>
		///             cleared - and nothing is entered.
		///             [V2: Captchabarb_rogue-barbarian_login_level29-30.tshark.json fr4421 -> fr4422 Reaver, fr5062 -> fr5063
		///             Blood Rage]
		///         </item>
		///         <item>
		///             The other stance on: it is left as above and the pressed one entered.
		///             [V2: Captchabarb_rogue-barbarian_login_level29-30.tshark.json fr4937 -> fr4938, fr7539 -> fr7540 Reaver
		///             to Blood Rage; fr11555 -> fr11557 Blood Rage to Reaver]
		///         </item>
		///     </list>
		///     After the locks, the stance left ends what its procs put on the player: the Blood Rage rank and the Reaver
		///     buff running at the switch.
		///     [V2: Captchabarb_rogue-barbarian_login_level29-30.tshark.json fr7540 Reaver 1093356 ended, fr11557 Blood Rage
		///     1093380 ended]
		///     Leaving a stance with no switch ends them too, by the same rule; that is not captured, because no rank was
		///     running at either captured exit.
		/// </summary>
		/// <param name="combatFlags">The <c>CombatFlags</c> word the client holds (<see cref="WorldEntity.StanceCombatFlags" />).</param>
		internal static List<StanceStep> PlanPress(BarbarianStance pressed, BarbarianStance? running, uint combatFlags)
		{
			var steps = new List<StanceStep>();
			if (running is { } on)
			{
				steps.Add(StanceStep.StatOf(CharacterStatId.CombatStance, 0));
				steps.Add(new StanceStep(StanceStepKind.EndBuff, on.Spell));
				steps.Add(StanceStep.StatOf(CharacterStatId.CombatFlags, 0));
			}
			else if (combatFlags != 0)
			{
				steps.Add(StanceStep.StatOf(CharacterStatId.CombatFlags, 0));
			}

			if (running != pressed)
			{
				steps.Add(StanceStep.StatOf(CharacterStatId.CombatStance, 0));
				steps.Add(StanceStep.StatOf(CharacterStatId.CombatStance, pressed.Spell));
				steps.Add(StanceStep.StatOf(CharacterStatId.CombatFlags, StanceCombatFlags));
				steps.Add(new StanceStep(StanceStepKind.ApplyBuff, pressed.Spell));
			}

			steps.Add(new StanceStep(StanceStepKind.Lock, pressed.Template));
			foreach (var stance in BarbarianStances)
			{
				if (stance != pressed)
					steps.Add(new StanceStep(StanceStepKind.Lock, stance.Template));
			}

			if (running is { } left)
				steps.Add(new StanceStep(StanceStepKind.EndProcProducts, left.Spell));

			return steps;
		}

		/// <summary>A barbarian stance: its buff spell and its button's ability template.</summary>
		internal readonly record struct BarbarianStance(uint Spell, uint Template);

		internal enum StanceStepKind
		{
			Stat,
			EndBuff,
			ApplyBuff,
			Lock,
			EndProcProducts
		}

		/// <summary>One record of a stance answer: a stance <c>StatIIR</c>, or a buff, lock or proc sweep by spell or template id.</summary>
		internal readonly record struct StanceStep(StanceStepKind Kind, uint Value, CharacterStatId Stat = 0)
		{
			public static StanceStep StatOf(CharacterStatId stat, uint value)
			{
				return new StanceStep(StanceStepKind.Stat, value, stat);
			}
		}

		/// <summary>
		///     The <c>CombatFlags</c> word retail sets with a stance buff, or null for a spell that is no stance. Carried
		///     as captured; the bits are not decoded.
		///     [V2: Captchabarb_rogue-barbarian_login_level13-15.tshark.json fr16733 0x40E = 8 beside 1093373]
		///     [V2: Captchabarb_rogue-barbarian_login_level29-30.tshark.json fr4639 0x40E = 8 beside 1093353]
		/// </summary>
		public static uint? CombatFlagsOf(uint spellBase)
		{
			return spellBase == BloodRage.Spell || spellBase == Reaver.Spell ? StanceCombatFlags : null;
		}

		/// <summary>The <c>CombatFlags</c> StatIIR a stance sends, on the stance records' base byte.</summary>
		public static byte[] CombatFlagsRecord(uint characterId, uint flags)
		{
			return StatCodec.Build(StatIirs.ForCharacter(characterId, (uint)CharacterStatId.CombatFlags, flags, StanceStatEnv));
		}

		// The base byte retail writes on the stance StatIIRs (fr16733: 0x00, not the 0x01 most character stats carry).
		private const byte StanceStatEnv = 0x00;

		// The CombatFlags word retail sets with either stance (fr16733, fr4639).
		private const uint StanceCombatFlags = 8;

		/// <summary>
		///     Draws the player's weapon, as retail does on the tick a mob engages them (the draw lands beside the mob's
		///     hate-list record, 212 of 323 retail draws). Nothing is sent for a weapon already drawn.
		/// </summary>
		public Task DrawWeapon(WorldEntity player)
		{
			return player.WeaponDrawn
				? Task.CompletedTask
				: SendCombatStance(player, true);
		}

		/// <summary>
		///     Sheathes the player's weapon once their last fight is over: retail sends it ~0.1 s after dropping the
		///     player's threat to 0 (Captchabarb_rogue-barbarian_create_level1-10 f4333 threat 0 -> f4378 sheathe). Nothing is sent for a sheathed
		///     weapon, nor for a dead player: their death puts the weapon away (<see cref="WeaponLostToDeath" />).
		/// </summary>
		public Task SheatheWeapon(WorldEntity player)
		{
			if (player.IsDead)
			{
				WeaponLostToDeath(player);
				return Task.CompletedTask;
			}

			return player.WeaponDrawn
				? SendCombatStance(player, false)
				: Task.CompletedTask;
		}

		/// <summary>
		///     A death puts the weapon away without a sheathe: retail follows the player's <c>LimboDeath</c> with the
		///     threat drop and never a stance <c>Transition</c> (every player death in the corpus, e.g.
		///     Captchabarb_rogue-barbarian_create_level1-10 f36877), and the first fight after the respawn is drawn
		///     afresh by the server. Sending the sheathe plays its animation on the corpse.
		/// </summary>
		public static void WeaponLostToDeath(WorldEntity player)
		{
			player.WeaponDrawn = false;
		}

		/// <summary>
		///     The combat toggle (PerformSpecialAction 0x4E2): draws a sheathed weapon and sheathes a drawn one, then
		///     restates the rating quad retail sends with every press (docs/subsystems/player-actions.md).
		/// </summary>
		public async Task ToggleWeapon(INetworkClient client)
		{
			if (simulation.PlayerWorldEntity(client) is { } player)
				await SendCombatStance(player, !player.WeaponDrawn);

			await GameWire.SendCombatRatings(client);
		}

		/// <summary>The Switch Weapons button's PerformSpecialAction selector (<c>Abilities.Slot</c> 259, ability 3675584).</summary>
		public const uint SwitchWeaponsAction = 0x103;

		/// <summary>
		///     The Switch Weapons button (PerformSpecialAction 0x103). Retail answers the press with the player's own
		///     <c>SwapAlternateEquipmentCommand</c> record - which is what makes the client trade the two sets on screen -
		///     followed by the re-stamped weapon cells, and relays the record to everyone who can see the player.
		///     [V2: Character20035170_rogue-ranger_create_level1-5 fr24704 press -> fr24705 record + three DispatchSetItemStat]
		/// </summary>
		public async Task SwitchWeapons(INetworkClient client)
		{
			if (client.Session.Character is not { } character)
				return;

			var drawn = simulation.PlayerWorldEntity(client)?.WeaponDrawn ?? false;
			var record = BehaviorControlCenterCodec.Build(BehaviorAnimations.WeaponSwap(character.Id, drawn, client.Session.Commands.Next()));
			await WorldIir.Send(client, record);
			await broadcaster.BroadcastBehaviorToViewers(client, record);
			await TradeWeaponSets(client);
		}

		/// <summary>
		///     The server's half of a weapon-set swap, shared by the button and the client's own c2s
		///     <c>SwapAlternateEquipmentCommand</c>: the two sets trade cells, each weapon cell that now holds an item gets
		///     its record id (<c>StaticInstance</c>) re-sent, and the gear aggregate is rebuilt, since the drawn weapons'
		///     stats are the ones that count.
		/// </summary>
		/// <remarks>
		///     Retail's re-stamped ids are fresh numbers from a server-wide counter. Ours are the address-derived record
		///     id (<see cref="FullCharacterRoots.RecordId" />) of the item's new cell, the value a relog's snapshot sends
		///     for it, since nothing on either side keys on it.
		/// </remarks>
		public async Task TradeWeaponSets(INetworkClient client)
		{
			var characterId = client.Session.Character.Id;
			foreach (var slot in await equipment.PersistWeaponSetSwap(client))
			{
				var recordId = (uint)FullCharacterRoots.RecordId(characterId, ContainerKind.Equipped, (ulong)slot);
				await client.SendAsync(new Rpc(GameEndpoints.LoginWorld201CSenderEndpoint, client.Endpoint(RpcInterfaces.GameCharInterfaceType), SetItemStatCodec.Method,
					SetItemStatCodec.Build(SetItemStats.StaticInstance(ContainerKind.Equipped, characterId, (uint)slot, recordId))));
			}

			await buffs.RefreshStatBonuses(client);
		}

		/// <summary>
		///     The client drew or sheathed on its own (a c2s <c>Transition</c> whose tail opens with the stance pair):
		///     remember which, so the server's own draw and sheathe follow the weapon's real state.
		/// </summary>
		public void ClientTransition(INetworkClient client, uint from, uint to)
		{
			if (simulation.PlayerWorldEntity(client) is not { } player)
				return;

			if ((from, to) == (4, 1))
				player.WeaponDrawn = true;
			else if ((from, to) == (1, 4))
				player.WeaponDrawn = false;
		}

		/// <summary>
		///     Puts the player in a race dance's stance once its cast has completed: the prepare record, then
		///     <paramref name="lockRecast" /> (the spell's <c>DispatchLockTemplate</c>, which retail sends between the
		///     two), then the stance <c>Transition</c> begin (<see cref="DanceStances" />). Only the begin is relayed:
		///     a watcher gets the cast's begin and complete and then the stance begin, never the prepare (nine foreign
		///     dancers over three captures, e.g. xxx_rogue-assassin_login_level80_20260811-1657_o f989434-989436). Leaving
		///     is the client's own <c>Transition</c>, answered by the echo-ack and relayed like any behaviour.
		/// </summary>
		public async Task EnterDance(INetworkClient client, DanceStance dance, Func<Task> lockRecast)
		{
			var character = client.Session.Character;
			// One command number for both records, as retail's pairs carry.
			var phase = client.Session.Commands.Next();

			await WorldIir.Send(client, BehaviorControlCenterCodec.Build(BehaviorAnimations.DanceStancePrepare(character.Id, dance, phase)));

			await lockRecast();

			var enter = BehaviorControlCenterCodec.Build(BehaviorAnimations.DanceStanceEnter(character.Id, dance, character.Sex, phase));
			await WorldIir.Send(client, enter);
			await broadcaster.BroadcastBehaviorToViewers(client, enter);
			logger.LogInformation("Dance: '{Name}' entered dance stance 0x{Stance:X} (action {Action}).", character.Name, dance.Stance, dance.Action);
		}

		private async Task SendCombatStance(WorldEntity player, bool draw)
		{
			if (player.Client is not { IsStopped: false } client)
				return;

			var character = client.Session.Character;
			var (mainHand, offHand) = await stats.GetEquippedWeaponCategories(character.Id);
			if (CombatStances.For(mainHand, offHand, character.Sex) is not { } pair)
			{
				// Still track the stance: the client draws for itself in a fight, and a later known loadout must not
				// sheathe a weapon the server believes is away.
				player.WeaponDrawn = draw;
				logger.LogInformation("Combat stance: no captured {Direction} animation for weapons {Main}/{Off} on a {Sex} character - not sent.", draw ? "draw" : "sheathe",
					mainHand?.ToString() ?? "none", offHand?.ToString() ?? "none", character.Sex);
				return;
			}

			// Relayed like the other stances: a weapon drawn or put away is visible on the actor.
			var record = BehaviorControlCenterCodec.Build(BehaviorAnimations.CombatStance(character.Id, draw ? pair.Draw : pair.Sheathe, client.Session.Commands.Next(), draw));
			await WorldIir.Send(client, record);
			await broadcaster.BroadcastBehaviorToViewers(client, record);
			player.WeaponDrawn = draw;
			logger.LogInformation("Combat stance: '{Name}' {Direction} the weapon.", character.Name, draw ? "drew" : "sheathed");
		}

		// How long the `Resting` channel runs. Not a number chosen here: it is the Spells row for 3164147 `Resting`
		// ("Recovering health, mana, energy, and stamina"), whose 20,500 ms cast time is exactly the 2050 centiseconds
		// retail puts in the rest behaviour record.
		private const int RestingChannelMs = 20_500;

		// The Rest ability the press names (slot 106 = ability 269272), and how long retail greys its button.
		private const uint RestAbilityTemplateId = 269272;
		private const float RestLockSeconds = 10f;

		/// <summary>
		///     The search stance: retail's answer to PerformSpecialAction 0x064 is one player-addressed
		///     BehaviorControlCenterIIR at slot <c>BehaviorId.Search</c> and nothing else - no stat change, no buff.
		/// </summary>
		/// <remarks>
		///     The client waits for that answer before the stance takes, which is why a press with no answer reads as
		///     the client having sent nothing. The animation action is the character's rather than the stance's, so it
		///     comes from a per-class map holding only the two classes a capture shows; an unmapped class logs and does
		///     nothing, as the spellweave toggle does, because a borrowed id would play another class's animation and
		///     read as working.
		/// </remarks>
		public async Task PerformSearchStance(INetworkClient client)
		{
			var character = client.Session.Character;
			if (!StartingData.SearchStanceAction.TryGetValue(character.Class, out var animAction))
			{
				logger.LogInformation("Search stance: no captured animation action for class {Class} - not answering.", character.Class);
				return;
			}

			// A stance is something other players watch you do, so the same record is relayed to everyone who can see
			// the actor. `BehaviorControlCenterIIR` is 11 of 11 broadcast in the two-client capture
			// (`--report broadcast-check`), and a search crouch nobody else sees is a player frozen upright to them.
			var searchStance = BehaviorControlCenterCodec.Build(BehaviorAnimations.SearchStance(character.Id, animAction, client.Session.Commands.Next()));
			await WorldIir.Send(client, searchStance);
			await broadcaster.BroadcastBehaviorToViewers(client, searchStance);
		}

		/// <summary>
		///     The hide stance - a toggle on one selector, so the server holds which way the next press goes.
		/// </summary>
		/// <remarks>
		///     Entering carries the shadow coverage the client itself reported a moment earlier (SetShadowCoverageIIR);
		///     leaving is the shared stand-up action, the one part of the pair that is not class-specific. The exit
		///     record's shape is taken from the two necromancer sightings (flags 8, no echoed command id); the one
		///     Herald of Xotli exit in the corpus carries flags 10 and a command id instead, on an otherwise identical
		///     8-byte-tailed record. Three sightings disagreeing two-to-one is not enough to model the difference, so
		///     the majority form is sent for both.
		/// </remarks>
		public async Task ToggleSneakHide(INetworkClient client)
		{
			var character = client.Session.Character;
			if (!StartingData.SneakHideEnterAction.TryGetValue(character.Class, out var enterAction))
			{
				logger.LogInformation("Hide stance: no captured animation action for class {Class} - not answering.", character.Class);
				return;
			}

			var entity = simulation.PlayerWorldEntity(client);
			var hidden = entity?.IsHidden ?? false;
			var phase = client.Session.Commands.Next();

			var record = hidden
				? BehaviorAnimations.SneakHideExit(character.Id, StartingData.SneakHideExitAction, phase)
				: BehaviorAnimations.SneakHideEnter(character.Id, enterAction, phase, entity?.NextBehaviorCommandId() ?? 3, entity?.ShadowCoverage ?? 100);

			// Relayed like the search stance: entering or leaving hiding is visible on the actor, and a rogue who slips
			// into the shadows only on their own screen is still standing there for everyone else.
			var stance = BehaviorControlCenterCodec.Build(record);
			await WorldIir.Send(client, stance);
			await broadcaster.BroadcastBehaviorToViewers(client, stance);
			if (entity != null)
				entity.IsHidden = !hidden;

			logger.LogInformation("Hide stance: '{Name}' {Action}.", character.Name, hidden
				? "left hiding"
				: "entered hiding");
		}

		/// <summary>
		///     Rest. Unlike search and hide this is not a stance at all: retail answers with a self-cast of the spell
		///     the client calls <c>Resting</c> - "Recovering health, mana, energy, and stamina" - on slot 4
		///     MagicAttack, with the spell row's own 20,500 ms cast time in the record.
		/// </summary>
		/// <remarks>
		///     The record is class-independent - the cast animation 177216 is shared with the Path of Asura recall -
		///     and byte-identical across four captured characters, so there is no per-class map here. The heal itself is
		///     the world tick's (<c>WorldSimulation.RestConnectedPlayers</c>), which reads the resting window set here;
		///     the window ends when the channel elapses or the client cancels it by moving.
		/// </remarks>
		public async Task PerformRestCast(INetworkClient client)
		{
			var character = client.Session.Character;
			var entity = simulation.PlayerWorldEntity(client);

			var phase = client.Session.Commands.Next();
			var record = BehaviorAnimations.RestCast(character.Id, phase);
			// A 20-second rest cast is an animation on the actor, so it is relayed like every other player behaviour.
			var restCast = BehaviorControlCenterCodec.Build(record);
			await WorldIir.Send(client, restCast);
			await broadcaster.BroadcastBehaviorToViewers(client, restCast);

			// In the same frame as the begin, retail greys the Rest button for 10 s (1-10 barbarian capture fr13330 and
			// fr55349: DispatchLockTemplate 269272, 10.0).
			await client.SendAsync(new Rpc(GameEndpoints.LoginWorld201CSenderEndpoint, client.Endpoint(RpcInterfaces.GameCharInterfaceType),
				GameCharInterfaceMethods.DispatchLockTemplate, s => s.WriteArray(LockTemplateCodec.Build(RestAbilityTemplateId, RestLockSeconds))));

			// Rest is a cast, so it has to arm the cast path's cancel state or it can never be cancelled. The client
			// ends this channel the way it ends any other: it sends the c2s cancel BCC (seq 0x0002) when the player
			// moves, and the cast service answers with retail's 0x0007 abort - but only if it finds the begin's args
			// here. Rest is answered to a `PerformSpecialAction` rather than to a c2s cast, so nothing else sets them,
			// and without them the cancel falls through to a plain echo: the client stays channeling, the bar hangs,
			// and a channeling client sends no further cast or melee at all.
			//
			// Verified against `NecroL80_..._cast-general-abilities` frames 867/921/927 - begin seq 0x0004 (phase 8,
			// activation 2050) -> c2s cancel seq 0x0002 -> s2c abort seq 0x0007, whose args are these begin args with
			// the cancel's own command id spliced in.
			client.Session.PendingCastArgs = record.Args;
			client.Session.PendingCastMode = 0; // no client command id at begin - the cancel brings its own

			if (entity == null)
				return;

			var until = DateTimeOffset.UtcNow.AddMilliseconds(RestingChannelMs);
			entity.RestingUntil = until;
			logger.LogInformation("Rest: '{Name}' began resting for {Ms} ms.", character.Name, RestingChannelMs);

			// A rest that runs its full length ends with a complete (BehaviorAnimations.RestCast, complete): 13-15
			// barbarian capture frames 6211 begin -> 6369 complete at 20.5 s, four full rests alike. Watchers get it too:
			// a level 80 conqueror capture watches another player's full rest, begin frame 345924 and complete frame
			// 346744, 20.5 s apart. Only this rest completes: one the player cancelled (CastService.Cancel clears RestingUntil) or
			// started again has moved RestingUntil on, and a cast begun since owns PendingCastArgs, so its cancel must
			// still find them.
			var complete = BehaviorControlCenterCodec.Build(BehaviorAnimations.RestCast(character.Id, phase, complete: true));
			Task.RunAfter(RestingChannelMs, () => simulation.RunInZoneOf(entity, async () =>
			{
				if (entity.RestingUntil != until || simulation.PlayerWorldEntity(client) != entity
				    || !ReferenceEquals(client.Session.PendingCastArgs, record.Args))
					return;

				entity.RestingUntil = null;
				client.Session.PendingCastArgs = null!;
				await WorldIir.Send(client, complete);
				await broadcaster.BroadcastBehaviorToViewers(client, complete);
			}), logger);
		}
	}
}
