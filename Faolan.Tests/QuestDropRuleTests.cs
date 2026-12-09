using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database.Tables;
using Faolan.GameServer.Combat;
using Faolan.Importer.Extractors;
using Xunit;

namespace Faolan.Tests
{
	// A kill drops the quest items its NPC type carries only for a killer who still needs them, each at the rate the
	// captures measured (LootResolver.RollQuestDrops), and the evidence counts only the kills made while the goal was
	// open (NpcKillLootExtractor.QuestDrops). The White Sands Panther Picts and their Sparkling Blue Stones (234290,
	// quest 13029 goal 4815) are the worked case.
	public class QuestDropRuleTests
	{
		private const uint Stone = 234290;
		private const uint Skin = 3532034;
		private const uint PantherHunter = 8378;
		private const uint Crocodile = 10522;

		private static readonly NpcQuestDrop HunterStone = new() { NpcTemplateId = PantherHunter, ItemTemplateId = Stone, Kills = 9, Drops = 9, MaxPerBag = 1 };

		[Fact]
		public async Task ANeededItem_DropsOnARollUnderItsMeasuredRate()
		{
			var items = await LootResolver.RollQuestDrops([HunterStone], _ => Task.FromResult(true), Rolls(0.99, 0.0));

			Assert.Equal([Stone], items);
		}

		[Fact]
		public async Task AnItemTheKillerDoesNotNeed_NeverDrops()
		{
			var items = await LootResolver.RollQuestDrops([HunterStone], _ => Task.FromResult(false), Rolls(0.0, 0.0));

			Assert.Empty(items);
		}

		[Fact]
		public async Task ARollAtOrOverTheRate_DropsNothing()
		{
			var half = new NpcQuestDrop { NpcTemplateId = Crocodile, ItemTemplateId = 3534758, Kills = 16, Drops = 8, MaxPerBag = 1 };

			Assert.Empty(await LootResolver.RollQuestDrops([half], _ => Task.FromResult(true), Rolls(0.5)));
			Assert.Single(await LootResolver.RollQuestDrops([half], _ => Task.FromResult(true), Rolls(0.49, 0.0)));
		}

		[Fact]
		public async Task AnItemCapturedTwoToABag_DropsOneOrTwoCopies_ASlotEach()
		{
			var skins = new NpcQuestDrop { NpcTemplateId = Crocodile, ItemTemplateId = Skin, Kills = 21, Drops = 20, MaxPerBag = 2 };

			Assert.Equal([Skin], await LootResolver.RollQuestDrops([skins], _ => Task.FromResult(true), Rolls(0.0, 0.49)));
			Assert.Equal([Skin, Skin], await LootResolver.RollQuestDrops([skins], _ => Task.FromResult(true), Rolls(0.0, 0.5)));
		}

		[Fact]
		public async Task OnlyTheNeededItemsOfSeveral_AreRolled()
		{
			var skins = new NpcQuestDrop { NpcTemplateId = Crocodile, ItemTemplateId = Skin, Kills = 21, Drops = 20, MaxPerBag = 2 };
			var hides = new NpcQuestDrop { NpcTemplateId = Crocodile, ItemTemplateId = 3534758, Kills = 16, Drops = 8, MaxPerBag = 1 };

			var items = await LootResolver.RollQuestDrops([skins, hides], item => Task.FromResult(item == 3534758), Rolls(0.0, 0.0));

			Assert.Equal([3534758u], items);
		}

		[Fact]
		public void TheEvidence_CountsOnlyTheKillsBetweenTheFirstAndLastDrop()
		{
			// Kills before the quest was taken and after its goal filled leave no stone; they are counted apart, so the
			// rate is 3 of 4 rather than 3 of 7.
			NpcKillLoot Kill(params uint[] items) => new(PantherHunter, "Panther Pict Hunter", items, items.Length > 0);
			var capture = new List<NpcKillLoot> { Kill(), Kill(Stone), Kill(), Kill(Stone, 99), Kill(Stone), Kill(), Kill() };

			var row = Assert.Single(NpcKillLootExtractor.QuestDrops([capture], new HashSet<uint> { Stone }));

			Assert.Equal((PantherHunter, Stone, 4, 3, 3, 1), (row.TemplateId, row.ItemTemplateId, row.Kills, row.Drops, row.Outside, row.MaxPerBag));
		}

		[Fact]
		public void TheEvidence_SumsCapturesAndKeepsTheLargestBag()
		{
			NpcKillLoot Kill(params uint[] items) => new(Crocodile, "Young Saltwater Crocodile", items, items.Length > 0);
			List<NpcKillLoot> one = [Kill(Skin), Kill(Skin, Skin)];
			List<NpcKillLoot> two = [Kill(Skin), Kill(), Kill(Skin)];

			var row = Assert.Single(NpcKillLootExtractor.QuestDrops([one, two], new HashSet<uint> { Skin }));

			Assert.Equal((5, 4, 2), (row.Kills, row.Drops, row.MaxPerBag));
		}

		private static System.Func<double> Rolls(params double[] rolls)
		{
			var queue = new Queue<double>(rolls);
			return () => queue.Dequeue();
		}
	}
}
