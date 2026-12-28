using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.World;
using Faolan.GameServer.Combat;
using Faolan.GameServer.Wire;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.World
{
	/// <summary>Where a player's trip under Kun Whu's room stands.</summary>
	public enum SacrificeStage
	{
		/// <summary>Kneeling at the dagger, the blade still to fall.</summary>
		Kneeling,

		/// <summary>In the chamber below, looking for the open portal.</summary>
		Below,

		/// <summary>Back in the room, carrying the aura that breaks the shield.</summary>
		Carrying
	}

	/// <summary>One player's trip: who, how far along, for how long, and the portal that is open to them.</summary>
	public sealed class SacrificeTrip(uint player, uint boss)
	{
		public uint Player { get; } = player;

		public uint Boss { get; } = boss;

		public SacrificeStage Stage { get; set; }

		/// <summary>How long the trip has been at its stage.</summary>
		public double Seconds { get; set; }

		/// <summary>The world object of the open portal, once below.</summary>
		public uint OpenPortal { get; set; }
	}

	/// <summary>
	///     The way through Kun Whu's shield (16305, the Abyss of Kun Whu, map 6312): a player gives themselves up to the
	///     Sacrificial Dagger, is sent under the room, finds the one open portal of three, and comes back with the aura
	///     that breaks the shield.
	/// </summary>
	/// <remarks>
	///     <para>
	///         The order and the times are the six captured trips': the use starts the kneel and the dagger's effect; 3.5 s
	///         on, the Invisible Shapeshifter's blade takes half the player's health and leaves them the Aura of the
	///         Underworld, which kills after 120.1 s, and they arrive below; the portal returns them beside the
	///         dagger with the aura ended and Demon Chains on them; and their aura reaches him every 2 s until the shield
	///         is down. [V2: a level 80 necromancer capture, map 6312, frames 41230, 41480, 43306 and 43476.]
	///     </para>
	///     <para>
	///         [V0: not captured] How near the returned player must be, what becomes of a trip when the fight
	///         ends, and that one player goes at a time. A trip the fight ends on brings its player back up, so nobody is
	///         left below.
	///     </para>
	/// </remarks>
	public sealed class KunWhuSacrifice(WorldSimulation sim, Func<WorldEntity, BossStep, Task> runStep, Func<WorldEntity, Task> broadcastDespawn, ILogger logger)
	{
		/// <summary>The Sacrificial Dagger at (272.0, 65.0, 267.6).</summary>
		public const uint Dagger = 4097100803;

		private const uint AbyssOfKunWhu = 6312;
		private const uint Shapeshifter = 16416;
		private const uint LesserFiend = 16493;

		internal const uint AuraOfTheUnderworld = 4066030;
		internal const uint AuraCentiseconds = 12010;
		internal const uint DemonChains = 4052408;
		internal const uint ChainsCentiseconds = 90000;
		private const uint SacrificialBlade = 4051590;

		private const uint KneelActionId = 229662;
		private const uint KneelCentiseconds = 540;
		private const uint DaggerAttractor = 1;
		private const string DaggerEffect = "special_kunwhu_dagger.particleeffect";

		private const double BladeSeconds = 3.5;
		private const double AuraPulseSeconds = 2.0;
		private const float PortalReach = 4f;
		private const float AuraReach = 10f; // [V0: the capture states no radius]

		// The open and shut looks of a portal: its mesh, and the kd-tree that blocks it.
		private const uint ShutMesh = 0x40A7D1;
		private const uint ShutKdtree = 0x40A7D3;

		/// <summary>The three portals below, by world object.</summary>
		internal static readonly uint[] Portals = [3211770119, 3684056542, 2258531797];

		internal static readonly Vector3 Below = new(278f, 254f, 155f);
		internal static readonly Vector3 Above = new(281f, 58.5f, 276f);
		private static readonly Vector3 BladeSpot = new(277f, 63f, 262f);

		// The fiends waiting below, which each phase of the fight adds to.
		private static readonly Vector3[] FiendSpots =
		[
			new(250f, 261f, 322f), new(250f, 256f, 294f),
			new(361f, 256f, 266f), new(343f, 255f, 292f), new(317f, 256f, 293f),
			new(270f, 252f, 184f), new(240f, 252f, 221f), new(258f, 254f, 219f), new(277f, 256f, 245f), new(315f, 257f, 295f)
		];

		/// <summary>How many of the fiends wait below at the boss's first, second and third shield.</summary>
		private static readonly int[] FiendsAtShield = [2, 5, 10];

		/// <summary>A player using a world object: true when it is the dagger, whatever came of it.</summary>
		public async Task<bool> Use(WorldEntity player, uint worldObjectId)
		{
			ArgumentNullException.ThrowIfNull(player);
			if (worldObjectId != Dagger)
				return false;

			var zone = sim.World.ZoneForEntity(player);
			if (zone.Sacrifice != null || player.Vitals is { IsDead: true } || ShieldedBoss(zone) is not { } boss)
			{
				logger.LogInformation("Kun Whu: {Player} used the dagger with no shield up, or while another is on their way - nothing happens.", player.Name);
				return true;
			}

			zone.Sacrifice = new SacrificeTrip(player.Handle, boss.Handle);
			await EncounterService.ToViewers(zone, player, KneelRecord(player.Handle, player.NextBehaviorPhase()));
			await EncounterService.ToViewers(zone, player, DaggerRecord(player.Handle, GameActionInstanceId.Next(), false));
			logger.LogInformation("Kun Whu: {Player} kneels to the Sacrificial Dagger.", player.Name);
			return true;
		}

		/// <summary>Moves the zone's trip on, and brings up anyone standing at a portal with none.</summary>
		public async Task Tick(Zone zone, double deltaSeconds)
		{
			ArgumentNullException.ThrowIfNull(zone);
			if (zone.MapId != AbyssOfKunWhu)
				return;

			if (zone.Sacrifice is not { } trip)
			{
				// A player who logged out below, or was raised there, has every portal open to them.
				foreach (var lost in zone.Entities.Where(e => e is { IsPlayer: true, Client: not null, Vitals.IsDead: false } && Portals.Any(p => AtPortal(zone, e, p))).ToList())
					await Rise(lost);
				return;
			}

			if (!zone.TryGet(trip.Player, out var player) || player is not { Client: not null, Vitals: { IsDead: false } vitals })
			{
				player?.OutOfFight = false;
				zone.Sacrifice = null;
				return;
			}

			trip.Seconds += deltaSeconds;
			switch (trip.Stage)
			{
				case SacrificeStage.Kneeling when trip.Seconds >= BladeSeconds:
					if (ShieldedBoss(zone) is { } boss)
						await Fall(zone, trip, player, vitals, boss);
					else
						zone.Sacrifice = null;
					break;
				case SacrificeStage.Below when AtPortal(zone, player, trip.OpenPortal):
					await Rise(player);
					trip.Stage = SacrificeStage.Carrying;
					trip.Seconds = 0;
					await Land(zone, player, player.Handle, DemonChains, ChainsCentiseconds);
					break;
				case SacrificeStage.Below when trip.Seconds * 100 >= AuraCentiseconds:
					// The aura cannot be sustained: it kills whoever it runs out on.
					var left = (int)vitals.Health;
					vitals.ApplyHealthDelta(-left);
					await Hurt(zone, player, vitals, -left, trip.Boss, AuraOfTheUnderworld, DamageSchool.Unholy);
					player.OutOfFight = false;
					zone.Sacrifice = null;
					break;
				case SacrificeStage.Carrying when trip.Seconds >= AuraPulseSeconds:
					trip.Seconds -= AuraPulseSeconds;
					if (ShieldedBoss(zone) is not { } shielded)
						zone.Sacrifice = null;
					else if (WorldState.HorizontalDistance(player.Position, shielded.Position) <= AuraReach)
					{
						await EndShield(zone, shielded);
						zone.Sacrifice = null;
						logger.LogInformation("Kun Whu: {Player}'s aura breaks his shield.", player.Name);
					}

					break;
			}
		}

		/// <summary>His fight is over: his shield goes, and whoever is on a trip comes back up.</summary>
		public async Task End(WorldEntity boss)
		{
			ArgumentNullException.ThrowIfNull(boss);
			var zone = sim.World.ZoneForEntity(boss);
			if (boss.Shielded)
				await EndShield(zone, boss);
			if (zone.Sacrifice is not { } trip || trip.Boss != boss.Handle)
				return;

			zone.Sacrifice = null;
			if (zone.TryGet(trip.Player, out var player) && trip.Stage == SacrificeStage.Below)
			{
				player.OutOfFight = false;
				if (player is { Client: not null, Vitals.IsDead: false })
					await Rise(player);
			}
		}

		private static WorldEntity? ShieldedBoss(Zone zone)
		{
			return zone.Entities.FirstOrDefault(e => e is { NpcTemplateId: KunWhuKits.KunWhuTemplate, BossFight: not null, Shielded: true, IsDead: false });
		}

		// The blade falls: half the player's health, the aura, the fiends below, one portal opened, and the way down.
		private async Task Fall(Zone zone, SacrificeTrip trip, WorldEntity player, EntityVitals vitals, WorldEntity boss)
		{
			await runStep(boss, new BossStep.Summon(new CastSummon(Shapeshifter, CastSummonPlace.Spots, 1.0) { Waits = true }, BladeSpot));
			var hand = zone.Entities.LastOrDefault(e => e.NpcTemplateId == Shapeshifter && e.WaveOf == boss.Handle)?.Handle ?? boss.Handle;

			var hurt = (int)(vitals.MaxHealth / 2);
			vitals.ApplyHealthDelta(-hurt);
			await Hurt(zone, player, vitals, -hurt, hand, SacrificialBlade, DamageSchool.Piercing);
			await EncounterService.ToViewers(zone, player, DaggerRecord(player.Handle, GameActionInstanceId.Next(), true));
			if (vitals.IsDead)
			{
				zone.Sacrifice = null;
				return;
			}

			await Land(zone, player, hand, AuraOfTheUnderworld, AuraCentiseconds);

			foreach (var old in zone.Entities.Where(e => e.NpcTemplateId == LesserFiend && !e.IsDead).ToList())
			{
				await broadcastDespawn(old);
				sim.World.Remove(old);
			}

			var shield = Math.Clamp((boss.BossFight?.VariantsDrawn.Count ?? 1) - 1, 0, FiendsAtShield.Length - 1);
			foreach (var spot in FiendSpots.Take(FiendsAtShield[shield]))
				await runStep(boss, new BossStep.Summon(new CastSummon(LesserFiend, CastSummonPlace.Spots, 600) { Waits = true }, spot));

			trip.Stage = SacrificeStage.Below;
			trip.Seconds = 0;
			trip.OpenPortal = Portals[Random.Shared.Next(Portals.Length)];
			player.OutOfFight = true;
			await sim.RelocateSameMap(player.Client!, Below);
			foreach (var portal in Portals)
				await ShowPortal(zone, portal, portal == trip.OpenPortal);
			logger.LogInformation("Kun Whu: the dagger sends {Player} below; portal {Portal} is open.", player.Name, trip.OpenPortal);
		}

		private async Task Rise(WorldEntity player)
		{
			player.OutOfFight = false;
			await sim.RelocateSameMap(player.Client!, Above);
			var wire = MagicBuffIds.WireIdOf(AuraOfTheUnderworld, MagicBuffIds.FormApply);
			if (player.ActiveBuffs.TryRemove(wire, out var aura))
				await EncounterService.ToViewers(sim.World.ZoneForEntity(player), player, NpcCombatService.BuffEndRecord(player.Handle, aura.CasterHandle, AuraOfTheUnderworld));
		}

		internal static async Task EndShield(Zone zone, WorldEntity boss)
		{
			if (boss.SelfBuff is not { } shield)
				return;

			boss.SelfBuff = null;
			await EncounterService.ToViewers(zone, boss, NpcCombatService.BuffEndRecord(boss.Handle, boss.Handle, shield.SpellBaseId));
		}

		// A timed effect on the player, which the world tick ends like any other.
		private static async Task Land(Zone zone, WorldEntity player, uint caster, uint spell, uint centiseconds)
		{
			await EncounterService.ToViewers(zone, player, EffectRecord(player.Handle, caster, player.Level, spell, centiseconds, ServerUptimeClock.ExpiryFromNow(centiseconds * 10UL)));
			BuffTickService.TrackPlayerEffect(player, caster, MagicBuffIds.WireIdOf(spell, MagicBuffIds.FormApply), centiseconds * 10);
		}

		private static async Task Hurt(Zone zone, WorldEntity player, EntityVitals vitals, int delta, uint caster, uint spell, DamageSchool school)
		{
			player.LastAttackerHandle = caster;
			player.LastCombatAt = DateTimeOffset.UtcNow;
			await EncounterService.ToViewers(zone, player, CombatService.CreatureSpellRecord(player.Handle, vitals.Health, delta, (uint)school, caster, spell, 80));
			await GameWire.SendStatUpdate(player.Client!, vitals.ToCurrentsBlock(DateTimeOffset.UtcNow), player.Handle);
		}

		private static bool AtPortal(Zone zone, WorldEntity player, uint portal)
		{
			return zone.WorldObjects.FirstOrDefault(o => o.Row.Id == portal) is { } door && Vector3.Distance(door.Position, player.Position) <= PortalReach;
		}

		private static async Task ShowPortal(Zone zone, uint portal, bool open)
		{
			if (zone.WorldObjects.FirstOrDefault(o => o.Row.Id == portal) is not { } door)
				return;

			door.MovedLook = WorldObjectLook.Of(door.Row) with { GeometryAssetId = open ? 0 : ShutMesh, Kdtree = open ? 0 : ShutKdtree };
			foreach (var record in PortalRecords(WorldObjectColumns.TypeTagForClass(door.SubOpcode), door.Handle, door.Row.GeometryAssetType, open))
				await WorldObjectService.BroadcastToViewers(zone, door, record);
		}

		/// <summary>A portal opening or shutting: its mesh, then its collision.</summary>
		internal static IEnumerable<byte[]> PortalRecords(uint typeTag, uint handle, uint meshType, bool open)
		{
			yield return SimpleDynelVisualChangeCodec.Build(SimpleDynelVisualChanges.ChangeMesh(typeTag, handle, open ? 0 : ShutMesh, meshType));
			yield return SimpleDynelVisualChangeCodec.Build(SimpleDynelVisualChanges.SetKdTree(typeTag, handle, open ? 0 : ShutKdtree));
		}

		/// <summary>The kneel at the dagger.</summary>
		internal static byte[] KneelRecord(uint player, uint tick)
		{
			return BehaviorControlCenterCodec.Build(BehaviorAnimations.AmbientEmote(player, KneelActionId, tick, KneelCentiseconds));
		}

		/// <summary>The dagger's effect on the player, starting or ending.</summary>
		internal static byte[] DaggerRecord(uint player, uint instance, bool ends)
		{
			return GameActionListCodec.Build(new GameActionListIIR(player, StartParticleEffectActionCodec.TypeId, instance,
				StartParticleEffectActionCodec.Build(new StartParticleEffectAction(DaggerEffect, Vector3.Zero, DaggerAttractor) { Ends = ends })));
		}

		/// <summary>A trip's effect landing on its player; one they put on themselves says a player cast it.</summary>
		internal static byte[] EffectRecord(uint player, uint caster, uint level, uint spell, uint centiseconds, ulong expiry)
		{
			return MagicBuffCodec.Build(new MagicBuffIIR(player, 0x00, spell, MagicBuffIds.FormApply, caster,
				MagicBuffDataCodec.Build(MagicBuffDatas.Apply(spell, centiseconds, expiry, level, casterIsPlayer: caster == player))));
		}
	}
}
