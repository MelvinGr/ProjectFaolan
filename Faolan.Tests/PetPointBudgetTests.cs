using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.World;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Xunit;

namespace Faolan.Tests
{
	public class PetPointBudgetTests
	{
		private const uint Owner = 0x01000001;

		private static WorldEntity Pet(uint handle, uint cost, uint? owner = Owner)
		{
			var pet = WorldEntity.ForNpc(handle, 2040, Vector3.Zero, Quaternion.Identity, "Mutilator", EntityVitals.FromMax(100, 0, 100));
			pet.OwnerHandle = owner;
			pet.PetPointCost = cost;
			return pet;
		}

		// Only the owner's own pets count, and a dead one has stopped costing anything.
		[Fact]
		public void InUse_CountsTheOwnersLivePetsOnly()
		{
			var dead = Pet(3, 4);
			dead.Vitals!.Health = 0;
			var entities = new[] { Pet(1, 1), Pet(2, 2), dead, Pet(4, 1, owner: 0x01000002), Pet(5, 1, owner: null) };

			Assert.Equal(3u, PetPointBudget.InUse(entities, Owner));
		}

		// The cap is inclusive: at level 5 (Pet Mastery: 2 points) two 1-point Mutilators fit and a third does not -
		// the most a level-5 necromancer had out in the contributed captures.
		[Theory]
		[InlineData(0u, 1u, 2, true)]
		[InlineData(1u, 1u, 2, true)]
		[InlineData(2u, 1u, 2, false)]
		[InlineData(6u, 2u, 8, true)]
		[InlineData(6u, 4u, 8, false)]
		[InlineData(0u, 1u, 0, false)] // a cap stated as 0 holds: a 1-point pet does not fit
		[InlineData(9u, 0u, 8, true)] // a free pet always fits, even past a cap already exceeded
		public void Fits_IsInclusiveOfTheCap(uint inUse, uint cost, int cap, bool expected)
		{
			Assert.Equal(expected, PetPointBudget.Fits(inUse, cost, cap));
		}

		// No source states a Dark Templar's cap, yet retail Dark Templars summon the Unearthly Apprentice (2-8 points):
		// an owner with no stated cap is not held to one, rather than to 0.
		[Theory]
		[InlineData(0u, 2u)]
		[InlineData(8u, 8u)]
		public void Fits_WithNoStatedCap_IsNotCapped(uint inUse, uint cost)
		{
			Assert.True(PetPointBudget.Fits(inUse, cost, null));
		}

		// The cap is the PetPoints stat when one is present, a stated 0 included; an absent stat is no cap.
		[Fact]
		public void CapFrom_TellsAnAbsentPetPointsStatFromAStatedOne()
		{
			Assert.Null(PetPointBudget.CapFrom(new Dictionary<CharacterStatId, int> { [CharacterStatId.HealthMax] = 100 }));
			Assert.Equal(0, PetPointBudget.CapFrom(new Dictionary<CharacterStatId, int> { [CharacterStatId.PetPoints] = 0 }));
			Assert.Equal(8, PetPointBudget.CapFrom(new Dictionary<CharacterStatId, int> { [CharacterStatId.PetPoints] = 8 }));
		}

		// Retail's order: HealthCurrent 0x1B, PetPoints 0x1C8, StaminaCurrent 0x1F8, ManaCurrent 0x1FA, with the pet's
		// cost as PetPoints' raw value.
		[Fact]
		public void PetStatBlock_StatesTheCostAmongTheVitals_InStatIdOrder()
		{
			var block = PetService.PetStatBlock(87500, 87500, 87500, 1);

			Assert.Equal(new[] { CharacterStatId.HealthCurrent, CharacterStatId.PetPoints, CharacterStatId.StaminaCurrent, CharacterStatId.ManaCurrent },
				block.Records.Select(r => r.StatId));
			Assert.Equal(1u, block.Records.Single(r => r.StatId == CharacterStatId.PetPoints).RawValue);

			var parsed = StatUpdateCodec.Parse(StatUpdateCodec.Build(0x00020001, block));
			Assert.Equal(block.Records, parsed.Stats.Records);
		}

		// The hold hands its pets to one re-entry only, and not to one that arrives long after the handoff.
		[Fact]
		public void CarriedPetHold_ConsumesOnce_AndDropsAStaleHold()
		{
			var hold = new CarriedPetHold();
			var now = DateTimeOffset.UtcNow;
			var pets = new[] { new CarriedPet("Mutilator", true, 1, null), new CarriedPet("Corruptor", true, 1, TimeSpan.FromSeconds(30)) };

			hold.Carry(Owner, pets, now);
			Assert.Equal(pets, hold.Consume(Owner, now.AddSeconds(5)));
			Assert.Empty(hold.Consume(Owner, now.AddSeconds(6)));

			hold.Carry(Owner, pets, now);
			Assert.Empty(hold.Consume(Owner, now.AddMinutes(10)));

			hold.Carry(Owner, pets, now);
			hold.Carry(Owner, [], now);
			Assert.Empty(hold.Consume(Owner, now));
		}
	}
}
