using System;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Progression;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	// The knockback's animation half: retail sends a stagger Transition beside the forced move and a recovery ~0.35 s
	// later, and an NPC victim gets a StopIIR first and never a SetPosIIR. Without the stagger the client slides a
	// standing model; with an immediate SetPos it snaps the victim to the destination, which is the warp.
	public class KnockbackSequenceTests
	{
		private const uint MapId = 4010;

		// 15-17 barbarian frame 4020, Clobber on Violent Pirate 0x1abeb: the stagger beside its forced move.
		[Fact]
		public void HumanoidStagger_IsByteExact()
		{
			var captured = Convert.FromHexString("642cd3d60000c3500001abeb0004000000010000000a08d2c702181628083000" + "0000000000000004000000180000000000000000");
			var actions = NpcBodies.KnockbackActions(NpcBody.Humanoid);

			Assert.Equal(captured, BehaviorControlCenterCodec.Build(KnockbackAnimations.Stagger(0x0001ABEB, actions.StaggerAction, 22, actions.StaggerLead, actions.StaggerActivation)));
		}

		// Frame 4025, 0.35 s later: the same pirate's recovery, with the modal activation 317.
		[Fact]
		public void HumanoidRecover_IsByteExact()
		{
			var captured = Convert.FromHexString("642cd3d60000c3500001abeb0004000000010000000d08a0c30218172808300060bd02" + "0000000400000004000000000000001800000000");
			var actions = NpcBodies.KnockbackActions(NpcBody.Humanoid);

			Assert.Equal(captured, BehaviorControlCenterCodec.Build(KnockbackAnimations.Recover(0x0001ABEB, actions.RecoverAction, 23, actions.RecoverActivation)));
		}

		// Frame 23438, Wedge Snake 0x53d09: the creature rig's stagger, whose tail leads with 4.
		[Fact]
		public void CreatureStagger_IsByteExact()
		{
			var captured = Convert.FromHexString("642cd3d60000c35000053d090004000000010000000a08a0af0518062808300000000004" + "00000004000000180000000000000000");
			var actions = NpcBodies.KnockbackActions(NpcBody.Creature);

			Assert.Equal(captured, BehaviorControlCenterCodec.Build(KnockbackAnimations.Stagger(0x00053D09, actions.StaggerAction, 6, actions.StaggerLead, actions.StaggerActivation)));
		}

		// Frames 53125 / 53134, a quadruped 0x499ee: its stagger carries an activation (59), its recovery 180.
		[Fact]
		public void QuadrupedPair_IsByteExact()
		{
			var stagger = Convert.FromHexString("642cd3d60000c350000499ee0004000000010000000c08d4920d180c28083000603b" + "0000000000000004000000180000000000000000");
			var recover = Convert.FromHexString("642cd3d60000c350000499ee0004000000010000000d08d1920d180d2808300060b401" + "0000000400000004000000000000001800000000");
			var actions = NpcBodies.KnockbackActions(NpcBody.Quadruped);

			Assert.Equal(stagger, BehaviorControlCenterCodec.Build(KnockbackAnimations.Stagger(0x000499EE, actions.StaggerAction, 12, actions.StaggerLead, actions.StaggerActivation)));
			Assert.Equal(recover, BehaviorControlCenterCodec.Build(KnockbackAnimations.Recover(0x000499EE, actions.RecoverAction, 13, actions.RecoverActivation)));
		}

		// The whole NPC sequence as a viewer receives it: Stop at the spot, the 1.8-unit forced move, the stagger - and
		// no SetPos. The NPC is held until its body is back up (4 s for a humanoid).
		[Fact]
		public async Task NpcVictim_GetsStopSlideAndStagger_AndNoSetPos()
		{
			var sim = TestWorld.Simulation();
			var knockback = new KnockbackService(sim, null!, NullLogger.Instance);

			var attackerPos = new Vector3(100f, 10f, 100f);
			var viewer = new RecordingNetworkClient(0x0131B54F);
			var player = new WorldEntity(0x0131B54F, MapId, true, "Viewer", viewer);
			sim.Players[viewer] = player;
			sim.World.Place(player, MapId, attackerPos, Quaternion.Identity);

			var npc = new WorldEntity(0x0001ABEB, MapId, false, "Violent Pirate", null!) { AttackSwingCounter = 21 };
			sim.World.Place(npc, MapId, attackerPos + new Vector3(2f, 0f, 0f), Quaternion.Identity);
			player.Knowledge.Known.Add(npc.Handle);
			var from = npc.Position;

			Assert.True(await knockback.Knock(npc, attackerPos));

			var to = from + new Vector3(Knockback.NpcDistance, 0f, 0f);
			Assert.Equal(to.X, npc.Position.X, 3);
			Assert.Equal(NpcBodies.HumanoidKnockback.DownSeconds, npc.KnockbackHoldSeconds, 3);
			Assert.Equal(4.0, npc.KnockbackHoldSeconds, 3);

			var expected = new[]
			{
				StopCodec.Build(npc.Handle, from, Quaternion.Identity),
				MoveTaskCodec.Build(new MoveTaskIIR(npc.Handle, from, MoveTaskNodes.ForcedMove(npc.Position, from))),
				BehaviorControlCenterCodec.Build(KnockbackAnimations.Stagger(npc.Handle, 41938, 22, 0))
			};
			Assert.Equal(expected.Length, viewer.Sent.Count);
			for (var i = 0; i < expected.Length; i++)
				Assert.Equal(Convert.ToHexStringLower(expected[i]), Convert.ToHexStringLower(viewer.Sent[i][^expected[i].Length..]));

			var setPos = SetPosCodec.Build(npc.Handle, npc.Position, default, 0x01);
			Assert.DoesNotContain(viewer.Sent, p => p.AsSpan().EndsWith(setPos));
		}

		// The distance is the victim's: 1.8 for an NPC, 3.0 for a player (the modal value of each population).
		[Fact]
		public void Distances_AreTheMeasuredOnes()
		{
			Assert.Equal(1.8f, Knockback.NpcDistance);
			Assert.Equal(3.0f, Knockback.PlayerDistance);
			Assert.Equal(0x10B1A6u, Knockback.SuccessfulKnockbackSpellId);
		}
	
		// A rooted creature is never shoved: no record goes out, it stays put and is not held.
		[Fact]
		public async Task RootedVictim_IsNotKnocked()
		{
			var sim = TestWorld.Simulation();
			var knockback = new KnockbackService(sim, null!, NullLogger.Instance);

			var viewer = new RecordingNetworkClient(0x0131B54F);
			var player = new WorldEntity(0x0131B54F, MapId, true, "Viewer", viewer);
			sim.Players[viewer] = player;
			sim.World.Place(player, MapId, new Vector3(100f, 10f, 100f), Quaternion.Identity);

			var flesheater = new WorldEntity(0x0001ABEC, MapId, false, "Flesheater", null!) { Kit = CreatureKits.For(9503) };
			sim.World.Place(flesheater, MapId, new Vector3(102f, 10f, 100f), Quaternion.Identity);
			player.Knowledge.Known.Add(flesheater.Handle);
			var from = flesheater.Position;

			Assert.True(flesheater.Rooted);
			Assert.False(await knockback.Knock(flesheater, player.Position));
			Assert.Equal(from, flesheater.Position);
			Assert.Equal(0, flesheater.KnockbackHoldSeconds);
			Assert.Empty(viewer.Sent);
		}
	}
}
