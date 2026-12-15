using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Rdb;
using Faolan.Core.Rdb.Assets;
using Faolan.Importer.Cli;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Importer.Modules
{
	/// <summary>
	///     Each map's PvP ruleset word (<c>Map.PlayfieldFieldC</c>, sent in <c>PlayfieldFIIR</c>) from the client's own
	///     playfield table, RDB 1000509, so a map no capture entered gets retail's value rather than the column default.
	/// </summary>
	public sealed class RdbPlayfieldPvpModule : IImportModule
	{
		public IReadOnlyList<string> DependsOn => ["rdb-maps"];

		public IReadOnlySet<WriteMode> SupportedModes => new HashSet<WriteMode> { WriteMode.Upsert, WriteMode.Overwrite };

		public ImportSource Source => ImportSource.Rdb;

		public string Description => "Each map's PvP ruleset word from the RDB playfield PvP table (1000509).";
		public string Name => "rdb-playfield-pvp";

		public async Task<ImportResult> RunAsync(ImportContext ctx)
		{
			using var rdb = new RdbReader(ctx.RdbDir!, ctx.RdbProxyBase);
			if (!rdb.TryGet(PlayfieldPvpTable.RdbType, 0, out var entry))
				return new ImportResult("RDB 1000509 not found; nothing changed.");

			var table = PlayfieldPvpTable.Parse(rdb.ReadDecompressed(entry));
			var maps = await ctx.Db.Maps.ToListAsync();
			var changed = 0;
			foreach (var map in maps)
			{
				var word = PlayfieldPvpTable.WireRuleset(table.TryGetValue(map.Id, out var ruleset) ? ruleset : null);
				if (map.PlayfieldFieldC == word)
					continue;

				map.PlayfieldFieldC = word;
				changed++;
			}

			await ctx.Db.SaveChangesAsync();
			return new ImportResult($"{table.Count} playfields in the table; {changed} of {maps.Count} maps' ruleset word changed ({maps.Count(m => m.PlayfieldFieldC == PlayfieldPvpTable.NoPvpRuleset)} now no-PvP).");
		}
	}
}
