using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core;
using Faolan.Core.Database;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Enums;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.Dialogue;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Progression;
using Faolan.GameServer.Combat;
using Faolan.GameServer.Scripting;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	// The Visions scene: every record it sends, byte-exact, built from what `QuestCutsceneCatalog` holds, and the run from
	// Nadini's dialogue answer through Play and Skip. Visions' "Talk to Nadini" in a level 20-21 barbarian capture, frames
	// 86042-86308. The handles are that capture's: the player 0x0131B54F, Nadini 0x000191B5 and Strom 0x00019757; the
	// playfield token on Strom's quit is 0x01F6CB17.
	public class VisionsCutsceneTests
	{
		private const uint Player = 0x0131B54F;
		private const uint Nadini = 0x000191B5;
		private const uint Strom = 0x00019757;
		private const uint AnswersAfterTheVision = 3816096916;

		private static QuestCutscene Scene => QuestCutsceneCatalog.Scenes[1774];

		// f86043 - the answer starts client script group 3272998 in place of the next screen.
		[Fact]
		public void TheScriptGroup_MatchesTheCapture()
		{
			Assert.Equal("a36d3b740000c3500131b54f000000000f0805100018ccc48f03320408001000",
				Hex(QuestCutsceneService.BuildScriptGroupStart(Player, Scene.DialogueTrigger!.ScriptGroupId)));
		}

		// f86045 - the question, and its id pair the answer echoes (f86046).
		[Fact]
		public void TheQuestion_MatchesTheCapture()
		{
			Assert.Equal("a36d3b740000c3500131b54f000000009d0805100618002287013c72656d6f7465666f726d617420746f6b656e3d22706c61796f72736b69702833" +
				"30297c6e6164696e69766973696f6e2835297c4e6164696e69466978222063617465676f72793d22353030323322206b65793d226754326b23512e75" +
				"6323716b7a4666394b68396e22206b6e75626f743d22302220203e3c2f72656d6f7465666f726d61743e2a00320908c6cc5010d2c18e01",
				Hex(QuestCutsceneService.BuildQuestion(Player, Scene)));
		}

		// f86047 and f86050 - Nadini turns to the vision, the script is handed her, and the player is dismounted.
		[Fact]
		public void TheOpeningBeat_MatchesTheCapture()
		{
			var face = Action<SceneFace>(null, 0.076f);
			Assert.Equal("96c467400000c350000191b5000044805f90432122c84427639c0244805f90432122c84427639c000000003f248dbb000000003f441b7d0000",
				Hex(MoveTaskCodec.Build(new MoveTaskIIR(Nadini, face.Position, MoveTaskNodes.Rotate(face.Position, face.Facing)))));

			Assert.Equal("a36d3b740000c3500131b54f000000002608051002180022125374617274566973696f6e73416374696f6e2a00320808d0860310b5a306",
				Hex(QuestCutsceneService.BuildActorMessage(Player, Action<SceneActorMessage>(null, 0.076f).Text, Nadini)));

			Assert.Single(Scene.Steps, s => s.Cue == null && s.AtSeconds == 0.085f && s.Action is ScenePlayerDismount);
			Assert.Equal("96b8dc590000c3500131b54f0000000001000000ba00000000", Hex(QuestCutsceneService.BuildDismount(Player)));
		}

		// f86067 and f86072 - Strom gives himself up to the vision (BccAction 41413, his first behaviour tick), and the
		// script is handed him.
		[Fact]
		public void StromsArrival_MatchesTheCapture()
		{
			var behavior = Action<SceneBehavior>(null, 5.095f);
			Assert.Equal("642cd3d60000c350000197570004000000070000000a08c5c302180128183000", Hex(QuestCutsceneService.BuildBehavior(Strom, behavior.BehaviorId, 1)));

			Assert.Equal("a36d3b740000c3500131b54f000000001d08051002180022095374726f6d496e666f2a00320808d0860310d7ae06",
				Hex(QuestCutsceneService.BuildActorMessage(Player, Action<SceneActorMessage>(null, 5.110f).Text, Strom)));
		}

		// f86201 and f86254 - Strom's emote on the client's "NadiniVisionsStromWalk" (his second tick), and his quit on
		// "NadiniVisionsKillStrom".
		[Fact]
		public void StromsWalkAndQuit_MatchTheCapture()
		{
			var emote = Action<SceneEmote>("NadiniVisionsStromWalk", 7.088f);
			Assert.Equal("642cd3d60000c350000197570004000000050000000d08b59f0a18022818300060f80d",
				Hex(BehaviorControlCenterCodec.Build(BehaviorAnimations.AmbientEmote(Strom, emote.AnimationId, 2, emote.DurationCentiseconds))));

			Assert.Equal("Strom", Action<SceneQuit>("NadiniVisionsKillStrom", 0.080f).Actor);
			Assert.Equal("04b82b2d0000c350000197570101f6cb17", Hex(N3ToClientQuitCodec.Build(Strom, 0x01F6CB17)));
		}

		// f86308 - the music stops 10 s after the client's "NadiniVisionsCamDone".
		[Fact]
		public void TheMusicStop_MatchesTheCapture()
		{
			Assert.Equal("a36d3b740000c3500131b54f0000000025080510021800221553746f704e6164696e6973566973696f6e7342474d2a00320408001000",
				Hex(ScryScriptCodec.Build(Player, Action<SceneMessage>("NadiniVisionsCamDone", 10.089f).Text)));
		}

		// The cues are the client's four; the dialogue resumes on the camera's end, and the scene ends with the music.
		[Fact]
		public void TheScene_IsWhole()
		{
			Assert.Equal(["NadiniVisionsStromWalk", "NadiniVisionsKillStrom", "NadiniVisionsCamDone"], Scene.Cues);
			Assert.Single(Scene.Steps, s => s.Action is SceneResumeDialogue { NodeId: AnswersAfterTheVision } && s.Cue == "NadiniVisionsCamDone" && s.AtSeconds == 0.091f);
			Assert.Single(Scene.Steps, s => s.Action is SceneEnd && s.Cue == "NadiniVisionsCamDone");
			Assert.DoesNotContain(Scene.Steps, s => s.Action is SceneStartScript);
			Assert.True(Scene.SolvesGoalOnAnswer);
			Assert.False(Scene.ReturnsActorsHome);
			Assert.Same(Scene, QuestCutsceneCatalog.ForDialogue(3331887555, 5654));
			Assert.Same(Scene, QuestCutsceneCatalog.ForDialogue(734490884, 5654)); // the greeting's next screen asks the same
			Assert.Null(QuestCutsceneCatalog.ForDialogue(867663601, 5654)); // her greeting does not offer it
		}

		// The seed holds what the scene names: Nadini's placement on her catalog spot, the edge the answer would have
		// taken to the screen the scene resumes, that screen as an answer list alone, and Strom's type with no placement.
		[Fact]
		public async Task TheScenesData_IsTheSeeds()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var nadini = Scene.Actors.Single();
			var spawns = await db.NpcSpawns.Where(s => s.MapId == Scene.MapId && s.NpcTemplateId == nadini.NpcTemplateId).ToListAsync(ct);
			Assert.Contains(spawns, s => (new Vector3(s.PositionX, s.PositionY, s.PositionZ) - nadini.SpawnPosition).Length() < 0.01f);

			var trigger = Scene.DialogueTrigger!;
			Assert.True(await db.ConversationEdges.AnyAsync(e => e.FromNodeId == trigger.FromNodeId && e.OptionId == trigger.OptionId && e.ToNodeId == AnswersAfterTheVision, ct));
			var packets = await db.ConversationPackets.Where(p => p.ConversationNodeId == AnswersAfterTheVision).ToListAsync(ct);
			Assert.Equal([ConversationSubOpcode.KnubotAnswerList], packets.Select(p => p.SubOpcode!.Value));
			Assert.Equal(11186u, (await db.QuestGoalDefinitions.Include(g => g.Quest).SingleAsync(g => g.GoalId == Scene.GoalId, ct)).Quest.QuestId);

			var spawn = Action<SceneSpawn>(null, 5.095f);
			Assert.NotNull(await db.NpcTemplates.Include(t => t.StatCore).SingleOrDefaultAsync(t => t.TemplateId == spawn.NpcTemplateId && t.StatCore != null, ct));
			Assert.False(await db.NpcSpawns.AnyAsync(s => s.NpcTemplateId == spawn.NpcTemplateId, ct));
		}

		// f86067 - Strom's spawn, built from his type at the scene's spot and facing. The record carries his type, the
		// spot and the facing exactly as retail's does.
		[Fact]
		public async Task StromsSpawn_IsHisTypeOnTheScenesSpot()
		{
			var repo = Repository();
			var spawn = Action<SceneSpawn>(null, 5.095f);
			var type = await repo.GetNpcByTemplateId(spawn.NpcTemplateId);
			var built = SimpleCharFullUpdateCodec.Parse(NpcSpawnBuilder.BuildFromType(type!, Strom, spawn.Position, spawn.Facing, 0x01F6CB17));
			var captured = SimpleCharFullUpdateCodec.Parse(Convert.FromHexString(CapturedStromSpawn));

			Assert.Equal(captured.Handle, built.Handle);
			Assert.Equal(captured.Position, built.Position);
			Assert.Equal(captured.Rotation, built.Rotation);
			Assert.Equal(captured.Character.npc_stats.TemplateId, built.Character.npc_stats.TemplateId);
			Assert.Equal(captured.Character.Name, built.Character.Name);

			// Byte-exact but for the pre-IIR, which every spawn built from columns carries as the generic scaffold
			// (SpawnPreIirs.Minimal) rather than retail's live block: with retail's block in its place the record is
			// retail's.
			built.PreIir = captured.PreIir;
			Assert.Equal(CapturedStromSpawn, Hex(SimpleCharFullUpdateCodec.Build(built)));
		}

		// An answer starts the scene only where the catalog says, and only while the quest is active.
		[Fact]
		public async Task OnlyTheVisionsAnswer_WhileTheQuestIsActive_StartsTheScene()
		{
			var (sim, client, player) = World();
			var service = new QuestCutsceneService(sim, new NoOpQuestOutbound(), NullLogger.Instance);
			InDialogue(client);

			Assert.False(await service.TryStartFromDialogue(client, 0), "the quest is not held");
			player.Knowledge.ActiveQuestIds.Add(11186);
			Assert.False(await service.TryStartFromDialogue(client, 1), "Goodbye");
			Assert.Empty(client.Sent);

			Assert.True(await service.TryStartFromDialogue(client, 0));
			Assert.Contains(Hex(QuestCutsceneService.BuildScriptGroupStart(Player, 3272998)), client.SentHex());
			Assert.False(client.Session.QuestCutscene!.Asked);

			// A pick whose script never reported starts again; a reach goal's open question is not replaced.
			Assert.True(await service.TryStartFromDialogue(client, 0));
			var reach = new QuestCutsceneRun(QuestCutsceneCatalog.Scenes[1767], new Dictionary<string, uint>());
			client.Session.QuestCutscene = reach;
			Assert.False(await service.TryStartFromDialogue(client, 0));
			Assert.Same(reach, client.Session.QuestCutscene);
			client.Session.QuestCutscene = null;
			Assert.True(await service.TryStartFromDialogue(client, 0));

			// No answer counts before the question: a Play now is ignored.
			Assert.Null(service.OnScript(client, Body(CapturedPlay)));
			Assert.False(client.Session.QuestCutscene!.Playing);
		}

		// The whole run on Play: the client's "NadiniVisionsStarted" asks, Play casts Nadini without solving the goal and
		// runs the opening beat, Strom comes and goes, the camera's end hands the dialogue back, and the end releases Nadini
		// where she stands.
		[Fact]
		public async Task Play_RunsTheSceneAndHandsTheDialogueBack()
		{
			var (sim, client, player) = World();
			var resumed = new List<uint>();
			var broadcaster = TestWorld.Broadcaster(sim, Repository());
			var actors = new NpcBroadcaster(sim, Repository(), broadcaster, null!, new ComboService(Repository(), NullLogger.Instance), new RuntimeHandleAllocator(),
				NullLogger.Instance);
			var service = new QuestCutsceneService(sim, new NoOpQuestOutbound(), NullLogger.Instance, actors);
			service.BindDialogueResume((_, node) =>
			{
				resumed.Add(node);
				return Task.CompletedTask;
			});
			var nadini = PlaceNadini(sim, player);
			player.Knowledge.ActiveQuestIds.Add(11186);
			InDialogue(client);

			Assert.True(await service.TryStartFromDialogue(client, 0));
			Assert.Null(service.OnScript(client, Body(CapturedStarted)));
			await Until(() => client.Sent.Count == 2); // the script group, then the question
			Assert.Contains(Hex(QuestCutsceneService.BuildQuestion(Player, Scene)), Hex(client.Sent[1]));

			Assert.Equal(1774u, service.OnScript(client, Body(CapturedPlay))); // the answer solves Talk to Nadini
			service.Begin(client);
			var run = client.Session.QuestCutscene!;
			Assert.True(run.Playing);
			Assert.Equal(Nadini, run.Actors["Nadini"]);
			Assert.True(nadini.InScene);

			var face = Action<SceneFace>(null, 0.076f);
			await Until(() => client.Sent.Count == 5); // Nadini's turn, the script message naming her, the dismount
			Assert.Contains(Hex(QuestCutsceneService.BuildDismount(Player)), client.SentHex());
			Assert.Contains(Hex(MoveTaskCodec.Build(new MoveTaskIIR(Nadini, face.Position, MoveTaskNodes.Rotate(face.Position, face.Facing)))), client.SentHex());
			Assert.Contains(Hex(QuestCutsceneService.BuildActorMessage(Player, "StartVisionsAction", Nadini)), client.SentHex());

			// Strom's beat, run now rather than 5 s on.
			foreach (var step in Scene.Steps.Where(s => s.Cue == null && s.AtSeconds > 5f))
				await service.Run(client, run, nadini, step.Action);
			var strom = sim.World.ZoneForEntity(player).Entities.Single(e => e.NpcTemplateId == 14163);
			Assert.True(strom.InScene);
			Assert.Contains(strom.Handle, player.Knowledge.Known);
			Assert.Contains(Hex(QuestCutsceneService.BuildBehavior(strom.Handle, 41413, 1)), client.SentHex());
			Assert.Contains(Hex(QuestCutsceneService.BuildActorMessage(Player, "StromInfo", strom.Handle)), client.SentHex());

			// The client's cues: Strom is quit, then the dialogue comes back.
			Assert.Null(service.OnScript(client, Body(CapturedKillStrom)));
			await Until(() => !sim.World.ZoneForEntity(player).TryGet(strom.Handle, out _));
			Assert.Contains(Hex(N3ToClientQuitCodec.Build(strom.Handle, sim.World.ZoneForEntity(player).PlayfieldToken)), client.SentHex());
			Assert.DoesNotContain(strom.Handle, player.Knowledge.Known);

			Assert.Null(service.OnScript(client, Body(CapturedCamDone)));
			await Until(() => resumed.Count > 0);
			Assert.Equal([AnswersAfterTheVision], resumed);

			// The end: the music, then Nadini is released where the scene left her, with no walk or turn home.
			var sent = client.Sent.Count;
			foreach (var step in Scene.Steps.Where(s => s.Cue == "NadiniVisionsCamDone" && s.AtSeconds > 10f))
				await service.Run(client, run, nadini, step.Action);
			Assert.Equal(sent + 1, client.Sent.Count);
			Assert.Contains(Hex(ScryScriptCodec.Build(Player, "StopNadinisVisionsBGM")), Hex(client.Sent[sent]));
			Assert.Null(client.Session.QuestCutscene);
			Assert.False(nadini.InScene);
			Assert.Equal(face.Facing, nadini.Rotation);
		}

		// No capture holds a Skip here: it leaves no scene, solves nothing, and sends what the client waits on - the
		// dialogue's next answers and the music's stop.
		[Fact]
		public async Task Skip_HandsTheDialogueBackAtOnce()
		{
			var (sim, client, player) = World();
			var resumed = new List<uint>();
			var service = new QuestCutsceneService(sim, new NoOpQuestOutbound(), NullLogger.Instance);
			service.BindDialogueResume((_, node) =>
			{
				resumed.Add(node);
				return Task.CompletedTask;
			});
			var nadini = PlaceNadini(sim, player);
			player.Knowledge.ActiveQuestIds.Add(11186);
			InDialogue(client);

			Assert.True(await service.TryStartFromDialogue(client, 0));
			Assert.Null(service.OnScript(client, Body(CapturedStarted)));
			await Until(() => client.Sent.Count == 2); // the script group, then the question
			Assert.Equal(1774u, service.OnScript(client, Body(CapturedPlay.Replace("100818", "100918")))); // PlayOrSkipResultSkip

			await Until(() => client.Sent.Count == 3 && resumed.Count == 1);
			Assert.Contains(Hex(ScryScriptCodec.Build(Player, "StopNadinisVisionsBGM")), Hex(client.Sent[2]));
			Assert.Equal([AnswersAfterTheVision], resumed);
			Assert.Null(client.Session.QuestCutscene);
			Assert.False(nadini.InScene);
			Assert.DoesNotContain(Hex(QuestCutsceneService.BuildDismount(Player)), client.SentHex());
		}

		// A reach of the goal never asks this scene: only the dialogue does.
		[Fact]
		public async Task TheGoal_IsNeverAskedFromAReach()
		{
			var client = new RecordingNetworkClient(Player);
			var service = new QuestCutsceneService(null!, null!, NullLogger.Instance);

			Assert.False(await service.TryAsk(client, Scene.GoalId));
			Assert.Empty(client.Sent);
		}

		// f86044, f86046, f86253 and f86275 - the client's records, as the listener hands them on (after the length and
		// the IIR type).
		private const string CapturedStarted = "00000035a36d3b740000c3500131b54f000000002408051002180022144e6164696e69566973696f6e73537461727465642a00320408001000";
		private const string CapturedPlay = "00000022a36d3b740000c3500131b54f0000000011080510081800320908c6cc5010d2c18e01";
		private const string CapturedKillStrom = "00000037a36d3b740000c3500131b54f000000002608051002180022164e6164696e69566973696f6e734b696c6c5374726f6d2a00320408001000";
		private const string CapturedCamDone = "00000035a36d3b740000c3500131b54f000000002408051002180022144e6164696e69566973696f6e7343616d446f6e652a00320408001000";

		// f86067 - Strom's SimpleCharFullUpdate, without its length prefix.
		private const string CapturedStromSpawn =
			"fa0158070000c35000019757000000002c0a0f0d9a39814415434621431dcdac274412140d000000001508f3463f1d0000000025261b21bf189796db0f05780000003668c952400000000063ca5fa00000000002e158d000000000000000e00000003000000000000000000000000700000326000000614a56e9802fd8e1784a56e7900114000000006f00000000000000034515e800000000000031000000004a56e570000000002fd8e178000003f102e158d00000000000000000000000000000000004000001000000036c7561660000000000000000000000360000000000000000000000040000001a00000003000002000000000000000050000000004a56e49000000000000000004a56e740000000004a56e770000000004108008203000002a70a055374726f6d2254080210001853206e288f92483080df0a3880df0a4080df0a4880df0a5080df0a5880df0a6000706478008001818080800188018e9248900113980113a001b401a801c861b00101e80103900201a00205a802f1022a17080f100a180525533700002801400148838020500270033a0d08a8c802150000000018015000a00101a80102ba0157080512530a140dc5ef1afd1529f993771d9b3f24a8250bbca6b812140dc5ef1afd1529f993771d9b3f24a8250bbca6b81a140dc5ef1afd1529f993771d9b3f24a8250bbca6b8251cd202002d1cd202003801454e425332ba0157080712530a140d879928f71592a965cf1d6d8ea67625f1f86a7112140d879928f71592a965cf1d6d8ea67625f1f86a711a140d879928f71592a965cf1d6d8ea67625f1f86a71256e2a02002d6e2a0200380145464a5345ba0157080b12530a140d85193bd515ceb8927c1d1a03df9425f38b763b12140d85193bd515ceb8927c1d1a03df9425f38b763b1a140d85193bd515ceb8927c1d1a03df9425f38b763b25f31303002df313030038014549303132ba0157080e12530a140db72a67cd159a08b3281d0514278025178df53712140db72a67cd159a08b3281d0514278025178df5371a140db72a67cd159a08b3281d0514278025178df53725c6e702002dc6e7020038014549305331ba0157080f12530a140d947c949e1543ffe2001d8fd468b0251b968b9c12140d947c949e1543ffe2001d8fd468b0251b968b9c1a140d947c949e1543ffe2001d8fd468b0251b968b9c253e8100002d3e8100003801454c544339ba0157081212530a140de98403041546ced4b11d88eff46e25c337afe812140de98403041546ced4b11d88eff46e25c337afe81a140de98403041546ced4b11d88eff46e25c337afe825c9be01002dc9be01003801453555573800000000000000050000000200000003f100000001000001a83e6f930f00000000000d2a69693d2d313b2a626c3d2d31000003f1000003f10000000000000000000003f1";

		private static FaolanStream Body(string captured)
		{
			return new FaolanStream(Convert.FromHexString(captured)[8..]);
		}

		private static DatabaseRepository Repository()
		{
			return new DatabaseRepository(new TestDb.ContextFactory(TestDb.ReadOnly(TestDb.GameDatabase)));
		}

		// The player beside Nadini on night Tortage, as in the capture (1.4 units from her).
		private static (WorldSimulation Sim, RecordingNetworkClient Client, WorldEntity Player) World()
		{
			var sim = TestWorld.Simulation();
			var client = new RecordingNetworkClient(Player);
			var player = new WorldEntity(Player, Scene.MapId, true, "Player", client);
			sim.Players[client] = player;
			sim.World.Place(player, Scene.MapId, new Vector3(1028.284f, 161.18f, 670.104f), Quaternion.Identity);
			return (sim, client, player);
		}

		private static WorldEntity PlaceNadini(WorldSimulation sim, WorldEntity player)
		{
			var actor = Scene.Actors.Single();
			var nadini = WorldEntity.ForNpc(Nadini, Scene.MapId, actor.SpawnPosition, new Quaternion(0f, 0.649448f, 0f, 0.760406f), "Nadini", null, actor.NpcTemplateId);
			nadini.InstanceId = player.InstanceId;
			sim.World.ZoneForEntity(player).Add(nadini);
			player.Knowledge.Known.Add(Nadini);
			return nadini;
		}

		// Nadini's screen 3331887555 on the player's display: "What do the gods whisper, prophetess?" | "Goodbye!".
		private static void InDialogue(RecordingNetworkClient client)
		{
			client.Session.ConversationNodeId = 3331887555;
			client.Session.ConversationNpcHandle = Nadini;
			client.Session.ConversationNpcName = "Nadini";
			client.Session.ConversationOptions = [5654, 0];
		}

		private static async Task Until(Func<bool> condition)
		{
			var clock = Stopwatch.StartNew();
			while (!condition())
			{
				Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), "timed out waiting for the scene");
				await Task.Delay(10, TestContext.Current.CancellationToken);
			}
		}

		private static T Action<T>(string? cue, float at) where T : SceneAction
		{
			return Scene.Steps.Where(s => s.Cue == cue && s.AtSeconds == at).Select(s => s.Action).OfType<T>().Single();
		}

		private static string Hex(byte[] record)
		{
			return Convert.ToHexStringLower(record);
		}
	}
}
