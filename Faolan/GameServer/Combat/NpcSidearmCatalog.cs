using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;

namespace Faolan.GameServer.Combat
{
	/// <summary>
	///     Which weapon each archer type was captured drawing at melee range, and which types keep shooting there.
	/// </summary>
	/// <remarks>
	///     A spawn body states only the bow, so a sidearm is known only from the record that drew it. It is read off the
	///     draws of every bow carrier in the captures (<c>--report npc-weapon-swap</c> prints this table).
	///     [V2: 20,779 bow-carrier spawns over 324 captures]
	/// </remarks>
	public static class NpcSidearmCatalog
	{
		// Types captured shooting targets inside melee reach and never once striking one: 364 close shots.
		// In order: Bannerman, Hell Walker Stinger, Hell Walker Raider (two types), Skeletal Archer.
		private static readonly FrozenSet<uint> PointBlank = new uint[] { 18431, 10217, 21289, 21294, 22393 }.ToFrozenSet();

		// Item templates of the main and off hand (0 = none), and how many creatures were captured with the pair.
		private static readonly FrozenDictionary<uint, (uint Main, uint Off, int Seen)[]> Loadouts = new Dictionary<uint, (uint Main, uint Off, int Seen)[]>
		{
			[8378] = [(195372, 0, 83)], // Panther Pict Hunter
			[8499] = [(3144470, 3178843, 1), (3224138, 3178911, 1)], // Red Hand Guard
			[9053] = [(195333, 0, 4), (195399, 0, 3), (3141909, 0, 2), (3141893, 0, 1)], // Vanir Prowler
			[9060] = [(195333, 0, 3), (195399, 0, 2), (3141903, 0, 1)], // Vanir Master Scout
			[9076] = [(195399, 0, 5), (3141893, 0, 3), (3141909, 0, 3), (3141903, 0, 2), (195333, 0, 1)], // Vanir Lookout
			[9077] = [(195333, 0, 3), (3141903, 0, 1), (3141893, 0, 1)], // Vanir Skirmisher
			[9138] = [(195399, 0, 2), (195333, 0, 1)], // Vanir Looter
			[9465] = [(3141909, 3141909, 1), (3141909, 3141903, 1), (195333, 3141903, 1), (195399, 195333, 1)], // Vanir Bowman
			[9466] = [(3144464, 0, 2), (1168371, 0, 1)], // Vanir Warder
			[9472] = [(195398, 0, 1)], // Clan Moragh Archer
			[9627] = [(125141, 0, 2)], // Pict Bat Shrieker
			[9632] = [(3144296, 0, 17), (3144299, 0, 14), (195356, 0, 9), (195405, 0, 8), (195372, 0, 7), (3144303, 0, 6)], // Bat Pict Hunter
			[9842] = [(117156, 0, 1)], // Red Ruin Chief Assistant
			[9923] = [(117156, 0, 4)], // Hep Kab Chief Assistant
			[9924] = [(117156, 0, 2)], // Hep Kab Chief
			[10228] = [(195465, 195452, 1)], // Hell Walker Raider
			[10241] = [(117157, 0, 1)], // River Raider Rogue
			[10245] = [(195460, 0, 6)], // Hell Walker Disciple
			[10247] = [(195468, 0, 13)], // Hell Walker Scourge
			[10250] = [(195465, 195452, 2)], // Hell Walker Raider
			[11006] = [(195465, 0, 1), (117156, 0, 1)], // Death Master Predator
			[11017] = [(195456, 0, 1)], // Crimson Headhunter
			[11684] = [(117156, 0, 1)], // Mountain Brigand Rogue
			[11687] = [(117156, 0, 2)], // Razor Ravine Rogue
			[11717] = [(117156, 0, 2)], // Oasis Bandit Rogue
			[12068] = [(151629, 154328, 1), (3141890, 154328, 1), (3141890, 151629, 1), (154322, 195346, 1)], // Crimson Underling
			[12116] = [(117156, 0, 1)], // Mountain Brigand Chief
			[12117] = [(117156, 0, 1)], // Razor Ravine Chief
			[12118] = [(117156, 0, 2)], // Black Pass Chief
			[12119] = [(117156, 0, 1)], // Exiled Bandit Chief
			[12405] = [(141873, 0, 4), (114572, 0, 1), (3144467, 0, 1), (3224138, 0, 1), (3144461, 0, 1), (3144485, 0, 1), (3144470, 0, 1), (3144482, 0, 1), (151520, 0, 1), (782440, 0, 1)], // Tortage Pirate
			[12437] = [(195325, 0, 2), (3141893, 0, 1), (3141909, 0, 1)], // Darkhand Assassin
			[12469] = [(117156, 0, 3)], // Pyramid Guard
			[12764] = [(195463, 0, 7)], // Hell Walker Disciple
			[13325] = [(151627, 151627, 2)], // Nemedian Assassin
			[14047] = [(3141893, 0, 3), (151627, 0, 1), (195325, 0, 1), (3141887, 0, 1), (3141906, 0, 1)], // Darkhand Footpad
			[14239] = [(195405, 0, 5), (3144303, 0, 3), (195372, 0, 3), (3144299, 0, 1)], // Panther Pict Scout
			[14241] = [(195372, 0, 6)], // Panther Pict Hunter
			[14320] = [(151520, 0, 1)], // Nemedian Sagittarius
			[14347] = [(3144455, 0, 1), (3144464, 0, 1)], // Nemedian Defender
			[15546] = [(3144488, 141870, 1), (3144488, 3178844, 1)], // Thunder River Infantry
			[15781] = [(211387, 151627, 2), (3141887, 195325, 1), (3141909, 3141909, 1), (211387, 3141909, 1)], // Bribed Archer
			[17431] = [(3144488, 0, 1)], // Hyrkanian Archer
			[18392] = [(4376548, 4376546, 2), (4229930, 0, 2), (4376485, 0, 1), (4376111, 0, 1), (4376546, 4376548, 1), (4376702, 0, 1), (4487292, 4376699, 1), (4487295, 4487292, 1)], // Corrupted Archer
			[18423] = [(4376102, 0, 3)], // General Sheng
			[18426] = [(4229924, 0, 230)], // Pikeman
			[18434] = [(3144476, 4376696, 79)], // Sergeant
			[18435] = [(4229924, 0, 151)], // Instructor
			[21290] = [(195460, 0, 3)], // Hell Walker Disciple
			[21295] = [(195463, 0, 7)], // Hell Walker Disciple
			[21344] = [(3141887, 211387, 1)], // Bribed Archer
			[21435] = [(3954896, 3954896, 2)], // Desert Raider
			[21537] = [(195455, 195455, 18)], // Hell Walker Saboteur
			[21897] = [(3926854, 3926854, 13)], // Bloodthirsty Disciple of Set
			[21902] = [(3927794, 0, 7), (3927794, 3927785, 1)], // High Priest Thut-Shotan
			[21920] = [(3926854, 3926854, 3)], // Bloodthirsty Disciple of Set
		}.ToFrozenDictionary();

		// The weapon class of sidearms the item table holds without a name or a class, from their client records.
		private static readonly FrozenDictionary<uint, uint> Classes = new Dictionary<uint, uint>
		{
			[125141] = NpcWeapon.TwoHandEdge,
			[195452] = NpcWeapon.Shield,
			[195455] = NpcWeapon.Dagger,
			[195463] = NpcWeapon.TwoHandBlunt,
			[3926854] = NpcWeapon.Dagger,
			[3927785] = NpcWeapon.Shield,
			[3954896] = NpcWeapon.Dagger,
			[4229924] = NpcWeapon.Polearm,
			[4229930] = NpcWeapon.OneHandBlunt,
			[4376111] = NpcWeapon.Dagger,
			[4376485] = NpcWeapon.OneHandBlunt,
			[4487295] = NpcWeapon.OneHandEdge
		}.ToFrozenDictionary();

		/// <summary>The weapon class of a sidearm whose item row states none, or 0.</summary>
		public static uint ClassOf(uint itemTemplate)
		{
			return Classes.GetValueOrDefault(itemTemplate);
		}

		/// <summary>Every item a sidearm is made of.</summary>
		public static IReadOnlyList<uint> AllItems { get; } = Loadouts.Values.SelectMany(l => l).SelectMany(l => new[] { l.Main, l.Off }).Where(id => id != 0).Distinct().ToArray();

		/// <summary>Whether this archer type shoots at any distance.</summary>
		public static bool NeverSwaps(uint npcTemplateId)
		{
			return PointBlank.Contains(npcTemplateId);
		}

		/// <summary>
		///     The sidearms captured on this type. Empty for one never captured drawing any, which puts its bow away and
		///     punches, as Bat Pict Archer and eight more types do.
		/// </summary>
		public static IReadOnlyList<(uint Main, uint Off, int Seen)> LoadoutsOf(uint npcTemplateId)
		{
			return Loadouts.TryGetValue(npcTemplateId, out var loadouts) ? loadouts : [];
		}
	}
}
