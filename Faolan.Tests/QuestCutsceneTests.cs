using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.Dialogue;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Progression;
using Faolan.GameServer.Scripting;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	// The in-world quest cutscene: every record of the one captured scene, byte-exact, built from what
	// `QuestCutsceneCatalog` holds. Paranoia's "Sneak after Arias" in a level 1-10 barbarian capture, frames 68324-68588.
	// The handles are that capture's: the player 0x0131B54F, Arias 0x4B671, the escort's leader 0x4B69A and its two
	// sentries 0x4B6BC and 0x4B6E2.
	public class QuestCutsceneTests
	{
		private const uint Player = 0x0131B54F;
		private const uint Arias = 0x0004B671;
		private const uint Guard = 0x0004B69A;
		private const uint Left = 0x0004B6BC;
		private const uint Right = 0x0004B6E2;

		private static QuestCutscene Scene => QuestCutsceneCatalog.Scenes[1763];

		private static readonly Dictionary<string, uint> Cast = new()
		{
			["Guard"] = Guard,
			["Arias"] = Arias,
			["EscortLeft"] = Left,
			["EscortRight"] = Right
		};

		// f68324 - the question, and its id pair the answer echoes.
		[Fact]
		public void TheQuestion_MatchesTheCapture()
		{
			Assert.Equal("a36d3b740000c3500131b54f00000000b2080510061800229b013c72656d6f7465666f726d617420746f6b656e3d22706c61796f72736b6970283434" +
				"297c6375747363656e65747269676765722832297c526f6775654172696173526567696f6e536372697074222063617465676f72793d223530303233" +
				"22206b65793d227667546838262333363b74334e4058703f6274782934435722206b6e75626f743d22302220203e3c2f72656d6f7465666f726d6174" +
				"3e2a00320a08fab4af031081e39b06", Hex(QuestCutsceneService.BuildQuestion(Player, Scene)));
		}

		// The caller drops the goal from the pending reach goals before asking, so an ask that sends nothing would leave
		// the goal unsolvable until relog. A question left unanswered is asked again when the goal comes round again.
		[Fact]
		public async Task AnUnansweredQuestion_IsAskedAgain()
		{
			var client = new RecordingNetworkClient(Player);
			var service = new QuestCutsceneService(null!, null!, NullLogger.Instance);

			Assert.True(await service.TryAsk(client, Scene.GoalId));
			Assert.True(await service.TryAsk(client, Scene.GoalId));

			var question = Hex(QuestCutsceneService.BuildQuestion(Player, Scene));
			Assert.Equal(2, client.Sent.Count);
			Assert.All(client.Sent, frame => Assert.Contains(question, Hex(frame)));
			Assert.False(client.Session.QuestCutscene!.Playing);
		}

		// While a scene plays, a second scene's goal is solved without its scene instead of waiting on a question
		// that was never sent.
		[Fact]
		public async Task AGoalReachedWhileAnotherScenePlays_IsSolvedWithoutItsScene()
		{
			var client = new RecordingNetworkClient(Player);
			var service = new QuestCutsceneService(null!, null!, NullLogger.Instance);
			var playing = new QuestCutsceneRun(Scene, Cast);
			client.Session.QuestCutscene = playing;

			Assert.False(await service.TryAsk(client, QuestCutsceneCatalog.Scenes[1767].GoalId));
			Assert.Empty(client.Sent);
			Assert.Same(playing, client.Session.QuestCutscene);
		}

		// f68480 - the camera script, handed the leader and Arias by their live handles. The params round-trip in order.
		[Fact]
		public void TheScriptStart_MatchesTheCapture()
		{
			const string captured = "f508f4c10000c3500131b54f00000007e20000d00c00000000000000040000000000000001000000000000000100000009000234aa00254775617264" +
				"3d35303030303a3330383839303b41726961733d35303030303a3330383834390000000000";
			Assert.Equal(captured, Hex(QuestCutsceneService.BuildStartScript(Player, Scene, Cast)));

			var list = GameActionListCodec.Parse(Convert.FromHexString(captured));
			var start = ScryScriptWithParamsCodec.Parse(list.ActionTail);
			Assert.Equal(144554u, start.ScriptId);
			Assert.Equal([new ScryScriptParam("Guard", "50000:308890"), new ScryScriptParam("Arias", "50000:308849")], start.Params);
			Assert.Equal(list.ActionTail, ScryScriptWithParamsCodec.Build(start));
		}

		// f68480, f68499, f68534 and f68588 - the walks: lists of legs, the third ending on a turn.
		[Fact]
		public void TheWalks_MatchTheCapture()
		{
			Assert.Equal("96c467400000c3500004b6710000448956b843146469444480100401000201010000000002448956b84314646944448010448952e1431466984444cf" +
				"be003fa01a08000000000000000000000000448956b8431464694444801001010000000003448952e14314eccd4444cfbe448944cd4314eccd44453f" +
				"df448924294314eccd4445ad50003fe7972d000000000000000000000000448952e14314eccd4444cfbe", Hex(QuestCutsceneService.BuildWalk(Arias, Action<SceneWalk>(null, 0.25f, "Arias"))));
			Assert.Equal("96c467400000c3500004b69a0000448726144314b6d1444716350401000201010000000002448726144314b6d14447163544879429431494e144461c" +
				"4a0040a695f2000000000000000000000000448726144314b6d14447163501010000000003448794294314b02144461c4a4488047b4314b0214445b1" +
				"cb44889d714314b0214445aaf200407996ca000000000000000000000000448794294314b02144461c4a", Hex(QuestCutsceneService.BuildWalk(Guard, Action<SceneWalk>(null, 1.26f, "Guard"))));
			Assert.Equal("96c467400000c3500004b69a000044889d714314637e4445aaf2040100020101000000000244889d714314637e4445aaf24488fa8f431477ec4445ee" +
				"04004046026d00000000000000000000000044889d714314637e4445aaf2024488fa8f431477ec4445ee04000000003f695df6000000003ed27b9100" +
				"01", Hex(QuestCutsceneService.BuildWalk(Guard, Action<SceneWalk>(null, 7.66f, "Guard"))));
			Assert.Equal("96c467400000c3500004b69a00004488fa8f431477ec4445ee0404010002010100000000024488fa8f431477ec4445ee04448950524314aa004445f0" +
				"0000402bfdbe0000000000000000000000004488fa8f431477ec4445ee04010100000000044489505243150e984445f000448b6ccd43150e984445fc" +
				"9c448c0b3343150e9844471ad1448d475c43150e98444933960041874e960000000000000000000000004489505243150e984445f000",
				Hex(QuestCutsceneService.BuildWalk(Guard, Action<SceneWalk>(QuestCutsceneCatalog.WalkCue, 0f, "Guard"))));
		}

		// f68507 and f68549 - everyone turns to the confrontation, the escort stopped out of its formation first.
		[Fact]
		public void TheTurnsAndStops_MatchTheCapture()
		{
			Assert.Equal("96c467400000c3500004b6710000448924294314ab184445ad5002448924294314ab184445ad5000000000bf1dfb05000000003f4970b00000", Hex(Face(Arias, Action<SceneFace>(null, 2.60f, "Arias"))));
			Assert.Equal("96c467400000c3500004b6710000448924294314ab184445ad5002448924294314ab184445ad5000000000bee0f745000000003f65f6de0000", Hex(Face(Arias, Action<SceneFace>(null, 9.49f, "Arias"))));
			Assert.Equal("96c467400000c3500004b6bc000044888ad0431461ca44462fc10244888ad0431461ca44462fc1000000003f55865f000000003f0d38580000", Hex(Face(Left, Action<SceneFace>(null, 9.49f, "EscortLeft"))));
			Assert.Equal("96c467400000c3500004b6e2000044888a5043145f754445afc20244888a5043145f754445afc2000000003f35bcb9000000003f344c730000", Hex(Face(Right, Action<SceneFace>(null, 9.49f, "EscortRight"))));
			Assert.Equal("96c467400000c3500004b69a00004488fa8f431477ec4445ee04024488fa8f431477ec4445ee04000000003f65f6df000000003ee0f7420000", Hex(Face(Guard, Action<SceneFace>(null, 9.49f, "Guard"))));

			var left = Action<SceneStop>(null, 9.49f, "EscortLeft");
			var right = Action<SceneStop>(null, 9.49f, "EscortRight");
			Assert.Equal("d751ebb40000c3500004b6bc0044888ad0431461ca44462fc100000000bf35b8cd00000000bf345066", Hex(StopCodec.Build(Left, left.Position, left.Facing)));
			Assert.Equal("d751ebb40000c3500004b6e20044888a5043145f754445afc200000000bf35b8cd00000000bf345066", Hex(StopCodec.Build(Right, right.Position, right.Facing)));
		}

		// f68588 - on the client's "Walk", Arias and the two sentries fall in behind the leader, each from where the
		// confrontation left it.
		[Fact]
		public void TheFormations_MatchTheCapture()
		{
			Assert.Equal("96c467400000c3500004b6710000448924294314ab184445ad50070000c3500004b69a0000000000000000c020000000000002", Hex(Follow(Arias, "Arias")));
			Assert.Equal("96c467400000c3500004b6bc000044888ad0431461ca44462fc1070000c3500004b69abf80000000000000c060000000000000", Hex(Follow(Left, "EscortLeft")));
			Assert.Equal("96c467400000c3500004b6e2000044888a5043145f754445afc2070000c3500004b69a3f80000000000000c060000000000001", Hex(Follow(Right, "EscortRight")));
		}

		// f68507 and f68549 - the two cues the client script waits on.
		[Fact]
		public void TheScriptMessages_MatchTheCapture()
		{
			Assert.Equal("a36d3b740000c3500131b54f0000000014080510021800220453746f702a00320408001000", Hex(ScryScriptCodec.Build(Player, Action<SceneMessage>(null, 2.60f).Text)));
			Assert.Equal("a36d3b740000c3500131b54f000000001d080510021800220d417070726f61636841726961732a00320408001000", Hex(ScryScriptCodec.Build(Player, Action<SceneMessage>(null, 9.49f).Text)));
		}

		// f68507 and f68587 - Arias looks round at the water, and gives in. Retail's behaviour phases on him run 2 then 3.
		[Fact]
		public void AriasAnimations_MatchTheCapture()
		{
			var emote = Action<SceneEmote>(null, 2.60f, "Arias");
			Assert.Equal("642cd3d60000c3500004b6710004000000050000000d0891e60318022818300060f001",
				Hex(BehaviorControlCenterCodec.Build(BehaviorAnimations.AmbientEmote(Arias, emote.AnimationId, 2, emote.DurationCentiseconds))));
			Assert.Equal("642cd3d60000c3500004b6710004000000070000000a08c5c302180328183000",
				Hex(QuestCutsceneService.BuildBehavior(Arias, Action<SceneBehavior>(QuestCutsceneCatalog.WalkCue, 0f, "Arias").BehaviorId, 3)));
		}

		// Every step names an actor the scene casts, and the scene ends on the cue the client sends.
		[Fact]
		public void TheScene_IsWhole()
		{
			var cast = Scene.Actors.Select(a => a.Key).ToHashSet();
			foreach (var step in Scene.Steps)
			{
				foreach (var actor in ActorsOf(step.Action))
					Assert.Contains(actor, cast);
			}

			Assert.Equal([QuestCutsceneCatalog.WalkCue], Scene.Cues);
			Assert.Single(Scene.Steps, s => s.Action is SceneEnd && s.Cue == QuestCutsceneCatalog.WalkCue);
			Assert.Single(Scene.Steps, s => s.Action is SceneStartScript && s.Cue == null);
		}

		// An actor stays with a viewer who has it while its scene runs, though the quest that staged it is done; a viewer
		// who never had it is not handed it, and once the scene is over the gate is the gate again.
		[Fact]
		public void AnActorInAScene_StaysWithAViewerWhoHasIt()
		{
			var viewer = new WorldEntity(Player, 4022, true, "Viewer", null!);
			var stranger = new WorldEntity(Player + 1, 4022, true, "Stranger", null!);
			var arias = new WorldEntity(Arias, 4022, false, "Arias", null!) { GateQuestIds = [11176] };
			viewer.Knowledge.Known.Add(Arias);

			Assert.False(arias.IsVisibleTo(viewer));

			arias.InScene = true;
			Assert.True(arias.IsVisibleTo(viewer));
			Assert.False(arias.IsVisibleTo(stranger));

			arias.InScene = false;
			Assert.False(arias.IsVisibleTo(viewer));
		}

		// The scene's actors are the seed's Paranoia dock placements: the nearest placement of each actor's type is a
		// different one for every actor, within the match radius of its catalog spot, and staged for the quest. The leader stands until the scene - no patrol (his captured walk is the scene's) - and
		// Paranoia hands on to Spirited Away, as retail grants 11177 in the completion burst (f68364).
		[Fact]
		public async Task TheScenesActors_AreTheSeedsDockPlacements()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;
			var spawns = await db.NpcSpawns.Where(s => s.MapId == Scene.MapId).ToListAsync(ct);

			var cast = new HashSet<uint>();
			foreach (var actor in Scene.Actors)
			{
				static float Distance(Faolan.Core.Database.Tables.NpcSpawn s, System.Numerics.Vector3 to) =>
					(new System.Numerics.Vector3(s.PositionX, s.PositionY, s.PositionZ) - to).Length();

				var spawn = spawns.Where(s => s.NpcTemplateId == actor.NpcTemplateId).MinBy(s => Distance(s, actor.SpawnPosition));
				Assert.NotNull(spawn);
				Assert.True(Distance(spawn, actor.SpawnPosition) < 0.01f, $"{actor.Key}'s nearest placement {spawn.Id} is off its spot");
				Assert.True(cast.Add(spawn.Id), $"{actor.Key} is cast on {spawn.Id}, which another actor already has");
				Assert.Equal(11176u, spawn.ShowWhileQuestId);
				if (actor.Key == "Guard")
					Assert.False(await db.PatrolNodes.AnyAsync(p => p.NpcSpawnId == spawn.Id, ct));
			}

			Assert.Equal(11177u, (await db.QuestDefinitions.SingleAsync(q => q.QuestId == 11176, ct)).NextQuestId);
		}

		private static T Action<T>(string? cue, float at, string? actor = null) where T : SceneAction
		{
			return Scene.Steps.Where(s => s.Cue == cue && s.AtSeconds == at).Select(s => s.Action).OfType<T>()
				.Single(a => actor == null || ActorsOf(a).FirstOrDefault() == actor);
		}

		private static IEnumerable<string> ActorsOf(SceneAction action)
		{
			return action switch
			{
				SceneWalk w => [w.Actor],
				SceneFace f => [f.Actor],
				SceneStop s => [s.Actor],
				SceneFollow f => [f.Actor, f.Leader],
				SceneEmote e => [e.Actor],
				SceneBehavior b => [b.Actor],
				_ => []
			};
		}

		private static byte[] Face(uint handle, SceneFace face)
		{
			return MoveTaskCodec.Build(new MoveTaskIIR(handle, face.Position, MoveTaskNodes.Rotate(face.Position, face.Facing)));
		}

		// The formation bind from where the actor stood after the confrontation's turn.
		private static byte[] Follow(uint handle, string actor)
		{
			var follow = Action<SceneFollow>(QuestCutsceneCatalog.WalkCue, 0f, actor);
			var stood = Action<SceneFace>(null, 9.49f, actor).Position;
			return MoveTaskCodec.Build(new MoveTaskIIR(handle, stood, MoveTaskNodes.Formation(Guard, follow.Offset, follow.Slot)));
		}

		private static string Hex(byte[] record)
		{
			return Convert.ToHexStringLower(record);
		}
	}
}
