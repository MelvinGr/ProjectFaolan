using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

namespace Faolan.GameServer.World
{
	/// <summary>One of Yah Chieng's vanishes: the round of mirages standing, or the one to come.</summary>
	public sealed class MirageRun(int size)
	{
		/// <summary>How many the standing or coming round has; below two, none is left to come.</summary>
		public int Size { get; set; } = size;

		public double Wait { get; set; } = YahChiengMirages.FirstRoundSeconds;

		public List<uint> Standing { get; } = [];
	}

	/// <summary>
	///     Yah Chieng's mirages (map 6421): each time he vanishes the raid breaks a round of them, then one fewer, down to
	///     a pair, and the last pair broken brings him back with his next aura.
	/// </summary>
	/// <remarks>
	///     The first vanish has one round of two, the fourth four rounds from five down. A mirage's own shield takes every
	///     hit until it is used up, and the one the raid struck most takes the others with it. Over the ten captured rounds that
	///     one's shield took 171,000 to 196,000, 183,000 on average: what the spells state (125,053 to 156,746) and what the
	///     swings do. The hit that breaks it is split, the shield taking what it had left and the health the rest, so a
	///     shield is a fixed amount. [V2: a level 80 raid capture, map 6421]
	/// </remarks>
	internal sealed class YahChiengMirages(EncounterService encounters)
	{
		private const uint JadeCitadel = 6421;
		internal const double FirstRoundSeconds = 4.0;
		private const double NextRoundSeconds = 2.6;
		private const double ReturnSeconds = 1.0;

		/// <summary>What a mirage's shield takes before it breaks, in display units.</summary>
		internal const long ShieldHolds = 183_000;

		internal static readonly Vector3[] Spots =
			[new(358.1f, 193.9f, 131.3f), new(320.1f, 193.8f, 132.1f), new(307.5f, 193.8f, 104.4f), new(321.3f, 194.1f, 80.7f), new(358.1f, 193.8f, 85.4f)];

		public async Task Tick(Zone zone, double deltaSeconds)
		{
			ArgumentNullException.ThrowIfNull(zone);
			if (zone.MapId != JadeCitadel)
				return;

			if (zone.Entities.FirstOrDefault(e => e is { NpcTemplateId: JadeCitadelInnerKits.YahChieng, IsDead: false, BossFight: not null, SelfBuff.Shields: true }) is not { } boss)
			{
				zone.Mirages = null; // the mirages of a fight that ended went with its other adds
				return;
			}

			var run = zone.Mirages ??= new MirageRun(Math.Clamp(boss.CastsMade.GetValueOrDefault(JadeCitadelInnerKits.Vanish) + 1, 2, Spots.Length));
			if (run.Standing.Count > 0)
			{
				var standing = run.Standing.Select(h => zone.TryGet(h, out var m) ? m : null).ToList();
				if (standing.TrueForAll(m => m is { IsDead: false, Absorbed: < ShieldHolds }))
					return;

				foreach (var mirage in standing.OfType<WorldEntity>())
					await encounters.Dismiss(mirage);
				run.Standing.Clear();
				run.Size--;
				run.Wait = run.Size >= 2 ? NextRoundSeconds : ReturnSeconds;
				return;
			}

			run.Wait -= deltaSeconds;
			if (run.Wait > 0)
				return;

			if (run.Size >= 2)
			{
				foreach (var spot in Spots.Take(run.Size))
					if (await encounters.Bring(zone, JadeCitadelInnerKits.Mirage, spot, boss, null) is { } mirage)
						run.Standing.Add(mirage.Handle);
				if (run.Standing.Count == 0)
					run.Size = 1; // no such creature in the data: he comes back rather than stay away for good
				return;
			}

			zone.Mirages = null;
			await KunWhuSacrifice.EndShield(zone, boss);
			foreach (var cast in boss.Kit!.CastsIn(boss.KitPhase).Where(c => c != JadeCitadelInnerKits.Vanish))
				boss.CastCooldowns[cast] = cast.OpeningCooldown;
		}
	}
}
