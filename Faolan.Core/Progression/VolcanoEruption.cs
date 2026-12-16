using System.Collections.Immutable;
using System.Numerics;

namespace Faolan.Core.Progression
{
	/// <summary>
	///     The Tortage volcano's eruption, which follows For the King's scene and lasts until the player leaves map 4015:
	///     meteors and lava fountains across the zone, Scorched Skin on the player every 14.5 s, and Acheronian cultists
	///     burning to death along the escape path. Every value is from a level 20-21 barbarian capture, frames
	///     102537-105701, the only capture of the eruption.
	/// </summary>
	/// <remarks>
	///     <list type="bullet">
	///         <item>
	///             The meteors are the client's: the server starts script <see cref="ScriptId" /> on the player with a
	///             particle list (<c>StartClientSideScryScriptWithParams</c>) and the script rains them. Retail runs it in
	///             three <see cref="Phases" />, stopping each before starting the next.
	///         </item>
	///         <item>
	///             The player's damage is not tied to where a meteor lands: the client reports nothing while they fall,
	///             and Scorched Skin lands on a fixed 14.5 s cadence wherever the player stands (<see cref="Burn" />).
	///         </item>
	///         <item>
	///             The burning NPCs are created for the eruption (sequential handles 0x1324f-0x13257, each seen only
	///             burning) in four groups, each as the player passes a point on the escape path (<see cref="Victims" />).
	///             Each one is set burning (Volcanic Burn, no caster), flees along a short path, plays one emote and dies.
	///         </item>
	///     </list>
	///     A player who skips the scene, or logs in on the volcano after it, gets no eruption: no capture shows either case.
	/// </remarks>
	public static class VolcanoEruption
	{
		/// <summary>Tortage Volcano.</summary>
		public const uint MapId = 4015;

		/// <summary>The client script that rains the meteors.</summary>
		public const uint ScriptId = 0x0037E444;

		/// <summary>From the scene's end (the client's <c>CinematicTransition</c>, frame 102519) to the first phase (frame 102537).</summary>
		public const float AfterSceneSeconds = 1.120f;

		/// <summary>How often the server checks for the player leaving and for a victim group to trigger.</summary>
		public const float PollSeconds = 0.25f;

		private const string ParticleList = "environ_volcano_eruption1|environ_volcano_eruption2|environ_volcano_eruption3|special_volcano_meteor";

		/// <summary>
		///     The meteor script's three runs, at their offsets from the eruption's start. The third runs until the player
		///     leaves: retail stopped it 1.1 s before the player used the exit (frame 105701).
		/// </summary>
		public static readonly ImmutableArray<EruptionPhase> Phases =
		[
			new(0f, 28.758f, [("ParticlesPerTrigger", "80"), ("TimeBetweenParticles", "0.10000000149"), ("ParticleList", ParticleList), ("TotalAIPointCount", "57"),
				("RandomTimeBetweenParticles", "0.20000000298"), ("PreComputed", "1")]),
			new(29.073f, 59.359f, [("ParticlesPerTrigger", "80"), ("TimeBetweenParticles", "0.10000000149"), ("ParticleList", ParticleList), ("TotalAIPointCount", "56"),
				("RandomTimeBetweenParticles", "0.20000000298"), ("PreComputed", "2")]),
			new(59.937f, null, [("ParticlesPerTrigger", "90"), ("TimeBetweenParticles", "0.20000000298"), ("ParticleList", ParticleList), ("TotalAIPointCount", "59"),
				("RandomTimeBetweenParticles", "0.5"), ("PreComputed", "3")])
		];

		/// <summary>
		///     Scorched Skin (193459) on the player: first 4.287 s into the eruption, then every 14.5 s (six landings at
		///     4.287, 18.781, 33.283, 47.799, 62.311, 76.827 ...). Each one ticks four times a second apart for 5% of the
		///     player's maximum health (its SpellStatEffects row: stat 27, percent kind, -5 every 100 cs) and ends 4.49 s
		///     after it lands, though its record states 8 s.
		/// </summary>
		public static readonly EruptionBurn Burn = new(193459, 4.287f, 14.5f, 1.0f, 4, 4.487f, 5);

		/// <summary>Volcanic Burn (3800370), the casterless burn on each victim: 60000 cs, level 5 on every record.</summary>
		public const uint VictimBurnSpellId = 3800370;

		/// <summary>The victim burn's stated duration and level.</summary>
		public const uint VictimBurnCentiseconds = 60000, VictimBurnLevel = 5;

		/// <summary>The startle a victim of a later group plays as it appears, before it is set burning (BccAction).</summary>
		public const uint StartleBehaviorId = 41413;

		/// <summary>The burning run a victim plays as the burn lands (BccAction).</summary>
		public const uint BurningBehaviorId = 41414;

		/// <summary>The emote a victim plays 3.25 s before it dies, and its activation time.</summary>
		public const uint DeathThroesEmoteId = 42026, DeathThroesCentiseconds = 324;

		/// <summary>From a victim's appearance: the startle, the burn, and its flee path (frames 104027, 104036, 104037).</summary>
		public const float StartleSeconds = 0.005f, BurnSeconds = 0.19f, FleeSeconds = 0.2f;

		/// <summary>How long a victim's body lies before it is removed. Retail removed them 13-26 s after death.</summary>
		public const float BodyLingersSeconds = 20f;

		/// <summary>
		///     Cannibal Slave of Acheron, Mercenary of Acheron, Heretic of Acheron: the types the victims' spawns carry
		///     (frames 103330-105285, handles 0x1324F-0x13257).
		/// </summary>
		private const uint CannibalSlave = 1459, Mercenary = 11959, Heretic = 14399;

		/// <summary>
		///     The four groups, each triggered where the player stood when its first victim appeared. A victim's offsets
		///     are from its own appearance; its death and emote times are retail's, which do not follow from its path.
		/// </summary>
		public static readonly ImmutableArray<EruptionVictimGroup> Victims =
		[
			new(new Vector3(500.627f, 310.366f, 492.299f), false,
			[
				new(CannibalSlave, new Vector3(518.706f, 302.3672f, 489.298f), new Quaternion(0f, 0.830306f, 0f, 0.557307f), 0f, 4.397f, 7.653f,
				[
					new ScenePathLeg(0.9088959f, [new(518.706f, 302.3672f, 489.298f), new(519.591f, 302.3672f, 489.505f)]),
					new ScenePathLeg(7.0133605f,
						[new(519.591f, 302.367f, 489.505f), new(525.369f, 303.032f, 493.422f), new(528.131f, 303.032f, 494.557f), new(530.904f, 303.032f, 493.131f), new(532.786f, 303.032f, 490.111f), new(535.265f, 303.032f, 488.799f)])
				], new Vector3(535.265f, 302.3672f, 488.799f)),
				new(CannibalSlave, new Vector3(541.447f, 302.3672f, 502.871f), new Quaternion(0f, 0.977467f, 0f, 0.211087f), 1.053f, 5.110f, 8.362f,
				[
					new ScenePathLeg(0.9848312f, [new(541.447f, 302.3672f, 502.871f), new(541.387f, 302.3672f, 501.888f)]),
					new ScenePathLeg(3.2857616f,
					[
						new(541.387f, 302.367f, 501.888f), new(541.353f, 302.367f, 498.657f), new(538.225f, 302.367f, 497.523f), new(535.018f, 302.367f, 499.848f), new(531.344f, 302.367f, 499.571f),
						new(529.791f, 302.367f, 500.751f), new(530.776f, 302.367f, 504.441f), new(530.136f, 302.367f, 506.978f)
					])
				], new Vector3(530.136f, 302.3672f, 506.978f)),
				new(CannibalSlave, new Vector3(549.959f, 302.49466f, 481.608f), new Quaternion(0f, 0.977467f, 0f, 0.211087f), 2.097f, 5.078f, 8.335f,
				[
					new ScenePathLeg(1.3763416f, [new(549.959f, 302.49466f, 481.608f), new(549.529f, 302.43314f, 482.914f)]),
					new ScenePathLeg(2.9494598f,
					[
						new(549.529f, 302.439f, 482.914f), new(550.764f, 302.439f, 485.511f), new(555.178f, 302.439f, 486.267f), new(558.632f, 302.439f, 483.447f), new(563.139f, 302.611f, 483.048f),
						new(566.564f, 302.611f, 481.251f), new(568.457f, 302.611f, 480.719f)
					])
				], new Vector3(568.457f, 302.4385f, 480.719f))
			]),
			new(new Vector3(594.5f, 297.5f, 478.3f), true,
			[
				new(Mercenary, new Vector3(630.771f, 288.0882f, 475.946f), new Quaternion(0f, 0.999942f, 0f, 0.010731f), 0f, 4.594f, 7.841f,
				[
					new ScenePathLeg(1.5003109f, [new(630.771f, 288.0882f, 475.946f), new(629.608f, 288.12634f, 474.999f)]),
					new ScenePathLeg(4.7554083f,
					[
						new(629.608f, 288.313f, 474.999f), new(626.456f, 288.361f, 471.476f), new(627.63f, 288.361f, 468.867f), new(627.287f, 288.361f, 466.251f), new(625.237f, 288.361f, 465.425f),
						new(623.937f, 288.361f, 466.271f), new(623.626f, 288.361f, 468.423f), new(624.952f, 288.361f, 469.452f), new(626.667f, 288.361f, 468.879f)
					])
				], new Vector3(626.667f, 287.72656f, 468.879f)),
				new(Mercenary, new Vector3(620.294f, 289.15622f, 458.749f), new Quaternion(0f, 0.610062f, 0f, 0.792354f), 0.048f, 5.396f, 8.648f,
				[
					new ScenePathLeg(1.4962084f, [new(620.294f, 289.15622f, 458.749f), new(621.784f, 289.08472f, 458.633f)]),
					new ScenePathLeg(3.4413164f,
					[
						new(621.784f, 289.085f, 458.633f), new(624.153f, 288.425f, 456.245f), new(624.773f, 288.262f, 453.326f), new(626.677f, 288.467f, 450.967f), new(630.044f, 288.467f, 450.416f),
						new(634.445f, 288.192f, 450.714f), new(639.281f, 286.878f, 450.6f), new(641.122f, 286.878f, 450.8f)
					])
				], new Vector3(641.122f, 286.30594f, 450.8f))
			]),
			new(new Vector3(634.219f, 287.660f, 450.154f), true,
			[
				new(Heretic, new Vector3(665.042f, 288f, 433.434f), new Quaternion(0f, 0.607742f, 0f, 0.794135f), 0f, 7.355f, 10.612f,
				[
					new ScenePathLeg(1.4588292f, [new(665.042f, 288f, 433.434f), new(666.363f, 288f, 434.053f)]),
					new ScenePathLeg(3.5207198f,
					[
						new(666.363f, 287.988f, 434.053f), new(668.022f, 287.988f, 437.148f), new(671.227f, 287.988f, 440.093f), new(672.807f, 287.995f, 439.229f), new(676.145f, 287.988f, 439.544f),
						new(677.237f, 287.988f, 442.599f), new(681.925f, 287.988f, 442.934f), new(683.733f, 287.988f, 447.154f), new(682.82f, 287.988f, 448.453f), new(682.408f, 287.988f, 451.636f),
						new(683.14f, 287.988f, 454.526f)
					])
				], new Vector3(683.14f, 287.97058f, 454.526f)),
				new(Heretic, new Vector3(684.688f, 287.54163f, 409.19f), new Quaternion(0f, -0.380012f, 0f, 0.924982f), 2.045f, 8.473f, 11.728f,
				[
					new ScenePathLeg(1.4252794f, [new(684.688f, 287.54163f, 409.19f), new(683.558f, 287.65652f, 410.051f)]),
					new ScenePathLeg(9.840425f,
					[
						new(683.558f, 287.951f, 410.051f), new(684.51f, 287.951f, 419.836f), new(687.05f, 287.951f, 423.27f), new(692.362f, 287.951f, 426.971f), new(693.146f, 287.951f, 429.22f),
						new(691.177f, 287.951f, 435.283f), new(691.6f, 287.951f, 436.904f), new(693.701f, 287.951f, 438.644f), new(694.105f, 287.951f, 440.354f), new(692.21f, 288.801f, 442.921f)
					])
				], new Vector3(692.21f, 287.68384f, 442.921f)),
				new(Heretic, new Vector3(679.905f, 287.98526f, 389.259f), new Quaternion(0f, -0.380012f, 0f, 0.924982f), 4.092f, 6.426f, 9.680f,
				[
					new ScenePathLeg(1.3597659f, [new(679.905f, 287.98526f, 389.259f), new(679.061f, 287.97275f, 390.325f)]),
					new ScenePathLeg(8.023691f,
						[new(679.061f, 288.032f, 390.325f), new(677.709f, 288.032f, 398.208f), new(680.333f, 288.032f, 402.932f), new(678.069f, 288.032f, 409.967f), new(679.856f, 288.032f, 418.04f)])
				], new Vector3(679.856f, 288f, 418.04f))
			]),
			new(new Vector3(711.402f, 239.239f, 474.718f), true,
			[
				new(Mercenary, new Vector3(715.431f, 228.39357f, 496.597f), new Quaternion(0f, 0f, 0f, 1f), 0f, 4.865f, 8.121f,
				[
					new ScenePathLeg(0.9916337f, [new(715.431f, 228.39357f, 496.597f), new(715.369f, 228.35693f, 497.586f)]),
					new ScenePathLeg(8.177265f,
						[new(715.369f, 228.341f, 497.586f), new(721.129f, 228.341f, 503.344f), new(721.002f, 228.92f, 508.562f), new(722.852f, 229.269f, 513.248f), new(725.732f, 229.269f, 514.506f)])
				], new Vector3(725.732f, 229.08543f, 514.506f))
			])
		];

		/// <summary>
		///     How near the player must come to a group's point to set it off. Retail's player was 18-36 units from each
		///     group's first victim then; the radius is not measured, only wide enough that a player on the path reaches it.
		/// </summary>
		public const float TriggerRadius = 15f;
	}

	/// <summary>One run of the meteor script: from its start to its stop (null: until the player leaves), with its params.</summary>
	public sealed record EruptionPhase(float StartSeconds, float? StopSeconds, ImmutableArray<(string Key, string Value)> Params);

	/// <summary>
	///     The burn the player takes: spell, first landing, cadence, tick spacing and count, when it ends, and each tick's
	///     share of maximum health in percent.
	/// </summary>
	public sealed record EruptionBurn(uint SpellId, float FirstSeconds, float PeriodSeconds, float TickSeconds, int Ticks, float EndSeconds, int PercentOfMaxHealth);

	/// <summary>A group of victims, the point that sets it off, and whether its victims open with the startle.</summary>
	public sealed record EruptionVictimGroup(Vector3 Trigger, bool Startles, ImmutableArray<EruptionVictim> Victims);

	/// <summary>
	///     One burning victim: its type, where it appears and its facing, its delay from the group's trigger, when it plays
	///     its emote and when it dies (both from its appearance), its flee path, and the spot it dies on.
	/// </summary>
	public sealed record EruptionVictim(
		uint NpcTemplateId,
		Vector3 Position,
		Quaternion Facing,
		float DelaySeconds,
		float EmoteSeconds,
		float DeathSeconds,
		ImmutableArray<ScenePathLeg> Flee,
		Vector3 DiesAt);
}
