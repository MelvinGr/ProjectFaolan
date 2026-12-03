using System.Collections.Generic;
using Faolan.Core.Database.Interfaces;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.GameServer.Combat;
using Xunit;

namespace Faolan.Tests
{
	// An NPC's swing animation is named by a bcc_action_id the client plays only when it belongs to a family the creature
	// can perform. Retail picks the family from the weapon, or, with no weapon, from the body; each family is five ids,
	// one per direction. An unarmed beast sent the humanoid two-handed overhead (48876) stands still while the hit lands.
	public class NpcSwingTests
	{
		private const uint None = 0;

		[Fact]
		public void AnUnarmedBeast_SwingsUnarmed_WithTheBeastFamily()
		{
			var swing = NpcWeapon.Swing(Equip(None, None), humanoid: false);

			Assert.Equal(BehaviorId.CombatUnarmed, swing.Behavior);
			// Jungle Ape / Ehtuu-Agh's Panther: 215358 lands as direction 0xCD (lower right), 215359 as 0xCB (overhead).
			Assert.Equal(215358u, swing.ActionFor(SwingDirection.LowerRight));
			Assert.Equal(215359u, swing.ActionFor(SwingDirection.Overhead));
		}

		[Fact]
		public void AnUnarmedHumanoid_SwingsUnarmed_WithTheHumanoidFamily()
		{
			var swing = NpcWeapon.Swing(Equip(None, None), humanoid: true);

			Assert.Equal(BehaviorId.CombatUnarmed, swing.Behavior);
			// Slave of Acheron: 195857 lands as 0xCB (overhead).
			Assert.Equal(195857u, swing.ActionFor(SwingDirection.Overhead));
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
			var swing = NpcWeapon.Swing(Equip(main, off), humanoid: true);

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
			Assert.Equal(BehaviorId.CombatRanged, NpcWeapon.Swing(Equip(NpcWeapon.Bow, None), humanoid: true).Behavior);
		}

		[Fact]
		public void AOneHanderAndShield_KeepsTheFallbackFamily()
		{
			Assert.Same(NpcSwing.ArmedFallback, NpcWeapon.Swing(Equip(NpcWeapon.OneHandEdge, NpcWeapon.Shield), humanoid: true));
		}

		// A humanoid whose morphs were never harvested reads as a beast, but an armed one still swings its weapon.
		[Fact]
		public void AnArmedNpc_SwingsItsWeapon_WhateverItsBody()
		{
			Assert.Same(NpcSwing.TwoHandEdge, NpcWeapon.Swing(Equip(NpcWeapon.TwoHandEdge, None), humanoid: false));
		}

		[Fact]
		public void EveryFamily_HasOneIdPerDirection()
		{
			foreach (var swing in new[] { NpcSwing.TwoHandEdge, NpcSwing.TwoHandBlunt, NpcSwing.Dagger, NpcSwing.DualOneHand, NpcSwing.Polearm, NpcSwing.UnarmedHumanoid, NpcSwing.UnarmedBeast, NpcSwing.Ranged })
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
