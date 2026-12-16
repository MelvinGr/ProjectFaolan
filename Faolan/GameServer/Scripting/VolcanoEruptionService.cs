using System;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network;
using Faolan.Core.Network.Constants;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Progression;
using Faolan.GameServer.Combat;
using Faolan.GameServer.Wire;
using Faolan.GameServer.World;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.Scripting
{
	/// <summary>
	///     Runs the Tortage volcano's eruption for one player from For the King's scene until they leave the map: the
	///     meteor script's phases, Scorched Skin on its cadence, and the burning victims as the player reaches each group.
	///     What it sends and when is <see cref="VolcanoEruption" />.
	/// </summary>
	/// <remarks>
	///     Everything about the player runs on the player's zone loop and checks first that the eruption is still theirs
	///     (<see cref="Live" />): a zone change builds a new connection, so the run ends with the old one. A victim, once
	///     spawned, runs on its own zone loop to its removal even if the player has gone.
	/// </remarks>
	/// <param name="actors">Spawns and removes the victims. Optional only for tests that build no world.</param>
	public sealed class VolcanoEruptionService(WorldSimulation sim, BuffService buffs, ILogger logger, NpcBroadcaster? actors = null)
	{
		private readonly ConcurrentDictionary<INetworkClient, EruptionRun> _runs = new();

		/// <summary>Starts the eruption for the player <see cref="VolcanoEruption.AfterSceneSeconds" /> after For the King's scene ends.</summary>
		public void StartAfterScene(INetworkClient client)
		{
			Task.RunAfter(TimeSpan.FromSeconds(VolcanoEruption.AfterSceneSeconds), () => sim.RunInZoneOf(client, () => Start(client)), logger);
		}

		/// <summary>Whether the player has an eruption running.</summary>
		public bool IsErupting(INetworkClient client)
		{
			return _runs.TryGetValue(client, out var run) && Live(client, run);
		}

		private Task Start(INetworkClient client)
		{
			if (sim.PlayerWorldEntity(client) is not { MapId: VolcanoEruption.MapId } player || IsErupting(client))
				return Task.CompletedTask;

			var run = new EruptionRun(player);
			_runs[client] = run;
			logger.LogInformation("Eruption: the volcano erupts for {Player}.", player.Name);

			foreach (var (phase, index) in VolcanoEruption.Phases.Select((p, i) => (p, i)))
			{
				OnPlayer(client, run, phase.StartSeconds, () => StartPhase(client, run, index));
				if (phase.StopSeconds is { } stop)
					OnPlayer(client, run, stop, () => StopPhase(client, run));
			}

			OnPlayer(client, run, VolcanoEruption.Burn.FirstSeconds, () => Burn(client, run));
			OnPlayer(client, run, VolcanoEruption.PollSeconds, () => Poll(client, run));
			return Task.CompletedTask;
		}

		// The run is the player's current one, and they are still on the volcano on this connection.
		private bool Live(INetworkClient client, EruptionRun run)
		{
			return !run.Ended && !client.IsStopped && _runs.TryGetValue(client, out var current) && current == run && sim.PlayerWorldEntity(client) == run.Player &&
			       run.Player.MapId == VolcanoEruption.MapId;
		}

		// Runs `work` on the player's zone after `seconds`, if the run is still live then; otherwise ends the run.
		private void OnPlayer(INetworkClient client, EruptionRun run, float seconds, Func<Task> work)
		{
			Task.RunAfter(TimeSpan.FromSeconds(seconds), () =>
			{
				if (Live(client, run))
					return sim.RunInZoneOf(client, () => Live(client, run) ? work() : Task.CompletedTask);

				End(client, run, "left the volcano");
				return Task.CompletedTask;
			}, logger);
		}

		private static async Task StartPhase(INetworkClient client, EruptionRun run, int index)
		{
			run.PhaseRunning = true;
			await WorldIir.Send(client, BuildPhaseStart(client.Session.Character.Id, VolcanoEruption.Phases[index]));
		}

		private static async Task StopPhase(INetworkClient client, EruptionRun run)
		{
			if (!run.PhaseRunning)
				return;

			run.PhaseRunning = false;
			await WorldIir.Send(client, BuildPhaseStop(client.Session.Character.Id));
		}

		// Leaving: a teleport stops the meteors first, as retail stops them before the player is moved (frame 105701).
		// A logout or a death that moves the player needs nothing - the connection or the entity is gone.
		private async Task Poll(INetworkClient client, EruptionRun run)
		{
			if (client.Session.IsTeleportingOut)
			{
				await StopPhase(client, run);
				End(client, run, "is leaving the volcano");
				return;
			}

			for (var group = 0; group < VolcanoEruption.Victims.Length; group++)
			{
				var victims = VolcanoEruption.Victims[group];
				if (!run.Triggered.Contains(group) && Vector3.Distance(run.Player.Position, victims.Trigger) <= VolcanoEruption.TriggerRadius)
				{
					run.Triggered.Add(group);
					logger.LogInformation("Eruption: {Player} reached victim group {Group}.", run.Player.Name, group + 1);
					foreach (var victim in victims.Victims)
						OnPlayer(client, run, victim.DelaySeconds, () => Victim(client, victims, victim));
				}
			}

			OnPlayer(client, run, VolcanoEruption.PollSeconds, () => Poll(client, run));
		}

		private void End(INetworkClient client, EruptionRun run, string why)
		{
			if (run.Ended)
				return;

			run.Ended = true;
			_runs.TryRemove(new(client, run));
			logger.LogInformation("Eruption: ended for {Player} - {Why}.", run.Player.Name, why);
		}

		// One Scorched Skin landing: the buff, its ticks, its early end, and the next landing.
		private async Task Burn(INetworkClient client, EruptionRun run)
		{
			var burn = VolcanoEruption.Burn;
			var self = client.Session.Character.Id;
			var wireSpell = burn.SpellId << 8;
			await buffs.ApplySpell(client, self, self, wireSpell);

			for (var tick = 1; tick <= burn.Ticks; tick++)
				OnPlayer(client, run, tick * burn.TickSeconds, () => BurnTick(client, run.Player));
			OnPlayer(client, run, burn.EndSeconds, () => buffs.SendBuffRemoval(client, self, self, wireSpell));
			OnPlayer(client, run, burn.PeriodSeconds, () => Burn(client, run));
		}

		/// <summary>
		///     One Scorched Skin tick on the player. The <c>StatDamage</c> is the whole update: it carries the health after
		///     the hit, which the client writes unconditionally (FUN_008d5960), and retail sends no health
		///     <c>StatUpdate</c> during a burn (frames 102687-102804). The death is the death tick's, as for a fall: it
		///     notices the health at zero.
		/// </summary>
		internal static async Task BurnTick(INetworkClient client, WorldEntity player)
		{
			if (player.Vitals is not { IsDead: false } vitals || player.GodMode)
				return;

			var amount = (int)(vitals.MaxHealth * (uint)VolcanoEruption.Burn.PercentOfMaxHealth / 100);
			if (amount == 0)
				return;

			vitals.ApplyHealthDelta(-amount);
			await WorldIir.Send(client, BuildBurnTick(player.Handle, vitals.Health, amount, player.Level));
		}

		// A victim appears burning, flees, throws its arms up and dies; its body then goes the way of every corpse.
		private async Task Victim(INetworkClient client, EruptionVictimGroup group, EruptionVictim victim)
		{
			if (actors == null || await actors.SpawnSceneActor(client, victim.NpcTemplateId, victim.Position, victim.Facing) is not { } npc)
				return;

			var zone = sim.World.ZoneForEntity(npc);
			if (group.Startles)
				await ToViewers(zone, npc, QuestCutsceneService.BuildBehavior(npc.Handle, VolcanoEruption.StartleBehaviorId, npc.NextBehaviorPhase()));

			OnVictim(npc, VolcanoEruption.BurnSeconds, async () =>
			{
				await ToViewers(zone, npc, BuildVictimBurn(npc.Handle, ServerUptimeClock.ExpiryFromNow(VolcanoEruption.VictimBurnCentiseconds * 10UL)));
				await ToViewers(zone, npc, QuestCutsceneService.BuildBehavior(npc.Handle, VolcanoEruption.BurningBehaviorId, npc.NextBehaviorPhase()));
			});
			OnVictim(npc, VolcanoEruption.FleeSeconds, () => ToViewers(zone, npc, QuestCutsceneService.BuildWalk(npc.Handle, new SceneWalk("victim", victim.Flee, null))));
			OnVictim(npc, victim.EmoteSeconds, () => ToViewers(zone, npc,
				BehaviorControlCenterCodec.Build(BehaviorAnimations.AmbientEmote(npc.Handle, VolcanoEruption.DeathThroesEmoteId, npc.NextBehaviorPhase(),
					VolcanoEruption.DeathThroesCentiseconds))));
			OnVictim(npc, victim.DeathSeconds, async () =>
			{
				npc.Position = victim.DiesAt;
				if (npc.Vitals != null)
					npc.Vitals.Health = 0;
				foreach (var record in BuildVictimDeath(npc.Handle, victim.DiesAt, npc.NextBehaviorPhase()))
					await ToViewers(zone, npc, record);
			});
			// The body's teardown is the ordinary corpse's: the fade CorpseFadeSeconds after the death and the quit
			// CorpseQuitDelaySeconds after that (victims 0x13252-0x13256: fades f104863-105066, about 30.5 s after
			// their deaths, quits 2.5 s later).
			var fadeAt = victim.DeathSeconds + (float)WorldEntity.CorpseFadeSeconds;
			OnVictim(npc, fadeAt, () => ToViewers(zone, npc, BuildVictimFade(npc.Handle)));
			OnVictim(npc, fadeAt + (float)WorldEntity.CorpseQuitDelaySeconds, () => actors.RemoveSceneActor(npc));
		}

		private void OnVictim(WorldEntity npc, float seconds, Func<Task> work)
		{
			Task.RunAfter(TimeSpan.FromSeconds(seconds), () => sim.RunInZoneOf(npc, work), logger);
		}

		private static async Task ToViewers(Zone zone, WorldEntity npc, byte[] record)
		{
			foreach (var viewer in zone.PlayersInRange(npc.Position, WorldSimulation.PlayerInterestRange))
			{
				if (viewer.Client != null && viewer.Knowledge.Known.Contains(npc.Handle))
					await WorldIir.Send(viewer.Client, record);
			}
		}

		/// <summary>A meteor phase's start on the player: the script and its particle list.</summary>
		internal static byte[] BuildPhaseStart(uint player, EruptionPhase phase)
		{
			var start = ScryScriptWithParamsCodec.Build(new ScryScriptWithParams(VolcanoEruption.ScriptId, phase.Params.Select(p => new ScryScriptParam(p.Key, p.Value)).ToList()));
			return GameActionListCodec.Build(new GameActionListIIR(player, ScryScriptWithParamsCodec.StartTypeId, 0, start));
		}

		/// <summary>The meteor script's stop.</summary>
		internal static byte[] BuildPhaseStop(uint player)
		{
			return GameActionListCodec.Build(new GameActionListIIR(player, VistaScryActionCodec.StopTypeId, 0, VistaScryActionCodec.Build(VistaScryActions.Stop(VolcanoEruption.ScriptId))));
		}

		/// <summary>
		///     One Scorched Skin tick: the player hurts themself, naming the spell, with the health left and the amount in
		///     display units. The tick's magnitude word is the player's level (21 on every captured tick of a level 21 player).
		/// </summary>
		internal static byte[] BuildBurnTick(uint player, uint healthAfter, int amount, uint level)
		{
			var scale = StatDisplayScale.Of((uint)CharacterStatId.HealthCurrent);
			return StatDamageCodec.Build(StatDamages.Combat(player, healthAfter * scale, -amount * (int)scale, 0, player, 1, VolcanoEruption.Burn.SpellId, level));
		}

		/// <summary>Volcanic Burn landing on a victim, with no caster.</summary>
		internal static byte[] BuildVictimBurn(uint victim, ulong expiryStamp)
		{
			var data = MagicBuffDatas.ApplyNoCaster(VolcanoEruption.VictimBurnSpellId, VolcanoEruption.VictimBurnCentiseconds, expiryStamp, VolcanoEruption.VictimBurnLevel);
			return MagicBuffCodec.Build(new MagicBuffIIR(victim, 0, VolcanoEruption.VictimBurnSpellId, MagicBuffIds.FormApply, null, MagicBuffDataCodec.Build(data)));
		}

		/// <summary>A victim's death, in retail's order: the pose where it fell, the burn's end, the death animation.</summary>
		internal static ImmutableArray<byte[]> BuildVictimDeath(uint victim, Vector3 at, uint phase)
		{
			return
			[
				MoveTaskCodec.Build(DeathSequence.Pose(victim, at)),
				MagicBuffCodec.Build(new MagicBuffIIR(victim, 0, VolcanoEruption.VictimBurnSpellId, MagicBuffIds.FormEnd, null, [])),
				BehaviorControlCenterCodec.Build(DeathSequence.Bcc(victim, DeathSequence.HumanoidDeathBehaviorId, phase))
			];
		}

		/// <summary>A victim's body fading out: the Character-class fade every corpse gets.</summary>
		internal static byte[] BuildVictimFade(uint victim)
		{
			return N3ToClientFadeCodec.Build(EntityClass.Character, victim, WorldEntity.CorpseFadeAnimationSeconds);
		}

		private sealed class EruptionRun(WorldEntity player)
		{
			public WorldEntity Player { get; } = player;
			public bool PhaseRunning { get; set; }
			public bool Ended { get; set; }
			public System.Collections.Generic.HashSet<int> Triggered { get; } = [];
		}
	}
}
