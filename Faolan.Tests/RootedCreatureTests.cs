using System;
using System.Linq;
using System.Numerics;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Xunit;

namespace Faolan.Tests
{
	// The Flesheater (map 4020) is rooted at its spawn: no capture moves one. It fights from there with Poison Spit, a
	// 2.5 s Magic:Attack cast, and on first locking onto a player calls two Lesser Feeders.
	public class RootedCreatureTests
	{
		private const uint Flesheater = 9503;

		// Retail's Poison Spit pair, 5-10 Bearshaman frames 49249 (begin) and 49335 (complete): Flesheater 0x34A10 at
		// player 0x021670DE, swing counter 2. The two differ in the sequence word and the tail's last byte.
		[Theory]
		[InlineData(false,
			"642cd3d60000c35000034a100004000000040000001808cd8904180228183000520908d0860310dee1d91060fa010000002d0030a492010000000000000000000000fa00")]
		[InlineData(true,
			"642cd3d60000c35000034a10000a000000040000001808cd8904180228183000520908d0860310dee1d91060fa010000002d0030a492010000000000000000000000fa01")]
		public void PoisonSpit_MatchesCapture(bool complete, string expected)
		{
			var cast = CreatureKits.PoisonSpit;

			var bytes = BehaviorControlCenterCodec.Build(BehaviorAnimations.NpcMagicAttack(0x00034A10, 0x021670DE, cast.ActionId, 2, cast.SpellBaseId,
				cast.ActivationCentiseconds, cast.Lead, complete));

			Assert.Equal(expected, Convert.ToHexStringLower(bytes));
		}

		[Fact]
		public void EveryFlesheaterTemplate_IsRootedWithPoisonSpitAndFeeders()
		{
			foreach (var template in new uint[] { 9503, 14688, 15097 })
			{
				var npc = WorldEntity.ForNpc(1, 4020, Vector3.Zero, Quaternion.Identity, "Flesheater", EntityVitals.FromMax(100, 0, 100), template);
				Assert.True(npc.Rooted);
				Assert.Same(CreatureKits.PoisonSpit, npc.Kit!.CastAttack);
				Assert.Equal(13921u, npc.Kit.Summon!.TemplateId);
				Assert.Equal(2, npc.Kit.Summon.Count);
			}

			Assert.Null(WorldEntity.ForNpc(1, 4020, Vector3.Zero, Quaternion.Identity, "Scorpion", null, 9417).Kit);
		}

		[Fact]
		public void AFlesheater_NeverMoves_AndSpitsOnRetailsCadence()
		{
			var (world, npc, _) = Fight(playerDistance: 18f);

			var effects = world.Tick(0.5);
			Assert.Contains(effects, e => e.Type == WorldTickEffectType.NpcSummonMinions);
			Assert.Contains(effects, e => e.Type == WorldTickEffectType.NpcCastAttackBegin);

			// The cast lands 2.5 s after it began, and the next begins 7.5 s after the first.
			var timeline = Enumerable.Range(1, 30)
				.SelectMany(i => world.Tick(0.5).Select(e => (At: i * 0.5, e.Type)))
				.ToList();

			Assert.DoesNotContain(timeline, t => t.Type is WorldTickEffectType.NpcMove or WorldTickEffectType.NpcSummonMinions);
			Assert.Equal([2.5, 10.0], timeline.Where(t => t.Type == WorldTickEffectType.NpcCastAttackComplete).Select(t => t.At));
			Assert.Equal([7.5, 15.0], timeline.Where(t => t.Type == WorldTickEffectType.NpcCastAttackBegin).Select(t => t.At));
			Assert.Equal(Vector3.Zero, npc.Position);
		}

		[Fact]
		public void APlayerOutOfReach_IsHeldButNeitherChasedNorSpatAt()
		{
			var (world, npc, _) = Fight(playerDistance: 30f);

			var effects = Enumerable.Range(0, 20).SelectMany(_ => world.Tick(0.5)).ToList();

			Assert.True(npc.InCombat);
			Assert.DoesNotContain(effects, e => e.Type is WorldTickEffectType.NpcMove or WorldTickEffectType.NpcCastAttackBegin);
			Assert.Equal(Vector3.Zero, npc.Position);
		}

		[Fact]
		public void TheFeeders_AreCalledOncePerLife()
		{
			var (world, npc, player) = Fight(playerDistance: 18f);
			Assert.Single(world.Tick(0.5), e => e.Type == WorldTickEffectType.NpcSummonMinions);

			// The player steps out of sight and back: a fresh engagement, but the minions are not called again.
			player.Position = new Vector3(200, 0, 0);
			npc.LastAttackerHandle = null;
			world.Tick(0.5);
			Assert.False(npc.InCombat);
			player.Position = new Vector3(18, 0, 0);
			Assert.DoesNotContain(world.Tick(0.5), e => e.Type == WorldTickEffectType.NpcSummonMinions);
		}

		private static (WorldState World, WorldEntity Npc, WorldEntity Player) Fight(float playerDistance)
		{
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			var npc = WorldEntity.ForNpc(1, 4010, Vector3.Zero, Quaternion.Identity, "Flesheater", EntityVitals.FromMax(382, 0, 382), Flesheater);
			npc.Hostile = true;
			npc.SightRange = 40f;
			zone.Add(npc);
			var player = new WorldEntity(2, 4010, true, "P2", null!)
			{
				Position = new Vector3(playerDistance, 0, 0),
				Vitals = EntityVitals.FromMax(100, 0, 100)
			};
			zone.Add(player);
			return (world, npc, player);
		}
	}
}
