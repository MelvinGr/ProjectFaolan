using System.Collections.Generic;
using System.Threading.Tasks;
using Faolan.Importer.Cli;
using Faolan.Importer.Rdb;

namespace Faolan.Importer.Modules
{
	/// <summary>
	///     How many of each item one inventory cell holds (<c>Item.MaxStackSize</c>), from the item templates, opt-in.
	/// </summary>
	/// <remarks>
	///     <c>rdb-items</c> sets it too, among everything else it reads from a template. This one sets that column alone,
	///     for a database whose other item columns must stay as they are.
	/// </remarks>
	public sealed class RdbItemStacksModule : IImportModule
	{
		public IReadOnlyList<string> DependsOn => [];

		public IReadOnlySet<WriteMode> SupportedModes => new HashSet<WriteMode>
		{
			WriteMode.Upsert
		};

		public ImportSource Source => ImportSource.Rdb;
		public bool InDefaultSet => false;

		public string Description => "Item MaxStackSize (template field 212) alone, opt-in.";
		public string Name => "rdb-item-stacks";

		public async Task<ImportResult> RunAsync(ImportContext ctx)
		{
			var (read, changed, stackable) = await RdbItemImporter.ImportStackSizesAsync(ctx.Db, ctx.RdbDir!, ctx.RdbProxyBase);
			return new ImportResult($"{read} template(s) read; MaxStackSize changed on {changed}; {stackable} item(s) stack.");
		}
	}
}
