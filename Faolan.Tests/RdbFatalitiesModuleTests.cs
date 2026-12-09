using System;
using System.Linq;
using System.Xml.Linq;
using Faolan.Core.Database.Tables;
using Faolan.Importer.Modules;
using Xunit;

namespace Faolan.Tests
{
	// The rdb-fatalities import's parse of one <fatalitygroup> record and its classification of the group, without an
	// RDB present. The record below is RDB 1010219:3964223's head (Fatalitygroup_1H-Sword), trimmed to three entries.
	public class RdbFatalitiesModuleTests
	{
		private const string OneHandSword = """
			<fatalitygroup criteria="23" name="Fatalitygroup_1H-Sword">
				<fatality fatalitychance="5" minlevel="1" name="01_darktemplar_1he_stabheartpush" selftargetanimation="fighting_fatality_darktemplar_1he_stabheartpush_attacker" targetanimation="fighting_fatality_darktemplar_1he_stabheartpush_victim" />
				<fatality fatalitychance="5" minlevel="1" name="01_weapon_1he_decap" selftargetanimation="fighting_fatality_weapon_1he_decap_attacker" targetanimation="fighting_fatality_weapon_1he_decap_victim" />
				<fatality fatalitychance="10" minlevel="5" name="05_guardian_1he_punch_stabchest_kickaway" selftargetanimation="fighting_fatality_guardian_1he_punch_stab_chr" targetanimation="fighting_fatality_guardian_1he_punch_stab_crp" />
			</fatalitygroup>
			""";

		[Fact]
		public void Parse_NumbersTheFinishersFromOneInRecordOrder()
		{
			var group = RdbFatalitiesModule.Parse(3964223, XElement.Parse(OneHandSword));

			Assert.Equal(FatalityGroupKind.Generic, group.Kind);
			Assert.Equal(23u, group.Criteria);
			Assert.Null(group.OffhandCriteria);
			Assert.Equal([1u, 2u, 3u], group.Finishers.Select(f => f.Position));
			Assert.Equal([1u, 1u, 5u], group.Finishers.Select(f => f.MinLevel));
			Assert.Equal("fighting_fatality_weapon_1he_decap_attacker", group.Finishers.ElementAt(1).SelfTargetAnimation);
			Assert.All(group.Finishers, f => Assert.Equal(3964223u, f.GroupId));
		}

		// The weapon-based choice takes the eligible finishers as a prefix, so a record out of minlevel order is refused.
		[Fact]
		public void Parse_RefusesFinishersOutOfMinlevelOrder()
		{
			var shuffled = OneHandSword.Replace("minlevel=\"5\"", "minlevel=\"0\"");

			Assert.Throws<InvalidOperationException>(() => RdbFatalitiesModule.Parse(3964223, XElement.Parse(shuffled)));
		}

		[Theory]
		[InlineData("Fatalitygroup_1H-Sword_and_1H-Blunt", 23u, FatalityGroupKind.Generic)]
		[InlineData("Fatalitygroup_Ranged-Bow", 26u, FatalityGroupKind.Generic)]
		[InlineData("Fatalitygroup_1H-Blunt_and_1H-Dagger", 23u, FatalityGroupKind.Generic)] // 4188947: named Blunt, criteria Sword
		[InlineData("Fatalitygroup_stealth_1hb", 27u, FatalityGroupKind.Stealth)]
		[InlineData("Fatalitygroup_stealth_1he", null, FatalityGroupKind.Stealth)]
		[InlineData("Fatalitygroup_2H-Sword_HoX-Exclusive_EatHeart", 28u, FatalityGroupKind.ClassExclusive)]
		[InlineData("Fatalitygroup_1H-Axe_and_1H-Anything_Conqueror-Exclusive", 24u, FatalityGroupKind.ClassExclusive)]
		[InlineData("Fatalitygroup_1H-Sword_and_1H-Axe_Khitai", 23u, FatalityGroupKind.Khitai)]
		[InlineData("Fatalitygroup_Warmonk_Unarmed", 53u, FatalityGroupKind.Scripted)]
		public void Classify_ByNameAndCriteria(string name, uint? criteria, FatalityGroupKind expected)
		{
			Assert.Equal(expected, RdbFatalitiesModule.Classify(new FatalityGroup { Id = 1, Name = name, Criteria = criteria }));
		}

		// A group of a shape nobody has classified fails the import rather than joining the weapon-based choice.
		[Fact]
		public void Classify_RefusesAnUnknownShape()
		{
			Assert.Throws<InvalidOperationException>(() => RdbFatalitiesModule.Classify(new FatalityGroup { Id = 1, Name = "Fatalitygroup_Something_New", Criteria = 23 }));
		}
	}
}
