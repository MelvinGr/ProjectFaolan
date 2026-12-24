using System;
using System.Collections.Generic;
using Faolan.Core.Extensions;

namespace Faolan.Core.Rdb.Assets
{
	/// <summary>
	///     RDB 1000509 <c>PlayfieldPvPData_c</c>: each playfield's PvP ruleset, an id into the ruleset table 1000510. The
	///     layout is decoded in <c>docs/rdb/client-data-tables.md</c>: a header whose fourth word is the row count, then
	///     <c>count</c> rows of <c>[u32 playfieldId][u32 rulesetId][u32 alternateRulesetId]</c>, little-endian, ending the
	///     record.
	/// </summary>
	public static class PlayfieldPvpTable
	{
		/// <summary>The RDB type of the playfield-to-ruleset table.</summary>
		public const uint RdbType = 1000509;

		/// <summary>The ruleset with every column zero: no PvP. The starting areas and the towns carry it.</summary>
		public const uint NoPvpRuleset = 7;

		/// <summary>The ordinary open-world PvP ruleset.</summary>
		public const uint OpenWorldRuleset = 1;

		private const int RowSize = 12;
		private const int CountOffset = 12;

		/// <summary>The playfield id to ruleset id map in one decompressed 1000509 record.</summary>
		public static IReadOnlyDictionary<uint, uint> Parse(ReadOnlySpan<byte> record)
		{
			var count = (int)record.ReadU32Le(CountOffset);
			var start = record.Length - count * RowSize;
			if (count < 0 || start < CountOffset + sizeof(uint))
				throw new FormatException($"PlayfieldPvPData_c record of {record.Length} bytes cannot hold {count} rows.");

			var rows = new Dictionary<uint, uint>(count);
			for (var i = 0; i < count; i++)
				rows[record.ReadU32Le(start + i * RowSize)] = record.ReadU32Le(start + i * RowSize + sizeof(uint));

			return rows;
		}

		/// <summary>
		///     The ruleset word retail's <c>PlayfieldFIIR</c> carries for a playfield whose table ruleset is
		///     <paramref name="ruleset" /> (null when the table does not list it): the table's ruleset, except that the
		///     open-world ruleset and an unlisted playfield go out as 0, "no ruleset". Measured over every world entry in
		///     the corpus, 53 playfields, with no exception.
		/// </summary>
		public static uint WireRuleset(uint? ruleset)
		{
			return ruleset is null or OpenWorldRuleset ? 0 : ruleset.Value;
		}
	}
}
