using System;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Network.Protocol;
using Faolan.GameServer.Wire;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	// The Dash button's answer (PerformSpecialAction 0x4E6). The expected bodies are retail's, with the captured
	// player's handle replaced by Player.
	public class DashTests
	{
		private const uint Player = 0x00001234;
		private const uint MapId = 4010;

		// 15-17 barbarian capture fr83548: Melee Dash at level 17, energy 5606 -> 10226 of 14000, stamina 94500 -> 63315.
		private const string RetailDashEnergy =
			"e9f241840000c35000001234000000" + "27f2000000000000000000000000000f425c000000020000120c000000000000c35000001234" +
			"0000000100000000004b4d3100000011000000000000000000000000";

		private const string RetailDashStamina =
			"e9f241840000c35000001234000000" + "f753000000000000000000000000000001f800000002ffff862f000000000000c35000001234" +
			"0000000100000000004b4d3100000011000000000000000000000000";

		[Fact]
		public async Task Dash_AnswersWithTheSprintBarTheEnergyRecordTheLockAndTheStaminaCost()
		{
			var sim = TestWorld.Simulation();
			var client = Place(sim, ConanClass.Barbarian, 17);
			var entity = sim.PlayerWorldEntity(client)!;
			entity.Vitals = new EntityVitals { Health = 1000, MaxHealth = 1000, Stamina = 945, MaxStamina = 945 };
			client.Session.EnergyLoopActive = true; // the loop is not under test, and it never ends on a live client
			client.Session.EnergyMax = 14000;
			client.Session.Energy = 5606;

			var energy = new EnergyService(null!, sim, NullLogger.Instance);
			await energy.Dash(client);

			Assert.Equal(4, client.Sent.Count);
			Assert.Equal(SprintBarCodec.Build(10226u), Rpc.Parse(client.Sent[0]).Body.ToArray());
			AssertEndsWith(RetailDashEnergy, client.Sent[1]);
			Assert.Equal(LockTemplateCodec.Build(EnergyService.DashTemplateId, 30f), Rpc.Parse(client.Sent[2]).Body.ToArray());
			AssertEndsWith(RetailDashStamina, client.Sent[3]);

			Assert.Equal(10226u, client.Session.Energy);
			Assert.Equal(633u, entity.Vitals.Stamina);

			// A second press inside the 30 s lock is refused.
			await energy.Dash(client);
			Assert.Equal(4, client.Sent.Count);
		}

		// Herald of Xotli capture fr5977: a level-2 mage with a stamina pool, at full energy. Melee Dash, stamina
		// 14000 -> 9380, magnitude 2.
		private const string RetailHoxDashStamina =
			"e9f241840000c35000001234000000" + "24a4000000000000000000000000000001f800000002ffffedf4000000000000c35000001234" +
			"0000000100000000004b4d3100000002000000000000000000000000";

		[Fact]
		public async Task Dash_OnAMageWithAStaminaPool_IsMeleeDash()
		{
			var sim = TestWorld.Simulation();
			var client = Place(sim, ConanClass.HeraldOfXotli, 2);
			var entity = sim.PlayerWorldEntity(client)!;
			entity.Vitals = new EntityVitals { Health = 1000, MaxHealth = 1000, Mana = 246, MaxMana = 246, Stamina = 140, MaxStamina = 140 };
			client.Session.EnergyLoopActive = true;
			client.Session.EnergyMax = 14000;
			client.Session.Energy = 14000;

			await new EnergyService(null!, sim, NullLogger.Instance).Dash(client);

			Assert.Equal(3, client.Sent.Count);
			Assert.Equal(SprintBarCodec.Build(14000u), Rpc.Parse(client.Sent[0]).Body.ToArray());
			AssertEndsWith(RetailHoxDashStamina, client.Sent[2]);
			Assert.Equal(246u, entity.Vitals.Mana);
		}

		// 15-17 barbarian login capture fr28468: a nearby level-15 caster's Caster Dash, energy 1460 -> 4430 of 9000.
		private const string RetailCasterDashEnergy =
			"e9f241840000c35000001234000000" + "114e000000000000000000000000000f425c0000000200000b9a000000000000c35000001234" +
			"0000000100000000004b4d300000000f000000000000000000000000";

		[Fact]
		public async Task Dash_WithNoStaminaPool_SpendsManaUnderCasterDash()
		{
			// A necromancer has no stamina pool at any level (MaxStamina 0 in every captured stat list, 1 to 80), so only
			// Caster Dash's mana gate can pass. The energy record names Caster Dash.
			var sim = TestWorld.Simulation();
			var client = Place(sim, ConanClass.Necromancer, 15);
			var entity = sim.PlayerWorldEntity(client)!;
			entity.Vitals = new EntityVitals { Health = 1000, MaxHealth = 1000, Mana = 600, MaxMana = 600 };
			client.Session.EnergyLoopActive = true;
			client.Session.EnergyMax = 9000;
			client.Session.Energy = 1460;

			await new EnergyService(null!, sim, NullLogger.Instance).Dash(client);

			Assert.Equal(4, client.Sent.Count);
			Assert.Equal(SprintBarCodec.Build(4430u), Rpc.Parse(client.Sent[0]).Body.ToArray());
			AssertEndsWith(RetailCasterDashEnergy, client.Sent[1]);
			Assert.Equal(LockTemplateCodec.Build(EnergyService.DashTemplateId, 30f), Rpc.Parse(client.Sent[2]).Body.ToArray());
			Assert.Equal(4430u, client.Session.Energy);
			var cost = StatDamageCodec.Parse(Body(client.Sent[3]));
			Assert.Equal((uint)CharacterStatId.ManaCurrent, cost.StatId);
			Assert.Equal(4934960u, cost.SpellBaseId);
			Assert.Equal(-19800, cost.Delta);
			Assert.Equal(402u, entity.Vitals.Mana);
		}

		[Theory]
		[InlineData(ConanClass.Necromancer, 1, false)]
		[InlineData(ConanClass.Necromancer, 80, false)]
		[InlineData(ConanClass.Demonologist, 80, false)]
		[InlineData(ConanClass.PriestOfMitra, 1, false)]
		[InlineData(ConanClass.HeraldOfXotli, 2, true)]
		[InlineData(ConanClass.HeraldOfXotli, 24, true)]
		[InlineData(ConanClass.BearShaman, 5, true)]
		public void ClassBase_GivesAStaminaPoolWhereTheCapturesDo(ConanClass characterClass, ushort level, bool hasStamina)
		{
			// The Dash spell follows MaxStamina, so the class base must give the pools the captured stat lists show.
			Assert.Equal(hasStamina, CharacterMaxStats.ClassBaseHundredths(characterClass, level).Stamina > 0);
		}

		[Fact]
		public async Task Dash_NearTheMax_SendsTheChangeApplied()
		{
			// 1-10 barbarian capture fr34726: Energy 14000 with delta +2989, so the press started at 11011.
			var sim = TestWorld.Simulation();
			var client = Place(sim, ConanClass.Barbarian, 5);
			sim.PlayerWorldEntity(client)!.Vitals = new EntityVitals { Health = 1000, MaxHealth = 1000, Stamina = 354, MaxStamina = 354 };
			client.Session.EnergyLoopActive = true;
			client.Session.EnergyMax = 14000;
			client.Session.Energy = 11011;

			await new EnergyService(null!, sim, NullLogger.Instance).Dash(client);

			var gain = StatDamageCodec.Parse(Body(client.Sent[1]));
			Assert.Equal(14000u, gain.StatValue);
			Assert.Equal(2989, gain.Delta);
			Assert.Equal(14000u, client.Session.Energy);
		}

		[Fact]
		public async Task Dash_AtFullEnergy_SendsNoEnergyRecord()
		{
			// The 7 captured presses at full energy (e.g. necromancer fr698) answer with the bar, the lock and the cost.
			var sim = TestWorld.Simulation();
			var client = Place(sim, ConanClass.Necromancer, 80);
			sim.PlayerWorldEntity(client)!.Vitals = new EntityVitals { Health = 1000, MaxHealth = 1000, Mana = 6523, MaxMana = 6523 };
			client.Session.EnergyLoopActive = true;
			client.Session.EnergyMax = 9000;
			client.Session.Energy = 9000;

			await new EnergyService(null!, sim, NullLogger.Instance).Dash(client);

			Assert.Equal(3, client.Sent.Count);
			Assert.Equal(SprintBarCodec.Build(9000u), Rpc.Parse(client.Sent[0]).Body.ToArray());
			Assert.Equal(LockTemplateCodec.Build(EnergyService.DashTemplateId, 30f), Rpc.Parse(client.Sent[1]).Body.ToArray());
			var cost = StatDamageCodec.Parse(Body(client.Sent[2]));
			Assert.Equal((uint)CharacterStatId.ManaCurrent, cost.StatId);
			Assert.Equal(-215259, cost.Delta);
		}

		[Theory]
		[InlineData(ConanClass.Barbarian, 297u, 900u)] // exactly 33 %: the gate is "more than"
		[InlineData(ConanClass.Barbarian, 100u, 945u)]
		[InlineData(ConanClass.Necromancer, 1980u, 6000u)]
		public async Task Dash_WithThePoolNotAboveAThird_IsIgnored(ConanClass characterClass, uint current, uint max)
		{
			// Each spell's cost is gated on its pool being more than 33 % full; at or below that, the press is ignored: no
			// energy, no lock, nothing sent. No capture shows a press below the gate (the lowest captured is 72 %).
			var sim = TestWorld.Simulation();
			var client = Place(sim, characterClass, 20);
			var caster = characterClass == ConanClass.Necromancer;
			var entity = sim.PlayerWorldEntity(client)!;
			entity.Vitals = caster
				? new EntityVitals { Health = 1000, MaxHealth = 1000, Mana = current, MaxMana = max }
				: new EntityVitals { Health = 1000, MaxHealth = 1000, Stamina = current, MaxStamina = max };
			client.Session.EnergyLoopActive = true;
			client.Session.EnergyMax = 14000;
			client.Session.Energy = 5000;

			var energy = new EnergyService(null!, sim, NullLogger.Instance);
			await energy.Dash(client);

			Assert.Empty(client.Sent);
			Assert.Equal(5000u, client.Session.Energy);
			Assert.Equal(current, caster ? entity.Vitals.Mana : entity.Vitals.Stamina);

			// No lock started: once the pool is back above a third, the next press is answered.
			if (caster)
				entity.Vitals.Mana = max;
			else
				entity.Vitals.Stamina = max;
			await energy.Dash(client);
			Assert.NotEmpty(client.Sent);
		}

		private static RecordingNetworkClient Place(WorldSimulation sim, ConanClass characterClass, ushort level)
		{
			var client = new RecordingNetworkClient(Player);
			client.Session.Character.Class = characterClass;
			client.Session.Character.Level = level;
			var entity = new WorldEntity(Player, MapId, true, "P", client);
			sim.Players[client] = entity;
			sim.World.Place(entity, MapId, Vector3.Zero, Quaternion.Identity);
			return client;
		}

		// A world IIR goes out as a DispatchPassBlob whose body is [u32 length][record].
		private static byte[] Body(byte[] frame)
		{
			return Rpc.Parse(frame).Body.ToArray()[4..];
		}

		private static void AssertEndsWith(string expectedHex, byte[] frame)
		{
			Assert.Equal(expectedHex, Convert.ToHexStringLower(Body(frame)));
		}

	}
}
