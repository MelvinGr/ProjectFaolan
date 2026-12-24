using Faolan.GameServer.Progression;
using System;
using System.Threading;
using System.Threading.Tasks;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Enums;
using Faolan.Core.Network;
using Faolan.GameServer.World;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.Combat
{
	/// <summary>
	///     The fatality burst a killing blow produces.
	/// </summary>
	/// <remarks>
	///     <para>
	///         The corpus carries the server side of a fatality on a caster's kill in seven captures, and that is what
	///         this reproduces:
	///     </para>
	///     <code>
	///     s2c BccIIR seq=0x000A action=4          the killing cast completing
	///     s2c ApplySpell 5070797 "Fatality"       self, 0.1s
	///     s2c ApplySpell  791221 "Fatality"       self, 10s
	///     s2c StatDamage
	///     s2c ApplySpell 3666099 "Frozen Hatred"  self, 6s - only when that buff is up
	///     </code>
	///     <para>
	///         The mage-necromancer beach-to-city capture, frame 1267, is the worked example: 36 bursts carry both
	///         Fatality ids and 21 carry the Frozen Hatred proc. Both Fatality ids are applied together and always to
	///         the killer, never to the corpse.
	///     </para>
	///     <para>
	///         The two Fatality ids are what a fatality is, so they are constants here. What rides a fatality is not:
	///         a proc such as Frozen Hatred is a <c>SpellEffect</c> row with an OnFatality trigger, so the next buff
	///         that procs on a fatality is an imported row rather than an edit to this file.
	///     </para>
	///     <para>
	///         The roll is the rate retail shows for the kind of killing blow: <see cref="MeleeChancePercent" /> on a
	///         killing combo finisher, <see cref="SpellChancePercent" /> on a killing spell. Nothing else rolls. Both
	///         are measured, not stated by the client, so re-run <c>--report fatality-rate</c> and retune them as the
	///         capture corpus grows.
	///     </para>
	///     <para>
	///         A melee fatality starts earlier, at the killing combo finisher's ack, because that is where the client
	///         learns which execution to play. In all 41 melee fatalities of the three local barbarian captures retail
	///         sends, in the finisher's ack frame, the killer's <see cref="ExecutionBuff" />, a LookAtIIR clearing the
	///         killer's selection and the ack naming the finisher (<c>BehaviorAcks.FatalityMark</c>). The victim's
	///         damage, death and this burst follow once the execution has played (<see cref="MeleeKillDelay" />).
	///         <see cref="ChooseMelee" /> is that first half's decision; <see cref="EmitBurst" /> is the second.
	///     </para>
	/// </remarks>
	public sealed class FatalityService
	{
		// The two self-buffs every captured fatality applies, in wire order.
		public const uint FatalityBuffA = 5070797; // 0.1s - the instantaneous "a fatality happened" marker
		public const uint FatalityBuffB = 791221; // 10s

		/// <summary>
		///     The killer's self-buff that opens a melee fatality, sent with the finisher's ack and ended by the client
		///     about 1.5 s later. 41 of 41 captured melee fatalities carry it; no caster fatality does.
		/// </summary>
		public const uint ExecutionBuff = 3385319;

		/// <summary>
		///     How long the execution plays before its killing blow lands: retail's gap from the finisher's ack to the
		///     victim's death and the burst is 0.5-4.3 s over the 41 captured melee fatalities, median 0.9 s (25 of
		///     them within 0.5-0.9 s). The animation's real length is the client's; this is the measured typical one.
		/// </summary>
		public static readonly TimeSpan MeleeKillDelay = TimeSpan.FromMilliseconds(900);

		private readonly ILogger _logger;
		private readonly ISpellEffectOutbound _outbound;
		private readonly SpellEffectService _spellEffects;
		private readonly Lazy<Task<FatalityGroups>>? _groups;

		/// <param name="catalog">
		///     Where the fatality groups are read from, once, on the first killing finisher. Null leaves melee
		///     executions off (<see cref="ChooseMelee" /> always answers null), which the burst-only tests rely on.
		/// </param>
		// The day's fatality counter. Null where a host does not supply it: then a fatality moves no counter.
		private readonly DailyChallengeService? _dailies;

		public FatalityService(ILogger logger, ISpellEffectOutbound outbound, SpellEffectService spellEffects, ICatalogRepository? catalog = null,
			DailyChallengeService? dailies = null)
		{
			_dailies = dailies;
			_logger = logger;
			_outbound = outbound;
			_spellEffects = spellEffects;
			if (catalog != null)
				_groups = new Lazy<Task<FatalityGroups>>(async () => new FatalityGroups(await catalog.GetFatalityGroups()), LazyThreadSafetyMode.ExecutionAndPublication);
		}

		/// <summary>
		///     The chance a killing combo finisher is a fatality: 213 of 1,444 finisher kills in the retail corpus (14.8%,
		///     95% CI 13.0-16.7%; <c>--report fatality-rate</c>).
		/// </summary>
		/// <remarks>
		///     <para>
		///         The rate is flat. Killer levels 1-4, 5-9, 10-19 and 20-29 run 14.3%, 14.0%, 14.6% and 14.1%, and a
		///         victim at, 1-3, 4-6 or 7+ levels below the killer runs 14.3%, 16.1%, 11.9% and 19.8%. Level 80 runs
		///         26/137 (19%), which is not distinguishable from 15% at that sample. The corpus has no kills between
		///         levels 30 and 79.
		///     </para>
		///     <para>
		///         The client's fatality groups (RDB 1010219) carry a <c>fatalitychance</c> per entry, tiered by
		///         <c>minlevel</c> (1 -> 5%, 5 -> 10%, 30 -> 15%, 40/60 -> 20%, 80 -> 30%). That is not the roll: levels
		///         1-29 fire at 15% straight through the 5% and 10% tiers, and level 80 rejects 30%.
		///     </para>
		///     <para>
		///         Only a finisher rolls. Retail's 371 kills by a plain swing, an earlier combo step or an unarmed swing
		///         carry no fatality, and every one of the 213 executions is named in a finisher's ack.
		///     </para>
		/// </remarks>
		public const int MeleeChancePercent = 15;

		/// <summary>
		///     The chance a killing spell (the player's own cast, area effect or damage-over-time tick) is a fatality: 127
		///     of 476 spell kills in the retail corpus (26.7%, 95% CI 22.9-30.8%; <c>--report fatality-rate</c>).
		/// </summary>
		/// <remarks>
		///     The rate is flat over the level gap (22.1%, 29.9%, 25% and 23.8% for a victim at, 1-3, 4-6 and 7+ levels
		///     below) and over killer level (27.6% at 1-29, 22.4% at 80). It does vary by caster: the Priest of Mitra's
		///     3145430 runs 9/63 (14%) against about 30% for the necromancer's and demonologist's main nukes. That is too
		///     few kills to model per class. A pet's kill is not a spell kill: retail's 1,908 kills by someone else's blow,
		///     mostly pets, carry 7 fatalities.
		/// </remarks>
		public const int SpellChancePercent = 27;

		/// <summary>
		///     A spell killed an NPC: rolls <see cref="SpellChancePercent" /> and, when it hits, emits the burst on the
		///     killer (both Fatality buffs) plus whatever the killer's own live buffs arm on a fatality.
		/// </summary>
		/// <param name="killerEntity">
		///     Carries those buffs - the proc reads the killer's state, never the corpse's.
		/// </param>
		public async Task OnKill(INetworkClient killer, WorldEntity? killerEntity, WorldEntity victim)
		{
			if (Random.Shared.Next(100) >= SpellChancePercent)
				return;

			await EmitBurst(killer, killerEntity, victim);
		}

		/// <summary>
		///     Whether a killing combo finisher is a fatality, and which execution it plays: <see cref="MeleeChancePercent" />,
		///     then a finisher the wielded weapons and the level qualify for (<see cref="FatalityGroups.Choose" />). Null
		///     for an ordinary kill, and always for a wielder no group covers.
		/// </summary>
		public async Task<FatalityGroups.Pick?> ChooseMelee(uint level, Sex sex, uint? mainHandCategory, uint? offHandCategory, Random random)
		{
			if (_groups == null || random.Next(100) >= MeleeChancePercent)
				return null;

			return (await _groups.Value).Choose(mainHandCategory, offHandCategory, level, sex, random);
		}

		/// <summary>
		///     Opens a melee fatality on the killer: the <see cref="ExecutionBuff" /> that rides the finisher's ack.
		/// </summary>
		public Task AnnounceExecution(INetworkClient killer)
		{
			return _outbound.ApplySelfBuff(killer, ExecutionBuff << 8, walkChain: false);
		}

		/// <summary>
		///     The burst itself, unrolled - for a kill already known to be a fatality (a melee execution landing), and
		///     the tail of <see cref="OnKill" />.
		/// </summary>
		public async Task EmitBurst(INetworkClient killer, WorldEntity? killerEntity, WorldEntity victim)
		{
			var level = killer.Session.Character.Level;

			// `walkChain: false`, because a Fatality row's 53051 elements are a candidate registry rather than "when
			// this lands, also run X". 791221's five edges are `Frozen Hatred`, `Companion Spirit`, `Furious
			// Inspiration`, `XX Daily Fatality Counter` and a second `Fatality` row: three different classes' fatality
			// procs, a dev counter and a sibling carrier. They are what can hang off a fatality, and the killer's own
			// state decides which one does - which is what `ForFatality` below resolves.
			//
			// The capture settles it: over its 36 fatality bursts all 36 carry the two Fatality ids and only 21 carry
			// the Frozen Hatred proc. Applied wholesale, the other four edges would be in all 36; they are in none.
			await _outbound.ApplySelfBuff(killer, FatalityBuffA << 8, walkChain: false);
			await _outbound.ApplySelfBuff(killer, FatalityBuffB << 8, walkChain: false);

			// Retail ticks the day's fatality counter right behind the pair: every one of the 556 captured ticks has them.
			if (_dailies != null)
				await _dailies.RecordFatality(killer, killer.Session.Character.Id, DateTimeOffset.UtcNow);

			// Whatever the killer is carrying that procs on a fatality rides the same burst in the capture (frame 1267:
			// both Fatality ids then Frozen Hatred's 3666099, in one frame).
			var procs = killerEntity != null
				? await _spellEffects.ForFatality(killerEntity)
				: [];
			await _spellEffects.RunAll(killer, procs);

			_logger.LogInformation("Fatality on {Victim} by '{Killer}' (level {Level}){Procs}.", victim.Name, killer.Session.Character?.Name, level, procs.Count > 0
				? $", {procs.Count} triggered effect(s)"
				: "");
		}
	}
}
