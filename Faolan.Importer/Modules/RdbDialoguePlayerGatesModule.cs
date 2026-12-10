using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Importer.Cli;
using Faolan.Importer.Rdb;

namespace Faolan.Importer.Modules
{
	/// <summary>
	///     The archetype, race and sex gates on dialogue branches (<see cref="RdbDialoguePlayerGateImporter" />), read
	///     from the answers' <c>[ROGUE]</c>, <c>[CIMMERIAN]</c>, <c>[FEMALE]</c>... tags. RDB-backed because the text is
	///     only in the client install.
	/// </summary>
	/// <remarks>
	///     It declares no dependency on <c>conversations</c> for the reason <c>rdb-dialogue-scripts</c> gives: a dependency
	///     runs that module too, and its rebuild from captures replaces the whole graph. The rebuild and the append write
	///     branches without these gates, so re-run this module after either.
	/// </remarks>
	public sealed class RdbDialoguePlayerGatesModule : IImportModule
	{
		public IReadOnlyList<string> DependsOn => [];

		public IReadOnlySet<WriteMode> SupportedModes => new HashSet<WriteMode>
		{
			WriteMode.Upsert
		};

		public ImportSource Source => ImportSource.Rdb;
		public bool InDefaultSet => false;

		public string Description => "Archetype/race/sex gates on dialogue branches, from the answers' [ROGUE]/[CIMMERIAN]/[FEMALE] tags (Nadini's destiny lines), opt-in.";
		public string Name => "rdb-dialogue-player-gates";

		public async Task<ImportResult> RunAsync(ImportContext ctx)
		{
			var r = await RdbDialoguePlayerGateImporter.ImportAsync(ctx.Db, ctx.RdbDir!, ctx.RdbProxyBase);
			var lines = new List<string>
			{
				$"{r.Screens} screen(s) offer answers tagged for one kind of player: {r.Gated} branch(es) gated, {r.Ungated} ungated, {r.Wired.Count} wired beside a sibling; " +
				$"{r.Unreadable} answer(s) failed to decrypt, {r.Missing} have no text in the client pages."
			};
			lines.AddRange(r.Wired.Select(w => $"  wired {w}"));
			lines.AddRange(r.Unreached.Select(u => $"  unreached {u}"));
			return new ImportResult(string.Join("\n", lines));
		}
	}
}
