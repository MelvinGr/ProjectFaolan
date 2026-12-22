using Faolan.Core.Rdb.Assets;
using Xunit;
using static Faolan.Core.Rdb.Assets.ItemLookResolver;

namespace Faolan.Tests
{
	/// <summary>
	///     <see cref="ItemLookResolver.SelectForGender" />: the gender is all that pairs two variants of a garment, since
	///     their export names need not match.
	/// </summary>
	public class ItemLookGenderTests
	{
		// The Slave Manacles' two wrist meshes, whose names share nothing but the gender word.
		private static readonly WornMesh MaleCuffs = new(700842, @"items\armor\0269_global_cloth_cotton_male_startup_with_handcuffs", true);
		private static readonly WornMesh FemaleCuffs = new(700815, @"items\armor\0270_set_global_cotton_female", true);
		private static readonly WornMesh Neutral = new(720775, @"items\armor\headgear_bandana", false);

		[Fact]
		public void UnpairedNames_StillDropTheOtherGender()
		{
			Assert.Equal([700815u], SelectForGender([MaleCuffs, FemaleCuffs], "Female"));
			Assert.Equal([700842u], SelectForGender([MaleCuffs, FemaleCuffs], "Male"));
		}

		[Fact]
		public void AnItemOfOneGenderOnly_KeepsItsMeshes()
		{
			Assert.Equal([700842u], SelectForGender([MaleCuffs], "Female"));
		}

		[Fact]
		public void GenderNeutralMeshes_AreAlwaysKept()
		{
			Assert.Equal([700815u, 720775u], SelectForGender([MaleCuffs, FemaleCuffs, Neutral], "Female"));
		}

		[Fact]
		public void FemaleIsNotReadAsMale()
		{
			Assert.Equal("Female", FemaleCuffs.Gender);
			Assert.Equal("Male", MaleCuffs.Gender);
			Assert.Null(Neutral.Gender);
		}
	}
}
