using System.Threading.Tasks;
using Faolan.Core.Network;
using Faolan.GameServer.World;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.Combat
{
	/// <summary>
	///     Delivers a completed melee combo: the damage its finisher's swing carries, the stamina it costs, the spell its
	///     finisher lands, and the shove if the combo is a knockback.
	/// </summary>
	/// <remarks>
	///     Deliberately not on <see cref="ComboService" />, because the two sit on different layers and the
	///     construction graph must stay acyclic. <see cref="ComboService" /> is a catalog - the 744-row combo table,
	///     the scaling curve, per-swing step tracking - that <see cref="WorldBroadcaster" /> reads at spawn time to
	///     give an NPC its combo ids, so it is built below the broadcaster on nothing but the database. Delivery needs
	///     the buff engine, which needs the broadcaster, which needs the catalog, so folding delivery into the catalog
	///     would close that loop. <see cref="ComboService" /> answers "what combo is this and what does it cost";
	///     this answers "what happens when it lands".
	/// </remarks>
	public sealed class ComboFinisher
	{
		private readonly BuffService _buffs;
		private readonly CombatService _combat;

		// The combo catalog below this layer - consulted for the stamina price of the swing that just completed.
		private readonly ComboService _combos;
		private readonly KnockbackService _knockback;
		private readonly ILogger _logger;
		private readonly WorldSimulation _sim;

		// A feat or buff aimed at the finisher's spell moves its numbers, exactly as on a manual cast.
		private readonly SpellModifierService _spellModifiers;

		// The procs the player's feats hang off this combo, fired when it lands.
		private readonly ProcService _procs;

		public ComboFinisher(WorldSimulation sim, KnockbackService knockback, CombatService combat, BuffService buffs, ComboService combos,
			SpellModifierService spellModifiers, ProcService procs, ILogger logger)
		{
			_sim = sim;
			_knockback = knockback;
			_combat = combat;
			_buffs = buffs;
			_combos = combos;
			_spellModifiers = spellModifiers;
			_procs = procs;
			_logger = logger;
		}

		/// <summary>
		///     Rolls the damage a finisher's swing carries: the combo spell's direct hit, with the player's whole-combo
		///     feat bonus and the spell-scoped modifiers, crit included.
		/// </summary>
		/// <remarks>
		///     <para>
		///         Every step of a combo is an ordinary damaging swing - both steps of the captured
		///         <c>Slave_1_AOE_2hb_Sweep_2</c> carry an 81-byte hit-result block. What the finisher adds is the
		///         combo's payload, and that payload is a spell: <c>Combo.GameActionId</c> resolves into the
		///         <c>Spells</c> catalog for 726 of the 744 shipped combos, under the combo's own display name
		///         (<c>Assassin_20b_..._Grim_Corruption_II</c> -> 149094 "Grim Corruption II"). The finisher's damage is
		///         the swing plus that spell's hit, and its DoT and debuff are the spell's (<see cref="Deliver" />).
		///     </para>
		///     <para>
		///         Retail states the finisher as one hit: the finisher swing's ack result and its DamageResult carry the
		///         whole damage, and a direct-damage finisher sends no StatDamage of its own (Cunning Strike I, 1-10
		///         barbarian fr18574-18585: ack, stamina, one DamageResult of 40.43 against an 8.23 plain swing). A DoT
		///         finisher's StatDamage lines are its ticks, which start a second after its MagicBuff (Vicious Strike I,
		///         10-13 barbarian fr4079-4114). So this number is not landed here: it rides the finisher's swing
		///         (<see cref="CombatService.SendNormalAttackResponse" />), meets the defender's rose on the arc that
		///         swing struck with it, and decides a fatality with it.
		///     </para>
		///     <para>
		///         Measured against retail (<c>--report combo-rose</c>, one-shield hits): a finisher lands x1.7-x7.3 a
		///         plain swing, median x3.2 over 26 combos, and the spread is per-combo (Cunning Strike I x2.2, VI
		///         x7.3), which is what a per-combo spell produces and a uniform step multiplier could not. No finisher
		///         spell states a direct hit in the catalog, so the spell's part is
		///         <see cref="CombatResolver.ResolveSpellDamage" />'s level placeholder, x4.0 at the median.
		///     </para>
		/// </remarks>
		public async Task<int> RollDamage(INetworkClient client, ComboSwing swing)
		{
			// The whole-combo damage the player's feats grant (GameAction 53209 `UpgradeCombo` - "improves the damage
			// inflicted by the Blood for Aid combos"). It lands here rather than on a step's swing because this is
			// where this model puts a combo's damage: in the finisher's spell. The per-attack bonuses of kind 53250
			// are the other half and ride the swings themselves, in SendNormalAttackResponse.
			var comboDamageBonus = _sim.PlayerWorldEntity(client)?.ComboBonus(swing.Combo.Id).SpellDamagePercentHundredths ?? 0;
			// The finisher is an ordinary cast as far as the spell-scoped modifiers go - a feat or buff aimed at this
			// spell moves its crit numbers here exactly as it does on a manual cast.
			var finisherModifiers = await _spellModifiers.For(client.Session.Character.Id, _sim.PlayerWorldEntity(client), swing.SpellId);
			return await _combat.RollOffensiveSpellDamage(client, swing.SpellId, comboDamageBonus, finisherModifiers);
		}

		/// <summary>
		///     Spends a completed combo's stamina, by the client's own formula. The client gates starting a combo on being
		///     able to afford it, so spending it here keeps the two ends agreeing rather than letting a player chain
		///     combos for free.
		/// </summary>
		public async Task SpendStamina(INetworkClient client, ComboSwing swing)
		{
			await _combat.SpendComboStamina(client, await _combos.StaminaCost(
				client.Session.Character.Class, client.Session.Character.Level, _sim.GetOrAddPlayerVitals(client).MaxStamina, swing));
		}

		/// <summary>
		///     Delivers a completed combo once its finisher's hit has landed: the combo spell's
		///     lasting half (DoT, debuff), the procs and the knockback. The spell's damage has already landed in the
		///     swing (<see cref="RollDamage" />).
		/// </summary>
		public async Task Deliver(INetworkClient client, ComboSwing swing, uint targetHandle)
		{
			var casterHandle = client.Session.Character.Id;
			var spellId = swing.SpellId;

			// No target: the finisher still played, but there is nothing to land it on (retail's air swing).
			if (targetHandle == 0 || targetHandle == casterHandle)
				return;

			// A finisher that opened a fatality has already decided the victim's fate: the execution plays both
			// bodies out from the attach MoveTask, and retail sends that victim nothing more until its death pose
			// (1-10 barbarian, every captured execution). A knockback MoveTask here replaces the victim's attach task,
			// so it never plays its half and stands out of line with the executioner.
			if (_sim.PlayerWorldEntity(client) is { } executioner
				&& _sim.World.ZoneForEntity(executioner).TryGet(targetHandle, out var executed) && executed.BeingExecuted)
				return;

			// The spell's lasting half - its DoT and debuff, which tick on their own (Vicious Strike's StatDamage lines).
			// ApplySpell takes the wire buff id ((base << 8) | rank); the catalog carries the bare base, same as the
			// cast path.
			await _buffs.ApplySpell(client, targetHandle, casterHandle, spellId << 8);

			// The procs the player's feats hang off this combo - "Touch of Death: empowers their next combo with
			// additional unholy damage" - fire on the landing, the hit and the damage being one event here.
			await _procs.OnComboLanded(client, swing, targetHandle);

			// And what the combo's own name says it does: `Guardian_20b_knockback_Shield_Sweep_II` is a knockback, as
			// are 30 player combos across six classes - `Shield Sweep`, `Clobber`, `Ferocious Smack`, `Batter Aside`,
			// `Stagger`, `Volley Backwards`. The name is the only place that is stated, since every one of those
			// combos resolves to a spell with a zero duration and no stat effects.
			await ApplyKnockback(client, swing, targetHandle);
		}

		/// <summary>
		///     Shoves the victim away from the caster when the landing combo is a knockback (see
		///     <see cref="ComboEffect" />).
		/// </summary>
		/// <remarks>
		///     Silent for a combo that is not one, for a victim outside the caster's zone, and for a shove the victim
		///     resists outright - all three are ordinary no-ops rather than conditions worth logging per swing.
		/// </remarks>
		private async Task ApplyKnockback(INetworkClient client, ComboSwing swing, uint targetHandle)
		{
			if (!ComboEffect.IsKnockback(swing.Combo.Name))
				return;

			if (_sim.PlayerWorldEntity(client) is not { } caster)
				return;

			if (_sim.World.ZoneForEntity(caster) is not { } zone || !zone.TryGet(targetHandle, out var victim))
				return;

			if (await _knockback.Knock(victim, caster.Position, attacker: client))
				_logger.LogInformation("Combo '{Combo}' knocked {Victim} back.", swing.Combo.Name, victim.Name);
		}
	}
}
