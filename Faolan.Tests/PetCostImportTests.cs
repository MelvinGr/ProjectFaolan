using System.Linq;
using Faolan.Core.Database.Tables;
using Xunit;
using static Faolan.Importer.Captures.CapturePetCostImporter;

namespace Faolan.Tests
{
	public class PetCostImportTests
	{
		private static Spell Summon(uint id, string name, string hash, uint? cost)
		{
			return new Spell { Id = id, Name = name, SummonSpawnHash = hash, SummonPointCost = cost };
		}

		private static readonly Spell[] Spells =
		[
			Summon(325649, "Demon Avenger", "8S9B", 1),
			Summon(325591, "Demon Guardian", "8S9B", 1),
			Summon(5018268, "Corrupt Soul", "8S9B", 1),
			Summon(1212125, "Undead Minion: Mutilator", "GGDI", 1),
			Summon(3821210, "Summon Horde: Mutilator", "GGDI", 1),
			Summon(3979745, "DEBUGONLY - summon max pets", "GGDI", 0),
			Summon(4081360, "Undead Champion: Slaughter Wraith", "0NJW", 6)
		];

		// One agreed cost on a summon script goes to every costed spell running it, the uncaptured ones included:
		// only the Avenger is captured, and Guardian and Corrupt Soul run the same 8S9B script.
		[Fact]
		public void Resolve_GivesAScriptsCapturedCost_ToEveryCostedSpellRunningIt()
		{
			var (changes, disagreements) = Resolve([new AssignSample("Demon Avenger", 4), new AssignSample("Demon Avenger", 4)], Spells);

			Assert.Empty(disagreements);
			Assert.Equal([(325591u, 4u), (325649u, 4u), (5018268u, 4u)], changes.Select(c => (c.SpellId, c.To)).OrderBy(c => c.Item1));
			Assert.All(changes, c => Assert.Equal(2, c.Assigns));
		}

		// A script whose assigns already match its spells changes nothing, and a free spell on a costed pet's
		// script keeps its 0: an assign does not say which spell summoned the pet.
		[Fact]
		public void Resolve_LeavesAgreeingAndFreeSpellsAlone()
		{
			var (changes, disagreements) = Resolve([new AssignSample("Mutilator", 1), new AssignSample("mutilator", 1)], Spells);

			Assert.Empty(changes);
			Assert.Empty(disagreements);
		}

		// Assigns that disagree keep the RDB value and are reported: retail assigns Slaughter Wraith at 6 and at 0.
		[Fact]
		public void Resolve_KeepsAndReportsAScriptWhoseAssignsDisagree()
		{
			var (changes, disagreements) = Resolve([new AssignSample("Slaughter Wraith", 6), new AssignSample("Slaughter Wraith", 0), new AssignSample("Slaughter Wraith", 0)], Spells);

			Assert.Empty(changes);
			var split = Assert.Single(disagreements);
			Assert.Equal("0NJW", split.SpawnHash);
			Assert.Equal(1, split.AssignsByCost[6]);
			Assert.Equal(2, split.AssignsByCost[0]);
		}
	}
}
