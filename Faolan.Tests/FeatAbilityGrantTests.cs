using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.GameServer.Feats;
using Faolan.GameServer.Progression;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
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
		///     class row grants any of the eight; the feat is the only source. A feat also brings what its prerequisites
		///     grant (Armageddon Falls stands on Impale, which stands on Overpower), so the check is for the feat's own.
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

			var granted = await repo.GetAbilitiesGrantedByFeats([wireFeatId], ConanClass.Barbarian);

			Assert.Contains(ability, granted.Select(a => a.Name));
			Assert.All(granted, a => Assert.True(a.IsGrantable));
		}

		/// <summary>No feats, no abilities - and no query: login asks this for every character, most of whom have none.</summary>
		[Fact]
		public async Task NoFeats_GrantNothing()
		{
			var repo = new DatabaseRepository(new TestDb.ContextFactory(TestDb.ReadOnly(TestDb.GameDatabase)));

			Assert.Empty(await repo.GetAbilitiesGrantedByFeats([], ConanClass.Barbarian));
		}

		/// <summary>
		///     Fury of the Slave is auto-trained for every class at levels 1 to 4, but its grant of Furious Inspiration is
		///     conditioned on SpecializedClass == 22: only the captured Conqueror holds it, the level-80 Barbarian and
		///     Tempest of Set do not.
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
		[InlineData(ConanClass.Conqueror, "Charge", 18)]
		[InlineData(ConanClass.Guardian, "Irritate", 15)]
		[InlineData(ConanClass.DarkTemplar, "Irritate", 15)]
		public async Task TheSchedule_GrantsTheClassItsAbility(ConanClass cls, string ability, byte level)
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var row = await db.ClassAbilities.AsNoTracking().SingleOrDefaultAsync(c => c.Class == cls && c.Ability.Name == ability, ct);

			Assert.NotNull(row);
			Assert.Equal(level, row.Level);
		}
			/// <summary>
		///     The Charge the catalog holds (4231696, tag NXSX) is the Conqueror's: the feat that schedules Charge grants
		///     it where SpecializedClass == 22 and another, uncaptured one everywhere else.
		/// </summary>
		[Fact]
		public async Task TheCataloguedCharge_IsTheConquerorsAlone()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ct = TestContext.Current.CancellationToken;

			var classes = await db.ClassAbilities.AsNoTracking().Where(c => c.AbilityId == 4231696).Select(c => c.Class).ToListAsync(ct);

			Assert.Equal([ConanClass.Conqueror], classes);
		}

		/// <summary>
		///     Basic Riding grants one Quick Dismount to a rogue (Archetype == 3) and the other to everyone else: the
		///     captured Barbarian holds 3499211, the captured Tempest of Set 3907149.
		/// </summary>
		[Theory]
		[InlineData(ConanClass.Barbarian, 3499211u)]
		[InlineData(ConanClass.Assassin, 3499211u)]
		[InlineData(ConanClass.TempestOfSet, 3907149u)]
		[InlineData(ConanClass.Guardian, 3907149u)]
		public async Task BasicRiding_GrantsTheQuickDismountOfTheArchetype(ConanClass cls, uint quickDismount)
		{
			var repo = new DatabaseRepository(new TestDb.ContextFactory(TestDb.ReadOnly(TestDb.GameDatabase)));

			var granted = await repo.GetAbilitiesGrantedByFeats([299900u], cls);

			Assert.Equal([quickDismount], granted.Select(a => a.Id));
		}

		/// <summary>
		///     Riding runs past the last rank that grants anything (299903, then 3097xx), and the feat list keeps the top
		///     rank only, so a rider at 309707 holds Basic Riding's abilities through the prerequisite chain.
		/// </summary>
		[Fact]
		public async Task ARiderAtTheTopRank_KeepsBasicRidingsAbilities()
		{
			var repo = new DatabaseRepository(new TestDb.ContextFactory(TestDb.ReadOnly(TestDb.GameDatabase)));

			var granted = (await repo.GetAbilitiesGrantedByFeats([309707u], ConanClass.Barbarian)).Select(a => a.Name).ToHashSet();

			Assert.Superset(new HashSet<string> { "Mount Ability: Cavalry Charge", "Mount Ability: Trample", "Mount Ability: Hind Leg Kick", "Mount Ability: Quick Dismount" }, granted);
		}

		/// <summary>A mount's own abilities come with its feat, not with owning any mount.</summary>
		[Fact]
		public async Task MammothAbilities_GrantsTheMammothsAbilitiesOnly()
		{
			var repo = new DatabaseRepository(new TestDb.ContextFactory(TestDb.ReadOnly(TestDb.GameDatabase)));

			var granted = await repo.GetAbilitiesGrantedByFeats([330500u], ConanClass.Barbarian);

			Assert.Equal(["Mount Ability: Mammoth Charge", "Mount Ability: Mammoth Sweep"], granted.Select(a => a.Name).Order());
		}

		/// <summary>Each riding book names the feat it trains (<c>FeatID=</c> in its template).</summary>
		[Theory]
		[InlineData(3776863u, 299900u)]
		[InlineData(3776867u, 299901u)]
		[InlineData(3800274u, 330500u)]
		[InlineData(5031934u, 330900u)]
		[InlineData(5031935u, 330800u)]
		public async Task ARidingBook_TrainsItsFeat(uint itemId, uint wireFeatId)
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));

			var item = await db.Items.AsNoTracking().SingleAsync(i => i.Id == itemId, TestContext.Current.CancellationToken);

			Assert.Equal(wireFeatId, item.TrainsFeatId);
		}

		[Theory]
		[InlineData(FeatAbilityGrant.SpecializedClassStat, 22u, 0u, ConanClass.Conqueror, true)]
		[InlineData(FeatAbilityGrant.SpecializedClassStat, 22u, 0u, ConanClass.Barbarian, false)]
		[InlineData(FeatAbilityGrant.SpecializedClassStat, 22u, 24u, ConanClass.Barbarian, true)]
		[InlineData(FeatAbilityGrant.ArchetypeStat, 3u, 0u, ConanClass.Ranger, true)]
		[InlineData(FeatAbilityGrant.ArchetypeStat, 3u, 24u, ConanClass.Ranger, false)]
		[InlineData(54u, 3u, 0u, ConanClass.Ranger, false)]
		public void AGrantCondition_IsEvaluatedForTheClass(uint stat, uint value, uint op, ConanClass cls, bool applies)
		{
			Assert.Equal(applies, FeatAbilityGrant.Applies(stat, value, op, cls));
		}

		/// <summary>
		///     A book trains its feat once, refuses a feat whose prerequisite is missing (Advanced Riding before Basic),
		///     and announces what the feat grants: Basic Riding hands a Barbarian the rogue Quick Dismount.
		/// </summary>
		[Fact]
		public async Task ARidingBook_TrainsBasicRiding_AndItsQuickDismount()
		{
			const uint characterId = 0x01000001;
			var path = Path.Combine(Path.GetTempPath(), $"faolan-test-{Path.GetRandomFileName()}.db");
			File.Copy(TestDb.GameDatabase, path);
			try
			{
				var options = TestDb.Options(path);
				await using (var ctx = new DatabaseContext(options))
				{
					var ct = TestContext.Current.CancellationToken;
					if (!await ctx.Accounts.AnyAsync(a => a.Id == 1, ct))
						ctx.Accounts.Add(new Account { Id = 1, UserName = "t", Password = "t", LastIpAddress = "" });
					if (!await ctx.Realms.AnyAsync(r => r.Id == 1, ct))
						ctx.Realms.Add(new Realm { Id = 1, Name = "Test", IpAddress = "127.0.0.1" });
					ctx.Characters.Add(new Character
					{
						Id = characterId, AccountId = 1, RealmId = 1, MapId = Map.TortageBeachId, Name = "Rider", Class = ConanClass.Barbarian,
						Race = Race.Cimmerian, Sex = Sex.Male
					});
					await ctx.SaveChangesAsync(ct);
				}

				var repo = new DatabaseRepository(new TestDb.ContextFactory(options));
				var announced = new List<uint>();
				var feats = new FeatService(repo, repo, NullLogger.Instance, new RecordingChatServerDispatcher(), (_, _, _) => Task.CompletedTask,
					(_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask, (_, ability) =>
					{
						announced.Add(ability.Id);
						return Task.CompletedTask;
					}, (_, _) => Task.CompletedTask, new AlternateAdvancementService(repo, NullLogger.Instance), new TrainedFeatState(repo, repo, new PlayerRegistry()),
					_ => Task.CompletedTask);
				var client = new RecordingNetworkClient(characterId);

				Assert.Equal(FeatService.BookTraining.MissingPrerequisite, await feats.TrainFromBook(client, 299901));
				Assert.Equal(FeatService.BookTraining.Trained, await feats.TrainFromBook(client, 299900));
				Assert.Equal(FeatService.BookTraining.AlreadyKnown, await feats.TrainFromBook(client, 299900));

				Assert.Equal([3499211u], announced);
				var trained = await repo.GetCharacterFeats(characterId);
				Assert.Equal([299900u], trained);
			}
			finally
			{
				TestDb.Delete(path);
			}
		}
	}
}
