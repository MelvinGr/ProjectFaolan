using System;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Repositories;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Faolan.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	// The rank-ladder half of BuffService.ApplySpell, driven through the real service over the shipped catalog: the
	// Incinerate ladder (1148652) is gated on operator 94, which reads the caster's own stacks on the mob, and a
	// landing rung ends only rungs that were up when the landing began.
	public class RankLadderCasterTests
	{
		private const uint MapId = 4010; // Tortage Beach
		private const uint PlayerHandle = 0x01316e68;
		private const uint OtherHandle = 0x01316e70; // a second Demonologist
		private const uint MobHandle = 0x01400001;

		private const uint FiresOfGehenna1 = 1148653; // castable; effect spell Incinerate (1), chains the ladder 1148652
		private const uint Stack1 = 1148647, Stack2 = 1148648, Stack3 = 1148649, Stack4 = 1148650;

		private const uint WeakenedProtection = 3803427; // chains 3803428 (1 s) and, ungated by 91, 3803449
		private const uint WeakenedProtectionShort = 3803428;

		// Another player's stack is theirs: retail lands a fresh caster's stack 1 beside it and leaves it up
		// (Spicytruffle_mage-demonologist_login_level80_a fr54235, the other stack 5 up until fr54388).
		[Fact]
		public async Task AnotherCastersStack_StaysUp_AndMineStartsAtOne()
		{
			var (buffs, client, mob) = Harness();
			Carry(mob, Stack4, OtherHandle);

			await buffs.ApplySpell(client, MobHandle, PlayerHandle, FiresOfGehenna1 << 8);

			Assert.Equal(OtherHandle, mob.ActiveBuffs[Stack4 << 8].CasterHandle);
			Assert.Equal(PlayerHandle, mob.ActiveBuffs[Stack1 << 8].CasterHandle);
			Assert.Equal([Stack1, Stack4], Rungs(mob));
		}

		// One stack per cast, and only the current one stays: my stack 2 goes to 3, with no stray stack 1 from the
		// castable's own effect spell (xxx_mage-demo_login_play_beach-to-enter-tortage_city fr4783: end (2), apply (3)).
		[Fact]
		public async Task MyStack_ClimbsByOne_WithNoStrayFirstStack()
		{
			var (buffs, client, mob) = Harness();
			Carry(mob, Stack2, PlayerHandle);

			await buffs.ApplySpell(client, MobHandle, PlayerHandle, FiresOfGehenna1 << 8);

			Assert.Equal([Stack3], Rungs(mob));
		}

		// A fresh mob takes stack 1, once.
		[Fact]
		public async Task AFreshMob_TakesTheFirstStack()
		{
			var (buffs, client, mob) = Harness();

			await buffs.ApplySpell(client, MobHandle, PlayerHandle, FiresOfGehenna1 << 8);

			Assert.Equal([Stack1], Rungs(mob));
		}

		// Weakened Protection's two edges into 3803428 and 3803449 form one ladder, and the walk lands both. The rung
		// landing second must not end 3803428, which the same walk has just put up: retail lets it run its full 1 s.
		[Fact]
		public async Task ARungThisWalkLanded_IsNotEndedByTheNext()
		{
			var (buffs, client, mob) = Harness();

			await buffs.ApplySpell(client, MobHandle, PlayerHandle, WeakenedProtection << 8);

			Assert.Contains(WeakenedProtectionShort << 8, mob.ActiveBuffs.Keys);
		}

		private static uint[] Rungs(WorldEntity mob)
		{
			return mob.ActiveBuffs.Keys.Select(k => k >> 8).Where(b => b is >= Stack1 and <= 1148651).Order().ToArray();
		}

		private static void Carry(WorldEntity mob, uint spellBase, uint caster)
		{
			mob.ActiveBuffs[spellBase << 8] = new ActiveBuff(spellBase << 8, caster, DateTimeOffset.UtcNow, 9);
		}

		private static (BuffService Buffs, RecordingNetworkClient Client, WorldEntity Mob) Harness()
		{
			var repo = new DatabaseRepository(new Factory(TestDb.ReadOnly(TestDb.GameDatabase)));
			var areas = new SpellAreaCatalog(repo);
			var parts = TestWorld.Build(repo, spellAreas: areas);
			var sim = parts.Sim;
			sim.BindOutbound(new RecordingWorldOutbound());

			var client = new RecordingNetworkClient(PlayerHandle);
			var player = new WorldEntity(PlayerHandle, MapId, true, "Caster", client);
			sim.Players[client] = player;
			sim.World.Place(player, MapId, Vector3.Zero, Quaternion.Identity);

			var mob = new WorldEntity(MobHandle, MapId, false, "Rotted Corpse", null!);
			sim.World.Place(mob, MapId, Vector3.Zero, Quaternion.Identity);

			var buffs = new BuffService(repo, repo, repo, sim, TestWorld.Broadcaster(sim, repo), areas, new SpellPoolEffects(repo, NullLogger.Instance),
				new BuffStatEffects(repo, NullLogger.Instance), parts.BuffTicks, new SpellThreatService(repo, NullLogger.Instance), NullLogger.Instance);
			return (buffs, client, mob);
		}

		private sealed class Factory(DbContextOptions<DatabaseContext> options) : IDbContextFactory<DatabaseContext>
		{
			public DatabaseContext CreateDbContext()
			{
				return new DatabaseContext(options);
			}

			public Task<DatabaseContext> CreateDbContextAsync(CancellationToken ct = default)
			{
				return Task.FromResult(new DatabaseContext(options));
			}
		}
	}
}
