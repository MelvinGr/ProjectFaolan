using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Network.Codecs.World;
using Faolan.GameServer.Wire;

namespace Faolan.GameServer.World
{
	/// <summary>How far a zone's Oracle Manifestations have come: how many have sprung, and the one on its way.</summary>
	public sealed class ManifestationRun
	{
		public int Sprung { get; set; }

		/// <summary>The player the next one is coming for, while its effect plays.</summary>
		public uint? Player { get; set; }

		/// <summary>How long until it stands there.</summary>
		public double Seconds { get; set; }
	}

	/// <summary>
	///     The four Oracle Manifestations of the Pyramid of the Ancients (map 3024): nobody stands there until a player
	///     comes near the spot, when an effect plays on it and the Manifestation appears half a second later.
	/// </summary>
	/// <remarks>
	///     <para>
	///         They come one after another, each once the one before is dead, and each once: the player crossed the third and
	///         fourth spots before their turn and the second long after its own, and nothing came. [V2: a level 37-39 barbarian
	///         capture, frames 50268, 69252, 117468 and 118762.]
	///     </para>
	///     <para>
	///         [V0: what holds the third Manifestation back] The second's death alone did not bring the third. An emptied
	///         pyramid starts over here, as a new instance of it does.
	///     </para>
	/// </remarks>
	public sealed class OracleManifestations(WorldSimulation sim, Func<Zone, BossDeathSpawn, string, Task> spawn)
	{
		private const uint PyramidOfTheAncients = 3024;
		private const double ArrivalSeconds = 0.5;
		private const float FloorHeight = 8f;

		/// <summary>One of the four: who, where, how near a player brings it, and the effect it comes with.</summary>
		internal sealed record Manifestation(uint TemplateId, Vector3 Spot, float Radius, string Effect);

		// The radius is the player's distance when each came, to the last position they had sent.
		internal static readonly Manifestation[] InOrder =
		[
			new(14676, new Vector3(214.54f, 17.29f, 428.99f), 40f, "spawn_werewolf_boss"),
			new(14677, new Vector3(130.33f, 9.62f, 116.91f), 22.5f, "spawn_demon_generic4"),
			new(14678, new Vector3(23.93f, 18.56f, 354.41f), 25.5f, "spawn_demon_generic3"),
			new(14679, new Vector3(74.45f, 18.52f, 454.47f), 29f, "spawn_ice2")
		];

		public async Task Tick(Zone zone, double deltaSeconds)
		{
			ArgumentNullException.ThrowIfNull(zone);
			if (zone.MapId != PyramidOfTheAncients)
				return;

			var players = zone.Entities.Where(e => e is { IsPlayer: true, Client: not null }).ToList();
			if (players.Count == 0)
			{
				// One still standing stays, and the run with it.
				if (!zone.Entities.Any(e => InOrder.Any(m => m.TemplateId == e.NpcTemplateId)))
					zone.Manifestations = new ManifestationRun();
				return;
			}

			var run = zone.Manifestations;
			if (run.Sprung >= InOrder.Length)
				return;

			var next = InOrder[run.Sprung];
			if (run.Player is { } called)
			{
				run.Seconds -= deltaSeconds;
				if (run.Seconds > 0)
					return;

				run.Player = null;
				run.Sprung++;
				await spawn(zone, new BossDeathSpawn(next.TemplateId, next.Spot, Quaternion.Identity, 0), "Oracle Manifestations");
				if (zone.TryGet(called, out _) && zone.Entities.FirstOrDefault(e => e.NpcTemplateId == next.TemplateId && !e.IsDead) is { } arrived)
				{
					arrived.LastAttackerHandle = called;
					arrived.LastCombatAt = DateTimeOffset.UtcNow;
				}

				return;
			}

			if (run.Sprung > 0 && zone.Entities.Any(e => e.NpcTemplateId == InOrder[run.Sprung - 1].TemplateId && !e.IsDead))
				return;

			if (players.FirstOrDefault(p => p is { Invisible: false, Vitals: not { IsDead: true } } && MathF.Abs(p.Position.Y - next.Spot.Y) <= FloorHeight
			                                && WorldState.HorizontalDistance(p.Position, next.Spot) <= next.Radius) is not { } near)
				return;

			run.Player = near.Handle;
			run.Seconds = ArrivalSeconds;
			await EncounterService.ToViewers(sim.World.ZoneForEntity(near), near, EffectRecord(near.Handle, GameActionInstanceId.Next(), next));
		}

		/// <summary>The effect a Manifestation comes with, on the player who called it and at its spot.</summary>
		internal static byte[] EffectRecord(uint player, uint instance, Manifestation arriving)
		{
			return GameActionListCodec.Build(new GameActionListIIR(player, StartParticleEffectActionCodec.TypeId, instance,
				StartParticleEffectActionCodec.Build(new StartParticleEffectAction(arriving.Effect, arriving.Spot))));
		}
	}
}
