using System;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;

namespace Faolan.Core.Progression
{
	/// <summary>Werewolves that come together, <paramref name="AfterSeconds" /> after whatever they wait for.</summary>
	public sealed record NightPack(double AfterSeconds, ImmutableArray<Vector3> Spots);

	/// <summary>
	///     A goal that is met by holding out: its packs come one after another, each once the last of the one before is
	///     dead, and the goal is solved <paramref name="SolveSeconds" /> after the last death.
	/// </summary>
	/// <param name="GoalId">The goal. Reaching its marker does not solve it.</param>
	/// <param name="Anchor">Where the player has to be for it to begin.</param>
	/// <param name="Within">How near.</param>
	public sealed record NightStand(uint GoalId, Vector2 Anchor, float Within, ImmutableArray<NightPack> Packs, double SolveSeconds);

	/// <summary>A sound a marker plays, <paramref name="AtSeconds" /> after the player comes near it.</summary>
	public sealed record NightSound(uint WorldObjectId, uint EffectId, double AtSeconds);

	/// <summary>What a player walks into on the road: the sounds of its markers and the werewolves it brings, once.</summary>
	public sealed record NightAmbush(Vector2 Spot, ImmutableArray<NightSound> Sounds, ImmutableArray<NightPack> Packs);

	/// <summary>
	///     Conarch Village by night (map 1011), the 2013 Halloween event: which werewolves come where, and which goals they
	///     stand between the player and.
	/// </summary>
	/// <remarks>
	///     One level 41 player went through it once, so every spot and delay here is that run's. [V2: a level 41 barbarian's
	///     capture, map 1011, frames 55117 to 106758.] How near a player has to come for an ambush was not measurable: the
	///     capture holds a position only every few seconds. [V0: the reaches in Conarch Village by night]
	/// </remarks>
	public static class ConarchNightCatalog
	{
		public const uint Map = 1011, Day = 1000;

		/// <summary>The quests: "The Hard Way", the night's first, the one each door waits for, the last, and what follows it.</summary>
		public const uint Sheep = 19307, Knockout = 19308, First = 19275, Outpost = 19280, Palisade = 19282, Wolfsbane = 19286, Pack = 19288, After = 19289, Horror = 19296;

		public const uint WerewolfFightGoal = 13903, DefendGoal = 13895, ClearGoal = 13896, PalisadeGoal = 13898, SquareGoal = 13899, BisclavretTalkGoal = 13901, BisclavretFightGoal = 13907,
			UlfheoinnFightGoal = 13909, HorrorFightGoal = 13921;

		/// <summary>How near a marker springs its ambush.</summary>
		public const float AmbushReach = 27f;

		private const uint Howl = 0x4C4357, Scream = 0x4C4367, DistantScream = 0x4C4369;

		/// <summary>Where the knocked-out player wakes.</summary>
		public static readonly Vector3 Arrival = new(286.0f, 80.7f, 662.4f);

		public static readonly ImmutableArray<NightStand> Stands =
		[
			new(DefendGoal, new Vector2(431, 537), 40f,
			[
				new(6.5, [new(407.7f, 83.9f, 493.1f), new(402.6f, 84.0f, 495.6f), new(398.8f, 84.3f, 494.6f), new(403.1f, 84.3f, 497.0f)]),
				new(12, [new(407.7f, 83.9f, 493.1f), new(405.4f, 83.9f, 495.1f), new(398.8f, 84.3f, 494.6f)]),
				new(12, [new(392.8f, 97.7f, 537.5f), new(447.8f, 98.4f, 528.1f), new(446.9f, 98.1f, 525.9f)])
			], 1.6),
			new(ClearGoal, new Vector2(406, 455), 28f,
			[
				new(0, [new(435.8f, 81.1f, 482.0f), new(394.5f, 75.7f, 439.5f)]),
				new(1, [new(443.7f, 70.2f, 425.2f), new(445.7f, 70.0f, 427.2f), new(447.0f, 70.0f, 430.2f)]),
				new(10, [new(398.3f, 84.7f, 495.6f), new(409.8f, 83.6f, 492.3f)])
			], 1.0),
			new(PalisadeGoal, new Vector2(308, 523), 40f,
			[
				new(0, [new(316.4f, 87.7f, 525.2f), new(316.9f, 87.7f, 528.5f)]),
				new(12, [new(304.0f, 91.4f, 525.5f)]),
				new(5, [new(304.0f, 92.4f, 516.4f), new(303.9f, 92.5f, 518.8f)]),
				new(5, [new(304.0f, 91.4f, 525.5f), new(304.1f, 92.0f, 513.6f)])
			], 1.2),
			new(SquareGoal, new Vector2(227, 474), 27f,
			[
				new(0, [new(231.4f, 100.9f, 461.4f), new(243.8f, 97.8f, 453.1f), new(229.4f, 100.6f, 461.1f)]),
				new(6, [new(282.0f, 96.3f, 479.3f), new(204.9f, 98.2f, 480.6f), new(266.3f, 90.1f, 458.1f)]),
				new(5.4, [new(282.0f, 96.3f, 479.3f), new(243.8f, 97.8f, 453.1f), new(242.5f, 97.7f, 452.5f)])
			], 5.3)
		];

		public static readonly ImmutableArray<NightAmbush> Ambushes =
		[
			new(new Vector2(367.9f, 628.5f), [new(3106317317, Howl, 0)], [new(0, [new(378.2f, 78.0f, 612.8f), new(377.1f, 78.0f, 611.1f)])]),
			new(new Vector2(369.4f, 582.9f), [new(2416392136, Scream, 0)], []),
			new(new Vector2(347.3f, 562.4f), [new(2519847616, DistantScream, 0), new(2519847616, Howl, 2)],
				[new(1.2, [new(350.7f, 82.4f, 570.6f), new(352.4f, 82.2f, 570.1f)]), new(2, [new(349.2f, 82.6f, 571.9f)])]),
			new(new Vector2(353.3f, 529.4f), [new(2518801196, DistantScream, 0)], []),
			new(new Vector2(337.4f, 459.5f), [new(3050856465, Scream, 0)],
				[new(1, [new(337.2f, 73.8f, 461.4f), new(337.3f, 73.1f, 459.3f)]), new(4, [new(347.0f, 78.7f, 455.9f), new(347.9f, 77.7f, 453.2f)])]),
			new(new Vector2(394.3f, 452.1f), [new(1393634565, Scream, 0), new(3728992830, DistantScream, 0)], [new(3.1, [new(393.6f, 75.7f, 443.4f)])]),
			new(new Vector2(392.5f, 484.7f), [], [new(0, [new(392.5f, 82.3f, 484.7f)])]),
			new(new Vector2(436.2f, 482.5f), [], [new(0, [new(435.5f, 81.2f, 483.7f), new(436.9f, 81.6f, 481.2f)])]),
			new(new Vector2(396.6f, 538.5f), [new(4203723222, Howl, 0)], [new(0, [new(392.8f, 97.7f, 537.5f), new(395.2f, 97.9f, 540.7f)])]),
			new(new Vector2(395.5f, 367.6f), [new(1575792136, Howl, 0)], [new(0, [new(398.2f, 63.0f, 359.6f)])]),
			new(new Vector2(339.2f, 364.1f), [new(1870222056, Howl, 0)], [new(0, [new(331.2f, 55.0f, 408.4f)])]),
			new(new Vector2(266.1f, 521.7f), [new(4104586821, Scream, 0)], [new(3, [new(251.0f, 98.1f, 544.7f)])])
		];

		/// <summary>The three that come 15 s after the player is sent for Bisclavret's wolfsbane.</summary>
		public static readonly NightPack WolfsbanePack = new(15, [new(183.5f, 97.3f, 504.1f), new(196.5f, 100.0f, 518.0f), new(182.7f, 98.6f, 489.8f)]);

		/// <summary>The three behind the outpost's door, which opens with its goal.</summary>
		public static readonly NightPack OutpostPack = new(0, [new(426.1f, 80.3f, 425.3f), new(426.3f, 80.3f, 421.7f), new(422.0f, 80.3f, 421.6f)]);

		/// <summary>The two behind the palisade, which breaks with its goal.</summary>
		public static readonly NightPack PalisadePack = new(0, [new(293.6f, 94.7f, 510.1f), new(288.8f, 94.9f, 512.5f)]);

		/// <summary>Whether goal <paramref name="goalId" /> is met by a stand rather than by walking near its marker.</summary>
		public static bool IsStand(uint goalId) => Stands.Any(s => s.GoalId == goalId);
	}
}
