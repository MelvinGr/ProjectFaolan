using System.Collections.Generic;
using System.Threading.Tasks;
using Faolan.Importer.Cli;
using Faolan.Importer.Rdb;

namespace Faolan.Importer.Modules
{
	/// <summary>
	///     Names display-referenced world objects from the client's English text (<see cref="RdbWorldObjectNameImporter" />).
	///     It renames rows, so it runs as <c>--mode overwrite --allow-overwrite</c>; run it after any
	///     <c>world-objects</c> harvest that writes names (it registers after that module, so a run that selects both orders
	///     them; it declares no dependency, so <c>--only</c> runs it without a capture harvest).
	/// </summary>
	public sealed class RdbWorldObjectNamesModule : IImportModule
	{
		public IReadOnlyList<string> DependsOn => [];

		public IReadOnlySet<WriteMode> SupportedModes => new HashSet<WriteMode>
		{
			WriteMode.Overwrite
		};

		public ImportSource Source => ImportSource.Rdb;

		public string Description => "Name world objects from their display reference's English LDB text, not the capture's name field.";
		public string Name => "rdb-world-object-names";

		public async Task<ImportResult> RunAsync(ImportContext ctx)
		{
			var (resolved, renamed) = await RdbWorldObjectNameImporter.ImportAsync(ctx.Db, ctx.RdbDir!, ctx.RdbProxyBase);
			return new ImportResult($"world objects: {resolved} named from their display text, {renamed} renamed.");
		}
	}
}
