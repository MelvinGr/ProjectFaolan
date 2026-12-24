using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.Core.Network.Codecs.World;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     What a player's death does to their pets, and what everyone watching is told of it: the target dropped, one
	///     PetIIR remove per pet, the death pose, the kill record and the death animation, in retail's order (5-10 group
	///     capture frames 28143 and 100888).
	/// </summary>
	public class PlayerDeathRelayTests
	{
		private const uint MapId = 2040;
		private const uint Player = 0x01316e68;

		[Fact]
		public async Task AWatcher_IsToldOfEachReleasedPet_BeforeTheDeathPose()
		{
			var sim = TestWorld.Simulation();
			var player = Place(sim, Player);
			var watcher = Place(sim, 0x01316e71);
			var stranger = Place(sim, 0x01316d99);
			sim.PlayerWorldEntity(watcher)!.Knowledge.Known.Add(Player);
			var outbound = new WorldOutbound(TestWorld.Broadcaster(sim), null!, null!, null!, null!, null!, null!, null!, null!, _ => Task.CompletedTask);

			await outbound.RelayDeathToViewers(player, Player, Vector3.Zero, 0x90001, [0x501, 0x502]);

			Assert.Empty(player.Sent);
			Assert.Empty(stranger.Sent);
			var expected = new[]
			{
				LookAtCodec.Build(LookAts.DropTarget(Player)),
				PetCodec.Build(PetBindings.Remove(Player, 0x501)),
				PetCodec.Build(PetBindings.Remove(Player, 0x502)),
				MoveTaskCodec.Build(DeathSequence.Pose(Player, Vector3.Zero)),
				SimpleCharKilledByUpdateCodec.Build(Player, 0x90001),
				BehaviorControlCenterCodec.Build(DeathSequence.Bcc(Player))
			};
			Assert.Equal(expected.Length, watcher.Sent.Count);
			foreach (var (sent, record) in watcher.Sent.Zip(expected))
				Assert.Equal(record, sent[^record.Length..]);
		}

		[Fact]
		public void Death_ReleasesTheOwnersLivePets_AndOnlyThose()
		{
			var parts = TestWorld.Build();
			var owner = new WorldEntity(Player, MapId, true, "Dead", null!);
			parts.World.Place(owner, MapId, Vector3.Zero, Quaternion.Identity);
			var pet = Pet(parts.World, 0x501, Player);
			var shortLived = Pet(parts.World, 0x502, Player);
			var soon = DateTimeOffset.UtcNow.AddSeconds(2);
			shortLived.DespawnAt = soon;
			var dead = Pet(parts.World, 0x503, Player);
			dead.Vitals!.Health = 0;
			var foreign = Pet(parts.World, 0x504, 0x01316e71);

			var released = parts.Deaths.ReleasePets(owner);

			Assert.Equal([0x501u, 0x502u], released.Order());
			Assert.InRange((pet.DespawnAt!.Value - DateTimeOffset.UtcNow).TotalSeconds, PlayerDeathService.ReleasedPetSeconds - 5, PlayerDeathService.ReleasedPetSeconds);
			Assert.Equal(soon, shortLived.DespawnAt); // a summon about to expire is not kept longer
			Assert.Equal(0u, PetPointBudget.InUse([pet, shortLived], Player));
			Assert.False(foreign.PetReleased);
			Assert.Null(foreign.DespawnAt);
			Assert.Empty(parts.Deaths.ReleasePets(owner)); // released once
		}

		// A heal that fills the health is followed by the absolute value for every watcher; any other change is not.
		[Theory]
		[InlineData(900u, 1000u, true)]
		[InlineData(800u, 900u, false)]
		[InlineData(1000u, 1000u, false)]
		public async Task OnlyAHealThatFillsTheHealth_StatesItToWatchers(uint before, uint after, bool told)
		{
			var sim = TestWorld.Simulation();
			var player = Place(sim, Player);
			var watcher = Place(sim, 0x01316e71);
			sim.PlayerWorldEntity(watcher)!.Knowledge.Known.Add(Player);
			var vitals = EntityVitals.FromMax(1000, 0, 100);
			vitals.Health = after;

			await TestWorld.Broadcaster(sim).RelayFullHealthToViewers(player, vitals, before);

			Assert.Empty(player.Sent);
			if (!told)
			{
				Assert.Empty(watcher.Sent);
				return;
			}

			var record = StatUpdateCodec.Build(Player, new CharacterStatBlock().SetRaw(CharacterStatId.HealthCurrent, 100000));
			Assert.Equal(record, Assert.Single(watcher.Sent)[^record.Length..]);
		}

		private static WorldEntity Pet(WorldState world, uint handle, uint owner)
		{
			var pet = WorldEntity.ForNpc(handle, MapId, Vector3.Zero, Quaternion.Identity, "Mutilator", EntityVitals.FromMax(100, 0, 100));
			pet.OwnerHandle = owner;
			pet.PetPointCost = 1;
			world.Place(pet, MapId, Vector3.Zero, Quaternion.Identity);
			return pet;
		}

		private static RecordingNetworkClient Place(WorldSimulation sim, uint handle)
		{
			var client = new RecordingNetworkClient(handle);
			var entity = new WorldEntity(handle, MapId, true, $"P{handle:x8}", client);
			sim.Players[client] = entity;
			sim.World.Place(entity, MapId, Vector3.Zero, Quaternion.Identity);
			return client;
		}
	}
}
