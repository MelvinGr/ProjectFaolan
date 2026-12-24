using System.Collections.Generic;
using System.Threading.Tasks;
using Faolan.Importer.Cli;
using Faolan.Importer.Rdb;

namespace Faolan.Importer.Modules
{
	/// <summary>
	///     Fills the readable name of display-referenced world objects from the client's English text
	///     (<see cref="RdbWorldObjectNameImporter" />). Run it after a <c>world-objects</c> harvest that added objects: it
	///     registers after that module, so a run that selects both orders them, and it declares no dependency, so
	///     <c>--only</c> runs it without a capture harvest.
	/// </summary>
	public sealed class RdbWorldObjectNamesModule : IImportModule
	{
		public IReadOnlyList<string> DependsOn => [];

		public IReadOnlySet<WriteMode> SupportedModes => new HashSet<WriteMode>
		{
			WriteMode.Upsert
		};

		public ImportSource Source => ImportSource.Rdb;

		public string Description => "World objects' readable name (DisplayText) from their display reference's English LDB text.";
		public string Name => "rdb-world-object-names";

		public async Task<ImportResult> RunAsync(ImportContext ctx)
		{
			var (resolved, changed) = await RdbWorldObjectNameImporter.ImportAsync(ctx.Db, ctx.RdbDir!, ctx.RdbProxyBase);
			return new ImportResult($"world objects: {resolved} have a display text, {changed} changed.");
		}
	}
}
