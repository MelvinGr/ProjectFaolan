using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Extensions;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Microsoft.EntityFrameworkCore;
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
		private const uint TheWhisperer = 22211;
		private const uint DesertRaiderSagaris = 22235;
		private const uint CourtyardLotus = 22270;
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
		[InlineData(AvatarFirstForm, 22782u)] // the Avatar's Treasures
		[InlineData(AvatarSecondForm, 22783u)]
		[InlineData(AvatarSecondForm, AvatarLastForm)]
		[InlineData(AvatarLastForm, 22784u)]
		[InlineData(TheWhisperer, DesertRaiderSagaris)]
		[InlineData(CourtyardLotus, Cetriss)]
		[InlineData(Cetriss, EthramFal)]
		public void EachDeath_BringsInWhatComesNext(uint dies, uint comes)
		{
			Assert.Contains(comes, CreatureKits.For(dies)!.Script!.DeathSpawns!.Select(d => d.TemplateId));
		}

		[Fact]
		public void ATreasureChest_NeverStrikesBack()
		{
			var kit = CreatureKits.For(22784)!;

			Assert.True(kit.Rooted);
			Assert.True(kit.StandOff);
			Assert.Empty(kit.Casts);
		}

		// Every item a boss's bag holds is one the shipped database knows, or the bag would spawn with a hole in it.
		[Fact]
		public async Task EveryBossBagItem_IsAShippedItem()
		{
			uint[] carriers = [22783, 22784, DesertRaiderSagaris, 22212, 22213, CourtyardLotus, Cetriss, EthramFal];
			var ids = carriers.SelectMany(t => BossLoot.For(t)!).Distinct().ToList();
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));

			var known = await db.Items.Where(i => ids.Contains(i.Id)).Select(i => i.Id).ToListAsync(TestContext.Current.CancellationToken);

			Assert.Equal(ids.Order(), known.Order());
		}

		[Fact]
		public void TheBossesADeathBrings_StandNowhereUntilThen()
		{
			var summoned = CreatureKits.SummonedTemplateIds.ToHashSet();

			Assert.Subset(summoned, new HashSet<uint> { AvatarFirstForm, AvatarLastForm, Cetriss, EthramFal, DesertRaiderSagaris, 22782, 22783, 22784 });
			Assert.DoesNotContain(AvatarSecondForm, summoned);
			Assert.DoesNotContain(LadyZelandra, summoned);
			Assert.DoesNotContain(CourtyardLotus, summoned);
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

		// The Whisperer speaks its approach line to a player who has stood within 50 units for 7.2 s, once, and again
		// after the player has left beyond 60 and come back.
		[Fact]
		public void TheWhisperer_SpeaksToEachPlayerWhoComesNear()
		{
			var world = new WorldState();
			var zone = world.ZoneFor(3082);
			var boss = Boss(TheWhisperer);
			zone.Add(boss);
			var near = Player(2, 40f);
			var far = Player(3, 55f);
			zone.Add(near);
			zone.Add(far);

			var spoken = new List<BossStep>();
			for (var t = 0; t < 20; t++)
			{
				world.Tick(0.5);
				while (boss.BossSteps.TryDequeue(out var step))
					spoken.Add(step);
			}

			Assert.Equal([new BossStep.SpeakTo(2, 2)], spoken);

			near.Position = new Vector3(70f, 0, 0);
			world.Tick(0.5);
			near.Position = new Vector3(40f, 0, 0);
			for (var t = 0; t < 20; t++)
			{
				world.Tick(0.5);
				while (boss.BossSteps.TryDequeue(out var step))
					spoken.Add(step);
			}

			Assert.Equal(2, spoken.Count(s => s == new BossStep.SpeakTo(2, 2)));
		}

		[Fact]
		public void TheWhisperersApproachLine_IsTheNpcSpecificRecordNamingThePlayer()
		{
			var record = EncounterService.BossLineRecord(0x12fa48a, 399923, 2, BossVoice.NpcSpecific);

			Assert.True(record.AsSpan().IndexOf("SoundSourceNPC=50000:399923;Stockphrase1=npc_specific_stock_02"u8) >= 0);
			Assert.Equal(0x012fa48au, record.ReadU32Be(8)); // the listener the record names
		}

		// 54.1 s into its fight the second Avatar swings and casts its tactics as a second set of spells, and casts no
		// more Smites; its voids go on through the switch on the clock they started on.
		[Fact]
		public void TheSecondAvatar_MovesOnToItsLaterCastsMidFight()
		{
			var (world, _, _) = Fight(AvatarSecondForm, playerDistance: 1f);
			var begun = new List<(double At, uint Spell)>();
			for (var t = 0.5; t <= 90; t += 0.5)
				begun.AddRange(world.Tick(0.5).Where(e => e.Type == WorldTickEffectType.NpcCastAttackBegin).Select(e => (t, e.Entity.CastInFlight!.Cast.SpellBaseId)));

			Assert.Contains(begun, b => b is { Spell: 4928683, At: < 54.1 }); // the opening swing
			Assert.DoesNotContain(begun, b => b is { Spell: 4928683, At: > 54.6 });
			Assert.DoesNotContain(begun, b => b is { Spell: 5064640, At: < 54.1 });
			Assert.Contains(begun, b => b.Spell == 5064640);
			Assert.DoesNotContain(begun, b => b is { Spell: 4928684, At: > 54.6 }); // no Smite after the switch
			Assert.Contains(begun, b => b.Spell == 5065082); // the later Undertow
			Assert.Contains(begun, b => b is { Spell: 4928687, At: > 54.1 }); // the voids go on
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
