using System.Globalization;
using System.Linq;
using System.Text;
using Faolan.Core.Database.Tables;
using Faolan.Core.Network.Codecs.Dialogue;
using Faolan.Core.Network.Codecs.Text;
using Faolan.Importer.Extractors;
using Xunit;

namespace Faolan.Tests
{
	// The rule that decides which capture of a screen survives when several captured the same one.
	//
	// It needs its own tests because the corpus barely exercises it: of 242 merge keys only 29 have more than one
	// candidate, and only two of those differ in packet count - so a regression here would sail through a full
	// import untouched. It matters more than that coverage suggests, because it is also the rule an incremental
	// import has to apply against already-stored rows: a truncated dump must never displace a screen
	// already captured in full.
	public class ConversationMergeRuleTests
	{
		private const uint TypeId = 42008;

		// Completeness decides: the capture with more response packets wins, whichever order they arrive in.
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void RicherCaptureWins_RegardlessOfOrder(bool richerFirst)
		{
			var thin = Entry("", packets: 1);
			var rich = Entry("", packets: 3);

			var merged = ConversationExtractor.Merge(richerFirst
				? [rich, thin]
				: [thin, rich]);

			Assert.Equal(3, Assert.Single(merged).Packets.Count);
		}

		// The grant is harvested from whichever capture happened to walk the accept branch. It must survive even when
		// that capture loses the completeness contest - otherwise re-importing a dump that only browsed the dialogue
		// would silently un-grant the quest.
		[Fact]
		public void GrantSurvivesEvenWhenItsCaptureLoses()
		{
			var thinWithGrant = Entry("", packets: 1, grant: 13479);
			var richWithout = Entry("", packets: 3);

			foreach (var merged in new[] { ConversationExtractor.Merge([thinWithGrant, richWithout]), ConversationExtractor.Merge([richWithout, thinWithGrant]) })
			{
				var only = Assert.Single(merged);
				Assert.Equal(3, only.Packets.Count); // the richer screen still wins
				Assert.Equal(13479u, only.GrantQuestId); // ...but carries the grant the thin one saw
			}
		}

		// Distinct answer paths are distinct screens - merging must union the option tree, not collapse it. This is
		// what makes several partial walks add up to a whole dialogue.
		[Fact]
		public void DifferentAnswerPathsAreDifferentScreens()
		{
			var merged = ConversationExtractor.Merge([Entry(""), Entry("0"), Entry("0>1")]);

			Assert.Equal(3, merged.Count);
			Assert.Equal(["", "0", "0>1"], merged.Select(e => e.AnswerPath).OrderBy(p => p.Length).ThenBy(p => p).ToArray());
		}

		// A quest-state-gated variant is a separate screen, not a competitor: Casilda's pre- and post-quest greetings
		// share (name, type, path) and must both survive, or the runtime loses the ability to serve either.
		[Fact]
		public void QuestGatedVariantsAreNotMergedTogether()
		{
			var unconditional = Entry("", packets: 3);
			var gated = Entry("", packets: 1, conditionQuest: 13480, conditionState: QuestState.Completed);

			var merged = ConversationExtractor.Merge([unconditional, gated]);

			Assert.Equal(2, merged.Count);
			Assert.Contains(merged, e => e.ConditionQuestId == null);
			Assert.Contains(merged, e => e.ConditionQuestId == 13480);
		}

		// The answer path counts answer positions, so the first answer of two different screens shares one path: the
		// replies are two screens. Ossian's 6674 out of 10964 lost its reply to another screen's first answer this way.
		[Fact]
		public void TheSamePathPickedFromDifferentScreens_AreNotMergedTogether()
		{
			var merged = ConversationExtractor.Merge([
				Entry("0", packets: 3) with { ParentContentKey = "50002:10963,50001:6672,50001:0", OptionId = 6672 },
				Entry("0", packets: 1) with { ParentContentKey = "50002:10964,50001:6674,50001:0", OptionId = 6674 }
			]);

			Assert.Equal(2, merged.Count);
		}

		// Two greetings share the path "" and one of them wins, but a pick made on the other still names it: without that
		// screen the reply has nothing to branch from. A losing greeting nothing was picked on stays merged away.
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void ALosingScreenThatAPickWasMadeOn_IsKept(bool reversed)
		{
			var winner = Screen("", 100, [1062, 1061, 0], extraPackets: 1);
			var picked = Screen("", 101, [1061, 1070, 0]);
			var unpicked = Screen("", 102, [1061, 0]);
			var reply = Screen("1", 300, [0]) with { ParentContentKey = KeyOf(picked), OptionId = 1070 };
			ConversationWalk[] all = [winner, picked, unpicked, reply];

			var merged = ConversationExtractor.Merge(reversed ? all.Reverse() : all);

			Assert.Equal(new[] { KeyOf(winner), KeyOf(picked), KeyOf(reply) }.Order(), merged.Select(KeyOf).Order());
			var graph = ConversationGraph.Fold([.. merged.Select(w => new ConversationGraph.Harvested(w, ConversationGraph.Columnize(w.Packets).Packets))]);
			var edge = Assert.Single(graph.Edges);
			Assert.Equal(1070u, edge.OptionId);
			Assert.Equal(KeyOf(picked), graph.Nodes.Single(n => n.Id == edge.FromNodeId).ContentKey);
		}

		// Two NPCs saying the same thing at the same path are still two screens.
		[Fact]
		public void DifferentNpcsAreNotMergedTogether()
		{
			var merged = ConversationExtractor.Merge([Entry("", npcName: "Casilda"), Entry("", npcName: "Kalanthes")]);

			Assert.Equal(2, merged.Count);
		}

		// Two NPCs that share a display name but are different templates are different NPCs, and their walks must
		// not union into one screen. This is the case the name key could not express - "Halen van Dummy" is the internal
		// name of 27 templates in the shipped data - and it merged silently, before the fold ever saw them.
		[Fact]
		public void SameNameDifferentTemplate_AreNotMergedTogether()
		{
			var merged = ConversationExtractor.Merge([
				Entry("", npcName: "Halen van Dummy", npcTemplate: 12236),
				Entry("", npcName: "Halen van Dummy", npcTemplate: 12237)
			]);

			Assert.Equal(2, merged.Count);
		}

		// A walk whose packets are a real screen: one NPC line, then the answer list. Extra packets only make it richer.
		private static ConversationWalk Screen(string answerPath, uint line, uint[] options, int extraPackets = 0)
		{
			return Entry(answerPath) with
			{
				NpcTemplateId = 19246,
				Packets =
				[
					Frame(new KnubotAppendTextIIR(1, 2, 0, 1, Xml(50002, line), 0)),
					Frame(new KnubotAnswerListIIR(1, 2, 0, [.. options.Select(o => Xml(50001, o))])),
					.. Enumerable.Repeat(new byte[] { 1 }, extraPackets)
				]
			};
		}

		private static string KeyOf(ConversationWalk walk)
		{
			return ConversationGraph.ContentKeyOf(ConversationGraph.Columnize(walk.Packets));
		}

		private static byte[] Xml(uint category, uint id)
		{
			return Encoding.UTF8.GetBytes(RemoteFormatScreenCodec.Build(new RemoteFormatScreen(id.ToString(CultureInfo.InvariantCulture),
				category.ToString(CultureInfo.InvariantCulture), "djaj!xgdVQpMtKta6Csp", "0", null, [])));
		}

		private static byte[] Frame(KnubotIIR value)
		{
			return [.. new byte[16], .. KnubotCodec.Build(value)]; // [len4][crc4][headerLen4=0][recordLen4][record]
		}

		private static ConversationWalk Entry(string answerPath, int packets = 1, uint grant = 0, uint? conditionQuest = null, QuestState? conditionState = null, string npcName = "Casilda",
			uint? npcTemplate = null)
		{
			return new ConversationWalk(TypeId, answerPath, 0x4DEE9, [.. Enumerable.Range(0, packets).Select(i => new[] { (byte)i })], npcName, npcTemplate,
				ConditionQuestId: conditionQuest, ConditionQuestState: conditionState, GrantQuestId: grant);
		}
	}
}
