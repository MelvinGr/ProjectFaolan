using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Progression;

namespace Faolan.GameServer.World
{
	/// <summary>One boarding of the player's ship: the waves that have come and the pirates still to die.</summary>
	public sealed class BoardingRun
	{
		/// <summary>How long until the player's quests are read again.</summary>
		public double PollIn { get; set; }

		public NightProgress? Progress { get; set; }

		public bool ArrivalSolved { get; set; }

		/// <summary>The waves that have come, and what is left until the next.</summary>
		public int Waves { get; set; }

		/// <inheritdoc cref="Waves" />
		public double NextIn { get; set; } = UnchartedIslandCatalog.Waves[0].AfterSeconds;

		/// <summary>The pirates that have come aboard, each with what is left until it turns on the player.</summary>
		public Dictionary<uint, double> Pirates { get; } = [];

		public double SolveIn { get; set; } = UnchartedIslandCatalog.SolveSeconds;

		public bool Held { get; set; }

		public bool PlayerFell { get; set; }
	}

	/// <summary>
	///     The Uncharted Island's shore (map 6823): the ship's arrival meets the voyage's quest, and three waves of pirates board
	///     it from the ships on either side while the quest to hold it is open.
	/// </summary>
	/// <remarks>
	///     The map is solo, so a copy of it has one player and is new each time they come: one who left before the ship was held
	///     is boarded again, and one who has held it is left alone. The waves come by the clock, dead or not. While the player
	///     lies dead the clock stands still, and the pirates left turn on them again once they are up; the captured player never
	///     died there. [V0: dying to the pirates] [V2: a level 40 barbarian's capture, frames 110343 to 116101.]
	/// </remarks>
	internal sealed class PirateAmbush(EncounterService encounters)
	{
		private const double PollSeconds = 0.5;

		/// <summary>The quest side, bound once it exists; without it nobody boards.</summary>
		public INightQuests? Quests { get; set; }

		public async Task Tick(Zone zone, double deltaSeconds)
		{
			ArgumentNullException.ThrowIfNull(zone);
			if (zone.MapId != UnchartedIslandCatalog.Map || Quests is not { } quests ||
			    zone.Entities.FirstOrDefault(e => e is { IsPlayer: true, Client.Session.WorldEntered: true }) is not { } player)
				return;

			var run = zone.Boarding ??= new BoardingRun();
			if (run.Held)
				return;

			run.PollIn -= deltaSeconds;
			if (run.PollIn <= 0 || run.Progress == null)
			{
				run.PollIn = PollSeconds;
				run.Progress = await quests.ProgressOf(player.Handle);
			}

			if (run.Progress.OpenGoals.Contains(UnchartedIslandCatalog.ArriveGoal) && !run.ArrivalSolved)
			{
				run.ArrivalSolved = true;
				run.PollIn = 0;
				await quests.SolveGoal(player.Client!, UnchartedIslandCatalog.ArriveGoal);
				return;
			}

			if (!run.Progress.OpenGoals.Contains(UnchartedIslandCatalog.DefendGoal))
				return;

			if (player.Vitals is not { IsDead: false })
			{
				run.PlayerFell = true;
				return;
			}

			if (run.PlayerFell)
			{
				run.PlayerFell = false;
				foreach (var pirate in run.Pirates.Keys.ToList())
					run.Pirates[pirate] = 0;
			}

			TurnOnPlayer(zone, run, player, deltaSeconds);
			if (run.Waves < UnchartedIslandCatalog.Waves.Count)
			{
				await BoardWhenDue(zone, run, deltaSeconds);
				return;
			}

			if (run.Pirates.Keys.Any(p => zone.TryGet(p, out var pirate) && !pirate.IsDead))
				return;

			run.SolveIn -= deltaSeconds;
			if (run.SolveIn > 0)
				return;

			run.Held = true;
			await quests.SolveGoal(player.Client!, UnchartedIslandCatalog.DefendGoal);
		}

		private async Task BoardWhenDue(Zone zone, BoardingRun run, double deltaSeconds)
		{
			run.NextIn -= deltaSeconds;
			if (run.NextIn > 0)
				return;

			foreach (var spot in UnchartedIslandCatalog.Waves[run.Waves].Pirates)
			{
				if (await encounters.Bring(zone, UnchartedIslandCatalog.Pirate, spot.Position, null, null, rotation: spot.Facing) is { } pirate)
					run.Pirates[pirate.Handle] = UnchartedIslandCatalog.TurnSeconds;
			}

			run.Waves++;
			if (run.Waves < UnchartedIslandCatalog.Waves.Count)
				run.NextIn += UnchartedIslandCatalog.Waves[run.Waves].AfterSeconds;
		}

		private static void TurnOnPlayer(Zone zone, BoardingRun run, WorldEntity player, double deltaSeconds)
		{
			foreach (var (handle, left) in run.Pirates.Where(p => p.Value >= 0).ToList())
			{
				run.Pirates[handle] = left - deltaSeconds;
				if (left > deltaSeconds || !zone.TryGet(handle, out var pirate) || pirate.IsDead)
					continue;

				run.Pirates[handle] = -1;
				pirate.LastAttackerHandle = player.Handle;
				pirate.LastCombatAt = DateTimeOffset.UtcNow;
			}
		}
	}
}
