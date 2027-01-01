using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Enums;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Progression;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     The voyage to the Uncharted Island: its departure held to the capture's bytes, and the pirates' boarding played
	///     against a quest log.
	/// </summary>
	public sealed class PirateAmbushTests : IDisposable
	{
		private string? _players;

		[Fact]
		public void TheDeparture_GoesOutAsRetailSentIt()
		{
			const string expected = "f508f4c10000c3500131b54f00000007e20000d00d0000b19f000000040000000000000001000000000000000100000000004680ac004e486173684c6973743d4232495a7c574954377c4b53374c7c323552387c313435507c5a415a567c514256327c4a5733457c4f5134503b506c61796669656c643d363832333b5374796c653d3130350000000000";
			var built = TravelOutbound.BuildVoyageDeparture(0x131B54F, 0xB19F);

			Assert.Equal(expected, Convert.ToHexStringLower(built));
			Assert.Equal(new ServerScriptAction(UnchartedIslandCatalog.CrossingScript, UnchartedIslandCatalog.CrossingParameters),
				ServerScriptActionCodec.Parse(GameActionListCodec.Parse(built).ActionTail));
		}

		[Fact]
		public async Task TheShipsArrival_MeetsTheVoyage_AndNobodyBoardsBefore()
		{
			var (encounters, zone, _, quests) = Aboard(UnchartedIslandCatalog.ArriveGoal);

			await Run(encounters, zone, 30);

			Assert.Equal([UnchartedIslandCatalog.ArriveGoal], quests.Solved);
			Assert.Empty(Pirates(zone));
		}

		[Fact]
		public async Task ThreeWavesBoardByTheClock_AndTurnOnThePlayer()
		{
			var (encounters, zone, player, _) = Aboard(UnchartedIslandCatalog.DefendGoal);

			await Run(encounters, zone, 3);
			Assert.Empty(Pirates(zone));
			await Run(encounters, zone, 1);
			Assert.Equal(8, Pirates(zone).Count);
			Assert.All(Pirates(zone), p => Assert.Equal(1135u, p.Vitals!.MaxHealth));
			await Run(encounters, zone, 3);
			Assert.All(Pirates(zone), p => Assert.Equal(player.Handle, p.LastAttackerHandle));
			await Run(encounters, zone, 12.5);
			Assert.Equal(16, Pirates(zone).Count);
			await Run(encounters, zone, 15.6);
			Assert.Equal(24, Pirates(zone).Count);
			await Run(encounters, zone, 60);
			Assert.Equal(24, Pirates(zone).Count);
		}

		[Fact]
		public void APirate_OnlySwings_AtAMinionsStrength()
		{
			var kit = CreatureKits.For(UnchartedIslandCatalog.Pirate);

			Assert.NotNull(kit);
			Assert.Empty(kit.Casts);
			Assert.False(kit.StandOff);
			// 1,135 health and rank 1, through the 6 to 7% their captured victim's armour took: retail averaged 19.5.
			Assert.InRange(CombatResolver.ResolveNpcAttackDamage(41, 40, NpcMight.Of(1, 41, 1135)) * 0.935, 18, 23);
		}

		[Fact]
		public async Task TheShipIsHeld_OnlyOnceEveryPirateIsDead()
		{
			var (encounters, zone, _, quests) = Aboard(UnchartedIslandCatalog.DefendGoal);

			await Run(encounters, zone, 4);
			Pirates(zone).ForEach(Slay);
			await Run(encounters, zone, 10);
			Assert.Empty(quests.Solved);

			await Run(encounters, zone, 22);
			var left = Pirates(zone);
			Assert.Equal(16, left.Count);
			left.Skip(1).ToList().ForEach(Slay);
			await Run(encounters, zone, 5);
			Assert.Empty(quests.Solved);

			Slay(left[0]);
			await Run(encounters, zone, 1);
			Assert.Equal([UnchartedIslandCatalog.DefendGoal], quests.Solved);
			await Run(encounters, zone, 30);
			Assert.Empty(Pirates(zone));
		}

		[Fact]
		public async Task WhileThePlayerLiesDead_TheClockStands_AndThePiratesTurnOnThemAgain()
		{
			var (encounters, zone, player, quests) = Aboard(UnchartedIslandCatalog.DefendGoal);
			await Run(encounters, zone, 8);
			var pirates = Pirates(zone);
			pirates.ForEach(p => p.LastAttackerHandle = null);
			player.Vitals!.Health = 0;
			await Run(encounters, zone, 60);
			Assert.Equal(8, Pirates(zone).Count);
			Assert.Empty(quests.Solved);

			player.Vitals.Health = 1000;
			await Run(encounters, zone, 0.5);
			Assert.All(pirates, p => Assert.Equal(player.Handle, p.LastAttackerHandle));
		}

		[Fact]
		public async Task OnceTheShipIsHeld_NobodyBoardsAgain()
		{
			var (encounters, zone, _, quests) = Aboard();

			await Run(encounters, zone, 60);

			Assert.Empty(Pirates(zone));
			Assert.Empty(quests.Solved);
		}

		public void Dispose()
		{
			if (_players != null)
				TestDb.Delete(_players);
		}

		private static void Slay(WorldEntity pirate)
		{
			pirate.Vitals!.Health = 0;
			pirate.MarkDead();
		}

		private static List<WorldEntity> Pirates(Zone zone) => zone.Entities.Where(e => e is { NpcTemplateId: UnchartedIslandCatalog.Pirate, IsDead: false }).ToList();

		private static async Task Run(EncounterService encounters, Zone zone, double seconds)
		{
			for (var t = 0; t < (int)Math.Round(seconds * 10); t++)
				await encounters.Tick(zone, 0.1);
		}

		private (EncounterService Encounters, Zone Zone, WorldEntity Player, QuestLog Quests) Aboard(params uint[] open)
		{
			var database = new DatabaseRepository(new TestDb.ContextFactory(TestDb.ReadOnly(TestDb.GameDatabase)));
			(var options, _players) = TestDb.NewSeededDatabase(2);
			var parts = TestWorld.Build(new DatabaseRepository(new TestDb.ContextFactory(options)));
			parts.Sim.BindOutbound(new RecordingWorldOutbound());
			var zone = parts.World.ZoneFor(UnchartedIslandCatalog.Map);
			var client = new RecordingNetworkClient(2);
			client.Session.WorldEntered = true;
			var player = new WorldEntity(2, UnchartedIslandCatalog.Map, true, "P2", client) { Vitals = EntityVitals.FromMax(100_000, 0, 100_000), Position = new Vector3(508.9f, 94.1f, 387f) };
			zone.Add(player);
			parts.Players[client] = player;
			var quests = new QuestLog(open);
			var encounters = new EncounterService(parts.Sim, database, new RuntimeHandleAllocator(), new ComboService(database, NullLogger.Instance), e =>
			{
				zone.Remove(e.Handle);
				return Task.CompletedTask;
			}, NullLogger.Instance);
			encounters.Pirates.Quests = quests;
			return (encounters, zone, player, quests);
		}

		/// <summary>A quest log held in memory; a solved goal closes.</summary>
		private sealed class QuestLog(params uint[] open) : INightQuests
		{
			private readonly HashSet<uint> _open = [.. open];

			public List<uint> Solved { get; } = [];

			public Task<NightProgress> ProgressOf(uint characterId) => Task.FromResult(new NightProgress(_open.ToHashSet(), new HashSet<uint>(), new HashSet<uint>()));

			public Task SolveGoal(INetworkClient client, uint goalId)
			{
				_open.Remove(goalId);
				Solved.Add(goalId);
				return Task.CompletedTask;
			}

			public Task Give(INetworkClient client, uint questId) => Task.CompletedTask;

			public Task Travel(INetworkClient client, uint mapId, Vector3 spot) => Task.CompletedTask;
		}
	}
}
