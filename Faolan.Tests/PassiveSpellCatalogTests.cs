using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.GameServer.Combat;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Faolan.Tests
{
	// The passive rule and Ring of Fire's modifiers on the shipped catalog rows, not on hand-made spells: the catalog
	// states a recast on Ring of Fire (6000), which a rule built from a hand-made row never met.
	public class PassiveSpellCatalogTests
	{
		private const uint CharacterId = 9;
		private const uint RingOfFire = 4282304;
		private const uint WavesOfFlameRank4 = 1148662;

		// Ring of Fire's five feat ranks, wire ids.
		private static readonly IReadOnlySet<uint> AllFiveRanks = Enumerable.Range(0, 5).Select(i => 1100600u + (uint)i).ToHashSet();

		// Every feat-taught passive that states modifiers and a recast: each row is gated on its feat's trained rank,
		// so each applies from being known.
		[Theory]
		[InlineData(RingOfFire)]
		[InlineData(4282311u)] // Chilling Breath
		[InlineData(4281215u)] // Enslaving Fire
		[InlineData(4282312u)] // Funeral Rites
		public async Task AKnownPassive_WithARecast_IsPassive(uint spellId)
		{
			await WithCaster([spellId], async repo =>
			{
				var spell = (await repo.GetSpell(spellId))!;
				Assert.True(spell.RecastCentiseconds > 0);

				Assert.Equal([spellId], await new PassiveSpells(repo, repo).KnownBy(CharacterId));
			});
		}

		// Storm Blood is a castable buff: knowing it is not having it up.
		[Fact]
		public async Task AKnownCastableBuff_IsNotPassive()
		{
			await WithCaster([3074161], async repo => Assert.Empty(await new PassiveSpells(repo, repo).KnownBy(CharacterId)));
		}

		// A fully trained Ring of Fire takes Rank 4's 10 s cast at 1 s ticks to 5 s at 0.5 s.
		[Fact]
		public async Task RingOfFire_AllFiveRanks_HalveRankFoursChannel()
		{
			await WithCaster([RingOfFire], async repo =>
			{
				var spell = (await repo.GetSpell(WavesOfFlameRank4))!;
				var modifiers = await new SpellModifierService(repo, repo, new PassiveSpells(repo, repo)).For(CharacterId, [], WavesOfFlameRank4, AllFiveRanks);

				Assert.Equal((10000, 1000), (spell.CastTime, (int)spell.ChannelingIntervalMs));
				Assert.Equal(5000, modifiers.Apply(spell.CastTime, CharacterStatId.CastingTimeSeconds));
				Assert.Equal(500, modifiers.Apply((int)spell.ChannelingIntervalMs, CharacterStatId.ChannelingInterval));
			});
		}

		// Knowing Ring of Fire picks Rank 4's 8 m cone, and not knowing it the 5 m one.
		[Theory]
		[InlineData(true, 8)]
		[InlineData(false, 5)]
		public async Task RingOfFire_Known_PicksTheWiderCone(bool known, uint radius)
		{
			await WithCaster(known ? [RingOfFire] : [], async repo =>
			{
				var areas = new SpellAreaCatalog(repo);
				var runs = new List<(SpellAreaEffect, IReadOnlyList<Faolan.Core.Rdb.ItemTemplateStatModifiers.Criterion>)>();
				foreach (var area in await areas.InstantAreas(WavesOfFlameRank4))
					runs.Add((area, await areas.CriteriaFor(area)));

				var running = await new PassiveSpells(repo, repo).KnownBy(CharacterId);
				var cones = CastService.ChannelledAreas(CastService.AreasThatHold(runs, running.Contains, _ => false, AllFiveRanks.Contains, _ => null));

				Assert.Equal(radius, Assert.Single(cones).RadiusMetres);
			});
		}

		// A writable copy of the shipped fixture with one character who knows `known`.
		private static async Task WithCaster(uint[] known, Func<DatabaseRepository, Task> assert)
		{
			var path = Path.Combine(Path.GetTempPath(), $"faolan-passives-{Guid.NewGuid():N}.db");
			File.Copy(TestDb.GameDatabase, path);
			try
			{
				var options = TestDb.Options(path);
				await using (var ctx = new DatabaseContext(options))
				{
					var realm = await ctx.Realms.Select(r => r.Id).FirstAsync(TestContext.Current.CancellationToken);
					var account = await ctx.Accounts.Select(a => a.Id).FirstAsync(TestContext.Current.CancellationToken);
					ctx.Characters.Add(new Character
					{
						Id = CharacterId, Name = "Passivetest", Class = ConanClass.Demonologist, Level = 80, Race = Race.Stygian,
						Sex = Sex.Female, RealmId = realm, AccountId = account
					});
					foreach (var spellId in known)
						ctx.CharacterSpells.Add(new CharacterSpell { CharacterId = CharacterId, SpellId = spellId });

					await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
				}

				await assert(new DatabaseRepository(new TestDb.ContextFactory(options)));
			}
			finally
			{
				TestDb.Delete(path);
			}
		}
	}
}
