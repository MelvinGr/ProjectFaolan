using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Progression;
using Faolan.GameServer.Wire;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.World
{
	/// <summary>The trapped hall of one Black Castle: whether its jets burn, and which plates are held down.</summary>
	public sealed class FireRun
	{
		public bool Burning { get; set; } = true;

		/// <summary>The plates someone stands on, by DisplayId.</summary>
		internal HashSet<uint> Down { get; } = [];

		public double NextBurn { get; set; }
	}

	/// <summary>
	///     The fire traps of the Black Castle (map 3001): six jets across a hall with a pair of pressure plates at each end.
	///     The fire is out while both plates of one end are held down, so a group crosses in halves.
	/// </summary>
	/// <remarks>
	///     In the captures the jets go out as the second plate of an end goes down (four times) and one plate alone does
	///     nothing. They light again as someone steps off and leaves neither end held, except during a fight with the hall's
	///     mantises, when they stayed out until a plate was next left after it. [V2: a level 41 barbarian's group, map 3001]
	///     Nobody was ever burned, so what the fire takes and exactly where it reaches are guesses. [V0: what the Black
	///     Castle's fire traps do]
	/// </remarks>
	internal sealed class FireTraps(ILogger logger)
	{
		private const uint BlackCastle = 3001;
		internal const uint JetEffect = 3806005, JetAttractor = 0x23; // special_firebreathing_statue
		internal const string PlateDown = "pressure_plate_idle_down", PlateUp = "pressure_plate_idle";

		/// <summary>The two plates of each end, by DisplayId.</summary>
		internal static readonly uint[][] Ends = [[3812292, 3812293], [3812290, 3812291]];

		/// <summary>The jets, by DisplayId, in the order retail lights them.</summary>
		internal static readonly uint[] Jets = [3825200, 3825203, 3825201, 3825204, 3825202, 3825205];

		internal const double BurnSeconds = 1;
		internal const int BurnPercent = 5;

		// The plates' drawn half-width, and the height a character standing on one can be at.
		private const float PlateReach = 1.6f, PlateHeight = 2f;

		public async Task Tick(Zone zone, double deltaSeconds)
		{
			ArgumentNullException.ThrowIfNull(zone);
			if (zone.MapId != BlackCastle)
				return;

			var plates = zone.WorldObjects.Where(o => Ends.Any(e => e.Contains(o.Row.DisplayId ?? 0))).ToList();
			if (plates.Count == 0)
				return;

			if (zone.Fire is not { } run)
			{
				zone.Fire = run = new FireRun();
				await SetJets(zone, run, true);
			}

			var released = false;
			foreach (var plate in plates)
			{
				var id = plate.Row.DisplayId ?? 0;
				var held = zone.Entities.Any(e => e is { IsPlayer: true, IsDead: false } && StandsOn(plate.Position, e.Position));
				if (held == run.Down.Contains(id))
					continue;

				if (held)
					run.Down.Add(id);
				else
					run.Down.Remove(id);
				released |= !held;
				plate.MovedLook = WorldObjectLook.Of(plate.Row) with { BaseAnim = held ? PlateDown : PlateUp };
				await WorldObjectService.BroadcastToViewers(zone, plate, PlateRecord(WorldObjectColumns.TypeTagForClass(plate.SubOpcode), plate.Handle, held));
			}

			var endHeld = Ends.Any(end => end.All(run.Down.Contains));
			if (run.Burning && endHeld)
				await SetJets(zone, run, false);
			else if (!run.Burning && released && !endHeld && !zone.Entities.Any(e => e is { IsPlayer: false, IsDead: false, Hostile: true, InCombat: true } && InHall(e.Position)))
				await SetJets(zone, run, true);

			await Burn(zone, run, deltaSeconds);
		}

		private async Task SetJets(Zone zone, FireRun run, bool on)
		{
			run.Burning = on;
			run.NextBurn = BurnSeconds;
			foreach (var id in Jets)
			{
				if (zone.WorldObjects.FirstOrDefault(o => o.Row.DisplayId == id) is not { } jet)
					continue;

				jet.MovedLook = WorldObjectLook.Of(jet.Row) with { Effect = on ? JetEffect : 0, EffectAttractor = JetAttractor };
				await WorldObjectService.BroadcastToViewers(zone, jet, JetRecord(WorldObjectColumns.TypeTagForClass(jet.SubOpcode), jet.Handle, on));
			}

			logger.LogInformation("Fire traps: the hall's jets are {State} on map {Map}.", on ? "burning" : "out", zone.MapId);
		}

		private static async Task Burn(Zone zone, FireRun run, double deltaSeconds)
		{
			if (!run.Burning)
				return;

			run.NextBurn -= deltaSeconds;
			if (run.NextBurn > 0)
				return;

			run.NextBurn += BurnSeconds;
			foreach (var player in zone.Entities.Where(e => e is { IsPlayer: true, IsDead: false, GodMode: false, InScene: false } && InFire(e.Position)).ToList())
			{
				if (player is not { Client: { } client, Vitals: { } vitals })
					continue;

				var damage = Math.Max(1, (uint)(vitals.MaxHealth * BurnPercent / 100));
				vitals.ApplyHealthDelta(-(int)damage);
				await WorldIir.Send(client, StatDamageCodec.Build(StatDamages.Environmental(player.Handle, damage * 100, StatDamages.HealthStatId, FallDamage.EnvironmentalSchool)));
				await GameWire.SendStatUpdate(client, vitals.ToCurrentsBlock(), player.Handle);
			}
		}

		private static bool StandsOn(Vector3 plate, Vector3 at)
		{
			return Math.Abs(at.X - plate.X) <= PlateReach && Math.Abs(at.Z - plate.Z) <= PlateReach && Math.Abs(at.Y - plate.Y) <= PlateHeight;
		}

		/// <summary>Between the two ends, from the first pair of jets to the last, on the hall's own floor.</summary>
		internal static bool InFire(Vector3 at)
		{
			return at.X is > 457f and < 491f && at.Z is > 202f and < 259f && at.Y is > 28f and < 40f;
		}

		// The hall and the mantises' posts behind its northern plates.
		private static bool InHall(Vector3 at)
		{
			return at.X is > 450f and < 498f && at.Z is > 185f and < 290f && at.Y is > 28f and < 40f;
		}

		/// <summary>A plate sinking or rising.</summary>
		internal static byte[] PlateRecord(uint typeTag, uint handle, bool down)
		{
			return SimpleDynelVisualChangeCodec.Build(SimpleDynelVisualChanges.SetBaseAnim(typeTag, handle, down ? PlateDown : PlateUp));
		}

		/// <summary>A jet lighting or going out.</summary>
		internal static byte[] JetRecord(uint typeTag, uint handle, bool on)
		{
			return SimpleDynelVisualChangeCodec.Build(on
				? SimpleDynelVisualChanges.StartParticleEffect(typeTag, handle, JetEffect, JetAttractor, 0, Vector3.Zero)
				: SimpleDynelVisualChanges.StopParticleEffect(typeTag, handle));
		}
	}
}
