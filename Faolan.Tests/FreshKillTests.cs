using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.Core.Progression;
using Faolan.GameServer.Progression;
using Faolan.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     Fresh Kills: which kills spend one, what it pays, and the refill at midnight UTC. The amounts are captured
	///     experience pushes that followed a count going down.
	/// </summary>
	public class FreshKillTests : IDisposable
	{
		private const uint Character = 0x01000001;
		private const uint Minion = 1;
		private const uint Named = 3;
		private const uint Ordinary = 4;

		private static readonly DateTimeOffset Noon = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

		private readonly List<string> _databases = [];

		public void Dispose()
		{
			foreach (var path in _databases)
				TestDb.Delete(path);
		}

		[Theory]
		[InlineData(5, 5, Ordinary, true)]
		[InlineData(5, 5, Named, true)]
		[InlineData(6, 11, Ordinary, true)]
		[InlineData(80, 85, Ordinary, true)]
		[InlineData(4, 5, Ordinary, false)] // no kill at levels 1-4 spends one, whatever it is
		[InlineData(20, 19, Ordinary, false)] // a level below pays no bonus
		[InlineData(16, 16, Minion, false)]
		public void OnlyAWorthyKillQualifies(uint player, uint creature, uint npcType, bool expected)
		{
			Assert.Equal(expected, FreshKillRules.Qualifies(player, creature, npcType));
		}

		[Theory]
		[InlineData(5, 5, 1, 62)]
		[InlineData(5, 5, 2, 71)]
		[InlineData(16, 16, 1, 203)]
		[InlineData(17, 17, 2, 245)]
		[InlineData(20, 20, 1, 247)]
		public void TheBonusIsAQuarterOfTheChainedAmount_Truncated(uint player, uint creature, uint chain, uint expected)
		{
			Assert.Equal(expected, FreshKillRules.WithBonus(KillExperienceRules.KillXp(player, creature, chain, Ordinary)));
		}

		[Fact]
		public async Task TwentyKillsEmptyThePool_AndTheNextPaysNoBonus()
		{
			var (service, database, client) = Harness();

			for (var left = 19; left >= 0; left--)
			{
				client.Sent.Clear();
				Assert.True(await service.TrySpend(client, 5, Ordinary, Noon));

				// Retail's own record: StatIIR, the character, env 1, stat 0x06A, the new count.
				var expected = Convert.ToHexStringLower(StatCodec.Build(StatIirs.ForCharacter(Character, 0x6A, (uint)left)));
				Assert.Equal($"f98e10b30000c3500100000101{0x6A:x8}{left:x8}", expected);
				Assert.Contains(expected, client.SentHex());
			}

			client.Sent.Clear();
			Assert.False(await service.TrySpend(client, 5, Ordinary, Noon));
			Assert.Empty(client.Sent);
			Assert.Equal(0u, FreshKillService.Remaining(await database.GetCharacterStats(Character), Noon));
		}

		[Fact]
		public async Task AKillThatDoesNotQualify_LeavesThePoolAlone()
		{
			var (service, database, client) = Harness();

			Assert.False(await service.TrySpend(client, 4, Ordinary, Noon));
			Assert.False(await service.TrySpend(client, 5, Minion, Noon));

			Assert.Empty(client.Sent);
			Assert.Equal(20u, FreshKillService.Remaining(await database.GetCharacterStats(Character), Noon));
		}

		[Fact]
		public async Task TheFirstSpend_StoresTheWholeLoginSheet()
		{
			// The login snapshot refuses a sheet of any size but its own, so a lone pool row would lock the character out.
			var (service, database, client) = Harness();

			await service.TrySpend(client, 5, Ordinary, Noon);
			await service.TrySpend(client, 5, Ordinary, Noon);

			var sheet = (await database.GetCharacterStats(Character)).Where(s => SubClassStatBlock.SheetStatIds.Contains((uint)s.StatId)).ToArray();
			Assert.Equal(SubClassStatBlock.SheetSize, sheet.Length);
			Assert.Equal(18u, sheet.Single(s => s.StatId == CharacterStatId.PowerSessionRemaining).Value);
		}

		[Fact]
		public async Task ThePoolRefillsAtMidnightUtc_ConnectedOrNot()
		{
			var (service, database, client) = Harness();
			await service.TrySpend(client, 5, Ordinary, Noon);
			client.Sent.Clear();

			var midnight = new DateTimeOffset(2026, 12, 25, 0, 0, 0, TimeSpan.Zero);
			Assert.Equal(19u, FreshKillService.Remaining(await database.GetCharacterStats(Character), midnight.AddSeconds(-1)));
			Assert.Equal(20u, FreshKillService.Remaining(await database.GetCharacterStats(Character), midnight));

			await service.Refill(client, midnight.AddSeconds(-1));
			Assert.Empty(client.Sent);

			await service.Refill(client, midnight);
			Assert.Single(client.Sent);

			// Full already: nothing to say.
			await service.Refill(client, midnight);
			Assert.Single(client.Sent);
		}

		private (FreshKillService Service, DatabaseRepository Database, RecordingNetworkClient Client) Harness()
		{
			var (options, path) = TestDb.NewSeededDatabase(Character);
			_databases.Add(path);
			var database = new DatabaseRepository(new TestDb.ContextFactory(options));
			var client = new RecordingNetworkClient(Character);
			client.Session.Character.Level = 5;
			return (new FreshKillService(database, null!, NullLogger.Instance), database, client);
		}
	}
}
