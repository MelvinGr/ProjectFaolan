using System.Collections.Generic;
using System.Threading.Tasks;
using Faolan.Importer.Cli;
using Faolan.Importer.Rdb;

namespace Faolan.Importer.Modules
{
	/// <summary>
	///     The client-side scry scripts dialogue lines start (<c>{gameactionon... StartClientSideScryScript}</c>), stamped
	///     on the conversation nodes. RDB-backed because the text is only in the client install.
	/// </summary>
	/// <remarks>
	///     It reads the conversation graph but declares no dependency on <c>conversations</c>: a dependency runs that
	///     module too, and its rebuild from captures replaces the whole graph. This one only updates the nodes already
	///     there. The rebuild re-inserts the nodes without these columns, so re-run this module after one.
	/// </remarks>
	public sealed class RdbDialogueScriptsModule : IImportModule
	{
		public IReadOnlyList<string> DependsOn => [];

		public IReadOnlySet<WriteMode> SupportedModes => new HashSet<WriteMode>
		{
			WriteMode.Upsert
		};

		public ImportSource Source => ImportSource.Rdb;
		public bool InDefaultSet => false;

		public string Description => "Client-side scry scripts started by dialogue lines (Turach's ShacklesOff), opt-in.";
		public string Name => "rdb-dialogue-scripts";

		public async Task<ImportResult> RunAsync(ImportContext ctx)
		{
			var r = await RdbDialogueScriptImporter.ImportAsync(ctx.Db, ctx.RdbDir!, ctx.RdbProxyBase);
			return new ImportResult(
				$"{r.Directives} StartClientSideScryScript directive(s) across {r.Screens} screen(s), on {r.Nodes} node(s): {r.Stamped} stamped, {r.Cleared} cleared, " +
				$"{r.Conflicting} conflicting line(s) on one screen; {r.Unreadable} screen(s) failed to decrypt.");
		}
	}
}
