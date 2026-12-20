using System;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Tables;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Progression;
using Faolan.GameServer.Scripting;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Faolan.Tests
{
	// The scenes behind a goal's solve (QuestGoalSceneCatalog) and an NPC's use scene (NpcUseSceneCatalog) against
	// retail. Player 0x0131b54f throughout; the frames are on each catalog entry.
	public class QuestGoalSceneTests
	{
		private const uint Player = 0x0131B54F;

		private static QuestGoalScene Scene(uint goalId) => QuestGoalSceneCatalog.Scenes.Single(s => s.GoalId == goalId);

		// Thut-Shotan (0x0002b105) raises `Knockout` on the player: a Halloween capture, frame 39979.
		[Fact]
		public void TheKnockoutEvent_IsRetailsBody()
		{
			const string captured =
				"0000004cf508f4c10000c3500002b10500000007e20000cff900001eb800000004000000000000000100000000000000010000000000084b6e6f636b6f7574000009610000c3500131b54f0000000000";
			Assert.Equal(captured[8..], Hex(QuestGoalSceneService.BuildEvent(0x0002B105, Player, Scene(14166).Event!, 0x1EB8)));
		}

		// The Victim of the Night (0x0002b121) raises `death`: the same capture, frame 47420.
		[Fact]
		public void TheDeathEvent_IsRetailsBody()
		{
			const string captured =
				"00000049f508f4c10000c3500002b12100000007e20000cff900001ebf00000004000000000000000100000000000000010000000000056465617468000009620000c3500131b54f0000000000";
			Assert.Equal(captured[8..], Hex(QuestGoalSceneService.BuildEvent(0x0002B121, Player, Scene(14168).Event!, 0x1EBF)));
			var list = GameActionListCodec.Parse(Convert.FromHexString(captured[8..]));
			Assert.True(list.IsScryEventAction);
			Assert.Equal(new ScryEventAction("death", 0x962, 0xC350, Player), ScryEventActionCodec.Parse(list.ActionTail));
		}

		[Fact]
		public void AScryEvent_RoundTrips()
		{
			var value = new ScryEventAction("Knockout", 0x961, 0xC350, Player);
			Assert.Equal(value, ScryEventActionCodec.Parse(ScryEventActionCodec.Build(value)));
		}

		// The knockout's client script, its emote and the stop: frame 39980.
		[Fact]
		public void TheKnockoutScriptAndEmote_AreRetailsBodies()
		{
			var scene = Scene(14166);
			Assert.Equal("f508f4c10000c3500131b54f00000007e20000cfed00000000000000040000000000000001000000000000000100000009004cb6b60000000000",
				Hex(QuestGoalSceneService.BuildPlayerScript(Player, scene.PlayerScriptId!.Value)));
			Assert.Equal("642cd3d60000c3500002b1050004000000050000000d0897e60318022818300060a001", Hex(QuestGoalSceneService.BuildEmote(0x0002B105, scene.Emote!)));
		}

		// The Blessed Caves camera: script group 3804489, a level 35 capture, frame 5459.
		[Fact]
		public void TheBlessedCavesCamera_IsRetailsBody()
		{
			Assert.Equal("a36d3b740000c3500131b54f000000000f080510001892b5d003320408001000",
				Hex(QuestGoalSceneService.BuildScriptGroup(Player, Scene(5997).ScriptGroupId!.Value)));
		}

		// Nephtammon's crowd: script group 987809 and "PreacherCrowdInit", a level 30 capture, frame 19068.
		[Fact]
		public void ThePreachersCrowd_IsRetailsBodies()
		{
			var records = QuestGoalSceneService.BuildUse(Player, NpcUseSceneCatalog.For(12449)!);
			Assert.Equal(["a36d3b740000c3500131b54f000000000e0805100018c2ca78320408001000",
				"a36d3b740000c3500131b54f00000000260805100218002211507265616368657243726f7764496e69742a00320908d0860310cfeac609"], records.Select(Hex));
		}

		// The altar goal is a use of the altar holding the Lotus: a reach would complete as the player walks up, before
		// the Lotus is used and without the scene.
		[Fact]
		public async Task TheBlessedCavesAltarGoal_IsAUseOfTheAltar()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var goal = await db.QuestGoalDefinitions.AsNoTracking().SingleAsync(g => g.QuestDefinitionId == 13666 && g.GoalId == 5997, TestContext.Current.CancellationToken);
			Assert.Equal(QuestGoalType.UseWorldObject, goal.GoalType);
			Assert.Equal(731190u, goal.QuestItemId);
			Assert.Equal("Murder Weapon", (await db.WorldObjects.AsNoTracking().SingleAsync(o => o.Id == goal.TargetWorldObjectId, TestContext.Current.CancellationToken)).Name);
		}

		// Every scene's goal is a goal of its quest in the shipped seed, and the NPC that raises its event exists.
		[Fact]
		public async Task EverySceneNamesARealGoalAndNpc()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			foreach (var scene in QuestGoalSceneCatalog.Scenes)
			{
				Assert.True(await db.QuestGoalDefinitions.AnyAsync(g => g.QuestDefinitionId == scene.QuestId && g.GoalId == scene.GoalId, TestContext.Current.CancellationToken),
					$"{scene.Name}: quest {scene.QuestId} has no goal {scene.GoalId}");
				if (scene.Event is { } ev)
					Assert.True(await db.NpcTemplates.AnyAsync(t => t.TemplateId == ev.NpcTemplateId, TestContext.Current.CancellationToken), $"{scene.Name}: no NPC {ev.NpcTemplateId}");
			}
		}

		private static string Hex(byte[] record) => Convert.ToHexStringLower(record);
	}
}
