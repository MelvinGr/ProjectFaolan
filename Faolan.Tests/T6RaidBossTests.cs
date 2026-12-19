using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     The Slithering Chaos (map 3078) and Palace of Cetriss (map 3082) bosses: the line voice, the chain of bosses
	///     each death brings in, and the casts whose effect lands on the target.
	/// </summary>
	public sealed class T6RaidBossTests
	{
		private const uint HallZealot = 22781;
		private const uint AvatarFirstForm = 21306;
		private const uint AvatarSecondForm = 21311;
		private const uint AvatarLastForm = 21319;
		private const uint LadyZelandra = 21862;
		private const uint Cetriss = 22216;
		private const uint EthramFal = 22217;

		// Lady Zelandra's pull line, as one raid member's client was sent it (the carrier length aside): the
		// npc-specific stock-phrase script naming her (409129) and npc_specific_stock_10, framed to that member.
		// [V1: a level 80 Palace of Cetriss raid capture, map 3082, frame 66026.]
		[Fact]
		public void AnNpcSpecificLine_IsTheCapturedScript()
		{
			Assert.Equal(
				"f508f4c10000c350012fa48a00000007e20000d00c000000000000000400000000000000010000000000000001000000090030e428003e536f756e64536f757263654e50433d35303030303a3430393132393b53746f636b706872617365313d6e70635f73706563696669635f73746f636b5f31300000000000",
				Convert.ToHexString(EncounterService.BossLineRecord(0x012fa48a, 409129, 10, BossVoice.NpcSpecific)).ToLowerInvariant());
		}

		[Fact]
		public void Zelandra_SpeaksHerLineByName_OnThePull()
		{
			var (world, boss, _) = Fight(LadyZelandra, playerDistance: 2f);

			world.Tick(0.25);

			Assert.Equal([new BossStep.Speak(10)], boss.BossSteps);
			Assert.Equal(BossVoice.NpcSpecific, CreatureKits.For(LadyZelandra)!.Script!.Voice);
		}

		[Fact]
		public void ABossRetailNeverHeardSpeak_StartsItsFightInSilence()
		{
			var (world, boss, _) = Fight(AvatarSecondForm, playerDistance: 1f);

			world.Tick(0.25);

			Assert.NotNull(boss.BossFight);
			Assert.Empty(boss.BossSteps);
		}

		[Theory]
		[InlineData(HallZealot, AvatarFirstForm)]
		[InlineData(AvatarSecondForm, AvatarLastForm)]
		[InlineData(LadyZelandra, Cetriss)]
		[InlineData(Cetriss, EthramFal)]
		public void EachDeath_BringsInTheNextBoss(uint dies, uint comes)
		{
			Assert.Equal(comes, CreatureKits.For(dies)!.Script!.DeathSpawn!.TemplateId);
		}

		[Fact]
		public void TheBossesADeathBrings_StandNowhereUntilThen()
		{
			var summoned = CreatureKits.SummonedTemplateIds.ToHashSet();

			Assert.Subset(summoned, new HashSet<uint> { AvatarFirstForm, AvatarLastForm, Cetriss, EthramFal });
			Assert.DoesNotContain(AvatarSecondForm, summoned);
			Assert.DoesNotContain(LadyZelandra, summoned);
		}

		[Fact]
		public void AnOrbCastOnItself_LandsOnTheTarget()
		{
			var boss = Boss(22211);
			var target = Player(2, 8f);
			var nearBoss = Player(3, 1f);

			Assert.Equal([target], NpcCombatService.Victims(boss, target, [target, nearBoss], CreatureKits.AcidLacedOrb).ToList());
		}

		[Fact]
		public void AVoidCastOnItself_HitsThePlayersRoundTheTarget()
		{
			var boss = Boss(AvatarFirstForm);
			var target = Player(2, 20f);
			var beside = Player(3, 22f);
			var nearBoss = Player(4, 1f);

			var hit = NpcCombatService.Victims(boss, target, [target, beside, nearBoss], CreatureKits.AbjectDarkness).ToList();

			Assert.Equal([target, beside], hit);
		}

		[Fact]
		public void EthramFal_OpensWithViscousSeed()
		{
			var (world, _, _) = Fight(EthramFal, playerDistance: 2f);

			var first = Enumerable.Range(1, 20)
				.SelectMany(_ => world.Tick(0.5).Where(e => e.Type == WorldTickEffectType.NpcCastAttackBegin))
				.Select(e => e.Entity.CastInFlight!.Cast.SpellBaseId)
				.First();

			Assert.Equal(CreatureKits.ViscousSeed.SpellBaseId, first);
		}

		private static WorldEntity Boss(uint template)
		{
			return WorldEntity.ForNpc(1, 3082, Vector3.Zero, Quaternion.Identity, "Boss", EntityVitals.FromMax(500, 0, 500), template);
		}

		private static WorldEntity Player(uint handle, float x)
		{
			return new WorldEntity(handle, 3082, true, $"P{handle}", null!)
			{
				Position = new Vector3(x, 0, 0),
				Vitals = EntityVitals.FromMax(100, 0, 100)
			};
		}

		private static (WorldState World, WorldEntity Boss, WorldEntity Player) Fight(uint template, float playerDistance)
		{
			var world = new WorldState();
			var zone = world.ZoneFor(3082);
			var boss = Boss(template);
			boss.Hostile = true;
			boss.SightRange = 40f;
			zone.Add(boss);
			var player = Player(2, playerDistance);
			zone.Add(player);
			return (world, boss, player);
		}
	}
}
