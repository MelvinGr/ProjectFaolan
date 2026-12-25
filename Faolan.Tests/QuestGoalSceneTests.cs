using System;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Tables;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Progression;
using Faolan.GameServer.Combat;
using Faolan.GameServer.Scripting;
using Faolan.GameServer.World;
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

		// Thut-Shotan's goal is a talk with him that waits for "I will not submit to this!" (36831), the one answer of his
		// that grants the successor: a reach of its marker would complete outside the tavern, without the knockout.
		[Fact]
		public async Task ThutShotansGoal_WaitsForTheAnswerThatGrantsTheSuccessor()
		{
			const uint thutShotan = 21903;
			var ct = TestContext.Current.CancellationToken;
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));

			var quest = await db.QuestDefinitions.AsNoTracking().Include(q => q.Goals).SingleAsync(q => q.QuestId == 19439, ct);
			var goal = Assert.Single(quest.Goals);
			Assert.Equal(14166u, goal.GoalId);
			Assert.Equal(QuestGoalType.TalkToNpc, goal.GoalType);
			Assert.Equal(thutShotan, goal.TargetTemplateId);
			Assert.Equal(19440u, quest.NextQuestId);

			// Both answers of the one screen grant it: one capture takes each.
			var grants = await db.ConversationEdges.AsNoTracking().Include(e => e.From).Where(e => e.GrantQuestId == 19440).ToListAsync(ct);
			Assert.Equal([36825u, 36831u], grants.Select(e => e.OptionId).Order());
			Assert.Equal(thutShotan, Assert.Single(grants.Select(e => e.From!.NpcTemplateId).Distinct()));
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

		// The slave's decapitation, a Halloween capture: the spot, the camera script's start (56163) and stop (56661).
		[Fact]
		public void TheDecapitationScript_IsRetailsBodies()
		{
			var scene = Decapitation;
			Assert.Equal("f508f4c10000c3500131b54f00000007e20000cfed00000000000000040000000000000001000000000000000100000009004cb85f0000000000",
				Hex(QuestGoalSceneService.BuildPlayerScript(Player, scene.PlayerScriptId!.Value)));
			Assert.Equal("f508f4c10000c3500131b54f00000007e20000cfef00000000000000040000000000000001000000000000000100000009004cb85f0000000000",
				Hex(QuestGoalSceneService.BuildStopPlayerScript(Player, scene.PlayerScriptId!.Value)));
		}

		// The slave's run for the far end of the corridor, 2.0 s in: frame 56201.
		[Fact]
		public void TheSlavesRun_IsRetailsBody()
		{
			var run = Decapitation.Beats.Select(b => b.Action).OfType<SceneVictimRun>().Single();
			Assert.Equal(
				"96c467400000c3500002b333000042636477412b4bc742cecda8040100020101000000000242636477412b4bc742cecda8425dab0a412b706042d37a6800402f67e100000000000000000000000042636477412b4bc742cecda801010000000009425dab0a412d197842d37a68425933fc412d197842df5e1142576318412d197842f7c7554256f480412d1978430804cf4256a0c1412d19784319205b426a961b412d1978431ed22142862eb4412d1978431d0ba74291ee67412d1978431fcc6e42928269412d1978432ecab30040c1cc89000000000000000000000000425dab0a412d197842d37a68",
				Hex(QuestCutsceneService.BuildWalk(Slave, new SceneWalk("victim", run.Legs, null))));
		}

		// His death by his own Decapitation, 4.8 s in, frame 56222: his 4605.00 pool five times over, the cast, the pose
		// and the death behaviour (his second queued behaviour, the humanoid death's 2.40 s).
		[Fact]
		public void TheSlavesDeath_IsRetailsBodies()
		{
			var kill = Decapitation.Beats.Select(b => b.Action).OfType<SceneVictimSelfKill>().Single();
			Assert.Equal(
			[
				"e9f241840000c3500002b333000000000000000000000000000000000a0000001b00000002ffdcdddc000000000000c3500002b3330000000100000000003caee400000021000000000000000000000000",
				"f508f4c10000c3500002b33300000007e20000cf3b00000000000000040000000000000001000000000000000100000009003caee40000000000",
				"96c467400000c3500002b33300004257585b412b923842f8b90206",
				"642cd3d60000c3500002b33300040000001f0000000d0895c70218022808300060f001"
			], QuestGoalSceneService.BuildSelfKill(Slave, 460500, kill.SpellId, kill.At, QuestGoalSceneService.CapturedVictimDeathCounter, 41877, 240).Select(Hex));
		}

		// The trap's flash on (frame 56222) and off (56288), on the "XX Coin" dynel 0x92e4.
		[Fact]
		public void TheTrapsFlash_IsRetailsBodies()
		{
			var effect = Decapitation.Beats.Select(b => b.Action).OfType<SceneObjectEffect>().Single();
			Assert.Equal("e7f4f8f80000c878000092e40000000002004ca5ab0000002300000000000000000000000000000000",
				Hex(QuestGoalSceneService.BuildObjectEffect(0xC878, 0x92E4, effect.EffectId, effect.Attractor)));
			Assert.Equal("e7f4f8f80000c878000092e4000000000300000000", Hex(QuestGoalSceneService.BuildObjectEffectStop(0xC878, 0x92E4)));
		}

		// The player put down facing the trap, 5.1 s in: frame 56226. The client resumed from exactly there.
		[Fact]
		public void ThePlayersNewSpot_IsRetailsBody()
		{
			var place = Decapitation.Beats.Select(b => b.Action).OfType<ScenePlacePlayer>().Single();
			Assert.Equal("d751ebb40000c3500131b54f00424671dc412da7f042bdbf56000000003d5ca598000000003f7fa0d8",
				Hex(StopCodec.Build(Player, place.Position, place.Facing)));
		}

		// The spot holds the player's position the server stopped them at and not the one before it, and a spot scene
		// is never played on its goal's later solve.
		[Fact]
		public void TheDecapitationSpot_IsBetweenTheLastTwoPositions()
		{
			Assert.Single(QuestGoalSceneCatalog.AtSpot(3027, new System.Numerics.Vector3(54.57f, 10.74f, 73.02f)));
			Assert.Empty(QuestGoalSceneCatalog.AtSpot(3027, new System.Numerics.Vector3(53.76f, 10.75f, 66.27f)));
			Assert.Empty(QuestGoalSceneCatalog.AtSpot(3026, new System.Numerics.Vector3(54.57f, 10.74f, 73.02f)));
			Assert.Null(QuestGoalSceneCatalog.For(19443, 14171));
		}

		// The trap and the slave the scene acts on are in the shipped seed, the slave within reach of the spot.
		[Fact]
		public async Task TheDecapitationsTrapAndSlave_AreInTheSeed()
		{
			var scene = Decapitation;
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var effect = scene.Beats.Select(b => b.Action).OfType<SceneObjectEffect>().Single();
			var trap = await db.WorldObjects.AsNoTracking().SingleAsync(o => o.Id == effect.WorldObjectId, TestContext.Current.CancellationToken);
			Assert.Equal(("XX Coin", scene.Spot!.MapId), (trap.Name, trap.MapId));

			var spot = scene.Spot.Trigger.Center;
			var slaves = await db.NpcSpawns.AsNoTracking().Where(s => s.MapId == scene.Spot.MapId && s.NpcTemplateId == scene.Victim)
				.ToListAsync(TestContext.Current.CancellationToken);
			Assert.Contains(slaves, s => new System.Numerics.Vector3(s.PositionX, s.PositionY, s.PositionZ) is var at &&
			                             (at - spot).Length() <= QuestGoalSceneService.VictimRange);
		}

		// The slave's corpse leaves no bag, as retail's left none: the corpse sequence skips the drop and keeps the fade
		// and the quit. His respawn clears the mark, so an ordinary kill of him afterwards drops as any other's.
		[Fact]
		public void TheSlavesCorpse_DropsNoLootUntilHeRespawns()
		{
			var slave = WorldEntity.ForNpc(Slave, 3027, Vector3.Zero, Quaternion.Identity, "Slave", EntityVitals.FromMax(4605, 0, 4605));
			var kill = Decapitation.Beats.Select(b => b.Action).OfType<SceneVictimSelfKill>().Single();
			QuestGoalSceneService.MarkScriptedDeath(slave, slave.Vitals!, kill.At, out var pool);

			Assert.Equal((4605u, true, kill.At), (pool, slave.IsDead, slave.Position));
			Assert.Null(slave.TickCorpse(0.1));
			Assert.Equal(CorpseStage.Fade, slave.TickCorpse(WorldEntity.CorpseFadeSeconds));
			Assert.Equal(CorpseStage.Quit, slave.TickCorpse(WorldEntity.CorpseQuitDelaySeconds));

			Assert.True(slave.TickRespawn(double.MaxValue));
			Assert.False(slave.DropsNoLoot);
			slave.Vitals!.Health = 0;
			slave.MarkDead();
			Assert.Equal(CorpseStage.Drop, slave.TickCorpse(0.1));
		}

		private const uint Slave = 0x0002B333;

		private static QuestGoalScene Decapitation => QuestGoalSceneCatalog.Scenes.Single(s => s.Spot != null && s.QuestId == 19443);

		private static string Hex(byte[] record) => Convert.ToHexStringLower(record);
	}
}
