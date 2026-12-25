using System.Collections.Generic;
using System.Linq;
using Faolan.Core.Database.Tables;
using Faolan.GameServer.Dialogue;
using Xunit;

namespace Faolan.Tests
{
	// Sassan's dialogue, as captured: his greeting offers his quest (14510) and "tell me about yourself" (14517), whose
	// screen offers 14510 again. 14510 leads through two screens to the grant of Sassan's Hut (14014). Once the quest is
	// held, the offer goes and "tell me about" stays - the shape a capture shows after the quest is done.
	public class ConversationSpentOfferTests
	{
		// The greeting's line is swapped for one drawn from all its greetings' lines; the menu stays.
		[Fact]
		public void ARotatingGreeting_DrawsItsLineFromEveryGreeting()
		{
			static ConversationNode Greeting(uint id, uint line) => new ConversationNode
			{
				Id = id,
				Packets =
				[
					new ConversationPacket { Sequence = 1, Screens = [new ConversationScreen { Sequence = 0, Category = 50001, ScreenId = 99 }] },
					new ConversationPacket { Sequence = 2, Screens = [new ConversationScreen { Sequence = 0, Category = 50002, ScreenId = line }] }
				]
			};

			ConversationNode[] greetings = [Greeting(1, 2674), Greeting(2, 20141), Greeting(3, 20144)];
			var seen = new HashSet<uint>();
			var rng = new System.Random(7);
			for (var i = 0; i < 60; i++)
			{
				var opening = Greeting(1, 2674);
				ConversationService.RotateGreetingLine(opening, greetings, rng);
				var screens = opening.Packets.SelectMany(p => p.Screens).ToArray();
				Assert.Equal(99u, screens.Single(s => s.Category == 50001).ScreenId);
				seen.Add(screens.Single(s => s.Category == 50002).ScreenId);
			}

			Assert.Equal([2674u, 20141u, 20144u], seen.Order().ToArray());
		}

		// Laranga, once The Pict Threat (12938) is taken: the greeting stored for that state carries only the withdrawn
		// Nadini option and Goodbye, and retail still offers the rest (a level 1-10 barbarian capture, frame 47621). The
		// greeting captured under Paranoia (11176) is the fullest; its offers start chains, so it is served and trimmed.
		[Fact]
		public void AGreetingOfOnlyBlockedOptions_IsWidenedToTheFullestMenu()
		{
			const uint Laranga = 956, Bushwhacking = 10359, Stalkers = 12938, BrutalPirates = 14013;
			var pictGreeting = new ConversationEntry { NodeId = 1, ConditionQuestId = Stalkers, ConditionQuestState = QuestState.Active,
				Node = new ConversationNode { Id = 1, ContentKey = "50002:20141,50001:1061,50001:0" } };
			var paranoiaGreeting = new ConversationEntry { NodeId = 2, ConditionQuestId = 11176, ConditionQuestState = QuestState.Active,
				Node = new ConversationNode { Id = 2, ContentKey = "50002:20143,50001:17637,50001:10137,50001:14659,50001:0" } };
			var edges = new Dictionary<uint, ConversationEdge[]>
			{
				[2] =
				[
					new ConversationEdge { FromNodeId = 2, OptionId = 17637, ToNodeId = 3, GrantQuestId = Bushwhacking },
					new ConversationEdge { FromNodeId = 2, OptionId = 10137, ToNodeId = 4, GrantQuestId = Stalkers }
				],
				// "The Unwritten Law" was never clicked on the Paranoia greeting; its branch is the one off another screen.
				[6] = [new ConversationEdge { FromNodeId = 6, OptionId = 14659, ToNodeId = 5, GrantQuestId = BrutalPirates }]
			};
			// Brutal Pirates has no recorded chain (ChainHeadQuestId 0), as in the seed.
			var defs = new[] { Bushwhacking, Stalkers, BrutalPirates, 11176u }.ToDictionary(q => q,
				q => new QuestDefinition { QuestId = q, ChainHeadQuestId = q == BrutalPirates ? 0 : q });
			ConversationEntry[] eligible = [pictGreeting, paranoiaGreeting];

			Assert.Same(pictGreeting, ConversationService.FullestMenu(pictGreeting, eligible, edges, defs, new HashSet<uint>(), Laranga, "Laranga"));
			Assert.Same(paranoiaGreeting, ConversationService.FullestMenu(pictGreeting, eligible, edges, defs, new HashSet<uint> { 1061 }, Laranga, "Laranga"));
		}

		// A quest with no recorded chain that another quest names as its successor is a step, not a start: night Tina's
		// "Arias never made it to the harbor." leads on to Spirited Away (11177, no chain recorded), which follows Paranoia
		// (11176), and a widened menu must not hand it to a player still sneaking after Arias.
		[Fact]
		public void AFollowUpWithNoRecordedChain_IsNotAddedToAWidenedMenu()
		{
			const uint Tina = 2805, Paranoia = 11176, SpiritedAway = 11177;
			var paranoiaGreeting = new ConversationEntry { NodeId = 1, ConditionQuestId = Paranoia, ConditionQuestState = QuestState.Active,
				Node = new ConversationNode { Id = 1, ContentKey = "50002:1712,50001:18427,50001:2038,50001:0" } };
			var later = new ConversationEntry { NodeId = 2, ConditionQuestId = 10359, ConditionQuestState = QuestState.Active,
				Node = new ConversationNode { Id = 2, ContentKey = "50002:1712,50001:3124,50001:18427,50001:2038,50001:0" } };
			var edges = new Dictionary<uint, ConversationEdge[]> { [2] = [new ConversationEdge { FromNodeId = 2, OptionId = 3124, ToNodeId = 3, GrantQuestId = SpiritedAway }] };
			var defs = new[] { Paranoia, SpiritedAway, 10359u }.ToDictionary(q => q, q => new QuestDefinition { QuestId = q, ChainHeadQuestId = q == SpiritedAway ? 0 : q });
			ConversationEntry[] eligible = [paranoiaGreeting, later];

			Assert.Same(later, ConversationService.FullestMenu(paranoiaGreeting, eligible, edges, defs, new HashSet<uint>(), Tina, "Tina"));
			Assert.Same(paranoiaGreeting, ConversationService.FullestMenu(paranoiaGreeting, eligible, edges, defs, new HashSet<uint>(), Tina, "Tina", new HashSet<uint> { SpiritedAway }));
		}

		// Idogbe's "Hurt by the blockade, friend?" waits on Traces of the Past (10607) having been taken.
		[Fact]
		public void AnOptionWithARequirement_IsBlockedUntilItsQuestIsTaken()
		{
			ConversationOptionRequirement[] blockade = [new ConversationOptionRequirement { NpcTemplateId = 14499, OptionId = 19655, QuestId = 10607 }];
			uint[] offered = [19655, 19671, 0];

			Assert.Equal([19655u], ConversationService.BlockedOptions(offered, [], blockade, []).ToArray());
			Assert.Empty(ConversationService.BlockedOptions(offered, [], blockade, [new CharacterQuest { QuestId = 10607, State = QuestState.Active }]));
			Assert.Empty(ConversationService.BlockedOptions(offered, [], blockade, [new CharacterQuest { QuestId = 10607, State = QuestState.Completed }]));
		}

		// Laranga's city quests wait for Tina to have his letter, The Barmaid's (10287) first goal: holding the quest is not
		// enough until that goal is met, and a completed quest has met it.
		[Fact]
		public void AnOptionAfterAFirstGoal_IsBlockedUntilThatGoalIsMet()
		{
			uint[] offered = [17637, 0];
			ConversationOptionRequirement[] letter = [new() { NpcTemplateId = 956, OptionId = 17637, QuestId = 10287, AfterFirstGoal = true }];

			Assert.Equal([17637u], ConversationService.BlockedOptions(offered, [], letter, [new CharacterQuest { QuestId = 10287, State = QuestState.Active, GoalRequired = 1 }]).ToArray());
			Assert.Empty(ConversationService.BlockedOptions(offered, [], letter, [new CharacterQuest { QuestId = 10287, State = QuestState.Active, GoalProgress = 1, GoalRequired = 1 }]));
			Assert.Empty(ConversationService.BlockedOptions(offered, [], letter, [new CharacterQuest { QuestId = 10287, State = QuestState.Completed }]));
		}

		// A withdrawn option leaves the menu only while the player holds its quest in its state.
		[Fact]
		public void AWithdrawnOption_LeavesOnlyAtItsQuestState()
		{
			ConversationOptionWithdrawal[] nadini = [new ConversationOptionWithdrawal { NpcTemplateId = 956, OptionId = 1061, QuestId = 10915, QuestState = QuestState.Completed }];
			uint[] offered = [1061, 0];

			Assert.Empty(ConversationService.WithdrawnOptions(offered, nadini, []));
			Assert.Empty(ConversationService.WithdrawnOptions(offered, nadini, [new CharacterQuest { QuestId = 10915, State = QuestState.Active }]));
			Assert.Equal([1061u], ConversationService.WithdrawnOptions(offered, nadini, [new CharacterQuest { QuestId = 10915, State = QuestState.Completed }]));
			Assert.Empty(ConversationService.WithdrawnOptions([0u], nadini, [new CharacterQuest { QuestId = 10915, State = QuestState.Completed }]));
		}

		private const uint Greeting = 1, TellMe = 2, Pitch = 3, Accept = 4, Accepted = 5, Farewell = 6, MoreTalk = 7;
		private const uint QuestOption = 14510, TellMeOption = 14517, PitchOption = 14511, AcceptOption = 14512, AskMoreOption = 14513;
		private const uint SassansHut = 14014;

		private static readonly Dictionary<uint, ConversationEdge[]> Sassan = new()
		{
			[Greeting] = [Edge(QuestOption, Pitch), Edge(TellMeOption, TellMe), Edge(0, Farewell)],
			[TellMe] = [Edge(QuestOption, Pitch), Edge(0, Farewell)],
			[Pitch] = [Edge(PitchOption, Accept), Edge(0, Farewell)],
			[Accept] = [Edge(AcceptOption, Accepted, SassansHut), Edge(AskMoreOption, MoreTalk)],
			[MoreTalk] = [Edge(AcceptOption, Accepted, SassansHut)],
			[Accepted] = [Edge(0, Farewell)],
			[Farewell] = []
		};

		[Fact]
		public void AHeldQuest_DropsItsOffer_AndKeepsTheDetour()
		{
			var spent = ConversationService.SpentOffers(Greeting, [QuestOption, TellMeOption, 0], Sassan, new HashSet<uint> { SassansHut });

			Assert.Equal([QuestOption], spent);
		}

		// A hub: each offer's last screen returns to the menu, so each path comes to the other options. Mizra Suffi's.
		[Fact]
		public void AHubsOffers_EachGoOnTheirOwn()
		{
			var hub = new Dictionary<uint, ConversationEdge[]>
			{
				[1] = [Edge(13712, 2), Edge(13713, 3)],
				[2] = [Edge(13849, 4, 13087)],
				[3] = [Edge(13853, 4, 13091)],
				[4] = [Edge(12213, 1)]
			};

			Assert.Equal([13713u], ConversationService.SpentOffers(1, [13712, 13713, 0], hub, new HashSet<uint> { 13091 }));
		}

		// The detour's own screen then offers nothing but "Goodbye!", as retail's does.
		[Fact]
		public void TheDetoursScreen_DropsTheOfferToo()
		{
			Assert.Equal([QuestOption], ConversationService.SpentOffers(TellMe, [QuestOption, 0], Sassan, new HashSet<uint> { SassansHut }));
		}

		[Fact]
		public void AQuestNotYetHeld_KeepsEveryOption()
		{
			Assert.Empty(ConversationService.SpentOffers(Greeting, [QuestOption, TellMeOption, 0], Sassan, new HashSet<uint> { 10238 }));
		}

		// Retail serves Sassan's greeting line without 14510 once his quest is completed, so the completed offer goes.
		[Fact]
		public void ACompletedOffer_GoesWhereRetailServedTheLineWithoutIt()
		{
			var held = new HashSet<uint> { SassansHut };
			var spent = ConversationService.SpentOffers(Greeting, [QuestOption, TellMeOption, 0], Sassan, held, held,
				"50002:23584,50001:14510,50001:14517,50001:0", ["50002:23584,50001:14510,50001:14517,50001:0", "50002:23584,50001:14517,50001:0"]);

			Assert.Equal([QuestOption], spent);
		}

		// Sancha's "Find the Missing Girl" path is on her greeting again once 13034 is completed: no captured screen with
		// that line goes without it, so it stays. While the quest is active it goes regardless.
		[Fact]
		public void ACompletedOffer_StaysWhereRetailNeverDroppedIt_ButAnActiveOneGoes()
		{
			var held = new HashSet<uint> { SassansHut };
			string[] keys = ["50002:23584,50001:14510,50001:14517,50001:0"];

			Assert.Empty(ConversationService.SpentOffers(Greeting, [QuestOption, TellMeOption, 0], Sassan, held, held, keys[0], keys));
			Assert.Equal([QuestOption], ConversationService.SpentOffers(Greeting, [QuestOption, TellMeOption, 0], Sassan, held, new HashSet<uint>(), keys[0], keys));
		}

		// A same-line screen that offers another option in the offer's place is the line at another quest state, not the
		// line with the offer dropped: Sancha's 16898 carries 10373, 10382 or 10472 beside 10370 by state.
		[Fact]
		public void ACompletedOffer_StaysWhereTheSameLineOnlySwapsItForAnotherOption()
		{
			var held = new HashSet<uint> { SassansHut };
			string[] keys = ["50002:23584,50001:14510,50001:14517,50001:0", "50002:23584,50001:99999,50001:14517,50001:0"];

			Assert.Empty(ConversationService.SpentOffers(Greeting, [QuestOption, TellMeOption, 0], Sassan, held, held, keys[0], keys));
		}

		// A branch that grants a held quest and another that is not held still has something to give.
		[Fact]
		public void ABranchThatStillGrantsSomething_IsKept()
		{
			var graph = new Dictionary<uint, ConversationEdge[]>
			{
				[1] = [Edge(7, 2)],
				[2] = [Edge(8, 3, 100), Edge(9, 4, 200)],
				[3] = [],
				[4] = []
			};

			Assert.Empty(ConversationService.SpentOffers(1, [7], graph, new HashSet<uint> { 100 }));
			Assert.Equal([7u], ConversationService.SpentOffers(1, [7], graph, new HashSet<uint> { 100, 200 }));
		}

		// An option that grants nothing is lore, never spent.
		[Fact]
		public void AnOptionThatGrantsNothing_IsKept()
		{
			var graph = new Dictionary<uint, ConversationEdge[]> { [1] = [Edge(7, 2)], [2] = [Edge(0, 3)], [3] = [] };

			Assert.Empty(ConversationService.SpentOffers(1, [7, 0], graph, new HashSet<uint> { 100 }));
		}

		// An offer is left off when its quest is more than eight levels above the player (QuestOfferBand.Above). Idogbe's
		// screen, with its two offers' quests put at levels 18 and 17: both are offered to a level 10 player.
		[Fact]
		public void AnOfferPastTheOfferBand_IsLeftOff()
		{
			const uint blockade = 19655, thoughtful = 19671, tellMe = 19681;
			var graph = new Dictionary<uint, ConversationEdge[]>
			{
				[1] = [Edge(blockade, 2), Edge(thoughtful, 3), Edge(tellMe, 4), Edge(0, 5)],
				[2] = [Edge(1, 5, 14792)],
				[3] = [Edge(1, 5, 14795)],
				[4] = [Edge(0, 5)],
				[5] = []
			};
			var levels = new Dictionary<uint, uint> { [14792] = 18, [14795] = 17 };
			uint[] offered = [blockade, thoughtful, tellMe, 0];

			Assert.Empty(ConversationService.OffersAboveLevel(1, offered, graph, levels, 10));
			Assert.Equal(new HashSet<uint> { blockade }, ConversationService.OffersAboveLevel(1, offered, graph, levels, 9));
			Assert.Equal(new HashSet<uint> { blockade, thoughtful }, ConversationService.OffersAboveLevel(1, offered, graph, levels, 8));
			Assert.Empty(ConversationService.OffersAboveLevel(1, offered, graph, new Dictionary<uint, uint>(), 1)); // unknown level never hides
		}

		// An option is judged by where it leads anywhere in the NPC's dialogue, not just from the screen it sits on: a
		// greeting can carry an option the captures only clicked on another screen. "Goodbye" is never followed.
		[Fact]
		public void OptionGrants_FollowsTheOptionFromEveryScreen_ButNotGoodbye()
		{
			ConversationEdge[] graph =
			[
				EdgeFrom(10, 7, 11), EdgeFrom(11, 8, 12, 100),
				EdgeFrom(20, 7, 21), EdgeFrom(21, 0, 22), EdgeFrom(22, 9, 23, 300),
				EdgeFrom(30, 5, 31, 200)
			];

			Assert.Equal<uint>([100], ConversationService.OptionGrants(graph, 7));
			Assert.Equal<uint>([200], ConversationService.OptionGrants(graph, 5));
			Assert.Empty(ConversationService.OptionGrants(graph, 4));
		}

		// "Tell me about yourself" (7) is answered with a screen that offers the quest (8) again. On a greeting that offers
		// both and where no capture clicked either, the quest's option goes where retail dropped it and the lore stays.
		[Fact]
		public void ABorrowedLoreAnswer_StaysWhenTheQuestItReoffersIsHeld()
		{
			ConversationEdge[] graph = [EdgeFrom(10, 7, 11), EdgeFrom(11, 8, 12, 100), EdgeFrom(20, 8, 12, 100)];
			const string greeting = "50002:1,50001:7,50001:8,50001:0";
			var held = new HashSet<uint> { 100 };

			Assert.Equal([8u], ConversationService.BorrowedOffersGone(greeting, [7, 8, 0], [], graph, [greeting, "50002:1,50001:7,50001:0"], held, held, null, 0));
			Assert.Empty(ConversationService.BorrowedOffersGone(greeting, [7, 8, 0], [], graph, [greeting], held, held, null, 0));
			Assert.Equal([8u], ConversationService.BorrowedOffersGone(greeting, [7, 8, 0], [], graph, [greeting], held, new HashSet<uint>(), null, 0));
			Assert.Empty(ConversationService.BorrowedOffersGone(greeting, [7, 8, 0], [], graph, [greeting, "50002:1,50001:7,50001:0"], new HashSet<uint>(), new HashSet<uint>(), null, 0));
		}

		// An NPC that draws parts with any of its farewells; one that does not says the captured one, and lends its only
		// farewell to a screen no capture said "Goodbye" on. A "Goodbye" that leads elsewhere is served as captured.
		[Fact]
		public void Goodbye_DrawsOrLendsTheNpcsFarewell()
		{
			ConversationNode[] farewells = [new ConversationNode { Id = 1 }, new ConversationNode { Id = 2 }, new ConversationNode { Id = 3 }];
			var rng = new System.Random(7);
			var captured = EdgeFrom(10, 0, 2);

			var drawn = Enumerable.Range(0, 60).Select(_ => ConversationService.PickFarewell(captured, farewells, true, rng)!.Id).ToHashSet();
			Assert.Equal([1u, 2u, 3u], drawn.Order().ToArray());
			Assert.Null(ConversationService.PickFarewell(captured, farewells, false, rng));
			Assert.Null(ConversationService.PickFarewell(null, farewells, false, rng));
			Assert.Equal(1u, ConversationService.PickFarewell(null, farewells[..1], false, rng)!.Id);
			Assert.Null(ConversationService.PickFarewell(EdgeFrom(10, 0, 9), farewells, true, rng));
			Assert.True(ConversationNode.IsFarewell("50002:28639,100:0"));
			Assert.False(ConversationNode.IsFarewell("50002:38576,50002:38583,100:0"));
			Assert.False(ConversationNode.IsFarewell("50002:28639,50001:0"));
		}

		// Sancha past The House of Lust (14022): every greeting of hers carries "Tell me of yourself." (10370), which
		// grants nothing, in every captured state (a level 1-10 barbarian capture frame 38455, a level 10-13 one frame
		// 75284). It is not state-bound lore, so her offer greeting is still served, its spent Time to Pay offer trimmed.
		[Fact]
		public void AnOptionOnEveryStatesGreeting_DoesNotDisqualifyTheAnyStateGreeting()
		{
			const uint TimeToPayOffer = 14702, TellMeOfYourself = 10370, TurnIn = 14707, Bloodlust = 14012;
			var ungated = new ConversationEntry { NodeId = 1, Node = new ConversationNode { Id = 1, ContentKey = "50002:16900,50001:14702,50001:10370,50001:0" } };
			var houseOfLust = new ConversationEntry { NodeId = 2, ConditionQuestId = 14022, ConditionQuestState = QuestState.Active,
				Node = new ConversationNode { Id = 2, ContentKey = "50002:16901,50001:14707,50001:10370,50001:0" } };
			ConversationEdge[] graph =
			[
				EdgeFrom(1, TimeToPayOffer, 3), EdgeFrom(3, 1, 4, Bloodlust),
				EdgeFrom(1, TellMeOfYourself, 5),
				EdgeFrom(2, TurnIn, 6)
			];
			var defs = new Dictionary<uint, QuestDefinition> { [Bloodlust] = new() { QuestId = Bloodlust, ChainHeadQuestId = Bloodlust } };
			ConversationEntry[] eligible = [ungated, houseOfLust];

			HashSet<uint> everyState = [TellMeOfYourself];
			Assert.Equal(everyState, ConversationService.OnEveryState(eligible));
			Assert.Same(ungated, ConversationService.AnyStateGreeting(eligible, graph, new HashSet<uint> { Bloodlust, 14022 }, defs, new Dictionary<uint, uint>(), 7));

			// One captured state cannot show an option is independent of it: the lore option disqualifies as before.
			Assert.Empty(ConversationService.OnEveryState([ungated]));
			Assert.Null(ConversationService.AnyStateGreeting([ungated], graph, new HashSet<uint> { Bloodlust }, defs, new Dictionary<uint, uint>(), 7));
		}

		private static ConversationEdge EdgeFrom(uint from, uint option, uint to, uint? grant = null)
		{
			return new ConversationEdge { FromNodeId = from, OptionId = option, ToNodeId = to, GrantQuestId = grant };
		}

		private static ConversationEdge Edge(uint option, uint to, uint? grant = null)
		{
			return new ConversationEdge { OptionId = option, ToNodeId = to, GrantQuestId = grant };
		}
	}
}
