using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Faolan.GameServer.World
{
	/// <summary>A creature an event puts on a fixed spot: its type, where it stands and which way it faces.</summary>
	public sealed record EventPlacement(uint TemplateId, Vector3 Position, Quaternion Rotation);

	/// <summary>
	///     A world boss's summoning: heralds appear on their spots and perform a ritual, and when the ritual is done the
	///     boss arrives among them.
	/// </summary>
	/// <param name="Name">The boss, for the log.</param>
	/// <param name="MapId">The map the summoning happens on.</param>
	/// <param name="Heralds">The ritual's performers.</param>
	/// <param name="HeraldIntroAction">The behaviour each herald starts the ritual with, <see cref="HeraldIntroSeconds" /> after it appears.</param>
	/// <param name="RitualEmote">The emote every herald plays at each step of the ritual.</param>
	/// <param name="FirstRitualSeconds">How long after the heralds appear the first emote comes.</param>
	/// <param name="RitualIntervalSeconds">The time between two emotes.</param>
	/// <param name="Rituals">How many emotes the ritual takes.</param>
	/// <param name="Boss">The boss and the spot it arrives on.</param>
	/// <param name="BossSeconds">How long after the heralds appear the boss arrives.</param>
	/// <param name="BossIntroAction">The behaviour the boss arrives with, <see cref="BossIntroSeconds" /> after it appears.</param>
	/// <remarks>
	///     A summoning starts on its <see cref="Month" />'s window (<see cref="WorldBossCalendar" />), or from the
	///     `.worldboss start` GM command. Open work tracked in #222.
	/// </remarks>
	public sealed record WorldBossEvent(string Name, uint MapId, IReadOnlyList<EventPlacement> Heralds, uint HeraldIntroAction, uint RitualEmote,
		double FirstRitualSeconds, double RitualIntervalSeconds, int Rituals, EventPlacement Boss, double BossSeconds, uint BossIntroAction)
	{
		/// <summary>How long after they appear the heralds take up the ritual: 0.3 s in the capture.</summary>
		public const double HeraldIntroSeconds = 0.3;

		/// <summary>How long after it appears the boss plays its arrival: 0.2 s in the capture.</summary>
		public const double BossIntroSeconds = 0.2;

		/// <summary>The month, 1 to 12, whose window summons the boss.</summary>
		public required int Month { get; init; }

		/// <summary>
		///     The boss's first victims are its heralds: it hunts each one down and kills it before it turns on a player.
		///     Off, the heralds die only to what strikes round the boss (the Black Dragon's flames).
		/// </summary>
		public bool ExecutesHeralds { get; init; }

		/// <summary>The boss follows its fight wherever it goes, with no leash back to its spot.</summary>
		public bool Roams { get; init; }

		/// <summary>
		///     The 32-day "Slayer of the ..." buff each of its defenders carries once it falls (Slayer of the Black Dragon
		///     4999552, Slayer of the Executioner 4999560). It goes only to a defender who does not carry it yet, and it is
		///     sent again at every world entry [V2: the White Sands world boss captures].
		/// </summary>
		public required uint SlayerSpellId { get; init; }
	}

	/// <summary>One thing a world boss's summoning does, in the order the run queues them.</summary>
	public abstract record WorldBossStep
	{
		/// <summary>The heralds appear on their spots.</summary>
		public sealed record SpawnHeralds : WorldBossStep;

		/// <summary>The heralds take up the ritual.</summary>
		public sealed record HeraldsIntro : WorldBossStep;

		/// <summary>One step of the ritual: every herald plays the emote.</summary>
		/// <param name="Ordinal">Which step, from 0.</param>
		public sealed record Ritual(int Ordinal) : WorldBossStep;

		/// <summary>The boss arrives.</summary>
		public sealed record SpawnBoss : WorldBossStep;

		/// <summary>The boss plays its arrival.</summary>
		public sealed record BossIntro : WorldBossStep;

		/// <summary>The defender pulse: Defender of Hyboria on everyone who hit the boss since the last one.</summary>
		public sealed record DefenderPulse : WorldBossStep;

		/// <summary>The boss has fallen, <see cref="WorldBossEvents.SlainSeconds" /> ago: its defenders are rewarded.</summary>
		public sealed record Slain : WorldBossStep;
	}

	/// <summary>
	///     One zone's run of a <see cref="WorldBossEvent" />: once started, it plays the summoning on the event's clock,
	///     then waits for the boss to leave the world. On a calendar it summons again while its month's window is open.
	/// </summary>
	/// <remarks>
	///     The run is network-free: <see cref="Advance" /> queues <see cref="Steps" />, and the encounter service carries
	///     them out and records what it spawned (<see cref="Heralds" />, <see cref="Boss" />). A boss stays until it leaves
	///     the world - killed and its corpse faded, or never spawned because its type is missing - which ends the summoning.
	///     <para>
	///         With a <see cref="WorldBossCalendar" />, a run that finds the window open and nothing under way arms a
	///         summoning a random 0 to 60 minutes off (a server start mid-window, or the window opening), and a boss that
	///         leaves the world arms the next one <see cref="WorldBossCalendar.RespawnWait" /> later. A wait that ends after
	///         the window has closed is dropped, and a boss still out when it closes stays until it is killed. Without a
	///         calendar only <see cref="StartNow" /> (the `.worldboss start` GM command) starts one.
	///     </para>
	/// </remarks>
	public sealed class WorldBossRun
	{
		private readonly WorldBossCalendar? _calendar;
		private readonly Func<double> _unit;
		private bool _bossOut;
		private double _sinceDeath;
		private double _sincePulse;
		private bool _slain;
		private bool _scheduled;
		private double? _summoning;
		private double? _waiting;

		/// <summary>An idle run: no summoning until <see cref="StartNow" />.</summary>
		public WorldBossRun(WorldBossEvent worldBoss)
		{
			Event = worldBoss;
			_unit = Random.Shared.NextDouble;
		}

		/// <summary>A run that summons on <paramref name="calendar" />'s windows.</summary>
		/// <param name="worldBoss">The event.</param>
		/// <param name="calendar">The windows.</param>
		/// <param name="unit">Draws the random part of each wait, in [0, 1).</param>
		public WorldBossRun(WorldBossEvent worldBoss, WorldBossCalendar calendar, Func<double> unit)
		{
			Event = worldBoss;
			_calendar = calendar;
			_unit = unit;
		}

		/// <summary>A run that starts its summoning <paramref name="firstSummoningSeconds" /> from now.</summary>
		public WorldBossRun(WorldBossEvent worldBoss, double firstSummoningSeconds) : this(worldBoss)
		{
			_waiting = firstSummoningSeconds;
		}

		public WorldBossEvent Event { get; }

		/// <summary>The steps due, oldest first, for the encounter service.</summary>
		public Queue<WorldBossStep> Steps { get; } = new();

		/// <summary>The heralds this summoning put in the world.</summary>
		public List<uint> Heralds { get; } = [];

		/// <summary>The boss this summoning brought, once it is in the world.</summary>
		public uint? Boss { get; set; }

		/// <summary>
		///     Everyone a defender pulse has rewarded while this boss was up: the players its fall rewards. Cleared as the
		///     next summoning begins.
		/// </summary>
		public HashSet<uint> Defenders { get; } = [];

		/// <summary>Seconds until a started summoning begins, or null while the run is idle or one is under way.</summary>
		public double? SecondsToSummoning => _waiting;

		/// <summary>Whether a summoning is under way: its heralds or boss are in the world.</summary>
		public bool UnderWay => _summoning != null || _bossOut;

		/// <summary>The calendar the run summons on, or null when only `.worldboss start` starts one.</summary>
		public WorldBossCalendar? Calendar => _calendar;

		/// <summary>Starts the summoning now. False while one is already under way.</summary>
		public bool StartNow()
		{
			if (UnderWay)
				return false;

			_waiting = 0;
			_scheduled = false;
			return true;
		}

		/// <summary>Moves the run on by <paramref name="deltaSeconds" />, queuing every step that falls due.</summary>
		/// <param name="deltaSeconds">The tick's elapsed time.</param>
		/// <param name="bossGone">Whether the boss this summoning brought is no longer in the world.</param>
		/// <param name="utcNow">The time, for a run on a calendar; a run without one ignores it.</param>
		/// <param name="bossDead">Whether that boss is dead (its corpse may still be in the world).</param>
		public void Advance(double deltaSeconds, bool bossGone, DateTime? utcNow = null, bool bossDead = false)
		{
			var open = _calendar != null && utcNow is { } now && _calendar.OpenWindow(Event, now) != null;
			if (_bossOut)
			{
				if (!bossGone && !bossDead)
				{
					_sincePulse += deltaSeconds;
					if (_sincePulse >= WorldBossEvents.DefenderPulseSeconds)
					{
						_sincePulse -= WorldBossEvents.DefenderPulseSeconds;
						Steps.Enqueue(new WorldBossStep.DefenderPulse());
					}

					return;
				}

				// The rewards follow the death by a moment. A boss that leaves the world sooner is rewarded as it goes.
				_sinceDeath += deltaSeconds;
				if (!_slain && (bossGone || _sinceDeath >= WorldBossEvents.SlainSeconds))
				{
					_slain = true;
					Steps.Enqueue(new WorldBossStep.Slain());
				}

				if (!bossGone)
					return;

				_bossOut = false;
				Boss = null;
				Heralds.Clear();
				if (open)
					Arm(WorldBossCalendar.RespawnWait(_unit()));
				return;
			}

			if (_scheduled && !open && _waiting != null)
			{
				_waiting = null;
				_scheduled = false;
			}
			else if (open && _waiting == null && _summoning == null)
			{
				Arm(_unit() * (WorldBossCalendar.RespawnSeconds + WorldBossCalendar.RespawnRandomSeconds));
				return;
			}

			if (_waiting is { } waiting)
			{
				var left = waiting - deltaSeconds;
				if (left > 0)
				{
					_waiting = left;
					return;
				}

				// The overshoot runs on into the summoning, so a long tick still plays its steps at their offsets.
				deltaSeconds = -left;
				_waiting = null;
				_scheduled = false;
				_summoning = 0;
				_sincePulse = 0;
				_sinceDeath = 0;
				_slain = false;
				Defenders.Clear();
				Steps.Enqueue(new WorldBossStep.SpawnHeralds());
			}

			if (_summoning is not { } from)
				return;

			var to = from + deltaSeconds;
			if (Crosses(WorldBossEvent.HeraldIntroSeconds))
				Steps.Enqueue(new WorldBossStep.HeraldsIntro());
			foreach (var ordinal in Enumerable.Range(0, Event.Rituals).Where(i => Crosses(Event.FirstRitualSeconds + i * Event.RitualIntervalSeconds)))
				Steps.Enqueue(new WorldBossStep.Ritual(ordinal));
			if (Crosses(Event.BossSeconds))
				Steps.Enqueue(new WorldBossStep.SpawnBoss());
			if (Crosses(Event.BossSeconds + WorldBossEvent.BossIntroSeconds))
			{
				Steps.Enqueue(new WorldBossStep.BossIntro());
				_summoning = null;
				_bossOut = true;
				return;
			}

			_summoning = to;
			return;

			bool Crosses(double at)
			{
				return from < at && at <= to;
			}
		}

		private void Arm(double seconds)
		{
			_waiting = seconds;
			_scheduled = true;
		}
	}

	/// <summary>The world bosses a ritual summons.</summary>
	public static class WorldBossEvents
	{
		/// <summary>
		///     The Black Dragon of the Tarantia Noble District [V2: the Tarantia world boss capture, frames 43805-46648].
		///     Four Dragon Cultists (21520) appear and take up their ritual (BccAction 41413);
		///     every 60.5 s, five times from 60 s in, each plays emote 220047. 304.2 s after they appeared, 1.8 s after the
		///     fifth emote, the Black Dragon (21508) lands among them and plays BccAction 16984. Its flames kill the cultists
		///     within the minute.
		/// </summary>
		/// <remarks>
		///     The cultists appear with no record before them, while other players had gathered near the spot minutes
		///     earlier, which points to a schedule: the December window (<see cref="WorldBossCalendar" />) summons it.
		/// </remarks>
		public static readonly WorldBossEvent BlackDragon = new("Black Dragon", 2010,
			[
				new EventPlacement(21520, new Vector3(870.5815f, 177.9865f, 724.4089f), new Quaternion(0f, 0.9699f, 0f, 0.2436f)),
				new EventPlacement(21520, new Vector3(873.347f, 178.0289f, 727.5297f), new Quaternion(0f, 0.9963f, 0f, 0.0863f)),
				new EventPlacement(21520, new Vector3(878.6581f, 178.0617f, 727.5513f), new Quaternion(0f, 0.996f, 0f, -0.0889f)),
				new EventPlacement(21520, new Vector3(882.4924f, 178.0504f, 725.0654f), new Quaternion(0f, 0.9781f, 0f, -0.2079f))
			],
			41413, 220047, 60.3, 60.5, 5,
			new EventPlacement(21508, new Vector3(876.1996f, 177.8855f, 707.8248f), Quaternion.Identity), 304.2, 16984) { Month = 12, SlayerSpellId = 4999552 };

		/// <summary>
		///     The Black One Executioner of White Sands (map 10800), August's world boss [V2: the White Sands world boss
		///     captures of 6-11 August 2026; the summoning off the Assassin capture's fourth part, frames from its
		///     Prisoners' spawn on]. Two Prisoners (21565) appear on their spots and take up the ritual (BccAction 41413,
		///     0.2 s in); each plays emote 60375 61.2 s in and then about every 60.5 s, five times. 304.1 s after they
		///     appeared the Executioner (21549) arrives 61 m east of them and plays BccAction 41413. It walks to each
		///     Prisoner in turn and executes it with Executioner's Mark (<see cref="CreatureKits.ExecutionersMark" />),
		///     then turns on the players.
		/// </summary>
		/// <remarks>
		///     The Prisoners die as the cultists do (LimboDeath 41877), and their bodies go about 31 s later. The boss is
		///     seen 350 m from its spot in a fight, so it <see cref="WorldBossEvent.Roams" />. The Assassin's capture holds
		///     seven of its deaths (<see cref="SlainSeconds" />).
		/// </remarks>
		public static readonly WorldBossEvent BlackOneExecutioner = new("Black One Executioner", 10800,
			[
				new EventPlacement(21565, new Vector3(720.84766f, 87.5298f, 604.06073f), new Quaternion(0f, 0.825113f, 0f, -0.564967f)),
				new EventPlacement(21565, new Vector3(718.25385f, 87.987297f, 607.9176f), new Quaternion(0f, 0.922875f, 0f, -0.385101f))
			],
			41413, 60375, 61.2, 60.5, 5,
			new EventPlacement(21549, new Vector3(776.32776f, 69.33409f, 598.54376f), new Quaternion(0f, 0.751264f, 0f, -0.660002f)), 304.1, 41413)
			{ Month = 8, ExecutesHeralds = true, Roams = true, SlayerSpellId = 4999560 };

		/// <summary>
		///     Defender of Hyboria (4999750): the 90 s buff, with no caster, every player fighting a world boss gets
		///     [V2: the Tarantia and White Sands world boss captures]. "The citizens of this land are willing to overlook
		///     your criminal activities while you continue to aid in the defense of Hyboria from the threat of the
		///     Portents."
		/// </summary>
		public const uint DefenderSpellId = 4999750;

		/// <summary>Defender of Hyboria's 90 s, the spell's own duration, in centiseconds.</summary>
		public const uint DefenderDurationCentiseconds = 9000;

		/// <summary>
		///     The defender pulse: Defender of Hyboria goes to everyone at once, every 60.6 s from the boss's arrival,
		///     the first 60.1 s after the Black Dragon lands [V2: the Tarantia world boss capture, frames 46642 and 49732;
		///     60.5 to 61.1 s apart in both fights]. It reaches only those who have been fighting: none while the
		///     Executioner is still killing its Prisoners, then more at each pulse as players join.
		/// </summary>
		public const double DefenderPulseSeconds = 60.6;

		/// <summary>
		///     How long after a boss's <c>LimboDeath</c> its defenders are rewarded: 1.07 to 1.15 s over seven deaths of
		///     the Executioner, 1.03 s over the Black Dragon's one [V2: the level 80 Assassin's White Sands capture, frames
		///     562970 and 563172; the level 80 Demonologist's Tarantia capture, frames 140058 and 140177].
		/// </summary>
		public const double SlainSeconds = 1.1;

		/// <summary>The Slayer buffs' 32 days, the spells' own duration, in centiseconds.</summary>
		public const uint SlayerDurationCentiseconds = 276_480_000;

		/// <summary>
		///     The time left a Slayer buff is re-sent with at world entry: retail multiplies the time left by 100 in 32 bits
		///     and divides it back, so the full 32 days come back as 18,781,962 cs (52.17 h) and anything up to
		///     42,949,672 cs comes back unchanged. The shortened time is what the buff then has: it wraps once, not on every
		///     send [V2: the 366 re-sends in the White Sands and Tarantia world boss captures, none above 18,781,962; the
		///     three that follow a grant in the same session, within 6 s of the rule].
		/// </summary>
		public static uint SlayerResendCentiseconds(uint remainingCentiseconds)
		{
			return unchecked(remainingCentiseconds * 100u) / 100u;
		}

		/// <summary>Every world boss event.</summary>
		public static IReadOnlyList<WorldBossEvent> All { get; } = [BlackOneExecutioner, BlackDragon];

		/// <summary>The types the events put in the world - their heralds and bosses. None stands in the world on its own.</summary>
		public static IEnumerable<uint> TemplateIds => All.SelectMany(e => e.Heralds.Select(h => h.TemplateId).Append(e.Boss.TemplateId)).Distinct();

		/// <summary>The Slayer buffs, by spell base id: a player keeps one across logins with no caster.</summary>
		public static bool IsSlayerSpell(uint spellBaseId)
		{
			return All.Any(e => e.SlayerSpellId == spellBaseId);
		}

		/// <summary>The event that runs on a map, or null.</summary>
		public static WorldBossEvent? ForMap(uint mapId)
		{
			return All.FirstOrDefault(e => e.MapId == mapId);
		}
	}
}
