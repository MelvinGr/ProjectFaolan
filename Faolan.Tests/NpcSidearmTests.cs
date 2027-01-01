using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Database.Interfaces;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Protobuf;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.Core.Network.Protocol;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	// An archer attacks a target within melee reach with its sidearm or its fists, and shoots again once the target is
	// out of it. The rule and the numbers are `--report npc-weapon-swap`'s, over the whole corpus.
	public class NpcSidearmTests
	{
		private const uint Tank = 0x01316D8A;
		private const uint PantherPictHunter = 9632;

		// A captured draw and a captured put-away, both by one creature.
		[Fact]
		public void TheRecords_MatchCapture()
		{
			var key = new ProtoDecryptionKey { Key1 = 0x7565d608, Key2 = 0x6a2fb733, Key3 = 0xf0a13b5d, Key4 = 0xbada694b };

			Assert.Equal("642cd3d60000c35000014b410004000000090000000a08f3c60218062808300000000000000000060002fb070002fb0700000000000000054c594e347565d6086a2fb733f0a13b5dbada694b7565d6086a2fb733f0a13b5dbada694bb290805c29e627cab290805c29e627ca000000000000000000000000",
				Convert.ToHexStringLower(BehaviorControlCenterCodec.Build(BehaviorAnimations.NpcDraw(0x14B41, 6, 0, 6, 0x2FB07, 5, 0x4C594E34, key))));
			Assert.Equal("642cd3d60000c35000014b410004000000090000000a08f2c60218052808300000000008000000010000000000000000000000000000000000000000b290805c29e627cab290805c29e627cab290805c29e627cab290805c29e627cab290805c29e627cab290805c29e627ca000000000000000000000000",
				Convert.ToHexStringLower(BehaviorControlCenterCodec.Build(BehaviorAnimations.NpcPutAway(0x14B41, 5, 8, 1))));
		}

		// The change goes out with the attack that needs it, once per crossing of melee reach (3u) in either direction.
		[Fact]
		public async Task AnArcher_SwingsWithinReach_AndShootsBeyondIt()
		{
			var (combat, output, npc, player) = Fight(Sidearm(main: Weapon(100, NpcWeapon.OneHandBlunt)));

			await AttackAt(10f);
			Assert.Equal((0, NpcSwing.Ranged), (output.WeaponChanges.Count, output.Swings[^1]));

			await AttackAt(2.9f);
			Assert.Equal(["0>6 100"], Taken(output));
			Assert.Same(NpcSwing.OneHandBlunt, output.Swings[^1]);

			await AttackAt(1f);
			Assert.Empty(Taken(output));
			Assert.Same(NpcSwing.OneHandBlunt, output.Swings[^1]);

			await AttackAt(3.1f);
			Assert.Equal(["0>6 1", "1>8 2"], Taken(output));
			Assert.Same(NpcSwing.Ranged, output.Swings[^1]);

			async Task AttackAt(float x)
			{
				player.Position = new Vector3(x, 0, 0);
				await combat.ApplyNpcAttack(npc, player);
			}
		}

		// The change takes numbers from the same counter the attacks do.
		[Fact]
		public async Task TheChange_IsCountedWithTheAttacks()
		{
			var (combat, output, npc, player) = Fight(Sidearm());
			npc.AttackSwingCounter = 4;
			player.Position = new Vector3(1, 0, 0);
			await combat.ApplyNpcAttack(npc, player);

			Assert.Equal([5u, 6u], output.WeaponChanges.Select(r => BehaviorControlCenterCodec.Parse(r).Args.FromProtobuf<CommandMessage>().CommandqueueServerId));
			Assert.Equal(7u, npc.AttackSwingCounter);
		}

		// A blow is 73% of the archer's own shot, beach scale included, and never nothing.
		[Fact]
		public void ABlow_DealsLessThanTheArchersShot()
		{
			foreach (var level in new uint[] { 1, 3, 10, 20, 40, 80 })
			{
				var shot = CombatResolver.NpcAttackDamageWire(level, level, ranged: true);
				Assert.Equal(Math.Max(1u, shot * 73 / 100 / 100), CombatResolver.ResolveNpcAttackDamage(level, level, ranged: true, sidearm: true));
			}

			Assert.True(CombatResolver.ResolveNpcAttackDamage(20, 20, ranged: true, sidearm: true) < CombatResolver.ResolveNpcAttackDamage(20, 20, ranged: true));
		}

		// The hit a player takes in reach is the blow's, the one that draws the sidearm included.
		[Fact]
		public async Task TheFirstBlow_AlreadyDealsTheBlowsDamage()
		{
			var (combat, _, npc, player) = Fight(Sidearm());
			npc.Level = 40;
			player.Client!.Session.Character.Level = 40;
			player.ShieldDistribution = 0;
			player.Position = new Vector3(1, 0, 0);
			await combat.ApplyNpcAttack(npc, player);

			Assert.InRange(100000 - player.Vitals!.Health, 1u, CombatResolver.ResolveNpcAttackDamage(40, 40, ranged: true, sidearm: true));
		}

		// A target on a ledge above is out of a melee mob's reach however close on the flat, and so out of an archer's.
		[Fact]
		public async Task ATargetTooFarAbove_IsShot()
		{
			var (combat, output, npc, player) = Fight(Sidearm());
			player.Position = new Vector3(1, WorldState.NpcMeleeVerticalReach + 0.1f, 0);
			await combat.ApplyNpcAttack(npc, player);

			Assert.Empty(output.WeaponChanges);
			Assert.Same(NpcSwing.Ranged, Assert.Single(output.Swings));
		}

		[Fact]
		public void WithNoSidearm_ItPutsBothAway_AndTakesBothBack()
		{
			var npc = Archer(Sidearm());

			Assert.Equal(["6>0 -", "8>1 -"], Moves(NpcSidearm.Change(npc, true)));
			Assert.Equal(["0>6 1", "1>8 2"], Moves(NpcSidearm.Change(npc, false)));
		}

		// The off hand and the quiver change places through two bag cells, which alternate.
		[Fact]
		public void WithAnOffHand_TheTwoBagCellsAlternate()
		{
			var npc = Archer(Sidearm(Weapon(100, NpcWeapon.OneHandEdge), Weapon(101, NpcWeapon.Shield)));

			Assert.Equal(["0>6 100", "1>8 101"], Moves(NpcSidearm.Change(npc, true)));
			Assert.Equal(["8>2 -", "0>6 1", "1>8 2"], Moves(NpcSidearm.Change(npc, false)));
			Assert.Equal(["0>6 100", "2>8 101"], Moves(NpcSidearm.Change(npc, true)));
			Assert.Equal(["8>1 -", "0>6 1", "2>8 2"], Moves(NpcSidearm.Change(npc, false)));
		}

		[Fact]
		public void WithAnOffHandAndNoQuiver_OneBagCellServes()
		{
			var npc = Archer(Sidearm(Weapon(100, NpcWeapon.Dagger), Weapon(101, NpcWeapon.Dagger)) with { Quiver = null });

			Assert.Equal(["0>6 100", "1>8 101"], Moves(NpcSidearm.Change(npc, true)));
			Assert.Equal(["8>1 -", "0>6 1"], Moves(NpcSidearm.Change(npc, false)));
			Assert.Equal(["0>6 100", "1>8 101"], Moves(NpcSidearm.Change(npc, true)));
		}

		// Retail's record of a creature states what it holds when it is sent: the sidearm, beside the quiver when it has no
		// second weapon; neither when it punches; the bow again once it has taken that back.
		[Fact]
		public void ItsSpawnRecord_StatesWhatItHolds()
		{
			var sword = Weapon(100, NpcWeapon.OneHandEdge);
			Assert.Equal(["6:100", "8:2"], HeldInRecord(Sidearm(sword)));
			Assert.Equal(["6:100"], HeldInRecord(Sidearm(sword) with { Quiver = null }));
			Assert.Equal(["6:100", "8:101"], HeldInRecord(Sidearm(sword, Weapon(101, NpcWeapon.Shield))));
			Assert.Empty(HeldInRecord(Sidearm()));

			static List<string> HeldInRecord(NpcSidearm sidearm)
			{
				var npc = Archer(sidearm);
				var body = ArcherBody(npc.Handle);
				Assert.Same(body, WorldBroadcaster.WithStateOf(npc, body, 0));

				NpcSidearm.Change(npc, true);
				var counter = npc.AttackSwingCounter;
				var held = Held(WorldBroadcaster.WithStateOf(npc, body, 0));
				Assert.Equal(counter, npc.AttackSwingCounter);

				NpcSidearm.Change(npc, false);
				Assert.Same(body, WorldBroadcaster.WithStateOf(npc, body, 0));
				return held;
			}
		}

		// The player who streams it in and the one who logs in beside the fight are both sent that record, and no change.
		[Fact]
		public async Task AViewerArrivingMidFight_SeesTheSidearm_OnBothPaths()
		{
			var (options, path) = TestDb.NewSeededDatabase(Tank);
			try
			{
				var sim = TestWorld.Simulation();
				var broadcaster = TestWorld.Broadcaster(sim, new DatabaseRepository(new TestDb.ContextFactory(options)));
				var client = new RecordingNetworkClient(Tank);
				var player = new WorldEntity(Tank, 4010, true, "Arriving", client);
				sim.Players[client] = player;
				sim.World.Place(player, 4010, Vector3.Zero, Quaternion.Identity).PlayfieldToken = WorldState.DefaultPlayfieldToken;

				var npc = Archer(Sidearm(Weapon(100, NpcWeapon.Polearm)));
				npc.SpawnBody = ArcherBody(npc.Handle);
				sim.World.Place(npc, 4010, Vector3.Zero, Quaternion.Identity);
				NpcSidearm.Change(npc, true);

				var (records, _) = await broadcaster.BuildEntryNpcBurst(client);
				Assert.Equal(["6:100", "8:2"], Held(CarriedBody(Assert.Single(records))));

				await broadcaster.SendWorldSpawn(client, npc);
				Assert.Equal(["6:100", "8:2"], Held(CarriedBody(Rpc.Parse(Assert.Single(client.Sent)))));
			}
			finally
			{
				System.IO.File.Delete(path);
			}
		}

		[Fact]
		public void ARespawnedArcher_HoldsItsBow()
		{
			var npc = Archer(Sidearm());
			NpcSidearm.Change(npc, true);
			npc.StandAnew();

			Assert.False(npc.SidearmDrawn);
		}

		// A pet in its face is hit with the sidearm as a player is.
		[Fact]
		public async Task APetInReach_IsStruckWithTheSidearm()
		{
			var (combat, _, npc, player) = Fight(Sidearm());
			player.Knowledge.Known.Add(npc.Handle);
			var pet = WorldEntity.ForNpc(2, 4010, new Vector3(1, 0, 0), Quaternion.Identity, "Pet", EntityVitals.FromMax(1000, 0, 1000));

			await combat.ApplyNpcAttackOnPet(npc, pet, [player]);
			Assert.True(npc.SidearmDrawn);
		}

		[Fact]
		public async Task TheCatalog_ArmsEachTypeAsCaptured()
		{
			var combos = new ComboService(new DatabaseRepository(new TestDb.ContextFactory(TestDb.ReadOnly(TestDb.GameDatabase))), NullLogger.Instance);
			INpcEquipment[] bow = [Row(NpcWeapon.MainHandPos, Weapon(1, NpcWeapon.Bow))];

			var clubs = await combos.NpcSidearms(PantherPictHunter, bow);
			Assert.Equal(6, clubs.Length);
			Assert.All(clubs, s => Assert.Same(NpcSwing.OneHandBlunt, s.Swing));
			Assert.All(clubs, s => Assert.NotEqual(0u, s.ComboId));
			Assert.NotNull(NpcSidearm.PickOne(clubs));

			// The Pikemen's polearm has no class in the item table; retail puts no combo on it.
			var polearm = Assert.Single(await combos.NpcSidearms(18426, bow));
			Assert.Equal((NpcSwing.Polearm, 0u), (polearm.Swing, polearm.ComboId));

			// Bat Pict Archer was only ever captured punching; Bannerman only ever shooting, and a type never captured in
			// reach shoots too; a swordsman has no bow to swap. The Sergeant's shield is not in the item table, and it is not
			// shown drawing the sword alone.
			Assert.Same(NpcSwing.UnarmedHumanoid, Assert.Single(await combos.NpcSidearms(937, bow)).Swing);
			Assert.Empty(await combos.NpcSidearms(18431, bow));
			Assert.Empty(await combos.NpcSidearms(1, bow));
			Assert.Empty(await combos.NpcSidearms(18434, bow));
			Assert.Empty(await combos.NpcSidearms(PantherPictHunter, [Row(NpcWeapon.MainHandPos, Weapon(1, NpcWeapon.OneHandEdge))]));
			Assert.Null(NpcSidearm.PickOne([]));
		}

		// Every sidearm in the seed has a weapon class, its own or the catalog's: without one it would be swung as a fist.
		[Fact]
		public async Task EverySidearmTheSeedHolds_IsAWeaponOrAShield()
		{
			var items = await new DatabaseRepository(new TestDb.ContextFactory(TestDb.ReadOnly(TestDb.GameDatabase))).GetItems(NpcSidearmCatalog.AllItems);

			Assert.InRange(items.Length, 45, NpcSidearmCatalog.AllItems.Count);
			Assert.All(items, item => Assert.InRange(item.SearchCategory == 0 ? NpcSidearmCatalog.ClassOf(item.Id) : item.SearchCategory, NpcWeapon.Shield, NpcWeapon.Polearm));
		}

		private static (NpcCombatService Combat, RecordingWorldOutbound Output, WorldEntity Npc, WorldEntity Player) Fight(NpcSidearm sidearm)
		{
			var combat = new NpcCombatService(TestWorld.Build().BuffTicks, NullLogger.Instance);
			var output = new RecordingWorldOutbound();
			combat.BindOutbound(output);
			var player = new WorldEntity(Tank, 4010, true, "Tank", new RecordingNetworkClient(Tank)) { Vitals = EntityVitals.FromMax(100000, 0, 100), Level = 10 };
			return (combat, output, Archer(sidearm), player);
		}

		private static WorldEntity Archer(NpcSidearm sidearm)
		{
			var npc = WorldEntity.ForNpc(1, 4010, Vector3.Zero, Quaternion.Identity, "Archer", EntityVitals.FromMax(1000, 0, 1000));
			npc.RangedAttacker = true;
			npc.Swing = NpcSwing.Ranged;
			npc.Sidearm = sidearm;
			return npc;
		}

		private static NpcSidearm Sidearm(Item? main = null, Item? off = null)
		{
			return new NpcSidearm(Row(NpcWeapon.MainHandPos, Weapon(1, NpcWeapon.Bow)), Row(NpcWeapon.OffHandPos, Weapon(2, 30028)), main, off,
				main == null ? NpcSwing.UnarmedHumanoid : NpcSidearm.SwingOf(main, off), 0);
		}

		private static Item Weapon(uint id, uint category)
		{
			return new Item { Id = id, Name = $"Item {id}", SearchCategory = category };
		}

		private static NpcEquipment Row(uint pos, Item item)
		{
			return new NpcEquipment { Pos = pos, Template = item.Id, Item = item, Level = 1 };
		}

		private static byte[] ArcherBody(uint handle)
		{
			var type = new ProtoCoreCharacterIIR { npc_stats = new ProtoCoreCharacterIIR.NpcStats { TemplateId = PantherPictHunter } };
			type.InventoryEntries.AddRange(NpcSpawnEquipmentBuilder.BuildEntries([Row(NpcWeapon.MainHandPos, Weapon(1, NpcWeapon.Bow)), Row(NpcWeapon.OffHandPos, Weapon(2, 30028))]));
			return NpcSpawnBuilder.BuildBody(handle, 0, Vector3.Zero, Quaternion.Identity, WorldState.DefaultPlayfieldToken, type, []);
		}

		// The record inside its length-prefixed carrier.
		private static byte[] CarriedBody(Rpc packet)
		{
			return packet.Body[4..].ToArray();
		}

		// "<slot>:<item>" of what a spawn record has the creature wearing.
		private static List<string> Held(byte[] body)
		{
			return SimpleCharFullUpdateCodec.Parse(body).Character.InventoryEntries.Select(e => $"{e.Pos}:{e.Item.Template1}").ToList();
		}

		// The changes sent since the last look.
		private static List<string> Taken(RecordingWorldOutbound output)
		{
			var moves = Moves(output.WeaponChanges);
			output.WeaponChanges.Clear();
			return moves;
		}

		// "<from>><to> <item>", or "-" for a put-away.
		private static List<string> Moves(IEnumerable<byte[]> records)
		{
			return records.Select(record =>
			{
				var tail = BehaviorControlCenterCodec.Parse(record).Tail;
				var item = tail.ReadU32Be(8);
				return $"{tail.ReadU32Be(0)}>{tail.ReadU32Be(4)} {(item == 0 ? "-" : item)}";
			}).ToList();
		}
	}
}
