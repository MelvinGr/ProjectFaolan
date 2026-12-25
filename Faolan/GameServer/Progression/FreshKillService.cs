using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.Core.Progression;
using Faolan.GameServer.World;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.Progression
{
	/// <summary>
	///     A character's Fresh Kill pool: spending one on a kill, and the refill at midnight UTC.
	///     <see cref="FreshKillRules" /> decides which kills qualify and what one pays.
	/// </summary>
	/// <remarks>
	///     The pool lives on the stored stat sheet, which the login snapshot is authored from. Beside it a spend stamps
	///     <c>NextPowersessionReset</c>, so a character who was offline over midnight reads as refilled without a write.
	///     No capture carries that stat, so its unit (unix seconds) is local and it is never sent.
	/// </remarks>
	public sealed class FreshKillService
	{
		private const CharacterStatId Pool = CharacterStatId.PowerSessionRemaining;
		private const CharacterStatId ResetStamp = CharacterStatId.NextPowersessionReset;

		private readonly ICharacterStatRepository _database;
		private readonly ILogger _logger;
		private readonly WorldSimulation _simulation;
		private Task _refillTask = Task.CompletedTask;

		public FreshKillService(ICharacterStatRepository database, WorldSimulation simulation, ILogger logger)
		{
			_database = database;
			_simulation = simulation;
			_logger = logger;
		}

		/// <summary>
		///     Spends a Fresh Kill on a kill that qualifies, and pushes the new count. False, with nothing sent, when the
		///     kill does not qualify or the pool is empty.
		/// </summary>
		public async Task<bool> TrySpend(INetworkClient client, uint creatureLevel, uint? npcType, DateTimeOffset now)
		{
			var character = client.Session.Character;
			if (!FreshKillRules.Qualifies(character.Level, creatureLevel, npcType))
				return false;

			var stats = await _database.GetCharacterStats(character.Id);
			var remaining = Remaining(stats, now);
			if (remaining == 0)
				return false;

			// A character with no stored sheet logs in on the baseline skeleton. The snapshot takes a whole sheet or
			// none, so the skeleton is stored before one of its stats is written.
			if (!stats.Any(s => SubClassStatBlock.SheetStatIds.Contains((uint)s.StatId)))
				await _database.AppendCharacterStats(character.Id, [.. SubClassStatBlock.FreshSheet().Select(s => ((CharacterStatId)s.Id, s.Value))]);

			remaining--;
			await _database.UpsertCharacterStats(character.Id, new Dictionary<CharacterStatId, uint>
			{
				[Pool] = remaining,
				[ResetStamp] = (uint)FreshKillRules.NextReset(now).ToUnixTimeSeconds()
			});
			await SendPool(client, remaining);
			return true;
		}

		/// <summary>
		///     The pool a stored sheet stands at now, for a spend and for the login snapshot. A character with no stored
		///     pool has the full one.
		/// </summary>
		public static uint Remaining(IReadOnlyCollection<CharacterStat> stats, DateTimeOffset now)
		{
			var stored = stats.FirstOrDefault(s => s.StatId == Pool)?.Value ?? FreshKillRules.DailyPool;
			var nextReset = stats.FirstOrDefault(s => s.StatId == ResetStamp)?.Value ?? 0;
			return FreshKillRules.Remaining(stored, nextReset, now);
		}

		/// <summary>Tells a connected player their pool is full again, when they had spent from it.</summary>
		internal async Task Refill(INetworkClient client, DateTimeOffset now)
		{
			var id = client.Session.Character.Id;
			var stats = await _database.GetCharacterStats(id);
			var stored = stats.FirstOrDefault(s => s.StatId == Pool)?.Value ?? FreshKillRules.DailyPool;
			var remaining = Remaining(stats, now);
			if (remaining == stored)
				return;

			await _database.SaveCharacterStats(id, new Dictionary<CharacterStatId, uint> { [Pool] = remaining });
			await SendPool(client, remaining);
		}

		/// <summary>Starts the midnight refill for connected players; the listener owns the token and awaits <see cref="StopAsync" />.</summary>
		public void Start(CancellationToken cancellationToken)
		{
			_refillTask = RefillLoop(cancellationToken);
		}

		public Task StopAsync()
		{
			return _refillTask;
		}

		private async Task RefillLoop(CancellationToken cancellationToken)
		{
			try
			{
				while (true)
				{
					var reset = FreshKillRules.NextReset(DateTimeOffset.UtcNow);

					// A delay can end a hair early, and a sweep before the reset would refill nobody for the day.
					while (DateTimeOffset.UtcNow < reset)
						await Task.Delay(reset - DateTimeOffset.UtcNow + TimeSpan.FromSeconds(1), cancellationToken);

					await RefillAll();
				}
			}
			catch (OperationCanceledException)
			{
				// server shutting down
			}
		}

		// Each zone's players on that zone's loop, so a refill cannot interleave with a kill's spend.
		private async Task RefillAll()
		{
			foreach (var zone in _simulation.Players.Values.Select(p => _simulation.World.ZoneForEntity(p)).Distinct().ToList())
			{
				await WorldSimulation.RunInZone(zone, async () =>
				{
					foreach (var (client, _) in _simulation.Players.In(zone).ToList())
					{
						try
						{
							await Refill(client, DateTimeOffset.UtcNow);
						}
						catch (Exception ex)
						{
							_logger.LogWarning(ex, "Failed to refill the Fresh Kills of character {CharacterId}.", client.Session.Character?.Id);
						}
					}
				});
			}
		}

		private static Task SendPool(INetworkClient client, uint remaining)
		{
			return WorldIir.Send(client, StatCodec.Build(StatIirs.ForCharacter(client.Session.Character.Id, (uint)Pool, remaining)));
		}
	}
}
