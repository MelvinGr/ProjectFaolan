using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.GameServer.Feats;
using Faolan.GameServer.Progression;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     A combo whose gating feat the class must acquire comes with that feat, not with the level: the corpus's four
	///     such grants each answer a <c>FeatIIR</c> train, ahead of its ack, and no ding grants one.
	/// </summary>
	public class FeatComboGrantTests
	{
		private const uint EarthShatter = 3234679;
		private const uint ImpedeLifeII = 4232755;

		[Fact]
		public async Task TheLevelGrant_LeavesOutTheCombosAFeatGates()
		{
			var repo = new DatabaseRepository(new TestDb.ContextFactory(TestDb.ReadOnly(TestDb.GameDatabase)));

			var barbarian = (await repo.GetClassCombos(80, ConanClass.Barbarian)).Select(c => c.Id).ToHashSet();
			var assassin = (await repo.GetClassCombos(80, ConanClass.Assassin)).Select(c => c.Id).ToHashSet();
			var ding = (await repo.GetClassCombosUnlockedBetween(ConanClass.Barbarian, 29, 30)).Select(c => c.Id);

			Assert.DoesNotContain(EarthShatter, barbarian);
			Assert.DoesNotContain(EarthShatter, ding);
			Assert.DoesNotContain(ImpedeLifeII, assassin);
			Assert.NotEmpty(barbarian);
			Assert.NotEmpty(assassin);
		}

		/// <summary>
		///     The captured trains: <c>Ability - Finishing Blow</c> (123700) brought two combos, <c>Ability - Blitz</c>
		///     (120100) one, <c>Combo - Earth Shatter</c> (123800) one; and a combo book's feat brings its combo.
		/// </summary>
		[Theory]
		[InlineData(123700u, new uint[] { 3881579, 3881656 })]
		[InlineData(120100u, new uint[] { 3967651 })]
		[InlineData(123800u, new uint[] { EarthShatter })]
		[InlineData(1161800u, new uint[] { ImpedeLifeII })]
		public async Task ATrainedFeat_GrantsTheCombosItGates(uint wireFeatId, uint[] combos)
		{
			var repo = new DatabaseRepository(new TestDb.ContextFactory(TestDb.ReadOnly(TestDb.GameDatabase)));

			var granted = await repo.GetCombosGrantedByFeats([wireFeatId]);

			Assert.Equal(combos, granted.Select(c => c.Id).Order());
		}

		[Fact]
		public async Task AComboBook_TeachesItsCombo_ToItsClassAtItsLevel()
		{
			Assert.Equal(FeatService.BookTraining.NotForClass, await TrainFromBook(ConanClass.Barbarian, 80, 1161800, null));
			Assert.Equal(FeatService.BookTraining.MissingPrerequisite, await TrainFromBook(ConanClass.Assassin, 79, 1161800, null));
			Assert.Equal(FeatService.BookTraining.Trained, await TrainFromBook(ConanClass.Assassin, 80, 1161800, ImpedeLifeII));
		}

		// Trains wireFeatId from a book for a fresh character on a copy of the shipped data, and checks the combo book
		// grant went out when one is expected.
		private static async Task<FeatService.BookTraining> TrainFromBook(ConanClass @class, ushort level, uint wireFeatId, uint? expectedCombo)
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
					if (!ctx.Accounts.Any(a => a.Id == 1))
						ctx.Accounts.Add(new Account { Id = 1, UserName = "t", Password = "t", LastIpAddress = "" });
					if (!ctx.Realms.Any(r => r.Id == 1))
						ctx.Realms.Add(new Realm { Id = 1, Name = "Test", IpAddress = "127.0.0.1" });
					ctx.Characters.Add(new Character
					{
						Id = characterId, AccountId = 1, RealmId = 1, MapId = Map.TortageBeachId, Name = "Reader", Class = @class, Level = level,
						Race = Race.Cimmerian, Sex = Sex.Male
					});
					await ctx.SaveChangesAsync(ct);
				}

				var repo = new DatabaseRepository(new TestDb.ContextFactory(options));
				var feats = new FeatService(repo, repo, NullLogger.Instance, new RecordingChatServerDispatcher(), (_, _, _) => Task.CompletedTask,
					(_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask, new AlternateAdvancementService(repo, NullLogger.Instance),
					new TrainedFeatState(repo, repo, new PlayerRegistry()), _ => Task.CompletedTask);
				var client = new RecordingNetworkClient(characterId);
				client.Session.Character.Class = @class;
				client.Session.Character.Level = level;

				var result = await feats.TrainFromBook(client, wireFeatId);

				var grant = expectedCombo is { } combo ? Convert.ToHexStringLower(ComboBookCodec.Build(characterId, combo)) : null;
				if (grant != null)
					Assert.Contains(grant, client.SentHex(), StringComparison.Ordinal);
				else
					Assert.Empty(client.Sent);

				return result;
			}
			finally
			{
				TestDb.Delete(path);
			}
		}
	}
}
