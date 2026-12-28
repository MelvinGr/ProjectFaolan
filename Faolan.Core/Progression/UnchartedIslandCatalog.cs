using System.Collections.Generic;
using System.Numerics;

namespace Faolan.Core.Progression
{
	/// <summary>One group of pirates coming aboard.</summary>
	/// <param name="AfterSeconds">From the group before it, dead or not; the first from when the player could be attacked.</param>
	public sealed record PirateWave(double AfterSeconds, PirateSpot[] Pirates);

	/// <summary>Where a pirate appears, and which way it faces.</summary>
	public readonly record struct PirateSpot(Vector3 Position, Quaternion Facing);

	/// <summary>
	///     The voyage to the Uncharted Island (map 6823): the crossing, and the pirates who board the ship on arrival.
	/// </summary>
	/// <remarks>
	///     Every spot and time is from the one captured voyage, a level 40 barbarian's, frames 110079 to 116101. Its script names
	///     nine places the ship could have been sent (<see cref="CrossingParameters" />) and the capture went to one of them, so
	///     what waits at the others is not known. [V0: the other shores of the uncharted voyage]
	/// </remarks>
	public static class UnchartedIslandCatalog
	{
		public const uint Map = 6823;

		/// <summary>The type of every pirate that boards.</summary>
		public const uint Pirate = 19313;

		/// <summary>Beyond the Map's Edge: be on the ship when it arrives.</summary>
		public const uint ArriveGoal = 12099;

		/// <summary>Dangerous Waters: hold the ship.</summary>
		public const uint DefendGoal = 12100;

		/// <summary>The server-side script behind the crossing, as it was announced to the player.</summary>
		public const uint CrossingScript = 4620460;

		/// <inheritdoc cref="CrossingScript" />
		public const string CrossingParameters = "HashList=B2IZ|WIT7|KS7L|25R8|145P|ZAZV|QBV2|JW3E|OQ4P;Playfield=6823;Style=105";

		/// <summary>From a pirate's arrival to its turning on the player.</summary>
		public const double TurnSeconds = 3;

		/// <summary>From the last pirate's death to the goal.</summary>
		public const double SolveSeconds = 0.5;

		// The western ship's rail, its stern, and the eastern ship's two companionways.
		private static readonly Quaternion West = new(-0.0422529988f, -0.818372011f, -0.008684f, -0.573068023f);
		private static readonly Quaternion Stern = new(-0.0247339997f, -0.200873002f, -0.0353399999f, -0.978667021f);
		private static readonly Quaternion East = new(0, -0.989902973f, 0, 0.141745001f);
		private static readonly Quaternion EastStern = new(0, -0.637291014f, 0, 0.770623028f);

		public static IReadOnlyList<PirateWave> Waves { get; } =
		[
			new(3.3,
			[
				new(new(493.45f, 94.22f, 375.56f), West), new(new(538.54f, 93.07f, 386.45f), East), new(new(546.79f, 94.03f, 370.39f), EastStern),
				new(new(546.22f, 93.91f, 371.21f), EastStern), new(new(494.38f, 94.20f, 375.93f), West), new(new(492.85f, 94.18f, 374.76f), West),
				new(new(492.49f, 94.32f, 375.82f), West), new(new(501.64f, 93.27f, 359.30f), Stern)
			]),
			new(15.4,
			[
				new(new(493.45f, 94.22f, 375.56f), West), new(new(501.64f, 93.27f, 359.30f), Stern), new(new(546.79f, 94.03f, 370.39f), EastStern),
				new(new(547.79f, 94.09f, 370.42f), EastStern), new(new(538.54f, 93.07f, 386.45f), East), new(new(494.37f, 94.12f, 375.16f), West),
				new(new(500.64f, 93.28f, 359.37f), Stern), new(new(539.53f, 93.08f, 386.40f), East)
			]),
			new(15.6,
			[
				new(new(538.54f, 93.07f, 386.45f), East), new(new(538.94f, 93.09f, 385.54f), East), new(new(493.45f, 94.22f, 375.56f), West),
				new(new(501.64f, 93.27f, 359.30f), Stern), new(new(501.62f, 93.28f, 360.30f), Stern), new(new(537.69f, 93.07f, 385.91f), East),
				new(new(493.70f, 94.11f, 374.59f), West), new(new(539.35f, 93.07f, 387.03f), East)
			])
		];
	}
}
