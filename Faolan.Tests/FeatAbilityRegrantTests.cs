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
	///     What a train and an untrain send for the abilities feats grant, against the captured Barbarian: a later rank
	///     of a feat whose ability is already held sends <c>DispatchRemoveSpecialAbility</c>, then the grant again, once
	///     per ability; the untrain-all removes what the untrained feats granted and keeps a skill book's feat.
	/// </summary>
	public class FeatAbilityRegrantTests
	{
		private const uint Blitz = 3952999, FinishingBlow = 3663470;

		/// <summary>The first rank sends the grant alone (level13-15 frame 84418, 120100).</summary>
		[Fact]
		public async Task TheFirstRank_GrantsAlone()
		{
			Assert.Equal(["+3952999"], await Train([], "120100"));
		}

		/// <summary>A later rank removes and re-grants (level15-17 frame 37899, 120101).</summary>
		[Fact]
		public async Task ALaterRank_RemovesThenRegrants()
		{
			Assert.Equal(["-3952999", "+3952999"], await Train([120100], "120101"));
		}

		/// <summary>Two ranks in one request are one pair (level30-33 frame 110397, 123701 + 123702).</summary>
		[Fact]
		public async Task TwoRanksInOneRequest_AreOnePair()
		{
			Assert.Equal([$"-{FinishingBlow}", $"+{FinishingBlow}"], await Train([123500, 123700], "123701 123702"));
		}

		/// <summary>A feat already held grants nothing again, however the client resends it.</summary>
		[Fact]
		public async Task AFeatAlreadyHeld_GrantsNothing()
		{
			Assert.Empty(await Train([120101], "120101"));
		}

		/// <summary>
		///     The untrain-all removes Blitz (level22-23 frame 88475) and keeps the riding feat a book trained, with its
		///     Quick Dismount.
		/// </summary>
		[Fact]
		public async Task TheUntrain_RemovesTheTreeAbilities_AndKeepsABooksFeat()
		{
			var (sent, feats) = await Run([120104, 299900], "reset");

			Assert.Equal([$"-{Blitz}"], sent);
			Assert.Equal([299900u], feats);
		}

		private static async Task<List<string>> Train(uint[] held, string request)
		{
			return (await Run(held, $"train {request}")).Sent;
		}

		// Runs one .feat command for a level-80 Barbarian holding `held`, on a copy of the shipped data, and returns the
		// ability traffic in order ("+id" a grant, "-id" a removal) and the feats left.
		private static async Task<(List<string> Sent, uint[] Feats)> Run(uint[] held, string arguments)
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
						Id = characterId, AccountId = 1, RealmId = 1, MapId = Map.TortageBeachId, Name = "Ranker", Class = ConanClass.Barbarian, Level = 80,
						Race = Race.Cimmerian, Sex = Sex.Male
					});
					await ctx.SaveChangesAsync(ct);
				}

				var repo = new DatabaseRepository(new TestDb.ContextFactory(options));
				if (held.Length > 0)
					await repo.AddCharacterFeats(characterId, held);

				var sent = new List<string>();
				var service = new FeatService(repo, repo, NullLogger.Instance, new RecordingChatServerDispatcher(), (_, _, _) => Task.CompletedTask,
					(_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask, (_, ability) =>
					{
						sent.Add($"+{ability.Id}");
						return Task.CompletedTask;
					}, (_, ability) =>
					{
						sent.Add($"-{ability.Id}");
						return Task.CompletedTask;
					}, new AlternateAdvancementService(repo, NullLogger.Instance), new TrainedFeatState(repo, repo, new PlayerRegistry()), _ => Task.CompletedTask);
				var client = new RecordingNetworkClient(characterId);
				client.Session.Character.Level = 80;

				await service.FeatCommand(client, arguments);
				return (sent, await repo.GetCharacterFeats(characterId));
			}
			finally
			{
				TestDb.Delete(path);
			}
		}
	}
}
