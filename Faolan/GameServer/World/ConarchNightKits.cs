using System.Collections.Generic;
using Faolan.Core.Enums;

namespace Faolan.GameServer.World
{
	/// <summary>The fights of Conarch Village by night (map 1011), which <see cref="ConarchNight" /> stages.</summary>
	/// <remarks>
	///     The casts keep the captured records and clocks. [V2: a level 41 barbarian's capture, frames 101078 to 106166: one kill
	///     of Bisclavret and one of Ulfheoinn.]
	/// </remarks>
	internal static class ConarchNightKits
	{
		public const uint Ulfheoinn = 21627, FirstWerewolf = 21628, Werewolf = 21629, Ryarm = 21633, Bisclavret = 21634, PumpkinHorror = 21640, Moonlight = 21641, Sheep = 21647;

		/// <summary>The spell that heals a pool of moonlight, its caster, and burns the pool under a player.</summary>
		public const uint MoonlightHeal = 4995499;

		/// <summary>How far a pool of moonlight reaches, and how often it does what it does.</summary>
		public const float MoonlightReach = 2f;

		/// <inheritdoc cref="MoonlightReach" />
		public const double MoonlightSeconds = 0.5;

		/// <summary>Bisclavret takes the wolf's shape as he turns on the player.</summary>
		public static readonly CreatureCastAttack BisclavretShape = new(177217, 4995352, 0f, 480, 0)
			{ OnSelf = true, Damage = 0, MaxCasts = 1, BuffCentiseconds = 360000 };

		/// <summary>Ulfheoinn's Rending Strike: as the fight opens, then every 16.3 s.</summary>
		public static readonly CreatureCastAttack RendingStrike = new(52738, 4995474, 3f, 280, 10)
			{ Damage = 168, School = DamageSchool.Generic, IntervalSeconds = 16.3, FirstSeconds = 1 };

		/// <summary>His Slaughter, on everyone round the player he aims it at.</summary>
		public static readonly CreatureCastAttack Slaughter = new(52738, 4995490, 3f, 400, 15)
			{ Area = 5f, HitSpellId = 4995491, Damage = 240, School = DamageSchool.Generic, IntervalSeconds = 20, FirstSeconds = 8.3 };

		/// <summary>By the Light of the Moon: a pool of moonlight where his target stands, for a minute.</summary>
		public static readonly CreatureCastAttack LightOfTheMoon = new(52738, 4995492, 30f, 400, 15)
			{ Damage = 0, IntervalSeconds = 20.4, FirstSeconds = 13.2, Summon = new CastSummon(Moonlight, CastSummonPlace.Target, 60.5) { Waits = true } };

		public static readonly CreatureCastAttack[] Casts = [BisclavretShape, RendingStrike, Slaughter, LightOfTheMoon];

		public static readonly KeyValuePair<uint, CreatureKit>[] Kits = [.. new Dictionary<uint, CreatureKit>
		{
			[Bisclavret] = new(false, false, 0, [BisclavretShape]),
			[Ulfheoinn] = new(false, false, 0, [RendingStrike, Slaughter, LightOfTheMoon]) { KeepsClock = true },
			// What it does to itself and to Ulfheoinn is ConarchNight's.
			[Moonlight] = new(true, true, 0, [])
			{
				Untouchable = true,
				Aura = new CreatureCastAttack(177217, 4995500, 0f, 0, 0)
					{ Area = MoonlightReach, Damage = 83, School = DamageSchool.Generic, IntervalSeconds = MoonlightSeconds, FirstSeconds = MoonlightSeconds, Debuff = new CastDebuff([4995500], 50) }
			}
		}];
	}
}
