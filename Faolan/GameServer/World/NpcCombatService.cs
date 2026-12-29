using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Network.Constants;
using Faolan.GameServer.Combat;
using Faolan.GameServer.Wire;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     An NPC hitting a player: the melee swing, the spell cast, the damage each lands, and the mount a battering
	///     throws the rider off.
	/// </summary>
	/// <remarks>
	///     It answers "what does an aggroed creature do to its target", as against <see cref="CombatService" />'s
	///     player-initiated half and <see cref="WorldSimulation" />'s "what is in the world this tick". It reaches
	///     nothing of the world model - both entries are handed the attacker and the victim by the tick that resolved
	///     them - so it holds neither the simulation nor the registry. Its outbound port is bound at
	///     <see cref="WorldSimulation.Start" />, as its siblings' are.
	/// </remarks>
	public sealed class NpcCombatService
	{
		// When the client takes an attack record's damage off the health bar: about 0.6 s into a melee swing, and a shot's
		// activation time.
		private static readonly TimeSpan SwingHitFrame = TimeSpan.FromSeconds(0.6);
		private static readonly TimeSpan ShotHitFrame = TimeSpan.FromSeconds(0.81);

		private readonly BuffTickService _buffTicks;
		private readonly ILogger _logger;

		private IWorldOutbound _output = null!;

		public NpcCombatService(BuffTickService buffTicks, ILogger logger)
		{
			_buffTicks = buffTicks;
			_logger = logger;
		}

		/// <summary>Binds the outbound port. Called from <see cref="WorldSimulation.Start" />, once.</summary>
		public void BindOutbound(IWorldOutbound output)
		{
			_output = output;
		}

		/// <summary>
		///     A pet's swing at the mob it is assisting its owner against: the swing for every player who has the pet
		///     streamed, then the hit, credited to the owner.
		/// </summary>
		/// <remarks>
		///     The damage is the NPC curve at the pet's level against the mob's. In a level 5-10 bear shaman capture a
		///     necromancer's Mutilators land 838 hits on mobs of that band, a median of 4.15 health a hit (415 on the wire,
		///     0.41 to 21.7), about what the curve gives a pet of that level. A pet with no level of its
		///     own takes its owner's. A swing is a plain one: the captured pet swings carry no combo.
		/// </remarks>
		public async Task ApplyPetAttack(WorldEntity pet, WorldEntity target, WorldEntity owner, IEnumerable<WorldEntity> viewers)
		{
			if (owner.Client is not { } ownerClient || target.IsDead)
				return;

			var level = pet.Level > 0
				? pet.Level
				: (uint)(ownerClient.Session.Character?.Level ?? 1);
			var damage = CombatResolver.ResolveNpcAttackDamage(level, target.Level);
			var direction = CombatShieldRose.RollSwingDirection(Random.Shared);
			var counter = ++pet.AttackSwingCounter;
			foreach (var viewer in viewers)
				if (viewer.Client != null && viewer.Knowledge.Known.Contains(pet.Handle))
					await _output.SendPetAttackAnimation(viewer.Client, pet.Handle, target.Handle, damage, counter, direction, pet.Swing);

			await _output.ApplyPetHit(ownerClient, target.Handle, pet.Handle, (int)damage);
		}

		/// <summary>
		///     Applies an aggroed NPC's swing to the target player: play the attack-animation ack, then reduce the
		///     player's live vitals and push the update that drops their health bar.
		/// </summary>
		public async Task ApplyNpcAttack(WorldEntity npc, WorldEntity target)
		{
			// A swing the tick queued before the mob's execution began must not land: its ack would play an attack on
			// the passive half of the paired animation (the tick itself skips a mob under execution).
			if (npc.BeingExecuted || npc.Vitals is { IsDead: true })
				return;

			var client = target.Client;
			var character = client.Session.Character;
			if (character == null)
				return;

			var vitals = target!.Vitals ??= EntityVitals.FromCharacter(character, target.GearBonuses, target.ClassBase);
			if (vitals.IsDead)
				return;

			await TakeWeaponFor(npc, target, record => _output.SendNpcWeaponChange(client!, npc.Handle, record));
			var shoots = npc.RangedAttacker && !npc.SidearmDrawn;

			// The NPC's swing is physical, so the player's worn-gear armour rating mitigates it. Level and Strength are
			// part of the client's own curve - it normalises armour against a per-level target and adds Strength at
			// 0.1 per point above 10 - so both are passed rather than mitigating on the raw rating alone. The curve
			// wants the attribute at the x10 wire scale, its (attribute - 10) / 10 term converting back to display
			// units, hence AttributeWireScore rather than the display score.
			var swing = Math.Max(1, (int)CombatResolver.ResolveNpcAttackDamage(npc.Level, character.Level, npc.RangedAttacker, npc.SidearmDrawn) * (npc.Kit?.SwingPercent ?? 100) / 100);
			var damage = CombatResolver.ApplyPhysicalMitigation(swing, target.ArmorRating, character.Level,
				target.AttributeWireScore(CharacterStatId.Strength));
			// The player's shield rose applies in PvE. The direction is the zone the mob swings from - the same five
			// the player's own direction abilities pick - not where the mob is standing. A player defender takes the
			// gentler Combat_PvP* column, matching CombatService's rule, and it is applied after armour, as the
			// player-swing path does.
			//
			// The direction is drawn once and spent twice: it is on the wire, since the hit result's type word is the
			// direction, so the ack below must state the same zone the mitigation charged for. The mitigation sees
			// only the guard arc (three), the wire gets the full zone (five), which is why the draw is the zone and
			// the arc falls out of it.
			var direction = CombatShieldRose.RollSwingDirection(Random.Shared);
			damage = npc.Kit?.SwingDamage ?? (int)CombatShieldRose.ApplyArcMitigation((uint)damage, target.ShieldDistribution, CombatShieldRose.ArcOf(direction), playerVersusPlayer: true);
			// Play the NPC's swing animation before the health move lands, so the hit reads as swing then damage. It is
			// also what lowers the player's own health bar, at its hit frame. The swing always plays: a
			// godmode target still sees the mob attack, it simply takes no damage.
			//
			// Retail puts a combo on 427 of 1,504 captured NPC melee acks, so a mob combos on some swings and swings
			// plain on the rest. Rolled per swing rather than cycled, because the corpus shows no ordering - a mob
			// alternates its generic and class combos with plain hits in no pattern. A combo id of 0 is a plain swing.
			// When it does combo, a mob whose weapon answers its archetype swings a class row about as often as its
			// generic one (the corpus splits 92/65 over the two wired weapons). The rank is drawn from the rows its
			// level allows: retail's level-75 mobs still swing the rank-1 row, so there is no highest-wins rule.
			//
			// A shot takes the other branch entirely: there is no combo_npc_generic_bow row, so an archer either
			// carries a ranger row or swings plain, at the lower rate retail shows for ranged - 13.6% against melee's
			// 28.4%.
			var classCombo = npc.ClassComboIds.Length > 0
				? npc.ClassComboIds[Random.Shared.Next(npc.ClassComboIds.Length)]
				: 0;

			uint comboId;
			if (npc.SidearmDrawn)
			{
				comboId = npc.Sidearm!.ComboId != 0 && Random.Shared.NextDouble() < NpcWeapon.MeleeComboShare
					? npc.Sidearm.ComboId
					: 0;
			}
			else if (npc.RangedAttacker)
			{
				comboId = classCombo != 0 && Random.Shared.NextDouble() < NpcWeapon.RangedComboShare
					? classCombo
					: 0;
			}
			else
			{
				comboId = npc.MeleeComboId != 0 && Random.Shared.NextDouble() < NpcWeapon.MeleeComboShare
					? npc.MeleeComboId
					: 0;
				if (comboId != 0 && classCombo != 0 && Random.Shared.NextDouble() < NpcWeapon.ClassComboShare)
					comboId = classCombo;
			}

			await _output.SendNpcAttackAnimation(client!, npc.Handle, (uint)damage, ++npc.AttackSwingCounter, direction, comboId, SwingInHand(npc));

			if (target.GodMode) // the NPC swings and aggros normally, but the hit deals no damage
				return;

			target.LastAttackerHandle = npc.Handle; // attribute the death to this mob rather than to the player
			target.LastCombatAt = DateTimeOffset.UtcNow; // taking damage puts the player in combat, halting regen
			// The attack record above carries the damage and the client takes it off its own bar at the hit frame, so neither
			// an absolute health nor a health StatDamageIIR goes with it: either would count the hit twice. Retail's health
			// StatDamageIIR near a swing is another hit, with other damage (1,782 of 1,783 in the captures of characters
			// below level 80). Only a killing hit is pushed.
			vitals.ApplySwingHit(damage, DateTimeOffset.UtcNow, shoots ? ShotHitFrame : SwingHitFrame);
			await _output.SendDamageNumber(client!, target.Handle, npc.Handle, (uint)damage); // the floating hit number
			if (vitals.IsDead)
				await _output.PushVitals(client!, vitals);
			await LeaveSwingEffect(npc, target);
			await ThrowFromMountIfBattered(target, damage);

			if (vitals.IsDead)
				_logger.LogInformation("Combat: {Player} was killed by {NpcTemplate}.", character.Name, npc.Name);
		}

		private static NpcSwing SwingInHand(WorldEntity npc)
		{
			return npc.SidearmDrawn
				? npc.Sidearm!.Swing
				: npc.RangedAttacker
					? NpcSwing.Ranged
					: npc.Swing;
		}

		/// <summary>
		///     Has an archer take the weapon its next attack needs: its sidearm (or its fists) on a target within melee reach,
		///     its bow on one beyond it. The change is sent right before the attack.
		/// </summary>
		/// <remarks>
		///     Retail decides it at the attack, not as the target steps in or out: the change and the attack go out in the
		///     same instant, and it costs no extra time. Reach is the melee mobs' own in both directions, with no margin, and
		///     the archer stands where it is. [V2: 20,779 bow-carrier spawns over 324 captures; <c>--report npc-weapon-swap</c>]
		///     <para>
		///         Its damage keeps the archer's scale, less <see cref="CombatResolver.SidearmDamagePercent" />: it does not hit
		///         like a melee mob of its level.
		///     </para>
		/// </remarks>
		private static async Task TakeWeaponFor(WorldEntity npc, WorldEntity target, Func<byte[], Task> send)
		{
			if (npc.Sidearm == null)
				return;

			var dx = target.Position.X - npc.Position.X;
			var dz = target.Position.Z - npc.Position.Z;
			var inReach = dx * dx + dz * dz <= WorldState.NpcMeleeRange * WorldState.NpcMeleeRange
			              && MathF.Abs(target.Position.Y - npc.Position.Y) <= WorldState.NpcMeleeVerticalReach;
			foreach (var record in NpcSidearm.Change(npc, inReach))
				await send(record);
		}

		// The effect a landed swing leaves, then its immunity, unless the player still carries that.
		private async Task LeaveSwingEffect(WorldEntity npc, WorldEntity target)
		{
			if (npc.Kit?.SwingLeaves is not { } left || target.Vitals is { IsDead: true })
				return;

			var immunity = MagicBuffIds.WireIdOf(left.ImmunitySpellBaseId, MagicBuffIds.FormApply);
			if (target.ActiveBuffs.ContainsKey(immunity))
				return;

			var effect = MagicBuffIds.WireIdOf(left.SpellBaseId, MagicBuffIds.FormApply);
			await _output.SendSpellApplication(target.Client!, target.Handle, npc.Handle, effect, left.DurationCentiseconds);
			await _output.SendSpellApplication(target.Client!, target.Handle, npc.Handle, immunity, left.ImmunityCentiseconds);
			var now = DateTimeOffset.UtcNow;
			target.ActiveBuffs[effect] = new ActiveBuff(effect, npc.Handle, now, left.DurationCentiseconds / 100f);
			target.ActiveBuffs[immunity] = new ActiveBuff(immunity, npc.Handle, now, left.ImmunityCentiseconds / 100f);
		}

		/// <summary>
		///     A creature's swing at a player's pet: the swing and the hit for every player who has them streamed, and the
		///     pet's death when the hit empties it.
		/// </summary>
		/// <remarks>
		///     Retail's creatures do strike pets: 1,015 captured spell hits and 46 swings land on one, and 1,030 pets die.
		///     The damage is the NPC curve against the pet's level, as a pet's own swing is (<see cref="ApplyPetAttack" />).
		///     A caster's single spell (<see cref="ApplyNpcCast" />) is a plain swing here, since its debuff is tracked on
		///     players only; a kit's casts land on a pet as they do on a player.
		/// </remarks>
		public async Task ApplyNpcAttackOnPet(WorldEntity npc, WorldEntity pet, IReadOnlyList<WorldEntity> nearby)
		{
			if (npc.BeingExecuted || npc.IsDead || pet.Vitals is not { IsDead: false } vitals)
				return;

			await TakeWeaponFor(npc, pet, record => SendToViewers(npc, nearby, record));
			var damage = CombatResolver.ResolveNpcAttackDamage(npc.Level, PetLevel(pet, nearby), npc.RangedAttacker, npc.SidearmDrawn);
			var direction = CombatShieldRose.RollSwingDirection(Random.Shared);
			var counter = ++npc.AttackSwingCounter;
			foreach (var viewer in nearby)
				if (viewer.Client is { } client && viewer.Knowledge.Known.Contains(npc.Handle))
					await _output.SendPetAttackAnimation(client, npc.Handle, pet.Handle, damage, counter, direction, SwingInHand(npc));

			pet.LastCombatAt = DateTimeOffset.UtcNow;
			vitals.ApplyHealthDelta(-(int)damage);
			foreach (var viewer in nearby)
			{
				if (viewer.Client is not { } client || !viewer.Knowledge.Known.Contains(pet.Handle))
					continue;

				await _output.SendDamageNumber(client, pet.Handle, npc.Handle, damage);
				await GameWire.SendStatUpdate(client, vitals.ToCurrentsBlock(), pet.Handle);
			}

			if (vitals.IsDead)
				await KillCreature(pet, npc, nearby);
		}

		// A pet with no level of its own takes its owner's.
		private static uint PetLevel(WorldEntity pet, IReadOnlyList<WorldEntity> nearby)
		{
			return pet.Level > 0
				? pet.Level
				: Math.Max(1, OwnerOf(pet, nearby)?.Level ?? 1);
		}

		private static WorldEntity? OwnerOf(WorldEntity pet, IReadOnlyList<WorldEntity> nearby)
		{
			return pet.OwnerHandle is { } owner ? nearby.FirstOrDefault(p => p.IsPlayer && p.Handle == owner) : null;
		}

		/// <summary>
		///     A creature dying to another creature. No player killed it, so it gives no experience and drops no bag, and its
		///     corpse fades as any other.
		/// </summary>
		/// <remarks>
		///     A pet's owner is first told it is no longer theirs, which takes it off the pet bar: 67 of 96 captured deaths
		///     of the capturing player's own pet carry the <c>PetIIR</c> remove, mostly within four frames before the death.
		/// </remarks>
		private async Task KillCreature(WorldEntity victim, WorldEntity killer, IReadOnlyList<WorldEntity> nearby)
		{
			if (OwnerOf(victim, nearby) is { Client: { } ownerClient } owner)
				await WorldIir.Send(ownerClient, PetCodec.Build(PetBindings.Remove(owner.Handle, victim.Handle)));

			victim.DropsNoLoot = true;
			victim.MarkDead();
			await _buffTicks.EndBuffsOnDeath(victim);
			await _output.BroadcastNpcDeath(victim);
			_logger.LogInformation("Combat: {Victim} 0x{Handle:X8} was killed by {Killer}.", victim.Name, victim.Handle, killer.Name);
		}

		/// <summary>
		///     Retail throws a rider off their mount under fire: a mounted player who soaks enough damage gets the ride
		///     buff's end-twin without pressing anything.
		/// </summary>
		/// <remarks>
		///     The damage accumulates on the entity rather than testing a single hit, because the corpus rules a
		///     per-hit threshold out - a 200,496 hit leaves the rider seated while a 10,944 one throws them - so a
		///     running meter is the shape that survives the evidence. Its ceiling,
		///     <c>MountCatalog.ThrowOffDamage</c>, is a placeholder.
		/// </remarks>
		private async Task ThrowFromMountIfBattered(WorldEntity target, int damage)
		{
			if (!target.IsMounted || damage <= 0)
				return;

			target.MountDamageTaken += damage;
			if (target.MountDamageTaken < MountCatalog.ThrowOffDamage)
				return;

			_logger.LogInformation("Mount: {Player} was thrown from their mount after {Damage} damage.", target.Client?.Session.Character?.Name, target.MountDamageTaken);
			await _output.SendDismount(target.Client!);
		}

		/// <summary>
		///     A creature starts its kit's cast attack (<see cref="CreatureCastAttack" />): the <c>Magic:Attack</c> begin,
		///     to every player who can see the caster. The damage waits for <see cref="CompleteCastAttack" />.
		/// </summary>
		/// <remarks>
		///     Every player near a caster sees its casts: a raid capture's client is sent the begin and complete of every
		///     boss cast, whoever it is aimed at. A cast on the caster itself names the caster as its target.
		/// </remarks>
		/// <param name="nearby">The players in the caster's interest range; those who know its handle are sent the record.</param>
		public async Task BeginCastAttack(WorldEntity npc, WorldEntity target, IReadOnlyList<WorldEntity> nearby)
		{
			if (npc.CastInFlight is not { } inFlight)
				return;

			await SendCastPhase(npc, target, nearby, inFlight, NpcCastPhase.Begin);
		}

		/// <summary>
		///     A creature's cast attack is called off before it lands: the <c>Magic:Attack</c> abort, which closes the
		///     cast on every client that was sent its begin.
		/// </summary>
		public async Task AbortCastAttack(WorldEntity npc, WorldEntity target, IReadOnlyList<WorldEntity> nearby)
		{
			if (npc.CastResolved is not { } called)
				return;

			await SendCastPhase(npc, target, nearby, called, NpcCastPhase.Abort);
		}

		/// <summary>
		///     A creature's cast attack lands: the <c>Magic:Attack</c> complete to every viewer, then the health record
		///     naming the ability on each player it hits.
		/// </summary>
		/// <remarks>
		///     Retail sends exactly those two records for a Poison Spit hit and no <c>DamageResultIIR</c>, so no floating
		///     number is pushed here. A cast with a measured <see cref="CreatureCastAttack.Damage" /> deals that; any
		///     other deals the melee-scaled NPC damage mitigated as magic, the interim <see cref="ApplyNpcCast" /> uses.
		///     A cast with an <see cref="CreatureCastAttack.Area" /> hits every living player within it; any other hits its
		///     target, and a cast on the caster itself with no area hits no one unless it
		///     <see cref="CreatureCastAttack.LandsOnTarget" />.
		/// </remarks>
		public async Task CompleteCastAttack(WorldEntity npc, WorldEntity target, IReadOnlyList<WorldEntity> nearby)
		{
			if (npc.CastResolved is not { } landed || npc.IsDead)
				return;

			var cast = landed.Cast;
			if (cast.AtSpot == null)
				await SendCastPhase(npc, target, nearby, landed, NpcCastPhase.Complete);

			if (cast.BuffCentiseconds > 0)
			{
				var replaces = npc.SelfBuff != null;
				npc.SelfBuff = new SelfBuff(cast.SpellBaseId, cast.BuffCentiseconds, ServerUptimeClock.Milliseconds) { Shields = cast.Shields };
				foreach (var record in SelfBuffRecords(npc, npc.SelfBuff, replaces))
					await SendToViewers(npc, nearby, record);
				await SendToViewers(npc, nearby, IdleRoutineRecords.ManaRecord(npc));
				if (cast.BuffPulse is { } pulse)
					npc.BuffPulses = (pulse, (int)(cast.BuffCentiseconds / 100.0 / pulse.CycleSeconds), pulse.CycleSeconds);
			}

			if (cast.Execution is { } finisher)
			{
				await MarkForExecution(npc, target, cast, finisher, nearby);
				return;
			}

			foreach (var victim in Victims(npc, target, nearby, cast).ToList())
			{
				await LandCastHit(npc, victim, cast, nearby);
				await LandDebuff(npc, victim, cast);
			}

			if (cast.EndsWith is { } end)
				await EndByOwnCast(npc, target, end, nearby);
		}

		// The cast a rite's landing kills its caster with, in retail's order: its begin and complete, the health record
		// that empties the caster, its abort, then the death. The kill is credited to the player the creature was
		// fighting, or to the nearest one when it was fighting a pet; with no player there nobody is credited.
		private async Task EndByOwnCast(WorldEntity npc, WorldEntity target, CreatureCastAttack end, IReadOnlyList<WorldEntity> nearby)
		{
			var cast = new PendingCast(npc.Handle, ++npc.AttackSwingCounter, end);
			await SendCastPhase(npc, target, nearby, cast, NpcCastPhase.Begin);
			await SendCastPhase(npc, target, nearby, cast, NpcCastPhase.Complete);

			var record = StatDamageCodec.Build(StatDamages.CreatureOwnDeath(npc.Handle, npc.Vitals?.MaxHealth * 100L ?? 0, end.SpellBaseId, npc.Level));
			await SendToViewers(npc, nearby, record);
			await SendCastPhase(npc, target, nearby, cast, NpcCastPhase.Closed);

			npc.Vitals?.ApplyHealthDelta(-(int)npc.Vitals.Health);
			var credited = target.Client ?? nearby.Where(p => p.Client != null).MinBy(p => WorldState.HorizontalDistance(p.Position, npc.Position))?.Client;
			if (credited != null)
				await _output.CreditCreatureDeath(credited, npc, "its own rite");
			else
				await KillCreature(npc, npc, nearby);
		}

		/// <summary>
		///     One of the casts a creature makes at every player at once (<see cref="CreatureCastAttack.EachPlayer" />): its
		///     begin, its complete and its hit, before the next player's.
		/// </summary>
		public async Task CastAtOnce(WorldEntity npc, WorldEntity target, PendingCast cast, IReadOnlyList<WorldEntity> nearby)
		{
			if (npc.IsDead)
				return;

			await SendCastPhase(npc, target, nearby, cast, NpcCastPhase.Begin);
			await SendCastPhase(npc, target, nearby, cast, NpcCastPhase.Complete);
			await LandCastHit(npc, target, cast.Cast, nearby);
		}

		/// <summary>
		///     A mark landing (<see cref="CreatureCastAttack.Execution" />): its debuff from the caster on its target, and
		///     the finisher's swing beginning at once, carrying the hit the strike will land. No health record goes out
		///     for the mark; the world tick has the caster strike once it is on its target.
		/// </summary>
		private static async Task MarkForExecution(WorldEntity npc, WorldEntity victim, CreatureCastAttack mark, CastExecution finisher, IReadOnlyList<WorldEntity> nearby)
		{
			var debuff = MarkRecord(victim.Handle, npc.Handle, mark, npc.Level, victim.Level, ServerUptimeClock.ExpiryFromNow(finisher.MarkCentiseconds * 10UL));
			await SendToViewers(victim, nearby, debuff);
			// Retail decides at the swing whether it kills: a fatal swing names its finisher, any other is the combo's step.
			uint? position = victim.Vitals is { } vitals && vitals.Health <= finisher.Damage && !victim.GodMode
				? (uint)Random.Shared.Next(1, finisher.FatalTimings.Count + 1)
				: null;
			if (npc.Execution is { } owed)
				owed.Fatal = position != null;
			await SendToViewers(npc, nearby, FinisherSwingRecord(npc.Handle, victim.Handle, finisher, finisher.Damage, ++npc.AttackSwingCounter, position));
		}

		/// <summary>
		///     The finisher strikes (<see cref="CastExecution" />): its melee hit on the marked target, to every player
		///     who can see it. As it kills, the mark ends, the target dies, and the caster of a fatal swing takes its
		///     Fatality, in retail's order; a target it leaves standing keeps the mark until it runs out (<see cref="LapseExecution" />).
		/// </summary>
		/// <remarks>
		///     Retail ends the Fatality a tenth of a second after it lands; here the end follows it at once.
		/// </remarks>
		public async Task StrikeExecution(WorldEntity npc, WorldEntity victim, IReadOnlyList<WorldEntity> nearby)
		{
			if (npc.IsDead || npc.Execution?.Finisher is not { } finisher || victim.Vitals is { IsDead: true })
				return;

			var hit = StrikeRecord(victim.Handle, npc.Handle, finisher, finisher.Damage);
			var vitals = victim.IsPlayer && victim.Client?.Session.Character is { } character
				? victim.Vitals ??= EntityVitals.FromCharacter(character, victim.GearBonuses, victim.ClassBase)
				: victim.Vitals;
			if (vitals == null || victim.GodMode)
			{
				await SendToViewers(victim, nearby, hit);
				return;
			}

			if (victim.IsPlayer)
			{
				victim.LastAttackerHandle = npc.Handle;
				victim.LastCombatAt = DateTimeOffset.UtcNow;
			}

			vitals.ApplyHealthDelta(-finisher.Damage);
			if (!vitals.IsDead)
			{
				await SendToViewers(victim, nearby, hit);
				if (victim.Client is { } survivor)
					await _output.PushVitals(survivor, vitals);
				return;
			}

			await SendToViewers(victim, nearby, BuffEndRecord(victim.Handle, npc.Handle, MarkSpellOf(npc)));
			if (victim.IsPlayer)
			{
				await _output.PushVitals(victim.Client!, vitals);
				_logger.LogInformation("Combat: {Player} was executed by {Npc}.", victim.Name, npc.Name);
			}
			else
			{
				await KillCreature(victim, npc, nearby);
			}

			// A target that weakened between a step swing and its strike dies to a plain hit: the Fatality belongs to the
			// swing that announced it.
			var fatal = npc.Execution.Fatal;
			if (fatal)
				await SendToViewers(npc, nearby, FatalityRecord(npc.Handle, finisher, npc.Level, ServerUptimeClock.ExpiryFromNow(finisher.FatalityCentiseconds * 10UL)));
			await SendToViewers(victim, nearby, hit);
			if (fatal)
				await SendToViewers(npc, nearby, BuffEndRecord(npc.Handle, npc.Handle, finisher.FatalitySpellId));
		}

		/// <summary>A mark that ran out, or whose target died or left before the finisher struck: the mark's end.</summary>
		public static Task LapseExecution(WorldEntity npc, WorldEntity victim, IReadOnlyList<WorldEntity> nearby)
		{
			return SendToViewers(victim, nearby, BuffEndRecord(victim.Handle, npc.Handle, MarkSpellOf(npc)));
		}

		/// <summary>The mark's debuff on <paramref name="victim" /> from <paramref name="npc" />; see <see cref="MarkForExecution" />.</summary>
		internal static byte[] MarkRecord(uint victim, uint npc, CreatureCastAttack mark, uint casterLevel, uint targetLevel, ulong expiryStamp)
		{
			var data = MagicBuffDatas.Apply(mark.SpellBaseId, mark.Execution!.MarkCentiseconds, expiryStamp, casterLevel, casterIsPlayer: false, targetLevel);
			var descriptor = (uint[])data.Descriptor.Clone();
			descriptor[4] = MarkDescriptorWord4;
			return MagicBuffCodec.Build(new MagicBuffIIR(victim, 0x00, mark.SpellBaseId, MagicBuffIds.FormApply, npc, MagicBuffDataCodec.Build(data with { Descriptor = descriptor })));
		}

		// Descriptor[4] of the mark's apply: 1 on all 113 captured marks, on players and Prisoners alike, where the
		// Fatality's and a plain cast's carry 0. What it states is not decoded.
		private const uint MarkDescriptorWord4 = 1;

		/// <summary>
		///     The finisher's swing: the caster's melee begin on its swing animation and combo, carrying the hit the
		///     strike lands. A <paramref name="finisherPosition" /> makes it the fatal swing naming that finisher of the
		///     group, at that finisher's timing; null makes it the step a target survives.
		/// </summary>
		internal static byte[] FinisherSwingRecord(uint npc, uint victim, CastExecution finisher, double damage, uint swingCounter, uint? finisherPosition)
		{
			var timing = finisherPosition is { } p ? finisher.FatalTimings[(int)p - 1] : finisher.SurvivedTiming;
			return BehaviorControlCenterCodec.Build(BehaviorAnimations.NpcAttackAck(npc, victim, (uint)Math.Round(damage * 100), finisher.SwingActionId, swingCounter,
				BehaviorAnimations.NpcMeleeAckSeq, BehaviorId.CombatMelee, FinisherFlags, timing.Recharge, timing.Activation, FinisherResultType, resultK2: FinisherResultK2,
				comboId: finisher.ComboId, fatality: finisherPosition is { } position ? new BehaviorAcks.FatalityMark(finisher.FatalityGroupId, position) : null,
				finisherStep: finisherPosition == null));
		}

		/// <summary>The strike's melee hit, which names no spell [V2: the White Sands world boss capture, frame 6229].</summary>
		internal static byte[] StrikeRecord(uint victim, uint npc, CastExecution finisher, double damage)
		{
			return DamageResultCodec.Build(victim, npc, (uint)Math.Round(damage * 100), finisher.School);
		}

		/// <summary>The Fatality the caster puts on itself as the strike kills.</summary>
		internal static byte[] FatalityRecord(uint npc, CastExecution finisher, uint level, ulong expiryStamp)
		{
			return MagicBuffCodec.Build(new MagicBuffIIR(npc, 0x00, finisher.FatalitySpellId, MagicBuffIds.FormApply, npc,
				MagicBuffDataCodec.Build(MagicBuffDatas.Apply(finisher.FatalitySpellId, finisher.FatalityCentiseconds, expiryStamp, level, casterIsPlayer: false))));
		}

		/// <summary>
		///     A creature's own buff going on: the end of the one it <paramref name="replaces" />, as retail sends when the
		///     pull renews an immunity still running, then the apply. [V3: ThothAmonIdleTests.ThePullsImmunity_RenewsHisBuff]
		/// </summary>
		internal static IReadOnlyList<byte[]> SelfBuffRecords(WorldEntity npc, SelfBuff buff, bool replaces)
		{
			var apply = buff.ApplyRecord(npc.Handle, npc.Level);
			return replaces ? [BuffEndRecord(npc.Handle, npc.Handle, buff.SpellBaseId), apply] : [apply];
		}

		/// <summary>The end of <paramref name="spellBaseId" />'s buff on <paramref name="applyTo" />, naming its caster.</summary>
		internal static byte[] BuffEndRecord(uint applyTo, uint applyFrom, uint spellBaseId)
		{
			return MagicBuffCodec.Build(new MagicBuffIIR(applyTo, 0x00, spellBaseId, MagicBuffIds.FormEnd, applyFrom, []));
		}

		// What every one of the 114 captured finisher swings carries: flags 8, result type 0xCA and closing word 1
		// [V2: the White Sands world boss captures; CreatureKits.ExecutionersFinisher].
		private const uint FinisherFlags = 8;
		private const byte FinisherResultType = 0xCA;
		private const uint FinisherResultK2 = 1;

		// The spell of the mark that set the creature's finisher going.
		private static uint MarkSpellOf(WorldEntity npc)
		{
			return npc.Kit?.Casts.FirstOrDefault(c => c.Execution != null)?.SpellBaseId ?? 0;
		}

		// One record to the victim's own client and every player who has its handle streamed.
		private static async Task SendToViewers(WorldEntity subject, IReadOnlyList<WorldEntity> nearby, byte[] record)
		{
			var sent = new HashSet<uint>();
			foreach (var viewer in nearby.Prepend(subject))
			{
				if (viewer.Client is not { } client || !sent.Add(viewer.Handle))
					continue;
				if (!ReferenceEquals(viewer, subject) && !viewer.Knowledge.Known.Contains(subject.Handle))
					continue;

				await WorldIir.Send(client, record);
			}
		}

		/// <summary>One step of a creature's idle routine (<see cref="CreatureKit.Idle" />), to every player who can see it.</summary>
		public static async Task SendIdleStep(WorldEntity npc, IdleStep step, IReadOnlyList<WorldEntity> nearby)
		{
			if (npc.Kit?.Idle is not { } routine)
				return;

			foreach (var record in IdleRoutineRecords.For(npc, routine, step, GameActionInstanceId.Next))
				await SendToViewers(npc, nearby, record);
		}

		/// <summary>
		///     A creature's aura landing (<see cref="CreatureKit.Aura" />): its health record on every living player within
		///     the aura's radius, with no cast record.
		/// </summary>
		public async Task PulseAura(WorldEntity npc, IReadOnlyList<WorldEntity> nearby)
		{
			if (npc.Kit?.Aura is { } aura)
				await Pulse(npc, aura, nearby);
		}

		/// <summary>One pulse of the buff a creature's cast has put on it (<see cref="CreatureCastAttack.BuffPulse" />).</summary>
		public async Task PulseBuff(WorldEntity npc, IReadOnlyList<WorldEntity> nearby)
		{
			if (npc.Kit?.Casts.FirstOrDefault(c => c.SpellBaseId == npc.SelfBuff?.SpellBaseId)?.BuffPulse is { } pulse)
				await Pulse(npc, pulse, nearby);
		}

		/// <summary>One pulse of the cast a creature is channelling (<see cref="CreatureCastAttack.ChannelPulse" />).</summary>
		public async Task PulseChannel(WorldEntity npc, IReadOnlyList<WorldEntity> nearby)
		{
			if ((npc.CastInFlight ?? npc.CastResolved) is not { Cast.ChannelPulse: { } pulse } channel || npc.IsDead)
				return;

			if (pulse.Area > 0)
				await Pulse(npc, pulse, nearby);
			else if (nearby.FirstOrDefault(p => p.Handle == channel.TargetHandle) is { Vitals: not { IsDead: true } } target)
				await LandCastHit(npc, target, pulse, nearby);
		}

		private async Task Pulse(WorldEntity npc, CreatureCastAttack aura, IReadOnlyList<WorldEntity> nearby)
		{
			if (npc.IsDead)
				return;

			var victims = nearby.Where(p => p.IsPlayer && p.Vitals is not { IsDead: true } && !p.IsUnder(npc) && WorldState.HorizontalDistance(p.Position, npc.Position) <= aura.Area)
				.OrderBy(p => WorldState.HorizontalDistance(p.Position, npc.Position))
				.Take(aura.MaxTargets ?? int.MaxValue)
				.ToList();
			foreach (var victim in victims)
			{
				await LandCastHit(npc, victim, aura, nearby);
				await LandDrain(npc, victim, aura);
				await LandDebuff(npc, victim, aura);
			}
		}

		/// <summary>Who a landed cast hits; see <see cref="CompleteCastAttack" />.</summary>
		internal static IEnumerable<WorldEntity> Victims(WorldEntity npc, WorldEntity target, IReadOnlyList<WorldEntity> nearby, CreatureCastAttack cast)
		{
			var roundCaster = cast is { OnSelf: true, LandsOnTarget: false };
			if (cast.Area <= 0)
				return roundCaster ? [] : [target];

			// Players and their pets, and the performers of the ritual that brought this creature in: 658 of the 913
			// captured hits on a pet landed on others too. The Black Dragon's flames kill the Dragon Cultists round it and
			// touch no other creature, the pets and guards beside them included, so a world boss is handed no pets
			// (WorldSimulation.CastVictimsInReach).
			var centre = cast.AreaCenter ?? (roundCaster ? npc.Position : target.Position);
			return nearby.Where(p => (p.IsPlayer || p.IsCombatPet || p.RitualFor == npc.Handle) && p.Vitals is not { IsDead: true } && !p.IsUnder(npc) && WorldState.HorizontalDistance(p.Position, centre) <= cast.Area
			                         && (!cast.Behind || IsBehind(npc, target, p)));
		}

		// Behind the caster: on the far side of it from the player it is turned to.
		private static bool IsBehind(WorldEntity npc, WorldEntity faced, WorldEntity player)
		{
			var ahead = faced.Position - npc.Position;
			var to = player.Position - npc.Position;
			return ahead.X * to.X + ahead.Z * to.Z < 0;
		}

		/// <summary>
		///     A landed cast's hit on a creature: the health it takes, to every player who can see it, and its death when the
		///     hit empties it (<see cref="KillCreature" />). A cast with no damage of its own deals a pet what a swing would,
		///     and any other creature nothing. The captured cultists take no other record for a hit [V2: the Tarantia world boss capture, frame 46762].
		/// </summary>
		private async Task LandCastHitOnNpc(WorldEntity npc, WorldEntity victim, CreatureCastAttack cast, IReadOnlyList<WorldEntity> nearby)
		{
			var damage = cast.Damage ?? (victim.IsCombatPet ? (int)CombatResolver.ResolveNpcAttackDamage(npc.Level, PetLevel(victim, nearby)) : 0);
			if (victim.Vitals is not { IsDead: false } vitals || damage <= 0)
				return;

			vitals.ApplyHealthDelta(-damage);
			foreach (var viewer in nearby)
			{
				if (viewer.Client is { } client && viewer.Knowledge.Known.Contains(victim.Handle))
					await _output.SendCreatureSpellDamage(client, victim.Handle, vitals.Health, -damage, (uint)cast.School, npc.Handle, cast.HitSpellId ?? cast.SpellBaseId, npc.Level);
			}

			if (vitals.IsDead)
				await KillCreature(victim, npc, nearby);
		}

		// One phase of a cast to everyone who can see the caster, and to the player it is aimed at whatever they know.
		private async Task SendCastPhase(WorldEntity npc, WorldEntity target, IReadOnlyList<WorldEntity> nearby, PendingCast cast, NpcCastPhase phase)
		{
			var aimedAt = cast.Cast.OnSelf ? npc.Handle : target.Handle;
			var sent = new HashSet<uint>();
			foreach (var viewer in nearby.Prepend(target))
			{
				if (viewer.Client is not { } client || !sent.Add(viewer.Handle))
					continue;
				if (!ReferenceEquals(viewer, target) && !viewer.Knowledge.Known.Contains(npc.Handle))
					continue;

				await _output.SendNpcCastAttack(client, npc.Handle, aimedAt, cast.Cast, cast.Counter, phase);
			}
		}

		// The health a landed cast takes from one player, and the record naming it.
		private async Task LandCastHit(WorldEntity npc, WorldEntity victim, CreatureCastAttack cast, IReadOnlyList<WorldEntity> nearby)
		{
			if (!victim.IsPlayer)
			{
				await LandCastHitOnNpc(npc, victim, cast, nearby);
				return;
			}

			var client = victim.Client;
			var character = client?.Session.Character;
			if (character == null || cast.Damage == 0)
				return;

			var vitals = victim.Vitals ??= EntityVitals.FromCharacter(character, victim.GearBonuses, victim.ClassBase);
			if (vitals.IsDead || victim.GodMode)
				return;

			var damage = cast.Damage ?? CombatResolver.ApplyMagicMitigation((int)CombatResolver.ResolveNpcAttackDamage(npc.Level, character.Level), victim.Protection,
				character.Level, victim.AttributeWireScore(CharacterStatId.Intelligence));
			victim.LastAttackerHandle = npc.Handle;
			victim.LastCombatAt = DateTimeOffset.UtcNow;
			vitals.ApplyHealthDelta(-damage);
			await _output.SendCreatureSpellDamage(client!, victim.Handle, vitals.Health, -damage, (uint)cast.School, npc.Handle, cast.HitSpellId ?? cast.SpellBaseId, npc.Level);
			await _output.PushVitals(client!, vitals);
			await ThrowFromMountIfBattered(victim, damage);

			if (vitals.IsDead)
				_logger.LogInformation("Combat: {Player} was killed by {NpcTemplate}'s cast attack.", character.Name, npc.Name);
		}

		// The mana and stamina a pulse takes from one player, mana first as retail sends them.
		private async Task LandDrain(WorldEntity npc, WorldEntity victim, CreatureCastAttack cast)
		{
			if (cast.DrainPercent <= 0 || victim.GodMode || victim is not { Client: { } client, Vitals: { IsDead: false } vitals })
				return;

			var mana = Math.Min(vitals.Mana, (uint)(vitals.MaxMana * cast.DrainPercent / 100));
			var stamina = Math.Min(vitals.Stamina, (uint)(vitals.MaxStamina * cast.DrainPercent / 100));
			vitals.Mana -= mana;
			vitals.Stamina -= stamina;
			if (mana > 0)
				await WorldIir.Send(client, DrainRecord(victim.Handle, (uint)CharacterStatId.ManaCurrent, vitals.Mana, mana, npc, cast));
			if (stamina > 0)
				await WorldIir.Send(client, DrainRecord(victim.Handle, (uint)CharacterStatId.StaminaCurrent, vitals.Stamina, stamina, npc, cast));
			await _output.PushVitals(client, vitals);
		}

		private static byte[] DrainRecord(uint victim, uint stat, uint left, uint taken, WorldEntity npc, CreatureCastAttack cast)
		{
			return StatDamageCodec.Build(StatDamages.CreatureDrain(victim, stat, left * 100, -(int)taken * 100, npc.Handle, cast.HitSpellId ?? cast.SpellBaseId, npc.Level));
		}

		/// <summary>
		///     The effect a landed cast leaves on a player (<see cref="CreatureCastAttack.Debuff" />): the next stage of it on
		///     one still carrying the last, whose end goes out first. The world tick takes its health and ends it.
		/// </summary>
		private async Task LandDebuff(WorldEntity npc, WorldEntity victim, CreatureCastAttack cast)
		{
			if (cast.Debuff is not { } debuff || !victim.IsPlayer || victim.Client is not { } client || victim.GodMode || victim.Vitals is not { IsDead: false } vitals)
				return;

			var stage = 0;
			for (var i = 0; i < debuff.Stages.Count; i++)
			{
				if (!victim.ActiveBuffs.TryGetValue(MagicBuffIds.WireIdOf(debuff.Stages[i], MagicBuffIds.FormApply), out var carried))
					continue;

				stage = Math.Min(i + 1, debuff.Stages.Count - 1);
				victim.ActiveBuffs.TryRemove(carried.BuffId, out _);
				await _output.SendBuffRemoval(client, victim.Handle, carried.CasterHandle, carried.BuffId);
			}

			var wire = MagicBuffIds.WireIdOf(debuff.Stages[stage], MagicBuffIds.FormApply);
			await _output.SendSpellApplication(client, victim.Handle, npc.Handle, wire, debuff.DurationCentiseconds);

			// After the send, which registers a player's own entry without the health it takes.
			var now = DateTimeOffset.UtcNow;
			victim.ActiveBuffs[wire] = new ActiveBuff(wire, npc.Handle, now, debuff.DurationCentiseconds / 100f)
			{
				DotDelta = -debuff.TickOf(stage, vitals.MaxHealth),
				DotType = (uint)debuff.School,
				DotIntervalMs = (uint)(debuff.TickSeconds * 1000),
				LastDotTick = now
			};

			foreach (var beside in debuff.With)
				await _output.SendSpellApplication(client, victim.Handle, npc.Handle, MagicBuffIds.WireIdOf(beside, MagicBuffIds.FormApply), debuff.DurationCentiseconds);
		}

		/// <summary>
		///     A caster NPC's tick action: cast a spell at the target player and apply its damage, mirroring
		///     <see cref="ApplyNpcAttack" />.
		/// </summary>
		/// <remarks>
		///     The spell and its effect payload come from the NPC's <c>NpcSpell</c> rows, loaded at zone load, and a
		///     caster cycles through them. The damage is the melee-scaled value: the captured payload's magnitude is
		///     not decoded, the same interim the buffs are on.
		/// </remarks>
		public async Task ApplyNpcCast(WorldEntity npc, WorldEntity target)
		{
			var client = target.Client;
			var character = client.Session.Character;
			var spells = npc.SwingSpells.ToList();
			if (character == null || spells.Count == 0)
				return;

			var vitals = target!.Vitals ??= EntityVitals.FromCharacter(character, target.GearBonuses, target.ClassBase);
			if (vitals.IsDead)
				return;

			var spell = spells[(int)(npc.AttackSwingCounter % (uint)spells.Count)];
			var debuffMs = ActiveBuff.DurationMsFromPayload(spell.Payload);

			// Retail re-applies an NPC debuff only after the prior one expires - the combat capture's roughly 7 s
			// apply, end, re-apply cycle - and the swings in between are normal attacks. Re-sending the ApplySpell on
			// every swing makes the client stack the icon, piling up new copies at 0 s with no countdown. So if the
			// target already carries this debuff, swing normally this tick instead: the debuff keeps counting down and
			// is re-cast once the tick expires it.
			if (debuffMs > 0 && target.ActiveBuffs.ContainsKey(spell.SpellId))
			{
				await ApplyNpcAttack(npc, target);
				return;
			}

			npc.AttackSwingCounter++;
			// An NPC cast is magic damage, so the player's worn-gear Protection mitigates it - the magical mirror of
			// armour mitigating melee, on the same level-normalised curve against TWK_TargetPerLevelProtection. The
			// ranged factor is deliberately not passed: it was measured on melee hits, and it is the mob's arrow that
			// lands soft, not its spell, so a bow-carrying caster must not have its cast nerfed for holding a bow.
			var damage = CombatResolver.ApplyMagicMitigation((int)CombatResolver.ResolveNpcAttackDamage(npc.Level, character.Level), target.Protection, character.Level,
				target.AttributeWireScore(CharacterStatId.Intelligence)); // the curve wants the x10 wire scale
			await _output.SendNpcSpellCast(client!, npc.Handle, spell);

			// Track the NPC's cast as a timed debuff on the player so it counts down and clears its icon at 0, as a
			// self-buff does. The duration is the cast payload's +8 field, in centiseconds; see DurationMsFromPayload.
			// Only a real effect, with a duration above 0, is tracked: an instant damage spell carries none and leaves
			// no icon. The caster handle is this NPC, so the tick's removal twin mirrors the apply.
			if (debuffMs > 0)
			{
				// Attach the damage-over-time effect so the tick bleeds the player's health while the debuff is
				// active, scaled by this NPC's level as retail's is. Looked up by base spell id, the wire id shifted
				// right by 8.
				var (dotDelta, dotType, dotIntervalMs) = await _buffTicks.NpcDotEffect(spell.SpellId >> 8, npc.Level);
				target.ActiveBuffs[spell.SpellId] = new ActiveBuff(spell.SpellId, npc.Handle, DateTimeOffset.UtcNow, debuffMs / 1000f)
				{
					DotDelta = dotDelta,
					DotType = dotType,
					DotIntervalMs = dotIntervalMs,
					LastDotTick = DateTimeOffset.UtcNow
				};
			}

			if (target.GodMode) // the NPC still casts, but the spell deals no damage
				return;

			target.LastAttackerHandle = npc.Handle; // attribute the death to this mob rather than to the player
			target.LastCombatAt = DateTimeOffset.UtcNow; // taking damage puts the player in combat, halting regen
			vitals.ApplyHealthDelta(-damage);
			await _output.SendDamageNumber(client!, target.Handle, npc.Handle, (uint)damage); // the floating hit number
			// The same pool move the melee swing sends; see the note there. A cast lands on the player's own handle
			// too, and states the cast's own spell, because a health record names a real ability as retail's does.
			await _output.SendCreatureSpellDamage(client!, target.Handle, vitals.Health, -damage, (uint)DamageSchool.Generic, npc.Handle, spell.SpellId >> 8, npc.Level);
			await _output.PushVitals(client!, vitals);
			await ThrowFromMountIfBattered(target, damage);

			if (vitals.IsDead)
				_logger.LogInformation("Combat: {Player} was killed by {NpcTemplate}'s spell.", character.Name, npc.Name);
		}
	}
}
