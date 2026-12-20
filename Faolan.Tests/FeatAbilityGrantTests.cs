using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Enums;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     The special abilities feats grant: through <c>FeatAbilityGrant</c> for a feat the player trains, and through
	///     the class schedule (<c>ClassAbility</c>) for the auto-trained ones. The oracle is the two level-80 login kits
	///     a player sent: a Barbarian and a Tempest of Set.
	/// </summary>
	public class FeatAbilityGrantTests
	{
		/// <summary>
		///     The Barbarian's eight "Ability - &lt;name&gt;" feats, by wire id, each with the ability she holds for it. No
		///     class row grants any of the eight; the feat is the only source.
		/// </summary>
		[Theory]
		[InlineData(120100u, "Blitz")]
		[InlineData(120500u, "Haste")]
		[InlineData(121100u, "Dance of Death")]
		[InlineData(121700u, "Too Many to Count")]
		[InlineData(121900u, "Savage Fury")]
		[InlineData(122104u, "Impale")]
		[InlineData(122200u, "Armageddon Falls")]
		[InlineData(124904u, "Overpower")]
		public async Task AnAbilityFeat_GrantsItsAbility(uint wireFeatId, string ability)
		{
			var repo = new DatabaseRepository(new TestDb.ContextFactory(TestDb.ReadOnly(TestDb.GameDatabase)));

			var granted = await repo.GetAbilitiesGrantedByFeats([wireFeatId]);

			Assert.Equal([ability], granted.Select(a => a.Name));
			Assert.All(granted, a => Assert.True(a.IsGrantable));
		}

		/// <summary>No feats, no abilities - and no query: login asks this for every character, most of whom have none.</summary>
		[Fact]
		public async Task NoFeats_GrantNothing()
		{
			var repo = new DatabaseRepository(new TestDb.ContextFactory(TestDb.ReadOnly(TestDb.GameDatabase)));

			Assert.Empty(await repo.GetAbilitiesGrantedByFeats([]));
		}

		/// <summary>
		///     Fury of the Slave grants Furious Inspiration for the Tortage levels to every class, but only the
		///     Conqueror keeps it: the level-80 Barbarian's and Tempest of Set's kits lack it, the Conqueror's carries it.
		/// </summary>
		[Fact]
		public async Task FuriousInspiration_IsTheConquerorsAlone()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var rows = await db.ClassAbilities.AsNoTracking().Where(c => c.Ability.Name == "Furious Inspiration").ToListAsync(ct);

			Assert.Equal([(ConanClass.Conqueror, (byte)1)], rows.Select(r => (r.Class, r.Level)));
		}

		/// <summary>
		///     Rows the client's schedule states and the seed lacked: the Tempest of Set's Spellweaving (held by the
		///     captured level 80), and the Conqueror's, Guardian's and Dark Templar's own kit.
		/// </summary>
		[Theory]
		[InlineData(ConanClass.TempestOfSet, "Spellweaving", 50)]
		[InlineData(ConanClass.Conqueror, "Plant Banner", 5)]
		[InlineData(ConanClass.Conqueror, "Defensive Stance", 15)]
		[InlineData(ConanClass.Conqueror, "Discipline: Will of Onslaught", 30)]
		[InlineData(ConanClass.Guardian, "Irritate", 15)]
		[InlineData(ConanClass.Guardian, "Charge", 18)]
		[InlineData(ConanClass.DarkTemplar, "Irritate", 15)]
		[InlineData(ConanClass.DarkTemplar, "Charge", 18)]
		public async Task TheSchedule_GrantsTheClassItsAbility(ConanClass cls, string ability, byte level)
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var row = await db.ClassAbilities.AsNoTracking().SingleOrDefaultAsync(c => c.Class == cls && c.Ability.Name == ability, ct);

			Assert.NotNull(row);
			Assert.Equal(level, row.Level);
		}
	}
}
