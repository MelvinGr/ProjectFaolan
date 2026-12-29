using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Constants;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Network.Protocol;
using Faolan.GameServer.Combat;
using Faolan.GameServer.Economy;
using Faolan.GameServer.Wire;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     Everything the world tick sends or triggers, in one place.
	/// </summary>
	/// <remarks>
	///     Built after the services and handed to the simulation at <c>WorldSimulation.Start</c>, which is what keeps
	///     the construction graph acyclic: <see cref="WorldBroadcaster" /> takes the simulation, so nothing reached
	///     through here can be a constructor argument of the thing that uses it.
	///     <para>
	///         The <c>GameServerListener.Send*</c> calls below are <c>internal static</c> wire builders that live with
	///         the rest of the listener's senders. They are called statically, with no listener instance referenced.
	///     </para>
	/// </remarks>
	public sealed class WorldOutbound : IWorldOutbound
	{
		private readonly WorldBroadcaster _broadcaster;
		private readonly LootBroadcaster _loot;
		private readonly NpcBroadcaster _npcs;
		private readonly WorldObjectService _worldObjects;
		private readonly BuffService _buffs;
		private readonly CombatService _combat;
		private readonly PlayerRegistry _players;
		private readonly TradeskillService _tradeskill;
		private readonly StanceService _stances;

		// The one op that genuinely stays on the listener: dismounting persists the mount and pushes both the stat and
		// the viewer broadcast, so it spans the listener's own state. A single-op delegate seam, which is the shape
		// this codebase uses for exactly that case.
		private readonly Func<INetworkClient, Task> _sendDismount;

		public WorldOutbound(WorldBroadcaster broadcaster, NpcBroadcaster npcs, LootBroadcaster loot, WorldObjectService worldObjects, BuffService buffs, CombatService combat, TradeskillService tradeskill, PlayerRegistry players,
			StanceService stances, Func<INetworkClient, Task> sendDismount)
		{
			_stances = stances;
			_broadcaster = broadcaster;
			_players = players;
			_npcs = npcs;
			_loot = loot;
			_worldObjects = worldObjects;
			_buffs = buffs;
			_combat = combat;
			_tradeskill = tradeskill;
			_sendDismount = sendDismount;
		}

		public Task ApplyNpcDotTick(INetworkClient client, uint npcHandle, uint casterHandle, int delta, uint spellId)
		{
			return _combat.ApplyNpcDotTick(client, npcHandle, casterHandle, delta, spellId);
		}

		public Task ApplyPetHit(INetworkClient owner, uint targetHandle, uint petHandle, int damage)
		{
			return _combat.ApplyPetHit(owner, targetHandle, petHandle, damage);
		}

		public Task SendPetAttackAnimation(INetworkClient client, uint petHandle, uint targetHandle, uint damage, uint swingCounter, SwingDirection direction, NpcSwing swing)
		{
			return CombatService.SendNpcAttackAnimation(client, petHandle, damage, swingCounter, direction, 0, swing, targetHandle);
		}

		public Task SendShieldOfTheRisen(INetworkClient client)
		{
			return _buffs.SendShieldOfTheRisen(client);
		}

		// The same op on a third port: the world tick applies the death penalty at the moment of death.
		public Task ApplySelfBuff(INetworkClient client, uint wireSpellId)
		{
			// The IWorldOutbound form takes the ISpellEffectOutbound default (walkChain: true), which passes a null
			// chain so BuffService starts a fresh walk.
			var self = client.Session.Character.Id;
			return _buffs.ApplySpell(client, self, self, wireSpellId);
		}

		public Task<IReadOnlyList<uint>> ApplySpellArea(INetworkClient client, uint sourceHandle, uint effectSpellId, float radius, uint maxTargets, float? coneHalfAngleDegrees = null)
		{
			return _combat.ApplySpellArea(client, sourceHandle, effectSpellId, radius, maxTargets, coneHalfAngleDegrees);
		}

		public Task BroadcastCorpseFade(WorldEntity npc)
		{
			return _loot.BroadcastCorpseFade(npc);
		}

		public Task BroadcastEntityDespawn(WorldEntity entity)
		{
			return _broadcaster.BroadcastEntityDespawn(entity);
		}

		public Task BroadcastEntityFade(WorldEntity entity)
		{
			return _broadcaster.BroadcastEntityFade(entity);
		}

		// A mob engaging a player draws the player's weapon with the aggro, as retail does on the same tick.
		public async Task BroadcastNpcAggro(WorldEntity npc, WorldEntity target)
		{
			await _npcs.BroadcastNpcAggro(npc, target);
			if (target is { IsPlayer: true })
				await _stances.DrawWeapon(target);
		}

		public async Task SendNpcHate(WorldEntity npc, WorldEntity player)
		{
			await NpcBroadcaster.SendNpcHate(npc, player);
			await _stances.DrawWeapon(player);
		}

		// The release that takes the player out of combat (no other mob still engaged) also sheathes their weapon.
		public async Task ReleaseNpcAggro(WorldEntity npc, WorldEntity target)
		{
			if (await _npcs.ReleaseNpcAggro(npc, target) && target is { IsPlayer: true })
				await _stances.SheatheWeapon(target);
		}

		public Task BroadcastNpcFaceTarget(WorldEntity npc, WorldEntity target)
		{
			return _npcs.BroadcastNpcFaceTarget(npc, target);
		}

		public Task BroadcastNpcAmbientAnimation(WorldEntity npc)
		{
			return _npcs.BroadcastNpcAmbientAnimation(npc);
		}

		public Task BroadcastNpcPosture(WorldEntity npc, WorldTickEffectType change)
		{
			return _npcs.BroadcastNpcPosture(npc, change);
		}

		public Task BroadcastNpcCombatMode(WorldEntity npc, bool inCombat)
		{
			return _npcs.BroadcastNpcCombatMode(npc, inCombat);
		}

		public Task BroadcastNpcFollow(WorldEntity npc, WorldEntity leader)
		{
			return _npcs.BroadcastNpcFollow(npc, leader);
		}

		public Task BroadcastNpcMove(WorldEntity npc)
		{
			return _npcs.BroadcastNpcMove(npc);
		}

		public Task BroadcastEntitySnap(WorldEntity entity)
		{
			return _npcs.BroadcastEntitySnap(entity);
		}

		public Task BroadcastNpcPatrol(WorldEntity npc)
		{
			return _npcs.BroadcastNpcPatrol(npc);
		}

		// IWorldOutbound: the wire side of the simulation tick. The broadcaster builds the packets; the listener owns
		// the vitals send and the world-entry replay.
		public Task BroadcastNpcRespawn(WorldEntity npc)
		{
			return _npcs.BroadcastNpcRespawn(npc);
		}

		public Task BroadcastNpcStop(WorldEntity npc)
		{
			return _npcs.BroadcastNpcStop(npc);
		}

		public Task BroadcastShieldRose(WorldEntity entity)
		{
			return _broadcaster.BroadcastShieldRose(entity);
		}

		public Task CompleteDueTradeskills(Zone zone)
		{
			return _tradeskill.CompleteDue(DateTimeOffset.UtcNow, client => _players.IsIn(client, zone));
		}

		public Task DropCorpseLoot(WorldEntity npc)
		{
			return _loot.DropCorpseLoot(npc);
		}

		public Task MaintainAmbientPools(Zone zone)
		{
			return _npcs.MaintainAmbientPools(zone);
		}

		public Task PlayDynelVisualStep(DueDynelVisualStep step)
		{
			return _worldObjects.PlayDynelVisualStep(step);
		}

		public Task RestoreNodeWaypointType(Zone zone, LiveWorldObject node)
		{
			return WorldObjectService.RestoreNodeWaypointType(zone, node);
		}

		public Task CloseDoor(Zone zone, LiveWorldObject door)
		{
			return WorldObjectService.CloseDoor(zone, door);
		}

		public Task DropDoorCollision(Zone zone, LiveWorldObject door)
		{
			return WorldObjectService.DropDoorCollision(zone, door);
		}

		public Task PushVitals(INetworkClient client, EntityVitals vitals)
		{
			// Every caller of this - the regen tick, fall damage, lava, drowning - moves a current and nothing else,
			// and only the currents that actually moved go on the wire, which is the own-handle shape retail uses:
			// single-stat blocks x1,503 against x12 for the three-current form, which is what it says about other
			// entities. An empty block means nothing moved and there is nothing to announce; sending one would restate
			// a health that did not change, once a second for as long as the stamina tick keeps running.
			var moved = vitals.ToChangedCurrentsBlock();

			return moved.Records.Count == 0
				? Task.CompletedTask
				: GameWire.SendStatUpdate(client, moved, client.Session.Character.Id);
		}

		public Task ResolveInterest(INetworkClient client)
		{
			return _broadcaster.ResolveInterest(client);
		}

		public Task<WorldEntity?> RestoreEncounterLure(WorldEntity boss)
		{
			return _broadcaster.RestoreEncounterLure(boss);
		}

		// The sub-area crossing banner the world tick fires; forwards to the listener's own sender.
		public Task SendAreaNameBanner(INetworkClient client, uint areaNameId)
		{
			return GameWire.SendAreaNameBanner(client, areaNameId);
		}

		// The buff-removal end-twin: the same ApplySpell carrier as the apply, with the rank byte set to 1 and an empty
		// payload. It routes the same builder the GM cancel uses, so the world-tick expiry and the command agree.
		public Task SendBuffRemoval(INetworkClient client, uint applyTo, uint applyFrom, uint appliedSpellId)
		{
			return _buffs.SendBuffRemoval(client, applyTo, applyFrom, appliedSpellId);
		}

		public async Task SendDamageNumber(INetworkClient client, uint targetHandle, uint attackerHandle, uint damage)
		{
			await CombatService.SendDamageNumber(client, targetHandle, attackerHandle, damage);
			await _broadcaster.BroadcastNpcAttackToViewers(client, targetHandle, CombatService.DamageNumberRecord(targetHandle, attackerHandle, damage));
		}

		public Task SendDeathBcc(INetworkClient client, uint dyingHandle)
		{
			return client.SendAsync(new Rpc(GameEndpoints.PlayerDeathSender, client.Endpoint(RpcInterfaces.GameInterfaceType), GameInterfaceMethods.DispatchPassBlob,
				b => b.WriteArrayUInt32Length(BehaviorControlCenterCodec.Build(DeathSequence.Bcc(dyingHandle)))));
		}

		/// <remarks>
		///     Retail shows a groupmate's death to the capturing client with these records, in this order and within a few
		///     milliseconds of the groupmate's own (5-10 group capture: frames 28143 and 28153 for the first death, 100888
		///     and 100889 for the second): a
		///     <c>LookAtIIR</c> dropping their target, a <c>PetIIR</c> remove per pet they had out, the mode-6 death-pose <c>MoveTaskIIR</c>, the
		///     <c>SimpleCharKilledByUpdateIIR</c> naming the killer and the death <c>BehaviorControlCenterIIR</c>
		///     (<c>LimboDeath</c>, animation 41877). Without them the dead player stands upright on everyone else's screen.
		/// </remarks>
		public async Task RelayDeathToViewers(INetworkClient client, uint dyingHandle, Vector3 deathPosition, uint killerEndpoint, IReadOnlyList<uint> releasedPets)
		{
			await _broadcaster.RelayPlayerRecordToViewers(client, LookAtCodec.Build(LookAts.DropTarget(dyingHandle)));
			foreach (var pet in releasedPets)
				await _broadcaster.RelayPlayerRecordToViewers(client, PetCodec.Build(PetBindings.Remove(dyingHandle, pet)));
			await _broadcaster.RelayPlayerRecordToViewers(client, MoveTaskCodec.Build(DeathSequence.Pose(dyingHandle, deathPosition)));
			await _broadcaster.RelayPlayerRecordToViewers(client, SimpleCharKilledByUpdateCodec.Build(dyingHandle, killerEndpoint));
			await _broadcaster.RelayPlayerRecordToViewers(client, BehaviorControlCenterCodec.Build(DeathSequence.Bcc(dyingHandle)));
		}

		public Task SendPetRemoval(INetworkClient client, uint petHandle)
		{
			return WorldIir.Send(client, PetCodec.Build(PetBindings.Remove(client.Session.Character.Id, petHandle)));
		}

		public Task RelayFullHealthToViewers(INetworkClient client, EntityVitals vitals, uint healthBefore)
		{
			return _broadcaster.RelayFullHealthToViewers(client, vitals, healthBefore);
		}

		public Task SendDeathPose(INetworkClient client, uint dyingHandle, Vector3 deathPosition)
		{
			return client.SendAsync(new Rpc(GameEndpoints.PlayerDeathSender, client.Endpoint(RpcInterfaces.GameInterfaceType), GameInterfaceMethods.DispatchPassBlob,
				b => b.WriteArrayUInt32Length(MoveTaskCodec.Build(DeathSequence.Pose(dyingHandle, deathPosition)))));
		}

		public Task SendDeathTrigger(INetworkClient client, uint dyingHandle, uint killerEndpoint)
		{
			return client.SendAsync(new Rpc(GameEndpoints.PlayerDeathSender, client.Endpoint(RpcInterfaces.GameInterfaceType), GameInterfaceMethods.DispatchPassBlob,
				b => b.WriteArrayUInt32Length(SimpleCharKilledByUpdateCodec.Build(dyingHandle, killerEndpoint))));
		}

		public Task SendDismount(INetworkClient client)
		{
			return _sendDismount(client);
		}

		public Task SendKillChain(INetworkClient client, uint handle, uint count)
		{
			return WorldIir.Send(client, ChainKillCodec.Build(handle, count));
		}

		public async Task SendNpcAttackAnimation(INetworkClient client, uint npcHandle, uint damage, uint swingCounter, SwingDirection direction, uint comboId, NpcSwing swing)
		{
			foreach (var body in CombatService.NpcAttackRecords(client.Session.Character.Id, npcHandle, damage, swingCounter, direction, comboId, swing))
			{
				await WorldIir.Send(client, body);
				await _broadcaster.BroadcastNpcAttackToViewers(client, npcHandle, body);
			}
		}

		public async Task SendNpcWeaponChange(INetworkClient client, uint npcHandle, byte[] record)
		{
			await WorldIir.Send(client, record);
			await _broadcaster.BroadcastNpcAttackToViewers(client, npcHandle, record);
		}

		public Task SendNpcSpellCast(INetworkClient client, uint npcHandle, NpcSpellCast spell)
		{
			return CombatService.SendNpcSpellCast(client, npcHandle, spell);
		}

		public async Task SendRestTick(INetworkClient client, uint handle, RestGain gains, EntityVitals vitals, uint energyGain, uint energy)
		{
			if (gains.Health > 0)
			{
				// The health gain reaches the player's watchers too, like every other health StatDamageIIR about them.
				var health = StatDamageCodec.Build(StatDamages.Resting(handle, (uint)CharacterStatId.HealthCurrent, vitals.Health * 100, (int)gains.Health * 100, client.Session.Character.Level));
				await WorldIir.Send(client, health);
				await _broadcaster.RelayPlayerRecordToViewers(client, health);
			}
			if (gains.Stamina > 0)
				await WorldIir.Send(client, StatDamageCodec.Build(StatDamages.Resting(handle, (uint)CharacterStatId.StaminaCurrent, vitals.Stamina * 100, (int)gains.Stamina * 100, client.Session.Character.Level)));
			if (gains.Mana > 0)
				await WorldIir.Send(client, StatDamageCodec.Build(StatDamages.Resting(handle, (uint)CharacterStatId.ManaCurrent, vitals.Mana * 100, (int)gains.Mana * 100, client.Session.Character.Level)));

			// Retail puts the sprint bar at the new energy in front of energy's own Resting record.
			if (energyGain > 0)
			{
				await EnergyService.SendSprintBar(client, energy);
				await WorldIir.Send(client, StatDamageCodec.Build(StatDamages.Resting(handle, (uint)CharacterStatId.Energy, energy, (int)energyGain, client.Session.Character.Level)));
			}
		}

		public async Task SendNpcCastAttack(INetworkClient client, uint npcHandle, uint targetHandle, CreatureCastAttack cast, uint counter, NpcCastPhase phase)
		{
			var body = CombatService.NpcCastAttackRecord(npcHandle, targetHandle, cast, counter, phase);
			await WorldIir.Send(client, body);
			await _broadcaster.BroadcastNpcAttackToViewers(client, npcHandle, body);
		}

		public async Task SendRegen(INetworkClient client, uint handle, int healthDelta, int manaDelta, int staminaDelta)
		{
			var record = CombatService.RegenRecord(handle, healthDelta, manaDelta, staminaDelta);
			await WorldIir.Send(client, record);

			// A tick of the player's own pools goes to their watchers too, as retail sends it.
			if (handle == client.Session.Character.Id)
				await _broadcaster.RelayPlayerRecordToViewers(client, record);
		}

		public Task SendRespawnPointDiscoveredBanner(INetworkClient client, uint pointId, string? nameKey)
		{
			return GameWire.SendRespawnPointDiscoveredBanner(client, pointId, nameKey);
		}

		public Task SendRespawnPointDiscoveredEffect(INetworkClient client, string effect)
		{
			return GameWire.SendRespawnPointDiscoveredEffect(client, effect);
		}

		// The player's resurrection spots. Not a combat concern: the world tick sends the list to a live player to
		// announce a newly discovered point, and the death path is only its other caller.
		public Task SendResurrectionSpots(INetworkClient client, Vector3 referencePosition, IReadOnlyList<RespawnPoint> spots)
		{
			return GameWire.SendValidResurrectionSpots(client, referencePosition, spots);
		}

		public async Task SendRevive(INetworkClient client, uint handle, uint respawnPointId)
		{
			var record = BehaviorControlCenterCodec.Build(DeathSequence.Revive(handle, respawnPointId));
			// The same GameAgent 0x59 sender and receiver framing as the death sequence.
			await client.SendAsync(new Rpc(GameEndpoints.PlayerDeathSender, client.Endpoint(RpcInterfaces.GameInterfaceType), GameInterfaceMethods.DispatchPassBlob,
				b => b.WriteArrayUInt32Length(record)));
			// Everyone watching sees them stand back up: retail sends the capturing client its groupmate's revive record
			// too (5-10 group capture frames 28391 and 100985).
			await _broadcaster.RelayPlayerRecordToViewers(client, record);
		}

		public Task SendReviveDestination(INetworkClient client, uint handle, uint mapId, Vector3 position, Quaternion rotation)
		{
			// The revive n3Teleport (0x5A32F0D7) that relocates the player to the resurrection point; retail sends it
			// right after the revive IntendedTeleport. It carries the destination position, and is same-map, so there
			// is no loading screen.
			return client.SendAsync(new Rpc(GameEndpoints.PlayerDeathSender, client.Endpoint(RpcInterfaces.GameInterfaceType), GameInterfaceMethods.DispatchPassBlob,
				b => b.WriteArrayUInt32Length(TeleportCodec.Build(handle, mapId, handle, position, rotation))));
		}

		public async Task SendReviveTeleport(INetworkClient client, uint handle, uint mapId, uint playfieldToken)
		{
			// The zero-length 0x1B goes first: retail precedes every IntendedTeleport with it, 102 of 102.
			await GameWire.SendTeleportPending(client);
			// IntendedTeleport (0x10D27BC0) relocating the revived player to the chosen resurrection point on the same
			// map, with no loading screen. The caller passes the live playfield token so the client repositions in
			// place.
			await client.SendAsync(new Rpc(GameEndpoints.PlayerDeathSender, client.Endpoint(RpcInterfaces.GameInterfaceType), GameInterfaceMethods.DispatchPassBlob,
				b => b.WriteArrayUInt32Length(TeleportCodec.Build(handle, mapId, handle, playfieldToken))));
		}

		// The apply carrier for a buff landing on someone else. It goes through SendMagicBuffIir like every other
		// ApplySpell, so the viewers around the target get it too, and because applyTo differs from applyFrom that path
		// registers nothing - which is right, since the world tick owns a mob's buff registry.
		public Task SendSpellApplication(INetworkClient client, uint applyTo, uint applyFrom, uint wireSpellId, uint durationCentiseconds)
		{
			return _buffs.SendMagicBuffIir(client, applyTo, applyFrom, wireSpellId, MagicBuffDatas.ApplyNow(wireSpellId >> 8, durationCentiseconds, BuffService.CasterLevel(client), _buffs.CasterIsPlayer(client, applyFrom)));
		}

		public async Task SendStatDamage(INetworkClient client, uint targetHandle, uint displayHealth, int delta, uint type, uint casterHandle, uint spellBaseId)
		{
			await SendDamageRecord(client, targetHandle, CombatService.StatDamageRecord(targetHandle, displayHealth, delta, type, casterHandle, spellBaseId));
		}

		public Task SendCreatureSpellDamage(INetworkClient client, uint targetHandle, uint displayHealth, int delta, uint type, uint casterHandle, uint spellBaseId, uint casterLevel)
		{
			return SendDamageRecord(client, targetHandle, CombatService.CreatureSpellRecord(targetHandle, displayHealth, delta, type, casterHandle, spellBaseId, casterLevel));
		}

		private async Task SendDamageRecord(INetworkClient client, uint targetHandle, byte[] record)
		{
			await WorldIir.Send(client, record);

			// Damage or healing on the player themselves goes to their watchers too, as retail sends it.
			if (targetHandle == client.Session.Character.Id)
				await _broadcaster.RelayPlayerRecordToViewers(client, record);
		}

		public Task<WorldEntity?> SwapEncounterLureForBoss(WorldEntity lure)
		{
			return _broadcaster.SwapEncounterLureForBoss(lure);
		}

		public Task SummonMinions(WorldEntity summoner, WorldEntity target)
		{
			return _broadcaster.SummonMinions(summoner, target);
		}

		public Task RunBossStep(WorldEntity boss, BossStep step)
		{
			return _broadcaster.RunBossStep(boss, step);
		}

		public Task TickEncounters(Zone zone, double deltaSeconds)
		{
			return _broadcaster.TickEncounters(zone, deltaSeconds);
		}

		public async Task RunWorldBossStep(Zone zone, WorldBossRun run, WorldBossStep step)
		{
			switch (step)
			{
				case WorldBossStep.DefenderPulse:
					foreach (var defender in FreshDefenders(zone, run))
						await _buffs.ApplyCasterless(defender.Client, WorldBossEvents.DefenderSpellId, WorldBossEvents.DefenderDurationCentiseconds, attributed: false);
					return;

				// Whoever hit it after the last pulse helped bring it down as well. Every defender still here gets a last
				// Defender of Hyboria, whatever the pulse clock says, and then its Slayer buff if it has none
				// [V2: the level 80 Assassin's White Sands capture, frames 563172 to 563260].
				case WorldBossStep.Slain:
					FreshDefenders(zone, run);

					foreach (var handle in run.Defenders)
					{
						if (!zone.TryGet(handle, out var slayer) || !slayer.IsPlayer)
							continue;

						await _buffs.ApplyCasterless(slayer.Client, WorldBossEvents.DefenderSpellId, WorldBossEvents.DefenderDurationCentiseconds, attributed: false);
						if (EarnsSlayer(slayer, run.Event))
							await _buffs.ApplyCasterless(slayer.Client, run.Event.SlayerSpellId, WorldBossEvents.SlayerDurationCentiseconds, attributed: false);
					}

					return;
			}

			await _broadcaster.RunWorldBossStep(zone, run, step);
		}

		/// <summary>
		///     Whether a boss's fall gives <paramref name="defender" /> its Slayer buff: only when it does not carry it.
		///     None of the 45 captured grants is to a player seen carrying it, and a carrier's buff is left as it is.
		/// </summary>
		internal static bool EarnsSlayer(WorldEntity defender, WorldBossEvent worldBoss)
		{
			return !defender.ActiveBuffs.ContainsKey(worldBoss.SlayerSpellId << 8);
		}

		/// <summary>
		///     The players who have hit the boss since the last pulse, a pet's hits counting for its owner, added to the
		///     run's defenders; the boss's record of them starts over.
		/// </summary>
		internal static List<WorldEntity> FreshDefenders(Zone zone, WorldBossRun run)
		{
			List<WorldEntity> fresh = [];
			if (run.Boss is not { } handle || !zone.TryGet(handle, out var boss) || boss.Attackers is not { } attackers)
				return fresh;

			foreach (var attacker in attackers.ToList())
			{
				if (!zone.TryGet(attacker, out var entity))
					continue;
				if (!entity.IsPlayer && entity.OwnerHandle is { } owner && zone.TryGet(owner, out var master))
					entity = master;
				if (entity.IsPlayer && !fresh.Contains(entity))
					fresh.Add(entity);
			}

			attackers.Clear();
			foreach (var defender in fresh)
				run.Defenders.Add(defender.Handle);
			return fresh;
		}

		public Task SpawnDueDeathSpawn(Zone zone, BossDeathSpawn spawn, string boss)
		{
			return _broadcaster.SpawnDueDeathSpawn(zone, spawn, boss);
		}

		public Task CreditCreatureDeath(INetworkClient killer, WorldEntity npc, string cause)
		{
			return _combat.CreditCreatureDeath(killer, npc, cause);
		}

		public Task BroadcastNpcDeath(WorldEntity npc)
		{
			return _npcs.BroadcastNpcDeath(npc);
		}

		// The tick's seam onto the buff stat engine (expiry and death clear), with the same body as the listener's own
		// calls.
		public Task SyncBuffStats(INetworkClient client)
		{
			return _buffs.SyncBuffStats(client);
		}
	}
}
