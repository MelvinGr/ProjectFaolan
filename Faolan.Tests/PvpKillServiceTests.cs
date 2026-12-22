using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network.Server.CsPlayerAgent;
using Faolan.GameServer.Combat;
using Faolan.GameServer.Progression;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	// Who a player's death is credited to, and what each side is sent (PvpKillService).
	public class PvpKillServiceTests : IDisposable
	{
		private const uint Killer = 0x02000001;
		private const uint Mate = 0x02000002;
		private const uint Victim = 0x02000003;
		private const uint Stranger = 0x02000004;

		private readonly List<string> _databases = [];

		public void Dispose()
		{
			foreach (var path in _databases)
				TestDb.Delete(path);
		}

		[Fact]
		public async Task TheKillingBlow_MovesBothSidesTotals_AndTicksTheKiller()
		{
			var h = Harness();
			await h.Kill(killingBlow: true);

			// The order of the level 5-10 Bear Shaman's frame 28143: career total, seasonal total, day's counter.
			var killer = h.SentTo(Killer);
			Assert.True(killer.IndexOf(Stat(Killer, 0x290, 1), StringComparison.Ordinal) >= 0);
			Assert.True(killer.IndexOf(Stat(Killer, 0x290, 1), StringComparison.Ordinal) < killer.IndexOf(Stat(Killer, 0x566, 1), StringComparison.Ordinal));
			Assert.True(killer.IndexOf(Stat(Killer, 0x566, 1), StringComparison.Ordinal) < killer.IndexOf(Stat(Killer, 0xF4286, 1), StringComparison.Ordinal));

			// Frames 28930, 28931 and 28939: the victim gets the deaths, and the killer's counter as a StatUpdateIIR.
			var victim = h.SentTo(Victim);
			Assert.Contains(Stat(Victim, 0x292, 1), victim);
			Assert.Contains(Stat(Victim, 0x567, 1), victim);
			Assert.Contains($"0000001996b8dc590000c350{Killer:x8}0000000001000f428600000001", victim);

			Assert.Equal(1u, h.Clients[Killer].Session.Character.PvpKills);
			Assert.Equal(1u, h.Clients[Victim].Session.Character.PvpDeaths);
		}

		[Fact]
		public async Task ACreatureFinishingThem_StillTicksTheCounter_ButNoTotal()
		{
			var h = Harness();
			await h.Kill(killingBlow: false);

			Assert.Contains(Stat(Killer, 0xF4286, 1), h.SentTo(Killer));
			Assert.Equal(0u, h.Clients[Killer].Session.Character.PvpKills);
			Assert.Equal(0u, h.Clients[Victim].Session.Character.PvpDeaths);
		}

		[Fact]
		public async Task TheWholeGroupIsCredited_NeverTheVictim()
		{
			// Every captured group credit has the victim in the group too.
			var h = Harness(group: [Killer, Mate, Victim]);
			await h.Kill(killingBlow: true);

			Assert.Contains(Stat(Mate, 0xF4286, 1), h.SentTo(Mate));
			Assert.DoesNotContain(Stat(Mate, 0x290, 1), h.SentTo(Mate));
			Assert.DoesNotContain(Stat(Victim, 0xF4286, 1), h.SentTo(Victim));
			Assert.Empty(h.Clients[Stranger].Sent);
		}

		[Fact]
		public async Task ADeathIsCreditedOnce()
		{
			// The killing hit and the death tick both ask; the first takes the claim.
			var h = Harness();
			await h.Kill(killingBlow: true);
			await h.Service.Credit(h.Clients[Victim], h.Entities[Victim], killingBlow: true);

			Assert.Equal(1u, h.Clients[Killer].Session.Character.PvpKills);
		}

		[Fact]
		public async Task AnOldHit_ClaimsNothing()
		{
			var h = Harness();
			h.Entities[Victim].LastPlayerHit = new WorldEntity.PlayerHit(Killer, DateTimeOffset.UtcNow.AddSeconds(-PvpKillService.ClaimSeconds - 1));
			await h.Service.Credit(h.Clients[Victim], h.Entities[Victim], killingBlow: false);

			Assert.Empty(h.Clients[Killer].Sent);
		}

		[Fact]
		public async Task AVictimFarBelow_PaysTheKillerNothing()
		{
			// Retail's one example: a level 80 killing a player of about level 37 got neither the counter nor the total.
			Assert.False(PvpKillService.CountsAsKill(80, 37));
			Assert.True(PvpKillService.CountsAsKill(80, 73));

			var h = Harness();
			h.Clients[Killer].Session.Character.Level = 80;
			h.Clients[Victim].Session.Character.Level = 37;
			await h.Kill(killingBlow: true);

			Assert.Empty(h.Clients[Killer].Sent);
			Assert.Equal(0u, h.Clients[Killer].Session.Character.PvpKills);
			Assert.Equal(1u, h.Clients[Victim].Session.Character.PvpDeaths);
		}

		private static string Stat(uint character, uint stat, uint value)
		{
			return $"00000015f98e10b30000c350{character:x8}01{stat:x8}{value:x8}";
		}

		private Harnessed Harness(uint[]? group = null)
		{
			var (options, path) = TestDb.NewSeededDatabase(Killer);
			_databases.Add(path);
			using (var ctx = new DatabaseContext(options))
			{
				foreach (var id in new[] { Mate, Victim, Stranger })
					ctx.Characters.Add(new Character
					{
						Id = id, AccountId = 1, RealmId = 1, MapId = Map.TortageBeachId, Name = $"Test{id:x}", Class = ConanClass.Barbarian, Race = Race.Cimmerian, Sex = Sex.Male
					});
				ctx.SaveChanges();
			}

			var database = new DatabaseRepository(new TestDb.ContextFactory(options));
			var players = new PlayerRegistry();
			var clients = new Dictionary<uint, RecordingNetworkClient>();
			var entities = new Dictionary<uint, WorldEntity>();
			foreach (var id in new[] { Killer, Mate, Victim, Stranger })
			{
				var client = clients[id] = new RecordingNetworkClient(id);
				players[client] = entities[id] = new WorldEntity(id, Map.TortageBeachId, true, $"Test{id:x}", client);
			}

			var teams = new CsPlayerAgentDispatcher();
			teams.Register(new FixedGroup(group ?? []));

			var service = new PvpKillService(players, database, database, new DailyChallengeService(database, NullLogger.Instance), teams, NullLogger.Instance);
			return new Harnessed(service, clients, entities);
		}

		private sealed record Harnessed(PvpKillService Service, Dictionary<uint, RecordingNetworkClient> Clients, Dictionary<uint, WorldEntity> Entities)
		{
			public string SentTo(uint id)
			{
				return Clients[id].SentHex();
			}

			public Task Kill(bool killingBlow)
			{
				PvpKillService.NoteHit(Entities[Victim], Killer);
				return Service.Credit(Clients[Victim], Entities[Victim], killingBlow);
			}
		}

		private sealed class FixedGroup(uint[] members) : ICsPlayerAgentProvider
		{
			public Task<bool> LeaveTeam(uint characterId) => Task.FromResult(false);
			public Task<bool> KickFromTeam(uint leaderId, uint targetId) => Task.FromResult(false);
			public Task<bool> NotifyMailReceived(uint recipientId, ulong mailId) => Task.FromResult(false);
			public Task<bool> DepositToGuildBank(uint characterId, ulong amountTin) => Task.FromResult(false);
			public IReadOnlyList<uint> TeamMembersOf(uint characterId) => members;
			public uint? TeamIdOf(uint characterId) => members.Contains(characterId) ? 1u : null;
			public GroupLootRules? LootRulesOf(uint characterId) => members.Contains(characterId) ? new GroupLootRules(1, members, 0, 0) : null;
			public PvpMatchWorldEntry? PvpMatchEntryOf(uint characterId, uint mapId) => null;
			public Task<string> ForcePvpMatchStop(uint characterId, string message) => Task.FromResult("");
			public bool ArePvpMatchOpponents(uint attackerId, uint victimId) => false;
			public Task CreditPvpMatchKill(uint killerId, uint victimId) => Task.CompletedTask;
			public Task<string> ForcePvpMatchStart() => Task.FromResult("");
		}
	}
}
