using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.GameServer.Combat;
using Faolan.GameServer.World;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Faolan.Tests
{
	// The NPCs retail captures casting a damage spell (a Magic:Attack pair from an NPC handle), beyond the Flesheater:
	// the pure casters stand off at range and never swing, the mixed ones close in and cast between swings.
	public class CreatureCasterTests
	{
		private const uint Darkwitch = 14400;
		private const uint HeadPoacher = 4887;

		// The catalog repeats each spell's range, cast time and recast so a kit needs no database to build. This holds
		// the copies to the shipped rows.
		[Fact]
		public async Task EveryCatalogCast_StatesItsSpellsOwnRangeCastTimeAndRecast()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));
			var ids = CreatureKits.AllCasts.Select(c => c.SpellBaseId).ToList();
			var spells = await db.Spells.Where(s => ids.Contains(s.Id)).ToDictionaryAsync(s => s.Id, TestContext.Current.CancellationToken);

			// The client gives these no name, so the catalog has no row for them: a boss's opening effect, the Zodiac's storm mark and the wolf's shape.
			uint[] nameless = [4472525, 4842703, 4842705, 4842726, 4995352];
			Assert.All(nameless, id => Assert.DoesNotContain(id, spells.Keys));

			foreach (var cast in CreatureKits.AllCasts.Where(c => !nameless.Contains(c.SpellBaseId)))
			{
				var spell = spells[cast.SpellBaseId];
				Assert.Equal(spell.Range, cast.Range);
				Assert.Equal(spell.CastTime, cast.ActivationCentiseconds * 10u);
				Assert.Equal(spell.RecastCentiseconds / 100.0, cast.RecastSeconds);
			}
		}

		[Theory]
		[InlineData(14400u, true)] // Darkwitch of Acheron
		[InlineData(9320u, true)] // Slave of Acheron
		[InlineData(14390u, true)] // Bat Pict Shaman Apprentice
		[InlineData(14399u, true)] // Heretic of Acheron
		[InlineData(8381u, false)] // Panther Pict Shaman
		[InlineData(14051u, false)] // Bat Pict Shaman
		[InlineData(4887u, false)] // Head Poacher
		public void EveryCapturedCaster_HasAKit(uint template, bool standOff)
		{
			var kit = CreatureKits.For(template);

			Assert.NotNull(kit);
			Assert.NotEmpty(kit.Casts);
			Assert.Equal(standOff, kit.StandOff);
			Assert.False(kit.Rooted);
		}

		[Fact]
		public void APureCaster_StopsAtCastRange_AndNeverSwings()
		{
			var (world, npc, player) = Fight(Darkwitch, playerDistance: 30f);

			var effects = Enumerable.Range(0, 60).SelectMany(_ => world.Tick(0.25)).ToList();

			Assert.Contains(effects, e => e.Type == WorldTickEffectType.NpcCastAttackBegin);
			Assert.Contains(effects, e => e.Type == WorldTickEffectType.NpcCastAttackComplete);
			Assert.DoesNotContain(effects, e => e.Type == WorldTickEffectType.NpcAttack);
			// It walked in, but only to its cast range, never into contact.
			Assert.InRange(Vector3.Distance(npc.Position, player.Position), 10f, 17f + 1f);
		}

		[Fact]
		public void APureCaster_ChainsFlamestrike_WithAFlameburstBetween()
		{
			var (world, _, _) = Fight(Darkwitch, playerDistance: 10f);

			var begins = Enumerable.Range(0, 60).SelectMany(_ => world.Tick(0.5))
				.Where(e => e.Type == WorldTickEffectType.NpcCastAttackBegin)
				.Select(e => e.Entity.CastInFlight?.Cast.SpellBaseId ?? 0)
				.ToList();

			// Flameburst opens (both ready, it has waited longest by list order), then Flamestrike back to back, with a
			// Flameburst again once its 7 s cycle has run. Thirty seconds holds a dozen casts.
			Assert.InRange(begins.Count, 10, 16);
			Assert.Contains(CreatureKits.Flamestrike.SpellBaseId, begins);
			Assert.Contains(CreatureKits.Flameburst.SpellBaseId, begins);
			Assert.True(begins.Count(id => id == CreatureKits.Flamestrike.SpellBaseId) > begins.Count(id => id == CreatureKits.Flameburst.SpellBaseId));
		}

		[Fact]
		public void AMixedCaster_CastsThenSwings_AndWaitsItsGapBeforeCastingAgain()
		{
			var (world, _, _) = Fight(HeadPoacher, playerDistance: 2f);

			var timeline = Enumerable.Range(1, 40)
				.SelectMany(i => world.Tick(0.5).Select(e => (At: i * 0.5, e.Type)))
				.ToList();

			var begins = timeline.Where(t => t.Type == WorldTickEffectType.NpcCastAttackBegin).Select(t => t.At).ToList();
			Assert.Equal([0.5, 9.5, 18.5], begins);
			Assert.Contains(timeline, t => t.Type == WorldTickEffectType.NpcAttack && t.At > 2.0 && t.At < 9.5);
			// It does not swing while it is casting.
			Assert.DoesNotContain(timeline, t => t.Type == WorldTickEffectType.NpcAttack && t.At <= 2.0);
		}

		[Fact]
		public void ACaster_WhoseTargetRunsOutOfRange_CallsTheCastOff()
		{
			var (world, _, player) = Fight(Darkwitch, playerDistance: 10f);
			world.Tick(0.25);

			player.Position = new Vector3(60, 0, 0);
			var effects = world.Tick(0.25);

			Assert.Contains(effects, e => e.Type == WorldTickEffectType.NpcCastAttackAbort && e.Target == player);
		}

		private static (WorldState World, WorldEntity Npc, WorldEntity Player) Fight(uint template, float playerDistance)
		{
			var world = new WorldState();
			var zone = world.ZoneFor(4010);
			var npc = WorldEntity.ForNpc(1, 4010, Vector3.Zero, Quaternion.Identity, "Caster", EntityVitals.FromMax(500, 0, 500), template);
			npc.Hostile = true;
			npc.SightRange = 40f;
			zone.Add(npc);
			var player = new WorldEntity(2, 4010, true, "P2", null!)
			{
				Position = new Vector3(playerDistance, 0, 0),
				Vitals = EntityVitals.FromMax(100, 0, 100)
			};
			zone.Add(player);
			return (world, npc, player);
		}
	}
}
