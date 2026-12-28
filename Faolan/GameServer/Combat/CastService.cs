using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Constants;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Helpers;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Constants;
using Faolan.Core.Network.Protocol;
using Faolan.Core.Protobuf;
using Faolan.Core.Rdb;
using Faolan.GameServer.Wire;
using Faolan.GameServer.World;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.Combat
{
	/// <summary>
	///     The cast pipeline: one client <c>CastSpell</c> behaviour, from begin to effect. Acks the begin so the client
	///     renders its cast bar, holds the cast time, then resolves - server-side effects, ground AoE, the buff or
	///     debuff that lands, mana, the spell's instant areas and the offensive-cast damage - or aborts cleanly when
	///     the cast is interrupted.
	/// </summary>
	/// <remarks>
	///     A cast acks immediately and resolves later (after <c>castMs</c>), and everything between those two moments
	///     can be invalidated by a move or a cancel. The invalidation token (<c>Session.ActiveCastToken</c>) ties them
	///     together: captured at begin, re-checked at resolve.
	/// </remarks>
	public sealed class CastService
	{
		// The BCC behaviourType that means the client is cancelling a cast rather than beginning one. State values are
		// capture-derived (actions-described-in-chat: begin=3 x2, cancel=2 x1; every cast in the
		// ice-strike/casilda/casting captures is begin=3).
		private const ushort CastStateCancel = 2;

		private readonly BuffService _buffs;

		// The begin BCC is relayed to viewers by the listener, but the complete (and the interrupt abort) are
		// server-timed and sent from here - without relaying them too, an observer's client holds the cast pose for
		// ever.
		private readonly World.WorldBroadcaster _broadcaster;
		private readonly CombatService _combat;
		private readonly ICatalogRepository _database;
		private readonly PassiveSpells _passives;
		private readonly ILogger _logger;
		private readonly WorldSimulation _sim;

		// A ground AoE's tick applies through the same path the world tick uses for an aura area.
		private readonly BuffTickService _buffTicks;

		// The spell's instant self-centred areas, and the chain edges the buff engine walks.
		private readonly SpellAreaCatalog _spellAreas;

		// A cast whose effect is something the server does (a pet summon, an armed proc).
		private readonly SpellEffectService _spellEffects;

		// The per-cast overrides a caster's trained feats and live buffs put on this spell.
		private readonly SpellModifierService _spellModifiers;

		// The procs the caster's feats hang off this spell's line, fired when the cast completes.
		private readonly ProcService _procs;

		// A race dance's cast ends in the dance stance rather than a buff.
		private readonly StanceService _stances;

		// The pet-point cap, checked at a summon's begin.
		private readonly PetService _pets;

		public CastService(ICatalogRepository database, PassiveSpells passives, WorldSimulation sim, BuffTickService buffTicks, CombatService combat, BuffService buffs,
			SpellEffectService spellEffects, SpellModifierService spellModifiers, SpellAreaCatalog spellAreas, ProcService procs, PetService pets, StanceService stances, ILogger logger,
			WorldBroadcaster broadcaster)
		{
			_stances = stances;
			_procs = procs;
			_pets = pets;
			_database = database;
			_passives = passives;
			_sim = sim;
			_buffTicks = buffTicks;
			_combat = combat;
			_buffs = buffs;
			_spellEffects = spellEffects;
			_spellModifiers = spellModifiers;
			_spellAreas = spellAreas;
			_logger = logger;
			_broadcaster = broadcaster;
		}

		/// <summary>
		///     Handles one client cast record: a begin, or the cancel of one in flight.
		/// </summary>
		/// <returns>
		///     True when the cast relayed its own begin to viewers, so the caller must not relay the request again; false
		///     for a cancel, which the caller relays as before.
		/// </returns>
		public async Task<bool> HandleCast(INetworkClient client, byte[] rawPayload, CommandMessage args, ushort behaviorType, uint target, byte[] actionTrailer)
		{
			// The BCC behaviorType tells begin from cancel: 3 = begin, 2 = cancel. The client sends the cancel when the
			// cast is interrupted (moving mid-cast), so honor it by invalidating any in-flight resolve - bumping the
			// token makes the deferred Resolve below abort - and acking the cancel.
			if (behaviorType == CastStateCancel)
			{
				await Cancel(client, rawPayload, args);
				return false;
			}

			// The real spell id rides the action trailer (`target`, the uint32 read after the protobuf args), not the
			// args message. Decoded from the ice-strike capture (c2s 0x642CD3D6 cast): trailer = [u32 from=1][u32
			// spellId], with 0x125D9B / 0x42CA77 real learned-spell ids. Field 10 is a ProtoID32 {type, instance}
			// (CommandMessage.target) whose .Instance is the target entity; its .Type is only a fallback spell id.
			var spellId = target != 0
				? target
				: args.Target?.Type ?? args.BccActionId;
			var casterHandle = client.Session.Character.Id;
			var targetHandle = args.Target?.Instance ?? 0;

			// A ground-targeted AoE (Deathly Blizzard, say) is aimed at a reticle position carried in the trailer
			// instead of a locked entity: it has no spell target and the trailer's kind byte is 0. The scan reads the
			// reticle; a null Target confirms there is no locked entity.
			var isGroundCast = CastGroundTargetScan.TryReadPosition(actionTrailer, out var groundTarget) && args.Target == null;

			// There is no server-side recast gate, because retail does not have one. Measured over the dumps, filtering
			// c2s 0x642cd3d6 to begins (state word 3; state 2 is the cancel): the corpus holds 2,131 begins, 9 of them
			// sent while the spell was still on its recast, and retail's reply to six of the nine is `(4, 10)` -
			// begin-echo then complete, byte-identical to an ordinary cast. Dread Archmage: Blood Arcanist (22 s
			// recast) completed at 5.29 s, Deathless Acolyte: Magus (22 s) at 4.75 s, Ancient Soul (60 s) at 9.59 s.
			//
			// The recast is therefore a client concern: the client reads it from its own RDB and blocks its own button,
			// and on the rare occasion it sends anyway, the server obliges. Refusing in silence also breaks the client
			// outright - with no echo-ack the cast bar sticks at 100%, the client stays in the channel state, and every
			// later cast is dropped.
			//
			// The recast is still armed below, because the timer itself is real and drives the client-side countdown
			// signal; it simply does not gate anything here. The spell's base recast is `Spell.RecastCentiseconds`, off
			// the record's SetSpellRecastTime / SetSpellLineRecastTime element (docs/re/spell-recast-source.md).
			var spell = await _database.GetSpell(spellId);
			// The group the client itself arms: a line-scoped recast covers every rank at once, which is what
			// SetSpellLineRecastTime means and why all five Chill ranks share one 4 s timer. 0 = the spell has no
			// recast, so nothing is tracked for it.
			var recastGroup = spell is { RecastCentiseconds: > 0 }
				? spell.GuiStackingLine != 0
					? spell.GuiStackingLine
					: spell.Id
				: 0;
			if (recastGroup != 0 && client.Session.SpellReadyAt.TryGetValue(recastGroup, out var readyAt) && Environment.TickCount64 < readyAt)
			{
				// Logged, not refused - see above. It is also how a working client-side countdown can be told from a
				// stalled one.
				_logger.LogInformation("CastSpell spell=0x{Spell:X} ({Name}) arrived {Remaining} ms into its {Recast} cs recast - retail casts it, so we do too.",
					spellId, spell!.Name, readyAt - Environment.TickCount64, spell.RecastCentiseconds);
			}

			// This cast's invalidation token: a later cancel (or a new cast) bumps ActiveCastToken so the
			// deferred Resolve below aborts if the cast was interrupted before its cast time elapsed.
			var castToken = ++client.Session.ActiveCastToken;

			// When this cast started. The recast is measured from here, not from when the spell goes off - see the
			// arming site in Resolve() below.
			var castBeganAt = Environment.TickCount64;

			_logger.LogInformation($"CastSpell spell=0x{spellId:X} target=0x{targetHandle:X}{(isGroundCast ? $" ground={groundTarget}" : "")} {args}");

			// Cast-begin ack: retail answers the cast behavior with a BCC echo right away, which is what makes the
			// client enter the channel state and render the cast bar; without it the client never channels and the cast
			// looks instant. Every cast packet is acked (begin and channel ticks); the effect itself resolves once,
			// below, after the cast time.
			await CombatService.SendBehaviorEchoAck(client, rawPayload);

			// A summon past the pet-point cap is aborted right behind its begin echo, which is retail's answer to a
			// cast that does not happen (a begin and its abort in the same tenth of a second). The client refuses an
			// over-cap summon itself and seldom sends one; this holds the cap for one that does. See PetPointBudget.
			// Viewers are sent neither record: the abort goes to the caster alone, and a begin without it stays open on them.
			if (spell is { SummonPointCost: > 0 } summon && !await _pets.HasPetPointsFor(client, summon.SummonPointCost.Value))
			{
				await CombatService.SendCastInterruptAbort(client, BehaviorControlCenterCodec.Parse(rawPayload.AsSpan(sizeof(uint))).Args, rawPayload, args.CommandqueueClientId);
				return true;
			}

			// Viewers get the begin now, before anything the cast resolves: an instant cast completes (and a race dance
			// enters its stance) inside this call, and a begin relayed after its own complete leaves the viewer's client
			// with a cast on the caster that nothing closes, so the next record for that actor - the dance's exit
			// Transition - never plays. Retail's viewer gets begin then complete (xxx_rogue-assassin_login_level80_20260811-1657_o
			// f989434).
			if (BehaviorAcks.Relay(casterHandle, rawPayload, CombatService.CommandNumber(client, rawPayload)) is { } beginRelay)
				await _broadcaster.BroadcastBehaviorToViewers(client, BehaviorControlCenterCodec.Build(beginRelay));

			// Shield of the Risen breaks the moment an aggressive cast is committed (cast begin), not when the cast time
			// elapses - a ground AoE (Deathly Blizzard) or an offensive cast at another entity. A self-buff or
			// self-target cast never breaks it. Done here at begin so the protection drops as the player starts to
			// attack, matching retail; the effect itself still resolves after castMs below.
			if (isGroundCast || (targetHandle != 0 && targetHandle != casterHandle))
				await _buffs.BreakShieldOnAggression(client);

			// Honor the spell's cast time: retail resolves the effect only after the cast time elapses (ice-strike
			// capture: cast at frame 377, ApplySpell impact around frame 441). CastTime 0 - an instant spell, or an
			// un-populated row - resolves immediately. Movement mid-cast interrupts it (the cancel branch above, or the
			// move handler's token bump) and the abort BCC drops the client bar.
			//
			// A trained feat or a live buff can shorten the cast. The client states these as
			// `SpellStatModifier`/`SpellLineStatModifier` records on both sources, and `SpellModifierService` folds
			// them. The absolute delta on `Casting Time (Seconds)` is in the property-run field's own centiseconds -
			// the client divides that field by 100 and `CastTime` is built from it by x10.
			var castModifiers = await _spellModifiers.For(client.Session.Character.Id, _sim.PlayerWorldEntity(client), spellId);
			var castMs = castModifiers.Apply(spell?.CastTime ?? 0, CharacterStatId.CastingTimeSeconds);

			// The channel interval takes the same modifiers as the cast time: stat 447 beside stat 294. `Ring of Fire`
			// states both, -0.1..-0.5 s and -1..-5 s by trained rank.
			var channelIntervalMs = castModifiers.Apply((int)(spell?.ChannelingIntervalMs ?? 0), CharacterStatId.ChannelingInterval);
			var channelAreas = !isGroundCast && castMs > 0 && channelIntervalMs > 0
				? ChannelledAreas(await AreasThatHold(client, targetHandle, await _spellAreas.InstantAreas(spellId)))
				: Array.Empty<SpellAreaEffect>();

			if (castMs == 0)
			{
				await Resolve();
				return true;
			}

			// Hold the begin's args so the cast-cancel handler can build the state=0x0007 abort that stops the client's
			// cast bar; the rest of the abort comes from the cancel packet. Cleared on resolve or cancel.
			client.Session.PendingCastArgs = BehaviorControlCenterCodec.Parse(rawPayload.AsSpan(sizeof(uint))).Args;
			client.Session.PendingCastMode = args.CommandqueueClientId;

			// A channeled ground AoE (Deathly Blizzard) ticks damage during the channel, not as one hit at the end -
			// kick the tick loop now; it stops itself if the cast is interrupted, because the castToken it captured is
			// bumped. The complete-ack and mana still fire from Resolve at the channel's end.
			if (isGroundCast)
				WorkLoop.Spawn(() => _combat.ChannelGroundAoe(client, casterHandle, groundTarget, spellId, castMs, castToken), _logger, "Ground AoE channel");

			// A channelled self-centred area (Waves of Flame's cone, Thunderclap, Let Them Burn) ticks the same way: the
			// spell's own areas re-applied every channel interval for as long as the channel runs, rather than once when
			// it completes. Resolve then leaves those areas alone, and the single-target hit too unless the castable
			// states one of its own.
			if (channelAreas.Count > 0)
				WorkLoop.Spawn(() => ChannelAreas(client, casterHandle, spellId, channelAreas, castMs, channelIntervalMs, castToken), _logger, "Area channel");

			// Resolve the effect after the cast time, on the caster's zone loop. A caster who logged out during the cast
			// resolves nothing: no damage, XP or loot for a session that has gone.
			Task.RunAfter(castMs, () => _sim.RunInZoneOf(client, Resolve), _logger);

			return true;

			// Resolves the cast: play the ApplySpell (caster -> target, or self when no target), drain mana, and on an
			// offensive cast apply damage and push the target's vitals.
			async Task Resolve()
			{
				// Interrupted mid-cast (the player moved, or sent the cancel BCC): ActiveCastToken was bumped after
				// castToken was captured, so skip the effect entirely - no complete-ack, no damage. This is what makes
				// the move-interrupt stick.
				if (client.Session.ActiveCastToken != castToken)
					return;

				client.Session.PendingCastArgs = null!; // cast completed; no abort needed

				// An interrupted cast costs no cooldown, which is why the recast is armed here, in the branch that only
				// runs when the spell actually goes off - but it is measured from when the cast began, so a spell locks
				// out for max(castTime, recast) rather than castTime + recast.
				//
				// The client is the authority on that, since it reads the recast out of its own RDB: Smite (Rank 1) is
				// a 2.0 s cast with a 1.0 s recast, and the client re-requests it 2.43 s after the begin - valid from
				// the begin (ready at 2.0 s), 0.57 s early from the completion (ready at 3.0 s). Corroborated in
				// capture: `Ice Strike (Rank 6)` is a 2.0 s cast with recast 0 and a captured begin->begin gap of
				// 2.11 s, so retail's client re-casts the instant the channel ends. No capture repeats a spell that
				// has a recast (both repeat-cast spells in the corpus carry 0), so the begin-relative reading rests on
				// the client's behaviour rather than on a measured gap.
				// A race dance sends its lock later, between its two stance records, which is where retail puts it.
				var dance = DanceStances.ForSpell(spellId);
				if (recastGroup != 0)
				{
					client.Session.SpellReadyAt[recastGroup] = castBeganAt + spell!.RecastCentiseconds * 10;
					if (dance == null)
						await SendSpellCooldown(client, spell);
				}

				// Cast-complete: the cast bar closes on the form-0x0a cast behavior (retail's BEGIN2/completion BCC,
				// ice-strike idx481/534), not the form-4 begin, with phase=3 (cast-state complete). Without it the bar
				// fills and then hangs.
				await CombatService.SendBehaviorChannelCompleteAck(client, rawPayload);
				// Observers got the relayed cast begin; without the complete they hold the cast pose for ever. Retail's
				// cross-player channel is the same BCC replication, so the identical complete body goes to every viewer
				// who already sees the caster.
				await _broadcaster.BroadcastBehaviorToViewers(client, BehaviorControlCenterCodec.Build(BehaviorAcks.ChannelCompleteAck(rawPayload, client.Session.Character.Id, CombatService.CommandNumber(client, rawPayload))));

				// A race dance (`Dance: Cimmerian`, ...) is a mode, not an effect: the cast puts the caster in the dance
				// stance and that is all retail sends - no buff, no mana. Applied as a buff instead, the cast lands nothing
				// the client can show and the player never starts dancing.
				if (dance is { } danceStance)
				{
					await _stances.EnterDance(client, danceStance, () => recastGroup != 0
						? SendSpellCooldown(client, spell!)
						: Task.CompletedTask);
					return;
				}

				// A cast whose effect is something the server does - a pet summon (creature + PetIIR owner-assign +
				// follow) - resolves as that instead of applying a target effect. Decoded from the necro-pet capture
				// (docs/subsystems/summon-pet-decode.md): cast (CastSpell) -> after the channel -> FA015807 pet spawn +
				// PetIIR. The spell-to-effect mapping is a SpellEffect row, so a new summon is an imported row rather
				// than a branch here.
				var castEffects = await _spellEffects.ForCast(spellId);
				if (await _spellEffects.RunAll(client, castEffects))
				{
					_logger.LogInformation("CastSpell 0x{Spell:X} resolved {Count} server-side effect(s): {Kinds}.", spellId, castEffects.Count,
						string.Join(", ", castEffects.Select(e => e.Kind)));
					return;
				}

				// Ground-targeted AoE: damage attackable NPCs around the reticle instead of applying a single-target
				// debuff or a self-buff. The AoE visual is rendered client-side from the cast behavior itself - retail
				// sends no ApplySpell on an empty-ground cast, only the complete-ack, the DispatchLockTemplate unlocks
				// and the mana push - so there is no ApplySpell carrier here.
				if (isGroundCast)
				{
					await _combat.SpendCasterMana(client, spellId, castModifiers);
					// A channeled AoE (castMs > 0) already ticked its damage during the channel via ChannelGroundAoe,
					// kicked at begin; only an instant ground cast resolves its single blast here.
					if (castMs == 0)
						await _combat.ResolveGroundAoe(client, casterHandle, groundTarget, spellId);
					return;
				}

				if (targetHandle != 0 && await _combat.StrikeObject(client, casterHandle, targetHandle, spellId, castModifiers))
				{
					await _combat.SpendCasterMana(client, spellId, castModifiers);
					return;
				}

				// The argument order matters: applyTo is the spell's subject (the target, or the caster for a targetless
				// self-cast) and applyFrom is the caster. Reversed, a hostile cast lands on the caster's own buff bar
				// and, because applyTo != applyFrom, is never registered for expiry - a permanent 0s icon per cast.
				//
				// ApplySpell takes the wire buff id ((base<<8)|rank), but the cast trailer carries the bare base id (the
				// Spells key), so it is shifted to rank 0 here. Unshifted, the client resolves base=spellId>>8 and
				// rank=spellId's low byte, neither of which is a real spell, and silently renders no icon.
				await _buffs.ApplySpell(client, targetHandle == 0
					? casterHandle
					: targetHandle, casterHandle, spellId << 8);
				await _combat.SpendCasterMana(client, spellId, castModifiers);

				// The spell's instant areas - "apply spell X to up to N entities within R metres". Distinct from the
				// ground-AoE branch above, which is aimed at a reticle; these are self-centred, which is what the
				// client's "Hostile Self Centered Area Spell" targeting line means. `Life Leech` is the whole mechanic
				// in one row (220980 to 12 targets within 5 m), because the castable carries no damage of its own.
				//
				// Applied through the simulation rather than straight at CombatService: an area is the damage and the
				// effect itself landing on each victim, and the buff registry that second half writes to belongs to the
				// world model.
				var instantAreas = channelAreas.Count > 0 ? Array.Empty<SpellAreaEffect>() : await AreasThatHold(client, targetHandle, await _spellAreas.InstantAreas(spellId));
				foreach (var area in instantAreas)
				{
					var hit = await _buffTicks.ApplyAreaEffect(client, casterHandle, casterHandle, area);
					_logger.LogInformation("Cast {Spell} applied area effect {Effect} to {Hit} target(s) within {Radius}m.", spellId, area.EffectSpellId, hit, area.RadiusMetres);
				}

				// A channelled area spell did its damage over the channel. Waves of Flame's castable states no hit of its
				// own, and resolving one there landed a placeholder hit on the selected target as the channel ended; Grip
				// of Death (3047249) states three health hits beside its 5 m area, and those still land on its target.
				var offensive = targetHandle != 0 && targetHandle != casterHandle;
				if (offensive && (channelAreas.Count == 0 || await _combat.StatesOwnHit(spellId, client.Session.Character.Level)))
					await _combat.ResolveOffensiveCast(client, casterHandle, targetHandle, spellId, modifiers: castModifiers);

				// The procs the caster's feats hang off this spell's line - a Cast trigger on any cast ("after casting
				// the Wave of Life..."), a SpellDamage trigger only on one that landed on a hostile.
				await _procs.OnSpellCast(client, spellId, targetHandle, offensive);
			}
		}

		/// <summary>
		///     The areas a channelled cast ticks: the instant areas whose criteria hold (<see cref="AreasThatHold" />)
		///     that reach anyone at all.
		/// </summary>
		internal static IReadOnlyList<SpellAreaEffect> ChannelledAreas(IReadOnlyList<SpellAreaEffect> holding)
		{
			return holding.Where(a => a.RadiusMetres > 0).ToList();
		}

		/// <summary>
		///     The areas whose own criteria hold for this cast. A spell that states one effect twice states two
		///     alternatives: `Waves of Flame (Rank 4)` carries its cone at 5 m under <c>101 Ring of Fire</c> (not
		///     running) and at 8 m under <c>91 Ring of Fire</c> (running), so the 8 m cone needs the feat.
		/// </summary>
		/// <remarks>
		///     <para>
		///         A running-gate behind selector 18 reads the cast's target, and every other gate the caster.
		///         <c>Rebuke</c>'s second stage (4887864) is gated <c>18, 91 4882958, 91 4887864, Or</c>: retail lands it
		///         once the mob carries the first stage (Priest of Mitra create-to-level-5 capture: 4882958 onto the mob
		///         at fr7021, then fr7216 removes it and applies 4887864). A cast with no other target is its own target.
		///     </para>
		///     <para>
		///         For the caster, a spell is running when it is on their buff bar or is a passive they know
		///         (<see cref="PassiveSpells" />): <c>Ring of Fire</c> is a spell its feat teaches, never a buff, while a
		///         castable they know, such as <c>Storm Blood</c>, runs only while its buff is up (<c>Life of Set</c>'s
		///         3770009 area needs it not running).
		///     </para>
		/// </remarks>
		private async Task<IReadOnlyList<SpellAreaEffect>> AreasThatHold(INetworkClient client, uint targetHandle, IReadOnlyList<SpellAreaEffect> areas)
		{
			if (areas.Count == 0)
				return areas;

			var runs = new List<(SpellAreaEffect Area, IReadOnlyList<ItemTemplateStatModifiers.Criterion> Run)>(areas.Count);
			var gated = false;
			foreach (var area in areas)
			{
				var run = await _spellAreas.CriteriaFor(area);
				gated |= run.Count > 0;
				runs.Add((area, run));
			}

			if (!gated)
				return areas;

			var caster = _sim.PlayerWorldEntity(client);
			var running = caster?.ActiveBuffs.Keys.Select(id => id >> 8).ToHashSet() ?? [];
			running.UnionWith(await _passives.KnownBy(client.Session.Character.Id));
			var feats = caster?.TrainedFeats ?? new HashSet<uint>();

			var target = caster;
			if (caster != null && targetHandle != 0 && targetHandle != client.Session.Character.Id && _sim.World.ZoneForEntity(caster).TryGet(targetHandle, out var other))
				target = other;

			var targetRunning = target == caster ? running : target!.ActiveBuffs.Keys.Select(id => id >> 8).ToHashSet();

			return AreasThatHold(runs, running.Contains, targetRunning.Contains, feats.Contains,
				stat => caster != null && caster.BuffedStats.TryGetValue(stat, out var v) ? (int)v : null);
		}

		/// <summary>The criteria half of <see cref="AreasThatHold(INetworkClient, uint, IReadOnlyList{SpellAreaEffect})" />, without a world.</summary>
		internal static IReadOnlyList<SpellAreaEffect> AreasThatHold(IReadOnlyList<(SpellAreaEffect Area, IReadOnlyList<ItemTemplateStatModifiers.Criterion> Run)> runs,
			Func<uint, bool> casterRunning, Func<uint, bool> targetRunning, Func<uint, bool> hasFeat, Func<CharacterStatId, int?> stat)
		{
			return runs.Where(r => CriteriaEvaluator.Permits(r.Run, stat, stat, out _, casterRunning, hasFeat, targetRunning)).Select(r => r.Area).ToList();
		}

		/// <summary>
		///     Ticks a channelled cast's areas: every <paramref name="intervalMs" /> (the spell's RDB field 447
		///     <c>ChannelingInterval</c>, after the caster's modifiers) the areas are applied afresh, from wherever the
		///     caster stands and faces then, up to but not at the channel's end (<see cref="ChannelTicks" />).
		/// </summary>
		/// <remarks>
		///     Each tick is the area's effect spell landing whole - its own stated hit, not the channel's total split
		///     into parts, because the cone re-casts the effect every interval. Stops when the cast is interrupted
		///     (<c>ActiveCastToken</c> bumped) or the player disconnects, as <c>CombatService.ChannelGroundAoe</c> does.
		/// </remarks>
		private async Task ChannelAreas(INetworkClient client, uint casterHandle, uint spellId, IReadOnlyList<SpellAreaEffect> areas, int channelMs, int intervalMs,
			uint castToken)
		{
			var ticks = ChannelTicks(channelMs, intervalMs);
			for (var tick = 0; tick < ticks; tick++)
			{
				await Task.Delay(intervalMs);
				if (client.IsStopped || client.Session.ActiveCastToken != castToken)
					return;

				await _sim.RunInZoneOf(client, async () =>
				{
					foreach (var area in areas)
					{
						var hit = await _buffTicks.ApplyAreaEffect(client, casterHandle, casterHandle, area);
						_logger.LogDebug("Channel {Spell} tick {Tick}/{Ticks}: area effect {Effect} hit {Hit} target(s) within {Radius}m.", spellId, tick + 1, ticks,
							area.EffectSpellId, hit, area.RadiusMetres);
					}
				});
			}
		}

		/// <summary>
		///     How many times a channel ticks: once per interval strictly before its end, which belongs to the completion
		///     alone. `Waves of Flame (Rank 1)` is a 5 s channel at 1 s and retail ticks it four times, then completes at
		///     5 s (the two full channels in the beach-to-Tortage demonologist capture: fr9240 begin, ticks fr9249, 9255,
		///     9257, 9279, complete fr9283; fr9764 begin, ticks fr9771, 9779, 9789, 9806, complete fr9813). A Rank 4 that a
		///     fully trained `Ring of Fire` cuts to 5 s at 0.5 s ticks nine times, the most any captured Rank 4 channel
		///     shows.
		/// </summary>
		internal static int ChannelTicks(int channelMs, int intervalMs)
		{
			return channelMs <= 0 || intervalMs <= 0 ? 0 : (channelMs - 1) / intervalMs;
		}

		/// <summary>
		///     The client cancelled an in-flight cast (it moved, or the player pressed escape): invalidate the pending
		///     resolve and drop the client's cast bar.
		/// </summary>
		private async Task Cancel(INetworkClient client, byte[] rawPayload, CommandMessage args)
		{
			client.Session.ActiveCastToken++; // a pending Resolve() now sees a mismatched token and aborts
			var beginArgs = client.Session.PendingCastArgs;
			client.Session.PendingCastArgs = null!;

			// Retail answers the cancel with a state=0x0007 abort BCC, not an echo of the cancel - that is what drops
			// the cast bar, cancels the animation and pops the client's "Interrupted" text (cast-interupt idx1013). It
			// needs the stored begin args; fall back to the plain echo when they are missing.
			//
			// A cast the server opened (rest) is aborted differently - see ServerCastInterruptAbort. It is marked by
			// PendingCastMode 0, which no client cast can carry, because the mode is the client's command id.
			if (beginArgs != null && client.Session.PendingCastMode == 0)
			{
				await CombatService.SendServerCastInterruptAbort(client, beginArgs, rawPayload, args.CommandqueueClientId);
				// The watchers were shown the rest begin, so they must see it end, or the bar runs on over the player's
				// head and hides every later cast. Retail sends a bystander the same abort (5-10 group capture: the
				// groupmate's rest begin at frame 3985, its seq-0x0007 abort at 3990).
				await _broadcaster.BroadcastBehaviorToViewers(client,
					BehaviorControlCenterCodec.Build(BehaviorAcks.ServerCastInterruptAbort(beginArgs, rawPayload, client.Session.Character.Id, args.CommandqueueClientId)));
				// Rest is the server-opened cast, and standing up ends its heal: retail's last rest tick precedes the
				// cancel (1-10 barbarian capture fr55381 tick, fr55392 cancel, fr55396 abort, no tick after).
				if (_sim.PlayerWorldEntity(client) is { } rester)
					rester.RestingUntil = null;
			}
			else if (beginArgs != null)
			{
				// The abort repeats the begin's number. A begin that has fallen out of the remembered commands would
				// quietly get a fresh one, which closes nothing on the viewers' clients: log it rather than hide it.
				if (!client.Session.Commands.Remembers(client.Session.PendingCastMode))
					_logger.LogWarning("Cast abort: begin command {Command} is no longer remembered, so its abort relay takes a fresh number.",
						client.Session.PendingCastMode);

				await CombatService.SendCastInterruptAbort(client, beginArgs, rawPayload, client.Session.PendingCastMode);
				// Same reason as the complete relay: a cancelled cast must end the pose on the observers' clients too.
				await _broadcaster.BroadcastBehaviorToViewers(client,
					BehaviorControlCenterCodec.Build(BehaviorAcks.CastInterruptAbort(beginArgs, rawPayload, client.Session.Character.Id, client.Session.Commands.ForClientCommand(client.Session.PendingCastMode))));
			}
			else
				await CombatService.SendBehaviorEchoAck(client, rawPayload);

			_logger.LogInformation("CastSpell CANCEL (interrupted/moved) - abort ack sent, cast bar cleared.");
		}

		/// <summary>
		///     Greys the spell's action-bar button and starts its cooldown sweep.
		/// </summary>
		/// <remarks>
		///     <para>
		///         <c>DispatchLockTemplate</c> is how retail states a recast: there is no recast GameAction on the wire
		///         (0 across all 132 dumps), the cooldown is this message. The body is [u32 spellId][f32 seconds], and
		///         of the 741 captured bodies whose id resolves, 580 carry exactly the spell's own
		///         <c>RecastCentiseconds / 100</c> - the rest are partials, the time left on a refresh.
		///     </para>
		///     <para>
		///         One message per spell in the line, not one for the cast. A <c>Contract of Protection</c> cast emits
		///         five bodies in a row - every rank on line 12 - each carrying the same 20.0. That is the wire form of
		///         <c>SetSpellLineRecastTime</c>, and why all five ranks of a spell grey together. This therefore
		///         resolves the line's membership rather than sending the cast id alone; a spell with no line locks
		///         only itself, matching <c>recastGroup</c>.
		///     </para>
		///     <para>
		///         Whether to send one at all, and what value it carries, is <see cref="SpellCooldownPolicy" />'s
		///         decision, measured over all 687 captured casts.
		///     </para>
		/// </remarks>
		private async Task SendSpellCooldown(INetworkClient client, Spell spell)
		{
			if (!SpellCooldownPolicy.Locks(spell))
				return;

			var seconds = SpellCooldownPolicy.LockSeconds(spell);
			var locked = spell.GuiStackingLine != 0
				? await _database.SpellIdsOnLine(spell.GuiStackingLine)
				: new[] { spell.Id };

			foreach (var templateId in locked)
				await client.SendAsync(new Rpc(GameEndpoints.LoginWorld201CSenderEndpoint, client.Endpoint(RpcInterfaces.GameCharInterfaceType),
					GameCharInterfaceMethods.DispatchLockTemplate, s => s.WriteArray(LockTemplateCodec.Build(templateId, seconds))));

			_logger.LogDebug("Locked {Count} template(s) for {Seconds:F2}s after casting {Spell} ('{Name}').", locked.Length, seconds, spell.Id, spell.Name);
		}
	}
}
