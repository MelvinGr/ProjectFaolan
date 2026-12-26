using System;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Network.Codecs.World;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	// A player's hit on another player, on both players' health bars and regen. Each client takes an attack record's
	// damage off the victim's bar itself, so an absolute health sent beside it is lowered by the same hit twice and the
	// next one lifts the bar back: read in-client as the opponent regenerating mid-fight.
	public class PvpHitTests
	{
		private const uint MapId = 4010;
		private const uint AttackerHandle = 0x01316e68;
		private const uint VictimHandle = 0x01316e71;

		[Fact]
		public async Task ASwingSendsNeitherPlayerAnAbsoluteHealth()
		{
			var h = new Harness();
			var before = h.Victim.Vitals.Health;

			await h.Hit(10, hitInAck: true);

			Assert.Equal(before - 10, h.Victim.Vitals.Health);
			Assert.Equal(0, HealthPins(h.VictimClient));
			Assert.Equal(0, HealthPins(h.AttackerClient));
		}

		// A spell, an area effect or a pet's hit has no attack record, so both bars still need telling.
		[Fact]
		public async Task AHitWithNoAttackRecordPinsBothBars()
		{
			var h = new Harness();

			await h.Hit(10, hitInAck: false);

			Assert.Equal(1, HealthPins(h.VictimClient));
			Assert.Equal(1, HealthPins(h.AttackerClient));
		}

		[Theory]
		[InlineData(true)]
		[InlineData(false)]
		public async Task AnyHitPutsBothPlayersOnTheInCombatRates(bool hitInAck)
		{
			var h = new Harness();

			await h.Hit(10, hitInAck);

			Assert.True(h.Victim.InCombatWithin(RegenRates.CombatSeconds));
			Assert.True(h.Attacker.InCombatWithin(RegenRates.CombatSeconds));
		}

		// Retail's caster is back on the full regen rate 5 s after their last hit, however long the bleed goes on.
		[Fact]
		public async Task ABleedFromAnotherPlayerKeepsOnlyTheVictimInCombat()
		{
			var h = new Harness();
			h.Bleed(AttackerHandle, -5);

			await h.Parts.BuffTicks.TickDots(new Zone(MapId));

			Assert.True(h.Victim.InCombatWithin(RegenRates.CombatSeconds));
			Assert.False(h.Attacker.InCombatWithin(RegenRates.CombatSeconds));
		}

		// A heal over time, or a cost a player's own spell puts on them, is nobody's hit.
		[Theory]
		[InlineData(AttackerHandle, 5)]
		[InlineData(VictimHandle, -5)]
		public async Task AHealOrOnesOwnTickStartsNoCombat(uint caster, int delta)
		{
			var h = new Harness();
			h.Bleed(caster, delta);

			await h.Parts.BuffTicks.TickDots(new Zone(MapId));

			Assert.False(h.Victim.InCombatWithin(RegenRates.CombatSeconds));
			Assert.False(h.Attacker.InCombatWithin(RegenRates.CombatSeconds));
		}

		// The stat updates naming the victim among what a client was sent.
		private static int HealthPins(RecordingNetworkClient client)
		{
			var opcode = BitConverter.GetBytes(StatUpdateCodec.Opcode).Reverse().ToArray();
			return client.Sent.Count(p => p.AsSpan().IndexOf(opcode) >= 0);
		}

		private sealed class Harness
		{
			private readonly CombatService _combat;

			public Harness()
			{
				Parts = TestWorld.Build();
				Parts.Sim.BindOutbound(new RecordingWorldOutbound());
				(AttackerClient, Attacker) = Place(AttackerHandle);
				(VictimClient, Victim) = Place(VictimHandle);
				_combat = new CombatService(Parts.Sim, null!, null!, null!, null!, NullLogger.Instance, null!, null!, null!, null!, TestWorld.Broadcaster(Parts.Sim), null!, null!,
					Parts.BuffTicks, null!, null!, false);
			}

			public TestWorld.WorldParts Parts { get; }
			public RecordingNetworkClient AttackerClient { get; }
			public RecordingNetworkClient VictimClient { get; }
			public WorldEntity Attacker { get; }
			public WorldEntity Victim { get; }

			public Task Hit(int damage, bool hitInAck)
			{
				return _combat.ApplyPlayerDamage(AttackerClient, Victim, damage, "test", null, hitInAck);
			}

			public void Bleed(uint caster, int delta)
			{
				var applied = DateTimeOffset.UtcNow.AddSeconds(-5);
				Victim.ActiveBuffs[0x100] = new ActiveBuff(0x100, caster, applied, 30f) { DotDelta = delta, DotIntervalMs = 1000, LastDotTick = applied };
			}

			private (RecordingNetworkClient, WorldEntity) Place(uint handle)
			{
				var client = new RecordingNetworkClient(handle);
				var entity = new WorldEntity(handle, MapId, true, $"P{handle:x8}", client);
				entity.Vitals = EntityVitals.FromCharacter(client.Session.Character);
				Parts.Sim.Players[client] = entity;
				Parts.World.Place(entity, MapId, Vector3.Zero, Quaternion.Identity);
				return (client, entity);
			}
		}
	}
}
