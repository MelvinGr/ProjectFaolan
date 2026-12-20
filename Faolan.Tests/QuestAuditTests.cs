using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Importer.Audit;
using Faolan.Importer.Cli;
using Xunit;

namespace Faolan.Tests
{
	// The shipped quest data, audited (`--report quest-audit`). A ratchet, not a goal: each logic-failure code may not
	// cover more quests than it does today, so an import or a hand edit that breaks a playable quest fails here, and a fix
	// lowers the ceiling.
	public class QuestAuditTests
	{
		// Quests per code at the last fix. Lower a number when a fix lands; never raise one to make a run pass.
		private static readonly Dictionary<string, int> Ceiling = new()
		{
			["offer-unreachable"] = 24,
			["offer-shown-while-active"] = 16,
			["partly-wired"] = 16,
			["no-live-goals"] = 10,
			["turnin-same-phase"] = 1,
			["chain-broken"] = 0,
			["loot-no-item"] = 0,
			["reach-no-spot"] = 0
		};

		[Fact]
		public async Task NoLogicFailureCodeGrows()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var findings = (await QuestAudit.Load(db)).Run();

			var counts = findings.Where(f => f.Severity == QuestFindingSeverity.Fail)
				.GroupBy(f => f.Code)
				.ToDictionary(g => g.Key, g => g.Select(f => f.QuestId).Distinct().Count());

			var grown = counts.Where(c => c.Value > Ceiling.GetValueOrDefault(c.Key))
				.Select(c => $"{c.Key}: {c.Value} quests, ceiling {Ceiling.GetValueOrDefault(c.Key)}").ToList();
			Assert.True(grown.Count == 0, string.Join("; ", grown) + " - `--report quest-audit` lists them");
		}

		[Theory]
		[InlineData("50002:20144,50001:1061,50001:17637,50001:0", new uint[] { 1061, 17637, 0 })]
		[InlineData("50002:20146,100:0", new uint[0])]
		public void OptionsOf_ReadsTheButtonsOffTheContentKey(string contentKey, uint[] options)
		{
			Assert.Equal(options, QuestAudit.OptionsOf(contentKey));
		}

		// `--report quest-conformance` matches a captured scene step to ours by its token, so the Play/Skip question and a
		// scene setup in remoteformat form compare equal to the bare token a script message carries.
		[Theory]
		[InlineData("<remoteformat token=\"playorskip(44)|cutscenetrigger(2)|RogueAriasRegionScript\" category=\"50023\" knubot=\"0\"  ></remoteformat>",
			"playorskip(44)|cutscenetrigger(2)|RogueAriasRegionScript")]
		[InlineData("GoingInside", "GoingInside")]
		public void TokenOf_ReadsTheSceneToken(string text, string token)
		{
			Assert.Equal(token, ReportCli.TokenOf(text));
		}
	}
}