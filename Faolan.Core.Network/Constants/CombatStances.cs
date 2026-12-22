using Faolan.Core.Enums;

namespace Faolan.Core.Network.Constants
{
	/// <summary>
	///     One direction of the player's combat-stance <c>Transition</c>: the animation action and the two timing words
	///     retail sends with it (<c>CommandMessage.recharge_time</c> / <c>activation_time</c>).
	/// </summary>
	public readonly record struct StanceTransition(uint Action, uint Recharge, uint Activation);

	/// <summary>The draw and the sheathe one weapon loadout plays.</summary>
	public readonly record struct CombatStancePair(StanceTransition Draw, StanceTransition Sheathe);

	/// <summary>
	///     Which draw/sheathe animation the player's weapons play: the action ids by the main and off hand's
	///     <c>Items.SearchCategory</c>, the timing words by the character's sex.
	/// </summary>
	/// <remarks>
	///     Measured with <c>--report weapon-stance</c>, which joins every retail draw (tail 4 -&gt; 1) and sheathe (1 -&gt; 4)
	///     on the player's own handle to the weapon templates held at that moment, following every equip and unequip of the
	///     session. Over the corpus the action ids hold per loadout across every template that plays them, and the timing
	///     words hold per action and sex across every character: 19 characters, no exception, race and template
	///     irrelevant. Saddur's Scimitar plays (51, 43) / (21, 67) on a female character and (38, 42) / (45, 44) on a male
	///     one; the Broken Oar and the Alley Crusher play the same pair on the same character. Timings are
	///     (recharge, activation); the counts are draws / sheathes and the characters behind them:
	///     <code>
	///     loadout                            draw / sheathe   male                         female
	///     2H blunt (30014), staff (30044)    48899 / 48898    (56,40) / (33,53)  71/84, 8  (47,38) / (35,53) 110/144, 3
	///     2H edge  (30012)                   42040 / 41954    - / (35,52)         0/1, 1   (41,51) / (27,64) 181/221, 1
	///     1H edge  (30011) + 1H off hand      42028 / 41942    -                            (58,34) / (38,52) 102/107, 1
	///     1H edge  (30011), empty or focus    42027 / 41941    (38,42) / (45,44)    6/9, 1  (51,43) / (21,67)   30/50, 2
	///     dagger   (30015), empty or focus    42038 / 41949    (54,36) / (35,50)  85/105, 2  (46,44) / (39,45)   82/91, 7
	///     1H blunt (30013), empty off hand    42048 / 41953    -                            (47,42) / (24,69)   13/23, 2
	///     both hands empty                   42047 / 41952    (3,42) / (19,58)    12/15, 2  -
	///     dagger + dagger (30015)            49738 / 49737    (45,46) / (43,45)  47/115, 2  -
	///     1H blunt (30013) + shield (30005)  134509 / 134510  -                            (39,52) / (43,46)     1/1, 1
	///     </code>
	///     A focus is an off-hand tome, totem or seal (30009); a male 1H edge was only captured with an empty off hand. The 1H off
	///     hand is a 1H edge or a 1H blunt. A 2H weapon plays its pair whatever the off-hand slot holds.
	///     About 4% of every action's records carry (100, 100) instead, on both sexes, with no trigger found; they are not
	///     reproduced.
	///     A loadout or sex no capture shows has no pair - the dashes above, a polearm, a bow, a 1H edge with a shield (only its sheathe, 134510) - and nothing is
	///     sent, because a borrowed pair would play another body's or weapon's animation and read as working. Open work
	///     tracked in #88.
	/// </remarks>
	public static class CombatStances
	{
		private const uint OneHandEdge = 30011;
		private const uint TwoHandEdge = 30012;
		private const uint OneHandBlunt = 30013;
		private const uint TwoHandBlunt = 30014;
		private const uint Dagger = 30015;
		private const uint Staff = 30044;
		private const uint Shield = 30005;
		private const uint Focus = 30009;

		private static readonly CombatStancePair TwoHandBluntMale = new(new StanceTransition(48899, 56, 40), new StanceTransition(48898, 33, 53));
		private static readonly CombatStancePair TwoHandBluntFemale = new(new StanceTransition(48899, 47, 38), new StanceTransition(48898, 35, 53));
		private static readonly CombatStancePair TwoHandEdgeFemale = new(new StanceTransition(42040, 41, 51), new StanceTransition(41954, 27, 64));
		private static readonly CombatStancePair OneHandEdgeDualFemale = new(new StanceTransition(42028, 58, 34), new StanceTransition(41942, 38, 52));
		private static readonly CombatStancePair OneHandEdgeMale = new(new StanceTransition(42027, 38, 42), new StanceTransition(41941, 45, 44));
		private static readonly CombatStancePair OneHandEdgeFemale = new(new StanceTransition(42027, 51, 43), new StanceTransition(41941, 21, 67));
		private static readonly CombatStancePair DaggerMale = new(new StanceTransition(42038, 54, 36), new StanceTransition(41949, 35, 50));
		private static readonly CombatStancePair DaggerDualMale = new(new StanceTransition(49738, 45, 46), new StanceTransition(49737, 43, 45));
		private static readonly CombatStancePair DaggerFemale = new(new StanceTransition(42038, 46, 44), new StanceTransition(41949, 39, 45));
		private static readonly CombatStancePair OneHandBluntFemale = new(new StanceTransition(42048, 47, 42), new StanceTransition(41953, 24, 69));
		private static readonly CombatStancePair OneHandBluntShieldFemale = new(new StanceTransition(134509, 39, 52), new StanceTransition(134510, 43, 46));
		private static readonly CombatStancePair UnarmedMale = new(new StanceTransition(42047, 3, 42), new StanceTransition(41952, 19, 58));

		/// <summary>The pair for these weapons on a character of this sex, or null for a combination no capture shows.</summary>
		public static CombatStancePair? For(uint? mainHandCategory, uint? offHandCategory, Sex sex)
		{
			return (mainHandCategory, offHandCategory, sex) switch
			{
				(TwoHandBlunt or Staff, _, Sex.Male)                         => TwoHandBluntMale,
				(TwoHandBlunt or Staff, _, Sex.Female)                       => TwoHandBluntFemale,
				(TwoHandEdge, _, Sex.Female)                                 => TwoHandEdgeFemale,
				(OneHandEdge, OneHandEdge or OneHandBlunt, Sex.Female)       => OneHandEdgeDualFemale,
				(OneHandEdge, null, Sex.Male)                                => OneHandEdgeMale,
				(OneHandEdge, null or Focus, Sex.Female)                     => OneHandEdgeFemale,
				(OneHandBlunt, null, Sex.Female)                             => OneHandBluntFemale,
				(OneHandBlunt, Shield, Sex.Female)                           => OneHandBluntShieldFemale,
				(Dagger, null or Focus, Sex.Male)                            => DaggerMale,
				(Dagger, null or Focus, Sex.Female)                          => DaggerFemale,
				(Dagger, Dagger, Sex.Male)                                   => DaggerDualMale,
				(null, null, Sex.Male)                                       => UnarmedMale,
				_                                                            => null
			};
		}
	}
}
