using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Enums;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.Dialogue;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Progression;
using Faolan.GameServer.Combat;
using Faolan.GameServer.Scripting;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     Conarch Village by night: its records held to one capture's bytes, and the night itself played against a quest log.
	/// </summary>
	public sealed class ConarchNightTests : IDisposable
	{
		private const uint Player = 0x131B54F, Ulfheoinn = 0x4A375, WorldObjectTag = 0xC878;
		private string? _players;

		public static TheoryData<string, NpcCastPhase, uint, uint, uint, string> CastRecords => new()
		{
			{ nameof(ConarchNightKits.BisclavretShape), NpcCastPhase.Begin, 0x4A35Du, 0x4A35Du, 4u, "642cd3d60000c3500004a35d0004000000040000001708c1e80a180428183000520808d0860310ddc61260e0030000002d004c3918010000000000000000000001e000" },
			{ nameof(ConarchNightKits.BisclavretShape), NpcCastPhase.Complete, 0x4A35Du, 0x4A35Du, 4u, "642cd3d60000c3500004a35d000a000000040000001708c1e80a180428183000520808d0860310ddc61260e0030000002d004c3918010000000000000000000001e001" },
			{ nameof(ConarchNightKits.RendingStrike), NpcCastPhase.Begin, 0x4A375u, 0x131B54Fu, 7u, "642cd3d60000c3500004a3750004000000040000001808829c03180728183000520908d0860310cfeac6096098020000002d004c39920100000000000000000000011800" },
			{ nameof(ConarchNightKits.RendingStrike), NpcCastPhase.Complete, 0x4A375u, 0x131B54Fu, 7u, "642cd3d60000c3500004a375000a000000040000001808829c03180728183000520908d0860310cfeac6096098020000002d004c39920100000000000000000000011801" },
			{ nameof(ConarchNightKits.Slaughter), NpcCastPhase.Begin, 0x4A375u, 0x131B54Fu, 18u, "642cd3d60000c3500004a3750004000000040000001808829c03181228183000520908d0860310cfeac6096090030000002d004c39a20100000000000000000000019000" },
			{ nameof(ConarchNightKits.Slaughter), NpcCastPhase.Complete, 0x4A375u, 0x131B54Fu, 18u, "642cd3d60000c3500004a375000a000000040000001808829c03181228183000520908d0860310cfeac6096090030000002d004c39a20100000000000000000000019001" },
			{ nameof(ConarchNightKits.LightOfTheMoon), NpcCastPhase.Begin, 0x4A375u, 0x131B54Fu, 14u, "642cd3d60000c3500004a3750004000000040000001808829c03180e28183000520908d0860310cfeac6096090030000002d004c39a40100000000000000000000019000" },
			{ nameof(ConarchNightKits.LightOfTheMoon), NpcCastPhase.Complete, 0x4A375u, 0x131B54Fu, 14u, "642cd3d60000c3500004a375000a000000040000001808829c03180e28183000520908d0860310cfeac6096090030000002d004c39a40100000000000000000000019001" },
		};

		public static TheoryData<uint, DamageSchool, uint, uint, int, uint, string> HitRecords => new()
		{
			{ 4995474u, (DamageSchool)2, 0x131B54Fu, 329820u, -16792, 0x4A375u, "e9f241840000c3500131b54f000005085c0000000000000000000000000000001b00000002ffffbe68000000020000c3500004a3750000000100000000004c399200000029000000000000000000000000" },
			{ 4995491u, (DamageSchool)1, 0x131B54Fu, 372450u, -23990, 0x4A375u, "e9f241840000c3500131b54f000005aee20000000000000000000000000000001b00000002ffffa24a000000010000c3500004a3750000000100000000004c39a300000029000000000000000000000000" },
			{ 4995500u, (DamageSchool)0, 0x131B54Fu, 360177u, -8258, 0x4AEA6u, "e9f241840000c3500131b54f0000057ef10000000000000000000000000000001b00000002ffffdfbe000000000000c3500004aea60000000100000000004c39ac00000029000000000000000000000000" },
			{ 4995499u, (DamageSchool)0, 0x4AEA6u, 1239420u, 13620, 0x4AEA6u, "e9f241840000c3500004aea6000012e97c0000000000000000000000000000001b0000000200003534000000000000c3500004aea60000000100000000004c39ab00000029000000000000000000000000" },
			{ 4995499u, (DamageSchool)0, 0x4A375u, 1045379u, 13620, 0x4AEA6u, "e9f241840000c3500004a37500000ff3830000000000000000000000000000001b0000000200003534000000000000c3500004aea60000000100000000004c39ab00000029000000000000000000000000" },
		};

		[Theory]
		[MemberData(nameof(CastRecords))]
		public void EveryCast_GoesOutAsRetailSentIt(string name, NpcCastPhase phase, uint caster, uint target, uint counter, string expected)
		{
			var cast = Cast(name);

			Assert.Contains(cast, CreatureKits.AllCasts);
			Assert.Equal(cast.OnSelf, caster == target);
			Assert.Equal(expected, Hex(CombatService.NpcCastAttackRecord(caster, target, cast, counter, phase)));
		}

		[Theory]
		[MemberData(nameof(HitRecords))]
		public void EveryHit_GoesOutAsRetailSentIt(uint spell, DamageSchool school, uint target, uint health, int delta, uint caster, string expected)
		{
			Assert.Equal(expected, Hex(StatDamageCodec.Build(StatDamages.CreatureSpell(target, health, delta, school, caster, spell, 41))));
		}

		[Fact]
		public void TheScripts_GoOutAsRetailSentThem()
		{
			Assert.Equal("f508f4c10000c3500131b54f00000007e20000cfed000000000000000400000000000000010000000000000001000000090042d1350000000000", Hex(QuestGoalSceneService.BuildPlayerScript(Player, QuestGoalSceneService.KnockoutScript)));
			Assert.Equal("f508f4c10000c3500131b54f00000007e20000cfed000000000000000400000000000000010000000000000001000000090042d1360000000000", Hex(QuestGoalSceneService.BuildPlayerScript(Player, ConarchNight.WakeScript)));
			Assert.Equal("f508f4c10000c3500131b54f00000007e20000cfed00000000000000040000000000000001000000000000000100000009003e5d9f0000000000", Hex(QuestGoalSceneService.BuildPlayerScript(Player, ConarchNight.PoisonScript)));
			Assert.Equal("a36d3b740000c3500131b54f000000001f080510021800220b5374617274506f69736f6e2a00320808d086031083e312", Hex(QuestCutsceneService.BuildActorMessage(Player, "StartPoison", 0x4B183)));
			Assert.Equal("a36d3b740000c3500131b54f000000001d0805100218002209456e64506f69736f6e2a00320808d0860310f5c612", Hex(QuestCutsceneService.BuildActorMessage(Player, "EndPoison", Ulfheoinn)));
		}

		[Fact]
		public void TheEffectsOnThePlayer_GoOutAsRetailSentThem()
		{
			Assert.Equal("6b87e3160000c3500131b54f00004c391700000000000000000000000000000000000000000100000000000100000000004c39170000000000000000000000000000000000000029000000000aeb90d1", Hex(ConarchNight.BlessingRecord(Player, 41, 0x0AEB90D1)));
			Assert.Equal("6b87e3160000c3500131b54f00004c3917010000000000000000", Hex(ConarchNight.BlessingEndRecord(Player)));
			Assert.Equal("6b87e3160000c3500131b54f00004c3918000000c3500131b54f00000000000000000000000100010000000100000000004c39180000002900000000000000000000000000000029000000000b0462c0", Hex(ConarchNight.ShapeRecord(Player, 41, 0x0B0462C0)));
			Assert.Equal("642cd3d60000c3500004b1830004000000040000001808c1e80a180228183000520908d0860310cfeac60960e8070000002d004c4397010000000000000000000003e800", Hex(ConarchNight.PoisonRecord(0x4B183, Player, 2, NpcCastPhase.Begin)));
			Assert.Equal("642cd3d60000c3500004b183000a000000040000001808c1e80a180228183000520908d0860310cfeac60960e8070000002d004c4397010000000000000000000003e801", Hex(ConarchNight.PoisonRecord(0x4B183, Player, 2, NpcCastPhase.Complete)));
		}

		[Fact]
		public void TheDoorsAndSounds_GoOutAsRetailSentThem()
		{
			var row = new WorldObjectLook(1, 1010030, "object_closed", 5);
			Assert.Equal(["e7f4f8f80000c8780000e89a0000000000000d6f626a6563745f6f70656e6564", "e7f4f8f80000c8780000e89a000000000500000000"],
				ConarchNight.DoorRecords(WorldObjectTag, 0xE89A, row, row with { BaseAnim = "object_opened", Kdtree = 0 }, false).Select(Hex));
			Assert.Equal(["e7f4f8f80000c8780000e89b00000000040000385a000f696e", "e7f4f8f80000c8780000e89b00000000050001c747"],
				ConarchNight.DoorRecords(WorldObjectTag, 0xE89B, row, row with { GeometryAssetId = 0x385A, GeometryAssetType = 0xF696E, Kdtree = 0x1C747 }, false).Select(Hex));
			Assert.Equal(["e7f4f8f80000c8780000e89c0000000005004b1e7f", "e7f4f8f80000c8780000e89c0000000002004a58060000002300000000000000000000000000000000"],
				ConarchNight.DoorRecords(WorldObjectTag, 0xE89C, row with { Kdtree = 0 }, row with { Kdtree = 0x4B1E7F }, true).Select(Hex));
			Assert.Equal(["e7f4f8f80000c8780000e89c000000000500000000", "e7f4f8f80000c8780000e89c000000000300000000"],
				ConarchNight.DoorRecords(WorldObjectTag, 0xE89C, row, row with { Kdtree = 0 }, true).Select(Hex));
			Assert.Equal("e7f4f8f80000c8780000e8900000000002004c43570000002300000000000000000000000000000000", Hex(ConarchNight.EffectRecord(WorldObjectTag, 0xE890, 0x4C4357, true)));
			Assert.Equal("e7f4f8f80000c8780000e890000000000300000000", Hex(ConarchNight.EffectRecord(WorldObjectTag, 0xE890, 0x4C4357, false)));
		}

		[Fact]
		public void TheLastScene_GoesOutAsRetailSentIt()
		{
			var scene = QuestCutsceneCatalog.ForGoal(13908)!;
			var cast = scene.Steps.Select(s => s.Action).OfType<SceneCast>().ToList();

			Assert.Equal("a36d3b740000c3500131b54f00000000bd08051006180022a6013c72656d6f7465666f726d617420746f6b656e3d22706c61796f72736b6970283237297c626f73736576656e74283133297c48616c6c6f7765656e436f6e6172636856696c6c6167654576656e74436f6e74726f6c6c6572222063617465676f72793d22353030323322206b65793d224e2d5d416c78285f646b28782f51262333393b635744464522206b6e75626f743d22302220203e3c2f72656d6f7465666f726d61743e2a00320a08ccafea0310d4899406", Hex(QuestCutsceneService.BuildQuestion(Player, scene)));
			Assert.Equal("a36d3b740000c3500131b54f000000000f0805100018f48de204320408001000", Hex(ScryScriptCodec.Build(Player, scene.Steps.Select(s => s.Action).OfType<SceneStartGroup>().Single().ScriptGroupId * 2)));
			Assert.Equal("a36d3b740000c3500131b54f0000000021080510021800220d53746172744375747363656e652a00320808d0860310f5c612", Hex(QuestCutsceneService.BuildActorMessage(Player, "StartCutscene", Ulfheoinn)));
			Assert.Equal("a36d3b740000c3500131b54f000000001f080510021800220b456e644375747363656e652a00320808d0860310f5c612", Hex(QuestCutsceneService.BuildActorMessage(Player, "EndCutscene", Ulfheoinn)));
			Assert.Equal("642cd3d60000c3500004a3750004000000050000000d0888c90218022818300060f403", Hex(BehaviorControlCenterCodec.Build(BehaviorAnimations.AmbientEmote(Ulfheoinn, 42120, 2, 500))));
			Assert.Equal("642cd3d60000c3500004a3750004000000050000000d08a1c90218032818300060fc07", Hex(BehaviorControlCenterCodec.Build(BehaviorAnimations.AmbientEmote(Ulfheoinn, 42145, 3, 1020))));
			Assert.Equal("f508f4c10000c3500004a37500000007e20000cff60000b22e0000000400000000000000010000000000000001000000000015736f756e645f77657265776f6c665f67726f776c7300000023000000000000000000000000000000000000000000", Hex(RemusesMantises.EffectRecord(Ulfheoinn, 0xB22E, "sound_werewolf_growls", false)));
			Assert.Equal("642cd3d60000c3500004a3750004000000040000001808c1e80a180428183000520908d0860310cfeac6096090030000002d004c39b10100000000000000000000019000", Hex(QuestCutsceneService.BuildCast(Ulfheoinn, Player, cast[0], 4)));
			Assert.Equal("642cd3d60000c3500004a375000a000000040000001808c1e80a180428183000520908d0860310cfeac6096090030000002d004c39b10100000000000000000000019001", Hex(QuestCutsceneService.BuildCast(Ulfheoinn, Player, cast[1], 4)));
		}

		[Theory]
		[InlineData(13895u, 431f, 537f, 10)]
		[InlineData(13896u, 406f, 455f, 7)]
		[InlineData(13898u, 308f, 523f, 7)]
		[InlineData(13899u, 227f, 474f, 9)]
		public async Task AStand_IsMetOnceItsLastPackIsDead(uint goal, float x, float z, int wolves)
		{
			var (encounters, zone, player, quests) = Night(new Vector3(x, 80, z));
			quests.Open.Add(goal);
			zone.Night = new NightRun { Blessed = true, HorrorsPlaced = true };
			zone.Night.Sprung.UnionWith(Enumerable.Range(0, ConarchNightCatalog.Ambushes.Length));

			var killed = 0;
			for (var i = 0; i < 800 && quests.Solved.Count == 0; i++)
			{
				await encounters.Tick(zone, 0.1);
				foreach (var wolf in Wolves(zone).Where(_ => i % 20 == 0))
				{
					Assert.Equal(player.Handle, wolf.LastAttackerHandle);
					Slay(wolf);
					killed++;
				}
			}

			Assert.Equal([goal], quests.Solved);
			Assert.Equal(wolves, killed);
			Assert.True(ConarchNightCatalog.IsStand(goal));
		}

		[Fact]
		public async Task AStand_WaitsForThePlayer_AndForEveryWolf()
		{
			var (encounters, zone, player, quests) = Night(new Vector3(100, 80, 100));
			quests.Open.Add(ConarchNightCatalog.ClearGoal);
			await Run(encounters, zone, 5);
			Assert.Empty(Wolves(zone));

			player.Position = new Vector3(406, 80, 455);
			zone.Night!.Sprung.UnionWith(Enumerable.Range(0, ConarchNightCatalog.Ambushes.Length));
			await Run(encounters, zone, 1);
			Assert.Equal(2, Wolves(zone).Count);
			Slay(Wolves(zone)[0]);
			await Run(encounters, zone, 30);
			Assert.Single(Wolves(zone));
		}

		[Fact]
		public async Task AnAmbush_ComesOnce()
		{
			var (encounters, zone, _, _) = Night(new Vector3(367.9f, 80, 628.5f));

			await Run(encounters, zone, 1);
			Assert.Equal(2, Wolves(zone).Count);
			foreach (var wolf in Wolves(zone))
				Slay(wolf);
			await Run(encounters, zone, 10);
			Assert.Empty(Wolves(zone));
		}

		[Fact]
		public async Task ThePlayerWakesBlessed_WithTheFirstQuest()
		{
			var (encounters, zone, player, quests) = Night(new Vector3(100, 80, 100));

			await Run(encounters, zone, 16);
			Assert.Empty(quests.Given);
			await Run(encounters, zone, 1);
			Assert.Equal([ConarchNightCatalog.First], quests.Given);
			Assert.Equal(2, zone.Entities.Count(e => e is { NpcTemplateId: ConarchNightKits.PumpkinHorror, Hostile: false }));
			Assert.NotNull(player.Client);
		}

		[Fact]
		public async Task TheHorrorThatFights_RisesOnce()
		{
			var (encounters, zone, _, quests) = Night(new Vector3(400, 67, 340));
			quests.Open.Add(ConarchNightCatalog.HorrorFightGoal);

			await Run(encounters, zone, 3);
			Assert.Single(zone.Entities, e => e is { NpcTemplateId: ConarchNightKits.PumpkinHorror, Hostile: true });
		}

		[Fact]
		public async Task Ulfheoinn_TurnsOnThePlayer_OnlyOnceTheSceneIsOver()
		{
			var (encounters, zone, player, quests) = Night(new Vector3(178, 97, 458));
			quests.Open.Add(ConarchNightCatalog.UlfheoinnFightGoal);
			var boss = Boss(zone);
			boss.Hostile = true;
			boss.InScene = true;

			await Run(encounters, zone, 27);
			Assert.True(zone.Night!.Changed);
			Assert.False(boss.Hostile);

			boss.InScene = false;
			await Run(encounters, zone, 3);
			Assert.True(boss.Hostile);
			Assert.Equal(player.Handle, boss.LastAttackerHandle);
		}

		[Fact]
		public async Task MoonlightHealsUlfheoinn_UntilThePlayerBurnsItOut()
		{
			var (encounters, zone, player, _) = Night(new Vector3(220, 97, 458));
			var boss = Boss(zone);
			boss.Vitals!.ApplyHealthDelta(-500);
			var pool = WorldEntity.ForNpc(900002, zone.MapId, boss.Position, Quaternion.Identity, "Moonlight", EntityVitals.FromMax(1000, 0, 1000), ConarchNightKits.Moonlight);
			zone.Add(pool);

			await Run(encounters, zone, 5);
			Assert.InRange(boss.Vitals.Health, 580u, 610u);

			player.Position = pool.Position;
			await Run(encounters, zone, 7);
			Assert.DoesNotContain(zone.Entities, e => e.NpcTemplateId == ConarchNightKits.Moonlight);
		}

		[Fact]
		public async Task TheWayHome_FollowsUlfheoinnsDeath_AndWaitsForALivingPlayer()
		{
			var (encounters, zone, player, quests) = Night(new Vector3(178, 97, 458));
			quests.Completed.Add(ConarchNightCatalog.Pack);
			player.Vitals!.Health = 0;
			await Run(encounters, zone, 40);
			Assert.Empty(quests.Given);

			player.Vitals.Health = 1000;
			await Run(encounters, zone, 34);
			Assert.Equal([ConarchNightCatalog.After], quests.Given);
			Assert.Null(quests.Went);
			await Run(encounters, zone, 2);
			Assert.Equal(ConarchNightCatalog.Day, quests.Went);
			Assert.Single(zone.Entities, e => e.NpcTemplateId == ConarchNightKits.Ryarm);
		}

		public void Dispose()
		{
			if (_players != null)
				TestDb.Delete(_players);
		}

		internal static CreatureCastAttack Cast(string name) => (CreatureCastAttack)typeof(ConarchNightKits).GetField(name)!.GetValue(null)!;

		private static void Slay(WorldEntity wolf)
		{
			wolf.Vitals!.Health = 0;
			wolf.MarkDead();
		}

		private static string Hex(byte[] record) => Convert.ToHexStringLower(record);

		private static List<WorldEntity> Wolves(Zone zone) => zone.Entities.Where(e => e is { NpcTemplateId: ConarchNightKits.Werewolf, IsDead: false }).ToList();

		private static async Task Run(EncounterService encounters, Zone zone, double seconds)
		{
			for (var t = 0.0; t < seconds; t += 0.1)
				await encounters.Tick(zone, 0.1);
		}

		private static WorldEntity Boss(Zone zone)
		{
			var boss = WorldEntity.ForNpc(900001, zone.MapId, new Vector3(174.9f, 97.4f, 457.9f), Quaternion.Identity, "Ulfheoinn", EntityVitals.FromMax(1000, 0, 1000), ConarchNightKits.Ulfheoinn);
			zone.Add(boss);
			return boss;
		}

		private (EncounterService Encounters, Zone Zone, WorldEntity Player, QuestLog Quests) Night(Vector3 at)
		{
			var database = new DatabaseRepository(new TestDb.ContextFactory(TestDb.ReadOnly(TestDb.GameDatabase)));
			(var options, _players) = TestDb.NewSeededDatabase(2);
			var parts = TestWorld.Build(new DatabaseRepository(new TestDb.ContextFactory(options)));
			parts.Sim.BindOutbound(new RecordingWorldOutbound());
			var zone = parts.World.ZoneFor(ConarchNightCatalog.Map);
			var client = new RecordingNetworkClient(2);
			client.Session.WorldEntered = true;
			var player = new WorldEntity(2, ConarchNightCatalog.Map, true, "P2", client) { Vitals = EntityVitals.FromMax(100_000, 0, 100_000), Position = at };
			zone.Add(player);
			parts.Players[client] = player;
			var quests = new QuestLog();
			var encounters = new EncounterService(parts.Sim, database, new RuntimeHandleAllocator(), new ComboService(database, NullLogger.Instance), e =>
			{
				zone.Remove(e.Handle);
				return Task.CompletedTask;
			}, NullLogger.Instance);
			encounters.Night.Quests = quests;
			return (encounters, zone, player, quests);
		}

		/// <summary>A quest log held in memory; a solved goal closes.</summary>
		private sealed class QuestLog : INightQuests
		{
			public HashSet<uint> Open { get; } = [];
			public HashSet<uint> Completed { get; } = [];
			public List<uint> Solved { get; } = [];
			public List<uint> Given { get; } = [];
			public uint? Went { get; private set; }

			public Task<NightProgress> ProgressOf(uint characterId) => Task.FromResult(new NightProgress(Open.ToHashSet(), new HashSet<uint>(), Completed.ToHashSet()));

			public Task SolveGoal(INetworkClient client, uint goalId)
			{
				Open.Remove(goalId);
				Solved.Add(goalId);
				return Task.CompletedTask;
			}

			public Task Give(INetworkClient client, uint questId)
			{
				Given.Add(questId);
				return Task.CompletedTask;
			}

			public Task Travel(INetworkClient client, uint mapId, Vector3 spot)
			{
				Went = mapId;
				return Task.CompletedTask;
			}
		}
	}
}
