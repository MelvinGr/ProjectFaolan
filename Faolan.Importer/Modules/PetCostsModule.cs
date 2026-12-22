using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Importer.Captures;
using Faolan.Importer.Cli;

namespace Faolan.Importer.Modules
{
	/// <summary>
	///     Summon point costs as retail assigns them, over the RDB's <c>pointCost</c> where the two differ
	///     (<see cref="CapturePetCostImporter" />).
	/// </summary>
	/// <remarks>
	///     Registered after the RDB group for the same reason as <see cref="BuffDurationsModule" />: <c>rdb-spells</c>
	///     writes <c>Spells.SummonPointCost</c> unconditionally, so this has to run after it or the demons' captured 4
	///     is silently put back to the params' 1. <c>RdbSpellsModule.RequiredAfter</c> names it for the same reason.
	/// </remarks>
	public sealed class PetCostsModule : IImportModule
	{
		// It corrects rows rdb-spells writes; the ordering against that module is RdbSpellsModule.RequiredAfter plus
		// registration order, and nothing the capture `spells` module writes is read here.
		public IReadOnlyList<string> DependsOn => [];

		public IReadOnlySet<WriteMode> SupportedModes => new HashSet<WriteMode>
		{
			WriteMode.Upsert
		};

		public ImportSource Source => ImportSource.Captures;

		public string Description => "Summon point costs retail assigns (PetIIR f2), where they differ from the RDB.";
		public string Name => "pet-costs";

		public async Task<ImportResult> RunAsync(ImportContext ctx)
		{
			var (assigns, changes, disagreements) = await CapturePetCostImporter.ImportAsync(ctx.Db, ctx.Captures.Select(c => (IReadOnlyList<CapturedPacket>)c.Packets));
			var changed = string.Join(", ", changes.Select(c => $"{c.SpellId} [{c.SpawnHash}] {c.From?.ToString() ?? "null"}->{c.To} ({c.Assigns} assign(s))"));
			var split = string.Join(", ", disagreements.Select(d => $"{d.SpawnHash} {{{string.Join(", ", d.AssignsByCost.OrderBy(k => k.Key).Select(k => $"{k.Key} x{k.Value}"))}}}"));
			return new ImportResult($"{assigns} combat owner-assign(s) resolved to a creature; {changes.Count} cost(s) set from the wire"
			                        + (changes.Count > 0 ? $": {changed}" : "")
			                        + $"; {disagreements.Count} summon script(s) with disagreeing assigns kept"
			                        + (disagreements.Count > 0 ? $": {split}" : "") + ".");
		}
	}
}
