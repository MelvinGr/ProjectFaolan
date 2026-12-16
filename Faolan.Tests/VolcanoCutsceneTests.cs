using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core;
using Faolan.Core.Database;
using Faolan.Core.Network.Codecs.Dialogue;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Protobuf;
using Faolan.Core.Progression;
using Faolan.GameServer.Scripting;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	// For the King's volcano scene: every record it sends, byte-exact, built from what `QuestCutsceneCatalog` holds, and
	// the scene run live through `QuestCutsceneService` from the question through Play and through Skip. "Replace virgin
	// blood with Casilda's" in a level 20-21 barbarian capture, frames 101208-102454. The handles are that capture's: the
	// player 0x0131B54F and Mithrelle 0x00012F7D; the player's behaviour commands there were numbered 210-214.
	public class VolcanoCutsceneTests
	{
		private const uint Player = 0x0131B54F;
		private const uint Mithrelle = 0x00012F7D;

		private static QuestCutscene Scene => QuestCutsceneCatalog.Scenes[3758];

		// f101217 - the question, asked on the use of the blood supply, and its id pair the answer echoes (f101218).
		private const string Question =
			"a36d3b740000c3500131b54f00000000ab0805100618002296013c72656d6f7465666f726d617420746f6b656e3d22706c61796f72736b6970283238" +
			"297c6172746966616374757365642833297c546865566f6c63616e6f436f6e74726f6c6c536372697074222063617465676f72793d22353030323322" +
			"206b65793d22354150236a69692d316b32663725404f66325f6122206b6e75626f743d22302220203e3c2f72656d6f7465666f726d61743e2a003208" +
			"08b3ea3710d3bc79";

		// The c2s Play answer (f101218) and the cue "SecondEruption" (f102341), as the listener hands them on: from the
		// entity class on.
		private const string PlayAnswer = "0000c3500131b54f0000000010080510081800320808b3ea3710d3bc79";
		private const string SecondEruptionCue = "0000c3500131b54f0000000023080510021800220e5365636f6e644572757074696f6e2a00320908d0860310cfeac609";

		// f101476-f102454 - the fourteen particle effects, in the order the scene plays them, instance ids 0x2548-0x2555.
		private static readonly string[] Particles =
		[
			"f508f4c10000c3500131b54f00000007e20000cff600002548000000040000000000000001000000000000000100000000001a7370656369616c5f76" +
			"6f6c63616e6f5f65727570745f6c6f6f7000000000000000000000badb0000afaa000089d60000000000",
			"f508f4c10000c3500131b54f00000007e20000cff6000025490000000400000000000000010000000000000001000000000028656e7669726f6e5f76" +
			"6f6c63616e6f5f6572757074696f6e312e7061727469636c6565666665637400000000000000000000e1d300008c9400009bd80000000000",
			"f508f4c10000c3500131b54f00000007e20000cff60000254a0000000400000000000000010000000000000001000000000028656e7669726f6e5f76" +
			"6f6c63616e6f5f6572757074696f6e322e7061727469636c6565666665637400000000000000000000de9d00008c7100009e0b0000000000",
			"f508f4c10000c3500131b54f00000007e20000cff60000254b0000000400000000000000010000000000000001000000000028656e7669726f6e5f76" +
			"6f6c63616e6f5f6572757074696f6e332e7061727469636c6565666665637400000000000000000000db7b00008c3100009d520000000000",
			"f508f4c10000c3500131b54f00000007e20000cff60000254c0000000400000000000000010000000000000001000000000028656e7669726f6e5f76" +
			"6f6c63616e6f5f6572757074696f6e342e7061727469636c6565666665637400000000000000000000d7e5000089b30000a2df0000000000",
			"f508f4c10000c3500131b54f00000007e20000cff60000254d0000000400000000000000010000000000000001000000000028656e7669726f6e5f76" +
			"6f6c63616e6f5f6572757074696f6e312e7061727469636c6565666665637400000000000000000000e1d300008c9400009bd80000000000",
			"f508f4c10000c3500131b54f00000007e20000cff60000254e0000000400000000000000010000000000000001000000000028656e7669726f6e5f76" +
			"6f6c63616e6f5f6572757074696f6e322e7061727469636c6565666665637400000000000000000000de6c00008cf6000099a50000000000",
			"f508f4c10000c3500131b54f00000007e20000cff60000254f0000000400000000000000010000000000000001000000000028656e7669726f6e5f76" +
			"6f6c63616e6f5f6572757074696f6e332e7061727469636c6565666665637400000000000000000000dab000008f2c0000953a0000000000",
			"f508f4c10000c3500131b54f00000007e20000cff6000025500000000400000000000000010000000000000001000000000028656e7669726f6e5f76" +
			"6f6c63616e6f5f6572757074696f6e342e7061727469636c6565666665637400000000000000000000d5b000009b1c00008bbe0000000000",
			"f508f4c10000c3500131b54f00000007e20000cff600002551000000040000000000000001000000000000000100000000001b7370656369616c5f76" +
			"6f6c63616e6f5f65727570745f6c6f6f703200000000000000000000c8ce0000a82600008bdb0000000000",
			"f508f4c10000c3500131b54f00000007e20000cff60000255200000004000000000000000100000000000000010000000000197370656369616c5f76" +
			"6f6c63616e6f5f65727570745f62696700000000000000000000c8ce0000a82600008bdb0000000000",
			"f508f4c10000c3500131b54f00000007e20000cff60000255300000004000000000000000100000000000000010000000000257370656369616c5f76" +
			"6f6c63616e6f5f6d6574656f722e7061727469636c6565666665637400000000000000000000d3c000008a860000a3b50000000000",
			"f508f4c10000c3500131b54f00000007e20000cff60000255400000004000000000000000100000000000000010000000000257370656369616c5f76" +
			"6f6c63616e6f5f6d6574656f722e7061727469636c6565666665637400000000000000000000d14d000088000000a79a0000000000",
			"f508f4c10000c3500131b54f00000007e20000cff60000255500000004000000000000000100000000000000010000000000257370656369616c5f76" +
			"6f6c63616e6f5f6d6574656f722e7061727469636c6565666665637400000000000000000000d34f0000843c0000af030000000000"
		];

		[Fact]
		public void TheQuestion_MatchesTheCapture()
		{
			Assert.Equal(Question, Hex(QuestCutsceneService.BuildQuestion(Player, Scene)));
		}

		// f90827 (and f78117 of a level 1-10 capture, the same bytes): the volcano's zone script group, started in the world
		// entry stream. The scene's Play answer hands to it, so without it the question is asked and nothing plays.
		// f101425: Mithrelle's VisualLocation at the altar, 9.891 s after "AltarDance".
		[Fact]
		public void MithrellesVisualLocation_MatchesTheCapture()
		{
			var step = Assert.Single(Scene.Steps, s => s.Action is SceneVisualLocation);
			Assert.Equal("AltarDance", step.Cue);
			Assert.Equal(9.891f, step.AtSeconds);
			Assert.Equal(
				"f508f4c10000c35000012f7d00000007e20000cfec000000000000000400000000000000010000000000000001000000090000000100042652000000000000000000002580ffffffce0000004b00000014000002bc0000000000",
				Hex(QuestCutsceneService.BuildVisualLocation(Mithrelle, (SceneVisualLocation)step.Action)));
		}

		[Fact]
		public void TheVolcanoEntryGroup_MatchesTheCapture()
		{
			Assert.Equal(222039u, MapEntryScriptGroups.ForMap(4015));
			Assert.Null(MapEntryScriptGroups.ForMap(4010));
			Assert.Equal("a36d3b740000c3500131b54f000000000e0805100018ae8d1b320408001000", Hex(QuestCutsceneService.BuildScriptGroupStart(Player, 222039u)));
		}

		// f101220, f101221, f101223 - the answer: the stance transition, Mount 0, and the transition's substate left.
		[Fact]
		public void TheAnswersRecords_MatchTheCapture()
		{
			var transition = Single<ScenePlayerTransition>(null);
			Assert.Equal("642cd3d60000c3500131b54f0004000000010000000f0882fe0218d20128183000582360350000000100000004000000000000000000000000",
				Hex(QuestCutsceneService.BuildPlayerTransition(Player, transition, 210)));
			Assert.Equal("96b8dc590000c3500131b54f0000000001000000ba00000000", Hex(QuestCutsceneService.BuildDismount(Player)));
			Assert.Equal("642cd3d60000c3500131b54f000c0000003c", Hex(QuestCutsceneService.BuildLeaveSubstate(Player, Single<ScenePlayerLeaveSubstate>(null).SubstateId)));
		}

		// f101237, f101300 - the player set on the scene's spot, then on the step aside they hide on.
		[Fact]
		public void ThePlayersSetPos_MatchTheCapture()
		{
			var setPos = Scene.Steps.Select(s => s.Action).OfType<ScenePlayerSetPos>().ToList();
			Assert.Equal(2, setPos.Count);
			Assert.Equal("04b80b240000c3500131b54f004406478443b4278b43cb539a00000000bf7c74da000000003e29c99500",
				Hex(SetPosCodec.Build(Player, setPos[0].Position, setPos[0].Facing)));
			Assert.Equal("04b80b240000c3500131b54f0044067f0c43b4252e43cb944b00000000bf7584a1000000003e91023700",
				Hex(SetPosCodec.Build(Player, setPos[1].Position, setPos[1].Facing)));
		}

		// f101346, f101391 - Mithrelle set down where she takes the blood, and at the altar.
		[Fact]
		public void MithrellesSetPos_MatchTheCapture()
		{
			var setPos = Scene.Steps.Select(s => s.Action).OfType<SceneSetPos>().ToList();
			Assert.Equal(2, setPos.Count);
			Assert.All(setPos, s => Assert.Equal("Mithrelle", s.Actor));
			Assert.Equal("04b80b240000c35000012f7d00440608c543b4540043c9ced9000000003e0fa474000000003f7d780300",
				Hex(SetPosCodec.Build(Mithrelle, setPos[0].Position, setPos[0].Facing)));
			Assert.Equal("04b80b240000c35000012f7d00440ef33343c1531343b9999a0000000000000000000000003f80000000",
				Hex(SetPosCodec.Build(Mithrelle, setPos[1].Position, setPos[1].Facing)));
		}

		// f101237, f101300, f101346 - the script messages: PlayerSwitch, PlayerHide handing over Mithrelle, MithrelleTake.
		[Fact]
		public void TheScriptMessages_MatchTheCapture()
		{
			Assert.Equal("a36d3b740000c3500131b54f000000001c080510021800220c506c617965725377697463682a00320408001000",
				Hex(ScryScriptCodec.Build(Player, Single<SceneMessage>(null).Text)));
			var hide = Single<SceneActorMessage>("GoHide");
			Assert.Equal("Mithrelle", hide.Actor);
			Assert.Equal("a36d3b740000c3500131b54f000000001e080510021800220a506c61796572486964652a00320808d0860310fdde04",
				Hex(QuestCutsceneService.BuildActorMessage(Player, hide.Text, Mithrelle)));
			Assert.Equal("a36d3b740000c3500131b54f000000001d080510021800220d4d69746872656c6c6554616b652a00320408001000",
				Hex(ScryScriptCodec.Build(Player, Single<SceneMessage>("GoHide").Text)));
		}

		// f101294, f101300, f102407, f102446 - the player's two behaviours, twice, numbered on from the transition.
		[Fact]
		public void ThePlayersBehaviours_MatchTheCapture()
		{
			var behaviours = Scene.Steps.Where(s => s.Action is ScenePlayerBehavior).Select(s => ((ScenePlayerBehavior)s.Action).BehaviorId).ToList();
			Assert.Equal([41413u, 41414u, 41413u, 41414u], behaviours);
			Assert.Equal("642cd3d60000c3500131b54f0004000000070000000b08c5c30218d30128183000", Hex(QuestCutsceneService.BuildBehavior(Player, behaviours[0], 211)));
			Assert.Equal("642cd3d60000c3500131b54f0004000000070000000b08c6c30218d40128183000", Hex(QuestCutsceneService.BuildBehavior(Player, behaviours[1], 212)));
			Assert.Equal("642cd3d60000c3500131b54f0004000000070000000b08c5c30218d50128183000", Hex(QuestCutsceneService.BuildBehavior(Player, behaviours[2], 213)));
			Assert.Equal("642cd3d60000c3500131b54f0004000000070000000b08c6c30218d60128183000", Hex(QuestCutsceneService.BuildBehavior(Player, behaviours[3], 214)));
		}

		// f101294, f101339, f101363 - Mithrelle's three walks: two legs down to the supply, one to the spot ending in a
		// turn, and the lone leg back up, which goes out as the path itself.
		[Fact]
		public void MithrellesWalks_MatchTheCapture()
		{
			var walks = Scene.Steps.Select(s => s.Action).OfType<SceneWalk>().ToList();
			Assert.Equal(3, walks.Count);
			Assert.Equal("96c467400000c35000012f7d0000440b165643b7773e43c5e1060401000201010000000002440b165643b7773e43c5e106440a168743b7710243c61ccd" +
				"004080c8a9000000000000000000000000440b165643b7773e43c5e10601010000000003440a168743b7b99a43c61ccd44079e3543b47dd343c5d375" +
				"4406647b43b47dd343c88bc700413e2688000000000000000000000000440a168743b7b99a43c61ccd", Hex(QuestCutsceneService.BuildWalk(Mithrelle, walks[0])));
			Assert.Equal("96c467400000c35000012f7d00004406647b43b4540043c88bc704010002010100000000024406647b43b4540043c88bc7440608c543b4540043c9ced9" +
				"004039c0fe0000000000000000000000004406647b43b4540043c88bc702440608c543b4540043c9ced900000000bd442203000000003f7fb4d50001",
				Hex(QuestCutsceneService.BuildWalk(Mithrelle, walks[1])));
			Assert.Equal("96c467400000c35000012f7d0000440608c543b4540043c9ced901010000000005440608c543b4540043c9ced94408c00043b5b44943c500004409a000" +
				"43b7120243c50000440a500043b7730343c56000440b165643b7773e43c5e10600416c7b64000000000000000000000000440608c543b4540043c9ced9",
				Hex(QuestCutsceneService.BuildWalk(Mithrelle, walks[2])));
		}

		// f101295, f102446 - the player's two walks: the step aside ending in a turn, and the stagger off as a lone leg.
		[Fact]
		public void ThePlayersWalks_MatchTheCapture()
		{
			var walks = Scene.Steps.Select(s => s.Action).OfType<ScenePlayerWalk>().Select(w => new SceneWalk("", w.Legs, w.Then)).ToList();
			Assert.Equal(2, walks.Count);
			Assert.Equal("96c467400000c3500131b54f00004406478443b4278b43cb539a04010002010100000000024406478443b4278b43cb539a44067f0c43b4252e43cb944b" +
				"003f808d260000000000000000000000004406478443b4278b43cb539a0244067f0c43b4252e43cb944b00000000bf618f2e000000003ef2261c0001",
				Hex(QuestCutsceneService.BuildWalk(Player, walks[0])));
			Assert.Equal("96c467400000c3500131b54f000044067f0c43b4252e43cb944b0101000000000244067f0c43b4252e43cb944b4406bca643b4205243cd40ef00405f02c9" +
				"00000000000000000000000044067f0c43b4252e43cb944b", Hex(QuestCutsceneService.BuildWalk(Player, walks[1])));
		}

		// f101389, f102344 - Mithrelle stopped on her way back, and quit on the second eruption.
		[Fact]
		public void MithrellesStopAndQuit_MatchTheCapture()
		{
			var stop = Single<SceneStop>("AltarDance");
			Assert.Equal("d751ebb40000c35000012f7d00440774d743b4523e43c72fda000000003f6a2374000000003ecf0739", Hex(StopCodec.Build(Mithrelle, stop.Position, stop.Facing)));
			Assert.Equal("Mithrelle", Single<SceneQuit>("SecondEruption").Actor);
			Assert.Equal("04b82b2d0000c35000012f7d0101f6cb2b", Hex(N3ToClientQuitCodec.Build(Mithrelle, 0x01F6CB2B)));
		}

		// f101476-f102454 - every particle effect, byte-exact, and every captured tail round-trips through the codec.
		[Fact]
		public void TheParticles_MatchTheCapture()
		{
			var particles = Scene.Steps.Select(s => s.Action).OfType<SceneParticle>().ToList();
			Assert.Equal(Particles.Length, particles.Count);
			for (var i = 0; i < particles.Count; i++)
			{
				Assert.Equal(Particles[i], Hex(QuestCutsceneService.BuildParticle(Player, particles[i], 0x2548u + (uint)i)));

				var list = GameActionListCodec.Parse(Convert.FromHexString(Particles[i]));
				Assert.True(list.IsParticleEffectAction);
				var action = StartParticleEffectActionCodec.Parse(list.ActionTail);
				Assert.Equal(particles[i].Effect, action.Effect);
				Assert.Equal(list.ActionTail, StartParticleEffectActionCodec.Build(action));
			}
		}

		// The scene is asked on the use of the blood supply, plays on the client's eight cues, and ends 7 s after the last.
		[Fact]
		public void TheScene_IsWhole()
		{
			Assert.Equal(2249715934u, Scene.TriggerWorldObjectId);
			Assert.Equal([Scene], QuestCutsceneCatalog.ForUseObject(2249715934));
			Assert.Null(Scene.Trigger);
			Assert.Equal(["GoHide", "MoveBack", "AltarDance", "FirstEruption", "LateralRivers", "UpRiver", "SecondEruption", "DownOnPlayer"], Scene.Cues);
			Assert.Single(Scene.Steps, s => s.Action is SceneEnd && s.Cue == "DownOnPlayer" && s.AtSeconds == 7.0f);
			Assert.DoesNotContain(Scene.Steps, s => s.Action is SceneStartScript);
			Assert.Equal(["Mithrelle"], Scene.Actors.Select(a => a.Key));
		}

		// Mithrelle is the seed's placement on the volcano, on her catalog spot.
		[Fact]
		public async Task TheScenesActor_IsTheSeedsPlacement()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;
			var actor = Scene.Actors.Single();
			var spawn = (await db.NpcSpawns.Where(s => s.MapId == Scene.MapId && s.NpcTemplateId == actor.NpcTemplateId).ToListAsync(ct)).Single();
			Assert.True((new Vector3(spawn.PositionX, spawn.PositionY, spawn.PositionZ) - actor.SpawnPosition).Length() < 0.01f);
		}

		// Live: the question, Play, the answer's beat, then "SecondEruption" - its particles and Mithrelle's quit, after
		// which she is out of the player's view and stays out while the scene holds her.
		[Fact]
		public async Task Play_RunsTheScene()
		{
			var (service, client, mithrelle, player) = Stage();

			Assert.True(await service.TryAsk(client, 3758));
			Assert.Equal(Question, Hex(client.Sent.Single()[^(Question.Length / 2)..]));

			Assert.Equal(3758u, service.OnScript(client, Body(PlayAnswer)));
			Assert.True(client.Session.QuestCutscene!.Playing);
			Assert.True(mithrelle.InScene);
			service.Begin(client);

			await WaitFor(() => Sent(client).Any(h => h.EndsWith("5377697463682a00320408001000")), "PlayerSwitch");
			var sent = Sent(client);
			Assert.Contains(sent, h => h.Contains("0882fe02")); // the transition
			Assert.Contains(sent, h => h.Contains("000000ba00000000")); // Mount 0
			Assert.Contains(sent, h => h.EndsWith("000c0000003c")); // the transition's substate left
			Assert.Contains(sent, h => h.EndsWith("004406478443b4278b43cb539a00000000bf7c74da000000003e29c99500")); // set on the spot

			Assert.Null(service.OnScript(client, Body(SecondEruptionCue)));
			await WaitFor(() => Sent(client).Any(h => h.EndsWith("04b82b2d0000c35000012f7d0101f6cb2b")), "Mithrelle's quit");
			Assert.Contains(Sent(client), h => h.Contains("7370656369616c5f766f6c63616e6f5f65727570745f6269670000")); // erupt_big
			Assert.DoesNotContain(Mithrelle, player.Knowledge.Known);
			Assert.True(mithrelle.SceneQuit);
			Assert.False(mithrelle.IsVisibleTo(player));
		}

		// Live: Skip answers the question, solves the goal, and plays nothing.
		[Fact]
		public async Task Skip_PlaysNothing()
		{
			var (service, client, mithrelle, _) = Stage();
			Assert.True(await service.TryAsk(client, 3758));

			var skip = ScryScriptCodec.Build(Player, "", (uint)ProtoScryScriptIIR.Type.PlayOrSkipResultSkip, f6Field1: Scene.QuestionIdType,
				f6Field2: Scene.QuestionIdInstance);
			Assert.Equal(3758u, service.OnScript(client, Body(Hex(skip[4..]))));
			Assert.Null(client.Session.QuestCutscene);
			Assert.False(mithrelle.InScene);
		}

		// The player on the spot they used the supply from, Mithrelle on her placement in their view.
		private static (QuestCutsceneService Service, RecordingNetworkClient Client, WorldEntity Mithrelle, WorldEntity Player) Stage()
		{
			var sim = TestWorld.Simulation();
			var client = new RecordingNetworkClient(Player);
			var player = new WorldEntity(Player, Scene.MapId, true, "Player", client);
			sim.Players[client] = player;
			var zone = sim.World.Place(player, Scene.MapId, new Vector3(537.11743f, 360.30893f, 406.65314f), Quaternion.Identity);
			zone.PlayfieldToken = 0x01F6CB2B;

			var actor = Scene.Actors.Single();
			var mithrelle = WorldEntity.ForNpc(Mithrelle, Scene.MapId, actor.SpawnPosition, Quaternion.Identity, "Mithrelle", templateId: actor.NpcTemplateId);
			sim.World.Place(mithrelle, Scene.MapId, actor.SpawnPosition, Quaternion.Identity);
			player.Knowledge.Known.Add(Mithrelle);
			player.Knowledge.Confirmed.Add(Mithrelle);

			return (new QuestCutsceneService(sim, null!, NullLogger.Instance), client, mithrelle, player);
		}

		private static FaolanStream Body(string hex)
		{
			return new FaolanStream(Convert.FromHexString(hex));
		}

		private static List<string> Sent(RecordingNetworkClient client)
		{
			lock (client.Sent)
				return client.Sent.Select(Hex).ToList();
		}

		private static async Task WaitFor(Func<bool> condition, string what)
		{
			for (var i = 0; i < 100 && !condition(); i++)
				await Task.Delay(50, TestContext.Current.CancellationToken);
			Assert.True(condition(), $"{what} was never sent");
		}

		private static T Single<T>(string? cue) where T : SceneAction
		{
			return Scene.Steps.Where(s => s.Cue == cue).Select(s => s.Action).OfType<T>().Single();
		}

		private static string Hex(byte[] record)
		{
			return Convert.ToHexStringLower(record);
		}
	}
}
