using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core;

namespace Faolan.GameServer.World
{
	/// <summary>A ballista a player has loosed: which one, and how long ago.</summary>
	public sealed class BallistaShot(uint ballista)
	{
		public uint Ballista { get; } = ballista;

		public double Seconds { get; set; }

		public bool Struck { get; set; }
	}

	/// <summary>
	///     What the Obsidian Basilisk's courtyard (map 6420) does beside its casts: the two ballistas that end its
	///     Shimmering Armor Shield, and the pools of Tainted Blood it leaves as it fights.
	/// </summary>
	/// <remarks>
	///     A used ballista strikes one spot of the courtyard 1.8 s later, and a shield whose holder stands there ends 1.5 s
	///     after that. Of the captured shots the boss was 0.7, 2.3 and 3.0 from the spot when the shield ended, and 7.9,
	///     10.8 and 45.9 when it did not [V2: a level 80 raid capture, map 6420]. Which ballista strikes which spot is taken
	///     from the side each stands on. [V0]
	/// </remarks>
	internal sealed class BasiliskBallistas(EncounterService encounters)
	{
		private const uint Courtyard = 6420;
		internal const double StrikeSeconds = 1.8;
		internal const double ShieldEndsSeconds = 3.3;
		private const float Reach = 5f; // [V0: between the 3.0 that ended a shield and the 7.9 that did not]
		private const double FirstPoolSeconds = 10;
		private const double PoolSeconds = 25;

		internal static readonly Dictionary<uint, Vector3> Strikes = new()
		{
			[767663924] = new Vector3(273.7f, 174.3f, 140.7f),
			[1028536289] = new Vector3(237.4f, 174.3f, 140.7f)
		};

		/// <summary>A player using a world object that may be a ballista; true when it was one.</summary>
		public bool Use(WorldEntity player, uint worldObjectId)
		{
			ArgumentNullException.ThrowIfNull(player);
			if (!Strikes.ContainsKey(worldObjectId))
				return false;

			var shots = encounters.Sim.World.ZoneForEntity(player).BallistaShots;
			if (player.Vitals is not { IsDead: true } && shots.TrueForAll(s => s.Ballista != worldObjectId))
				shots.Add(new BallistaShot(worldObjectId));
			return true;
		}

		public async Task Tick(Zone zone, double deltaSeconds)
		{
			ArgumentNullException.ThrowIfNull(zone);
			if (zone.MapId != Courtyard)
				return;

			var boss = zone.Entities.FirstOrDefault(e => e is { NpcTemplateId: JadeCitadelInnerKits.Basilisk, IsDead: false, InCombat: true, BossFight: not null });
			foreach (var shot in zone.BallistaShots.ToList())
			{
				shot.Seconds += deltaSeconds;
				var spot = Strikes[shot.Ballista];
				if (!shot.Struck && shot.Seconds >= StrikeSeconds)
				{
					shot.Struck = true;
					await encounters.Bring(zone, JadeCitadelInnerKits.BallistaBolt, spot, boss, 2.5);
				}

				if (shot.Seconds < ShieldEndsSeconds)
					continue;

				zone.BallistaShots.Remove(shot);
				if (boss is { SelfBuff.Shields: true } && WorldState.HorizontalDistance(boss.Position, spot) <= Reach)
					await KunWhuSacrifice.EndShield(zone, boss);
			}

			if (boss is not { BossFight: { } fight })
			{
				zone.BloodPools = 0;
				return;
			}

			if (boss.SelfBuff is { Shields: true } shield && ServerUptimeClock.Milliseconds >= shield.AppliedMs + shield.DurationCentiseconds * 10UL)
				await KunWhuSacrifice.EndShield(zone, boss);

			if (fight.Seconds < FirstPoolSeconds + zone.BloodPools * PoolSeconds)
				return;

			zone.BloodPools++;
			await encounters.Bring(zone, JadeCitadelInnerKits.BloodPool, boss.Position, boss, 30.5);
		}
	}
}
