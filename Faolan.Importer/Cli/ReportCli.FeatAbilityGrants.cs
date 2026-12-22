using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Enums;
using Faolan.Importer.Rdb;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Importer.Cli
{
	// `--report feat-ability-grants`: the level each class is granted each special ability at, read from the client
	// alone, beside the `ClassAbilities` level we ship.
	//
	// The chain is the client's own: a FEATCLASS row (RDB 1000043) auto-trains a feat for a class at a level; the
	// feat's template carries a kind-53182 `SpecialAbility` element whose key-77 Hash is the ability's tag; and a
	// 0x2052 grant carries that same tag as `Ability.Data0`. So `Hide In Shadows Skill` (V3SM) auto-trained at
	// Barbarian 5 / Necromancer 10 / Guardian 18 says when each class receives Hide.
	//
	// `RdbFeatImporter.DeriveClassAbilityLevels` writes this; the report prints the whole table, marks every row that
	// disagrees with the shipped one, and lists the abilities a class's feats grant that it has no row for.
	public static partial class ReportCli
	{
		private static async Task<int> FeatAbilityGrants(string rdbDir)
		{
			await using var db = OpenDb();
			using var rdb = OpenRdb(rdbDir);

			var derived = await RdbFeatImporter.ClassAbilityLevels(db, rdb);
			var abilities = await db.Abilities.AsNoTracking().ToListAsync();
			var byTag = abilities.Where(a => a.Data0 != 0).GroupBy(a => a.Data0).ToDictionary(g => g.Key, g => g.ToList());
			var shipped = await db.ClassAbilities.AsNoTracking().ToDictionaryAsync(ca => (ca.Class, ca.AbilityId), ca => ca.Level);
			var names = abilities.ToDictionary(a => a.Id, a => a.Name);

			Console.WriteLine($"{derived.Count} (class, ability) pairs from auto-trained feats; {derived.Select(d => d.Key.Tag).Distinct().Count()} distinct tags,"
			                  + $" {derived.Select(d => d.Key.Tag).Distinct().Count(byTag.ContainsKey)} of them on a cataloged ability.");

			var differ = 0;
			var missing = 0;
			foreach (var ((cls, tag), level) in derived.OrderBy(d => d.Key.Class.ToString()).ThenBy(d => d.Value))
			{
				var tagText = TagText(tag);
				if (!byTag.TryGetValue(tag, out var matches))
				{
					Console.WriteLine($"  {cls,-14} L{level,-3} {tagText}  (no cataloged ability carries this tag)");
					continue;
				}

				foreach (var ability in matches)
				{
					var have = shipped.TryGetValue((cls, ability.Id), out var l) ? l : (byte?)null;
					var mark = have == null ? "MISSING" : have == level ? "" : $"DIFFERS (ships {have})";
					if (have == null)
						missing++;
					else if (have != level)
						differ++;

					Console.WriteLine($"  {cls,-14} L{level,-3} {tagText}  {ability.Id,-9} {names[ability.Id],-34} {mark}");
				}
			}

			Console.WriteLine($"{differ} shipped level(s) differ from the client's schedule, {missing} granted ability(ies) have no row.");
			return 0;
		}

		private static string TagText(uint tag)
		{
			Span<char> chars = stackalloc char[4];
			for (var i = 0; i < 4; i++)
			{
				var b = (char)((tag >> (24 - (8 * i))) & 0xFF);
				chars[i] = char.IsAsciiLetterOrDigit(b) ? b : '?';
			}

			return new string(chars);
		}
	}
}
