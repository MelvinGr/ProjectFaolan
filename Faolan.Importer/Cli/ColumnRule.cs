namespace Faolan.Importer.Cli
{
	/// <summary>
	///     One entry of <see cref="KeepExistingGuard.Rules" />.
	/// </summary>
	public sealed record ColumnRule(ColumnRuleKind Kind, long Threshold = 0)
	{
		public static readonly ColumnRule LowerOnly = new ColumnRule(ColumnRuleKind.LowerOnly);
		public static readonly ColumnRule CaptureStates = new ColumnRule(ColumnRuleKind.CaptureStates);
		public static readonly ColumnRule GroupKey = new ColumnRule(ColumnRuleKind.GroupKey);

		public static ColumnRule EmptyAtOrBelow(long threshold) => new ColumnRule(ColumnRuleKind.EmptyAtOrBelow, threshold);
	}
}
