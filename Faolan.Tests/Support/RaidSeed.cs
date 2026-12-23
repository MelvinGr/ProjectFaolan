using System.Linq;
using Faolan.Core.Database;
using Xunit;

namespace Faolan.Tests.Support
{
	/// <summary>
	///     Skips a check of a raid against the shipped game data while the seed does not have that raid. It asks only
	///     whether the creature type is there: once it is, the check runs, and a wrong or missing row fails it.
	/// </summary>
	internal static class RaidSeed
	{
		public static void Require(params uint[] templateIds)
		{
			using var db = new DatabaseContext(TestDb.ReadOnly(TestPaths.FaolanDb));
			var missing = templateIds.Except(db.NpcTemplates.Where(t => templateIds.Contains(t.TemplateId)).Select(t => t.TemplateId).ToList()).ToList();
			Assert.SkipWhen(missing.Count > 0, $"faolan.sql has no creature type {string.Join(", ", missing)} yet");
		}

		/// <summary>The same for a boss's lines, which come from the client's text and not with its type.</summary>
		public static void RequireLines(uint templateId)
		{
			using var db = new DatabaseContext(TestDb.ReadOnly(TestPaths.FaolanDb));
			Assert.SkipUnless(db.StockPhrases.Any(p => p.NpcTemplateId == templateId), $"faolan.sql has no lines of creature type {templateId} yet");
		}
	}
}
