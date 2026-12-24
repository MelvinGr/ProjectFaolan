using System;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     What the client's report does to a shot that is still in the air: before the activation time it aborts it, for
	///     the shooter and for whoever watches; after it, the shot has completed and the completion follows. The records'
	///     bytes are <see cref="RangedShotAckTests" />' business.
	/// </summary>
	public class RangedShotReportTests
	{
		private const uint Shooter = 0x0131B662;
		private const uint Watcher = 0x0131B663;

		// The 1-5 ranger capture's fr18829, a shot at nobody, and the same command handed back as a report.
		private const string Request =
			"0000004b642cd3d60000c3500131b6620003000000100000001808f9df041032280a3000520808d086031086f40258536051000000003ea7ef9d00000001000000000000000000000000000bbc4b00";

		private const string Report =
			"0000004b642cd3d60000c3500131b6620002000000100000001808f9df041032280a3000520808d086031086f40258536051000000003ea7ef9d00000001000000000000000000000000000bbc4b00";

		private const uint CommandId = 0x32;
		private const uint MapId = 4010;
		private const string RecordType = "642cd3d6"; // BehaviorControlCenterIIR

		[Fact]
		public async Task AnEarlyReport_AbortsTheShot_ForTheShooterAndTheViewers()
		{
			var (sim, combat, shooter, watcher) = Scene();

			await sim.RunInZoneOf(shooter, () => combat.SendRangedAttackResponse(shooter, Convert.FromHexString(Request), 0, 30));
			await sim.RunInZoneOf(shooter, () => combat.SendComboReportAnswer(shooter, Convert.FromHexString(Report), CommandId));
			await Task.Delay(600, TestContext.Current.CancellationToken);

			// Begin, abort, and no complete once the activation time has passed.
			Assert.Equal([0x0004, 0x0007], Seqs(shooter));
			Assert.Equal([0x0004, 0x0007], Seqs(watcher));
			Assert.Empty(shooter.Session.PendingShots);
		}

		[Fact]
		public async Task ALateReport_FollowsTheShotsComplete_AndOnlyTheShooterGetsTheCompletion()
		{
			var (sim, combat, shooter, watcher) = Scene();

			// One centisecond: the report arrives when the complete is due, whether or not its timer has run by then.
			await sim.RunInZoneOf(shooter, () => combat.SendRangedAttackResponse(shooter, Convert.FromHexString(Request), 0, 1));
			await Task.Delay(20, TestContext.Current.CancellationToken);
			await sim.RunInZoneOf(shooter, () => combat.SendComboReportAnswer(shooter, Convert.FromHexString(Report), CommandId));
			await Task.Delay(200, TestContext.Current.CancellationToken);

			Assert.Equal([0x0004, 0x000A, 0x000F], Seqs(shooter));
			Assert.Equal([0x0004, 0x000A], Seqs(watcher));

			// Its recharge_time has not run, so this is the completion and not the echo.
			var echo = Convert.ToHexStringLower(BehaviorControlCenterCodec.Build(BehaviorAcks.ExpiredReportEcho(Convert.FromHexString(Report), Shooter)));
			Assert.DoesNotContain(echo, Convert.ToHexStringLower(shooter.Sent[^1]));
		}

		/// <summary>The request states a recharge_time of 0.83 s, so 1 s later the command has expired.</summary>
		[Fact]
		public async Task AReportPastTheRecharge_IsEchoedAfterTheComplete()
		{
			var (sim, combat, shooter, watcher) = Scene();

			await sim.RunInZoneOf(shooter, () => combat.SendRangedAttackResponse(shooter, Convert.FromHexString(Request), 0, 1));
			await Task.Delay(1000, TestContext.Current.CancellationToken);
			await sim.RunInZoneOf(shooter, () => combat.SendComboReportAnswer(shooter, Convert.FromHexString(Report), CommandId));

			Assert.Equal([0x0004, 0x000A, 0x000F], Seqs(shooter));
			Assert.Equal([0x0004, 0x000A], Seqs(watcher));
			var echo = Convert.ToHexStringLower(BehaviorControlCenterCodec.Build(BehaviorAcks.ExpiredReportEcho(Convert.FromHexString(Report), Shooter)));
			Assert.Contains(echo, Convert.ToHexStringLower(shooter.Sent[^1]));
		}

		private static (WorldSimulation Sim, CombatService Combat, RecordingNetworkClient Shooter, RecordingNetworkClient Watcher) Scene()
		{
			var sim = TestWorld.Simulation();
			var combat = new CombatService(sim, null!, null!, null!, null!, NullLogger.Instance, null!, null!, null!, null!, TestWorld.Broadcaster(sim), null!,
				null!, null!, null!, null!, false);
			var shooter = Place(sim, Shooter);
			var watcher = Place(sim, Watcher);
			sim.PlayerWorldEntity(watcher)!.Knowledge.Known.Add(Shooter);
			return (sim, combat, shooter, watcher);
		}

		private static RecordingNetworkClient Place(WorldSimulation sim, uint handle)
		{
			var client = new RecordingNetworkClient(handle);
			var entity = new WorldEntity(handle, MapId, true, $"P{handle:x8}", client);
			sim.Players[client] = entity;
			sim.World.Place(entity, MapId, Vector3.Zero, Quaternion.Identity);
			return client;
		}

		// The seq of each behaviour record sent: the u16 after the IIR type and the actor's identity.
		private static int[] Seqs(RecordingNetworkClient client)
		{
			return [.. client.Sent.Select(p => Convert.ToHexStringLower(p)).Select(hex => Convert.ToInt32(hex.Substring(hex.IndexOf(RecordType, StringComparison.Ordinal) + 24, 4), 16))];
		}
	}
}
