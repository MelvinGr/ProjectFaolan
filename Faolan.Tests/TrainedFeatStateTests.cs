using System;
using System.IO;
using System.Threading.Tasks;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.GameServer.Feats;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Xunit;

namespace Faolan.Tests
{
	// The live entity's feat loadout follows the feat set mid-session: a client-window train acks without a world
	// reload, so a loadout read only at world entry would keep the old proc list and feat gates until the next zone.
	public class TrainedFeatStateTests
	{
		private const uint CharacterId = 9;
		private const uint WireFeatId = 80104, TemplateId = 3527884;
		private const uint LineId = 24020;

		[Fact]
		public async Task ATrainAndAReset_RefreshTheLiveEntity()
		{
			var dbPath = Path.Combine(Path.GetTempPath(), $"faolan-live-feats-{Guid.NewGuid():N}.db");
			try
			{
				var repo = await Seed(dbPath);
				var players = new PlayerRegistry();
				var client = new RecordingNetworkClient(CharacterId);
				var entity = new WorldEntity(CharacterId, Map.TortageBeachId, true, "Priest", client);
				players[client] = entity;
				var state = new TrainedFeatState(repo, repo, players);

				// Untrained at entry: nothing to proc, no feat for a gate to see.
				(await state.Load(CharacterId)).ApplyTo(entity);
				Assert.Empty(entity.Procs);
				Assert.Empty(entity.TrainedFeats);

				await repo.AddCharacterFeats(CharacterId, [WireFeatId]);
				await state.Refresh(client);
				Assert.Contains(WireFeatId, entity.TrainedFeats);
				var proc = Assert.Single(entity.Procs);
				Assert.Equal(LineId, proc.SpellLineId);

				await repo.ClearCharacterFeats(CharacterId);
				await state.Refresh(client);
				Assert.Empty(entity.TrainedFeats);
				Assert.Empty(entity.Procs);
			}
			finally
			{
				TestDb.Delete(dbPath);
			}
		}

		// A player not in the world has no entity to refresh; the next entry loads the loadout anyway.
		[Fact]
		public async Task ARefresh_OutsideTheWorld_DoesNothing()
		{
			var dbPath = Path.Combine(Path.GetTempPath(), $"faolan-live-feats-{Guid.NewGuid():N}.db");
			try
			{
				var repo = await Seed(dbPath);
				var players = new PlayerRegistry();
				var state = new TrainedFeatState(repo, repo, players);

				await state.Refresh(new RecordingNetworkClient(CharacterId));

				Assert.Empty(players);
			}
			finally
			{
				TestDb.Delete(dbPath);
			}
		}

		private static async Task<DatabaseRepository> Seed(string dbPath)
		{
			var factory = new TestDb.ContextFactory(TestDb.Options(dbPath));
			await using var ctx = await factory.CreateDbContextAsync(TestContext.Current.CancellationToken);
			await ctx.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
			ctx.Accounts.Add(new Account { Id = 1, UserName = "t", Password = "t", LastIpAddress = "" });
			ctx.Realms.Add(new Realm { Id = 1, Name = "Test", IpAddress = "127.0.0.1" });
			ctx.Maps.Add(new Map { Id = Map.TortageBeachId, Name = "Tortage Beach" });
			ctx.Characters.Add(new Character { Id = CharacterId, Name = "Priest", AccountId = 1, RealmId = 1, Class = ConanClass.PriestOfMitra, Race = Race.Aquilonian, MapId = Map.TortageBeachId });
			ctx.FeatIdMaps.Add(new FeatIdMap { WireFeatId = WireFeatId, TemplateId = TemplateId, BaseIndex = 801, Rank = 4 });
			ctx.Feats.Add(new Feat { Id = TemplateId, Name = "Holy Vengeance", BaseName = "Holy Vengeance" });
			ctx.FeatProcs.Add(new FeatProc { FeatId = TemplateId, Sequence = 0, SpellLineId = LineId, SelfSpellId = 4053206, Trigger = (uint)FeatProcTrigger.Cast, Amount = 200, EffectKind = 53070 });
			await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
			return new DatabaseRepository(factory);
		}
	}
}
