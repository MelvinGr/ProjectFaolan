using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Network.Constants;
using Faolan.Importer.Captures;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Faolan.Tests
{
	// A real captured ApplySpell (0x2000 / 0x6B87E316) must yield the cast spell id (0x3dfa48 = 4061768) and
	// catalog it in Spells if absent.
	public class CaptureSpellImporterTests
	{
		// ApplySpell packet from NecroL80_mage-necromancer_login_kingconanscastle (spell id 0x3dfa48).
		private const string ApplySpellHex =
			"000000731bd646d2000000170a070d13ce71b11056120a0d47c1676c10d4cb8b402000000000506b87e3160000c3500802e5d400003dfa48000000c3500802e5d400000000000000000000000100010000000100000000003dfa480000005000000000000000000000000000000050000000001534b945";

		// A real-format DispatchLearnSpell grant: GameCharAgent 0xa9ecb95d -> GameCharInterface 0x8b87f791
		// (receiver instance = DemoL80's character id 0x110099bd), body = [u32 spellId 0x4213cd]. Framing matches
		// TsharkCaptureReader.Rebuild; the CRC is a placeholder (Rpc.Parse does not enforce the CRC, and the importer
		// filters on opcode/class-pair/body only).
		private const string LearnSpellHex = "0000002400000000000000180a070d5db9eca9105a120b0d91f7878b10bdb3828801200a004213cd";

		private const uint DemoL80Id = 0x110099bd;

		[Fact]
		public async Task ImportLearnedSpells_SeedsTargetedCharacterOnly()
		{
			var dbPath = Path.Combine(Path.GetTempPath(), $"faolan-learn-{Guid.NewGuid():N}.db");
			try
			{
				var packet = Convert.FromHexString(LearnSpellHex);

				await using (var db = NewContext(dbPath))
				{
					await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
					TestDb.SeedWorld(db);

					// CharacterSpell.SpellId FKs Spells - the granted spell must be in the catalog (in production the
					// scrape/cast modules populate it; uncataloged grants are skipped, not seeded).
					db.Spells.Add(new Spell
					{
						Id = 0x4213cd,
						Name = ""
					});
					await db.SaveChangesAsync(TestContext.Current.CancellationToken);
					// DemoL80 is the grant's target; the other character must not receive the spell.
					db.Characters.Add(new Character
					{
						Id = DemoL80Id,
						Name = "DemoL80",
						AccountId = 1,
						RealmId = 1,
						Class = ConanClass.Barbarian,
						Race = Race.Cimmerian
					});
					db.Characters.Add(new Character
					{
						Id = 0xDEAD,
						Name = "Other",
						AccountId = 1,
						RealmId = 1,
						Class = ConanClass.Barbarian,
						Race = Race.Cimmerian
					});
					await db.SaveChangesAsync(TestContext.Current.CancellationToken);

					var (characters, inserted) = await CaptureSpellImporter.ImportLearnedSpellsAsync(db, [packet]);
					Assert.Equal(1, characters);
					Assert.Equal(1, inserted);
				}

				await using (var db = NewContext(dbPath))
				{
					Assert.Equal([0x4213cdu], await db.CharacterSpells.Where(s => s.CharacterId == DemoL80Id).Select(s => s.SpellId).ToListAsync(TestContext.Current.CancellationToken));
					Assert.Empty(db.CharacterSpells.Where(s => s.CharacterId == 0xDEAD));
				}

				// Idempotent: a second import of the same grant adds nothing.
				await using (var db = NewContext(dbPath))
				{
					var (_, inserted) = await CaptureSpellImporter.ImportLearnedSpellsAsync(db, [packet]);
					Assert.Equal(0, inserted);
				}
			}
			finally
			{
				TestDb.Delete(dbPath);
			}
		}

		[Fact]
		public async Task ImportLearnedSpells_SkipsCharactersNotInDb()
		{
			var dbPath = Path.Combine(Path.GetTempPath(), $"faolan-learn-{Guid.NewGuid():N}.db");
			try
			{
				await using var db = NewContext(dbPath);
				await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken); // no characters seeded
				var (characters, inserted) = await CaptureSpellImporter.ImportLearnedSpellsAsync(db, [Convert.FromHexString(LearnSpellHex)]);
				Assert.Equal(0, characters);
				Assert.Equal(0, inserted);
			}
			finally
			{
				TestDb.Delete(dbPath);
			}
		}

		[Fact]
		public async Task Import_CatalogsCastSpellId()
		{
			var dbPath = Path.Combine(Path.GetTempPath(), $"faolan-spell-{Guid.NewGuid():N}.db");
			try
			{
				var packet = Convert.FromHexString(ApplySpellHex);

				await using (var db = NewContext(dbPath))
				{
					await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
					var (seen, inserted) = await CaptureSpellImporter.ImportAsync(db, [packet]);
					Assert.Equal(1, seen);
					Assert.Equal(1, inserted);
				}

				await using (var db = NewContext(dbPath))
				{
					var spell = await db.Spells.FindAsync([4061768u], TestContext.Current.CancellationToken); // 0x3dfa48
					Assert.NotNull(spell);
				}
			}
			finally
			{
				TestDb.Delete(dbPath);
			}
		}

		// The create captures that run on to level 5 grant the race's dance after the ding, so one dance arrives under
		// several classes (Dance: Cimmerian under a Barbarian and a Ranger). That once became a class-0 "generic" row,
		// which CK_ClassSpell_Class rejects. A spell two classes share is one row per class; a race dance and a grant
		// from a capture that names no class are held out and counted.
		[Fact]
		public async Task ImportClassSpells_StoresOneRowPerCapturedClass_AndHoldsOutRaceDancesAndUnattributedGrants()
		{
			const uint shared = 0x125D9B;
			const uint necroOnly = 0x42CA77;
			const uint unattributedOnly = 0x3006FF;
			var cimmerianDance = StartingData.RaceDance[Race.Cimmerian];

			var dbPath = Path.Combine(Path.GetTempPath(), $"faolan-classspell-{Guid.NewGuid():N}.db");
			try
			{
				(uint?, IReadOnlyCollection<uint>)[] grants =
				[
					((uint)ConanClass.Barbarian, [shared, cimmerianDance]),
					((uint)ConanClass.Ranger, [shared, cimmerianDance]),
					((uint)ConanClass.Necromancer, [necroOnly]),
					(null, [necroOnly, unattributedOnly])
				];

				await using (var db = NewContext(dbPath))
				{
					await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
					var harvest = await CaptureSpellImporter.ImportClassSpellsAsync(db, grants);

					Assert.Equal(new CaptureSpellImporter.ClassSpellHarvest(2, 3, 1, 1), harvest);
				}

				await using (var db = NewContext(dbPath))
				{
					var rows = await db.ClassSpells.OrderBy(r => r.SpellId).ThenBy(r => r.Class).Select(r => new { r.Class, r.SpellId })
						.ToListAsync(TestContext.Current.CancellationToken);

					Assert.Equal(
						[(ConanClass.Barbarian, shared), (ConanClass.Ranger, shared), (ConanClass.Necromancer, necroOnly)],
						rows.Select(r => (r.Class, r.SpellId)).OrderBy(r => r.SpellId).ThenBy(r => r.Class).ToList());

					// Idempotent: a second run adds nothing.
					Assert.Equal(0, (await CaptureSpellImporter.ImportClassSpellsAsync(db, grants)).Inserted);
				}
			}
			finally
			{
				TestDb.Delete(dbPath);
			}
		}

		private static DatabaseContext NewContext(string path)
		{
			var options = TestDb.Options(path);
			return new DatabaseContext(options);
		}
	}
}
