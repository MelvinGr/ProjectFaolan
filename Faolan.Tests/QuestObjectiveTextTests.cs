using Faolan.Importer.Rdb;
using Xunit;

namespace Faolan.Tests
{
	// Who an objective sentence names when the client writes the recipient behind an article. The sentence alone cannot
	// tell a name from a role, so the catalog decides: one template carrying the phrase is that NPC, several or none
	// leave the goal unwired.
	public class QuestObjectiveTextTests
	{
		private static readonly string[] Catalog = ["Shenti-Aku", "Red Hand Sergeant", "Velona", "Tortage Smuggler", "Tortage Smuggler", "City Guard Captain", "Blacksmith", "Skeggi"];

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

		// A hand-in names its recipient the same ways, plus straight after the verb, before the goods.
		[Theory]
		[InlineData("Give the Roll of Leather to the Blacksmith", "Blacksmith")]
		[InlineData("Give the Sparkling Blue Stones to the Red Hand Sergeant", "Red Hand Sergeant")]
		[InlineData("Give Skeggi the Fresh Fish", "Skeggi")]
		public void AHandInNamesItsRecipientThroughTheCatalog(string objective, string expected)
		{
			var read = QuestObjectiveText.Read(objective);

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

		// The name reader takes two Capitalised words, so a longer catalog name the sentence continues is the NPC meant;
		// a recipient that is a catalog name, or that no longer name continues, is left as read.
		[Theory]
		[InlineData("Give the Poisonous Extract to Red Hand Sergeant", "Red Hand Sergeant")]
		[InlineData("Talk to Velona", "Velona")]
		[InlineData("Give the note to Red Hand Smith", "Red Hand")]
		public void ARecipientExtendsToTheCatalogNameTheSentenceContinues(string objective, string expected)
		{
			var read = QuestObjectiveText.Read(objective);

			Assert.Equal(expected, QuestObjectiveText.ExtendToCatalogName(read.Recipient!, read.RecipientTail, Catalog));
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
