namespace Faolan.Importer.Cli
{
	/// <summary>
	///     How <see cref="KeepExistingGuard" /> treats one column whose importer states its own rule.
	/// </summary>
	public enum ColumnRuleKind
	{
		/// <summary>Empty is any value at or below <see cref="ColumnRule.Threshold" />, not only zero.</summary>
		EmptyAtOrBelow,

		/// <summary>The column is a minimum over the evidence: a lower value stays, a higher one is put back.</summary>
		LowerOnly,

		/// <summary>The captured value is the row's by the importer's invariant: a changed value stays.</summary>
		CaptureStates,

		/// <summary>
		///     An integer id shared by the rows of one group. A stored member keeps its key, and the other rows a module
		///     gave that member's new key join it, so a group that grew keeps one key instead of splitting.
		/// </summary>
		GroupKey
	}
}
