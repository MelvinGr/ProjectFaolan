using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Protocol;
using Faolan.Core.Rdb;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	// A creature fights whoever tops its threat list. The rules are retail's threat meter's: the target held the top
	// total in 2,108 of 2,129 raid-boss snapshots, and a taunt's threat fades to nothing.
	public class ThreatTests
	{
		private const uint Tank = 2;
		private const uint Mage = 3;
		private const uint Pet = 4;

		[Fact]
		public void Top_IsTheHighestTotal_AndATieStaysWithTheCurrentTarget()
		{
			var threat = new ThreatList();
			threat.AddDamage(Tank, 100);
			threat.AddDamage(Mage, 100);

			Assert.Equal(Tank, threat.Top(_ => true, Tank));
			Assert.Equal(Mage, threat.Top(_ => true, Mage));

			threat.AddDamage(Mage, 1); // no margin: retail turned with the new target under 10% ahead in 57 of 118 switches
			Assert.Equal(Mage, threat.Top(_ => true, Tank));
			Assert.Equal(Tank, threat.Top(h => h != Mage, Mage));
		}

		[Fact]
		public void APetsDamage_IsWorthAQuarterOfAPlayers()
		{
			var threat = new ThreatList();
			threat.AddDamage(Tank, 40);
			threat.AddDamage(Pet, 40, byPet: true);

			Assert.Equal(4000, threat.Total(Tank));
			Assert.Equal(1000, threat.Total(Pet));
		}

		[Fact]
		public void TemporaryThreat_Fades_WhileDamageStays()
		{
			var threat = new ThreatList();
			threat.AddDamage(Tank, 10);
			threat.Add(Tank, 1_000_000, temporary: true);

			threat.Advance(1);
			Assert.Equal(1000 + 800_000, threat.Total(Tank), 3);

			for (var i = 0; i < 1000; i++)
				threat.Advance(0.1);
			Assert.Equal(1000, threat.Total(Tank));
		}

		[Fact]
		public void Steps_MoveOnePlace_AndToTheTop()
		{
			var threat = new ThreatList();
			threat.AddDamage(1, 10);
			threat.AddDamage(Tank, 20);
			threat.AddDamage(Mage, 30);

			threat.StepUp(1);
			Assert.Equal([Mage, 1u, Tank], Order(threat));
			threat.StepToTop(Tank);
			Assert.Equal([Tank, Mage, 1u], Order(threat));
			threat.StepDown(Tank);
			Assert.Equal([Mage, Tank, 1u], Order(threat));

			// The first and the last have nowhere to go, and a detaunt puts nobody on the list.
			threat.StepUp(Mage);
			threat.StepDown(1);
			threat.Add(9, -500, temporary: false);
			Assert.Equal([Mage, Tank, 1u], Order(threat));
		}

		[Fact]
		public void AMob_TurnsOnWhoeverHurtsItMost_NotOnWhoeverStandsNearest()
		{
			var (world, npc, tank, mage) = Fight();
			world.Tick(0.1);
			Assert.Same(tank, npc.AggroTarget); // nobody has hit it: the one it noticed first

			npc.Threat.AddDamage(Mage, 50);
			world.Tick(0.1);
			Assert.Same(mage, npc.AggroTarget);

			npc.Threat.AddDamage(Tank, 40);
			world.Tick(0.1);
			Assert.Same(mage, npc.AggroTarget);
			npc.Threat.AddDamage(Tank, 20);
			world.Tick(0.1);
			Assert.Same(tank, npc.AggroTarget);
		}

		// Retail tells a player the creature hates them as they come onto its list, target or not, and says nothing when
		// it turns: none of 128 captured switches carries a record for the new target.
		[Fact]
		public void APlayerIsToldOnce_WhenTheyJoinTheList_AndNobodyIsWhenItTurns()
		{
			var (world, npc, tank, mage) = Fight();
			Assert.Same(tank, Assert.Single(world.Tick(0.1), IsAggro).Target);

			npc.Threat.AddDamage(Tank, 50);
			npc.Threat.AddDamage(Mage, 10);
			var told = Assert.Single(world.Tick(0.1), IsAggro);
			Assert.Equal(WorldTickEffectType.NpcHatesPlayer, told.Type);
			Assert.Same(mage, told.Target);
			Assert.Same(tank, npc.AggroTarget);

			foreach (var (hitter, damage) in new[] { (Mage, 100), (Tank, 100), (Mage, 100) })
			{
				npc.Threat.AddDamage(hitter, damage);
				Assert.DoesNotContain(world.Tick(0.1), IsAggro);
				Assert.Equal(hitter, npc.AggroTarget!.Handle);
			}

			static bool IsAggro(WorldTickEffect e)
			{
				return e.Type is WorldTickEffectType.NpcEnterCombat or WorldTickEffectType.NpcHatesPlayer;
			}
		}

		// A boss put back in its first form after a wipe owes the last raid nothing: they were let go with the second.
		[Fact]
		public void ForgettingAFight_ForgetsWhomItWasFighting()
		{
			var (world, npc, _, _) = Fight();
			npc.Threat.AddDamage(Mage, 50);
			world.Tick(0.1);
			Assert.Equal(2, npc.AggroSentTo.Count);

			npc.ForgetFight();
			npc.StandAnew();

			Assert.Empty(npc.AggroSentTo);
			Assert.Equal(0, npc.Threat.Count);
		}

		[Fact]
		public void WhenItsTargetDies_ItTurnsOnTheNext_AndLetsTheDeadPlayerGo()
		{
			var (world, npc, tank, mage) = Fight();
			npc.Threat.AddDamage(Tank, 50);
			npc.Threat.AddDamage(Mage, 10);
			world.Tick(0.1);
			Assert.Same(tank, npc.AggroTarget);

			tank.Vitals!.ApplyHealthDelta(-100);
			var effects = world.Tick(0.1);

			Assert.Same(mage, npc.AggroTarget);
			Assert.True(npc.InCombat);
			Assert.False(npc.Route.Returning);
			Assert.False(npc.Threat.Contains(Tank));
			Assert.Same(tank, Assert.Single(effects, e => e.Type == WorldTickEffectType.NpcAggroReleased).Target);
		}

		// Each player whose client was put in combat is owed one release, or it stays there.
		[Theory]
		[InlineData(true)]
		[InlineData(false)]
		public void TheEndOfAFight_ReleasesEveryPlayerItTurnedOn(bool killed)
		{
			var (world, npc, tank, mage) = Fight();
			world.Tick(0.1);
			npc.Threat.AddDamage(Mage, 50);
			world.Tick(0.1);

			if (killed)
			{
				npc.Vitals.ApplyHealthDelta(-1000);
				npc.MarkDead();
			}
			else
				npc.Position = new Vector3(500, 0, 0);

			var released = world.Tick(0.1).Where(e => e.Type is WorldTickEffectType.NpcAggroReleased or WorldTickEffectType.NpcExitCombat).Select(e => e.Target).ToList();
			Assert.Equal(2, released.Count);
			Assert.Contains(tank, released);
			Assert.Contains(mage, released);
			Assert.Equal(0, npc.Threat.Count);
			Assert.Empty(npc.AggroSentTo);
		}

		[Fact]
		public void APetOnTopOfTheList_IsAttacked_AndItsDeathTurnsTheMobOnAPlayer()
		{
			var (world, npc, tank, _) = Fight();
			var pet = AddPet(world, Tank);
			world.Tick(0.1);
			npc.Threat.AddDamage(Pet, 1000, byPet: true);
			npc.Threat.AddDamage(Tank, 1);

			// It swings at the pet. The hate records name players only, so none goes out.
			var effects = Run(world, 40);
			Assert.Contains(effects, e => e.Type == WorldTickEffectType.NpcFaceTarget && e.Entity == npc && e.Target == pet);
			Assert.All(effects.Where(e => e.Type == WorldTickEffectType.NpcAttack), e => Assert.Same(pet, e.Target));
			Assert.Contains(effects, e => e.Type == WorldTickEffectType.NpcAttack);
			Assert.DoesNotContain(effects, e => e.Type == WorldTickEffectType.NpcHatesPlayer);
			Assert.Same(tank, npc.AggroTarget);

			pet.Vitals!.ApplyHealthDelta(-1000);
			pet.MarkDead();
			effects = Run(world, 40);
			Assert.All(effects.Where(e => e.Type == WorldTickEffectType.NpcAttack), e => Assert.Same(tank, e.Target));
			Assert.Contains(effects, e => e.Type == WorldTickEffectType.NpcAttack);
			Assert.True(npc.InCombat);
		}

		// The owner dying does not end the fight with the pet, and lets the dead player's client go. The next player it
		// notices is told as they come onto its list, before it has done with the pet.
		[Fact]
		public void WithThePetOnTop_ADeadOwnerIsReleased_AndTheNextPlayerIsStillTold()
		{
			var (world, npc, tank, mage) = Fight();
			var pet = AddPet(world, Tank);
			world.Tick(0.1);
			npc.Threat.AddDamage(Pet, 1000, byPet: true);
			world.Tick(0.1);

			tank.Vitals!.ApplyHealthDelta(-100);
			var effects = world.Tick(0.1);
			Assert.Same(tank, Assert.Single(effects, e => e.Type == WorldTickEffectType.NpcAggroReleased).Target);
			Assert.Same(mage, Assert.Single(effects, e => e.Type == WorldTickEffectType.NpcHatesPlayer).Target);
			Assert.True(npc.InCombat);
			Assert.False(npc.Route.Returning);

			pet.Vitals!.ApplyHealthDelta(-1000);
			pet.MarkDead();
			Assert.DoesNotContain(world.Tick(0.1), e => e.Type == WorldTickEffectType.NpcHatesPlayer);
			Assert.Same(mage, npc.AggroTarget);
		}

		[Fact]
		public void ASocialPet_IsNeverAttacked()
		{
			var (world, npc, tank, _) = Fight();
			AddPet(world, Tank).PetIsCombat = false;
			world.Tick(0.1);
			npc.Threat.AddDamage(Pet, 1000, byPet: true);
			npc.Threat.AddDamage(Tank, 1);
			var swings = Run(world, 40).Where(e => e.Type == WorldTickEffectType.NpcAttack).ToList();
			Assert.NotEmpty(swings);
			Assert.All(swings, e => Assert.Same(tank, e.Target));
		}

		// A swing on a player lowers the bar through its own attack record, so a health update or StatDamageIIR beside it
		// would count the hit twice. Only the killing one is pushed.
		[Fact]
		public async Task ASwingOnAPlayer_PushesHealthOnlyWhenItKills()
		{
			var combat = new NpcCombatService(TestWorld.Build().BuffTicks, NullLogger.Instance);
			var output = new RecordingWorldOutbound();
			combat.BindOutbound(output);
			var player = new WorldEntity(Tank, 4010, true, "Tank", new RecordingNetworkClient(Tank)) { Vitals = EntityVitals.FromMax(100000, 0, 100), Level = 10 };

			await combat.ApplyNpcAttack(Mob(), player);
			Assert.InRange(player.Vitals.Health, 1u, 99999u);
			Assert.Equal((0, 0), (output.VitalsPushes, output.StatDamages));

			player.Vitals.Health = 1;
			await combat.ApplyNpcAttack(Mob(), player);
			Assert.True(player.Vitals.IsDead);
			Assert.Equal((1, 0), (output.VitalsPushes, output.StatDamages));
		}

		// The owner sees the swing's number and the pet's health, and on the killing hit loses the pet from the bar before
		// it dies.
		[Fact]
		public async Task ASwingOnAPet_TakesItsHealth_AndTheKillingOneUnbindsItFromItsOwner()
		{
			var combat = new NpcCombatService(TestWorld.Build().BuffTicks, NullLogger.Instance);
			combat.BindOutbound(new RecordingWorldOutbound());
			var client = new RecordingNetworkClient(Tank);
			var owner = new WorldEntity(Tank, 4010, true, "Owner", client) { Vitals = EntityVitals.FromMax(100, 0, 100), Level = 10 };
			var npc = Mob();
			var pet = NewPet(Tank);
			owner.Knowledge.Known.Add(npc.Handle);
			owner.Knowledge.Known.Add(pet.Handle);

			await combat.ApplyNpcAttackOnPet(npc, pet, [owner]);
			Assert.InRange(pet.Vitals!.Health, 1u, 999u);
			Assert.False(pet.IsDead);
			Assert.DoesNotContain(Bodies(), b => BinaryPrimitives.ReadUInt32BigEndian(b) == (uint)IirTypes.PetIIR);

			pet.Vitals.ApplyHealthDelta(1 - (int)pet.Vitals.Health);
			await combat.ApplyNpcAttackOnPet(npc, pet, [owner]);
			Assert.True(pet.IsDead);
			Assert.True(pet.DropsNoLoot);
			var removed = PetCodec.Parse(Assert.Single(Bodies(), b => BinaryPrimitives.ReadUInt32BigEndian(b) == (uint)IirTypes.PetIIR));
			Assert.Equal((Tank, PetCodec.ModeRemove, Pet), (removed.Owner, removed.Mode, removed.Pet));

			List<byte[]> Bodies()
			{
				return client.Sent.Select(p => Rpc.Parse(p).Body.ToArray()).Where(b => b.Length >= 8).Select(b => b[4..]).ToList();
			}
		}

		[Fact]
		public void AnAreaCast_HitsAPetBesideItsOwner_ButNotASocialOne()
		{
			var npc = Mob();
			var tank = Player(Tank, 2);
			var pet = NewPet(Tank);
			var social = NewPet(Tank);
			social.PetIsCombat = false;
			var cast = new CreatureCastAttack(1, 1, 1, 30, 10) { Area = 10 };
			Assert.Equal([tank, pet], NpcCombatService.Victims(npc, tank, [tank, pet, social], cast));
		}

		[Theory]
		[InlineData(10, 1100)]
		[InlineData(-12, 880)]
		[InlineData(-150, 0)]
		public void TheHateModifier_ScalesTheThreatOfAHit(int modifier, double expected)
		{
			var threat = new ThreatList();
			threat.AddDamage(Tank, 10, hateModifier: modifier);
			Assert.Equal(expected, threat.Total(Tank), 6);
		}

		// Feats and running buffs add up, below zero included, and nothing is reported for sending.
		[Fact]
		public void TheHateModifier_IsTheSumOfFeatsAndBuffs()
		{
			const uint stance = 792556, covenant = 220493;
			var catalog = BuffStatEffects.BuildCatalog([Hate(stance, 0, 5), Hate(covenant, 0, 5)]);
			var player = Player(Tank, 0);
			player.GearBonuses = new Dictionary<CharacterStatId, int> { [CharacterStatId.HateModifier] = -3 };

			BuffStatEffects.Recompute(player, catalog);
			Assert.Equal(-3, player.HateModifier);

			Wear(player, stance);
			Wear(player, covenant);
			Assert.DoesNotContain(BuffStatEffects.Recompute(player, catalog), c => c.Stat == CharacterStatId.HateModifier);
			Assert.Equal(7, player.HateModifier);

			player.ActiveBuffs.Clear();
			BuffStatEffects.Recompute(player, catalog);
			Assert.Equal(-3, player.HateModifier);
		}

		// Skulk's own rows: one per rank of the feat behind it, each excluding the next.
		[Theory]
		[InlineData(new uint[0], 0)]
		[InlineData(new uint[] { 243600 }, -5)]
		[InlineData(new uint[] { 243600, 243601 }, -8)]
		[InlineData(new uint[] { 243600, 243601, 243602 }, -12)]
		public void ARankedBuff_CountsOnlyTheRankTrained(uint[] feats, int expected)
		{
			const uint skulk = 1126113;
			var rows = new[] { Hate(skulk, 0, -5), Hate(skulk, 1, -8), Hate(skulk, 2, -12) };
			var conditions = new[]
			{
				When(0, 0, 100, 0), When(0, 1, 93, 243600), When(0, 2, 103, 243601), When(0, 3, 4, 0),
				When(1, 0, 100, 0), When(1, 1, 93, 243601), When(1, 2, 103, 243602), When(1, 3, 4, 0),
				When(2, 0, 100, 0), When(2, 1, 93, 243602)
			};
			var player = Player(Tank, 0);
			player.TrainedFeats = feats.ToHashSet();
			Wear(player, skulk);
			BuffStatEffects.Recompute(player, BuffStatEffects.BuildCatalog(rows, conditions.ToLookup(c => (c.SpellId, c.Sequence))));
			Assert.Equal(expected, player.HateModifier);

			static SpellStatEffectCriterion When(uint sequence, byte pos, uint op, uint value)
			{
				return new SpellStatEffectCriterion { SpellId = skulk, Sequence = sequence, Pos = pos, Operator = op, Value = value };
			}
		}

		private static SpellStatEffect Hate(uint spell, uint sequence, int amount)
		{
			return new SpellStatEffect { SpellId = spell, Sequence = sequence, StatId = CharacterStatId.HateModifier, EffectKind = 53045, Amount = amount };
		}

		private static void Wear(WorldEntity player, uint spell)
		{
			player.ActiveBuffs[(spell << 8) | 1] = new ActiveBuff((spell << 8) | 1, player.Handle, DateTimeOffset.UtcNow, 60);
		}

		private static List<WorldTickEffect> Run(WorldState world, int ticks)
		{
			return Enumerable.Range(0, ticks).SelectMany(_ => world.Tick(0.1)).ToList();
		}

		private static WorldEntity AddPet(WorldState world, uint owner)
		{
			var pet = NewPet(owner);
			world.Place(pet, 4010, pet.Position, Quaternion.Identity);
			return pet;
		}

		private static WorldEntity NewPet(uint owner)
		{
			var pet = WorldEntity.ForNpc(Pet, 4010, new Vector3(-1, 0, 0), Quaternion.Identity, "Pet", EntityVitals.FromMax(1000, 0, 1000));
			pet.OwnerHandle = owner;
			pet.PetIsCombat = true;
			return pet;
		}

		[Fact]
		public void Goad_TakesTheMob_AndItReturnsToTheMageOnceTheTauntHasFaded()
		{
			var (world, npc, tank, mage) = Fight();
			world.Tick(0.1);
			npc.Threat.AddDamage(Mage, 1000);
			world.Tick(0.1);
			Assert.Same(mage, npc.AggroTarget);

			// Goad's own record (3478910): 1,000,000 of threat kind 6.
			Assert.True(SpellThreatService.Apply(npc.Threat, npc, Tank, Change(GameActionTypes.HateValueAdd, 1_000_000, 6), 0));
			world.Tick(0.1);
			Assert.Same(tank, npc.AggroTarget);

			for (var i = 0; i < 200; i++)
				world.Tick(0.1);
			Assert.Same(mage, npc.AggroTarget);
		}

		[Fact]
		public void AForcedEngage_HoldsTheMobWhateverTheListSays_UntilItRunsOut()
		{
			var (world, npc, tank, mage) = Fight();
			npc.Threat.AddDamage(Mage, 1000);
			world.Tick(0.1);

			Assert.True(SpellThreatService.Apply(npc.Threat, npc, Tank, Change(GameActionTypes.OverrideMostHatedTarget), 3500));
			world.Tick(0.1);
			Assert.Same(tank, npc.AggroTarget);

			npc.ForcedTarget = (Tank, DateTimeOffset.UtcNow.AddSeconds(-1));
			world.Tick(0.1);
			Assert.Same(mage, npc.AggroTarget);

			// The same element on a spell with no duration holds nobody.
			Assert.False(SpellThreatService.Apply(npc.Threat, npc, Tank, Change(GameActionTypes.OverrideMostHatedTarget), 0));
			Assert.Null(npc.ForcedTarget);
		}

		[Theory]
		[InlineData(50, 0.5)] // Detaunt (-50%)
		[InlineData(125, 1.25)] // Taunt (+25%)
		[InlineData(0, 0)] // Detaunt (Clear)
		[InlineData(-50, 0.5)] // Dark Meditation, which Misdirection casts: "by 50%"
		public void HateModify_ScalesWhatIsThere(int amount, double left)
		{
			var npc = Mob();
			npc.Threat.AddDamage(Mage, 10);
			SpellThreatService.Apply(npc.Threat, npc, Mage, Change(GameActionTypes.HateModify, amount, -1), 0);
			Assert.Equal(1000 * left, npc.Threat.Total(Mage), 6);
			Assert.True(npc.Threat.Contains(Mage));
		}

		private static SpellHateEffect Change(uint kind, int amount = 0, int type = -1)
		{
			return new SpellHateEffect { Kind = kind, Amount = amount, HateType = type };
		}

		private static uint[] Order(ThreatList threat)
		{
			return threat.Handles.OrderByDescending(threat.Total).ToArray();
		}

		// A mob with the tank beside it and the mage further off, both in its sight.
		private static (WorldState World, WorldEntity Npc, WorldEntity Tank, WorldEntity Mage) Fight()
		{
			var world = new WorldState();
			var npc = Mob();
			var tank = Player(Tank, 2);
			var mage = Player(Mage, 10);
			foreach (var e in new List<WorldEntity> { npc, tank, mage })
				world.Place(e, 4010, e.Position, Quaternion.Identity);
			return (world, npc, tank, mage);
		}

		private static WorldEntity Mob()
		{
			var npc = WorldEntity.ForNpc(1, 4010, Vector3.Zero, Quaternion.Identity, "Mob", EntityVitals.FromMax(1000, 0, 1000));
			npc.Hostile = true;
			return npc;
		}

		private static WorldEntity Player(uint handle, float x)
		{
			return new WorldEntity(handle, 4010, true, $"P{handle}", null!) { Position = new Vector3(x, 0, 0), Vitals = EntityVitals.FromMax(100, 0, 100) };
		}
	}
}
