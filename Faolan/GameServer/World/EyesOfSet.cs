using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Enums;
using Faolan.Core;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.World;
using Faolan.GameServer.Wire;

namespace Faolan.GameServer.World
{
	/// <summary>What the Eyes of Set have going in one Black Castle.</summary>
	public sealed class EyeRun
	{
		/// <summary>The Protector each Eye has called, by the Eye's DisplayId.</summary>
		internal Dictionary<uint, EyeProtector> Protectors { get; } = [];

		/// <summary>The players his drain is on.</summary>
		internal List<EyeDrain> Drains { get; } = [];
	}

	/// <summary>One Protector standing: whether he has shown his arrival, and how long he has had no one to fight.</summary>
	internal sealed class EyeProtector(uint handle)
	{
		public uint Handle { get; } = handle;

		public bool Arrived { get; set; }

		public double IdleSeconds { get; set; }
	}

	/// <summary>The drain on one player, which outlives the Protector who laid it.</summary>
	internal sealed class EyeDrain(uint player, uint caster, uint level)
	{
		public uint Player { get; } = player;

		public uint Caster { get; } = caster;

		public uint Level { get; } = level;

		public int TicksLeft { get; set; } = EyesOfSet.DrainTicks;

		public double NextTick { get; set; } = EyesOfSet.DrainTickSeconds;
	}

	/// <summary>
	///     The two Eyes of Set of the Black Castle (map 3001). Whoever walks into the beam of one that still stands calls the
	///     Protector of the Eye. Hits hardly mark him, and whoever strikes him is drained; breaking his Eye kills him at once.
	///     An Eye stands again 15 minutes after it breaks, as any breakable object of its kind.
	/// </summary>
	/// <remarks>
	///     The captures hold four Protectors, three at the eastern Eye and one at the western, each dead in the frame its Eye
	///     broke, and no crossing under a broken Eye that called one. [V2: a level 41 barbarian's group, map 3001.] The
	///     eastern beam's edges are bracketed to about 3 units; the western passage's come from one crossing, and the strip
	///     right under the western Eye mirrors the eastern one. [V0] That he leaves when no one is left to fight is a
	///     guess too. [V0]
	/// </remarks>
	internal sealed class EyesOfSet(EncounterService encounters)
	{
		private const uint BlackCastle = 3001;
		internal const uint Protector = 14757, EastEye = 3813065, WestEye = 3813064;

		internal const uint Snared = 210928, SnareImmunity = 3882154, StaminaDrain = 210133, ManaDrain = 210138;
		internal const uint DrainCentiseconds = 800;
		internal const int DrainTicks = 4;
		internal const double DrainTickSeconds = 2, IdleLimitSeconds = 30;
		private const int LandingPercent = 10, TickPercent = 5;

		private const string ArrivalEffect = "spawn_demon_generic3.particleeffect";
		private static readonly uint[] ArrivalActions = [16985, 16994];

		/// <summary>He only swings, for 356 on most of the captured hits (289 to 427), and no hit took a whole point of health.</summary>
		internal static readonly CreatureKit Kit = new(false, false, 0, [])
			{ MostPerHit = 1, SwingDamage = 356, SwingLeaves = new SwingEffect(Snared, 1800, SnareImmunity, 4000), NotesStrikers = true };

		private sealed record Beam(float MinX, float MaxX, float MinZ, float MaxZ)
		{
			// The floor under the Eyes, not the storeys above or below it.
			public bool Holds(Vector3 at)
			{
				return at.X >= MinX && at.X <= MaxX && at.Z >= MinZ && at.Z <= MaxZ && at.Y is > 28f and < 40f;
			}
		}

		private sealed record Eye(uint DisplayId, Vector3 Spot, Beam[] Beams);

		private static readonly Eye[] Eyes =
		[
			new(EastEye, new Vector3(526.4f, 32.6f, 311.6f), [new Beam(516f, 531f, 309f, 314f)]),
			new(WestEye, new Vector3(428.7f, 32.6f, 311.2f), [new Beam(423f, 438f, 309f, 314f), new Beam(404.6f, 411.5f, 312f, 330f)])
		];

		public async Task Tick(Zone zone, double deltaSeconds)
		{
			ArgumentNullException.ThrowIfNull(zone);
			if (zone.MapId != BlackCastle)
				return;

			foreach (var eye in Eyes)
				await Watch(zone, eye, deltaSeconds);
			await TickDrains(zone, deltaSeconds);
		}

		private async Task Watch(Zone zone, Eye eye, double deltaSeconds)
		{
			if (zone.WorldObjects.FirstOrDefault(o => o.Row.DisplayId == eye.DisplayId) is not { } obj)
				return;

			var protectors = zone.Eyes.Protectors;
			if (protectors.TryGetValue(eye.DisplayId, out var called))
			{
				if (!zone.TryGet(called.Handle, out var protector) || protector.IsDead)
				{
					protectors.Remove(eye.DisplayId);
					return;
				}

				await AnswerStrikers(zone, protector);
				if (obj.IsBroken)
				{
					protectors.Remove(eye.DisplayId);
					await Die(zone, protector);
					return;
				}

				await Arrive(zone, called, protector);
				called.IdleSeconds = protector.InCombat ? 0 : called.IdleSeconds + deltaSeconds;
				if (called.IdleSeconds < IdleLimitSeconds)
					return;

				protectors.Remove(eye.DisplayId);
				await encounters.Dismiss(protector);
				return;
			}

			if (obj.IsBroken || zone.Entities.FirstOrDefault(e => e is { IsPlayer: true, IsDead: false } && eye.Beams.Any(b => b.Holds(e.Position))) is not { } intruder)
				return;

			if (await encounters.Bring(zone, Protector, eye.Spot, null, null) is not { } arrival)
				return;

			arrival.LastAttackerHandle = intruder.Handle;
			arrival.LastCombatAt = DateTimeOffset.UtcNow;
			protectors[eye.DisplayId] = new EyeProtector(arrival.Handle);
		}

		// Once somebody has him on screen: a client plays nothing on a creature it has not been given.
		private static async Task Arrive(Zone zone, EyeProtector called, WorldEntity protector)
		{
			if (called.Arrived || !zone.Entities.Any(e => e.IsPlayer && e.Knowledge.Known.Contains(protector.Handle)))
				return;

			called.Arrived = true;
			await EncounterService.ToViewers(zone, protector, ArrivalRecord(protector.Handle, GameActionInstanceId.Next()));
			foreach (var action in ArrivalActions)
				await EncounterService.ToViewers(zone, protector, ActionRecord(protector.Handle, action, protector.NextBehaviorPhase()));
		}

		// No one's kill: it gives no experience and leaves no bag.
		private async Task Die(Zone zone, WorldEntity protector)
		{
			protector.DropsNoLoot = true;
			protector.Vitals!.Health = 0;
			protector.MarkDead();
			await encounters.Sim.EndBuffsOnDeath(protector);
			foreach (var record in NpcBroadcaster.DeathRecords(protector))
				await EncounterService.ToViewers(zone, protector, record);
		}

		private static async Task AnswerStrikers(Zone zone, WorldEntity protector)
		{
			foreach (var handle in protector.Strikers.ToList())
			{
				if (!zone.TryGet(handle, out var striker) || striker is not { IsPlayer: true, IsDead: false, GodMode: false })
					continue;

				var drains = zone.Eyes.Drains;
				if (drains.Find(d => d.Player == handle) is { } running)
				{
					drains.Remove(running);
					await End(zone, striker, running);
				}

				var drain = new EyeDrain(handle, protector.Handle, protector.Level);
				drains.Add(drain);
				foreach (var (spell, stat) in Pools)
				{
					await EncounterService.ToViewers(zone, striker, DrainEffectRecord(handle, striker.Level, drain.Caster, drain.Level, spell, ServerUptimeClock.ExpiryFromNow(DrainCentiseconds * 10UL)));
					await Take(striker, drain, spell, stat, LandingPercent);
				}

				await PushVitals(striker);
			}

			protector.Strikers.Clear();
		}

		private static async Task TickDrains(Zone zone, double deltaSeconds)
		{
			foreach (var drain in zone.Eyes.Drains.ToList())
			{
				if (!zone.TryGet(drain.Player, out var player) || player.IsDead)
				{
					zone.Eyes.Drains.Remove(drain);
					if (player != null)
						await End(zone, player, drain);
					continue;
				}

				drain.NextTick -= deltaSeconds;
				if (drain.NextTick > 0)
					continue;

				drain.NextTick += DrainTickSeconds;
				foreach (var (spell, stat) in Pools)
					await Take(player, drain, spell, stat, TickPercent);
				await PushVitals(player);
				if (--drain.TicksLeft > 0)
					continue;

				zone.Eyes.Drains.Remove(drain);
				await End(zone, player, drain);
			}
		}

		private static readonly (uint Spell, CharacterStatId Stat)[] Pools = [(StaminaDrain, CharacterStatId.StaminaCurrent), (ManaDrain, CharacterStatId.ManaCurrent)];

		// A share of the full pool, never more than is left in it.
		private static async Task Take(WorldEntity player, EyeDrain drain, uint spell, CharacterStatId stat, int percent)
		{
			if (player is not { Client: { } client, Vitals: { } vitals })
				return;

			var stamina = stat == CharacterStatId.StaminaCurrent;
			var taken = Math.Min(stamina ? vitals.Stamina : vitals.Mana, (uint)((stamina ? vitals.MaxStamina : vitals.MaxMana) * percent / 100));
			if (taken == 0)
				return;

			uint left;
			if (stamina)
				left = vitals.Stamina -= taken;
			else
				left = vitals.Mana -= taken;
			await WorldIir.Send(client, DrainRecord(player.Handle, (uint)stat, left * 100, -(int)taken * 100, drain.Caster, spell, drain.Level));
		}

		private static Task PushVitals(WorldEntity player)
		{
			return player is { Client: { } client, Vitals: { } vitals } ? GameWire.SendStatUpdate(client, vitals.ToCurrentsBlock(), player.Handle) : Task.CompletedTask;
		}

		private static async Task End(Zone zone, WorldEntity player, EyeDrain drain)
		{
			foreach (var (spell, _) in Pools)
				await EncounterService.ToViewers(zone, player, NpcCombatService.BuffEndRecord(player.Handle, drain.Caster, spell));
		}

		/// <summary>The burst he comes in.</summary>
		internal static byte[] ArrivalRecord(uint protector, uint instance)
		{
			return RemusesMantises.EffectRecord(protector, instance, ArrivalEffect, false);
		}

		/// <summary>One of the two movements he makes as he comes.</summary>
		internal static byte[] ActionRecord(uint protector, uint action, uint phase)
		{
			return BehaviorControlCenterCodec.Build(BehaviorAnimations.ScriptedBehavior(protector, BehaviorId.BccAction, action, phase));
		}

		/// <summary>One of the two drains on whoever strikes him.</summary>
		internal static byte[] DrainEffectRecord(uint player, uint playerLevel, uint protector, uint level, uint spell, ulong expiry)
		{
			var data = MagicBuffDatas.Apply(spell, DrainCentiseconds, expiry, level, casterIsPlayer: false, playerLevel);
			uint[] descriptor = [.. data.Descriptor];
			descriptor[0] = 2; // where retail's server says the effect came from; the client reads nothing of it
			return MagicBuffCodec.Build(new MagicBuffIIR(player, 0x00, spell, MagicBuffIds.FormApply, protector, MagicBuffDataCodec.Build(data with { Descriptor = descriptor })));
		}

		/// <summary>What a drain takes, in wire units.</summary>
		internal static byte[] DrainRecord(uint player, uint stat, uint left, int delta, uint protector, uint spell, uint level)
		{
			return StatDamageCodec.Build(StatDamages.CreatureDrain(player, stat, left, delta, protector, spell, level) with { Idx = 2 });
		}
	}
}
