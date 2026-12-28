using System.Collections.Generic;
using System.Numerics;

namespace Faolan.GameServer.World
{
	/// <summary>
	///     What a raid boss does in a fight beyond its casts: the lines it speaks and the adds it brings in, on the
	///     fight's clock.
	/// </summary>
	/// <remarks>
	///     A line is a client-side scry script the server starts on every player in the zone, naming the boss and the
	///     stock phrase; each client then asks for the phrase's text (<c>PlayStockphraseAsSubtitle</c>), which
	///     <c>StockConversationService</c> answers. Retail sends every client the start once per player in the zone,
	///     framed to that player.
	/// </remarks>
	/// <param name="PullLine">
	///     The stock phrase it speaks on its pull, or null for a boss retail never heard speak: <c>{stock_1NN}</c> is
	///     <c>100 + NN</c> in the <see cref="BossVoice.Stockphrase" /> voice, <c>npc_specific_stock_NN</c> in the
	///     <see cref="BossVoice.NpcSpecific" /> one.
	/// </param>
	/// <param name="Lines">The lines it speaks once each, a set time into the fight.</param>
	/// <param name="Wave">The adds it brings in on a timer, or null.</param>
	/// <param name="WipeLine">The line it speaks when the fight ends with it alive, or null.</param>
	/// <param name="DeathSpawns">
	///     What appears when this one dies, or null: the next boss, the chest that holds the loot, or both.
	/// </param>
	public sealed record BossScript(byte? PullLine, IReadOnlyList<BossLine> Lines, BossWave? Wave = null, byte? WipeLine = null, IReadOnlyList<BossDeathSpawn>? DeathSpawns = null)
	{
		/// <summary>The scry script that plays a boss's stock phrase: <c>SourceChar</c>, <c>StockphraseNr</c> and, in some raids, <c>Use3DVoice</c>.</summary>
		public const uint StockphraseScriptId = 0x004143BB;

		/// <summary>
		///     The scry script that plays one of the speaker's own stock phrases: <c>SoundSourceNPC</c>,
		///     <c>Stockphrase1=npc_specific_stock_NN</c>. [V1: a level 80 Palace of Cetriss raid capture, map 3082,
		///     frame 66026.]
		/// </summary>
		public const uint NpcSpecificStockphraseScriptId = 0x0030E428;

		/// <summary>Which of the two stock-phrase scripts its lines go out as.</summary>
		public BossVoice Voice { get; init; } = BossVoice.Stockphrase;

		/// <summary>
		///     The creatures the room brings in on the fight's clock beside the boss's adds: pools, falling rocks, the
		///     things that hurt whoever stands near them. Each is a wave of its own, with its own clock and lifetime.
		/// </summary>
		public IReadOnlyList<BossWave> Hazards { get; init; } = [];

		/// <summary>The form that takes over from it part-way through the fight, or null.</summary>
		public BossNextForm? NextForm { get; init; }

		/// <summary>The lines it speaks once each as its health falls, the highest health first.</summary>
		public IReadOnlyList<BossHealthLine> HealthLines { get; init; } = [];

		/// <summary>The creatures its falling health brings into the room, once each a fight.</summary>
		public IReadOnlyList<BossHealthSpawn> HealthSpawns { get; init; } = [];

		/// <summary>The doors of its room its fight moves, or null.</summary>
		public BossDoors? Doors { get; init; }

		/// <summary>The line it speaks as it dies, or null.</summary>
		public byte? DeathLine { get; init; }

		/// <summary>The line it says to each player who comes near before the pull, or null.</summary>
		public BossApproach? Approach { get; init; }
	}

	/// <summary>The doors a boss's fight moves, each by its world object's name, in the order retail moves them.</summary>
	/// <remarks>
	///     Unlike a door a player opens, these stay as the fight leaves them, with no timer to close them
	///     (<see cref="WorldObjectService.MoveDoor" />).
	/// </remarks>
	/// <param name="ShutOnPull">The door that shuts the raid in with it.</param>
	/// <param name="OpenOnWipe">The doors that open as the fight ends with it alive.</param>
	/// <param name="OpenOnDeath">The doors that open as it dies: the way back, then the way on.</param>
	public sealed record BossDoors(IReadOnlyList<string> ShutOnPull, IReadOnlyList<string> OpenOnWipe, IReadOnlyList<string> OpenOnDeath);

	/// <summary>The scry script a boss's lines are started with: retail uses one or the other per raid.</summary>
	public enum BossVoice
	{
		/// <summary>
		///     <see cref="BossScript.StockphraseScriptId" />, the line by number, with <c>Use3DVoice=0</c>: the Chamber of
		///     Lost Dreams.
		/// </summary>
		Stockphrase,

		/// <summary>
		///     The same script and number without the <c>Use3DVoice</c> parameter: Thoth-Amon's
		///     Stronghold and the Jade Citadel, on every one of their captured lines.
		/// </summary>
		StockphraseBare,

		/// <summary><see cref="BossScript.NpcSpecificStockphraseScriptId" />, the line by name: the Palace of Cetriss.</summary>
		NpcSpecific
	}

	/// <summary>
	///     A creature that appears where it stands, once, after the boss dies: the next boss of the raid, or the
	///     creature the raid kills for its loot (the Avatar's Treasures).
	/// </summary>
	/// <param name="DelaySeconds">How long after the death it appears: 0 for the frame of the death.</param>
	public sealed record BossDeathSpawn(uint TemplateId, Vector3 Position, Quaternion Rotation, double DelaySeconds = 0);

	/// <summary>
	///     The form a boss changes into: at <paramref name="BelowHealthPercent" /> of its health it leaves the room and
	///     this one stands in its place, on the share of health the first form left off at.
	/// </summary>
	/// <param name="TemplateId">The type of the next form.</param>
	/// <param name="Position">Where it appears.</param>
	/// <param name="Rotation">How it stands.</param>
	/// <param name="BelowHealthPercent">The highest health the captured fights show the first form leaving at.</param>
	public sealed record BossNextForm(uint TemplateId, Vector3 Position, Quaternion Rotation, double BelowHealthPercent)
	{
		/// <summary>The cast of the first form whose landing is the change, or null for one that comes with the health alone.</summary>
		public uint? AfterSpellBaseId { get; init; }
	}

	/// <summary>
	///     A zone's death spawns that are still waiting out their delay (<see cref="BossDeathSpawn.DelaySeconds" />).
	///     They wait on the zone rather than the boss, because a delay can outlast the boss's corpse.
	/// </summary>
	public sealed class PendingDeathSpawns
	{
		private readonly List<(BossDeathSpawn Spawn, string Boss, double Left)> _pending = [];

		/// <summary>Whether a spawn of this type is waiting.</summary>
		public bool Holds(uint templateId)
		{
			return _pending.Exists(p => p.Spawn.TemplateId == templateId);
		}

		/// <summary>Starts <paramref name="spawn" />'s delay, unless one of its type is already waiting.</summary>
		/// <param name="spawn">What the death brings.</param>
		/// <param name="boss">The boss that died, for the log.</param>
		public void Add(BossDeathSpawn spawn, string boss)
		{
			if (!Holds(spawn.TemplateId))
				_pending.Add((spawn, boss, spawn.DelaySeconds));
		}

		/// <summary>Moves the delays on by <paramref name="deltaSeconds" /> and takes out every spawn now due, oldest first.</summary>
		public List<(BossDeathSpawn Spawn, string Boss)> Advance(double deltaSeconds)
		{
			List<(BossDeathSpawn Spawn, string Boss)> due = [];
			for (var i = 0; i < _pending.Count; i++)
			{
				var (spawn, boss, left) = _pending[i];
				left -= deltaSeconds;
				if (left > 0)
				{
					_pending[i] = (spawn, boss, left);
					continue;
				}

				due.Add((spawn, boss));
				_pending.RemoveAt(i--);
			}

			return due;
		}
	}

	/// <summary>
	///     A line a boss says to each player who comes near it before the pull: once <paramref name="AfterSeconds" />
	///     have passed with the player inside <paramref name="Radius" />, and again after the player has gone beyond
	///     <paramref name="ForgetRadius" /> and come back. The record names that player, and only that player's client
	///     plays it.
	/// </summary>
	public sealed record BossApproach(byte Line, float Radius, double AfterSeconds, float ForgetRadius);

	/// <summary>A line spoken once, <paramref name="AtSeconds" /> into the fight.</summary>
	public sealed record BossLine(byte Stockphrase, double AtSeconds);

	/// <summary>A line spoken once, when the boss is down to <paramref name="BelowHealthPercent" /> of its health.</summary>
	/// <param name="Stockphrase">The line.</param>
	/// <param name="BelowHealthPercent">The highest health the captured fights show it spoken at.</param>
	public sealed record BossHealthLine(byte Stockphrase, double BelowHealthPercent);

	/// <summary>
	///     A creature that comes into the room once, when the boss is down to <paramref name="BelowHealthPercent" /> of its
	///     health: another boss of the same fight, or someone who takes a hand in it. A wipe takes it away again.
	/// </summary>
	/// <param name="TemplateId">Its type; it keeps the disposition its type states.</param>
	/// <param name="Position">Where it appears.</param>
	/// <param name="Rotation">How it stands.</param>
	/// <param name="BelowHealthPercent">The highest health the captured fights show it come in at.</param>
	/// <param name="DelaySeconds">From that health to its arrival.</param>
	public sealed record BossHealthSpawn(uint TemplateId, Vector3 Position, Quaternion Rotation, double BelowHealthPercent, double DelaySeconds = 0)
	{
		/// <summary>The line another creature of the room speaks as it arrives, or null.</summary>
		public BossHerald? Herald { get; init; }

		/// <summary>It takes part in the fight on arrival although its type is not hostile.</summary>
		public bool Fights { get; init; }
	}

	/// <summary>A line <paramref name="Stockphrase" /> spoken by the living creature of type <paramref name="TemplateId" /> in the room, if there is one.</summary>
	public sealed record BossHerald(uint TemplateId, byte Stockphrase);

	/// <summary>
	///     Adds that come in on the fight's clock: the first wave <paramref name="FirstSeconds" /> into it, then one every
	///     <paramref name="IntervalSeconds" />.
	/// </summary>
	/// <param name="TemplateIds">The types one wave brings.</param>
	/// <param name="Spots">
	///     Where they appear. With <paramref name="RotateSpots" /> the whole wave appears at one spot, the next wave at
	///     the next; without, the add at index i appears at spot i.
	/// </param>
	/// <param name="Line">The line the boss speaks with each wave, or null.</param>
	public sealed record BossWave(IReadOnlyList<uint> TemplateIds, IReadOnlyList<Vector3> Spots, bool RotateSpots, double FirstSeconds, double IntervalSeconds, byte? Line = null)
	{
		/// <summary>How long a creature of the wave stands before it fades, or null for an add that stays until killed.</summary>
		public double? LifetimeSeconds { get; init; }

		/// <summary>How many waves come in at most, or null for as long as the fight lasts.</summary>
		public int? MaxWaves { get; init; }

		/// <summary>
		///     Waves that come in bursts: <see cref="BurstCount" /> of them <paramref name="IntervalSeconds" /> apart,
		///     the next burst opening <see cref="BurstEverySeconds" /> after the last one opened. 0 for even waves.
		/// </summary>
		public int BurstCount { get; init; }

		/// <summary>From the first wave of one burst to the first of the next; see <see cref="BurstCount" />.</summary>
		public double BurstEverySeconds { get; init; }

		/// <summary>
		///     Each wave appears whole at one of <see cref="Spots" /> picked at random: retail uses the same few spots in
		///     a different order every fight.
		/// </summary>
		public bool RandomSpot { get; init; }

		/// <summary>How far into the fight wave <paramref name="wave" /> (0 for the first) comes in.</summary>
		public double TimeOf(int wave)
		{
			return BurstCount > 0
				? FirstSeconds + wave / BurstCount * BurstEverySeconds + wave % BurstCount * IntervalSeconds
				: FirstSeconds + wave * IntervalSeconds;
		}

		/// <summary>Where wave <paramref name="wave" />'s add <paramref name="index" /> appears.</summary>
		public Vector3 SpotFor(int wave, int index)
		{
			return RotateSpots ? Spots[wave % Spots.Count] : Spots[index % Spots.Count];
		}
	}

	/// <summary>One thing a boss's fight asks the broadcaster to do this tick.</summary>
	public abstract record BossStep
	{
		/// <summary>Speak a line.</summary>
		public sealed record Speak(byte Stockphrase) : BossStep;

		/// <summary>Bring in wave <paramref name="Ordinal" /> of the script's hazard <paramref name="Index" /> (<see cref="BossScript.Hazards" />).</summary>
		public sealed record Hazard(int Index, int Ordinal) : BossStep;

		/// <summary>Speak the approach line to one player (<see cref="BossScript.Approach" />).</summary>
		public sealed record SpeakTo(uint Player, byte Stockphrase) : BossStep;

		/// <summary>Bring in the wave with this ordinal (0 for the first).</summary>
		public sealed record Wave(int Ordinal) : BossStep;

		/// <summary>Bring in the script's health spawn <paramref name="Index" /> (<see cref="BossScript.HealthSpawns" />).</summary>
		public sealed record HealthSpawn(int Index) : BossStep;

		/// <summary>The fight is over with the boss alive: take its adds away.</summary>
		public sealed record Reset : BossStep;

		/// <summary>A landed cast leaves a creature (<see cref="CreatureCastAttack.Summon" />) at <paramref name="Position" />.</summary>
		public sealed record Summon(CastSummon What, Vector3 Position, double SinceBegin = 0) : BossStep;

		/// <summary>The boss is low enough for its next form (<see cref="BossScript.NextForm" />) to take over.</summary>
		public sealed record NextForm : BossStep;

		/// <summary>An add's cast gives the boss it came in for back <paramref name="Percent" /> of its health.</summary>
		public sealed record HealBoss(double Percent, uint SpellBaseId) : BossStep;

		/// <summary>The fight has begun: shut the doors it shuts (<see cref="BossDoors.ShutOnPull" />).</summary>
		public sealed record Pulled : BossStep;

		/// <summary>The boss died: open its doors, and bring in what its death brings, now or once its delay has passed.</summary>
		public sealed record Died : BossStep;
	}

	/// <summary>
	///     A raid boss's fight in progress: its clock and what of the script has run. Created on the pull, dropped when
	///     the fight ends. The steps it queues wait on the boss (<see cref="WorldEntity.BossSteps" />), which outlives the
	///     fight, so a reset or a death queued as the fight ends still reaches the broadcaster.
	/// </summary>
	public sealed class BossFight
	{
		/// <summary>Seconds since the pull.</summary>
		public double Seconds { get; set; }

		/// <summary>Whether the boss has been told to change into its next form.</summary>
		public bool FormChanged { get; set; }

		/// <summary>How many of the script's timed lines have been spoken.</summary>
		public int LinesSpoken { get; set; }

		/// <summary>How many of the script's health lines have been spoken.</summary>
		public int HealthLinesSpoken { get; set; }

		/// <summary>Seconds left before each health spawn whose health has been reached, by its index; below zero once it has come.</summary>
		public Dictionary<int, double> HealthSpawnDelays { get; } = [];

		/// <summary>How many waves have come in.</summary>
		public int WavesSent { get; set; }

		/// <summary>The spells already drawn from a cast's <see cref="CreatureCastAttack.Variants" /> in this fight.</summary>
		public HashSet<uint> VariantsDrawn { get; } = [];

		/// <summary>How many waves of each of the script's hazards have come in, by its index.</summary>
		public Dictionary<int, int> HazardsSent { get; } = [];

		/// <summary>
		///     Queues what the boss's health, now at <paramref name="healthPercent" />, brings about: its health lines and its
		///     health spawns, each once a fight.
		/// </summary>
		public void AdvanceHealth(BossScript script, double healthPercent, double deltaSeconds, Queue<BossStep> pending)
		{
			while (HealthLinesSpoken < script.HealthLines.Count && healthPercent <= script.HealthLines[HealthLinesSpoken].BelowHealthPercent)
				pending.Enqueue(new BossStep.Speak(script.HealthLines[HealthLinesSpoken++].Stockphrase));

			for (var i = 0; i < script.HealthSpawns.Count; i++)
			{
				if (HealthSpawnDelays.TryGetValue(i, out var left))
				{
					if (left < 0)
						continue;

					left -= deltaSeconds;
				}
				else if (healthPercent <= script.HealthSpawns[i].BelowHealthPercent)
					left = script.HealthSpawns[i].DelaySeconds;
				else
					continue;

				if (left <= 0)
				{
					pending.Enqueue(new BossStep.HealthSpawn(i));
					left = -1;
				}

				HealthSpawnDelays[i] = left;
			}
		}

		/// <summary>Advances the clock and queues every line and wave now due onto <paramref name="pending" />.</summary>
		public void Advance(BossScript script, double deltaSeconds, Queue<BossStep> pending)
		{
			Seconds += deltaSeconds;
			while (LinesSpoken < script.Lines.Count && script.Lines[LinesSpoken].AtSeconds <= Seconds)
				pending.Enqueue(new BossStep.Speak(script.Lines[LinesSpoken++].Stockphrase));

			for (var i = 0; i < script.Hazards.Count; i++)
			{
				var hazard = script.Hazards[i];
				var sent = HazardsSent.GetValueOrDefault(i);
				while ((hazard.MaxWaves is not { } max || sent < max) && hazard.TimeOf(sent) <= Seconds)
					pending.Enqueue(new BossStep.Hazard(i, sent++));
				HazardsSent[i] = sent;
			}

			if (script.Wave is not { } wave)
				return;

			while ((wave.MaxWaves is not { } most || WavesSent < most) && wave.TimeOf(WavesSent) <= Seconds)
			{
				if (wave.Line is { } line)
					pending.Enqueue(new BossStep.Speak(line));
				pending.Enqueue(new BossStep.Wave(WavesSent++));
			}
		}
	}
}
