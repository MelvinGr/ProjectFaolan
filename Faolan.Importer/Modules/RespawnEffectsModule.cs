using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Importer.Captures;
using Faolan.Importer.Cli;

namespace Faolan.Importer.Modules
{
	/// <summary>
	///     The particle effect each resurrection point plays on discovery (<c>RespawnPoint.DiscoveryEffect</c>), from the
	///     captured discoveries.
	/// </summary>
	public sealed class RespawnEffectsModule : IImportModule
	{
		public IReadOnlyList<string> DependsOn => [];

		public IReadOnlySet<WriteMode> SupportedModes => new HashSet<WriteMode>
		{
			WriteMode.Insert,
			WriteMode.Upsert
		};

		public ImportSource Source => ImportSource.Captures;

		public string Description => "Resurrection-point discovery effects (banner -> StartParticleEffect).";
		public string Name => "respawn-effects";

		public async Task<ImportResult> RunAsync(ImportContext ctx)
		{
			var discoveries = ctx.Captures.SelectMany(c => CaptureRespawnEffectImporter.Extract(c.Packets));
			var (seen, points, changed, notes) = await CaptureRespawnEffectImporter.ImportAsync(ctx.Db, discoveries);
			foreach (var note in notes)
				ctx.Out.WriteLine($"  respawn-effects: {note}");

			return new ImportResult($"{seen} discoveries over {points} points, {changed} rows changed.");
		}
	}
}
