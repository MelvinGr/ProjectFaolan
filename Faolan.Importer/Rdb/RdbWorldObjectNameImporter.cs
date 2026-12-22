using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Enums;
using Faolan.Core.Rdb;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Importer.Rdb
{
	/// <summary>
	///     Names each world object that carries a remote-format display reference from the English LDB text that
	///     reference points at, which is the name the client shows.
	/// </summary>
	/// <remarks>
	///     <para>
	///         The capture's own name field is not that name on these objects. Retail fills it with a leftover item or
	///         template name that changes from one capture to the next (a Kaphil Bloom has arrived named
	///         <c>NPC_Stygia_silk_cloth_belt_(A0003/A0108) using (A0001/A0106)</c> in one capture and correctly in
	///         another), so the <c>world-objects</c> harvest stores whichever capture it read last. The display reference
	///         is part of the row's derived id and never varies for one object; the client renders it, never the name
	///         field.
	///     </para>
	///     <para>
	///         Only <see cref="InnerElementKind.RemoteFormat" /> references into the item-name category
	///         (<see cref="LdbStringIndex.ItemNameCategory" />) are named here: that table ships in plain text, one
	///         string per id. A <see cref="InnerElementKind.Localized" /> reference keeps its harvested name, which
	///         the server matches on (<c>Location Object - ...</c> plots, benches).
	///     </para>
	/// </remarks>
	public static class RdbWorldObjectNameImporter
	{
		/// <summary>The client's placeholder for an id with no name; a row whose reference reads this keeps its name.</summary>
		private const string NoName = "[noname]";

		/// <summary>
		///     Sets <c>WorldObject.Name</c> from the display text on every row whose reference resolves.
		/// </summary>
		/// <returns>How many rows the English text covers, and how many of them were renamed.</returns>
		public static async Task<(int Resolved, int Renamed)> ImportAsync(DatabaseContext db, string rdbDir, string? proxyBase)
		{
			using var rdb = new RdbReader(rdbDir, proxyBase);
			var english = EnglishItemNames(rdb);

			var rows = await db.WorldObjects
				.Where(o => o.DisplayKind == InnerElementKind.RemoteFormat && o.DisplayCategory == LdbStringIndex.ItemNameCategory && o.DisplayId != null)
				.ToListAsync();

			int resolved = 0, renamed = 0;
			foreach (var row in rows)
			{
				if (!english.TryGetValue(row.DisplayId!.Value, out var name) || string.IsNullOrWhiteSpace(name) || name == NoName)
					continue;

				resolved++;
				if (row.Name == name)
					continue;

				row.Name = name;
				renamed++;
			}

			await db.SaveChangesAsync();
			return (resolved, renamed);
		}

		private static Dictionary<uint, string> EnglishItemNames(RdbReader rdb)
		{
			var languageByPage = LdbLanguageIndex.LanguageByPage(rdb);
			var names = new Dictionary<uint, string>();
			foreach (var e in rdb.EntriesOfType(RdbLdbNameImporter.LdbType).Where(rdb.CanRead))
			{
				if (!languageByPage.TryGetValue(e.Id, out var language) || language != LdbLanguageIndex.English)
					continue;

				byte[] body;
				try
				{
					body = rdb.ReadDecompressed(e);
				}
				catch
				{
					continue;
				}

				if (LdbStringIndex.CategoryOf(body) != LdbStringIndex.ItemNameCategory)
					continue;

				foreach (var entry in LdbStringIndex.Parse(body))
					names[entry.Id] = entry.Value;
			}

			return names;
		}
	}
}
