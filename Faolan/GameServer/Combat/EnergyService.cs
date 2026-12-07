using System;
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
