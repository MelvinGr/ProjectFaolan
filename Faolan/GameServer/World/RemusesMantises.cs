using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.World;
using Faolan.GameServer.Wire;

namespace Faolan.GameServer.World
{
	/// <summary>One pull of Remuses, or the wait for it: who is caged where, and how his rounds go.</summary>
	public sealed class MantisRun
	{
		/// <summary>The caged mantis at each spot.</summary>
		public Dictionary<int, uint> Caged { get; } = [];

		/// <summary>The empty cages, each with how long until it is filled again.</summary>
		public Dictionary<int, double> Empty { get; } = [];

		public bool Fighting { get; set; }

		public bool Protected { get; set; }

		public bool Rising { get; set; }

		/// <summary>How long the round he is on has left.</summary>
		public double Left { get; set; }
	}

	/// <summary>
	///     Remuses' protection (map 3001): he fights for 33 s, then nothing hurts him for 34 s while two of the eight
	///     mantises caged round his room come for the group.
	/// </summary>
	/// <remarks>
	///     His first round is 12.2 s, the middle one of the three captured. A cage is filled again 10 s after it opens, and a
	///     wipe empties the room and fills all eight 1.1 s later. Which two wake is drawn at random: no two captured rounds
	///     opened the same pair. [V2: a level 41 barbarian's group, map 3001, frames 257039 to 259213.] What becomes of the
	///     caged ones when he dies was not captured; they stay caged. [V0]
	/// </remarks>
	internal sealed class RemusesMantises(EncounterService encounters)
	{
		private const uint BlackCastle = 3001;
		internal const double FirstRoundSeconds = 12.2, RoundSeconds = 33, ProtectedSeconds = 34.3, RiseSeconds = 3.4;
		internal const double RefillSeconds = 10, WipeRefillSeconds = 1.1;
		private const int WokenEachRound = 2;
		private const float CageReach = 6f;

		private const uint ProtectedEmote = 137864, RiseEmote = 164957, RiseCentiseconds = 340;
		private const uint CageEffect = 0x3A3BBE, EffectAttractor = 0x23;
		private const string ProtectionEffect = "special_remuses_protection.particleeffect", WakeEffect = "special_mantisspawn.particleeffect";

		// The markers over the cages, which carry each cage's effect.
		private const uint FirstMarker = 3816324, LastMarker = 3816331;

		internal static readonly Vector3[] Spots =
		[
			new(88.6f, 40.1f, 291.3f), new(95.0f, 40.1f, 323.7f), new(105.5f, 40.1f, 265.5f), new(119.2f, 40.1f, 343.2f),
			new(152.1f, 40.1f, 343.3f), new(165.7f, 40.1f, 265.6f), new(176.2f, 40.1f, 323.3f), new(180.3f, 40.1f, 292.5f)
		];

		private static readonly CreatureKit CagedKit = new(true, true, 0, []) { Untouchable = true };

		public async Task Tick(Zone zone, double deltaSeconds)
		{
			ArgumentNullException.ThrowIfNull(zone);
			if (zone.MapId != BlackCastle || zone.Entities.FirstOrDefault(e => e is { NpcTemplateId: BlackCastleKits.Remuses, IsDead: false }) is not { } boss)
				return;

			var run = zone.Mantises ??= Cage(zone);
			var fighting = boss is { InCombat: true, BossFight: not null };
			if (run.Fighting && !fighting)
			{
				await Wipe(zone, run, boss);
				return;
			}

			foreach (var (spot, left) in run.Empty.ToList())
			{
				run.Empty[spot] = left - deltaSeconds;
				if (run.Empty[spot] > 0)
					continue;

				run.Empty.Remove(spot);
				if (await encounters.Bring(zone, BlackCastleKits.EnthralledMantis, Spots[spot], boss, null, hostile: false) is not { } mantis)
					continue;

				Shut(mantis);
				run.Caged[spot] = mantis.Handle;
				await ShowCage(zone, spot, true);
			}

			if (!fighting)
				return;

			if (!run.Fighting)
			{
				run.Fighting = true;
				run.Left = FirstRoundSeconds;
			}

			run.Left -= deltaSeconds;
			if (run is { Protected: true, Rising: false } && run.Left <= RiseSeconds)
			{
				run.Rising = true;
				await EncounterService.ToViewers(zone, boss, RiseRecord(boss.Handle, boss.NextBehaviorPhase()));
			}

			// He ends the cast he is on before he goes behind it.
			if (run.Left > 0 || !run.Protected && boss.CastInFlight != null)
				return;

			if (run.Protected)
			{
				await Protect(zone, run, boss, false);
				run.Left = RoundSeconds;
				return;
			}

			await Protect(zone, run, boss, true);
			run.Left = ProtectedSeconds;
			foreach (var spot in run.Caged.Keys.OrderBy(_ => Random.Shared.Next()).Take(WokenEachRound).ToList())
				await Wake(zone, run, boss, spot);
		}

		// The placed mantises are the first to be caged; one that is dead leaves its cage to be filled.
		private static MantisRun Cage(Zone zone)
		{
			var run = new MantisRun();
			var placed = zone.Entities.Where(e => e is { NpcTemplateId: BlackCastleKits.EnthralledMantis, IsDead: false }).ToList();
			for (var spot = 0; spot < Spots.Length; spot++)
			{
				if (placed.FirstOrDefault(m => WorldState.HorizontalDistance(m.Position, Spots[spot]) <= CageReach) is not { } mantis)
				{
					run.Empty[spot] = 0;
					continue;
				}

				Shut(mantis);
				run.Caged[spot] = mantis.Handle;
			}

			return run;
		}

		private static void Shut(WorldEntity mantis)
		{
			mantis.Hostile = false;
			mantis.Kit = CagedKit;
			mantis.Route.NoRespawn = true; // its cage is filled on Remuses' clock, not its own
		}

		private static async Task Wake(Zone zone, MantisRun run, WorldEntity boss, int spot)
		{
			run.Caged.Remove(spot, out var handle);
			run.Empty[spot] = RefillSeconds;
			await ShowCage(zone, spot, false);
			if (!zone.TryGet(handle, out var mantis) || mantis.IsDead)
				return;

			mantis.Hostile = true;
			mantis.Kit = null;
			mantis.WaveOf = boss.Handle;
			if (boss.AggroTarget is { } target)
			{
				mantis.LastAttackerHandle = target.Handle;
				mantis.LastCombatAt = DateTimeOffset.UtcNow;
			}

			await EncounterService.ToViewers(zone, mantis, EffectRecord(mantis.Handle, GameActionInstanceId.Next(), WakeEffect, false));
		}

		private static async Task Protect(Zone zone, MantisRun run, WorldEntity boss, bool on)
		{
			run.Protected = on;
			run.Rising = false;
			boss.Kit = CreatureKits.For(BlackCastleKits.Remuses)! with { Untouchable = on };
			await EncounterService.ToViewers(zone, boss, EffectRecord(boss.Handle, GameActionInstanceId.Next(), ProtectionEffect, !on));
			if (on)
				await EncounterService.ToViewers(zone, boss, ProtectedRecord(boss.Handle, boss.NextBehaviorPhase()));
		}

		private async Task Wipe(Zone zone, MantisRun run, WorldEntity boss)
		{
			if (run.Protected)
				await Protect(zone, run, boss, false);
			foreach (var mantis in zone.Entities.Where(e => e is { NpcTemplateId: BlackCastleKits.EnthralledMantis, IsDead: false }).ToList())
				await encounters.Dismiss(mantis);

			zone.Mantises = new MantisRun();
			for (var spot = 0; spot < Spots.Length; spot++)
			{
				zone.Mantises.Empty[spot] = WipeRefillSeconds;
				await ShowCage(zone, spot, false);
			}
		}

		private static async Task ShowCage(Zone zone, int spot, bool shut)
		{
			var marker = zone.WorldObjects.Where(o => o.Row.DisplayId is >= FirstMarker and <= LastMarker).MinBy(o => WorldState.HorizontalDistance(o.Position, Spots[spot]));
			if (marker != null)
				await WorldObjectService.BroadcastToViewers(zone, marker, CageRecord(WorldObjectColumns.TypeTagForClass(marker.SubOpcode), marker.Handle, shut));
		}

		/// <summary>A cage's effect, starting as it is filled or stopping as it opens.</summary>
		internal static byte[] CageRecord(uint typeTag, uint marker, bool shut)
		{
			return SimpleDynelVisualChangeCodec.Build(shut
				? SimpleDynelVisualChanges.StartParticleEffect(typeTag, marker, CageEffect, EffectAttractor, 0, Vector3.Zero)
				: SimpleDynelVisualChanges.StopParticleEffect(typeTag, marker));
		}

		/// <summary>He takes his place behind the protection.</summary>
		internal static byte[] ProtectedRecord(uint boss, uint tick)
		{
			return BehaviorControlCenterCodec.Build(BehaviorAnimations.ScriptedBehavior(boss, BehaviorId.Emote, ProtectedEmote, tick));
		}

		/// <summary>He rises to fight again.</summary>
		internal static byte[] RiseRecord(uint boss, uint tick)
		{
			return BehaviorControlCenterCodec.Build(BehaviorAnimations.AmbientEmote(boss, RiseEmote, tick, RiseCentiseconds));
		}

		/// <summary>An effect on him or a mantis, starting or ending.</summary>
		internal static byte[] EffectRecord(uint on, uint instance, string effect, bool ends)
		{
			return GameActionListCodec.Build(new GameActionListIIR(on, StartParticleEffectActionCodec.TypeId, instance,
				StartParticleEffectActionCodec.Build(new StartParticleEffectAction(effect, Vector3.Zero, EffectAttractor) { Ends = ends })));
		}

		internal static string Protection => ProtectionEffect;

		internal static string Waking => WakeEffect;
	}
}
