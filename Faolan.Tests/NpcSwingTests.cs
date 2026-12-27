using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database.Interfaces;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	// An NPC's swing animation is named by a bcc_action_id the client plays only when it belongs to a family the creature
	// can perform. Retail picks the family from the weapon, or, with no weapon, from the body; each family is five ids,
	// one per direction. An unarmed beast sent the humanoid two-handed overhead (48876) stands still while the hit lands,
	// and a crocodile sent the ape's family does too.
	public class NpcSwingTests
	{
		private const uint None = 0;

		[Fact]
		public void AnUnarmedQuadruped_SwingsUnarmed_WithTheBeastFamily()
		{
			var swing = NpcWeapon.Swing(Equip(None, None), NpcBody.Quadruped);

			Assert.Equal(BehaviorId.CombatUnarmed, swing.Behavior);
			// Jungle Ape / Ehtuu-Agh's Panther: 215358 lands as direction 0xCD (lower right), 215359 as 0xCB (overhead).
			Assert.Equal(215358u, swing.ActionFor(SwingDirection.LowerRight));
			Assert.Equal(215359u, swing.ActionFor(SwingDirection.Overhead));
		}

		// Crocodiles, snakes, scorpions, Flesheaters and the necromancer's Mutilators all swing the creature rig's
		// family: 195857 lands as 0xCB (overhead), 195860 as 0xCD (lower right). Sent the ape's family they stand still.
		[Fact]
		public void AnUnarmedCreature_SwingsUnarmed_WithTheCreatureFamily()
		{
			var swing = NpcWeapon.Swing(Equip(None, None), NpcBody.Creature);

			Assert.Same(NpcSwing.UnarmedCreature, swing);
			Assert.Equal(195857u, swing.ActionFor(SwingDirection.Overhead));
			Assert.Equal(195860u, swing.ActionFor(SwingDirection.LowerRight));
		}

		// A Pict archer at melee range: 41920 lands as 0xCB (overhead), 41917 as 0xCA (upper right).
		[Fact]
		public void AnUnarmedHumanoid_SwingsUnarmed_WithTheHumanoidFamily()
		{
			var swing = NpcWeapon.Swing(Equip(None, None), NpcBody.Humanoid);

			Assert.Equal(BehaviorId.CombatUnarmed, swing.Behavior);
			Assert.Equal(41920u, swing.ActionFor(SwingDirection.Overhead));
			Assert.Equal(41917u, swing.ActionFor(SwingDirection.UpperRight));
		}

		[Theory]
		[InlineData(NpcBodies.QuadrupedBcc, false, NpcBody.Quadruped)]
		[InlineData(NpcBodies.CreatureBcc, false, NpcBody.Creature)]
		[InlineData(NpcBodies.HumanoidBcc, false, NpcBody.Humanoid)]
		[InlineData(NpcBodies.CreatureBcc, true, NpcBody.Creature)] // the stat core wins over the morph table
		public void TheBody_IsTheStatCoresBcc(uint bcc, bool hasMorphs, NpcBody expected)
		{
			Assert.Equal(expected, NpcBodies.Of(new NpcStatCore { Bcc = bcc }, hasMorphs));
		}

		[Theory]
		[InlineData(true, NpcBody.Humanoid)]
		[InlineData(false, NpcBody.Creature)]
		public void WithNoStatCore_TheMorphTableDecides(bool hasMorphs, NpcBody expected)
		{
			Assert.Equal(expected, NpcBodies.Of(null, hasMorphs));
		}

		// Pict Panther and Barachan Panther 9261 carry no harvested death; their body still says they die as a cat.
		[Theory]
		[InlineData(NpcBody.Quadruped, 215333u)]
		[InlineData(NpcBody.Creature, 17036u)]
		[InlineData(NpcBody.Humanoid, DeathSequence.HumanoidDeathBehaviorId)]
		public void AnUnharvestedDeath_IsTheBodys(NpcBody body, uint expected)
		{
			Assert.Equal(expected, NpcBodies.DeathBehaviorId(null, body));
		}

		[Fact]
		public void AHarvestedDeath_WinsOverTheBody()
		{
			Assert.Equal(17036u, NpcBodies.DeathBehaviorId(17036, NpcBody.Humanoid));
		}

		[Theory]
		[InlineData(NpcWeapon.TwoHandEdge, None, 41908u)]
		[InlineData(NpcWeapon.TwoHandBlunt, None, 48876u)]
		[InlineData(NpcWeapon.Dagger, NpcWeapon.Dagger, 49728u)]
		[InlineData(NpcWeapon.OneHandEdge, NpcWeapon.OneHandEdge, 43805u)]
		[InlineData(NpcWeapon.OneHandBlunt, NpcWeapon.OneHandEdge, 43805u)]
		[InlineData(NpcWeapon.Polearm, None, 41814u)]
		public void AnArmedHumanoid_SwingsMelee_WithItsWeaponsFamily(uint main, uint off, uint overhead)
		{
			var swing = NpcWeapon.Swing(Equip(main, off), NpcBody.Humanoid);

			Assert.Equal(BehaviorId.CombatMelee, swing.Behavior);
			Assert.Equal(overhead, swing.ActionFor(SwingDirection.Overhead));
		}

		// The two families another capture already pins in a golden: a dagger's lower-right swing is 49731
		// (EnergyCodecTests, NpcComboTests) and a shot's lower-right is 77816 (BehaviorAnimationsTests).
		[Fact]
		public void TheTables_AgreeWithTheExistingGoldens()
		{
			Assert.Equal(49731u, NpcSwing.Dagger.ActionFor(SwingDirection.LowerRight));
			Assert.Equal(77816u, NpcSwing.Ranged.ActionFor(SwingDirection.LowerRight));
		}

		[Fact]
		public void ABow_SwingsRanged()
		{
			Assert.Equal(BehaviorId.CombatRanged, NpcWeapon.Swing(Equip(NpcWeapon.Bow, None), NpcBody.Humanoid).Behavior);
		}

		[Fact]
		public void AOneHanderAndShield_KeepsTheFallbackFamily()
		{
			Assert.Same(NpcSwing.ArmedFallback, NpcWeapon.Swing(Equip(NpcWeapon.OneHandEdge, NpcWeapon.Shield), NpcBody.Humanoid));
		}

		// Retail dresses the Rock Adder (9023) in an axe and a shield and it still swings the creature rig's unarmed family,
		// on all 65 captured swings. The body it states decides what it wields.
		[Theory]
		[InlineData(NpcBodies.CreatureBcc)]
		[InlineData(NpcBodies.QuadrupedBcc)]
		public void ANonHumanoid_WieldsNothing_WhateverItWears(uint bcc)
		{
			Assert.Null(NpcWeapon.WieldedBy(new NpcStatCore { Bcc = bcc }, Equip(NpcWeapon.OneHandEdge, NpcWeapon.Shield)));
		}

		// Only a stated body disarms: with no stat core, or a Bcc nobody has mapped, the body is a guess.
		[Fact]
		public void AHumanoidOrUnstatedBody_WieldsWhatItWears()
		{
			var worn = Equip(NpcWeapon.OneHandEdge, NpcWeapon.Shield);

			Assert.Same(worn, NpcWeapon.WieldedBy(new NpcStatCore { Bcc = NpcBodies.HumanoidBcc }, worn));
			Assert.Same(worn, NpcWeapon.WieldedBy(new NpcStatCore { Bcc = 1 }, worn));
			Assert.Same(worn, NpcWeapon.WieldedBy(null, worn));
		}

		// The shipped placements through the real zone load: the snakes come out unarmed, the Picts around them still armed.
		[Fact]
		public async Task TheAcheronianRuinsRockAdders_LoadWithTheCreatureSwingAndNoCombo()
		{
			var repo = new DatabaseRepository(new TestDb.ContextFactory(TestDb.ReadOnly(TestDb.GameDatabase)));
			var sim = TestWorld.Build(repo).Sim;
			var combos = new ComboService(repo, NullLogger.Instance);
			var ambient = new AmbientPoolService(sim, repo, new RuntimeHandleAllocator(), combos, NullLogger.Instance);
			await new ZonePopulationLoader(sim, repo, repo, combos, ambient, NullLogger.Instance).EnsureZoneNpcs(4025, 1, ConanClass.Barbarian);

			var npcs = sim.World.ZoneFor(4025, 1).Entities.Where(e => !e.IsPlayer).ToList();
			var adders = npcs.Where(e => e.Name == "Rock Adder").ToList();

			Assert.NotEmpty(adders);
			Assert.All(adders, adder =>
			{
				Assert.Same(NpcSwing.UnarmedCreature, adder.Swing);
				Assert.Equal(0u, adder.MeleeComboId);
				Assert.Empty(adder.ClassComboIds);
			});
			Assert.Contains(npcs, e => e.Name == "Pict Fighter" && e.Swing.Behavior == BehaviorId.CombatMelee && e.MeleeComboId != 0);
		}

		// An armed NPC swings its weapon whatever its body says, so a mis-read body cannot cost an armed mob its swing.
		[Fact]
		public void AnArmedNpc_SwingsItsWeapon_WhateverItsBody()
		{
			Assert.Same(NpcSwing.TwoHandEdge, NpcWeapon.Swing(Equip(NpcWeapon.TwoHandEdge, None), NpcBody.Creature));
		}

		[Fact]
		public void EveryFamily_HasOneIdPerDirection()
		{
			foreach (var swing in new[] { NpcSwing.TwoHandEdge, NpcSwing.TwoHandBlunt, NpcSwing.Dagger, NpcSwing.DualOneHand, NpcSwing.Polearm, NpcSwing.UnarmedHumanoid, NpcSwing.UnarmedCreature, NpcSwing.UnarmedBeast, NpcSwing.Ranged })
			{
				Assert.Equal(5, swing.Actions.Length);
				Assert.Equal(5, new HashSet<uint>(swing.Actions).Count);
			}
		}

		private static List<INpcEquipment> Equip(uint main, uint off)
		{
			var rows = new List<INpcEquipment>();
			if (main != None)
				rows.Add(new NpcEquipment { Pos = NpcWeapon.MainHandPos, Item = new Item { SearchCategory = main } });
			if (off != None)
				rows.Add(new NpcEquipment { Pos = NpcWeapon.OffHandPos, Item = new Item { SearchCategory = off } });

			return rows;
		}
	}
}
