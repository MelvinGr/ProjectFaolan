using System;
using System.Numerics;
using System.Reflection;
using System.Threading.Tasks;
using Faolan.Core.Database.Repositories;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	// Frozen Hatred's pet: a fatality while it is out adds to its time, and one after it was killed brings a new pet.
	public class TimedPetTests
	{
		private const string Template = "Frozen Hatred";
		private static readonly TimeSpan Minute = TimeSpan.FromSeconds(60);

		[Fact]
		public async Task ALivingPet_IsExtended()
		{
			var (pets, client, pet) = WithPetOut();
			var before = pet.DespawnAt!.Value;
			await pets.SummonTimedPetForPlayer(client, Template, Minute, TimeSpan.FromMinutes(5));
			Assert.Equal(before + Minute, pet.DespawnAt);
		}

		[Fact]
		public async Task AKilledPet_IsLeftToFade_AndANewOneIsSummoned()
		{
			var (pets, client, pet) = WithPetOut();
			pet.Vitals!.ApplyHealthDelta(-100);
			pet.MarkDead();
			var before = pet.DespawnAt;
			await Assert.ThrowsAsync<SummonReached>(() => pets.SummonTimedPetForPlayer(client, Template, Minute, TimeSpan.FromMinutes(5)));
			Assert.Equal(before, pet.DespawnAt);
		}

		private static (PetService Pets, RecordingNetworkClient Client, WorldEntity Pet) WithPetOut()
		{
			var sim = TestWorld.Simulation();
			var client = new RecordingNetworkClient(2);
			var owner = new WorldEntity(2, 4010, true, "Owner", client) { Vitals = EntityVitals.FromMax(100, 0, 100) };
			var pet = WorldEntity.ForNpc(4, 4010, Vector3.Zero, Quaternion.Identity, Template, EntityVitals.FromMax(100, 0, 100));
			pet.OwnerHandle = owner.Handle;
			pet.PetIsCombat = true;
			pet.DespawnAt = DateTimeOffset.UtcNow.AddSeconds(30);
			sim.World.Place(owner, 4010, Vector3.Zero, Quaternion.Identity);
			sim.World.Place(pet, 4010, Vector3.Zero, Quaternion.Identity);
			sim.Players[client] = owner;
			return (new PetService(DispatchProxy.Create<INpcRepository, SummonProbe>(), null!, sim, null!, null!, NullLogger.Instance), client, pet);
		}

		// Looking the creature type up is the first thing a summon does; the probe stops it there.
		public class SummonProbe : DispatchProxy
		{
			protected override object Invoke(MethodInfo? method, object?[]? args)
			{
				Assert.Equal(nameof(INpcRepository.GetNpcByName), method!.Name);
				throw new SummonReached();
			}
		}

		public sealed class SummonReached : Exception;
	}
}
