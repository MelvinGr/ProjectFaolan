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
	///     The event carries no schedule: what starts a summoning on retail was not captured. Open work tracked in #222.
	/// </remarks>
	public sealed record WorldBossEvent(string Name, uint MapId, IReadOnlyList<EventPlacement> Heralds, uint HeraldIntroAction, uint RitualEmote,
		double FirstRitualSeconds, double RitualIntervalSeconds, int Rituals, EventPlacement Boss, double BossSeconds, uint BossIntroAction)
	{
		/// <summary>How long after they appear the heralds take up the ritual: 0.3 s in the capture.</summary>
		public const double HeraldIntroSeconds = 0.3;

		/// <summary>How long after it appears the boss plays its arrival: 0.2 s in the capture.</summary>
		public const double BossIntroSeconds = 0.2;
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
	}

	/// <summary>
	///     One zone's run of a <see cref="WorldBossEvent" />: once started, it plays the summoning on the event's clock,
	///     then waits for the boss to leave the world and goes idle until it is started again.
	/// </summary>
	/// <remarks>
	///     The run is network-free: <see cref="Advance" /> queues <see cref="Steps" />, and the encounter service carries
	///     them out and records what it spawned (<see cref="Heralds" />, <see cref="Boss" />). A boss that leaves the world -
	///     its corpse faded, or never spawned because its type is missing - ends the summoning. Nothing starts a summoning on
	///     its own: <see cref="StartNow" /> (the `.worldboss start` GM command) does, because retail's trigger was not
	///     captured.
	/// </remarks>
	public sealed class WorldBossRun
	{
		private bool _bossOut;
		private double? _summoning;
		private double? _waiting;

		/// <summary>An idle run: no summoning until <see cref="StartNow" />.</summary>
		public WorldBossRun(WorldBossEvent worldBoss)
		{
			Event = worldBoss;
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

		/// <summary>Seconds until a started summoning begins, or null while the run is idle or one is under way.</summary>
		public double? SecondsToSummoning => _waiting;

		/// <summary>Whether a summoning is under way: its heralds or boss are in the world.</summary>
		public bool UnderWay => _summoning != null || _bossOut;

		/// <summary>Starts the summoning now. False while one is already under way.</summary>
		public bool StartNow()
		{
			if (UnderWay)
				return false;

			_waiting = 0;
			return true;
		}

		/// <summary>Moves the run on by <paramref name="deltaSeconds" />, queuing every step that falls due.</summary>
		/// <param name="deltaSeconds">The tick's elapsed time.</param>
		/// <param name="bossGone">Whether the boss this summoning brought is no longer in the world.</param>
		public void Advance(double deltaSeconds, bool bossGone)
		{
			if (_bossOut)
			{
				if (!bossGone)
					return;

				_bossOut = false;
				Boss = null;
				Heralds.Clear();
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
				_summoning = 0;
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
		///     What starts a summoning was not captured: the cultists appear with no record before them, while other
		///     players had gathered near the spot minutes earlier, which points to a schedule. The client's tweak table
		///     (RDB 1000516) ships `WorldBoss_SpawnTimer` 1800 and `WorldBoss_SpawnTimerRandom` 1800, but not what the timer
		///     runs from or the calendar that gates it, so only `.worldboss start` begins a summoning.
		/// </remarks>
		public static readonly WorldBossEvent BlackDragon = new("Black Dragon", 2010,
			[
				new EventPlacement(21520, new Vector3(870.5815f, 177.9865f, 724.4089f), new Quaternion(0f, 0.9699f, 0f, 0.2436f)),
				new EventPlacement(21520, new Vector3(873.347f, 178.0289f, 727.5297f), new Quaternion(0f, 0.9963f, 0f, 0.0863f)),
				new EventPlacement(21520, new Vector3(878.6581f, 178.0617f, 727.5513f), new Quaternion(0f, 0.996f, 0f, -0.0889f)),
				new EventPlacement(21520, new Vector3(882.4924f, 178.0504f, 725.0654f), new Quaternion(0f, 0.9781f, 0f, -0.2079f))
			],
			41413, 220047, 60.3, 60.5, 5,
			new EventPlacement(21508, new Vector3(876.1996f, 177.8855f, 707.8248f), Quaternion.Identity), 304.2, 16984);

		/// <summary>Every world boss event.</summary>
		public static IReadOnlyList<WorldBossEvent> All { get; } = [BlackDragon];

		/// <summary>The types the events put in the world - their heralds and bosses. None stands in the world on its own.</summary>
		public static IEnumerable<uint> TemplateIds => All.SelectMany(e => e.Heralds.Select(h => h.TemplateId).Append(e.Boss.TemplateId)).Distinct();

		/// <summary>The event that runs on a map, or null.</summary>
		public static WorldBossEvent? ForMap(uint mapId)
		{
			return All.FirstOrDefault(e => e.MapId == mapId);
		}
	}
}
