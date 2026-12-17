using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Faolan.Core.Constants;
using Faolan.Core.Enums;
using Faolan.Core.Helpers;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Network.Constants;
using Faolan.Core.Network.Protocol;
using Faolan.GameServer.Wire;
using Faolan.GameServer.World;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.Combat
{
	/// <summary>
	///     The per-session energy pool: the yellow bar that sprint drains, spellweaving spends, and the Exhausted buff
	///     rides the bottom of. It owns the single persistent per-client loop and the three server-owned sprint
	///     booleans.
	/// </summary>
	/// <remarks>
	///     All of its state lives on <see cref="INetworkClientSession" /> (Energy, EnergyMax, EnergyLoopActive,
	///     IsSprinting, SprintInputRequested) rather than here, so this is a stateless collaborator over
	///     per-connection state. Held by the listener's sprint input handler and reached by
	///     <see cref="SpellweaveService" /> through <see cref="ISpellweaveOutbound" />.
	/// </remarks>
	public sealed class EnergyService
	{
		// The loop's step. Short, because the first push after a sprint starts from a full bar is what tells the client
		// the pool has left the max (EnergyPool), and retail sends it within ~20 ms of the grant.
		private const int EnergyTickMs = 100;

		/// <summary>The Dash button's <c>PerformSpecialAction</c> selector.</summary>
		public const uint DashAction = 0x4E6;

		/// <summary>The Dash ability, the template its <c>DispatchLockTemplate</c> greys.</summary>
		public const uint DashTemplateId = 4931272;

		private const uint MeleeDashSpellId = 4934961;
		private const uint CasterDashSpellId = 4934960;
		private const float DashLockSeconds = 30f;
		private const uint DashPercent = 33;

		// When each character may Dash again, as a TimeProvider timestamp.
		private readonly ConcurrentDictionary<uint, long> _dashReadyAt = new ConcurrentDictionary<uint, long>();

		private readonly BuffService _buffs;
		private readonly ILogger _logger;
		private readonly WorldSimulation _sim;

		public EnergyService(BuffService buffs, WorldSimulation sim, ILogger logger)
		{
			_buffs = buffs;
			_sim = sim;
			_logger = logger;
		}

		/// <summary>
		///     Initialises the energy pool and starts the single persistent energy loop. Idempotent, and called on
		///     both sprint and weave start, so energy is tracked and regenerates whichever happens first.
		/// </summary>
		public void EnsureEnergyLoop(INetworkClient client)
		{
			var session = client.Session;
			if (session.Character == null)
				return;

			if (session.EnergyMax == 0)
			{
				session.EnergyMax = SpellweaveCatalog.EnergyMaxForClass(session.Character.Class);
				session.Energy = session.EnergyMax;
			}

			// Started off the zone, which it posts each step back to; it logs its own exceptions.
			if (!session.EnergyLoopActive)
				WorkLoop.Spawn(() => RunEnergyMirror(client), _logger, "Energy mirror");
		}

		/// <summary>
		///     The single per-session energy loop: drains while sprinting, regenerates when idle, and steps aside while
		///     weaving, because the weave owns both the drain and the 0x200E stream.
		/// </summary>
		/// <remarks>
		///     <para>
		///         Persistent - it keeps ticking for the whole session so energy recovers after a weave or sprint - and
		///         exits only on disconnect. <c>EnergyLoopActive</c> guards against a second loop.
		///     </para>
		///     <para>
		///         The client sprints, drains and regenerates its own copy of the pool with no server traffic, and draws
		///         the sprint bar from that copy. What this loop sends is the <see cref="CharacterStatId.Energy" />
		///         push that keeps the copy in step (1000028, the value FUN_0112ad70 caches and drives the Exhausted
		///         state off), on the steps <see cref="EnergyPool" /> picks out, plus the regen-delay clear. Only the
		///         spellweave drain is server-driven, and it owns the 0x200E stream (see <see cref="SpellweaveService" />).
		///     </para>
		/// </remarks>
		private async Task RunEnergyMirror(INetworkClient client)
		{
			client.Session.EnergyLoopActive = true;
			try
			{
				var pool = new EnergyPool(client.Session.Energy);
				var exhausted = false;
				var clock = TimeProvider.System.GetTimestamp();

				using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(EnergyTickMs));
				while (await timer.WaitForNextTickAsync())
				{
					if (client.IsStopped)
						return; // disconnected

					// The pool is the player's live state, so each tick's step runs on their zone's loop; the loop itself
					// only keeps time, off any zone.
					await _sim.RunInZoneOf(client, async () =>
					{
						var session = client.Session;
						var now = TimeProvider.System.GetTimestamp();
						var seconds = TimeProvider.System.GetElapsedTime(clock, now).TotalSeconds;
						clock = now;

						if (session.IsSpellweaving)
							return; // the weave owns the energy this tick

						var step = pool.Step(seconds, session.IsSprinting, session.Energy, session.EnergyMax);
						session.Energy = step.Energy;

						if (step.ClearRegenDelay)
							await SendSprintFlag(client, GameCharInterfaceProjectMethods.DispatchSyncRegenDelayed, false);

						// The push goes first: retail's Energy 0 precedes the refusal and the Exhausted apply.
						if (step.Push)
							_logger.LogDebug("Energy push {Energy}/{Max} (sprinting {Sprinting}).", step.Energy, session.EnergyMax, session.IsSprinting);
						if (step.ClearRegenDelay)
							_logger.LogDebug("Energy regen delay over at {Energy}.", step.Energy);
						if (step.Push && session.Character != null)
							await GameWire.SendStatUpdate(client, EnergyStat(session.Energy), session.Character.Id);
						if (step.Mirror && session.Character != null)
							await WorldIir.Send(client, EnergyCodec.Build(session.Character.Id, session.Energy));

						// Exhausted rides the pool, not the weave: retail applies it the instant Energy reaches 0 and sends
						// the end twin on the first push that lifts it back above zero, sprint included
						// (SpellweaveCatalog.ExhaustedBuff carries the capture). The weave has its own copy of this because
						// it also owns a health DoT while empty; this is the plain-sprint half.
						if (session.Character is { } self)
						{
							if (session.Energy == 0 && !exhausted)
							{
								exhausted = true;
								_logger.LogInformation("Energy empty: Exhausted applied, sprint {Ended}.", session.IsSprinting ? "ended" : "already off");
								await _buffs.ApplyBuffById(client, self.Id, self.Id, SpellweaveCatalog.ExhaustedBuff);

								// An empty pool ends the sprint, and the client has to be told, or it keeps rendering a
								// sprint the server has stopped draining for. Both flags ride this same zero-crossing
								// rather than a threshold of their own: `canSprint` is the refusal the client checks
								// before it even asks (00 x151 in the corpus), `isSprinting` is the state.
								if (session.IsSprinting)
								{
									session.IsSprinting = false;
									await SendSprintFlag(client, GameCharInterfaceProjectMethods.DispatchSetIsSprinting, false);
								}

								await SendSprintFlag(client, GameCharInterfaceProjectMethods.DispatchSyncCanSprint, false);
							}
							else if (session.Energy > 0 && exhausted && step.Push)
							{
								exhausted = false;
								await _buffs.SendBuffRemoval(client, self.Id, self.Id, SpellweaveCatalog.ExhaustedBuff);
								await SendSprintFlag(client, GameCharInterfaceProjectMethods.DispatchSyncCanSprint, true);
							}
						}
					});
				}
			}
			catch (Exception ex)
			{
				_logger.LogWarning(ex, "Energy mirror loop failed.");
			}
			finally
			{
				var session = client.Session;
				session.EnergyLoopActive = false;
			}
		}

		/// <summary>
		///     The <see cref="CharacterStatId.Energy" /> push, carrying the pool as it is: the wire value is the pool
		///     itself, with no display scale.
		/// </summary>
		/// <remarks>
		///     The client's tooltip divisor for 1000028 is 100 (<see cref="StatDisplayScale" />), so the
		///     scaling indexer of <see cref="CharacterStatBlock" /> would send 13980 as 1,398,000. Retail sends it raw
		///     (<c>...000f425c 0000369c</c> for 13980 against a max of 14000; its Resting record's 1400 renders as
		///     "+14.00"), and a scaled push reads to the client as a pool far above the max - a full bar, which fades
		///     out mid-sprint.
		/// </remarks>
		internal static CharacterStatBlock EnergyStat(uint energy)
		{
			return new CharacterStatBlock().SetRaw(CharacterStatId.Energy, energy);
		}

		/// <summary>
		///     The Dash button (<c>PerformSpecialAction</c> 0x4E6, ability 4931272 at <c>Abilities.Slot</c> 1254): a third
		///     of the energy pool back, paid for with a third of stamina (melee) or mana (casters), and a 30 s lock.
		/// </summary>
		/// <remarks>
		///     <para>
		///         Retail answers 58 of the 63 captured presses in one frame: the sprint bar at the new energy, the energy
		///         record, <c>DispatchLockTemplate</c> 4931272 for 30 s, and the cost record. The client then usually starts
		///         sprinting by itself (<c>SetSprintInputState 01 01</c> within ~0.3 s), which <see cref="TrackSprintEnergy" />
		///         grants, so the run-speed half of Dash needs nothing from here
		///         [V2: Captchabarb_rogue-barbarian_create_level1-10.tshark.json frames 34726-34736].
		///     </para>
		///     <para>
		///         The energy delta is the change applied, <c>min(max / 3, max - current)</c>, and no energy record goes out
		///         when that is 0. The 49 full gains (4620 of a 14000 pool, 4785 of 14500) never end at the max; the two
		///         short ones both land exactly on it (+2989 and +1443 to 14000); and the 7 presses made at full energy carry
		///         the sprint bar, the lock and the cost only, all three caster presses among them
		///         [V2: Captchabarb_rogue-barbarian_create_level1-10.tshark.json frame 34726 and
		///         NecroL80_mage-necromancer_login_cast-general-abilities.tshark.json frame 698]. The sprint bar is not
		///         re-sent while the client regenerates, so the last bar before a press understates the energy it starts from.
		///     </para>
		///     <para>
		///         The spell follows the stamina pool, not the archetype. Each spell's cost is gated on its own pool:
		///         Melee Dash 4934961 on <c>PercentRemainingStamina</c> (stat 1356) more than 33, Caster Dash 4934960 on
		///         <c>PercentRemainingMana</c> (1357) more than 33 (<c>SpellStatEffectCriteria</c> seq 0, operator 2,
		///         <see cref="CriteriaOperator.Larger" />). A class with
		///         no stamina pool can only pass the second. In the corpus that is every necromancer, demonologist and
		///         Priest of Mitra, whose stat lists carry <c>MaxStamina</c> 0 at every level from 1 to 80, and they are the
		///         Caster Dash presses. A Herald of Xotli is a mage with a stamina pool, and retail answers its press with
		///         Melee Dash and a stamina cost [V2: Hoxxling_mage-heraldofxotli_login_gameplay.tshark.json frame 5977 and
		///         NecroL80_mage-necromancer_login_cast-general-abilities.tshark.json frame 272].
		///     </para>
		///     <para>
		///         The cost is a third of the pool's max on every press, whether or not the pool was full: 4620 of 14000
		///         stamina, 31185 of 94500, 215259 of 652300 mana. Every captured Caster Dash press was at full energy, so
		///         no capture shows whether a caster's gain gets an energy record: a Caster Dash press tells the gain through
		///         the sprint bar alone, and sends the energy record only once a capture shows one
		///         (<c>docs/protocol/gaps.md</c>).
		///     </para>
		///     <para>
		///         A press whose pool is not above 33 % is ignored: nothing is sent, no energy is granted and no lock
		///         starts. Every captured cost record starts from 72 % of the pool or more, so no capture shows what retail
		///         sends below the gate; retail is captured ignoring presses, so silence is a captured answer where a clamped
		///         cost record is not (<c>docs/protocol/gaps.md</c>).
		///     </para>
		/// </remarks>
		public async Task Dash(INetworkClient client)
		{
			var session = client.Session;
			if (session.Character is not { } character || _sim.PlayerWorldEntity(client) is not { IsDead: false } entity)
				return;

			// The client greys the button for the lock, so a press inside it is a client that does not know about the
			// lock (a relog): refuse it rather than grant a second Dash.
			var now = TimeProvider.System.GetTimestamp();
			if (_dashReadyAt.TryGetValue(character.Id, out var readyAt) && now < readyAt)
			{
				_logger.LogInformation("Dash: '{Name}' pressed it inside the {Seconds} s lock - refused.", character.Name, DashLockSeconds);
				return;
			}

			// Melee Dash needs a stamina pool to pass its 33 % stamina gate; without one, Caster Dash spends mana.
			var vitals = entity.Vitals;
			var caster = vitals.MaxStamina == 0;
			var spell = caster ? CasterDashSpellId : MeleeDashSpellId;
			var level = (uint)character.Level;
			var (pool, current, max) = caster
				? (CharacterStatId.ManaCurrent, vitals.Mana, vitals.MaxMana)
				: (CharacterStatId.StaminaCurrent, vitals.Stamina, vitals.MaxStamina);

			// The spell's gate: the pool must be more than 33 % full. At or below it, ignore the press.
			if ((ulong)current * 100 <= (ulong)max * DashPercent)
			{
				_logger.LogInformation("Dash: '{Name}' has {Pool} {Current}/{Max}, not above {Percent} % - ignored.", character.Name, pool, current, max, DashPercent);
				return;
			}

			_dashReadyAt[character.Id] = now + (long)(DashLockSeconds * TimeProvider.System.TimestampFrequency);

			EnsureEnergyLoop(client);
			// The change actually applied: a third of the max, cut by the cap. Retail sends no energy record when it is 0.
			var gain = Math.Min(session.EnergyMax * DashPercent / 100, session.EnergyMax - Math.Min(session.Energy, session.EnergyMax));
			session.Energy += gain;

			await SendSprintBar(client, session.Energy);
			if (gain > 0 && !caster)
				await WorldIir.Send(client, StatDamageCodec.Build(StatDamages.SelfSpell(character.Id, (uint)CharacterStatId.Energy, session.Energy, (int)gain, spell, level)));
			await client.SendAsync(new Rpc(GameEndpoints.LoginWorld201CSenderEndpoint, client.Endpoint(RpcInterfaces.GameCharInterfaceType),
				GameCharInterfaceMethods.DispatchLockTemplate, s => s.WriteArray(LockTemplateCodec.Build(DashTemplateId, DashLockSeconds))));

			// The cost, on the x100 wire scale the pool records carry. The gate above keeps it below the pool.
			var cost = max * DashPercent;
			var remaining = current * 100 - cost;
			if (caster)
				vitals.Mana = remaining / 100;
			else
				vitals.Stamina = remaining / 100;
			await WorldIir.Send(client, StatDamageCodec.Build(StatDamages.SelfSpell(character.Id, (uint)pool, remaining, -(int)cost, spell, level)));

			_logger.LogInformation("Dash: '{Name}' energy +{Gain} to {Energy}/{Max}, {Pool} -{Cost}.", character.Name, gain, session.Energy, session.EnergyMax, pool, cost / 100.0);
		}

		public static Task SendSprintBar(INetworkClient client, uint energy)
		{
			return client.SendAsync(new Rpc(Endpoints.Endpoint(RpcInterfaces.GameCharAgentProjectType, 0x54), client.Endpoint(RpcInterfaces.GameCharInterfaceProjectType),
				GameCharInterfaceProjectMethods.DispatchUpdateSprintbar, SprintBarCodec.Build(energy)));
		}

		/// <summary>
		///     One of the three server-owned sprint booleans.
		/// </summary>
		/// <remarks>
		///     All four dispatches in this family share one endpoint pair in the corpus - sender GameCharAgentProject
		///     at the session's own small instance, receiver the player's GameCharInterfaceProject - which is the pair
		///     <see cref="SendSprintBar" /> uses.
		/// </remarks>
		private static Task SendSprintFlag(INetworkClient client, GameCharInterfaceProjectMethods method, bool on)
		{
			return client.SendAsync(new Rpc(Endpoints.Endpoint(RpcInterfaces.GameCharAgentProjectType, 0x54), client.Endpoint(RpcInterfaces.GameCharInterfaceProjectType),
				method, SprintFlagCodec.Build(on)));
		}

		/// <summary>
		///     The sprint key changed state.
		/// </summary>
		/// <remarks>
		///     Retail answers a change of <c>sprintInput</c> rather than every frame - 2,959 changes drew 2,624
		///     <c>DispatchSetIsSprinting</c> answers over the corpus - and it does not merely echo: 14.5% of answers
		///     carry a different value from the input before them, which is the server refusing. The one justified
		///     refusal is an empty pool, which is the same zero-crossing the Exhausted buff rides. Anything finer (a
		///     cooldown, a stance, a movement-mode gate) would be invented: the corpus shows that retail refuses, not
		///     what else it refuses for.
		/// </remarks>
		public async Task TrackSprintEnergy(INetworkClient client, bool sprinting)
		{
			var session = client.Session;
			EnsureEnergyLoop(client);

			if (session.SprintInputRequested == sprinting)
				return;

			session.SprintInputRequested = sprinting;

			var granted = sprinting && session.Energy > 0;
			session.IsSprinting = granted;
			_logger.LogDebug("Sprint input {Input} -> isSprinting {Granted} at energy {Energy}/{Max}.", sprinting, granted, session.Energy, session.EnergyMax);
			await SendSprintFlag(client, GameCharInterfaceProjectMethods.DispatchSetIsSprinting, granted);

			// The regen-delay clear that follows a stop is the loop's, sent when EnergyPool's delay runs out. Every
			// captured frame carries 0 - the corpus shows the clear and never the set - so only the clear is sent.
			// [V0: what sets regenDelayed - no capture carries a 1]
		}
	}
}
