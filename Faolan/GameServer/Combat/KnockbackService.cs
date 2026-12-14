using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Progression;
using Faolan.GameServer.World;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.Combat
{
	/// <summary>
	///     Knockback: resolve the shove against the victim's resistance, then send retail's knockback sequence - the
	///     forced move that slides the victim, the stagger and recovery it animates with, and the buffs on both sides.
	/// </summary>
	/// <remarks>
	///     This is built after <see cref="ISpellEffectOutbound" /> exists, which is what lets the self-buffs it applies
	///     be an ordinary constructor argument. Moving the shove back onto <see cref="WorldBroadcaster" /> - which is
	///     built below that port - would reintroduce a construction cycle that only a bound seam could break.
	/// </remarks>
	public sealed class KnockbackService
	{
		/// <summary>
		///     How far from the victim's height the standing-height search reaches for the surface it lands on - the
		///     NPC walk's 5 m. The snap itself is unconditional: a shove down a slope lands on the slope.
		/// </summary>
		private const float KnockbackGroundTolerance = 5f;

		private readonly ILogger _logger;
		private readonly WorldSimulation _sim;
		private readonly ISpellEffectOutbound _spellEffects;

		public KnockbackService(WorldSimulation sim, ISpellEffectOutbound spellEffects, ILogger logger)
		{
			_sim = sim;
			_spellEffects = spellEffects;
			_logger = logger;
		}

		/// <summary>
		///     The server shoving an entity along a segment it did not walk: decides where the victim lands, then sends
		///     the sequence that says so (<see cref="BroadcastKnockback" />).
		/// </summary>
		/// <param name="distance">
		///     The push; null takes the victim's own (<see cref="Knockback.NpcDistance" /> or
		///     <see cref="Knockback.PlayerDistance" />), which is what every captured knockback measures.
		/// </param>
		/// <param name="attacker">The client of the player who landed it, for the "Successful Knockback" marker.</param>
		/// <returns>
		///     False when the geometry is degenerate (source and victim on the same spot), the victim resists the shove
		///     outright, it is dead or mid-execution, or it is a rooted creature.
		/// </returns>
		public async Task<bool> Knock(WorldEntity victim, Vector3 source, float? distance = null, INetworkClient? attacker = null)
		{
			// A corpse has nothing to stagger, and an execution victim is pinned to its killer's animation.
			if (victim.IsDead || victim.BeingExecuted)
				return false;

			// A rooted creature (the Flesheater) stays where it grew: the corpus has no move record of any kind for one,
			// a knockback slide included, so it is neither shoved nor put down and keeps fighting from its spot.
			if (victim.Rooted)
			{
				_logger.LogInformation("Knockback: {Victim} is rooted and not displaced.", victim.Name);
				return false;
			}

			// Read the victim's own resistance rather than assuming none - the stat exists (0x040D) and this is the
			// one place that consults it. It is normally absent, in which case ResistanceScale returns 1.
			var resistance = victim.BuffedStats.GetValueOrDefault(CharacterStatId.KnockbackResistance,
				(uint)victim.GearBonuses.GetValueOrDefault(CharacterStatId.KnockbackResistance));

			var push = distance ?? (victim.IsPlayer ? Knockback.PlayerDistance : Knockback.NpcDistance);
			var to = Knockback.Resolve(source, victim.Position, push, resistance);
			if (to == victim.Position)
			{
				_logger.LogInformation("Knockback: {Victim} not displaced (resistance {Resistance}, source {Source} vs position {Pos}).", victim.Name, resistance, source, victim.Position);
				return false;
			}

			// Ground-snap so the shove follows the terrain instead of leaving the victim at their old altitude - the
			// difference between being pushed down a slope and being pushed into the air above it. Degrades to the
			// unsnapped point when no terrain is loaded for the map, which is the documented no-terrain behaviour
			// rather than a silent failure. The standing height, not the bare ground, so a shove across a rock lands on
			// its top rather than inside it (TerrainService.StandingHeight).
			var ground = _sim.Terrain?.StandingHeight(victim.MapId, to.X, to.Z, victim.Position.Y, KnockbackGroundTolerance);
			if (ground is { } y)
				to = to with { Y = y };
			else if (_sim.Terrain is { Available: true })
				_logger.LogDebug("Knockback: no ground height at ({X:F1}, {Z:F1}) on map {Map}; leaving the destination unsnapped.", to.X, to.Z, victim.MapId);

			await BroadcastKnockback(victim, to);

			// Retail's buffs ride the same instant: "Knockback immunity" on a player victim, and "Successful Knockback"
			// on the attacker (15-17 barbarian frame 4020). An NPC victim has no client to buff.
			if (victim.Client != null)
				await _spellEffects.ApplySelfBuff(victim.Client, Knockback.ImmunitySpellId << 8);
			if (attacker != null)
				await _spellEffects.ApplySelfBuff(attacker, Knockback.SuccessfulKnockbackSpellId << 8);

			return true;
		}

		/// <summary>
		///     Retail's knockback, record for record (15-17 barbarian frames 4020/4025 for an NPC, the level 5-10
		///     bearshaman capture frame 6493 for a player):
		///     <code>
		///     StopIIR at the spot it stands         NPC only - ends whatever walk it was on
		///     MoveTaskIIR mode 0x05, from -> to    the slide, 1.0 s
		///     Bcc Transition: stagger              the animation it slides in
		///     ... RecoverSeconds later
		///     Bcc Transition: recovery             it gets back up
		///     ... PlayerPinSeconds after the slide
		///     SetPosIIR at the destination         player only - an NPC is never pinned
		///     </code>
		/// </summary>
		/// <remarks>
		///     <para>
		///         Every record goes to the victim's own client and to every player whose client holds its handle: a
		///         viewer who missed the slide would see it teleport. The model position is advanced at once, so interest,
		///         aggro and the next move agree with where the victim now is, and an NPC is held until it is back on its feet
		///         (<see cref="WorldEntity.KnockbackHoldSeconds" />, the body's <see cref="KnockbackActionSet.DownSeconds" />):
		///         it neither moves nor attacks while down, and any move of its own would cut the slide short.
		///     </para>
		///     <para>
		///         The SetPos is what made the slide a warp when it went out with it: the client snaps to a SetPos at once.
		///         Retail sends it to a player victim only, once the slide is long over.
		///     </para>
		///     <para>
		///         The caller is expected to have ground-snapped <paramref name="to" />. This does not clamp it: a
		///         knockback is allowed to put a player somewhere they could not have walked - off a ledge, which then
		///         costs them fall damage - and clamping here would quietly cancel that.
		///     </para>
		/// </remarks>
		private async Task BroadcastKnockback(WorldEntity victim, Vector3 to)
		{
			var from = victim.Position;
			var actions = victim.IsPlayer ? NpcBodies.HumanoidKnockback : NpcBodies.KnockbackActions(victim.Body);

			List<byte[]> records = [];
			if (!victim.IsPlayer)
			{
				// The stop replaces the walk in flight on the client; the model forgets it, and sends no stop of its own.
				victim.ResetMoveStream();
				records.Add(StopCodec.Build(victim.Handle, from, victim.Rotation));
			}

			records.Add(MoveTaskCodec.Build(new MoveTaskIIR(victim.Handle, from, MoveTaskNodes.ForcedMove(to, from))));
			records.Add(BehaviorControlCenterCodec.Build(KnockbackAnimations.Stagger(victim.Handle, actions.StaggerAction, NextCounter(victim), actions.StaggerLead,
				actions.StaggerActivation)));

			victim.Position = to;
			if (!victim.IsPlayer)
				victim.KnockbackHoldSeconds = actions.DownSeconds;

			await SendToWatchers(victim, records);
			_logger.LogInformation("Knockback: {Victim} shoved {Distance:F2} units from {From} to {To}.", victim.Name, Vector3.Distance(from, to), from, to);

			Task.RunAfter(TimeSpan.FromSeconds(Knockback.RecoverSeconds), () => _sim.RunInZoneOf(victim, async () =>
			{
				if (victim.IsDead)
					return; // the blow that knocked it also killed it: the death animation owns the body now

				var recover = KnockbackAnimations.Recover(victim.Handle, actions.RecoverAction, NextCounter(victim), actions.RecoverActivation);
				await SendToWatchers(victim, [BehaviorControlCenterCodec.Build(recover)]);
			}), _logger);

			if (victim.IsPlayer)
			{
				Task.RunAfter(TimeSpan.FromSeconds(Knockback.PlayerPinSeconds), () => _sim.RunInZoneOf(victim, () =>
					SendToWatchers(victim, [SetPosCodec.Build(victim.Handle, to, default, 0x01)])), _logger);
			}
		}

		/// <summary>
		///     The victim's next command counter (args field 3): a player's session numbering, an NPC's swing counter -
		///     retail's stagger and recovery take the two numbers after the NPC's last swing (frame 4020: abort 21, stagger
		///     22, recovery 23).
		/// </summary>
		private static uint NextCounter(WorldEntity victim)
		{
			return victim.Client is { } client
				? client.Session.Commands.Next()
				: ++victim.AttackSwingCounter;
		}

		/// <summary>The victim's own client, then every player whose client already holds the victim's handle.</summary>
		private async Task SendToWatchers(WorldEntity victim, IReadOnlyList<byte[]> records)
		{
			if (victim.Client is { IsStopped: false } own)
			{
				foreach (var record in records)
					await WorldIir.Send(own, record);
			}

			var zone = _sim.World.ZoneForEntity(victim);
			if (zone == null)
				return;

			foreach (var viewer in zone.Entities)
			{
				if (!viewer.IsPlayer || viewer.Handle == victim.Handle || viewer.Client == null)
					continue;
				if (!viewer.Knowledge.Known.Contains(victim.Handle))
					continue;

				foreach (var record in records)
					await WorldIir.Send(viewer.Client, record);
			}
		}
	}
}
