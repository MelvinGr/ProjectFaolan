using System;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Server.CsPlayerAgent;
using Faolan.Core.Progression;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	// Attacking another player under the law, as the two captured incidents show it: the first hit is the crime, a guard
	// who sees it makes the short debuff the long one and turns on the attacker, and neither a kill nor a death ends it.
	public class CrimeServiceTests : IDisposable
	{
		private const uint MapId = 1020;
		private const uint AttackerHandle = 0x01316e68;
		private const uint VictimHandle = 0x01316e71;
		private const uint HelperHandle = 0x01316e72;
		private const uint Brief = CriminalStatus.BriefCriminalSpellId << 8;
		private const uint Full = CriminalStatus.CriminalSpellId << 8;

		private readonly string _path;
		private readonly DatabaseRepository _database;
		private readonly TestWorld.WorldParts _parts;
		private readonly CrimeService _crime;
		private readonly RecordingNetworkClient _attackerClient;
		private readonly RecordingNetworkClient _victimClient;
		private readonly WorldEntity _attacker;
		private readonly WorldEntity _victim;

		public CrimeServiceTests()
		{
			var (options, path) = TestDb.NewSeededDatabase(AttackerHandle);
			_path = path;
			_database = new DatabaseRepository(new TestDb.ContextFactory(options));
			using (var ctx = new DatabaseContext(options))
			{
				foreach (var id in (uint[])[VictimHandle, HelperHandle])
					ctx.Characters.Add(new Character { Id = id, AccountId = 1, RealmId = 1, MapId = Map.TortageBeachId, Name = $"P{id:x8}", Class = ConanClass.Barbarian, Race = Race.Cimmerian });
				ctx.SaveChanges();
			}

			_parts = TestWorld.Build(_database);
			_parts.Sim.BindOutbound(new RecordingWorldOutbound());
			(_attackerClient, _attacker) = Place(AttackerHandle);
			(_victimClient, _victim) = Place(VictimHandle);
			var buffs = new BuffService(null!, null!, null!, _parts.Sim, TestWorld.Broadcaster(_parts.Sim), null!, null!,
				new BuffStatEffects(_database, NullLogger.Instance), null!, null!, NullLogger.Instance);
			_crime = new CrimeService(_parts.Sim, buffs, _database, NullLogger.Instance);
		}

		public void Dispose()
		{
			TestDb.Delete(_path);
		}

		[Fact]
		public async Task AnUnseenHitCostsTheShortDebuff()
		{
			Guard(distance: 15.3f); // the captured first hit's distance

			Assert.True(await _crime.OnPlayerHit(_attackerClient, _attacker, _victim));

			Assert.True(_attacker.ActiveBuffs.ContainsKey(Brief));
			Assert.False(_attacker.ActiveBuffs.ContainsKey(Full));
			Assert.Equal([CrimeState.Criminal], States(_attackerClient));
			Assert.InRange((_attackerClient.Session.Character.CriminalUntil!.Value - DateTimeOffset.UtcNow).TotalSeconds, 15, 20);
		}

		[Fact]
		public async Task AGuardWhoSeesItLengthensTheDebuffAndAttacks()
		{
			var guard = Guard(distance: 15.3f);
			await _crime.OnPlayerHit(_attackerClient, _attacker, _victim);
			Assert.Null(guard.LastAttackerHandle);

			guard.Position = new Vector3(12.6f, 0, 0); // the captured second hit's
			await _crime.OnPlayerHit(_attackerClient, _attacker, _victim);

			Assert.False(_attacker.ActiveBuffs.ContainsKey(Brief));
			Assert.True(_attacker.ActiveBuffs.ContainsKey(Full));
			Assert.Equal(AttackerHandle, guard.LastAttackerHandle);
			Assert.True(guard.InCombatWithin(WorldState.NpcIrritationForgetSeconds));
			Assert.Equal([CrimeState.Criminal], States(_attackerClient)); // said once, not per hit
		}

		[Fact]
		public async Task AnUnseenHitDoesNotShortenTheLongDebuff()
		{
			var guard = Guard(distance: 5);
			await _crime.OnPlayerHit(_attackerClient, _attacker, _victim);
			guard.Position = new Vector3(100, 0, 0);

			await _crime.OnPlayerHit(_attackerClient, _attacker, _victim);

			Assert.True(_attacker.ActiveBuffs.ContainsKey(Full));
			Assert.False(_attacker.ActiveBuffs.ContainsKey(Brief));
			Assert.True((_attackerClient.Session.Character.CriminalUntil!.Value - DateTimeOffset.UtcNow).TotalSeconds > 290);
		}

		// White Sands: open PvP ground, no city guard, no crime.
		[Fact]
		public async Task APlayfieldWithoutCityGuardsHasNoCrime()
		{
			Assert.False(await _crime.OnPlayerHit(_attackerClient, _attacker, _victim));

			Assert.Empty(_attacker.ActiveBuffs);
			Assert.False(_attackerClient.Session.Character.IsCriminal);
			Assert.Empty(States(_attackerClient));
		}

		[Fact]
		public async Task HittingACriminalIsNoCrime()
		{
			Guard(distance: 5);
			await _crime.OnPlayerHit(_attackerClient, _attacker, _victim);

			Assert.False(await _crime.OnPlayerHit(_victimClient, _victim, _attacker));
			Assert.False(_victimClient.Session.Character.IsCriminal);
		}

		[Fact]
		public async Task AKillScoresMurderPoints_AndDyingClearsThemButNotTheDebuff()
		{
			Guard(distance: 5);
			await _crime.OnPlayerHit(_attackerClient, _attacker, _victim);
			await _crime.OnPlayerKilled(_attackerClient);
			Assert.Equal(CriminalStatus.PointsPerPlayerKill, _attackerClient.Session.Character.MurderPoints);

			_attacker.ActiveBuffs[0x100] = new ActiveBuff(0x100, AttackerHandle, DateTimeOffset.UtcNow, 300f);
			_attacker.Vitals.ApplyHealthDelta(-(int)_attacker.Vitals.Health);
			await _parts.Deaths.TickPlayerDeaths(_parts.World.ZoneForEntity(_attacker));

			Assert.Equal(0u, _attackerClient.Session.Character.MurderPoints);
			Assert.True(_attacker.ActiveBuffs.ContainsKey(Full));
			Assert.False(_attacker.ActiveBuffs.ContainsKey(0x100));
			Assert.True(_attackerClient.Session.Character.IsCriminal);
		}

		[Fact]
		public async Task TheDebuffRunningOutMakesThemInnocent()
		{
			_attacker.ActiveBuffs[Full] = new ActiveBuff(Full, AttackerHandle, DateTimeOffset.UtcNow.AddSeconds(-301), CriminalStatus.CriminalSeconds);

			await _parts.BuffTicks.TickBuffExpiry(_parts.World.ZoneForEntity(_attacker));

			Assert.Equal([CrimeState.Innocent], States(_attackerClient));
		}

		[Fact]
		public async Task ACriminalIsToldAgainOnEntry()
		{
			_attackerClient.Session.Character.CriminalUntil = DateTimeOffset.UtcNow.AddSeconds(100);

			await _crime.RestoreOnWorldEntry(_attackerClient);

			Assert.InRange(_attacker.ActiveBuffs[Full].DurationSeconds!.Value, 95, 100);
			Assert.Equal([CrimeState.Criminal], States(_attackerClient));

			await _crime.RestoreOnWorldEntry(_victimClient);
			Assert.Empty(States(_victimClient));
		}

		// Through the combat path: the last blow is the crime and its murder points, and only whoever landed it scores.
		[Fact]
		public async Task AKillingBlowIsJudged()
		{
			Guard(distance: 5);
			var (helperClient, _) = Place(HelperHandle);
			var combat = Combat(matchOpponents: false);

			await combat.ApplyPlayerDamage(helperClient, _victim, 1, "test", null, false);
			await combat.ApplyPlayerDamage(_attackerClient, _victim, 1_000_000, "test", null, false);

			Assert.True(_victim.Vitals.IsDead);
			Assert.Equal(CriminalStatus.PointsPerPlayerKill, _attackerClient.Session.Character.MurderPoints);
			Assert.Equal(0u, helperClient.Session.Character.MurderPoints);
			Assert.True(helperClient.Session.Character.IsCriminal);
		}

		[Fact]
		public async Task AMatchOpponentIsFairGame()
		{
			Guard(distance: 5);

			await Combat(matchOpponents: true).ApplyPlayerDamage(_attackerClient, _victim, 1, "test", null, false);

			Assert.False(_attackerClient.Session.Character.IsCriminal);
		}

		private CombatService Combat(bool matchOpponents)
		{
			var agent = DispatchProxy.Create<ICsPlayerAgentDispatcher, MatchAgent>();
			((MatchAgent)(object)agent).Opponents = matchOpponents;
			return new CombatService(_parts.Sim, null!, _database, null!, null!, NullLogger.Instance, null!, null!, null!, null!, TestWorld.Broadcaster(_parts.Sim), agent, null!,
				_parts.BuffTicks, null!, null!, false, crime: _crime);
		}

		/// <summary>The player-agent port, answering only whether two players are match opponents.</summary>
		public class MatchAgent : DispatchProxy
		{
			public bool Opponents { get; set; }

			protected override object? Invoke(MethodInfo? method, object?[]? args)
			{
				return method!.ReturnType == typeof(bool) ? Opponents : method.ReturnType == typeof(Task) ? Task.CompletedTask : throw new NotSupportedException(method.Name);
			}
		}

		private WorldEntity Guard(float distance)
		{
			var guard = new WorldEntity(0x3637, MapId, false, "Suffi Oasis Guard", null!)
			{
				Community = CriminalStatus.CityGuardCommunity, Disposition = WorldEntity.DispositionNeutral, SightRange = 15
			};
			_parts.World.Place(guard, MapId, new Vector3(distance, 0, 0), Quaternion.Identity);
			return guard;
		}

		private (RecordingNetworkClient, WorldEntity) Place(uint handle)
		{
			var client = new RecordingNetworkClient(handle);
			var entity = new WorldEntity(handle, MapId, true, $"P{handle:x8}", client);
			entity.Vitals = EntityVitals.FromCharacter(client.Session.Character);
			_parts.Sim.Players[client] = entity;
			_parts.World.Place(entity, MapId, Vector3.Zero, Quaternion.Identity);
			return (client, entity);
		}

		// The states a client was told, in order.
		private static CrimeState[] States(RecordingNetworkClient client)
		{
			var opcode = BitConverter.GetBytes(CrimeCodec.Opcode).Reverse().ToArray();
			return client.Sent.Select(p => (Packet: p, At: p.AsSpan().IndexOf(opcode))).Where(x => x.At >= 0)
				.Select(x => (CrimeState)CrimeCodec.Parse(x.Packet.AsSpan(x.At, 18)).Value).ToArray();
		}
	}
}
