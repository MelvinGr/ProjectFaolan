using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core;
using Faolan.Core.Network.Codecs.World;

namespace Faolan.GameServer.World
{
	/// <summary>One pull of the Imp, as its garden goes.</summary>
	public sealed class GardenRun(uint imp)
	{
		public uint Imp { get; } = imp;

		/// <summary>How many Seedings have begun.</summary>
		public int Seedings { get; set; }

		public double SeedingBegan { get; set; }

		/// <summary>How many of the standing Seeding's three Flesheater spots have been tended.</summary>
		public int Tended { get; set; }

		/// <summary>When the Imp's Botanic Growth is due, on the fight's clock.</summary>
		public double? GrowthAt { get; set; }

		/// <summary>The living Lotuses, each by its spot.</summary>
		public Dictionary<uint, Vector3> Lotuses { get; } = [];

		/// <summary>The Flesheater at each spot.</summary>
		public Dictionary<Vector3, uint> Flesheaters { get; } = [];

		/// <summary>Who a pod is carrying across: from which one, and for how long.</summary>
		public Dictionary<uint, (int Pod, double Seconds)> Trips { get; } = [];

		/// <summary>Who stands where a pod set them down, which takes them back only once they have stepped away.</summary>
		public HashSet<uint> SetDown { get; } = [];
	}

	/// <summary>
	///     The Imp's garden in the Jade Citadel (map 6421): two halves with a pod in each, and the Imp seeding one of them.
	/// </summary>
	/// <remarks>
	///     <para>
	///         It seeds as it is pulled and every 48.9 s, 13.7 s at a time, in which nothing hurts it and the three
	///         Flesheaters of its half are replaced or overfed one after another. After two Seedings it changes halves, and
	///         2.9 s after the first Seeding in a new half come its Botanic Growth and twenty Lotuses in the half it left; the
	///         first twenty stand there from the pull. A Lotus that dies leaves a White Lotus in the other half.
	///     </para>
	///     <para>
	///         A player at a pod during a Seeding is carried to the other one, 4 s on. [V2: a level 80 raid capture, map
	///         6421; every count and time is that one kill's.]
	///     </para>
	/// </remarks>
	internal sealed class ImpGarden(EncounterService encounters)
	{
		private const uint JadeCitadel = 6421;
		internal const uint Seeding = 4676045;
		private const uint SeedingCentiseconds = 1000;
		private const uint Overseeded = 4684282;
		private const uint OverseededCentiseconds = 1000;
		private const uint Evacuate = 4842822, Evacuated = 4842823;

		internal const double SeedingEvery = 48.9;
		internal const double SeedingSeconds = 13.7;
		private const double GrowthDelay = 2.9;
		private const double WhiteLotusSeconds = 42;
		private const float PodReach = 1.5f;
		private const float PodForgets = 3f;
		private const double EvacuatedSeconds = 3.1, CrossedSeconds = 4.0;

		// What lies at x in the left half lies 57.8 further in the right one.
		private const float HalfWidth = 57.8f;

		private const float GardenRadius = 80f;
		private static readonly Vector3 Middle = new(137f, 150f, 362f);

		private static readonly double[] TendedAt = [3.3, 8.1, 13.1];

		// Right half first, as the fight takes them.
		internal static readonly Vector3[] SeedingSpots = [new(152.3f, 150.0f, 367.4f), new(108.3f, 149.6f, 370.7f)];

		internal static readonly Vector3[][] FlesheaterSpots =
		[
			[new(185.0f, 150.0f, 355.5f), new(165.5f, 149.7f, 382.0f), new(146.1f, 150.0f, 355.5f)],
			[new(127.5f, 150.0f, 355.5f), new(108.5f, 149.6f, 380.3f), new(88.6f, 149.9f, 355.5f)]
		];

		private static readonly Vector3[] Pods = [new(165.5f, 149.6f, 368.7f), new(108.3f, 149.7f, 368.7f)];
		private static readonly Vector3[] PodArrivals = [new(165.0f, 149.6f, 368.0f), new(108.0f, 149.83f, 368.0f)];

		private static readonly (float X, float Z)[] LotusSpots =
		[
			(85.2f, 364.7f), (88.6f, 370.5f), (94.2f, 377.0f), (95.2f, 361.6f), (95.3f, 369.0f), (98.1f, 350.0f), (99.3f, 381.3f), (104.2f, 376.4f), (104.3f, 346.4f), (104.5f, 355.4f),
			(111.6f, 349.9f), (113.7f, 344.0f), (116.7f, 364.1f), (118.2f, 357.1f), (118.9f, 374.9f), (119.9f, 381.3f), (122.5f, 350.3f), (125.3f, 364.4f), (127.6f, 370.6f), (131.7f, 362.4f)
		];

		/// <summary>The half the Imp seeds the <paramref name="seeding" />th time, from 0: 0 the right one, 1 the left.</summary>
		internal static int HalfOf(int seeding)
		{
			return seeding / 2 % 2;
		}

		internal static IEnumerable<Vector3> LotusesIn(int half)
		{
			return LotusSpots.Select(s => new Vector3(s.X + (half == 0 ? HalfWidth : 0), 150f, s.Z));
		}

		public async Task Tick(Zone zone, double deltaSeconds)
		{
			ArgumentNullException.ThrowIfNull(zone);
			if (zone.MapId != JadeCitadel)
				return;

			var imp = zone.Entities.FirstOrDefault(e => e is { NpcTemplateId: JadeCitadelInnerKits.Imp, IsDead: false, InCombat: true, BossFight: not null });
			if (zone.Garden is { } last && last.Imp != imp?.Handle)
			{
				zone.Garden = null;
				foreach (var plant in zone.Entities.Where(e => e.WaveOf == last.Imp).ToList())
					await encounters.Dismiss(plant);
			}

			if (imp is not { BossFight: { } fight })
				return;

			var run = zone.Garden ??= new GardenRun(imp.Handle);
			if (fight.Seconds >= run.Seedings * SeedingEvery)
			{
				// Nobody left in the garden: it goes home rather than seed on for whoever ran.
				if (!zone.Entities.Any(e => e is { IsPlayer: true, Vitals: not { IsDead: true } } && WorldState.HorizontalDistance(e.Position, Middle) <= GardenRadius))
				{
					imp.Route.Returning = true;
					return;
				}

				await Seed(zone, run, imp, fight.Seconds);
			}

			var half = HalfOf(run.Seedings - 1);
			var seeded = fight.Seconds - run.SeedingBegan;
			for (; run.Tended < TendedAt.Length && seeded >= TendedAt[run.Tended]; run.Tended++)
				await Tend(zone, run, imp, FlesheaterSpots[half][run.Tended]);

			if (imp.SelfBuff is { Shields: true } && seeded >= SeedingSeconds)
			{
				await KunWhuSacrifice.EndShield(zone, imp);
				if (run.Seedings > 1 && run.Seedings % 2 == 1)
					run.GrowthAt = fight.Seconds + GrowthDelay;
			}

			if (run.GrowthAt <= fight.Seconds)
			{
				run.GrowthAt = null;
				imp.CastCooldowns[JadeCitadelInnerKits.BotanicGrowth] = 0;
				await Plant(zone, run, imp, 1 - half);
			}

			foreach (var (handle, spot) in run.Lotuses.ToList())
			{
				if (zone.TryGet(handle, out var lotus) && !lotus.IsDead)
					continue;

				run.Lotuses.Remove(handle);
				var across = spot with { X = spot.X + (spot.X < Pods[0].X - HalfWidth / 2 ? HalfWidth : -HalfWidth) };
				await encounters.Bring(zone, JadeCitadelInnerKits.WhiteLotus, across, imp, WhiteLotusSeconds);
			}

			await Carry(zone, run, imp, deltaSeconds);
		}

		private async Task Seed(Zone zone, GardenRun run, WorldEntity imp, double seconds)
		{
			var half = HalfOf(run.Seedings);
			run.SeedingBegan = seconds;
			run.Tended = 0;
			await EncounterService.Place(zone, imp, SeedingSpots[half]);
			imp.SelfBuff = new SelfBuff(Seeding, SeedingCentiseconds, ServerUptimeClock.Milliseconds) { Shields = true };
			await EncounterService.ToViewers(zone, imp, imp.SelfBuff.ApplyRecord(imp.Handle, imp.Level));
			if (run.Seedings++ == 0)
				await Plant(zone, run, imp, 1 - half);
		}

		// A living Flesheater is overfed; an empty spot grows a new one.
		private async Task Tend(Zone zone, GardenRun run, WorldEntity imp, Vector3 spot)
		{
			if (run.Flesheaters.TryGetValue(spot, out var handle) && zone.TryGet(handle, out var fed) && !fed.IsDead)
			{
				await EncounterService.PutEffect(zone, fed, fed.Handle, Overseeded, OverseededCentiseconds);
				return;
			}

			if (await encounters.Bring(zone, JadeCitadelInnerKits.Flesheater, spot, imp, null) is { } grown)
				run.Flesheaters[spot] = grown.Handle;
		}

		private async Task Plant(Zone zone, GardenRun run, WorldEntity imp, int half)
		{
			foreach (var spot in LotusesIn(half).Except(run.Lotuses.Values).ToList())
				if (await encounters.Bring(zone, JadeCitadelInnerKits.Lotus, spot, imp, null) is { } lotus)
					run.Lotuses[lotus.Handle] = spot;
		}

		private async Task Carry(Zone zone, GardenRun run, WorldEntity imp, double deltaSeconds)
		{
			foreach (var (handle, trip) in run.Trips.ToList())
			{
				if (!zone.TryGet(handle, out var rider) || rider is not { Client: not null, Vitals: not { IsDead: true } })
				{
					run.Trips.Remove(handle);
					continue;
				}

				var seconds = trip.Seconds + deltaSeconds;
				if (trip.Seconds < EvacuatedSeconds && seconds >= EvacuatedSeconds)
					await EncounterService.PutEffect(zone, rider, handle, Evacuated, 250);
				run.Trips[handle] = trip with { Seconds = seconds };
				if (seconds < CrossedSeconds)
					continue;

				run.Trips.Remove(handle);
				run.SetDown.Add(handle);
				await encounters.Sim.RelocateSameMap(rider.Client!, PodArrivals[1 - trip.Pod]);
			}

			var players = zone.Entities.Where(e => e is { IsPlayer: true, Client: not null, Vitals: not { IsDead: true } }).ToList();
			foreach (var player in players)
			{
				var pod = Array.FindIndex(Pods, p => Vector3.Distance(p, player.Position) <= (run.SetDown.Contains(player.Handle) ? PodForgets : PodReach));
				if (pod < 0)
					run.SetDown.Remove(player.Handle);
				else if (imp.SelfBuff is { Shields: true } && !run.SetDown.Contains(player.Handle) && run.Trips.TryAdd(player.Handle, (pod, 0)))
					await EncounterService.PutEffect(zone, player, player.Handle, Evacuate, 550);
			}
		}
	}
}
