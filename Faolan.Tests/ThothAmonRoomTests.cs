using System;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.Core.Network.Codecs.World;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     Thoth-Amon in his throne room (map 3042) on the shipped game data: his placement, the way to him, and the doors
	///     the floor's boss fights open and shut, against the records retail sent.
	/// </summary>
	/// <remarks>The records come from the captured raids of the floor.</remarks>
	public sealed class ThothAmonRoomTests
	{
		private const uint UpperFloor = 3042;

		// Retail's record of him as it stands him up again after a wipe.
		private const string FreshSpawn =
			"000001e8fa0158070000c3500001ebbf000000002c0a0f0d1ecb224315703591431d1ab0ce4312140d0000000015faf17f3f1d00000000253b56a9bc1880abdb0f05000012ebc00000000000000118000221320005d8e4000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000021c00000000030000000041700000000000000100000036b000000c940000066d00001b0600000000000003f100000001000000010000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000140000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000041080082030000009a0a0a54686f74682d416d6f6e225d08021000180320af0128d397870230aee4e29e0238aee4e29e0240c4d3f75148c4d3f75150c4d3f75158c4d3f751600070647800800181808080018801c2d60d900150980150a00164a801c861b00101e80103900201a00201a802e1052a18080d1007180225f51f0000280530ee0240014802501a70033a0d08a8c802150000000018015000a00101a8010200000000000000050000000200000003f100000000000003f1000003f10000000000000000000003f1";

		// Retail's record of him as a raid enters the floor.
		private const string StandingSpawn =
			"00000249fa0158070000c35000036e0d000000002c0a0f0d1ecb224315703591431d1ab0ce4312140d0000000015840a35bf1d00000000255aff34bf18d3d6d80f0520000000003c9c6e30000000003c9c6e300000000000000003207365753c9c6e403c9c6e50000001018636ca406ddfed303c9c6e80000000413c9c6eb02fd8e1783c9c6e50021c000000007800000000000000003c9c6eb000002fd8e17800000036000000600000000000000060000003f100003afe2c303030000000000000000000000000000000000000000000000000000000000000000000000036000000000000000000003b3c6ddfedf0000000363c9c6ec0000000003c9c6ed0000000003c9c6ed0000000000000003600003b3d000000003c9c6ee0000000004108008203000000ac0a0a54686f74682d416d6f6e225d08021000180320af0128d397870230aee4e29e0238aee4e29e0240c4d3f75148c4d3f75150c4d3f75158c4d3f751600070647800800181808080018801c2d60d900150980150a00164a801c861b00101e80103900201a00201a802e1052a16080d1007180225f51f0000280530ee024802501a70033a0d08a8c80215a3745a3f18015000620808d08603108ddc0d6a0808d08603108ddc0da00101a8010100000000000000180000000101080000c35000036e0d013f490fdb3f490fdb00000007e2003fec02000007e200000000013208ce001608a0001603bc00000000000000500000c35000036e0d000000000000000000000000000000000000000000000000000003f1000003f10000000000000000000003f1";

		private static DatabaseRepository Database => new(new TestDb.ContextFactory(TestDb.ReadOnly(TestDb.GameDatabase)));

		[Fact]
		public async Task HeStandsOnce_WhereRetailStandsHim()
		{
			RaidSeed.Require(8181);
			var spawns = await Database.GetNpcSpawns(UpperFloor, null);
			var thoth = Assert.Single(spawns, s => s.NpcTemplate.Name == "Thoth-Amon");
			Assert.Equal(8181u, thoth.NpcTemplateId);
			Assert.DoesNotContain(8181u, CreatureKits.SummonedTemplateIds);

			var retail = Convert.FromHexString(FreshSpawn);
			var built = Built(thoth, retail);
			// The handle, position, rotation and playfield.
			Assert.Equal(Convert.ToHexString(retail[4..66]), Convert.ToHexString(built[..62]));
		}

		// His whole character record as a raid finds him on entering. Set aside is where his idle animation had
		// got to.
		[Fact]
		public async Task HisCharacter_IsRetailsRecord()
		{
			RaidSeed.Require(8181);
			var thoth = Assert.Single(await Database.GetNpcSpawns(UpperFloor, null), s => s.NpcTemplateId == 8181);
			var bytes = Convert.FromHexString(StandingSpawn);
			var retail = SimpleCharFullUpdateCodec.Parse(bytes[4..]);
			var built = SimpleCharFullUpdateCodec.Parse(NpcSpawnBuilder.WithTarget(Built(thoth, bytes), retail.Handle));
			Assert.Equal(retail.Handle, retail.Character.OffensiveTarget!.Instance);
			Assert.Equal(retail.Position, built.Position);

			built.Character.Bcc!.AnimIdleTimer = retail.Character.Bcc!.AnimIdleTimer;
			built.Character.DefensiveTarget = retail.Character.DefensiveTarget;
			Assert.Equal(CharacterHex(retail), CharacterHex(built));
		}

		// The record that stands him up again: his character and closing block whole, in the run mode that all 12 captured
		// respawns state, where all 18 records of him after his opening cast state walk.
		[Fact]
		public async Task HisRespawn_IsRetailsRecord()
		{
			RaidSeed.Require(8181);
			var row = Assert.Single(await Database.GetNpcSpawns(UpperFloor, null), s => s.NpcTemplateId == 8181);
			var bytes = Convert.FromHexString(FreshSpawn);
			var retail = SimpleCharFullUpdateCodec.Parse(bytes[4..]);
			var boss = WorldEntity.ForNpc(retail.Handle, UpperFloor, retail.Position, System.Numerics.Quaternion.Identity, "Thoth-Amon", EntityVitals.FromMax(6_014_039, 1_718_297, 1_718_297), 8181);
			var built = SimpleCharFullUpdateCodec.Parse(WorldBroadcaster.WithStateOf(boss, NpcSpawnBuilder.WithSpawnAnimation(Built(row, bytes)), 0));

			Assert.Equal(SpawnPostIirs.MovementModeRun, retail.Post.MovementMode);
			Assert.Equal(CharacterHex(retail), CharacterHex(built));
			Assert.Equal(Convert.ToHexString(bytes[^41..]), Convert.ToHexString(SimpleCharFullUpdateCodec.Build(built)[^41..]));
		}

		// What retail sends of him right after that record, in its order: the action he plays, then his health, stamina and
		// mana. The health has a half point, which only the spawn record keeps.
		[Fact]
		public async Task HisRespawn_IsFollowedByRetailsRecords()
		{
			RaidSeed.Require(8181);
			var row = Assert.Single(await Database.GetNpcSpawns(UpperFloor, null), s => s.NpcTemplateId == 8181);
			var bytes = Convert.FromHexString(FreshSpawn);
			var parts = TestWorld.Build(Database);
			var boss = WorldEntity.ForNpc(bytes.ReadU32Be(SpawnPacketBuilder.HandleOffset), UpperFloor, Vector3.Zero, Quaternion.Identity, "Thoth-Amon", EntityVitals.FromMax(6_014_039, 1_718_297, 1_718_297), 8181);
			boss.SpawnBody = Built(row, bytes);
			var client = new RecordingNetworkClient(0x0131B662);
			var player = new WorldEntity(1, UpperFloor, true, "Viewer", client);
			parts.World.ZoneFor(UpperFloor).Add(boss);
			parts.World.ZoneFor(UpperFloor).Add(player);
			var npcs = new NpcBroadcaster(parts.Sim, Database, TestWorld.Broadcaster(parts.Sim, Database), null!, null!, new RuntimeHandleAllocator(), NullLogger.Instance);

			await npcs.BroadcastNpcRespawn(boss);

			Assert.Equal(3, client.Sent.Count);
			Assert.EndsWith("642cd3d60000c3500001ebbf0004000000070000000a08c5c302180128183000", Convert.ToHexStringLower(client.Sent[1]));
			Assert.EndsWith("96b8dc590000c3500001ebbf00000000030000001b23d8b22e000001f80a3de9c4000001fa0a3de9c4", Convert.ToHexStringLower(client.Sent[2]));
		}

		// Every creature restates its own three pools as its spawn record gives them; only one whose kit names an action plays it.
		[Fact]
		public async Task AnOrdinaryRespawn_RestatesThePoolsOfItsSpawnRecord()
		{
			RaidSeed.Require(8181);
			var rows = (await Database.GetNpcSpawns(UpperFloor, null)).Where(s => s.NpcTemplateId != 8181).ToList();
			Assert.NotEmpty(rows);
			foreach (var row in rows)
			{
				var npc = WorldEntity.ForNpc(7, UpperFloor, Vector3.Zero, Quaternion.Identity, row.NpcTemplate.Name, null, row.NpcTemplateId);
				npc.SpawnBody = NpcSpawnBuilder.BuildLive(row, 7, 1);
				var stats = SimpleCharFullUpdateCodec.Parse(npc.SpawnBody).Character!.Stats!;

				Assert.Equal($"96b8dc590000c350000000070000000003" + $"0000001b{stats.Health:x8}000001f8{stats.Stamina:x8}000001fa{stats.Mana:x8}",
					Convert.ToHexStringLower(Assert.Single(NpcBroadcaster.RespawnRecords(npc))));
			}
		}

		// The update states full pools, so the creature has them.
		[Fact]
		public void ARespawn_RefillsEveryPool()
		{
			var npc = WorldEntity.ForNpc(7, UpperFloor, Vector3.Zero, Quaternion.Identity, "Guard", EntityVitals.FromMax(100, 50, 60), 1);
			npc.Vitals!.Mana = 1;
			npc.Vitals.Stamina = 2;
			npc.Vitals.Health = 0;
			npc.Route.ArmRespawn();

			Assert.True(npc.TickRespawn(npc.Route.RespawnDelaySeconds + 1));
			Assert.Equal((100u, 50u, 60u), (npc.Vitals.Health, npc.Vitals.Mana, npc.Vitals.Stamina));
		}

		// He is sent walking from his opening cast on, through a fight and a wipe, and running again in his next life.
		[Fact]
		public async Task HeIsSentRunning_OnlyUntilHisOpeningCast()
		{
			RaidSeed.Require(8181);
			var row = Assert.Single(await Database.GetNpcSpawns(UpperFloor, null), s => s.NpcTemplateId == 8181);
			var body = Built(row, Convert.FromHexString(FreshSpawn));
			var world = new WorldState();
			var boss = WorldEntity.ForNpc(1, UpperFloor, System.Numerics.Vector3.Zero, System.Numerics.Quaternion.Identity, "Thoth-Amon", EntityVitals.FromMax(6_014_039, 1_718_297, 1_718_297), 8181);
			world.ZoneFor(UpperFloor).Add(boss);
			uint Mode() => SimpleCharFullUpdateCodec.Parse(WorldBroadcaster.WithStateOf(boss, body, 0)).Post.MovementMode;

			Assert.Equal(SpawnPostIirs.MovementModeRun, Mode());
			world.Tick(0.1);
			Assert.Equal(SpawnPostIirs.MovementModeWalk, Mode());
			boss.Idle = null; // fought, and on his way home
			Assert.Equal(SpawnPostIirs.MovementModeWalk, Mode());
			boss.MarkDead();
			Assert.Equal(SpawnPostIirs.MovementModeRun, Mode());
		}

		private static string CharacterHex(SimpleCharFullUpdateIIR spawn)
		{
			using var stream = new System.IO.MemoryStream();
			ProtoBuf.Serializer.Serialize(stream, spawn.Character);
			return Convert.ToHexString(stream.ToArray());
		}

		private static byte[] Built(Faolan.Core.Database.Tables.NpcSpawn row, byte[] retail)
		{
			return NpcSpawnBuilder.BuildLive(row, retail.ReadU32Be(SpawnPacketBuilder.HandleOffset), WorldObjectFromColumnsTests.ReadToken(retail));
		}

		[Fact]
		public async Task TheLowerFloorsWayUp_LeadsToHisFloor()
		{
			RaidSeed.Require(8181);
			Assert.Equal(UpperFloor, Assert.Single(await Database.GetWorldObjects(3032), o => o.Name == "Thoth-Amon's Stronghold: Upper Floor ").DestinationMapId);
		}

		/// <summary>A door as retail spawned it: its name, whether a fight had moved it from how its row starts, the record.</summary>
		public static TheoryData<string, bool, string> DoorSpawns => new()
		{
			{ "keeper_door_2", false, "000000ee66aedd500000c8780000ae1e000000002c0a0f0dbed72c4315623e8a431d0e97924312140d0000000015000000801d0000000025000080bf18d3d6d80f0000006f08929a54120d6b65657065725f646f6f725f321a563c6c6f63616c697a65642069643d2234393233373039222063617465676f72793d2235353030302220666c6167733d2222206b65793d2259745a2e4d455d4b5d3259613573262339323b41306a262339323b7922203e28056001002ec279000f6a190000000d6f626a6563745f636c6f73656400000000c06130f5bc394d94bf259264406809204139b1ca3f294f6a3faccccd0000000000" },
			{ "white_hand_door_2", false, "000000ef66aedd500000c8780000ae10000000002c0a0f0d29ed2c4315622985431d1f02494312140d0000000015000000801d0000000025000080bf18d3d6d80f0000007008929a54121177686974655f68616e645f646f6f725f321a533c6c6f63616c697a65642069643d2234393233363935222063617465676f72793d2235353030302220666c6167733d2222206b65793d2229213f60492940485262286f763073314f792671756f743b4d22203e28056001002ec279000f6a190000000d6f626a6563745f636c6f73656400000000c06130f5bc394d94bf259264406809204139b1ca3f294f6a3faccccd0000000000" },
			{ "keeper_door_2", true, "000000ef66aedd500000c8780000a842000000002c0a0f0dbed72c4315623e8a431d0e97924312140d0000000015000000801d0000000025000080bf18c3cadb0f0000007008f6a7c501120d6b65657065725f646f6f725f321a563c6c6f63616c697a65642069643d2234393233373039222063617465676f72793d2235353030302220666c6167733d2222206b65793d2259745a2e4d455d4b5d3259613573262339323b41306a262339323b7922203e28056001002ec279000f6a190000000d6f626a6563745f6f70656e656400000000c06130f5bc394d94bf259264406809204139b1ca3f294f6a3faccccd0000000000" },
			{ "white_hand_door_2", true, "000000f066aedd500000c87800006770000000002c0a0f0d29ed2c4315622985431d1f02494312140d0000000015000000801d0000000025000080bf1891d9dd0f0000007108f6a7c501121177686974655f68616e645f646f6f725f321a533c6c6f63616c697a65642069643d2234393233363935222063617465676f72793d2235353030302220666c6167733d2222206b65793d2229213f60492940485262286f763073314f792671756f743b4d22203e28056001002ec279000f6a190000000d6f626a6563745f6f70656e656400000000c06130f5bc394d94bf259264406809204139b1ca3f294f6a3faccccd0000000000" },
			{ "thoth_door_1", false, "000000ea66aedd500000c8780000ae34000000002c0a0f0dbed72c4315b5ad90431d11dab34312140d0000000015000000801d0000000025000080bf18d3d6d80f0000006b08f6a7c501120c74686f74685f646f6f725f311a523c6c6f63616c697a65642069643d2234393233373331222063617465676f72793d2235353030302220666c6167733d2222206b65793d2226616d703b6b333169285b49575d4d5b2f42685248562d4622203e28056001002ec279000f6a190000000d6f626a6563745f6f70656e656400000000c06130f5bc394d94bf259264406809204139b1ca3f294f6a3faccccd0000000000" },
			{ "keeper_door_1", false, "000000e766aedd500000c8780000ae1d000000002c0a0f0dbed72c4315623e8a431df5a7624312140d0000000015000000801d0000000025000080bf18d3d6d80f0000006808f6a7c501120d6b65657065725f646f6f725f311a4e3c6c6f63616c697a65642069643d2234393233373038222063617465676f72793d2235353030302220666c6167733d2222206b65793d2278452b61374175656b386d633639746c46346a6d22203e28056001002ec279000f6a190000000d6f626a6563745f6f70656e656400000000c06130f5bc394d94bf259264406809204139b1ca3f294f6a3faccccd0000000000" },
			{ "white_hand_door_1", false, "000000ef66aedd500000c8780000ae0f000000002c0a0f0d29ed2c4315622985431d7514ee4212140d0000000015000000801d0000000025000080bf18d3d6d80f0000007008f6a7c501121177686974655f68616e645f646f6f725f311a523c6c6f63616c697a65642069643d2234393233363934222063617465676f72793d2235353030302220666c6167733d2222206b65793d224f2b4b262333363b4443213867507a494279406f61734e4422203e28056001002ec279000f6a190000000d6f626a6563745f6f70656e656400000000c06130f5bc394d94bf259264406809204139b1ca3f294f6a3faccccd0000000000" },
		};

		[Theory, MemberData(nameof(DoorSpawns))]
		public async Task ADoorSpawns_AsItStands(string name, bool opened, string captured)
		{
			RaidSeed.Require(8181);
			var retail = Convert.FromHexString(captured);
			var row = Assert.Single(await Database.GetWorldObjects(UpperFloor), o => o.Name == name);
			var door = new LiveWorldObject(retail.ReadU32Be(12), row);
			if (opened)
				await WorldObjectService.MoveDoor(new Zone(UpperFloor), door, true);

			var built = WorldObjectCodec.Build(row, door.Handle, WorldObjectFromColumnsTests.ReadToken(retail), door.IsClosed, door.Health, door.Look);
			// The seed keeps a zero without its sign, and retail states these doors' RotationX as -0.
			Assert.Equal(-0f, retail.ReadF32Le(46));
			retail[49] = 0;
			Assert.Equal(Convert.ToHexString(retail[4..]), Convert.ToHexString(built));
		}

		// One captured raid's door records, in the order it sent them: each fight's pull, then its kill.
		[Theory]
		[InlineData(8235u, false, "white_hand_door_1", 0xAE0Fu, "0000000000000d6f626a6563745f636c6f736564", "000000000500150d12")]
		[InlineData(8235u, true, "white_hand_door_1", 0xAE0Fu, "0000000000000d6f626a6563745f6f70656e6564", "0000000005003153f6")]
		[InlineData(8235u, true, "white_hand_door_2", 0xAE10u, "0000000000000d6f626a6563745f6f70656e6564", "0000000005003153f6")]
		[InlineData(8237u, false, "keeper_door_1", 0xAE1Du, "0000000000000d6f626a6563745f636c6f736564", "000000000500150d12")]
		[InlineData(17784u, true, "keeper_door_1", 0xAE1Du, "0000000000000d6f626a6563745f6f70656e6564", "0000000005003153f6")]
		[InlineData(17784u, true, "keeper_door_2", 0xAE1Eu, "0000000000000d6f626a6563745f6f70656e6564", "0000000005003153f6")]
		[InlineData(8181u, false, "thoth_door_1", 0xAE34u, "0000000000000d6f626a6563745f636c6f736564", "000000000500150d12")]
		[InlineData(8181u, true, "thoth_door_1", 0xAE34u, "0000000000000d6f626a6563745f6f70656e6564", "0000000005003153f6")]
		public async Task ADoorMoves_WithRetailsRecords(uint boss, bool died, string name, uint handle, string animation, string collision)
		{
			RaidSeed.Require(8181);
			var (encounters, zone, entity, player) = await Room(boss, name, handle);
			if (died && name.EndsWith('1'))
			{
				// The pull that shut it: the Keeper's for the Hollow Knight's kill.
				var door = Assert.Single(zone.WorldObjects);
				await WorldObjectService.MoveDoor(zone, door, false);
				player.Sent.Clear();
			}

			await encounters.RunBossStep(entity, died ? new BossStep.Died() : new BossStep.Pulled());

			Assert.Equal([$"e7f4f8f80000c878{handle:x8}{animation}", $"e7f4f8f80000c878{handle:x8}{collision}"], player.Sent.Select(Record));
		}

		[Theory]
		[InlineData(8235u, "white_hand_door_1")]
		[InlineData(8237u, "keeper_door_1")]
		[InlineData(17784u, "keeper_door_1")]
		[InlineData(8181u, "thoth_door_1")]
		public async Task AWipe_LetsTheRaidBackIn_AndNothingIsSentForADoorAlreadyOpen(uint boss, string name)
		{
			RaidSeed.Require(8181);
			var (encounters, zone, entity, player) = await Room(boss, name, 0x100);
			var door = Assert.Single(zone.WorldObjects);
			await WorldObjectService.MoveDoor(zone, door, false);
			player.Sent.Clear();

			await encounters.RunBossStep(entity, new BossStep.Reset());
			Assert.Equal(("object_opened", WorldObjectService.RaidDoorOpenKdtree), (door.Look!.BaseAnim, door.Look.Kdtree));
			Assert.Equal(2, player.Sent.Count);

			await encounters.RunBossStep(entity, new BossStep.Reset());
			Assert.Equal(2, player.Sent.Count);
		}

		// The Keeper's death leaves the raid shut in with the Hollow Knight.
		[Fact]
		public void TheKeepersDeath_OpensNothing()
		{
			Assert.Empty(CreatureKits.For(8237)!.Script!.Doors!.OpenOnDeath);
		}

		// The steps the tick queues over a pull, a wipe, a second pull and the kill.
		[Fact]
		public void HisDoor_FollowsTheFight()
		{
			var world = new WorldState();
			var zone = world.ZoneFor(UpperFloor);
			var boss = WorldEntity.ForNpc(1, UpperFloor, Vector3.Zero, Quaternion.Identity, "Thoth-Amon", EntityVitals.FromMax(1000, 0, 1000), 8181);
			boss.Hostile = true;
			boss.SightRange = 40f;
			zone.Add(boss);
			WorldEntity Raider(uint handle) => new(handle, UpperFloor, true, "P", null!) { Position = new Vector3(2f, 0, 0), Vitals = EntityVitals.FromMax(100_000, 0, 100_000) };

			var player = Raider(2);
			zone.Add(player);
			world.Tick(0.25);
			world.Tick(0.25);
			Assert.Equal([new BossStep.Speak(15), new BossStep.Pulled()], boss.BossSteps.Take(2));

			boss.BossSteps.Clear();
			world.Remove(player);
			for (var i = 0; i < 40; i++)
				world.Tick(0.25);
			Assert.Single(boss.BossSteps, new BossStep.Reset());

			boss.BossSteps.Clear();
			zone.Add(Raider(3));
			for (var i = 0; i < 40 && boss.BossFight == null; i++)
				world.Tick(0.25);
			Assert.Single(boss.BossSteps, new BossStep.Pulled());

			boss.Vitals!.Health = 0;
			world.Tick(0.25);
			Assert.Single(boss.BossSteps, new BossStep.Died());
		}

		private static string Record(byte[] packet)
		{
			var hex = Convert.ToHexStringLower(packet);
			return hex[hex.IndexOf("e7f4f8f8", StringComparison.Ordinal)..];
		}

		// A boss and one player in a copy of the floor that holds the one shipped door.
		private static async Task<(EncounterService Encounters, Zone Zone, WorldEntity Boss, RecordingNetworkClient Player)> Room(uint template, string door, uint handle)
		{
			var database = Database;
			var sim = TestWorld.Simulation(database);
			var zone = sim.World.ZoneFor(UpperFloor);
			var row = Assert.Single(await database.GetWorldObjects(UpperFloor), o => o.Name == door);
			var spot = new Vector3(row.PositionX, row.PositionY, row.PositionZ);
			zone.WorldObjects = [new LiveWorldObject(handle, row)];
			var boss = WorldEntity.ForNpc(1, UpperFloor, spot, Quaternion.Identity, "Boss", EntityVitals.FromMax(1000, 0, 1000), template);
			var client = new RecordingNetworkClient(2);
			client.Session.WorldEntered = true;
			zone.Add(boss);
			zone.Add(new WorldEntity(2, UpperFloor, true, "P2", client) { Position = spot, Vitals = EntityVitals.FromMax(1000, 0, 1000) });
			return (new EncounterService(sim, database, new RuntimeHandleAllocator(), new ComboService(database, NullLogger.Instance), _ => Task.CompletedTask, NullLogger.Instance), zone, boss, client);
		}
	}
}
