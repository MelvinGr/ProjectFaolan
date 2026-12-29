using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Database.Tables;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;

namespace Faolan.Tests.Support
{
	// A no-op IWorldOutbound that records the handful of ops the world tick's buff jobs use, so a tick pass can be
	// driven in a test without a listener, a socket or a database behind it. Everything else answers "nothing
	// happened" - a tick that reaches one of those is not what these gates are about.
	public sealed class RecordingWorldOutbound : IWorldOutbound
	{
		public List<(uint ApplyTo, uint ApplyFrom, uint SpellId)> Removals { get; } = [];
		public List<(uint ApplyTo, uint ApplyFrom, uint WireSpellId, uint DurationCentiseconds)> Applications { get; } = [];
		public List<(uint NpcHandle, uint CasterHandle, int Delta, uint SpellId)> DotTicks { get; } = [];
		public List<(uint SourceHandle, uint EffectSpellId, float Radius, uint MaxTargets)> Areas { get; } = [];
		public List<uint> InterestResolves { get; } = [];
		public List<(uint Handle, Vector3 Position)> Snaps { get; } = [];
		public List<(uint Handle, CorpseStage Stage)> CorpseEvents { get; } = [];

		// What ApplySpellArea answers with, and what a spell's aura areas and chain edges are - set by the test that
		// needs them.
		public IReadOnlyList<uint> AreaVictims { get; set; } = [];

		public Task SendBuffRemoval(INetworkClient client, uint applyTo, uint applyFrom, uint appliedSpellId)
		{
			Removals.Add((applyTo, applyFrom, appliedSpellId));
			return Task.CompletedTask;
		}

		public Task SendSpellApplication(INetworkClient client, uint applyTo, uint applyFrom, uint wireSpellId, uint durationCentiseconds)
		{
			Applications.Add((applyTo, applyFrom, wireSpellId, durationCentiseconds));
			return Task.CompletedTask;
		}

		public Task ApplyNpcDotTick(INetworkClient client, uint npcHandle, uint casterHandle, int delta, uint spellId)
		{
			DotTicks.Add((npcHandle, casterHandle, delta, spellId));
			return Task.CompletedTask;
		}

		public List<(uint Target, uint Pet, int Damage)> PetHits { get; } = [];

		public Task ApplyPetHit(INetworkClient owner, uint targetHandle, uint petHandle, int damage)
		{
			PetHits.Add((targetHandle, petHandle, damage));
			return Task.CompletedTask;
		}

		public Task SendPetAttackAnimation(INetworkClient client, uint petHandle, uint targetHandle, uint damage, uint swingCounter, SwingDirection direction, NpcSwing swing)
		{
			return Task.CompletedTask;
		}

		public Task<IReadOnlyList<uint>> ApplySpellArea(INetworkClient client, uint sourceHandle, uint effectSpellId, float radius, uint maxTargets, float? coneHalfAngleDegrees = null)
		{
			Areas.Add((sourceHandle, effectSpellId, radius, maxTargets));
			return Task.FromResult(AreaVictims);
		}

		public Task ResolveInterest(INetworkClient client)
		{
			InterestResolves.Add(client.Session.Character?.Id ?? 0);
			return Task.CompletedTask;
		}

		public Task BroadcastEntityFade(WorldEntity entity)
		{
			return Task.CompletedTask;
		}

		public Task BroadcastNpcAggro(WorldEntity npc, WorldEntity target)
		{
			return Task.CompletedTask;
		}

		public Task SendNpcHate(WorldEntity npc, WorldEntity player)
		{
			return Task.CompletedTask;
		}

		public Task ReleaseNpcAggro(WorldEntity npc, WorldEntity target)
		{
			return Task.CompletedTask;
		}

		public Task BroadcastNpcFaceTarget(WorldEntity npc, WorldEntity target)
		{
			return Task.CompletedTask;
		}

		public Task BroadcastNpcCombatMode(WorldEntity npc, bool inCombat)
		{
			return Task.CompletedTask;
		}

		public Task BroadcastNpcAmbientAnimation(WorldEntity npc)
		{
			return Task.CompletedTask;
		}

		public Task BroadcastNpcPosture(WorldEntity npc, WorldTickEffectType change)
		{
			return Task.CompletedTask;
		}

		public Task BroadcastShieldRose(WorldEntity entity)
		{
			return Task.CompletedTask;
		}

		public Task<WorldEntity?> SwapEncounterLureForBoss(WorldEntity lure)
		{
			return Task.FromResult<WorldEntity?>(null);
		}

		public Task<WorldEntity?> RestoreEncounterLure(WorldEntity boss)
		{
			return Task.FromResult<WorldEntity?>(null);
		}

		public List<(uint Summoner, uint Target)> Summons { get; } = [];

		public List<(uint Boss, BossStep Step)> BossSteps { get; } = [];

		public Task RunBossStep(WorldEntity boss, BossStep step)
		{
			BossSteps.Add((boss.Handle, step));
			return Task.CompletedTask;
		}

		public List<WorldBossStep> WorldBossSteps { get; } = [];

		public Task RunWorldBossStep(Zone zone, WorldBossRun run, WorldBossStep step)
		{
			WorldBossSteps.Add(step);
			return Task.CompletedTask;
		}

		public Task TickEncounters(Zone zone, double deltaSeconds)
		{
			return Task.CompletedTask;
		}

		public List<BossDeathSpawn> DueDeathSpawns { get; } = [];

		public Task SpawnDueDeathSpawn(Zone zone, BossDeathSpawn spawn, string boss)
		{
			DueDeathSpawns.Add(spawn);
			return Task.CompletedTask;
		}

		/// <summary>The NPCs whose death a creature's spell caused, in order.</summary>
		public List<uint> NpcDeaths { get; } = [];

		public List<(uint Npc, uint Killer)> CreditedDeaths { get; } = [];

		public Task CreditCreatureDeath(INetworkClient killer, WorldEntity npc, string cause)
		{
			CreditedDeaths.Add((npc.Handle, killer.Session.Character?.Id ?? 0));
			return Task.CompletedTask;
		}

		public Task BroadcastNpcDeath(WorldEntity npc)
		{
			NpcDeaths.Add(npc.Handle);
			return Task.CompletedTask;
		}

		public Task SummonMinions(WorldEntity summoner, WorldEntity target)
		{
			Summons.Add((summoner.Handle, target.Handle));
			return Task.CompletedTask;
		}

		public Task BroadcastNpcMove(WorldEntity npc)
		{
			return Task.CompletedTask;
		}

		public Task BroadcastEntitySnap(WorldEntity entity)
		{
			Snaps.Add((entity.Handle, entity.Position));
			return Task.CompletedTask;
		}

		public Task BroadcastNpcFollow(WorldEntity npc, WorldEntity leader)
		{
			return Task.CompletedTask;
		}

		public Task BroadcastNpcPatrol(WorldEntity npc)
		{
			return Task.CompletedTask;
		}

		public Task BroadcastNpcRespawn(WorldEntity npc)
		{
			return Task.CompletedTask;
		}

		public Task BroadcastNpcStop(WorldEntity npc)
		{
			return Task.CompletedTask;
		}

		// The corpse sequence, recorded in order so a lifecycle gate can assert that the bag lands on the kill and the
		// body is torn down half a minute later, rather than the other way round.
		public Task DropCorpseLoot(WorldEntity npc)
		{
			CorpseEvents.Add((npc.Handle, CorpseStage.Drop));
			return Task.CompletedTask;
		}

		public Task BroadcastCorpseFade(WorldEntity npc)
		{
			CorpseEvents.Add((npc.Handle, CorpseStage.Fade));
			return Task.CompletedTask;
		}

		public Task BroadcastEntityDespawn(WorldEntity entity)
		{
			CorpseEvents.Add((entity.Handle, CorpseStage.Quit));
			return Task.CompletedTask;
		}

		public Task MaintainAmbientPools(Zone zone)
		{
			return Task.CompletedTask;
		}

		public Task CompleteDueTradeskills(Zone zone)
		{
			return Task.CompletedTask;
		}

		public Task PlayDynelVisualStep(DueDynelVisualStep step)
		{
			return Task.CompletedTask;
		}

		public Task RestoreNodeWaypointType(Zone zone, LiveWorldObject node)
		{
			return Task.CompletedTask;
		}

		public Task CloseDoor(Zone zone, LiveWorldObject door)
		{
			return Task.CompletedTask;
		}

		public Task DropDoorCollision(Zone zone, LiveWorldObject door)
		{
			return Task.CompletedTask;
		}

		public int VitalsPushes { get; private set; }
		public int StatDamages { get; private set; }

		public Task PushVitals(INetworkClient client, EntityVitals vitals)
		{
			VitalsPushes++;
			return Task.CompletedTask;
		}

		public Task SyncBuffStats(INetworkClient client)
		{
			return Task.CompletedTask;
		}

		public Task SendAreaNameBanner(INetworkClient client, uint areaNameId)
		{
			return Task.CompletedTask;
		}

		public Task ApplySelfBuff(INetworkClient client, uint wireSpellId)
		{
			return Task.CompletedTask;
		}

		public Task SendShieldOfTheRisen(INetworkClient client)
		{
			return Task.CompletedTask;
		}

		public Task SendDamageNumber(INetworkClient client, uint targetHandle, uint attackerHandle, uint damage)
		{
			return Task.CompletedTask;
		}

		public Task SendDismount(INetworkClient client)
		{
			return Task.CompletedTask;
		}

		public Task SendDeathBcc(INetworkClient client, uint dyingHandle)
		{
			return Task.CompletedTask;
		}

		public Task RelayDeathToViewers(INetworkClient client, uint dyingHandle, Vector3 deathPosition, uint killerEndpoint, IReadOnlyList<uint> releasedPets)
		{
			RelayedDeaths.Add((dyingHandle, releasedPets));
			return Task.CompletedTask;
		}

		public List<(uint Player, IReadOnlyList<uint> ReleasedPets)> RelayedDeaths { get; } = [];
		public List<uint> RemovedPets { get; } = [];

		public Task SendPetRemoval(INetworkClient client, uint petHandle)
		{
			RemovedPets.Add(petHandle);
			return Task.CompletedTask;
		}

		public Task RelayFullHealthToViewers(INetworkClient client, EntityVitals vitals, uint healthBefore)
		{
			return Task.CompletedTask;
		}

		public Task SendDeathPose(INetworkClient client, uint dyingHandle, Vector3 deathPosition)
		{
			return Task.CompletedTask;
		}

		public Task SendDeathTrigger(INetworkClient client, uint dyingHandle, uint killerEndpoint)
		{
			return Task.CompletedTask;
		}

		public List<NpcSwing> Swings { get; } = [];
		public List<byte[]> WeaponChanges { get; } = [];

		public Task SendNpcAttackAnimation(INetworkClient client, uint npcHandle, uint damage, uint swingCounter, SwingDirection direction, uint comboId, NpcSwing swing)
		{
			Swings.Add(swing);
			return Task.CompletedTask;
		}

		public Task SendNpcWeaponChange(INetworkClient client, uint npcHandle, byte[] record)
		{
			WeaponChanges.Add(record);
			return Task.CompletedTask;
		}

		public Task SendNpcSpellCast(INetworkClient client, uint npcHandle, NpcSpellCast spell)
		{
			return Task.CompletedTask;
		}

		public List<(uint NpcHandle, uint TargetHandle, uint SpellBaseId, uint Counter, NpcCastPhase Phase)> CastAttacks { get; } = [];

		public Task SendNpcCastAttack(INetworkClient client, uint npcHandle, uint targetHandle, CreatureCastAttack cast, uint counter, NpcCastPhase phase)
		{
			CastAttacks.Add((npcHandle, targetHandle, cast.SpellBaseId, counter, phase));
			return Task.CompletedTask;
		}

		public Task SendRegen(INetworkClient client, uint handle, int healthDelta, int manaDelta, int staminaDelta)
		{
			return Task.CompletedTask;
		}

		public Task SendRestTick(INetworkClient client, uint handle, RestGain gains, EntityVitals vitals, uint energyGain, uint energy)
		{
			return Task.CompletedTask;
		}

		public Task SendRespawnPointDiscoveredBanner(INetworkClient client, uint pointId, string? nameKey)
		{
			return Task.CompletedTask;
		}

		public Task SendRespawnPointDiscoveredEffect(INetworkClient client, string effect)
		{
			return Task.CompletedTask;
		}

		public Task SendKillChain(INetworkClient client, uint handle, uint count)
		{
			return Task.CompletedTask;
		}

		public Task SendResurrectionSpots(INetworkClient client, Vector3 referencePosition, IReadOnlyList<RespawnPoint> spots)
		{
			return Task.CompletedTask;
		}

		public Task SendRevive(INetworkClient client, uint handle, uint respawnPointId)
		{
			return Task.CompletedTask;
		}

		public Task SendReviveDestination(INetworkClient client, uint handle, uint mapId, Vector3 position, Quaternion rotation)
		{
			return Task.CompletedTask;
		}

		public Task SendReviveTeleport(INetworkClient client, uint handle, uint mapId, uint playfieldToken)
		{
			return Task.CompletedTask;
		}

		public Task SendCreatureSpellDamage(INetworkClient client, uint targetHandle, uint displayHealth, int delta, uint type, uint casterHandle, uint spellBaseId, uint casterLevel)
		{
			return Task.CompletedTask;
		}

		public Task SendStatDamage(INetworkClient client, uint targetHandle, uint statValue, int delta, uint type, uint casterHandle, uint spellBaseId)
		{
			StatDamages++;
			return Task.CompletedTask;
		}
	}
}
