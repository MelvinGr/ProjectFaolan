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
	///     A creature's cast is shown to every player who can see the caster, not only the player it is aimed at: a raid
	///     capture's client is sent the begin and complete of every boss cast, most of them aimed at other players.
	/// </summary>
	public sealed class NpcCastVisibilityTests
	{
		[Fact]
		public async Task EveryPhaseOfACast_GoesToTheTarget_AndToEveryPlayerWhoKnowsTheCaster()
		{
			var (combat, output, npc, target, onlooker, stranger) = Setup();
			npc.CastInFlight = new PendingCast(target.Handle, 1, CreatureKits.Flamestrike);

			await combat.BeginCastAttack(npc, target, [onlooker, stranger, target]);

			Assert.Equal([target.Client, onlooker.Client], output.CastAttackRecipients);
			// The onlooker is shown the same record as the target: the cast at the target, not at them.
			Assert.All(output.CastAttacks, c => Assert.Equal((npc.Handle, target.Handle, NpcCastPhase.Begin), (c.NpcHandle, c.TargetHandle, c.Phase)));
		}

		[Fact]
		public async Task AnAbort_ClosesTheCastOnEveryClientThatWasSentItsBegin()
		{
			var (combat, output, npc, target, onlooker, stranger) = Setup();
			npc.CastResolved = new PendingCast(target.Handle, 1, CreatureKits.Flamestrike);

			await combat.AbortCastAttack(npc, target, [onlooker, stranger]);

			Assert.Equal([target.Client, onlooker.Client], output.CastAttackRecipients);
			Assert.All(output.CastAttacks, c => Assert.Equal(NpcCastPhase.Abort, c.Phase));
		}

		[Fact]
		public async Task TheTarget_IsSentTheCast_EvenWhenOutsideTheNearbyList()
		{
			var (combat, output, npc, target, _, _) = Setup();
			npc.CastInFlight = new PendingCast(target.Handle, 1, CreatureKits.Flamestrike);

			await combat.BeginCastAttack(npc, target, []);

			Assert.Equal([target.Client], output.CastAttackRecipients);
		}

		private static (NpcCombatService Combat, RecordingWorldOutbound Output, WorldEntity Npc, WorldEntity Target, WorldEntity Onlooker, WorldEntity Stranger) Setup()
		{
			var parts = TestWorld.Build();
			var combat = new NpcCombatService(parts.BuffTicks, NullLogger.Instance);
			var output = new RecordingWorldOutbound();
			combat.BindOutbound(output);

			var npc = WorldEntity.ForNpc(1, 4010, Vector3.Zero, Quaternion.Identity, "Darkwitch of Acheron", EntityVitals.FromMax(500, 0, 500), 14400);
			var target = Player(2);
			var onlooker = Player(3);
			onlooker.Knowledge.Known.Add(npc.Handle);
			var stranger = Player(4); // in range, but never sent the caster's spawn
			return (combat, output, npc, target, onlooker, stranger);
		}

		private static WorldEntity Player(uint handle)
		{
			return new WorldEntity(handle, 4010, true, $"P{handle}", new RecordingNetworkClient(handle))
			{
				Vitals = EntityVitals.FromMax(100, 0, 100)
			};
		}
	}
}
