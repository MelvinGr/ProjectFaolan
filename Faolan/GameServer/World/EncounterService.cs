using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Network.Constants;
using Faolan.GameServer.Combat;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     Scripted encounters and quest ambushes: the entities a trigger puts into the world, and takes back out.
	/// </summary>
	/// <remarks>
	///     Three shapes, each of them a spawn into a zone:
	///     <list type="bullet">
	///         <item>
	///             a lure springs into its boss when a player closes on it - an entity swap rather than a re-template,
	///             which is what the capture shows: different handles in the same second;
	///         </item>
	///         <item>the boss's corpse restores the lure, so the encounter can be run again;</item>
	///         <item>a quest goal springs an ambusher in front of the player after its own delay.</item>
	///     </list>
	///     <para>
	///         Each spawns into the zone and stops there: the interest pass streams the new entity to everyone in range
	///         on its next tick, and the simulation's aggro pass puts the player on its hate list, so neither is
	///         authored here. The one thing that has to go out immediately is the lure's despawn, because the swap
	///         removes an entity clients are already rendering. It arrives as a <c>Func&lt;WorldEntity, Task&gt;</c>
	///         rather than a <see cref="WorldBroadcaster" /> reference: holding the broadcaster would close a
	///         construction cycle.
	///     </para>
	/// </remarks>
	public sealed class EncounterService
	{
		private readonly Func<WorldEntity, Task> _broadcastDespawn;
		private readonly INpcRepository _database;
		private readonly RuntimeHandleAllocator _handles;
		private readonly ILogger _logger;
		private readonly WorldSimulation _sim;

		// Which combos a type-built encounter NPC swings; see StampCombatKit.
		private readonly ComboService _combos;

		/// <summary>Kun Whu's Sacrificial Dagger and the way back from under his room.</summary>
		public KunWhuSacrifice Sacrifice { get; }

		private readonly OracleManifestations _manifestations;

		internal BasiliskBallistas Ballistas { get; }

		private readonly ImpGarden _garden;
		private readonly ZodiacSeasons _zodiac;
		private readonly YahChiengMirages _mirages;
		private readonly RemusesMantises _mantises;
		private readonly EyesOfSet _eyes;
		private readonly FireTraps _fireTraps;

		internal ConarchNight Night { get; }

		internal PirateAmbush Pirates { get; }

		internal WorldSimulation Sim => _sim;

		/// <summary>The rooms that run on a clock of their own: Kun Whu's and the Oracle's pyramid.</summary>
		public async Task Tick(Zone zone, double deltaSeconds)
		{
			await Sacrifice.Tick(zone, deltaSeconds);
			await _manifestations.Tick(zone, deltaSeconds);
			await Ballistas.Tick(zone, deltaSeconds);
			await _garden.Tick(zone, deltaSeconds);
			await _zodiac.Tick(zone, deltaSeconds);
			await _mirages.Tick(zone, deltaSeconds);
			await _mantises.Tick(zone, deltaSeconds);
			await _eyes.Tick(zone, deltaSeconds);
			await _fireTraps.Tick(zone);
			await Night.Tick(zone, deltaSeconds);
			await Pirates.Tick(zone, deltaSeconds);
			await EndEffects(zone, deltaSeconds);
		}

		public EncounterService(WorldSimulation sim, INpcRepository database, RuntimeHandleAllocator handles, ComboService combos, Func<WorldEntity, Task> broadcastDespawn,
			ILogger logger)
		{
			_sim = sim;
			_database = database;
			_handles = handles;
			_combos = combos;
			_broadcastDespawn = broadcastDespawn;
			_logger = logger;
			Sacrifice = new KunWhuSacrifice(sim, RunBossStep, broadcastDespawn, logger);
			_manifestations = new OracleManifestations(sim, SpawnDeathSpawn);
			Ballistas = new BasiliskBallistas(this);
			_garden = new ImpGarden(this);
			_zodiac = new ZodiacSeasons(this);
			_mirages = new YahChiengMirages(this);
			_mantises = new RemusesMantises(this);
			_eyes = new EyesOfSet(this);
			_fireTraps = new FireTraps(logger);
			Night = new ConarchNight(this);
			Pirates = new PirateAmbush(this);
		}

		/// <summary>Replace a lure with its boss, on the lure's exact spot.</summary>
		/// <remarks>
		///     An entity swap rather than a re-template, which is what the capture shows: Damsel handle 0x0002db79 out,
		///     Eerika 0x0002ddd1 in, in the same second. The boss carries the lure's type so its corpse can restore it.
		///     <para>
		///         The boss is spawned from its type: it has no <c>NpcSpawn</c> row and must not have one, existing
		///         only inside a triggered encounter.
		///     </para>
		/// </remarks>
		public async Task<WorldEntity?> SwapEncounterLureForBoss(WorldEntity lure)
		{
			ArgumentNullException.ThrowIfNull(lure);
			if (lure.Presentation.EncounterBossTemplateId is not { } bossTemplateId)
				return null;

			var boss = await _database.GetNpcByTemplateId(bossTemplateId);
			if (boss?.StatCore?.Health is not { } bossHealth || boss.StatCore.Level is not { } bossLevel)
			{
				// Warn rather than fail silently: an encounter whose boss type was never harvested would otherwise
				// delete its lure and put nothing in its place, leaving an encounter no player could trigger again.
				_logger.LogWarning("Encounter: lure {Lure} on map {Map} has no usable boss type {Boss} - leaving the lure in place.", lure.Name, lure.MapId, bossTemplateId);
				return null;
			}

			var zone = _sim.World.ZoneForEntity(lure);
			var position = lure.Position;
			var rotation = lure.Rotation;

			// Remove the lure for every viewer that has it, then drop it from the model - the same pair
			// DespawnEntityForPlayer does, but driven from the entity rather than a caller's client.
			await _broadcastDespawn(lure);
			_sim.World.Remove(lure);

			var handle = _handles.Next();
			var body = NpcSpawnBuilder.BuildFromType(boss, handle, position, rotation, zone.PlayfieldToken,
				normalsetOverride: zone.IsEpic ? EpicDecorations.NormalsetFor(boss.StatCore) : null);
			var entity = WorldEntity.ForNpc(handle, zone.MapId, position, rotation, boss.Name, VitalsFromWireHealth(bossHealth, boss.StatCore), boss.TemplateId);
			entity.InstanceId = zone.InstanceId;
			entity.Level = bossLevel;
			entity.SightRange = WorldState.SightRangeFor(null, boss.StatCore?.SightSkill);
			entity.Community = boss.StatCore?.Community;
			entity.Presentation.StartPosture(NpcSpawnBuilder.SitsOnTheGround(boss.StatCore));
			// The tier words the kill's experience and AA pay read (KillExperienceRules, AlternateAdvancementRules).
			entity.NpcType = boss.StatCore?.NpcType;
			entity.NpcFlags = boss.StatCore?.NpcFlags;
			entity.Disposition = WorldEntity.DispositionHostile; // the trap has sprung - the boss attacks
			entity.Hostile = true;
			entity.LootContainer = boss.LootContainerTemplateId;
			entity.SpawnBody = body;
			await StampCombatKit(entity, boss);
			entity.Route.NoRespawn = true; // the corpse fades and the lure comes back in its place
			entity.Presentation.EncounterLureTemplateId = lure.NpcTemplateId;
			foreach (var sp in boss.Spells)
				entity.Spells.Add(new NpcSpellCast(sp.SpellId, NpcSpellEffectColumns.ToBuffData(sp.SpellId, sp.Duration, sp.DescriptorSlot3, sp.CastingLevel, sp.FlagA, sp.DescriptorSlot0, sp.DescriptorSlot8)));

			// Added to the zone only: the interest manager streams a new entity to nearby players on its next pass,
			// which is how the ambient pools spawn members mid-session too.
			zone.Add(entity);
			_logger.LogInformation("Encounter: {Lure} on map {Map} sprang into {Boss} (level {Level}) at ({X:F1}, {Z:F1}).", lure.Name, lure.MapId, boss.Name, entity.Level, position.X, position.Z);
			return entity;
		}

		/// <summary>
		///     The boss is gone: put its lure back where it stood, so the encounter can fire again.
		/// </summary>
		/// <remarks>
		///     Spawned from the lure's type at the boss's position, because the boss took the lure's exact spot, so
		///     that position is the lure's home.
		/// </remarks>
		public async Task<WorldEntity?> RestoreEncounterLure(WorldEntity boss)
		{
			ArgumentNullException.ThrowIfNull(boss);
			if (boss.Presentation.EncounterLureTemplateId is not { } lureTemplateId)
				return null;

			var lure = await _database.GetNpcByTemplateId(lureTemplateId);
			if (lure?.StatCore?.Health is not { } lureHealth || lure.StatCore.Level is not { } lureLevel)
				return null;

			var zone = _sim.World.ZoneForEntity(boss);
			var encounter = await _database.GetNpcEncounter(zone.MapId, lureTemplateId);
			var handle = _handles.Next();
			var entity = WorldEntity.ForNpc(handle, zone.MapId, boss.Position, boss.Rotation, lure.Name, VitalsFromWireHealth(lureHealth, lure.StatCore), lure.TemplateId);
			entity.InstanceId = zone.InstanceId;
			entity.Level = lureLevel;
			entity.SightRange = WorldState.SightRangeFor(null, lure.StatCore?.SightSkill);
			entity.Community = lure.StatCore?.Community;
			entity.Presentation.StartPosture(NpcSpawnBuilder.SitsOnTheGround(lure.StatCore));
			// The tier words the kill's experience and AA pay read (KillExperienceRules, AlternateAdvancementRules).
			entity.NpcType = lure.StatCore?.NpcType;
			entity.NpcFlags = lure.StatCore?.NpcFlags;
			entity.SpawnBody = NpcSpawnBuilder.BuildFromType(lure, handle, boss.Position, boss.Rotation, zone.PlayfieldToken,
				normalsetOverride: zone.IsEpic ? EpicDecorations.NormalsetFor(lure.StatCore) : null);
			await StampCombatKit(entity, lure);
			entity.Route.NoRespawn = true;
			entity.Presentation.ArmEncounter(encounter);

			zone.Add(entity);
			_logger.LogInformation("Encounter: {Lure} restored on map {Map} at ({X:F1}, {Z:F1}).", lure.Name, zone.MapId, boss.Position.X, boss.Position.Z);
			return entity;
		}

		/// <summary>
		///     An ambush: a goal advanced for the first time, or an object was opened, and springs an NPC on the player.
		/// </summary>
		/// <remarks>
		///     Spawned from its type, hostile, with no placement anywhere - the same shape as an encounter boss,
		///     triggered by quest progress or a use instead of proximity. It arrives with the player on its hate list,
		///     as both captured ambushers do: the quarry Bat Demon, and Tapah one frame after the Strong Gate's use
		///     (<c>HateListUpdateIIR</c>, level 21-22 barbarian capture frame 41027) though he lands 18 u from the gate.
		///     <para>
		///         The delay is real rather than cosmetic: in the quarry capture the trigger effects (item grant, goal
		///         progress, feedback) all land at t=315.6 and the body arrives at t=318.6, two distinct steps. It is
		///         scheduled rather than awaited so the trigger's own reply chain is not held up behind it.
		///     </para>
		///     <para>
		///         Where it lands is the ambush's fixed spot when it has one (Tapah's). Otherwise retail anchors the spawn
		///         on the interacted object, 3.6 units from the brick; this anchors on the player standing at it, which
		///         is the same spot to within the interaction range and needs no object identity to reach the
		///         progression engine. The offset direction is the player's own facing, so the ambusher lands in front
		///         of them. Either way it faces the player.
		///     </para>
		/// </remarks>
		public void ScheduleAmbush(INetworkClient client, NpcAmbush ambush)
		{
			ArgumentNullException.ThrowIfNull(client);
			ArgumentNullException.ThrowIfNull(ambush);

			var player = _sim.PlayerWorldEntity(client);
			if (player == null)
				return;

			var zone = _sim.World.ZoneForEntity(player);
			var position = ambush is { SpotX: { } x, SpotY: { } y, SpotZ: { } z }
				? new Vector3(x, y, z)
				: player.Position + Vector3.Transform(new Vector3(0, 0, 1), player.Rotation) * ambush.AnchorDistance;
			var facing = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(player.Position.X - position.X, player.Position.Z - position.Z));

			var delayMs = (int)MathF.Max(0, ambush.DelaySeconds * 1000);
			// On the player's zone loop, and only if they are still in that zone: they may have logged out, zoned or died
			// in the delay - an ambush with nobody to ambush is dropped rather than left standing in an empty quarry.
			Task.RunAfter(delayMs, () => _sim.RunInZoneOf(client, async () =>
			{
				if (_sim.PlayerWorldEntity(client) is not { } stillHere || stillHere.MapId != zone.MapId)
					return;

				await SpawnAmbusher(zone, ambush, position, facing, stillHere);
			}), _logger);
		}

		/// <summary>
		///     Stamp the three combat properties a type-built NPC would otherwise be missing: what it shoots with, how
		///     far, and which combos it swings.
		/// </summary>
		/// <remarks>
		///     These NPCs are built from a template and wear nothing - <c>NpcSpawnBuilder.BuildFromType</c> is called
		///     with no outfit here, unlike a placed spawn or an ambient pool member - so the weapon-derived half
		///     answers "unarmed", which is what they are. The value is in the class half: <c>NpcStatCore.ComboClass</c>
		///     is a harvested archetype that needs no equipment to say which family a mob swings. Without this an
		///     encounter boss or a quest ambusher fights with no combo at all, whatever its type states.
		/// </remarks>
		private async Task StampCombatKit(WorldEntity entity, NpcTemplate type)
		{
			var wielded = NpcWeapon.WieldedBy(type.StatCore, type.Equipment);
			entity.RangedAttacker = NpcWeapon.IsRanged(wielded);
			var body = NpcBodies.Of(type);
			entity.Swing = NpcWeapon.Swing(wielded, body);
			entity.Body = body;
			entity.DeathBehaviorId = NpcBodies.DeathBehaviorId(type.DeathBehaviorId, body);
			entity.DeathActivationTime = type.DeathActivationTime;
			entity.AttackRange = NpcWeapon.AttackRange(wielded, WorldState.NpcMeleeRange);
			entity.MeleeComboId = await _combos.NpcMeleeComboId(wielded);
			entity.Sidearm = NpcSidearm.PickOne(await _combos.NpcSidearms(type.TemplateId, wielded));
			entity.ClassComboIds = await _combos.NpcClassComboIds(wielded, entity.Level, type.StatCore?.ComboClass);
		}

		/// <summary>
		///     Killable vitals for a type-built NPC, from its stat core's health.
		/// </summary>
		/// <remarks>
		///     <c>NpcStatCore.Health</c> is the wire value, scaled ×100 like the wire <c>HealthMax</c>, while
		///     <see cref="EntityVitals" /> holds player-facing hit points (Saddur: stat core 46000, placement 460). Used
		///     unscaled, a level-5 Bat Demon got 18000 hit points instead of 180 and never visibly lost health.
		/// </remarks>
		internal static EntityVitals VitalsFromWireHealth(uint wireHealth, NpcStatCore? core = null)
		{
			var health = Math.Max(1u, wireHealth / CharacterStatId.HealthMax.GetScale());
			return EntityVitals.ForNpcType(health, core);
		}

		private async Task SpawnAmbusher(Zone zone, NpcAmbush ambush, Vector3 position, Quaternion rotation, WorldEntity target)
		{
			var type = await _database.GetNpcByTemplateId(ambush.NpcTemplateId);
			if (type?.StatCore?.Health is not { } health || type.StatCore.Level is not { } level)
			{
				// Warn rather than fail silently: an ambush whose type was never harvested springs nothing at all, and
				// the quest then looks exactly like one with no ambush wired.
				_logger.LogWarning("Ambush: {Trigger} on map {Map} names type {Type}, which has no usable stat core - nothing sprung.", Trigger(ambush), zone.MapId, ambush.NpcTemplateId);
				return;
			}

			var entity = await BuildHostileFromType(zone, type, health, level, position, rotation);
			// Sprung on the player who triggered it, whatever its sight range: Tapah lands 18 u from the gate and comes
			// for its opener. The grudge is what the simulation's aggro pass engages on, as for a summoned minion.
			entity.LastAttackerHandle = target.Handle;
			entity.LastCombatAt = DateTimeOffset.UtcNow;

			// Zone-only, as the encounter swap and the ambient pools are: the interest pass streams it to everyone in
			// range on its next tick, and the aggro pass puts the player on its hate list, which is what the captures
			// show arriving with it.
			zone.Add(entity);
			_logger.LogInformation("Ambush: {Trigger} sprang {Name} (level {Level}) on map {Map} at ({X:F1}, {Z:F1}).", Trigger(ambush), type.Name, level, zone.MapId, position.X, position.Z);
		}

		private static string Trigger(NpcAmbush ambush)
		{
			return ambush.TriggerWorldObjectId is { } obj ? $"object {obj}" : $"goal {ambush.GoalId}";
		}

		/// <summary>
		///     A creature's kit minions (<see cref="CreatureSummon" />): spawned from their type around the summoner, on
		///     the player it has just locked onto.
		/// </summary>
		/// <remarks>
		///     The Flesheater's two Lesser Feeders land 14-16 units from it and a couple of units from each other, and
		///     swing at once; so each is placed at the kit's distance on one random bearing, the second a few degrees
		///     round from the first, set to the ground there, and handed the player as the one who attacked it, which
		///     engages it on its first tick whatever its sight range. Like an ambusher they have no placement and do
		///     not come back.
		/// </remarks>
		public async Task SummonMinions(WorldEntity summoner, WorldEntity target)
		{
			if (summoner.Kit?.Summon is not { } summon || summoner.IsDead)
				return;

			var type = await _database.GetNpcByTemplateId(summon.TemplateId);
			if (type?.StatCore?.Health is not { } health || type.StatCore.Level is not { } level)
			{
				_logger.LogWarning("Summon: {Name} calls type {Type}, which has no usable stat core - nothing summoned.", summoner.Name, summon.TemplateId);
				return;
			}

			var zone = _sim.World.ZoneForEntity(summoner);
			var bearing = Random.Shared.NextSingle() * MathF.Tau;
			for (var i = 0; i < summon.Count; i++)
			{
				var angle = bearing + i * MinionSpreadRadians;
				var x = summoner.Position.X + MathF.Cos(angle) * summon.Distance;
				var z = summoner.Position.Z + MathF.Sin(angle) * summon.Distance;
				var y = _sim.Terrain?.StandingHeight(zone.MapId, x, z, summoner.Position.Y, MinionGroundTolerance) ?? summoner.Position.Y;
				var position = new Vector3(x, y, z);
				// Facing the player it is sent after.
				var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(target.Position.X - x, target.Position.Z - z));

				var minion = await BuildHostileFromType(zone, type, health, level, position, rotation);
				minion.LastAttackerHandle = target.Handle;
				minion.LastCombatAt = DateTimeOffset.UtcNow;
				zone.Add(minion);
			}

			_logger.LogInformation("Summon: {Name} called {Count} {Minion} on map {Map}.", summoner.Name, summon.Count, type.Name, zone.MapId);
		}

		/// <summary>Carries out one step of a world boss's summoning (<see cref="WorldBossRun" />).</summary>
		public async Task RunWorldBossStep(Zone zone, WorldBossRun run, WorldBossStep step)
		{
			var worldBoss = run.Event;
			switch (step)
			{
				case WorldBossStep.SpawnHeralds:
					await SpawnHeralds(zone, run);
					break;
				case WorldBossStep.HeraldsIntro:
					foreach (var herald in LivingHeralds(zone, run))
						await BroadcastBehavior(zone, herald, BehaviorId.BccAction, worldBoss.HeraldIntroAction);
					break;
				case WorldBossStep.Ritual:
					foreach (var herald in LivingHeralds(zone, run))
						await BroadcastBehavior(zone, herald, BehaviorId.Emote, worldBoss.RitualEmote);
					break;
				case WorldBossStep.SpawnBoss:
					await SpawnWorldBoss(zone, run);
					break;
				case WorldBossStep.BossIntro when run.Boss is { } handle && zone.TryGet(handle, out var boss) && !boss.IsDead:
					await BroadcastBehavior(zone, boss, BehaviorId.BccAction, worldBoss.BossIntroAction);
					break;
			}
		}

		/// <summary>
		///     The heralds on their spots, each built from its type as it stands (the Dragon Cultists are neutral). A herald
		///     the last summoning left standing goes first, so a summoning never doubles them.
		/// </summary>
		private async Task SpawnHeralds(Zone zone, WorldBossRun run)
		{
			foreach (var leftover in LivingHeralds(zone, run).ToList())
			{
				await _broadcastDespawn(leftover);
				_sim.World.Remove(leftover);
			}

			run.Heralds.Clear();
			foreach (var placement in run.Event.Heralds)
			{
				var type = await _database.GetNpcByTemplateId(placement.TemplateId);
				if (type?.StatCore?.Health is not { } health || type.StatCore.Level is not { } level)
				{
					_logger.LogWarning("World boss: {Boss}'s herald type {Type} has no usable stat core - not spawned.", run.Event.Name, placement.TemplateId);
					continue;
				}

				var herald = await BuildFromType(zone, type, health, level, placement.Position, placement.Rotation, false);
				zone.Add(herald);
				run.Heralds.Add(herald.Handle);
			}

			_logger.LogInformation("World boss: {Count} herald(s) begin summoning the {Boss} on map {Map}.", run.Heralds.Count, run.Event.Name, zone.MapId);
		}

		/// <summary>The boss lands on its spot, hostile, and its heralds become the first its flames strike.</summary>
		private async Task SpawnWorldBoss(Zone zone, WorldBossRun run)
		{
			var placement = run.Event.Boss;
			var type = await _database.GetNpcByTemplateId(placement.TemplateId);
			if (type?.StatCore?.Health is not { } health || type.StatCore.Level is not { } level)
			{
				// The run then finds no boss in the world and waits out its interval again.
				_logger.LogWarning("World boss: the {Boss}'s type {Type} has no usable stat core - not spawned.", run.Event.Name, placement.TemplateId);
				return;
			}

			var boss = await BuildFromType(zone, type, health, level, placement.Position, placement.Rotation, true);
			boss.Roams = run.Event.Roams;
			boss.Attackers = [];
			zone.Add(boss);
			run.Boss = boss.Handle;
			foreach (var herald in LivingHeralds(zone, run))
				herald.RitualFor = boss.Handle;

			_logger.LogInformation("World boss: the {Boss} 0x{Handle:X8} arrives on map {Map}.", run.Event.Name, boss.Handle, zone.MapId);
		}

		private static IEnumerable<WorldEntity> LivingHeralds(Zone zone, WorldBossRun run)
		{
			foreach (var handle in run.Heralds)
			{
				if (zone.TryGet(handle, out var herald) && !herald.IsDead)
					yield return herald;
			}
		}

		/// <summary>
		///     A scripted behaviour to everyone who has been sent the NPC. It goes out a fraction of a second after the
		///     spawn, as retail's does, so a viewer that has the spawn but has not yet built it still plays it.
		/// </summary>
		private static async Task BroadcastBehavior(Zone zone, WorldEntity npc, BehaviorId behavior, uint actionId)
		{
			var record = BehaviorControlCenterCodec.Build(BehaviorAnimations.ScriptedBehavior(npc.Handle, behavior, actionId, npc.NextBehaviorPhase()));
			foreach (var viewer in zone.PlayersInRange(npc.Position, WorldSimulation.PlayerInterestRange))
			{
				if (viewer.Client != null && viewer.Knowledge.Known.Contains(npc.Handle))
					await WorldIir.Send(viewer.Client, record);
			}
		}

		/// <summary>Carries out one step of a raid boss's script (<see cref="BossScript" />).</summary>
		public async Task RunBossStep(WorldEntity boss, BossStep step)
		{
			// A cast's summon needs no script: any creature whose kit has the cast leaves it.
			if (step is BossStep.Summon summon)
			{
				await SpawnCastSummon(boss, summon.What, summon.Position, summon.SinceBegin);
				return;
			}

			if (step is BossStep.HealBoss heal)
			{
				await HealBoss(boss, heal);
				return;
			}

			if (boss.Kit?.Script is not { } script)
				return;

			switch (step)
			{
				case BossStep.Speak speak:
					await SpeakBossLine(boss, script.Voice, speak.Stockphrase);
					break;
				case BossStep.SpeakTo speakTo:
					await SpeakBossLineTo(boss, script.Voice, speakTo.Player, speakTo.Stockphrase);
					break;
				case BossStep.Wave wave when script.Wave is { } adds:
					await SpawnBossWave(boss, adds, wave.Ordinal);
					break;
				case BossStep.Hazard hazard when hazard.Index < script.Hazards.Count:
					await SpawnBossWave(boss, script.Hazards[hazard.Index], hazard.Ordinal);
					break;
				case BossStep.HealthSpawn spawn when spawn.Index < script.HealthSpawns.Count:
					await SpawnAtHealth(boss, script.HealthSpawns[spawn.Index]);
					break;
				case BossStep.Pulled:
					await MoveDoors(boss, script.Doors?.ShutOnPull, false);
					break;
				case BossStep.Reset:
					await ClearBossAdds(boss);
					await Sacrifice.End(boss);
					await RestoreFirstForm(boss);
					await MoveDoors(boss, script.Doors?.OpenOnWipe, true);
					break;
				case BossStep.NextForm when script.NextForm is { } form:
					await ChangeForm(boss, form);
					break;
				case BossStep.Died:
					await Sacrifice.End(boss);
					await MoveDoors(boss, script.Doors?.OpenOnDeath, true);
					var zone = _sim.World.ZoneForEntity(boss);
					foreach (var spawn in script.DeathSpawns ?? [])
					{
						if (spawn.DelaySeconds > 0)
							zone.DeathSpawns.Add(spawn, boss.Name);
						else
							await SpawnDeathSpawn(zone, spawn, boss.Name);
					}

					break;
			}
		}

		/// <summary>
		///     A boss's line, to every player in its zone: the stock-phrase scry script, framed once to each player in the
		///     zone and sent to every one of them, as retail sends it.
		/// </summary>
		/// <remarks>
		///     Retail's raid capture shows each client the same start once per player in the room (19 to 24 records in
		///     one burst), each framed to that player's handle; the client plays the phrase once and asks for its text
		///     (<c>PlayStockphraseAsSubtitle</c>). [V2: a level 80 conqueror raid capture, map 6427, frames 3084-3126.]
		/// </remarks>
		internal async Task SpeakBossLine(WorldEntity boss, BossVoice voice, byte stockphrase)
		{
			var zone = _sim.World.ZoneForEntity(boss);
			var players = zone.PlayersInRange(boss.Position, float.MaxValue).Where(p => p.Client != null).ToList();
			var records = players.Select(p => BossLineRecord(p.Handle, boss.Handle, stockphrase, voice)).ToList();
			foreach (var player in players)
			foreach (var record in records)
				await WorldIir.Send(player.Client!, record);

			_logger.LogInformation("Boss: {Name} speaks {Voice} line {Line} to {Count} player(s) on map {Map}.", boss.Name, voice, stockphrase, players.Count, zone.MapId);
		}

		/// <summary>
		///     Speaks a boss's line to one player: the one record naming that player goes to everyone in the zone, as
		///     retail sends it, and only that player's client plays it.
		/// </summary>
		private async Task SpeakBossLineTo(WorldEntity boss, BossVoice voice, uint listener, byte stockphrase)
		{
			var zone = _sim.World.ZoneForEntity(boss);
			var record = BossLineRecord(listener, boss.Handle, stockphrase, voice);
			var players = zone.PlayersInRange(boss.Position, float.MaxValue).Where(p => p.Client != null).ToList();
			foreach (var player in players)
				await WorldIir.Send(player.Client!, record);

			_logger.LogInformation("Boss: {Name} speaks {Voice} line {Line} to player 0x{Player:X8} on map {Map}.", boss.Name, voice, stockphrase, listener, zone.MapId);
		}

		/// <summary>The record that has a client play a boss's stock phrase: <see cref="SpeakBossLine" />.</summary>
		internal static byte[] BossLineRecord(uint player, uint boss, byte stockphrase, BossVoice voice = BossVoice.Stockphrase)
		{
			var start = ScryScriptWithParamsCodec.Build(voice == BossVoice.NpcSpecific
				? new ScryScriptWithParams(BossScript.NpcSpecificStockphraseScriptId,
				[
					ScryScriptParam.Entity("SoundSourceNPC", EntityClass.Character, boss),
					new ScryScriptParam("Stockphrase1", "npc_specific_stock_" + stockphrase.ToString("00", CultureInfo.InvariantCulture))
				])
				: new ScryScriptWithParams(BossScript.StockphraseScriptId,
				[
					ScryScriptParam.Entity("SourceChar", EntityClass.Character, boss),
					new ScryScriptParam("StockphraseNr", stockphrase.ToString(CultureInfo.InvariantCulture)),
					.. voice == BossVoice.Stockphrase ? [new ScryScriptParam("Use3DVoice", "0")] : Array.Empty<ScryScriptParam>()
				]));
			return GameActionListCodec.Build(new GameActionListIIR(player, ScryScriptWithParamsCodec.StartTypeId, 0, start));
		}

		/// <summary>
		///     A boss's wave: its adds at the wave's spots, each handed the player the boss is fighting so it engages on its
		///     first tick, as the captured adds do (each pulled within a second of appearing).
		/// </summary>
		private async Task SpawnBossWave(WorldEntity boss, BossWave wave, int ordinal)
		{
			if (boss.IsDead)
				return;

			var zone = _sim.World.ZoneForEntity(boss);
			var picked = wave.RandomSpot ? wave.Spots[Random.Shared.Next(wave.Spots.Count)] : (Vector3?)null;
			for (var i = 0; i < wave.TemplateIds.Count; i++)
			{
				var type = await _database.GetNpcByTemplateId(wave.TemplateIds[i]);
				if (type?.StatCore?.Health is not { } health || type.StatCore.Level is not { } level)
				{
					_logger.LogWarning("Boss: {Name}'s wave calls type {Type}, which has no usable stat core - not spawned.", boss.Name, wave.TemplateIds[i]);
					continue;
				}

				var spot = picked ?? wave.SpotFor(ordinal, i);
				var y = _sim.Terrain?.StandingHeight(zone.MapId, spot.X, spot.Z, spot.Y, MinionGroundTolerance) ?? spot.Y;
				var position = spot with { Y = y };
				var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(boss.Position.X - spot.X, boss.Position.Z - spot.Z));

				var add = await BuildHostileFromType(zone, type, health, level, position, rotation);
				add.WaveOf = boss.Handle;
				if (wave.LifetimeSeconds is { } lifetime)
				{
					add.DespawnAt = DateTimeOffset.UtcNow.AddSeconds(lifetime);
					add.AuraCooldown = add.Kit?.Aura?.FirstSeconds ?? 0;
				}
				if (boss.AggroTarget is { } target)
				{
					add.LastAttackerHandle = target.Handle;
					add.LastCombatAt = DateTimeOffset.UtcNow;
				}

				zone.Add(add);
			}

			_logger.LogInformation("Boss: {Name} brings in wave {Wave} ({Count} add(s)) on map {Map}.", boss.Name, ordinal + 1, wave.TemplateIds.Count, zone.MapId);
		}

		/// <summary>
		///     The creature a landed cast leaves (<see cref="CastSummon" />): hostile, standing where the cast put it, facing
		///     the way its caster faces, and gone when its lifetime is up. It counts among the caster's adds, so a wipe
		///     takes it away too.
		/// </summary>
		private async Task SpawnCastSummon(WorldEntity caster, CastSummon summon, Vector3 spot, double sinceBegin)
		{
			if (caster.IsDead)
				return;

			var zone = _sim.World.ZoneForEntity(caster);
			var type = await _database.GetNpcByTemplateId(summon.TemplateId);
			if (type?.StatCore?.Health is not { } health || type.StatCore.Level is not { } level)
			{
				_logger.LogWarning("Boss: {Name}'s cast leaves type {Type}, which has no usable stat core - not spawned.", caster.Name, summon.TemplateId);
				return;
			}

			var y = _sim.Terrain?.StandingHeight(zone.MapId, spot.X, spot.Z, spot.Y, MinionGroundTolerance) ?? spot.Y;
			var helper = await BuildHostileFromType(zone, type, health, level, spot with { Y = y }, caster.Rotation);
			helper.WaveOf = caster.Handle;
			helper.DespawnAt = DateTimeOffset.UtcNow.AddSeconds(summon.LifetimeSeconds - sinceBegin);
			if (summon.Kit is { } kit)
				helper.Kit = kit;
			helper.AuraCooldown = helper.Kit?.Aura?.FirstSeconds ?? 0;
			if (!summon.Waits && caster.AggroTarget is { } target)
			{
				helper.LastAttackerHandle = target.Handle;
				helper.LastCombatAt = DateTimeOffset.UtcNow;
			}

			zone.Add(helper);
		}

		/// <summary>
		///     The creature a boss's falling health brings in (<see cref="BossHealthSpawn" />), and the line that greets it. A
		///     hostile one is handed the player the boss is fighting. It counts among the boss's adds, so a wipe takes it away.
		/// </summary>
		internal async Task SpawnAtHealth(WorldEntity boss, BossHealthSpawn spawn)
		{
			if (boss.IsDead)
				return;

			var type = await _database.GetNpcByTemplateId(spawn.TemplateId);
			if (type?.StatCore?.Health is not { } health || type.StatCore.Level is not { } level)
			{
				_logger.LogWarning("Boss: {Name}'s health calls type {Type}, which has no usable stat core - not spawned.", boss.Name, spawn.TemplateId);
				return;
			}

			var zone = _sim.World.ZoneForEntity(boss);
			var arrival = await BuildFromType(zone, type, health, level, spawn.Position, spawn.Rotation, spawn.Fights || type.StatCore.Disposition == WorldEntity.DispositionHostile);
			arrival.WaveOf = boss.Handle;
			if (arrival.Hostile && boss.AggroTarget is { } target)
			{
				arrival.LastAttackerHandle = target.Handle;
				arrival.LastCombatAt = DateTimeOffset.UtcNow;
			}

			zone.Add(arrival);
			_logger.LogInformation("Boss: {Name} at {Percent}% health brings in {Arrival} on map {Map}.", boss.Name, spawn.BelowHealthPercent, type.Name, zone.MapId);

			if (spawn.Herald is { } herald && zone.Entities.FirstOrDefault(e => e.NpcTemplateId == herald.TemplateId && !e.IsDead) is { Kit.Script: { } script } speaker)
				await SpeakBossLine(speaker, script.Voice, herald.Stockphrase);
		}

		/// <summary>
		///     A boss's next form takes over: the first leaves the room, and the next stands at its own spot on the same
		///     share of health, already fighting the player the first one was.
		/// </summary>
		/// <remarks>
		///     Every captured change shows the next form's first health record at the percent the last form's ended on
		///     (Master Gyas: 49.17, 47.7, 48.06 and 49.03; Chatha: 59.7). [V2: the captured raids of maps 3032 and 3044.]
		/// </remarks>
		internal async Task ChangeForm(WorldEntity boss, BossNextForm form)
		{
			if (boss.IsDead)
				return;

			var type = await _database.GetNpcByTemplateId(form.TemplateId);
			if (type?.StatCore?.Health is not { } health || type.StatCore.Level is not { } level)
			{
				_logger.LogWarning("Boss: {Name} changes into type {Type}, which has no usable stat core - it stays as it is.", boss.Name, form.TemplateId);
				return;
			}

			var zone = _sim.World.ZoneForEntity(boss);
			var next = await BuildHostileFromType(zone, type, health, level, form.Position, form.Rotation);
			if (boss.Vitals is { MaxHealth: > 0 } old && next.Vitals is { } vitals)
				vitals.Health = Math.Max(1, (uint)(vitals.MaxHealth * ((double)old.Health / old.MaxHealth)));
			if (boss.AggroTarget is { } target)
			{
				next.LastAttackerHandle = target.Handle;
				next.LastCombatAt = DateTimeOffset.UtcNow;
			}

			await ClearBossAdds(boss);
			await _broadcastDespawn(boss);
			_sim.World.Remove(boss);
			next.FirstForm = boss;
			zone.Add(next);
			_logger.LogInformation("Boss: {Name} changes form on map {Map}.", boss.Name, zone.MapId);
		}

		/// <summary>
		///     The fight ended with a boss in its second form: that form leaves, and the first stands on its own spot again at
		///     full health, ready to be pulled from the start.
		/// </summary>
		/// <remarks>
		///     No capture shows a wipe on a second form. This follows what a wipe does to every other captured boss, which
		///     stands again as it was before the pull. [V0: second form on a wipe]
		/// </remarks>
		private async Task RestoreFirstForm(WorldEntity boss)
		{
			var zone = _sim.World.ZoneForEntity(boss);
			// The first form's own fight can end in the tick it changes in, which leaves its reset to run after the change.
			var form = boss.FirstForm != null
				? boss
				: zone.Entities.FirstOrDefault(e => e.FirstForm == boss);
			if (form is not { FirstForm: { } first, IsDead: false })
				return;

			await _broadcastDespawn(form);
			_sim.World.Remove(form);
			first.ForgetFight();
			first.StandAnew();
			zone.Add(first);
			_logger.LogInformation("Boss: {Name} stands in its first form again on map {Map}.", first.Name, zone.MapId);
		}

		/// <summary>Opens or shuts the doors of a boss's room by name, leaving alone one that already stands that way.</summary>
		private async Task MoveDoors(WorldEntity boss, IReadOnlyList<string>? names, bool open)
		{
			var zone = _sim.World.ZoneForEntity(boss);
			foreach (var name in names ?? [])
			{
				if (!await MoveDoor(zone, name, open))
					_logger.LogWarning("Boss: {Name}'s door '{Door}' is not on map {Map}.", boss.Name, name, zone.MapId);
			}
		}

		/// <summary>Opens or shuts every door of that name on the map; false when it has none.</summary>
		internal static async Task<bool> MoveDoor(Zone zone, string name, bool open)
		{
			var doors = zone.WorldObjects.Where(o => o.Row.Name == name).ToList();
			foreach (var door in doors)
				await WorldObjectService.MoveDoor(zone, door, open);
			return doors.Count > 0;
		}

		/// <summary>
		///     Brings in a creature for an encounter, after whoever <paramref name="boss" /> is fighting. It goes with that
		///     boss's adds, and after <paramref name="lifetimeSeconds" /> if it has one.
		/// </summary>
		internal async Task<WorldEntity?> Bring(Zone zone, uint templateId, Vector3 spot, WorldEntity? boss, double? lifetimeSeconds, bool hostile = true,
			Quaternion? rotation = null)
		{
			var type = await _database.GetNpcByTemplateId(templateId);
			if (type?.StatCore?.Health is not { } health || type.StatCore.Level is not { } level)
			{
				_logger.LogWarning("Boss: {Name}'s fight calls type {Type}, which has no usable stat core - not spawned.", boss?.Name, templateId);
				return null;
			}

			var arrival = await BuildFromType(zone, type, health, level, spot, rotation ?? Quaternion.Identity, hostile);
			arrival.WaveOf = boss?.Handle;
			if (lifetimeSeconds is { } lifetime)
			{
				arrival.DespawnAt = DateTimeOffset.UtcNow.AddSeconds(lifetime);
				arrival.AuraCooldown = arrival.Kit?.Aura?.FirstSeconds ?? 0;
			}

			if (hostile && boss?.AggroTarget is { } target)
			{
				arrival.LastAttackerHandle = target.Handle;
				arrival.LastCombatAt = DateTimeOffset.UtcNow;
			}

			zone.Add(arrival);
			return arrival;
		}

		/// <summary>Takes a creature out of the world, with no death.</summary>
		internal async Task Dismiss(WorldEntity entity)
		{
			await _broadcastDespawn(entity);
			_sim.World.Remove(entity);
		}

		/// <summary>Sets a creature down somewhere else in its room at once.</summary>
		internal static async Task Place(Zone zone, WorldEntity entity, Vector3 spot)
		{
			entity.Position = spot;
			entity.MoveFrom = spot;
			entity.ResetMoveStream();
			entity.FacingTargetHandle = null;
			await ToViewers(zone, entity, SetPosCodec.Build(entity.Handle, spot, default, 0x01));
		}

		/// <summary>An encounter's timed effect on a player or a creature: shown to everyone who sees them, and ended when its time is up.</summary>
		internal static async Task PutEffect(Zone zone, WorldEntity on, uint caster, uint spell, uint centiseconds)
		{
			await ToViewers(zone, on, KunWhuSacrifice.EffectRecord(on.Handle, caster, on.Level, spell, centiseconds, ServerUptimeClock.ExpiryFromNow(centiseconds * 10UL)));
			zone.EncounterEffects.RemoveAll(e => e.On == on.Handle && e.Spell == spell);
			zone.EncounterEffects.Add(new EncounterEffect(on.Handle, caster, spell) { Seconds = centiseconds / 100.0 });
		}

		private static async Task EndEffects(Zone zone, double deltaSeconds)
		{
			foreach (var effect in zone.EncounterEffects.ToList())
			{
				effect.Seconds -= deltaSeconds;
				if (effect.Seconds > 0)
					continue;

				zone.EncounterEffects.Remove(effect);
				if (zone.TryGet(effect.On, out var on))
					await ToViewers(zone, on, NpcCombatService.BuffEndRecord(on.Handle, effect.Caster, effect.Spell));
			}
		}

		/// <summary>
		///     An add's cast healing the boss it came in for. The record names the boss as its own healer, as retail's does.
		///     [V2: the level 80 necromancer capture, map 6312, frame 88090.]
		/// </summary>
		private async Task HealBoss(WorldEntity add, BossStep.HealBoss heal)
		{
			var zone = _sim.World.ZoneForEntity(add);
			if (add.WaveOf is not { } handle || !zone.TryGet(handle, out var boss) || boss is not { IsDead: false, Vitals: { } vitals })
				return;

			var health = (int)(vitals.MaxHealth * heal.Percent / 100);
			vitals.ApplyHealthDelta(health);
			await ToViewers(zone, boss, CombatService.CreatureSpellRecord(handle, vitals.Health, health, (uint)DamageSchool.Generic, handle, heal.SpellBaseId, boss.Level));
		}

		/// <summary>One record about <paramref name="subject" /> to every player who has it streamed.</summary>
		internal static async Task ToViewers(Zone zone, WorldEntity subject, byte[] record)
		{
			foreach (var viewer in zone.Entities.Where(e => e is { IsPlayer: true, Client.Session.WorldEntered: true }).ToList())
			{
				if (ReferenceEquals(viewer, subject) || viewer.Knowledge.Known.Contains(subject.Handle))
					await WorldIir.Send(viewer.Client!, record);
			}
		}

		/// <summary>The fight ended with the boss alive: its living adds leave with it.</summary>
		private async Task ClearBossAdds(WorldEntity boss)
		{
			var zone = _sim.World.ZoneForEntity(boss);
			foreach (var add in zone.Entities.Where(e => e.WaveOf == boss.Handle && !e.IsDead).ToList())
			{
				await _broadcastDespawn(add);
				_sim.World.Remove(add);
			}
		}

		/// <summary>
		///     The creature a boss's death brings in, unless one is already standing in the zone (a boss that respawned and
		///     died again does not bring a second).
		/// </summary>
		/// <param name="zone">The zone the boss died in.</param>
		/// <param name="next">What its death brings.</param>
		/// <param name="bossName">The boss that died, for the log.</param>
		public async Task SpawnDeathSpawn(Zone zone, BossDeathSpawn next, string bossName)
		{
			if (zone.Entities.Any(e => e.NpcTemplateId == next.TemplateId && !e.IsDead))
				return;

			var type = await _database.GetNpcByTemplateId(next.TemplateId);
			if (type?.StatCore?.Health is not { } health || type.StatCore.Level is not { } level)
			{
				_logger.LogWarning("Boss: {Name}'s death calls type {Type}, which has no usable stat core - nothing spawned.", bossName, next.TemplateId);
				return;
			}

			zone.Add(await BuildHostileFromType(zone, type, health, level, next.Position, next.Rotation));
			_logger.LogInformation("Boss: {Name}'s death brings in {Next} on map {Map}.", bossName, type.Name, zone.MapId);
		}

		// Two summoned Lesser Feeders stand about 2 units apart at 15 units out: some 8 degrees of arc.
		private const float MinionSpreadRadians = 0.14f;

		// How far above or below the summoner a minion's ground may be found. A captured pair stood about 4 units below
		// their Flesheater.
		private const float MinionGroundTolerance = 8f;

		/// <summary>
		///     A hostile NPC built whole from its type, as an ambusher or a summoned minion is: no placement, no respawn.
		/// </summary>
		private Task<WorldEntity> BuildHostileFromType(Zone zone, NpcTemplate type, uint health, uint level, Vector3 position, Quaternion rotation)
		{
			return BuildFromType(zone, type, health, level, position, rotation, true);
		}

		/// <summary>
		///     An NPC built whole from its type: no placement, no respawn. Hostile, it attacks on arrival; otherwise it
		///     keeps the disposition its type states.
		/// </summary>
		private async Task<WorldEntity> BuildFromType(Zone zone, NpcTemplate type, uint health, uint level, Vector3 position, Quaternion rotation, bool hostile)
		{
			var handle = _handles.Next();
			var entity = WorldEntity.ForNpc(handle, zone.MapId, position, rotation, type.Name, VitalsFromWireHealth(health, type.StatCore), type.TemplateId);
			entity.InstanceId = zone.InstanceId;
			entity.Level = level;
			entity.SightRange = WorldState.SightRangeFor(null, type.StatCore?.SightSkill);
			entity.Community = type.StatCore?.Community;
			entity.Presentation.StartPosture(NpcSpawnBuilder.SitsOnTheGround(type.StatCore));
			// The tier words the kill's experience and AA pay read (KillExperienceRules, AlternateAdvancementRules).
			entity.NpcType = type.StatCore?.NpcType;
			entity.NpcFlags = type.StatCore?.NpcFlags;
			entity.Disposition = hostile
				? WorldEntity.DispositionHostile // it is there to fight - it attacks on arrival
				: type.StatCore?.Disposition ?? WorldEntity.DispositionFriendly;
			entity.Hostile = entity.Disposition == WorldEntity.DispositionHostile;
			entity.LootContainer = type.LootContainerTemplateId;
			entity.SpawnBody = NpcSpawnBuilder.BuildFromType(type, handle, position, rotation, zone.PlayfieldToken,
				normalsetOverride: zone.IsEpic ? EpicDecorations.NormalsetFor(type.StatCore) : null);
			await StampCombatKit(entity, type);
			entity.Route.NoRespawn = true; // the corpse fades: a one-off, not a placement that comes back
			if (entity.Kit?.Wears is { } worn)
				entity.SelfBuff = new SelfBuff(worn.SpellBaseId, worn.DurationCentiseconds, ServerUptimeClock.Milliseconds) { Shields = worn.Shields };
			foreach (var sp in type.Spells)
				entity.Spells.Add(new NpcSpellCast(sp.SpellId, NpcSpellEffectColumns.ToBuffData(sp.SpellId, sp.Duration, sp.DescriptorSlot3, sp.CastingLevel, sp.FlagA, sp.DescriptorSlot0, sp.DescriptorSlot8)));

			return entity;
		}
	}
}
