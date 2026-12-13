using System;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Progression;
using Faolan.GameServer.Quest;
using Faolan.GameServer.Scripting;
using Faolan.GameServer.World;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Faolan.Tests
{
	// The Ulric and Quesado scene: every record it sends, byte-exact, built from what `QuestCutsceneCatalog` holds, and the
	// spots that ask. The Traitor's "Eavesdrop on Quesado" in a level 1-10 barbarian capture, frames 73966-74413. The
	// handles are that capture's: the player 0x0131B54F, Ulric 0x4B9BC (309692) and Quesado 0x4B9BD (309693).
	public class UlricAndQuesadoCutsceneTests
	{
		private const uint Player = 0x0131B54F;

		private static QuestCutscene Scene => QuestCutsceneCatalog.Scenes[1767];

		// f74142 - the question, and its id pair the answer echoes (f74143).
		[Fact]
		public void TheQuestion_MatchesTheCapture()
		{
			Assert.Equal("a36d3b740000c3500131b54f00000000a5080510061800228e013c72656d6f7465666f726d617420746f6b656e3d22706c61796f72736b6970283336" +
				"297c73657475702832297c556c726963416e645175657361646f222063617465676f72793d22353030323322206b65793d22503f262333363b4d4c6c" +
				"2f364840476a38262333393b3064784a577a22206b6e75626f743d22302220203e3c2f72656d6f7465666f726d61743e2a00320a08edb4af0310de9a" +
				"9f06", Hex(QuestCutsceneService.BuildQuestion(Player, Scene)));
		}

		// f73966 - the setup: the asset preload with its own token and id pair, then client script group 3737422.
		[Fact]
		public void TheSetup_MatchesTheCapture()
		{
			var setup = QuestCutsceneService.BuildSetup(Player, Scene.Setup!);
			Assert.Equal(2, setup.Length);
			Assert.Equal("a36d3b740000c3500131b54f00000000a1080510071800228a013c72656d6f7465666f726d617420746f6b656e3d22706c61796f72736b6970283532" +
				"297c73657475702832297c556c726963416e645175657361646f222063617465676f72793d22353030323322206b65793d225963522b792167505e30" +
				"2f262333363b5d76616c6e4b213622206b6e75626f743d22302220203e3c2f72656d6f7465666f726d61743e2a00320a08edb4af0310d9929f06", Hex(setup[0]));
			Assert.Equal("a36d3b740000c3500131b54f000000000f08051000189c9dc803320408001000", Hex(setup[1]));
		}

		// f74177 - the camera script, handed Ulric and Quesado by their live handles.
		[Fact]
		public void TheScriptStart_MatchesTheCapture()
		{
			var cast = new System.Collections.Generic.Dictionary<string, uint> { ["Ulric"] = 309692, ["Quesado"] = 309693 };
			Assert.Equal("f508f4c10000c3500131b54f00000007e20000d00c00000000000000040000000000000001000000000000000100000009000235a70027556c726963" +
				"3d35303030303a3330393639323b5175657361646f3d35303030303a3330393639330000000000", Hex(QuestCutsceneService.BuildStartScript(Player, Scene, cast)));
		}

		// f74182 - the player is stopped where the server has them, facing as they were, and turned toward the alley.
		[Fact]
		public void ThePlayerStopAndTurn_MatchTheCapture()
		{
			var at = new Vector3(970.837158f, 163.1763f, 667.698486f);
			var facing = new Quaternion(0f, 0.991330087f, 0f, 0.131394476f);
			Assert.Equal("d751ebb40000c3500131b54f004472b59443232d224426ecb4000000003f7dc7cf000000003e068c46", Hex(StopCodec.Build(Player, at, facing)));

			var turn = Scene.Steps.Select(s => s.Action).OfType<ScenePlayerFace>().Single();
			Assert.Equal("96c467400000c3500131b54f00004472b59443232d224426ecb4024472b59443232d224426ecb400000000bf1f81b6000000003f483be00000", Hex(QuestCutsceneService.BuildPlayerFace(Player, at, turn.Facing)));
		}

		// The scene starts on the answer and ends on the client's "Leave"; it moves no actor.
		[Fact]
		public void TheScene_IsWhole()
		{
			Assert.Equal([QuestCutsceneCatalog.LeaveCue], Scene.Cues);
			Assert.Single(Scene.Steps, s => s.Action is SceneEnd && s.Cue == QuestCutsceneCatalog.LeaveCue);
			Assert.Single(Scene.Steps, s => s.Action is SceneStartScript && s.Cue == null);
			Assert.DoesNotContain(Scene.Steps, s => s.Action is SceneWalk or SceneFace or SceneFollow or SceneStop);
			Assert.Equal(["Ulric", "Quesado"], Scene.Actors.Select(a => a.ScriptParam));
		}

		// The question asks on the thatch at the ladder's foot, where retail asked (f74141 then f74142), and not from the
		// roof above, the ladder on the way down, the step off it, or the alley below - every one a position the
		// capture's player sent without being asked; the marker's 40-unit circle covers them all.
		[Fact]
		public void TheQuestion_AsksOnTheBalconyOnly()
		{
			var trigger = Scene.Trigger!;
			var target = new ReachGoalTarget(11179, 1767, 4022, trigger.Center.X, trigger.Center.Z, trigger.Radius * trigger.Radius, Center: trigger.Center,
				HalfHeight: trigger.HalfHeight);

			Assert.True(QuestProgressionService.ReachedTarget(target, new Vector3(970.8961f, 163.37308f, 667.4793f)));
			Assert.True(QuestProgressionService.ReachedTarget(target, new Vector3(970.92f, 163.52f, 667.40f)), "f74140, settling on the thatch");
			Assert.False(QuestProgressionService.ReachedTarget(target, new Vector3(973.2f, 168.0f, 664.6f)), "the roof above");
			Assert.False(QuestProgressionService.ReachedTarget(target, new Vector3(971.84f, 165.17f, 665.57f)), "halfway down the ladder (f74126)");
			Assert.False(QuestProgressionService.ReachedTarget(target, new Vector3(971.84f, 163.66f, 665.57f)), "the ladder's foot (f74131)");
			Assert.False(QuestProgressionService.ReachedTarget(target, new Vector3(971.08f, 164.16f, 666.78f)), "the step off the ladder (f74132)");
			Assert.False(QuestProgressionService.ReachedTarget(target, new Vector3(966.0f, 153.8f, 667.0f)), "the alley below");
		}

		// The setup goes out where the capture's player crossed into it on the roof (f73961 then f73966), not before.
		[Fact]
		public void TheSetup_GoesOutWhereRetailSentIt()
		{
			var setup = Scene.Setup!;
			bool Inside(Vector3 at) => Vector3.Distance(at, setup.Center) <= setup.Radius;

			Assert.True(Inside(new Vector3(977.9556f, 172.66301f, 663.2898f)));
			Assert.False(Inside(new Vector3(978.9f, 172.5f, 662.5f)));
			Assert.False(Inside(new Vector3(982.3f, 172.5f, 662.6f)));
		}

		// The actors are the seed's placements for The Traitor, one each, on their catalog spots.
		[Fact]
		public async Task TheScenesActors_AreTheSeedsPlacements()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;
			var spawns = await db.NpcSpawns.Where(s => s.MapId == Scene.MapId).ToListAsync(ct);

			foreach (var actor in Scene.Actors)
			{
				var spawn = spawns.Where(s => s.NpcTemplateId == actor.NpcTemplateId)
					.MinBy(s => (new Vector3(s.PositionX, s.PositionY, s.PositionZ) - actor.SpawnPosition).Length());
				Assert.NotNull(spawn);
				Assert.True((new Vector3(spawn.PositionX, spawn.PositionY, spawn.PositionZ) - actor.SpawnPosition).Length() < 0.01f, $"{actor.Key} is off its spot");
				Assert.Equal(11179u, spawn.ShowWhileQuestId);
			}
		}

		private static string Hex(byte[] record)
		{
			return Convert.ToHexStringLower(record);
		}
	}
}
