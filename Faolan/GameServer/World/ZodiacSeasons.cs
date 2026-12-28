using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

namespace Faolan.GameServer.World
{
	/// <summary>Where a pull of the Zodiac stands.</summary>
	public sealed class ZodiacRun(WorldEntity watcher)
	{
		public WorldEntity Watcher { get; } = watcher;

		/// <summary>Which season it is, from 0; past the last once all four are dead.</summary>
		public int Season { get; set; }

		/// <summary>The season's living boss, or null while the next is still to come.</summary>
		public uint? Boss { get; set; }

		/// <summary>How long until the next season, or the chest after the last.</summary>
		public double Wait { get; set; }

		/// <summary>How long the season's boss has stood.</summary>
		public double Seconds { get; set; }

		public int LinesSpoken { get; set; }

		public double Beat { get; set; }

		public double Disparity { get; set; }

		public bool Won { get; set; }

		public Dictionary<uint, uint> Symbols { get; } = [];
	}

	/// <summary>
	///     The Zodiac of the Jade Citadel (map 6421): four seasons in turn, while Yah Chieng watches from the dais and
	///     channels against the raid.
	/// </summary>
	/// <remarks>
	///     <para>
	///         Each season is weak to its opposite: a storm breaks off when its boss stands by that season's Symbol, which also
	///         lays Seasonal Disparity on it. The captured storms broke off 1.9 to 6.3 from the Symbol. A season's death ends
	///         the channel in progress 1.5 s later. The order of the seasons and the time between them are the one captured
	///         kill's. [V2: a level 80 raid capture, map 6421]
	///     </para>
	///     <para>
	///         How near a player pulls it is a guess [V0], as is what its 720 s enrage does, which is not carried.
	///     </para>
	/// </remarks>
	internal sealed class ZodiacSeasons(EncounterService encounters)
	{
		private const uint JadeCitadel = 6421;
		private const uint Interrupt = 4842730, SeasonalDisparity = 4885552;
		private const uint Chest = 21027;
		private const byte ArrivalLine = 7, DefeatLine = 17;
		private const float PullRadius = 20f, RoomRadius = 90f, RoomHeight = 15f;
		private const float SymbolReach = 8f;
		private const double BeatSeconds = 2, DisparitySeconds = 8;
		private const double LineLead = 3.0, SecondChannelAfter = 58, ChannelEndsAfter = 1.5, ChestSeconds = 10;
		private const string EntryDoor = "double_doors_khitan_wood_opening_downwards", ExitDoor = "6421_zodiac_exit_door_skinned";

		private static readonly Vector3 ChestSpot = new(170.4f, 185.1f, 105.7f);

		internal sealed record Season(uint TemplateId, Vector3 Spot, double After, uint Counter, uint Storm, double FirstChannel, CreatureCastAttack[] Channels, byte[] Lines);

		internal static readonly Season[] Seasons =
		[
			new(JadeCitadelInnerKits.Harvest, new Vector3(171.4f, 185.3f, 113.4f), 0, JadeCitadelInnerKits.Spring, JadeCitadelInnerKits.PermeatingWinds.SpellBaseId, 18.7,
				[JadeCitadelInnerKits.Sickness, JadeCitadelInnerKits.Withering], [11, 11]),
			new(JadeCitadelInnerKits.Swelter, new Vector3(168.1f, 184.8f, 104.5f), 42.7, JadeCitadelInnerKits.Winter, JadeCitadelInnerKits.HungeringFlames.SpellBaseId, 9.2,
				[JadeCitadelInnerKits.HeatWave, JadeCitadelInnerKits.Glare], [10, 11]),
			new(JadeCitadelInnerKits.Arctic, new Vector3(170.5f, 185.1f, 100.7f), 17.6, JadeCitadelInnerKits.Summer, JadeCitadelInnerKits.Hailstorm.SpellBaseId, 9.2,
				[JadeCitadelInnerKits.Frost, JadeCitadelInnerKits.Snowstorm], [10, 10]),
			new(JadeCitadelInnerKits.Thaw, new Vector3(170.4f, 185.1f, 105.7f), 68, JadeCitadelInnerKits.Autumn, JadeCitadelInnerKits.ElectricStorm.SpellBaseId, 9.2,
				[JadeCitadelInnerKits.SpringStorm, JadeCitadelInnerKits.Tempest], [10, 11])
		];

		internal static readonly Dictionary<uint, Vector3> SymbolSpots = new()
		{
			[JadeCitadelInnerKits.Spring] = new Vector3(158.1f, 184.9f, 105.7f),
			[JadeCitadelInnerKits.Summer] = new Vector3(113.5f, 184.9f, 105.7f),
			[JadeCitadelInnerKits.Autumn] = new Vector3(137.0f, 184.8f, 78.2f),
			[JadeCitadelInnerKits.Winter] = new Vector3(137.0f, 184.8f, 133.0f)
		};

		public async Task Tick(Zone zone, double deltaSeconds)
		{
			ArgumentNullException.ThrowIfNull(zone);
			if (zone.MapId != JadeCitadel)
				return;

			if (zone.Zodiac is not { } run)
			{
				if (zone.Entities.FirstOrDefault(e => e is { NpcTemplateId: JadeCitadelInnerKits.Watcher, IsDead: false }) is { } watcher && Raiders(zone, watcher, PullRadius).Count > 0)
					await Pull(zone, watcher);
				return;
			}

			if (run.Won)
			{
				// He watches again once the raid has left the citadel.
				if (!zone.Entities.Any(e => e is { IsPlayer: true, Client: not null }))
				{
					zone.Zodiac = null;
					zone.Add(run.Watcher);
				}

				return;
			}

			var raid = Raiders(zone, run.Watcher, RoomRadius);
			if (raid.Count == 0 && run.Season < Seasons.Length)
			{
				await Clear(zone, run);
				zone.Zodiac = null;
				return;
			}

			if (run.Boss is { } handle)
			{
				if (zone.TryGet(handle, out var boss) && !boss.IsDead)
					await Fight(zone, run, boss, raid, deltaSeconds);
				else
					await EndSeason(run);
				return;
			}

			run.Wait -= deltaSeconds;
			if (run.Wait > 0)
				return;

			if (run.Season < Seasons.Length)
				await Begin(zone, run, raid);
			else
				await Win(zone, run);
		}

		private async Task Pull(Zone zone, WorldEntity watcher)
		{
			zone.Zodiac = new ZodiacRun(watcher);
			await EncounterService.MoveDoor(zone, EntryDoor, false);
			foreach (var (symbol, spot) in SymbolSpots)
				if (await encounters.Bring(zone, symbol, spot, watcher, null, hostile: false) is { } stands)
					zone.Zodiac.Symbols[symbol] = stands.Handle;
		}

		private async Task Begin(Zone zone, ZodiacRun run, List<WorldEntity> raid)
		{
			var season = Seasons[run.Season];
			var boss = await encounters.Bring(zone, season.TemplateId, season.Spot, run.Watcher, null);
			if (boss == null)
			{
				run.Season++; // no such creature in the data: the next season comes in its place
				return;
			}

			run.Boss = boss.Handle;
			run.Seconds = 0;
			run.LinesSpoken = 0;
			run.Beat = 0;
			run.Disparity = 0;
			boss.LastAttackerHandle = raid.MinBy(p => WorldState.HorizontalDistance(p.Position, boss.Position))!.Handle;
			boss.LastCombatAt = DateTimeOffset.UtcNow;

			var watcher = run.Watcher;
			watcher.Kit = watcher.Kit! with { Casts = season.Channels };
			watcher.CastCooldowns.Clear();
			watcher.CastsMade.Clear();
			for (var i = 0; i < season.Channels.Length; i++)
				watcher.CastCooldowns[season.Channels[i]] = season.FirstChannel + i * SecondChannelAfter;
			await encounters.SpeakBossLine(watcher, BossVoice.StockphraseBare, ArrivalLine);
		}

		private async Task Fight(Zone zone, ZodiacRun run, WorldEntity boss, List<WorldEntity> raid, double deltaSeconds)
		{
			var season = Seasons[run.Season];
			run.Seconds += deltaSeconds;

			// He only casts at a raid he is fighting.
			run.Watcher.LastAttackerHandle = boss.AggroTarget is { } fought && raid.Contains(fought) ? fought.Handle : raid[0].Handle;
			run.Watcher.LastCombatAt = DateTimeOffset.UtcNow;

			if (run.LinesSpoken < season.Lines.Length && run.Seconds >= season.FirstChannel + run.LinesSpoken * SecondChannelAfter - LineLead)
				await encounters.SpeakBossLine(run.Watcher, BossVoice.StockphraseBare, season.Lines[run.LinesSpoken++]);

			var symbol = run.Symbols.GetValueOrDefault(season.Counter);
			var near = WorldState.HorizontalDistance(boss.Position, SymbolSpots[season.Counter]) <= SymbolReach;
			run.Disparity -= deltaSeconds;
			if (near && run.Disparity <= 0)
			{
				run.Disparity = DisparitySeconds;
				await EncounterService.PutEffect(zone, boss, symbol, SeasonalDisparity, 750);
			}

			run.Beat -= deltaSeconds;
			if (run.Beat > 0)
				return;

			run.Beat += BeatSeconds;
			if (!near || boss.CastInFlight is not { } cast || cast.Cast.SpellBaseId != season.Storm)
				return;

			cast.BreaksAfter = 0;
			await EncounterService.PutEffect(zone, boss, symbol, Interrupt, 500);
		}

		private async Task EndSeason(ZodiacRun run)
		{
			run.Boss = null;
			run.Season++;
			run.Watcher.Kit = run.Watcher.Kit! with { Casts = [] };
			if (run.Watcher.CastInFlight is { } channel)
			{
				run.Watcher.Kit = run.Watcher.Kit with { Casts = [channel.Cast] }; // MaxCasts holds it to the one in flight
				channel.BreaksAfter = channel.Cast.CastSeconds - channel.SecondsToLand + ChannelEndsAfter;
			}

			if (run.Season < Seasons.Length)
			{
				run.Wait = Seasons[run.Season].After;
				return;
			}

			run.Wait = ChestSeconds;
			await encounters.SpeakBossLine(run.Watcher, BossVoice.Stockphrase, DefeatLine);
		}

		private async Task Win(Zone zone, ZodiacRun run)
		{
			await encounters.Bring(zone, Chest, ChestSpot, null, null);
			await Clear(zone, run);
			await EncounterService.MoveDoor(zone, ExitDoor, true);
			run.Won = true;
			await encounters.Dismiss(run.Watcher);
		}

		// The season, the Symbols and whatever they left go; he stands on the dais as before the pull.
		private async Task Clear(Zone zone, ZodiacRun run)
		{
			foreach (var add in zone.Entities.Where(e => e.WaveOf == run.Watcher.Handle && !e.IsDead).ToList())
				await encounters.Dismiss(add);
			run.Watcher.ForgetFight();
			run.Watcher.InCombat = false;
			run.Watcher.Kit = CreatureKits.For(JadeCitadelInnerKits.Watcher);
			await EncounterService.MoveDoor(zone, EntryDoor, true);
		}

		private static List<WorldEntity> Raiders(Zone zone, WorldEntity watcher, float radius)
		{
			return zone.PlayersInRange(watcher.Position, radius + RoomHeight)
				.Where(p => p is { Client: not null, Invisible: false, Vitals: not { IsDead: true } } && MathF.Abs(p.Position.Y - watcher.Position.Y) <= RoomHeight
				                                                                                       && WorldState.HorizontalDistance(p.Position, watcher.Position) <= radius)
				.ToList();
		}
	}
}
