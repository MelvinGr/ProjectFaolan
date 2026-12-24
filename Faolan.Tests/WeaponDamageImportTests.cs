using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Faolan.Core.Cli;
using Faolan.Core.Database;
using Faolan.Core.Extensions;
using Faolan.Core.Rdb;
using Faolan.Importer.Rdb;
using Faolan.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     Every weapon in the seed carries the damage its client template states. A weapon without it is not refused
	///     anywhere: its swings and shots silently fall back to a level placeholder.
	/// </summary>
	/// <remarks>
	///     When one of these fails after an import that brought new items, run <c>--only rdb-items</c> and regenerate
	///     <c>faolan.sql</c> (<c>--report sql-seed</c>).
	/// </remarks>
	public class WeaponDamageImportTests
	{
		private const uint ItemTemplateType = 1000020;
		private const int RdbIdHeaderLength = 12;

		// Search categories every item of which is a weapon with damage: the melee classes, bow, crossbow, thrown, and the
		// one-off categories the creature weapons sit in.
		private static readonly uint[] WeaponCategories =
			[30011, 30012, 30013, 30014, 30015, 30016, 30017, 30018, 30019, 30044, 30056, 30057, 30058, 30059, 30060, 30062, 30063, 30068];

		// `Plantmonster3`: a creature prop filed as a bow whose template has neither damage field.
		private static readonly uint[] StatesNoDamage = [4578067];

		[Fact]
		public void EveryWeapon_HasDamage()
		{
			using var db = new DatabaseContext(TestDb.ReadOnly(TestPaths.FaolanDb));
			var weapons = db.Items.Where(i => WeaponCategories.Contains((uint)i.SearchCategory!)).Select(i => new { i.Id, i.Name, i.MinDamage, i.MaxDamage }).ToList();

			Assert.True(weapons.Count > 500, $"only {weapons.Count} weapons in the seed");
			Report(weapons.Where(w => !StatesNoDamage.Contains(w.Id) && !(w.MinDamage > 0 && w.MinDamage <= w.MaxDamage))
				.Select(w => $"{w.Id} \"{w.Name}\": {w.MinDamage?.ToString() ?? "none"}..{w.MaxDamage?.ToString() ?? "none"}").ToList(), weapons.Count);
		}

		/// <summary>
		///     The seed's damage against the client's own templates, for every item and not only the known weapon categories,
		///     so a weapon filed somewhere new is caught too.
		/// </summary>
		/// <remarks>
		///     The template is read here by a plain search for the two adjacent fields rather than through the importer's
		///     property-run parser, so a template that parser misreads fails instead of agreeing with itself.
		/// </remarks>
		[Fact]
		public void EveryWeapon_MatchesItsClientTemplate()
		{
			var rdbDir = FaolanCommandLine.Build().ContentRdbDir;
			Assert.SkipWhen(string.IsNullOrEmpty(rdbDir) || !File.Exists(Path.Combine(rdbDir, "le.idx")), "needs the client RDB (Content:RdbDir)");

			using var db = new DatabaseContext(TestDb.ReadOnly(TestPaths.FaolanDb));
			using var rdb = new RdbReader(rdbDir!);
			var weapons = 0;
			var wrong = new List<string>();
			foreach (var item in db.Items.AsNoTracking().Select(i => new { i.Id, i.Name, i.Key, i.MinDamage, i.MaxDamage }).ToList())
			{
				// A record only the CDN holds is out of reach of a test, and a wrong key does not give back the item's own id.
				if (!rdb.TryGet(ItemTemplateType, item.Id, out var entry) || entry.Size == 0 || !rdb.CanRead(entry))
					continue;

				byte[] template;
				try
				{
					template = rdb.ReadDecrypted(entry, [item.Key.Key1, item.Key.Key2, item.Key.Key3, item.Key.Key4]);
				}
				catch (Exception)
				{
					continue;
				}

				if (StatedDamage(template) is not var (min, max))
					continue;

				weapons++;
				if (item.MinDamage != min || item.MaxDamage != max)
					wrong.Add($"{item.Id} \"{item.Name}\": template {min}..{max}, imported {item.MinDamage?.ToString() ?? "none"}..{item.MaxDamage?.ToString() ?? "none"}");
			}

			Assert.True(weapons > 500, $"only {weapons} weapon templates could be read");
			Report(wrong, weapons);
		}

		[Theory]
		[InlineData(819u, 5733u, 819, 5733)] // Retributive Skewed Bow 3720408
		[InlineData(8003u, 1143u, 1143, 8003)] // Deflex Bow 3720606, whose template has the two swapped
		public void TemplateDamage_IsReadLowToHigh(uint field286, uint field285, int min, int max)
		{
			Assert.True(RdbItemImporter.TryReadWeaponDamage(PropertyTable((294, 200), (287, 2000), (286, field286), (285, field285), (211, 100)), out var readMin, out var readMax));
			Assert.Equal((min, max), (readMin, readMax));
		}

		[Fact]
		public void TemplateWithoutBothFields_IsNotAWeapon()
		{
			Assert.False(RdbItemImporter.TryReadWeaponDamage(PropertyTable((294, 200), (286, 819), (211, 100)), out _, out _));
			Assert.False(RdbItemImporter.TryReadWeaponDamage(PropertyTable((294, 200), (286, 0), (285, 0), (211, 100)), out _, out _));
		}

		// [286][value][285][value], both non-zero: no weapon template has another field between the two.
		private static (int Min, int Max)? StatedDamage(byte[] template)
		{
			for (var at = RdbIdHeaderLength; at + 16 <= template.Length; at += 4)
			{
				if (template.ReadU32Le(at) != 286 || template.ReadU32Le(at + 8) != 285)
					continue;

				var (a, b) = ((int)template.ReadU32Le(at + 4), (int)template.ReadU32Le(at + 12));
				if (a > 0 && b > 0)
					return (Math.Min(a, b), Math.Max(a, b));
			}

			return null;
		}

		private static byte[] PropertyTable(params (uint Field, uint Value)[] fields)
		{
			var body = new byte[fields.Length * 8];
			for (var i = 0; i < fields.Length; i++)
			{
				body.WriteU32Le(i * 8, fields[i].Field);
				body.WriteU32Le(i * 8 + 4, fields[i].Value);
			}

			return body;
		}

		private static void Report(List<string> wrong, int weapons)
		{
			Assert.True(wrong.Count == 0, $"{wrong.Count} of {weapons} weapons do not carry their template's damage (run --only rdb-items, then --report sql-seed):\n  "
			                              + string.Join("\n  ", wrong.Take(20)));
		}
	}
}
