using System;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.Quest;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Network.Constants;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.GameServer.World;
using Faolan.Importer.Extractors;
using Faolan.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	// Breaking a destructible world object: the swing's ack naming the object, the harvested visual steps that draw
	// the hit, the break and the restore, and the quest goal a break counts toward.
	public class DestructibleTests
	{
		// The result block opens after the target count (4), the eight middle words (32) and the result count (4).
		private const int Result = 40;

		// Every melee result on a destructible in the corpus (12, on huts and the Mausoleum wall) names class c879 and
		// carries 0 and 1 around the damage, where an NPC's carries 1 and 2.
		[Fact]
		public void DestructibleResult_NamesTheObjectClass_WithItsOwnWords()
		{
			var block = BehaviorAcks.HitResultBlock([], [BehaviorAcks.DestructibleResult(0x3B6, 6721, SwingDirection.Overhead)]);

			Assert.Equal(EntityClass.Destructible, block.ReadU32Be(Result));
			Assert.Equal(0x3B6u, block.ReadU32Be(Result + 4));
			Assert.Equal(0u, block.ReadU32Be(Result + 21)); // K1
			Assert.Equal(6721u, block.ReadU32Be(Result + 25));
			Assert.Equal(1u, block.ReadU32Be(Result + 29)); // K2
		}

		[Fact]
		public void HitResultBlock_AnNpcResult_StillNamesACharacter()
		{
			var block = BehaviorAcks.HitResultBlock(0x2001, 77);

			Assert.Equal(EntityClass.Character, block.ReadU32Be(Result));
			Assert.Equal(1u, block.ReadU32Be(Result + 21));
			Assert.Equal(2u, block.ReadU32Be(Result + 29));
		}

		// A stored step keeps six words whatever its kind; the record carries only as many as the kind reads.
		[Theory]
		[InlineData(4u, 2)] // ChangeMesh(mesh, asset type)
		[InlineData(2u, 6)] // StartParticleEffect(effect, attractor, rotation, x, y, z)
		[InlineData(3u, 1)] // StopParticleEffect
		[InlineData(5u, 1)] // SetKdTree
		public void FromStored_TrimsTheWordsToTheKind(uint kind, int words)
		{
			var change = SimpleDynelVisualChanges.FromStored(EntityClass.Destructible, 0x3B6, kind, null, [221161, 1010030, 3, 4, 5, 6]);
			var body = SimpleDynelVisualChangeCodec.Build(change);

			var parsed = SimpleDynelVisualChangeCodec.Parse(body);
			Assert.Equal(kind, parsed.Kind);
			Assert.Equal(words, SimpleDynelVisualChangeCodec.WordCount(kind));
			Assert.Equal(new uint[] { 221161, 1010030, 3, 4, 5, 6 }.Take(words), parsed.Words);
		}

		[Fact]
		public void FromStored_ANamedKind_CarriesItsName()
		{
			var change = SimpleDynelVisualChanges.FromStored(EntityClass.Destructible, 0x3B6, 0, "object_breakingdown", [0, 0, 0, 0, 0, 0]);

			Assert.Equal(0u, change.Kind);
			Assert.Equal("object_breakingdown", change.Name);
			Assert.Equal(SimpleDynelVisualChangeCodec.Build(SimpleDynelVisualChanges.SetBaseAnim(EntityClass.Destructible, 0x3B6, "object_breakingdown")),
				SimpleDynelVisualChangeCodec.Build(change));
		}

		// A destroy goal names the kind of object, by DisplayId, and nothing else answers it.
		[Fact]
		public void MatchingDestroyGoal_ByDisplayId_DestroyTypeOnly()
		{
			var goals = new[]
			{
				new QuestGoalDefinition { Sequence = 1, GoalId = 4507, GoalType = QuestGoalType.DestroyObject, TrailingRefId = 3487993 },
				new QuestGoalDefinition { Sequence = 2, GoalId = 4508, GoalType = QuestGoalType.Kill, TrailingRefId = 3487995 }
			};

			Assert.Equal(4507u, QuestProgress.MatchingDestroyGoal(goals, 3487993)?.GoalId);
			Assert.Null(QuestProgress.MatchingDestroyGoal(goals, 3487995));
			Assert.Null(QuestProgress.MatchingDestroyGoal(goals, 0));
		}

		// The merge keeps each phase's most frequent sequence and the median respawn.
		[Fact]
		public void Merge_TakesTheModalSequence_AndTheMedianRespawn()
		{
			DestructibleExtractor.Step Mesh(uint id) => new(4, null, [id, 1010030]);
			DestructibleExtractor.Step Kd(uint id) => new(5, null, [id]);

			DestructibleExtractor.Observation Break(double? seconds, uint broken) =>
				new(221312, [Mesh(221161)], [Mesh(broken)], seconds == null ? null : [Mesh(221312), Kd(221319)], seconds);

			var merged = DestructibleExtractor.Merge([Break(60.4, 221164), Break(60.1, 221164), Break(null, 999), Break(60.2, 221164)]);

			var hut = Assert.Single(merged);
			Assert.Equal(221312u, hut.GeometryAssetId);
			Assert.Equal(4, hut.Breaks);
			Assert.Equal(221164u, hut.Break.Single().Words[0]);
			Assert.Equal(2, hut.Restore.Count);
			Assert.Equal(60.2f, hut.RespawnSeconds);
		}

		// The shipped rows: the Pict Hut breaks and stands again, and the "Destroy ..." goals are typed so a break credits them.
		[Fact]
		public async Task ShippedPictHut_BreaksAndRestores_AndDestroyGoalsAreTyped()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var hut = await db.DestructibleTypes.Include(t => t.Steps).FirstOrDefaultAsync(t => t.GeometryAssetId == 221312, ct);
			Assert.NotNull(hut);
			Assert.NotNull(hut!.RespawnSeconds);
			Assert.Contains(hut.Steps, s => s.Phase == DestructiblePhase.Break);
			Assert.Contains(hut.Steps, s => s.Phase == DestructiblePhase.Restore);

			Assert.True(await db.QuestGoalDefinitions.AnyAsync(g => g.GoalType == QuestGoalType.DestroyObject, ct),
				"no destroy goal is typed - DestroyObject never fires");
		}

		// The Mausoleum wall's own row: a 7 x 5.3 x 1.2 box, turned about 178 degrees on the map.
		private static Zone WallZone(out LiveWorldObject wall)
		{
			var row = new WorldObject
			{
				MapId = 4565, PositionX = 221.6f, PositionY = 11.3f, PositionZ = 216.9f,
				RotationX = 0, RotationY = 0.99985f, RotationZ = 0, RotationW = 0.01745f,
				BoundsMinX = -3.48f, BoundsMinY = -0.05f, BoundsMinZ = -0.58f, BoundsMaxX = 3.47f, BoundsMaxY = 5.31f, BoundsMaxZ = 0.68f
			};
			wall = new LiveWorldObject(0x18, row) { Breakable = new DestructibleType { GeometryAssetId = 164212 } };
			var zone = new Zone(4565) { WorldObjects = [wall] };
			return zone;
		}

		// A mob on one side of the standing wall does not see a player on the other; once it breaks, it does.
		[Fact]
		public void StandingWall_HidesWhatIsBehindIt_UntilItBreaks()
		{
			var zone = WallZone(out var wall);
			var mob = new Vector3(221.6f, 11.3f, 222f);
			var player = new Vector3(221.6f, 11.3f, 212f);

			Assert.True(zone.BreakableBlocksSight(mob, player));
			Assert.True(zone.BreakableBlocksSight(player, mob));

			wall.IsBroken = true;
			Assert.False(zone.BreakableBlocksSight(mob, player));
		}

		// Past the wall's end, or along the same side of it, nothing is hidden.
		[Fact]
		public void StandingWall_DoesNotHideASightlineBesideIt()
		{
			var zone = WallZone(out _);

			Assert.False(zone.BreakableBlocksSight(new Vector3(230f, 11.3f, 222f), new Vector3(230f, 11.3f, 212f))); // past its end
			Assert.False(zone.BreakableBlocksSight(new Vector3(215f, 11.3f, 212f), new Vector3(228f, 11.3f, 212f))); // in front of it
		}

		// A break particle on no attractor stands at the object itself, x100: the captured record of mesh 10554 (27-29
		// barbarian, handle 0x2B9E, fr23141), from a step that stores no position.
		[Fact]
		public void AFreeStandingBreakParticle_PlaysAtTheObjectsOwnPosition()
		{
			var row = new WorldObject { SubOpcode = (uint)IirTypes.DestructibleFullUpdateIIR, PositionX = 1118.72998046875f, PositionY = 322.1006774902344f, PositionZ = 707.4297485351562f };
			var node = new LiveWorldObject(0x2B9E, row)
			{
				Breakable = new DestructibleType { GeometryAssetId = 10554, Steps = [Step(DestructiblePhase.Break, 0, DynelVisualChange.StartParticleEffect, null, 3882056)] }
			};

			var change = Assert.Single(WorldObjectService.DestructibleVisuals(node, DestructiblePhase.Break));

			Assert.Equal("E7F4F8F80000C87900002B9E0000000002003B3C48000000000000000047DA808046FBA423478A2B7D", Convert.ToHexString(SimpleDynelVisualChangeCodec.Build(change)));
		}

		// Every shipped kind breaks into something else, and a kind that states a respawn time has the steps to stand up with.
		[Fact]
		public async Task ShippedKinds_BreakIntoAnotherLook_AndRestoreWhenTimed()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var kinds = await db.DestructibleTypes.Include(t => t.Steps).ToListAsync(TestContext.Current.CancellationToken);

			Assert.Equal(11, kinds.Count);
			Assert.All(kinds, k =>
			{
				Assert.Contains(k.Steps, s => s.Phase == DestructiblePhase.Break);
				Assert.DoesNotContain(k.Steps, s => s.Phase == DestructiblePhase.Break && s.Kind == (uint)DynelVisualChange.ChangeMesh && s.Word0 == k.GeometryAssetId);
				Assert.Equal(k.RespawnSeconds != null, k.Steps.Any(s => s.Phase == DestructiblePhase.Restore));
			});
		}

		// The Pict Hut's harvested steps, as shipped (mesh 221312).
		private static DestructibleType Hut() => new()
		{
			GeometryAssetId = 221312, RespawnSeconds = 60.2f,
			Steps =
			[
				Step(DestructiblePhase.Hit, 0, DynelVisualChange.ChangeMesh, null, 221161, 1010030),
				Step(DestructiblePhase.Hit, 1, DynelVisualChange.StartParticleEffect, null, 199613, 35),
				Step(DestructiblePhase.Break, 0, DynelVisualChange.StopParticleEffect, null, 0),
				Step(DestructiblePhase.Break, 1, DynelVisualChange.ChangeMesh, null, 221164, 1010030),
				Step(DestructiblePhase.Break, 2, DynelVisualChange.StartParticleEffect, null, 199613, 35),
				Step(DestructiblePhase.Restore, 0, DynelVisualChange.StopParticleEffect, null, 0),
				Step(DestructiblePhase.Restore, 1, DynelVisualChange.ChangeMesh, null, 221312, 1010030),
				Step(DestructiblePhase.Restore, 2, DynelVisualChange.SetKdTree, null, 221319)
			]
		};

		// The weak gate's (mesh 213956): no restore was ever captured.
		private static DestructibleType WeakGate() => new()
		{
			GeometryAssetId = 213956,
			Steps =
			[
				Step(DestructiblePhase.Break, 0, DynelVisualChange.SetBaseAnim, "object_get_hit"),
				Step(DestructiblePhase.Break, 1, DynelVisualChange.SetBaseAnim, "object_breakingdown"),
				Step(DestructiblePhase.Break, 2, DynelVisualChange.SetKdTree, null, 0)
			]
		};

		private static DestructibleVisualStep Step(DestructiblePhase phase, int sequence, DynelVisualChange kind, string? name, uint word0 = 0, uint word1 = 0) =>
			new() { Phase = phase, Sequence = sequence, Kind = (uint)kind, Name = name, Word0 = word0, Word1 = word1 };

		// A broken weak gate re-spawns as its Break steps left it - base animation object_breakingdown, collision 0,
		// health 0 - and nothing else changes: built from the intact spawn's row, it is the broken spawn to the byte
		// (10-13 barbarian, handle 0x76DE, fr4543 intact, fr14073 broken).
		[Fact]
		public void BrokenWeakGate_SpawnsAsItsBreakLeftIt()
		{
			var intact = Golden.Bytes("WorldObjWeakGateIntact");
			var broken = Golden.Bytes("WorldObjWeakGateBroken");
			var row = WorldObjectFromColumnsTests.RowFromCapturedBody(intact);
			var gate = new LiveWorldObject(intact.ReadU32Be(SpawnPacketBuilder.HandleOffset), row) { Breakable = WeakGate(), IsBroken = true, Health = 0 };

			var body = WorldObjectCodec.Build(row, gate.Handle, WorldObjectFromColumnsTests.ReadToken(intact), gate.IsClosed, gate.Health, gate.Look);

			Assert.Equal(Convert.ToHexStringLower(broken[4..]), Convert.ToHexStringLower(body));
		}

		[Fact]
		public void StandingObject_SpawnsWithItsRowsLook()
		{
			var gate = new LiveWorldObject(1, new WorldObject { GeometryAssetId = 213956, Kdtree = 213712 }) { Breakable = WeakGate() };

			Assert.Null(gate.Look);
		}

		// Retail's order on a hut, everyone watching (18-20 barbarian fr75678-75716, fr77920): each hit states the new
		// health; the first then locks and plays the Hit steps; the break releases the lock and plays the Break steps;
		// the restore plays its steps and then the full health. No StatDamageIIR on a melee hit.
		[Fact]
		public async Task HutHits_FollowRetailsOrder_AndItStandsAgain()
		{
			var (sim, objects, service, attacker, watcher, hut) = HutScene(Hut());

			await service.Hit(attacker, hut, 6721);
			Assert.Equal(["Stat 3279", "Lock 0x0131B54F", "Visual ChangeMesh", "Visual StartParticleEffect"], Messages(watcher));
			Assert.Equal(Messages(watcher), Messages(attacker));

			watcher.Sent.Clear();
			await service.Hit(attacker, hut, 6721);
			Assert.Equal(["Stat 0", "Lock 0x00000000", "Visual StopParticleEffect", "Visual ChangeMesh", "Visual StartParticleEffect"], Messages(watcher));
			Assert.True(hut.IsBroken);

			watcher.Sent.Clear();
			var zone = sim.World.ZoneForEntity(sim.PlayerWorldEntity(attacker)!);
			foreach (var due in zone.TickVisualSequences(61).ToList())
				await objects.PlayDynelVisualStep(due);
			Assert.Equal(["Visual StopParticleEffect", "Visual ChangeMesh", "Visual SetKdTree", "Stat 10000"], Messages(watcher));
			Assert.False(hut.IsBroken);
		}

		// A kind never captured standing again stays down: the weak gate re-spawns broken 16 minutes on (10-13 barbarian
		// fr14073-32119).
		[Fact]
		public async Task AKindWithNoCapturedRestore_StaysBroken()
		{
			var (sim, objects, service, attacker, watcher, gate) = HutScene(WeakGate());

			await service.Hit(attacker, gate, 20000);
			Assert.True(gate.IsBroken);

			watcher.Sent.Clear();
			var zone = sim.World.ZoneForEntity(sim.PlayerWorldEntity(attacker)!);
			foreach (var due in zone.TickVisualSequences(3600).ToList())
				await objects.PlayDynelVisualStep(due);
			Assert.Empty(watcher.Sent);
			Assert.True(gate.IsBroken);
		}

		// The lock holds until the break, whoever else swings.
		[Fact]
		public async Task ALockedObject_RefusesAnotherPlayer()
		{
			var (_, _, service, attacker, watcher, hut) = HutScene(Hut());

			await service.Hit(attacker, hut, 100);
			Assert.False(service.CanHit(watcher, hut));
			Assert.True(service.CanHit(attacker, hut));
		}

		private static (WorldSimulation, WorldObjectService, DestructibleService, RecordingNetworkClient, RecordingNetworkClient, LiveWorldObject) HutScene(DestructibleType kind)
		{
			const uint mapId = 4025;
			var sim = TestWorld.Simulation();
			var objects = new WorldObjectService(sim, null!, TestWorld.Broadcaster(sim), NullLogger.Instance);
			var service = new DestructibleService(sim, objects, null!, NullLogger.Instance);

			var row = new WorldObject
			{
				MapId = mapId, PositionX = 100, PositionY = 10, PositionZ = 100, RotationW = 1, Name = "Pict Hut",
				SubOpcode = (uint)IirTypes.DestructibleFullUpdateIIR, GeometryAssetId = kind.GeometryAssetId,
				Words =
				[
					new WorldObjectWord { Kind = WorldObjectWordKind.Trailer, Ordinal = WorldObjectGeometryColumns.HealthCurrentWord, Value = 10000 },
					new WorldObjectWord { Kind = WorldObjectWordKind.Trailer, Ordinal = WorldObjectGeometryColumns.HealthMaxWord, Value = 10000 }
				]
			};
			var obj = new LiveWorldObject(0x44E3, row) { Breakable = kind, Health = 10000 };

			var attacker = Place(sim, 0x0131B54F, mapId, new Vector3(103, 10, 100));
			var watcher = Place(sim, 0x0131B5D4, mapId, new Vector3(100, 10, 110));
			sim.World.ZoneForEntity(sim.PlayerWorldEntity(attacker)!).WorldObjects = [obj];
			return (sim, objects, service, attacker, watcher, obj);
		}

		private static RecordingNetworkClient Place(WorldSimulation sim, uint handle, uint mapId, Vector3 position)
		{
			var client = new RecordingNetworkClient(handle);
			client.Session.WorldEntered = true;
			var entity = new WorldEntity(handle, mapId, true, $"P{handle:x8}", client);
			sim.Players[client] = entity;
			sim.World.Place(entity, mapId, position, Quaternion.Identity);
			return client;
		}

		// Each packet sent, named by its IIR and the field the order is about.
		private static string[] Messages(RecordingNetworkClient client)
		{
			return [.. client.Sent.Select(Describe)];

			static string Describe(byte[] packet)
			{
				foreach (var type in new[] { IirTypes.StatIIR, IirTypes.LockedToChangedIIR, IirTypes.SimpleDynelVisualChangeIIR, IirTypes.StatDamageIIR })
				{
					var at = packet.AsSpan().IndexOf(Convert.FromHexString(((uint)type).ToString("X8")));
					if (at < 0)
						continue;

					var body = packet.AsSpan(at);
					return type switch
					{
						IirTypes.StatIIR => $"Stat {body.ReadU32Be(17)}",
						IirTypes.LockedToChangedIIR => $"Lock 0x{body.ReadU32Be(17):X8}",
						IirTypes.SimpleDynelVisualChangeIIR => $"Visual {(DynelVisualChange)body.ReadU32Be(13)}",
						_ => type.ToString()
					};
				}

				return "?";
			}
		}
	}
}
