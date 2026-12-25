using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Threading.Tasks;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Protocol;
using Faolan.Core.Protobuf;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     A melee swing's hit lands when the swing connects, the request's own activation_time after its ack, and a
	///     killing one sends the death in retail's order (1-10 barbarian fr4312 -> fr4333, 0.36 s apart).
	/// </summary>
	public sealed class MeleeImpactTests
	{
		private const uint MapId = 4010;
		private const uint PlayerHandle = 0x01316e68;
		private const uint Mob = 0x0000700f;
		private const uint ActivationCentiseconds = 60;
		private const int TimerSlackMs = 20; // a timer may fire a tick early
		private const int AfterImpactMs = 1500;

		[Theory]
		[InlineData(BehaviorId.CombatMelee)]
		[InlineData(BehaviorId.CombatUnarmed)]
		public async Task AHit_LandsWhenTheSwingConnects_NotWithItsAck(BehaviorId behavior)
		{
			var (combat, client, mob) = Arena(100_000);

			var swung = Stopwatch.GetTimestamp();
			await Swing(combat, client, behavior);

			Assert.Equal([IirTypes.BehaviorControlCenterIIR], Sent(client));
			Assert.Equal(100_000u, mob.Vitals!.Health);

			await UntilNumberSent(client);
			Assert.True(Stopwatch.GetElapsedTime(swung) >= TimeSpan.FromMilliseconds(ActivationCentiseconds * 10 - TimerSlackMs));

			Assert.Equal([IirTypes.BehaviorControlCenterIIR, IirTypes.DamageResultIIR], Sent(client));
			Assert.True(mob.Vitals.Health < 100_000);
		}

		// The arena has no progression services, so the kill stops at the experience, after everything asserted here.
		[Theory]
		[InlineData(BehaviorId.CombatMelee)]
		[InlineData(BehaviorId.CombatUnarmed)]
		public async Task AKillingHit_SendsTheDeathThenTheNumber_AndNoHealthUpdate(BehaviorId behavior)
		{
			var (combat, client, mob) = Arena(1);

			await Swing(combat, client, behavior);

			Assert.False(mob.IsDead);
			Assert.Equal([IirTypes.BehaviorControlCenterIIR], Sent(client));

			await UntilNumberSent(client);

			Assert.True(mob.IsDead);
			Assert.Equal([
				IirTypes.BehaviorControlCenterIIR, IirTypes.LookAtIIR, IirTypes.MoveTaskIIR, IirTypes.BehaviorControlCenterIIR, IirTypes.DamageResultIIR
			], Sent(client));
		}

		[Fact]
		public async Task AnEarlyReport_AbortsTheSwing_WhichDealsNothing()
		{
			var (combat, client, mob) = Arena(100_000);

			await Swing(combat, client, BehaviorId.CombatMelee);
			await combat.SendComboReportAnswer(client, Payload(BehaviorId.CombatMelee, 1, 2), 1);
			await Task.Delay(AfterImpactMs, TestContext.Current.CancellationToken);

			Assert.Equal([IirTypes.BehaviorControlCenterIIR, IirTypes.BehaviorControlCenterIIR], Sent(client));
			Assert.Equal(100_000u, mob.Vitals!.Health);
			Assert.Empty(client.Session.PendingHits);
		}

		[Fact]
		public async Task TwoSwingsInFlight_KillOnce()
		{
			var (combat, client, _) = Arena(1);

			await Swing(combat, client, BehaviorId.CombatMelee, 1);
			await Swing(combat, client, BehaviorId.CombatMelee, 2);
			await UntilNumberSent(client);
			await Task.Delay(AfterImpactMs, TestContext.Current.CancellationToken);

			Assert.Single(Sent(client), t => t == IirTypes.DamageResultIIR);
			Assert.Single(Sent(client), t => t == IirTypes.MoveTaskIIR);
		}

		[Fact]
		public async Task AVictimGoneBeforeTheImpact_TakesNothing()
		{
			var (combat, client, mob) = Arena(100_000);

			await Swing(combat, client, BehaviorId.CombatMelee);
			mob.Vitals!.ApplyHealthDelta(-100_000); // something else killed it first
			await Task.Delay(AfterImpactMs, TestContext.Current.CancellationToken);

			Assert.Equal([IirTypes.BehaviorControlCenterIIR], Sent(client));
		}

		[Theory]
		[InlineData(52u, 520)]
		[InlineData(112u, 1120)]
		[InlineData(0u, 520)] // a request that states none
		[InlineData(uint.MaxValue, 3000)] // the value is the client's, so it is capped
		public void TheDelay_IsTheRequestsActivationTime(uint centiseconds, int expectedMs)
		{
			Assert.Equal(TimeSpan.FromMilliseconds(expectedMs), CombatService.MeleeImpactDelay(centiseconds));
		}

		private static (CombatService Combat, RecordingNetworkClient Client, WorldEntity Mob) Arena(uint mobHealth)
		{
			var parts = TestWorld.Build();
			var sim = parts.Sim;
			var client = new RecordingNetworkClient(PlayerHandle);
			var player = new WorldEntity(PlayerHandle, MapId, true, "P", client) { Vitals = EntityVitals.FromMax(1000, 0, 1000) };
			sim.Players[client] = player;
			sim.World.Place(player, MapId, Vector3.Zero, Quaternion.Identity);

			var at = new Vector3(0, 0, 0.5f);
			var mob = WorldEntity.ForNpc(Mob, MapId, at, Quaternion.Identity, "Mob", EntityVitals.FromMax(mobHealth, 0, mobHealth), 1);
			sim.World.Place(mob, MapId, at, Quaternion.Identity);
			player.Knowledge.Known.Add(Mob);

			var log = NullLogger.Instance;
			var combat = new CombatService(sim, null!, Empty<ICharacterRepository>(), Empty<ICharacterStatRepository>(), null!, log, null!, null!, null!, null!,
				TestWorld.Broadcaster(sim), null!, null!, parts.BuffTicks, new DestructibleService(sim, null!, null!, log), null!, false);
			return (combat, client, mob);
		}

		private static Task Swing(CombatService combat, RecordingNetworkClient client, BehaviorId behavior, uint command = 1)
		{
			var payload = Payload(behavior, command, 3);
			return behavior == BehaviorId.CombatMelee
				? combat.SendNormalAttackResponse(client, payload, Mob, command)
				: combat.SendUnarmedAttackResponse(client, payload, command, Mob);
		}

		// A swing's request (seq 3) or the client's report on it (seq 2), swung overhead.
		private static byte[] Payload(BehaviorId behavior, uint command, ushort seq)
		{
			var tail = new byte[28];
			BinaryPrimitives.WriteUInt32BigEndian(tail.AsSpan(8), 1);
			BinaryPrimitives.WriteUInt32BigEndian(tail.AsSpan(24), 769099);
			var args = new CommandMessage { BccActionId = 41838, CommandqueueClientId = command, Flags = 10, ActivationTime = ActivationCentiseconds }.ToProtobuf();
			var body = BehaviorControlCenterCodec.Build(new BehaviorControlCenterIIR(PlayerHandle, seq, (uint)behavior, args, tail));
			var payload = new byte[sizeof(uint) + body.Length];
			BinaryPrimitives.WriteUInt32BigEndian(payload, (uint)body.Length);
			body.CopyTo(payload, sizeof(uint));
			return payload;
		}

		// Waits for the hit itself rather than for a fixed time, which a busy machine overruns.
		private static async Task UntilNumberSent(RecordingNetworkClient client)
		{
			for (var i = 0; i < 1000 && !Sent(client).Contains(IirTypes.DamageResultIIR); i++)
				await Task.Delay(20, TestContext.Current.CancellationToken);
		}

		private static IirTypes[] Sent(RecordingNetworkClient client)
		{
			return [.. client.Sent.ToArray().Select(p => (IirTypes)BinaryPrimitives.ReadUInt32BigEndian(Rpc.Parse(p).Body.Span[sizeof(uint)..]))];
		}

		private static T Empty<T>() where T : class
		{
			return DispatchProxy.Create<T, EmptyRepository>();
		}

		/// <summary>A repository with no rows: every query answers its type's default, every write succeeds.</summary>
		public class EmptyRepository : DispatchProxy
		{
			protected override object? Invoke(MethodInfo? method, object?[]? args)
			{
				var type = method!.ReturnType;
				if (type == typeof(Task))
					return Task.CompletedTask;
				if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>))
				{
					var result = type.GetGenericArguments()[0];
					return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(result)
						.Invoke(null, [result.IsValueType ? Activator.CreateInstance(result) : null]);
				}

				return type.IsValueType && type != typeof(void) ? Activator.CreateInstance(type) : null;
			}
		}
	}
}
