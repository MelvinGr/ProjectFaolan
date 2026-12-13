namespace Faolan.Core.Database.Repositories
{
	/// <summary>
	///     One row of a class's auto-train schedule (<c>FeatClassEntry</c> with <c>Autotrain</c>): the wire feat, the
	///     level the class gains it at, and its <c>FeatIdMap.BaseIndex</c> - the line it ranks up along, where a higher
	///     wire id replaces a lower one - or null when the feat has no map row.
	/// </summary>
	public sealed record ClassAutotrainFeat(uint FeatId, uint Level, uint? BaseIndex);
}
