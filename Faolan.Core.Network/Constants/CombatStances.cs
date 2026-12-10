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
	///     Which draw/sheathe animation the player's weapons play, keyed by the main and off hand's
	///     <c>Items.SearchCategory</c>.
	/// </summary>
	/// <remarks>
	///     Measured with <c>--report weapon-stance</c>, which joins every retail draw (tail 4 -&gt; 1) and sheathe (1 -&gt; 4)
	///     on the player's own handle to the weapons equipped at that moment. Each loadout plays one action pair; the
	///     timing words are the majority value (a second, rarer timing pair appears for the 2H blunt / staff row on other
	///     characters, with the same action ids). Counts are draws / sheathes with both hands resolved:
	///     <code>
	///     2H blunt (30014), staff (30044)    48899 (47,38) / 48898 (35,53)   93 / 141
	///     2H edge  (30012)                   42040 (41,51) / 41954 (27,64)  173 / 210
	///     1H edge  (30011) + 1H off hand      42028 (58,34) / 41942 (38,52)   75 /  82
	///     1H edge  (30011), empty off hand    42027 (38,42) / 41941 (45,44)    3 /   3
	///     dagger   (30015), empty off hand    42038 (46,44) / 41949 (39,45)   13 /  15
	///     1H blunt (30013), empty off hand    42048 (47,42) / 41953 (24,69)   26 /  37
	///     </code>
	///     The 1H blunt row is unresolved by the report, because equipping an item gives it a new record id: the
	///     `Captchabarb_rogue-barbarian_create_level1-10` capture loots Poacher's Gaff (template 3237313, f11355), equips it (f11387), and every sheathe after
	///     is 41953, whose draw is 42048.
	///     A loadout no capture shows (polearm, a shield, bows, an empty hand) is absent on purpose: the ids are
	///     per weapon, so a borrowed pair would play another weapon's animation and read as working. Open work tracked in
	///     Gitea.
	/// </remarks>
	public static class CombatStances
	{
		private const uint OneHandEdge = 30011;
		private const uint TwoHandEdge = 30012;
		private const uint OneHandBlunt = 30013;
		private const uint TwoHandBlunt = 30014;
		private const uint Dagger = 30015;
		private const uint Staff = 30044;

		private static readonly CombatStancePair TwoHandBluntPair = new(new StanceTransition(48899, 47, 38), new StanceTransition(48898, 35, 53));
		private static readonly CombatStancePair TwoHandEdgePair = new(new StanceTransition(42040, 41, 51), new StanceTransition(41954, 27, 64));
		private static readonly CombatStancePair OneHandEdgeDualPair = new(new StanceTransition(42028, 58, 34), new StanceTransition(41942, 38, 52));
		private static readonly CombatStancePair OneHandEdgePair = new(new StanceTransition(42027, 38, 42), new StanceTransition(41941, 45, 44));
		private static readonly CombatStancePair OneHandBluntPair = new(new StanceTransition(42048, 47, 42), new StanceTransition(41953, 24, 69));
		private static readonly CombatStancePair DaggerPair = new(new StanceTransition(42038, 46, 44), new StanceTransition(41949, 39, 45));

		/// <summary>The pair for these weapons, or null for a loadout no capture shows.</summary>
		public static CombatStancePair? For(uint? mainHandCategory, uint? offHandCategory)
		{
			return (mainHandCategory, offHandCategory) switch
			{
				(TwoHandBlunt or Staff, _)                     => TwoHandBluntPair,
				(TwoHandEdge, _)                               => TwoHandEdgePair,
				(OneHandEdge, OneHandEdge or OneHandBlunt)     => OneHandEdgeDualPair,
				(OneHandEdge, null)                            => OneHandEdgePair,
				(OneHandBlunt, null)                           => OneHandBluntPair,
				(Dagger, null)                                 => DaggerPair,
				_                                              => null
			};
		}
	}
}
