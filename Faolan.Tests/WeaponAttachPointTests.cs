using System.Collections.Generic;
using System.Linq;
using Faolan.Core.Rdb.Assets;
using Xunit;

namespace Faolan.Tests
{
	// Where the character viewer hangs a held item: the client's attach-point rules (WeaponAttachPoints) and the
	// ANIMSYS attractor grammar (AttractorTable). The XML below is the shape of the client's humanoid ANIMSYS records.
	public class WeaponAttachPointTests
	{
		private const string Animsys = """
			<animsys skeleton="30677">
			  <attractor name="RightHand" type="1"><relative bone="rig_bone_blade"/></attractor>
			  <attractor name="LeftHip" type="11"><relative bone="rig_bone_offhand_hip"/></attractor>
			  <attractor hidevisualmeshes="yes" name="RightHip" type="12"><relative bone="rig_bone_blade_hip"/></attractor>
			  <attractor name="BowBack" type="127"><relative bone="rig_bone_blade_back">
			    <translation>-0.1 -0.07 -0.05</translation><rotation>0.0 0.0 -30.0566008104</rotation></relative></attractor>
			  <attractor name="NoBone" type="40"><relative/></attractor>
			</animsys>
			""";

		[Fact]
		public void Parse_ReadsTypeBoneAndOffset()
		{
			var table = AttractorTable.Parse(Animsys).ToDictionary(a => a.Type);

			Assert.Equal("rig_bone_blade", table[1].Bone);
			Assert.Equal("RightHip", table[12].Name);
			Assert.Equal([-0.1f, -0.07f, -0.05f], table[127].Translation);
			Assert.Equal(-30.0566f, table[127].RotationDegrees[2], 3);
			Assert.Equal([0f, 0f, 0f], table[11].Translation);
			Assert.False(table.ContainsKey(40)); // an attractor with no bone has nothing to hang from
		}

		[Fact]
		public void MainHand_UsesItsStatsElseTheRightHandAndLeftHip()
		{
			// Marlin Spike's own fields.
			Assert.Equal((1, 11), WeaponAttachPoints.For(6, new Dictionary<uint, uint> { [460] = 1, [461] = 2, [94] = 11, [95] = 12 }));
			Assert.Equal((1, 11), WeaponAttachPoints.For(6, new Dictionary<uint, uint>()));
			Assert.Equal((136, 135), WeaponAttachPoints.For(6, new Dictionary<uint, uint> { [460] = 136, [94] = 135 }));
		}

		[Fact]
		public void OffHand_UsesItsOwnStatsElseTheLeftHandAndRightHip()
		{
			Assert.Equal((2, 12), WeaponAttachPoints.For(8, new Dictionary<uint, uint> { [460] = 1, [94] = 11 }));
			Assert.Equal((6, 103), WeaponAttachPoints.For(8, new Dictionary<uint, uint> { [461] = 6, [95] = 103 }));
		}

		[Fact]
		public void RangedAndAmmo_UseOnePointInBothStates_AndNeedTheStat()
		{
			Assert.Equal((127, 127), WeaponAttachPoints.For(20, new Dictionary<uint, uint> { [96] = 127 }));
			Assert.Null(WeaponAttachPoints.For(20, new Dictionary<uint, uint>()));
			Assert.Null(WeaponAttachPoints.For(21, new Dictionary<uint, uint>()));
			Assert.Null(WeaponAttachPoints.For(5, new Dictionary<uint, uint> { [460] = 1 }));
		}
	}
}
