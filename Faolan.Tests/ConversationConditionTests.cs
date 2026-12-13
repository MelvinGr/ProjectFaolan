using System.Linq;
using Faolan.Core.Database.Tables;
using Faolan.GameServer.Dialogue;
using Xunit;

namespace Faolan.Tests
{
	// The quest-state-gated dialogue building block: both ends of the dialogue graph carry a
	// (ConditionQuestId, ConditionQuestState) gate - a ConversationEntry decides which greeting an NPC gives, a
	// ConversationEdge decides where an option leads - and the runtime takes the one whose gate matches the player's
	// quest state (unconditional = fallback). This locks the gate evaluation that picks Casilda's pre- vs
	// post-first-quest dialogue. The two shapes retail's dialogue Lua uses map exactly onto (X, Completed) and
	// (X, Active), so the gate is a plain state match rather than an interpreter.
	public class ConversationConditionTests
	{
		// Tina (2805) tends the Thirsty Dog by day (4020) and by night (4022) and greets differently on each. A root
		// captured on one map is never served on the other - the day greeting gated on "Dry Times" (13041) must not
		// answer at night - and a root that names the map replaces a map-less one under the same gate.
		[Fact]
		public void EligibleRoots_ServeARootOnItsOwnMapOnly()
		{
			var dayDryTimes = Root(1, 4020, 13041);
			var nightGreeting = Root(2, 4022, null);
			var oldUngated = Root(3, null, null);
			var oldNightQuest = Root(4, null, 11176);
			ConversationEntry[] roots = [dayDryTimes, nightGreeting, oldUngated, oldNightQuest];

			Assert.Equal([2u, 4u], ConversationService.EligibleRoots(roots, 4022).Select(r => r.Id));
			Assert.Equal([1u, 3u, 4u], ConversationService.EligibleRoots(roots, 4020).Select(r => r.Id));
			Assert.Equal(roots, ConversationService.EligibleRoots(roots, null));
		}

		// The map joins a root's derived id only when it is known, so the roots stored before maps were recorded keep
		// their ids, and a day and a night root under one gate are two rows.
		[Fact]
		public void RootId_ChangesOnlyWhenAMapIsKnown()
		{
			var plain = ConversationEntry.ComputeId(2805, ConversationTrigger.Talk, null, null, null, null);

			Assert.Equal(plain, ConversationEntry.ComputeId(2805, ConversationTrigger.Talk, null, null, null, null, null));
			Assert.NotEqual(plain, ConversationEntry.ComputeId(2805, ConversationTrigger.Talk, null, null, null, null, 4022));
			Assert.NotEqual(ConversationEntry.ComputeId(2805, ConversationTrigger.Talk, null, null, null, null, 4020),
				ConversationEntry.ComputeId(2805, ConversationTrigger.Talk, null, null, null, null, 4022));
		}

		// Tina's letter greeting is gated on The Barmaid (10287, all its goals on her) and another on Bushwhacking (10359,
		// "Slay Flesh Eaters"). A player holding both, Bushwhacking the newer, is greeted for the quest that has business
		// with Tina; with no such quest the roots pass through untouched for the latest-quest rule.
		[Fact]
		public void AimedAt_PrefersTheGateOfAQuestWithAGoalOnThisNpc()
		{
			var barmaid = Root(1, 4020, 10287);
			var bushwhacking = Root(2, 4020, 10359);
			ConversationEntry[] roots = [barmaid, bushwhacking];
			(CharacterQuest, QuestDefinition)[] active =
			[
				(new CharacterQuest { QuestId = 10287 }, new QuestDefinition { QuestId = 10287, Goals = [new QuestGoalDefinition { GoalId = 7363, TargetName = "Tina", TargetTemplateId = 2805 }] }),
				(new CharacterQuest { QuestId = 10359 }, new QuestDefinition { QuestId = 10359, Goals = [new QuestGoalDefinition { GoalId = 5504, TargetName = "Flesheater", TargetTemplateId = 9503 }] })
			];

			Assert.Equal([1u], ConversationService.AimedAt(roots, active, 2805, "Tina").Select(r => r.Id));
			Assert.Equal(roots, ConversationService.AimedAt(roots, active[1..], 2805, "Tina"));
		}

		// A finished quest that concerns the NPC counts like an active one: with The Barmaid completed and Alyssa's Red Hand
		// Guard (13041, goals on a Red Hand Sergeant) active, day Tina greets for The Barmaid, with "[DAY TO NIGHT]", not
		// with the Nadini screen a capture caught while 13041 was open.
		[Fact]
		public void AimedAt_CountsACompletedQuestThatConcernsThisNpc()
		{
			var nadini = Root(1, 4020, 13041);
			var dayToNight = new ConversationEntry { Id = 2, NpcTemplateId = 2805, NpcName = "Tina", MapId = 4020, ConditionQuestId = 10287, ConditionQuestState = QuestState.Completed };
			ConversationEntry[] roots = [nadini, dayToNight];
			(CharacterQuest, QuestDefinition)[] held =
			[
				(new CharacterQuest { QuestId = 10287, State = QuestState.Completed }, new QuestDefinition { QuestId = 10287, Goals = [new QuestGoalDefinition { GoalId = 7363, TargetName = "Tina", TargetTemplateId = 2805 }] }),
				(new CharacterQuest { QuestId = 13041 }, new QuestDefinition { QuestId = 13041, Goals = [new QuestGoalDefinition { GoalId = 4833, TargetName = "Red Hand Sergeant", TargetTemplateId = 11771 }] })
			];

			Assert.Equal([2u], ConversationService.AimedAt(roots, held, 2805, "Tina").Select(r => r.Id));
		}

		// Alyssa's greetings are gated on her own quests and on two that only happened to be active when she was captured,
		// Paranoia (11176, a goal on Arias) and The Barmaid (10287, goals on Tina). Finishing those leaves a player before
		// her chain, who still gets her default greeting; finishing one of her own (Report back to Alyssa, 13031) puts the
		// player past everything captured for her.
		[Fact]
		public void PastTheGates_CountsOnlyAQuestThatConcernsThisNpc()
		{
			ConversationEntry[] roots = [Root(1, 4020, 11176), Root(2, 4020, 10287), Root(3, 4020, 13031), Root(4, 4020, null)];
			(CharacterQuest, QuestDefinition) Done(uint quest, string target, uint template) =>
				(new CharacterQuest { QuestId = quest, State = QuestState.Completed },
				 new QuestDefinition { QuestId = quest, Goals = [new QuestGoalDefinition { GoalId = quest, TargetName = target, TargetTemplateId = template }] });

			Assert.False(ConversationService.PastTheGates(roots, [Done(11176, "Arias", 8289), Done(10287, "Tina", 2805)], 13457, "Alyssa"));
			Assert.True(ConversationService.PastTheGates(roots, [Done(11176, "Arias", 8289), Done(13031, "Alyssa", 13457)], 13457, "Alyssa"));
			Assert.True(ConversationService.PastTheGates(roots, [Done(13031, "Alyssa", 0)], 13457, "Alyssa"));
		}

		// The Barmaid (10287) asks Tina two things: take Laranga's letter (goal 400, phase 1), then tell about Nadini (goal
		// 7363, phase 2). Its quest-gated root is the letter greeting; the root authored on goal 7363 replaces it once the
		// letter is handed over, and does not apply before.
		[Fact]
		public void AtCurrentGoal_ServesTheGreetingOfTheGoalThePlayerIsOn()
		{
			var letter = Root(1, 4020, 10287);
			var nadini = Root(2, 4020, 10287);
			nadini.ConditionGoalId = 7363;
			var unrelated = Root(3, 4020, 13041);
			ConversationEntry[] roots = [letter, nadini, unrelated];
			var barmaid = new QuestDefinition
			{
				QuestId = 10287,
				Goals =
				[
					new QuestGoalDefinition { GoalId = 400, Phase = 1, Sequence = 1, RequiredCount = 1, TargetName = "Tina" },
					new QuestGoalDefinition { GoalId = 7363, Phase = 2, Sequence = 2, RequiredCount = 1, TargetName = "Tina" }
				]
			};
			(CharacterQuest, QuestDefinition)[] beforeLetter = [(new CharacterQuest { QuestId = 10287, GoalProgress = 0, GoalRequired = 1 }, barmaid)];
			(CharacterQuest, QuestDefinition)[] afterLetter = [(new CharacterQuest { QuestId = 10287, GoalProgress = 1, GoalRequired = 1 }, barmaid)];
			CharacterQuestGoal[] none = [];

			Assert.Equal([1u, 3u], ConversationService.AtCurrentGoal(roots, beforeLetter, none).Select(r => r.Id));
			Assert.Equal([2u, 3u], ConversationService.AtCurrentGoal(roots, afterLetter, none).Select(r => r.Id));

			// Told about Nadini too: no goal of the quest is current, so the plain quest gate answers again.
			CharacterQuestGoal[] told = [new CharacterQuestGoal { QuestId = 10287, GoalId = 7363, Progress = 1 }];
			Assert.Equal([1u, 3u], ConversationService.AtCurrentGoal(roots, afterLetter, told).Select(r => r.Id));

			// Without the quest, a goal-gated root never applies.
			Assert.Equal([1u, 3u], ConversationService.AtCurrentGoal(roots, [], none).Select(r => r.Id));
		}

		// The goal joins a root's derived id only when set, so every harvested root keeps its key.
		[Fact]
		public void RootId_ChangesOnlyWhenAGoalIsSet()
		{
			var quest = ConversationEntry.ComputeId(2805, ConversationTrigger.Talk, null, 10287, QuestState.Active, null, 4020);
			Assert.Equal(quest, ConversationEntry.ComputeId(2805, ConversationTrigger.Talk, null, 10287, QuestState.Active, null, 4020, null));
			Assert.NotEqual(quest, ConversationEntry.ComputeId(2805, ConversationTrigger.Talk, null, 10287, QuestState.Active, null, 4020, 7363));
		}

		private static ConversationEntry Root(uint id, uint? mapId, uint? quest)
		{
			return new ConversationEntry
			{
				Id = id,
				NpcTemplateId = 2805,
				NpcName = "Tina",
				MapId = mapId,
				ConditionQuestId = quest,
				ConditionQuestState = quest == null ? null : QuestState.Active
			};
		}

		[Fact]
		public void ActiveGate_MatchesOnlyWhileInProgress()
		{
			var gate = Gate(13479, QuestState.Active);

			Assert.True(ConversationService.QuestConditionMet(gate, [Held(13479, QuestState.Active)]));
			Assert.False(ConversationService.QuestConditionMet(gate, [Held(13479, QuestState.Completed)])); // already turned in
			Assert.False(ConversationService.QuestConditionMet(gate, [])); // not accepted
		}

		[Fact]
		public void CompletedGate_MatchesOnlyWhenCompleted()
		{
			var gate = Gate(13480, QuestState.Completed);

			Assert.True(ConversationService.QuestConditionMet(gate, [Held(13480, QuestState.Completed)]));
			Assert.False(ConversationService.QuestConditionMet(gate, [Held(13480, QuestState.Active)])); // has it, not done
			Assert.False(ConversationService.QuestConditionMet(gate, [])); // doesn't have it
		}

		[Fact]
		public void Gate_IsQuestSpecific()
		{
			var gate = Gate(13480, QuestState.Completed);

			// Completing a different quest must not satisfy this gate.
			Assert.False(ConversationService.QuestConditionMet(gate, [Held(13479, QuestState.Completed)]));
		}

		// Gates overlap by construction: the importer derives them from the quest state each variant was
		// captured in, and a player deep in a chain still holds every earlier quest of it. Casilda's escort greeting is
		// gated on 12407 Active and the two greetings after it sit on top of a 12407 that is still active, so all three
		// pass at once. The beat the player is on is the quest they accepted most recently.
		[Fact]
		public void OverlappingGates_ServeTheMostRecentlyAcceptedQuest()
		{
			var escort = Gate(12407, QuestState.Active);
			var later = Gate(12369, QuestState.Active);

			// CharacterQuest is insert-ordered, so the higher row id is the quest accepted later.
			var quests = new[] { Held(12407, QuestState.Active, id: 4), Held(12369, QuestState.Active, id: 9) };

			Assert.Same(later, ConversationService.PickByLatestQuest([escort, later], quests));
			Assert.Same(later, ConversationService.PickByLatestQuest([later, escort], quests)); // order-independent
		}

		// Once the later quest is turned in, its Active gate stops passing and the escort greeting is served again.
		[Fact]
		public void OverlappingGates_FallBackToTheEarlierBeatWhenTheLaterGateStopsPassing()
		{
			var escort = Gate(12407, QuestState.Active);
			var later = Gate(12369, QuestState.Active);
			var quests = new[] { Held(12407, QuestState.Active, id: 4), Held(12369, QuestState.Completed, id: 9) };

			Assert.Same(escort, ConversationService.PickByLatestQuest([escort, later], quests));
		}

		// No gate passes -> the caller serves the unconditional variant.
		[Fact]
		public void NoGatePasses_PicksNothing()
		{
			Assert.Null(ConversationService.PickByLatestQuest([Gate(12407, QuestState.Active)], [Held(13479, QuestState.Active)]));
		}

		private static ConversationEdge Gate(uint questId, QuestState state)
		{
			return new ConversationEdge
			{
				ConditionQuestId = questId,
				ConditionQuestState = state
			};
		}

		private static CharacterQuest Held(uint questId, QuestState state, uint id = 0)
		{
			return new CharacterQuest
			{
				Id = id,
				QuestId = questId,
				State = state
			};
		}
	}
}
