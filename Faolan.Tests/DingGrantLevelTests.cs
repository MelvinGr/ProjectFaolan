using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Enums;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Faolan.Tests
{
	// What retail grants in the burst right after a NewLevelIIR, against the levels the shipped data gates on. A ding
	// burst is the exact unlock level, which a character merely holding the grant cannot state.
	//   - Barbarian 1-10 and Priest of Mitra 1-5: Rest (0x2052) at the level-2 ding, Path of Asura at the level-4 ding.
	//     Neither create burst carries Rest, and the Priest's level-5 relog holds neither Hide nor Search.
	//   - Barbarian 1-10: the Tortage starter combos on the combo book at the level-2 and level-4 dings. The Priest's
	//     dings carry no combo book.
	//   - Barbarian 1-10 and Priest of Mitra 1-5: the race's dance (Cimmerian, Aquilonian) at the level-5 ding, granted
	//     per race by StartingData.RaceDance rather than per class.
	public class DingGrantLevelTests
	{
		private const uint Rest = 269272;
		private const uint PathOfAsura = 202480;

		[Theory]
		[InlineData(Rest, 2)]
		[InlineData(PathOfAsura, 4)]
		public async Task EveryClass_EarnsTheUniversalDingAbility_AtItsCapturedLevel(uint ability, byte level)
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));

			var rows = await db.ClassAbilities.Where(ca => ca.AbilityId == ability).ToListAsync(TestContext.Current.CancellationToken);

			Assert.Equal(12, rows.Count);
			Assert.All(rows, r => Assert.Equal(level, r.Level));
		}

		[Theory]
		[InlineData(3536574u, 2)] // Slave_1_AOE_Polearm_Sweep_2
		[InlineData(137414u, 2)] // Oar_Special
		[InlineData(3536865u, 2)] // Slave_1_AOE_2hb_Sweep_2
		[InlineData(3536565u, 2)] // Slave_1_AOE_1he_Sweep_2
		[InlineData(3537182u, 4)] // Slave_2_knockback_1he_Slam_4
		[InlineData(3537175u, 4)] // Slave_2_knockback_Polearm_Slam_4
		[InlineData(3537181u, 4)] // Slave_2_knockback_2hb_Slam_4
		[InlineData(137877u, 4)] // 1h_Blunt/Oar_Special_Fancymove
		public async Task ABarbarian_GetsTheTortageStarterCombos_AtItsCapturedDing(uint combo, byte level)
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));

			var row = await db.ClassCombos.SingleAsync(cc => cc.Class == ConanClass.Barbarian && cc.ComboId == combo, TestContext.Current.CancellationToken);

			Assert.Equal(level, row.Level);
		}

		// Abilities a ding burst shows the class receiving, at the level the client's featclass schedule states. The rows
		// come from that schedule (RdbFeatImporter.DeriveClassAbilityLevels), not from the level of the first captured
		// holder - which put Hide and Search at 23 for ten classes (a level-23 Assassin) and the pet commands at 80.
		//   - Hide at the level-5 ding: Barbarian 1-10, Ranger 1-5.
		//   - Search at the level-10 ding: Barbarian 1-10, Bear Shaman 5-10.
		//   - The five pet commands at the Necromancer's level-5 ding.
		[Theory]
		[InlineData(ConanClass.Barbarian, 146587u, 5)] // Hide
		[InlineData(ConanClass.Ranger, 146587u, 5)]
		[InlineData(ConanClass.Barbarian, 143944u, 10)] // Search
		[InlineData(ConanClass.BearShaman, 143944u, 10)]
		[InlineData(ConanClass.Necromancer, 3748466u, 5)] // Pet Attack
		[InlineData(ConanClass.Necromancer, 3748467u, 5)] // Pet Defend
		[InlineData(ConanClass.Necromancer, 3748468u, 5)] // Pet Follow
		[InlineData(ConanClass.Necromancer, 3748469u, 5)] // Pet Assist
		[InlineData(ConanClass.Necromancer, 3748470u, 5)] // Pet Dismiss
		public async Task AClass_EarnsAnAbility_AtTheDingThatGrantsIt(ConanClass @class, uint ability, byte level)
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));

			var row = await db.ClassAbilities.SingleAsync(ca => ca.Class == @class && ca.AbilityId == ability, TestContext.Current.CancellationToken);

			Assert.Equal(level, row.Level);
		}

		// No ability may unlock above the level a captured character of the class already holds it at. The level-23
		// Assassin and the level-14 Necromancer hold Hide and Search; the level-24 Herald holds Hellstep.
		[Theory]
		[InlineData(ConanClass.Assassin, 146587u, 23)] // Hide
		[InlineData(ConanClass.Assassin, 143944u, 23)] // Search
		[InlineData(ConanClass.Assassin, 4349341u, 23)] // Miasma: Face Stab
		[InlineData(ConanClass.Necromancer, 146587u, 14)]
		[InlineData(ConanClass.Necromancer, 143944u, 14)]
		[InlineData(ConanClass.HeraldOfXotli, 3489456u, 24)] // Hellstep
		public async Task NoAbility_UnlocksAboveALevelItIsCapturedHeldAt(ConanClass @class, uint ability, byte heldAt)
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));

			var row = await db.ClassAbilities.SingleAsync(ca => ca.Class == @class && ca.AbilityId == ability, TestContext.Current.CancellationToken);

			Assert.InRange(row.Level, (byte)1, heldAt);
		}

		// The Tortage starter combos at the level-2 and level-4 dings of every class whose ding the corpus shows them on
		// (Guardian, Conqueror and Assassin reach 2 on camera; Dark Templar and Herald of Xotli reach 4), beside the
		// Barbarian and Ranger above.
		[Theory]
		[InlineData(ConanClass.Guardian, 137414u, 2)] // Oar_Special
		[InlineData(ConanClass.Conqueror, 137414u, 2)]
		[InlineData(ConanClass.Assassin, 137414u, 2)]
		[InlineData(ConanClass.Assassin, 3536565u, 2)] // Slave_1_AOE_1he_Sweep_2
		[InlineData(ConanClass.DarkTemplar, 3537175u, 4)] // Slave_2_knockback_Polearm_Slam_4
		[InlineData(ConanClass.HeraldOfXotli, 3537182u, 4)] // Slave_2_knockback_1he_Slam_4
		public async Task EveryCapturedClass_GetsTheTortageStarterCombos_AtTheirCapturedDing(ConanClass @class, uint combo, byte level)
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));

			var row = await db.ClassCombos.SingleAsync(cc => cc.Class == @class && cc.ComboId == combo, TestContext.Current.CancellationToken);

			Assert.Equal(level, row.Level);
		}

		// The barbarian 10-13 capture's level-13 ding puts Whirlwind I on the combo book and not the Reaver's Savage Rage I,
		// which the client names `_UNUSED`, as it does every rank of that line.
		[Fact]
		public async Task NoClass_OwnsAnUnusedCombo()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));

			var unused = await db.ClassCombos.Where(cc => cc.Combo.Name.EndsWith("_UNUSED")).Select(cc => cc.Combo.Name)
				.ToListAsync(TestContext.Current.CancellationToken);

			Assert.Empty(unused);
		}

		// A dance is the race's, never the class's: a class row would teach a Stygian necromancer the Aquilonian dance.
		[Fact]
		public async Task NoClass_OwnsARaceDance()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));

			var dances = await db.ClassSpells.Join(db.Spells, cs => cs.SpellId, s => s.Id, (cs, s) => s.Name)
				.Where(n => n.StartsWith("Dance:"))
				.ToListAsync(TestContext.Current.CancellationToken);

			Assert.Empty(dances);
		}
	}
}
