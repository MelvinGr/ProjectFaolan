using System.Collections.Generic;

namespace Faolan.Importer.Cli
{
	/// <summary>
	///     One entry of <see cref="KeepExistingGuard.RowRules" />: a table whose module moves a row to a new derived key by
	///     filling one column of its identity, so the old key's deletion is that move rather than a loss.
	/// </summary>
	/// <param name="Column">
	///     The identity column the module fills. A deleted row that held NULL there is not put back when the table now
	///     holds a row with a value there that agrees with it on every <paramref name="Same" /> column.
	/// </param>
	/// <param name="Same">
	///     The columns the moved row keeps: the rest of the identity and what the row points at. A row that differs in any
	///     of them is another row, and the deleted one is put back.
	/// </param>
	public sealed record RekeyRule(string Column, IReadOnlyList<string> Same);
}
