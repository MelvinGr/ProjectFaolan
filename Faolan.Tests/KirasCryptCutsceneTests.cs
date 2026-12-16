using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.Dialogue;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Progression;
using Faolan.GameServer.Scripting;
using Faolan.GameServer.World;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Faolan.Tests
{
	// Kira's Crypt: every record the scene sends, byte-exact, built from what `QuestCutsceneCatalog` holds. Quest 10223 in a
	// level 21-22 barbarian capture, frames 63748-63861, the only capture of the scene. The handles and counters are that
	// capture's: the player 0x0131B54F, Raboz 0xF032, Glath-Gorleg 0xF0DE, the crypt 0x2BDF, game action instance 0x4546.
	public class KirasCryptCutsceneTests
	{
		private const uint Player = 0x0131B54F;
		private const uint Raboz = 0xF032;
		private const uint Demon = 0xF0DE;
		private const uint Crypt = 0x2BDF;

		private static QuestCutscene Scene => QuestCutsceneCatalog.Scenes[317];

		// f63750 - the line's scry event, framed on Raboz and naming the player.
		[Fact]
		public void TheScryEvent_MatchesTheCapture()
		{
			const string retail = "f508f4c10000c3500000f03200000007e20000cff900004546000000040000000000000001000000000000000100000000000743757448616e64000001060000c3500131b54f0000000000";
			Assert.Equal(retail, Hex(QuestCutsceneService.BuildScryEvent(Raboz, Player, Scene.Dialogue!.EventString, 0x4546)));

			var list = GameActionListCodec.Parse(Convert.FromHexString(retail));
			Assert.Equal(new ScryEventAction("CutHand", ScryEventActionCodec.CapturedKey39, 0xC350, Player), ScryEventActionCodec.Parse(list.ActionTail));
			Assert.Equal(ScryEventActionCodec.TypeId, list.DynelHandle);
		}

		// f63751 - Raboz gives his hand: BccAction 41413, his second record.
		[Fact]
		public void RabozGivesHisHand_MatchesTheCapture()
		{
			var hand = Action<SceneBehavior>(null, 0f);
			Assert.Equal("642cd3d60000c3500000f0320004000000070000000a08c5c302180228183000", Hex(QuestCutsceneService.BuildBehavior(Raboz, hand.BehaviorId, 2)));
		}

		// f63763 - the client script group, alone.
		[Fact]
		public void TheScriptGroup_MatchesTheCapture()
		{
			var group = Action<SceneStartScriptGroup>(null, 0.12f);
			Assert.Equal(QuestCutsceneCatalog.KirasCryptScriptGroup, group.GroupId);
			Assert.Equal("a36d3b740000c3500131b54f000000000f0805100018caba8701320408001000", Hex(ScryScriptCodec.Build(Player, group.GroupId * 2)));
		}

		// f63778 - the camera takes over: the player stopped where they stand, and their transition 71477.
		[Fact]
		public void ThePlayerStopAndTransition_MatchTheCapture()
		{
			var at = new Vector3(F("4379bdab"), F("413d3334"), F("4354b1a3"));
			var facing = new Quaternion(0f, F("bf7fdf61"), 0f, F("3d01394b"));
			Assert.Equal("d751ebb40000c3500131b54f004379bdab413d33344354b1a300000000bf7fdf61000000003d01394b", Hex(StopCodec.Build(Player, at, facing)));

			var transition = Action<ScenePlayerBoundTransition>(QuestCutsceneCatalog.CinematicEnterCue, 0.31f);
			Assert.Equal("642cd3d60000c3500131b54f0004000000010000000c08b5ae04180328183000600a0000000100000048000000000000000000000000",
				Hex(BehaviorControlCenterCodec.Build(SceneBehaviors.Transition(Player, transition.BehaviorId, 3, transition.ActivationTime, transition.BoundA, transition.BoundB))));
		}

		// f63782 and f63793 - Raboz walks to the crypt door and turns to it.
		[Fact]
		public void RabozsWalkAndTurn_MatchTheCapture()
		{
			Assert.Equal("96c467400000c3500000f0320000437969fc413d3334435341cb0401000201010000000002437969fc413d3334435341cb437a7333413d3334434c66660040ddea21" +
				"000000000000000000000000437969fc413d3334435341cb02437a7333413d3334434c6666000000003f7ffd6100000000bc0f08460001",
				Hex(QuestCutsceneService.BuildWalk(Raboz, Action<SceneWalk>(QuestCutsceneCatalog.CinematicEnterCue, 0.92f))));

			var face = Action<SceneFace>(QuestCutsceneCatalog.CinematicEnterCue, 4.18f);
			Assert.Equal("96c467400000c3500000f0320000437a7333413d3334434c666602437a7333413d3334434c666600000000bf7ffb45000000003c44d2580000",
				Hex(MoveTaskCodec.Build(new MoveTaskIIR(Raboz, face.Position, MoveTaskNodes.Rotate(face.Position, face.Facing)))));
		}

		// f63793, f63824, f63844 - the three script messages.
		[Fact]
		public void TheScriptMessages_MatchTheCapture()
		{
			var messages = Scene.Steps.Select(s => s.Action).OfType<SceneMessage>().Select(m => m.Text).ToList();
			Assert.Equal(["RabozCamera1", "RabozCamera2", "CryptDone"], messages);
			Assert.Equal("a36d3b740000c3500131b54f000000001c080510021800220c5261626f7a43616d657261312a00320408001000", Hex(ScryScriptCodec.Build(Player, messages[0])));
			Assert.Equal("a36d3b740000c3500131b54f000000001c080510021800220c5261626f7a43616d657261322a00320408001000", Hex(ScryScriptCodec.Build(Player, messages[1])));
			Assert.Equal("a36d3b740000c3500131b54f00000000190805100218002209437279707444" + "6f6e652a00320408001000", Hex(ScryScriptCodec.Build(Player, messages[2])));
		}

		// f63793 and f63824 - Raboz's held emotes, his third and fourth records.
		[Fact]
		public void RabozsEmotes_MatchTheCapture()
		{
			var emotes = Scene.Steps.Select(s => s.Action).OfType<SceneHeldEmote>().ToList();
			Assert.Equal([42095u, 44659u], emotes.Select(e => e.AnimationId));
			Assert.Equal("642cd3d60000c3500000f0320004000000050000000a08efc802180328183000", Hex(BehaviorControlCenterCodec.Build(SceneBehaviors.EmoteHeld(Raboz, emotes[0].AnimationId, 3))));
			Assert.Equal("642cd3d60000c3500000f0320004000000050000000a08f3dc02180428183000", Hex(BehaviorControlCenterCodec.Build(SceneBehaviors.EmoteHeld(Raboz, emotes[1].AnimationId, 4))));
		}

		// f63797 and f63825 - the crypt opens and its collision goes; f63825 - Raboz left on 1 health.
		[Fact]
		public void TheCryptAndRabozsHealth_MatchTheCapture()
		{
			var open = Action<SceneObjectAnimation>(QuestCutsceneCatalog.CinematicEnterCue, 6.19f);
			var collision = Action<SceneObjectCollision>(QuestCutsceneCatalog.CinematicEnterCue, 18.21f);
			var simpleDynel = (uint)Faolan.Core.Enums.IirTypes.SimpleDynelFullUpdateIIR;
			Assert.Equal("e7f4f8f80000c87800002bdf0000000000000b6f626a6563745f6f70656e", Hex(QuestCutsceneService.BuildObjectAnimation(Crypt, simpleDynel, open.Animation)));
			Assert.Equal("e7f4f8f80000c87800002bdf000000000500000000", Hex(QuestCutsceneService.BuildObjectCollision(Crypt, simpleDynel, collision.KdTree)));

			var health = Action<SceneHealth>(QuestCutsceneCatalog.CinematicEnterCue, 18.21f);
			Assert.Equal("96b8dc590000c3500000f03200000000010000001b00000001", Hex(QuestCutsceneService.BuildHealth(Raboz, health.Health)));
		}

		// f63832-f63837 - Glath-Gorleg runs out, arrives, looks at Raboz, closes on him and swings.
		[Fact]
		public void TheDemonsAttack_MatchesTheCapture()
		{
			const string enter = QuestCutsceneCatalog.CinematicEnterCue;
			Assert.Equal("642cd3d60000c3500000f0de0004000000070000000a08d98401180228183000",
				Hex(QuestCutsceneService.BuildBehavior(Demon, Action<SceneBehavior>(enter, 19.21f).BehaviorId, 2)));
			Assert.Equal("96c467400000c3500000f0de0000437a14b5413d3334434054d20401000201010000000002437a14b5413d3334434054d243782b8e413d3334434a4165004121b3c4" +
				"000000000000000000000000437a14b5413d3334434054d20001", Hex(QuestCutsceneService.BuildWalk(Demon, Action<SceneWalk>(enter, 19.22f))));

			var transition = Action<SceneTransition>(enter, 21.27f);
			Assert.Equal("642cd3d60000c3500000f0de0004000000010000000a08ee83011803281830000000000400000001000000000000000000000000",
				Hex(BehaviorControlCenterCodec.Build(SceneBehaviors.Transition(Demon, transition.BehaviorId, 3, transition.ActivationTime, transition.BoundA, transition.BoundB))));

			Assert.Equal("0d1556950000c3500000f0de000000c3500000f0320000000000000002", Hex(QuestCutsceneService.BuildLookAt(Demon, Raboz)));
			var demonStand = Action<SceneWalk>(enter, 19.22f).Legs[^1].Points[^1];
			Assert.Equal("96c467400000c3500000f0de000043782b8e413d3334434a4165080000c3500000f03201000000000000000000", Hex(QuestCutsceneService.BuildApproach(Demon, demonStand, Raboz)));
			Assert.Equal("642cd3d60000c3500000f0de000400000011000000180890fa0b180428183000520808d0860310b2e00358546030000000000000000000000001000000000000000000" +
				"000000000000000000000000000000000000010000c3500000f0320000000006000000ca000000160000000300000000000000030000000000000000",
				Hex(QuestCutsceneService.BuildSwing(Demon, Raboz, Action<SceneSwing>(enter, 21.28f), 4)));

			// f63839 - Raboz turns to his attacker.
			Assert.Equal("0d1556950000c3500000f032000000c3500000f0de0000000000000002", Hex(QuestCutsceneService.BuildLookAt(Raboz, Demon)));
		}

		// f63860 - Raboz dies by script: the held emote cut off, the target dropped, the stop, the death (41877 at 2.40 s).
		[Fact]
		public void RabozsDeath_MatchesTheCapture()
		{
			var death = Action<SceneScriptedDeath>(QuestCutsceneCatalog.CinematicLeaveCue, 0.94f);
			Assert.Equal("642cd3d60000c3500000f0320007000000050000001008f3dc02180420e9d19dec03281c3000",
				Hex(BehaviorControlCenterCodec.Build(SceneBehaviors.EmoteAbort(Raboz, 44659, 4, death.AbortAnimRandom))));
			Assert.Equal("0d1556950000c3500000f0320000000000000000000000000200000002", Hex(QuestCutsceneService.BuildLookAt(Raboz, 0)));
			Assert.Equal("96c467400000c3500000f0320000437a7333413d3334434c666606", Hex(MoveTaskCodec.Build(DeathSequence.Pose(Raboz, new Vector3(250.45f, 11.825001f, 204.4f)))));
			Assert.Equal("642cd3d60000c3500000f03200040000001f0000000d0895c70218052808300060f001",
				Hex(QuestCutsceneService.BuildScriptedDeath(Raboz, DeathSequence.HumanoidDeathBehaviorId, 5, 240)));
		}

		// The scene starts on the line, not a question; the camera's two transitions cue the rest, each with a fallback;
		// the demon is let go before the end, and Raboz dies.
		[Fact]
		public void TheScene_IsWhole()
		{
			Assert.Equal(new SceneDialogueLine(5102, 15532, "CutHand"), Scene.Dialogue);
			Assert.Equal(10223u, Scene.QuestId);
			Assert.Equal([QuestCutsceneCatalog.CinematicEnterCue, QuestCutsceneCatalog.CinematicLeaveCue], Scene.Cues);
			Assert.Equal(Scene, QuestCutsceneCatalog.ForDialogue(5102, [15532u]));
			Assert.Null(QuestCutsceneCatalog.ForDialogue(5102, [15531u]));
			Assert.Single(Scene.Steps, s => s.Action is SceneFallbackCue { Cue: QuestCutsceneCatalog.CinematicEnterCue } && s.Cue == null);
			Assert.Single(Scene.Steps, s => s.Action is SceneFallbackCue { Cue: QuestCutsceneCatalog.CinematicLeaveCue } && s.Cue == QuestCutsceneCatalog.CinematicEnterCue);
			Assert.Single(Scene.Steps, s => s.Action is SceneCloseDialogue && s.Cue == QuestCutsceneCatalog.CinematicEnterCue);
			Assert.Single(Scene.Steps, s => s.Action is SceneReleaseHostile { Actor: "GlathGorleg" });
			Assert.Single(Scene.Steps, s => s.Action is SceneScriptedDeath { Actor: "Raboz" });
			var end = Scene.Steps.Single(s => s.Action is SceneEnd);
			Assert.True(Scene.Steps.Where(s => s.Action is SceneReleaseHostile or SceneScriptedDeath).All(s => s.Cue == end.Cue && s.AtSeconds < end.AtSeconds));
			Assert.False(QuestCutsceneCatalog.IsCinematicCue("RabozCamera1"));
		}

		// The demon is hidden from a viewer until they have solved goal 317, and the gate is the demon's placement alone.
		[Fact]
		public void TheDemon_ShowsFromTheGoal()
		{
			var spot = Scene.Actors.Single(a => a.ShowsFromGoal);
			Assert.Equal(317u, QuestCutsceneCatalog.RevealingGoal(4565, 5101, spot.SpawnPosition, QuestCutsceneService.ActorMatchRadius));
			Assert.Null(QuestCutsceneCatalog.RevealingGoal(4565, 5101, spot.SpawnPosition + new Vector3(10f, 0f, 0f), QuestCutsceneService.ActorMatchRadius));
			Assert.Null(QuestCutsceneCatalog.RevealingGoal(4565, 5102, Scene.Actors[0].SpawnPosition, QuestCutsceneService.ActorMatchRadius));

			var viewer = new WorldEntity(Player, 4565, true, "Viewer", null!);
			viewer.Knowledge.ActiveQuestIds.Add(10223);
			var demon = new WorldEntity(Demon, 4565, false, "Glath-Gorleg", null!) { GateQuestIds = [10223], ShowFromGoalId = 317 };
			Assert.False(demon.IsVisibleTo(viewer));

			viewer.Knowledge.SolvedSceneGoalIds.Add(317);
			Assert.True(demon.IsVisibleTo(viewer));

			viewer.Knowledge.ActiveQuestIds.Clear();
			Assert.False(demon.IsVisibleTo(viewer));
		}

		// The scene's cast and its crypt are the seed's: Raboz and Glath-Gorleg on their placements on map 4565, staged
		// for the quest, and the crypt a simple dynel there.
		[Fact]
		public async Task TheScenesCastAndCrypt_AreTheSeeds()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;
			var spawns = await db.NpcSpawns.Where(s => s.MapId == Scene.MapId).ToListAsync(ct);
			foreach (var actor in Scene.Actors)
			{
				var spawn = spawns.Where(s => s.NpcTemplateId == actor.NpcTemplateId).MinBy(s => Vector3.Distance(new Vector3(s.PositionX, s.PositionY, s.PositionZ), actor.SpawnPosition));
				Assert.NotNull(spawn);
				Assert.True(Vector3.Distance(new Vector3(spawn.PositionX, spawn.PositionY, spawn.PositionZ), actor.SpawnPosition) < QuestCutsceneService.ActorMatchRadius,
					$"{actor.Key}'s nearest placement {spawn.Id} is off its spot");
				Assert.Equal(10223u, spawn.ShowWhileQuestId);
			}

			var cryptId = Action<SceneObjectAnimation>(QuestCutsceneCatalog.CinematicEnterCue, 6.19f).WorldObjectId;
			var crypt = await db.WorldObjects.SingleAsync(o => o.Id == cryptId, ct);
			Assert.Equal(Scene.MapId, crypt.MapId);
			Assert.Equal(0xC878u, WorldObjectColumns.TypeTagForClass(crypt.SubOpcode));
		}

		private static T Action<T>(string? cue, float at) where T : SceneAction
		{
			return Scene.Steps.Where(s => s.Cue == cue && s.AtSeconds == at).Select(s => s.Action).OfType<T>().Single();
		}

		private static float F(string hex) => BinaryPrimitives.ReadSingleBigEndian(Convert.FromHexString(hex));

		private static string Hex(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();
	}
}
