using Faolan.Importer.Rdb;
using Xunit;

namespace Faolan.Tests
{
	// Who an objective sentence names when the client writes the recipient behind an article. The sentence alone cannot
	// tell a name from a role, so the catalog decides: one template carrying the phrase is that NPC, several or none
	// leave the goal unwired.
	public class QuestObjectiveTextTests
	{
		private static readonly string[] Catalog = ["Shenti-Aku", "Red Hand Sergeant", "Velona", "Tortage Smuggler", "Tortage Smuggler", "City Guard Captain"];

		[Theory]
		[InlineData("Talk to the slavemaster Shenti-Aku", "Shenti-Aku")]
		[InlineData("Talk to the Red Hand Sergeant", "Red Hand Sergeant")]
		[InlineData("Speak to the Velona at the Trading Post", "Velona")]
		public void AnArticleLedNameHeldByOneTemplateIsTheRecipient(string objective, string expected)
		{
			var read = QuestObjectiveText.Read(objective);

			Assert.True(read.IsTalkShape);
			Assert.Null(read.Recipient);
			Assert.Equal(expected, QuestObjectiveText.UniqueCatalogName(read.DescribedRecipient, QuestObjectiveText.UniqueCatalogNames(Catalog)));
		}

		// A lowercase role names nobody; a role several templates carry would complete on any of them.
		[Theory]
		[InlineData("Talk to the city guard")]
		[InlineData("Talk to the Tortage Smuggler")]
		[InlineData("Talk to the Cartographer")]
		public void ARoleIsNotARecipient(string objective)
		{
			var read = QuestObjectiveText.Read(objective);

			Assert.Null(QuestObjectiveText.UniqueCatalogName(read.DescribedRecipient, QuestObjectiveText.UniqueCatalogNames(Catalog)));
		}

		// A sentence that names its recipient directly keeps that reading and offers no described one.
		[Fact]
		public void ANamedRecipientIsReadAsBefore()
		{
			var read = QuestObjectiveText.Read("Speak with Kern Wolfeye");

			Assert.Equal("Kern Wolfeye", read.Recipient);
			Assert.Null(read.DescribedRecipient);
		}
	}
}
