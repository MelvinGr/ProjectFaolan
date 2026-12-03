using System.Collections.Generic;
using System.Threading.Tasks;
using Faolan.Importer.Cli;
using Faolan.Importer.Rdb;

namespace Faolan.Importer.Modules
{
	/// <summary>
	///     The client's movement sets and the MonsterData -> movement set links, which give each NPC the ground speed the
	///     client moves it at. Opt-in like every RDB module, and dependency-free: keyed by the client's own ids.
	/// </summary>
	public sealed class RdbMovementModule : IImportModule
	{
		public IReadOnlyList<string> DependsOn => [];

		public IReadOnlySet<WriteMode> SupportedModes => new HashSet<WriteMode>
		{
			WriteMode.Insert,
			WriteMode.Upsert
		};

		public ImportSource Source => ImportSource.Rdb;

		public string Description => "Movement sets (1010205) + the MonsterData (1010201) -> idle/combat movement set links.";
		public string Name => "rdb-movement";

		public async Task<ImportResult> RunAsync(ImportContext ctx)
		{
			var r = await RdbMovementImporter.ImportAsync(ctx.Db, ctx.RdbDir!, ctx.RdbProxyBase);
			return new ImportResult($"{r.Sets} movement set(s), {r.Models} MonsterData model(s) linked, {r.Unresolved} naming an unknown set.");
		}
	}
}
