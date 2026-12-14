using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Tables;
using Faolan.Importer.Captures;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace Faolan.Importer.Cli
{
	/// <summary>
	///     Makes an import additive: whatever the modules write, a row that existed before the run keeps every value it
	///     had, and a row they deleted comes back. What survives is new rows and empty fields filled.
	/// </summary>
	/// <remarks>
	///     <para>
	///         A module harvests from the captures it is given, and one capture is a partial view: a quest seen from
	///         another journal state, a reused loot id, a level snapshot. In upsert mode those partial facts replace the
	///         values earlier captures and hand fixes put there. The guard is the run-level rule that stops it, so it
	///         holds for every module, present and future, rather than one module at a time.
	///     </para>
	///     <para>
	///         Empty is NULL, zero (numbers, enums and booleans), the empty string or an empty blob, the same rule the
	///         hand merges used: an existing empty value may be filled, any other existing value is put back. The
	///         comparison is per column, so one row can take a fill in one column and keep its value in another. The
	///         columns whose importer defines empty or order itself are listed in <see cref="Rules" />, and the tables
	///         whose module moves a row to a new derived key in <see cref="RowRules" />.
	///     </para>
	///     <para>
	///         It works in SQL on the open transaction: <see cref="CaptureAsync" /> copies every content table into a
	///         temporary table before the first module, <see cref="RestoreAsync" /> re-inserts deleted rows (principal
	///         tables first) and then puts back changed values. A restored row that collides with a unique index a
	///         module's new row took fails the run, which rolls back: that is a conflict to look at, not to guess.
	///     </para>
	/// </remarks>
	public sealed class KeepExistingGuard
	{
		private const string Prefix = "keep__";

		/// <summary>
		///     The columns whose own importer defines empty or "changed" differently from the general rule, each for a
		///     reason the importer states. Every other column follows the general rule.
		/// </summary>
		/// <remarks>
		///     A column belongs here only when the new value is right by the importer's own invariant, never because a
		///     newer capture disagrees: a value captured at one moment (a quest's level band, an item's type, a door's
		///     open state, a measured median or vote) is exactly what the guard exists to keep.
		/// </remarks>
		public static readonly IReadOnlyDictionary<(string Table, string Column), ColumnRule> Rules =
			new Dictionary<(string Table, string Column), ColumnRule>
			{
				// The RDB record carries no duration: property field 8 is centiseconds, so a stored 0..10 ms is a field-8
				// of 0 or 1, the row buff-durations exists to fill (CaptureSpellImporter.EmptyDurationMs).
				[("Spells", nameof(Spell.DurationMs))] = ColumnRule.EmptyAtOrBelow(CaptureSpellImporter.EmptyDurationMs),

				// "The earliest level this class is observed to have this ability": a min over every source, which
				// CaptureAbilityImporter only ever lowers. A lower value is more evidence, never a clobber.
				[("ClassAbilities", nameof(ClassAbility.Level))] = ColumnRule.LowerOnly,

				// Stable per playfield: every captured MapChange record for one map carries the same three words
				// (CaptureMapImporter), so a capture's value is the map's, and a stored one that differs is a default
				// or a misread that no capture produced.
				[("Maps", nameof(Map.PlayfieldFlags))] = ColumnRule.CaptureStates,
				[("Maps", nameof(Map.PlayfieldFieldA))] = ColumnRule.CaptureStates,
				[("Maps", nameof(Map.PlayfieldFieldC))] = ColumnRule.CaptureStates,

				// One NPC's variant pool: npc-placements and the patrol pass key a cluster by its rows, so a spawn an
				// append adds to a stored cluster re-keys all of it. The stored rows keep their key and the newcomer
				// joins them, rather than standing alone under the new one as a second NPC.
				[("NpcSpawns", nameof(NpcSpawn.PlacementId))] = ColumnRule.GroupKey
			};

		/// <summary>
		///     The tables whose module moves a stored row to a new derived key by filling a column of its identity, each for
		///     a reason the module states. A deleted row such a move replaced is not put back; every other deleted row is.
		/// </summary>
		/// <remarks>
		///     A key derived from the identity cannot be updated in place, so the module's move is a delete of the old key
		///     and an insert of the new one, which the general rule would read as a loss and undo, leaving both rows. A
		///     table belongs here only when the module's own invariant says the old row is the new one, never to let a
		///     module drop rows it did not harvest.
		/// </remarks>
		public static readonly IReadOnlyDictionary<string, RekeyRule> RowRules = new Dictionary<string, RekeyRule>
		{
			// A conversation root harvested before its map was recorded answers a click on every map. The conversations
			// module places it on a map (ConversationImportOps.PlaceMaplessRoots) or, where its captured twin on a map is
			// already stored or appended, drops it for that twin: the map joins the derived id, so either is a delete of
			// the map-less id. The twin agrees on the rest of the identity (NPC, trigger, gate, repeat greeting) and opens
			// the same screen, so keeping the map-less copy beside it would keep the greeting live on every map the NPC
			// stands on, which is what the move exists to stop. A map-less root with no such twin, or whose twin differs
			// in gate or screen, is another greeting and is put back.
			[nameof(DatabaseContext.ConversationEntries)] = new RekeyRule(nameof(ConversationEntry.MapId),
			[
				nameof(ConversationEntry.NpcTemplateId),
				nameof(ConversationEntry.Trigger),
				nameof(ConversationEntry.TriggerWorldObjectId),
				nameof(ConversationEntry.ConditionQuestId),
				nameof(ConversationEntry.ConditionQuestState),
				nameof(ConversationEntry.ConditionGoalId),
				nameof(ConversationEntry.RepeatGreeting),
				nameof(ConversationEntry.NodeId)
			])
		};

		private readonly DatabaseContext _db;
		private readonly IReadOnlyList<ITable> _tables;

		private KeepExistingGuard(DatabaseContext db, IReadOnlyList<ITable> tables)
		{
			_db = db;
			_tables = tables;
		}

		/// <summary>
		///     The tables the guard keeps, principals first.
		/// </summary>
		public IReadOnlyList<string> Tables => _tables.Select(t => t.Name).ToList();

		/// <summary>
		///     Copies every game-content table. Call it inside the run's transaction, before any module.
		/// </summary>
		/// <remarks>
		///     The scope is <see cref="SqlSeedWriter.ContentTables" />, the boundary <c>faolan.sql</c> is cut along. Player
		///     and deployment state (characters, their items, accounts, realms, guilds, listings, and every table that
		///     hangs off one) is outside it: a capture states a character's bank or bag whole, so a module replaces it, and
		///     those tables key on store-generated ids, which a replacement re-issues, so a row the guard put back would be
		///     a duplicate rather than a restore. Their own rule is the <c>characters</c> module's: <c>insert</c> by
		///     default, the <c>overwrite</c> refresh behind <c>--force</c>.
		/// </remarks>
		public static async Task<KeepExistingGuard> CaptureAsync(DatabaseContext db)
		{
			var model = db.GetService<IDesignTimeModel>().Model.GetRelationalModel();
			var content = SqlSeedWriter.ContentTables(db).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
			var tables = OrderPrincipalsFirst(model.Tables.Where(t => t.PrimaryKey != null && content.Contains(t.Name)).ToList());
			foreach (var table in tables)
				await ExecAsync(db, $"CREATE TEMP TABLE {Q(Prefix + table.Name)} AS SELECT * FROM {Q(table.Name)}");
			return new KeepExistingGuard(db, tables);
		}

		/// <summary>
		///     Restores deleted rows and changed values, prints what it put back, and drops the copies.
		/// </summary>
		public async Task RestoreAsync(TextWriter @out)
		{
			await _db.SaveChangesAsync();
			if (_db.Database.IsSqlite())
				await ExecAsync(_db, "PRAGMA defer_foreign_keys = ON");

			var restored = new Dictionary<string, int>();
			var byRule = new List<string>();
			foreach (var table in _tables)
			{
				var columns = string.Join(", ", table.Columns.Select(c => Q(c.Name)));
				var deleted = $"NOT EXISTS (SELECT 1 FROM {Q(table.Name)} AS t WHERE {KeyMatch(table, "t", "k")})";
				if (Moved(table.Name) is { } moved)
				{
					var rekeyed = await CountAsync($"SELECT COUNT(*) FROM {Q(Prefix + table.Name)} AS k WHERE {deleted} AND {moved}");
					if (rekeyed > 0)
						byRule.Add($"{table.Name}: {rekeyed} row(s) moved to the key their {RowRules[table.Name].Column} gave them (RowRules), not put back");
					deleted += $" AND NOT ({moved})";
				}

				var n = await ExecAsync(_db,
					$"INSERT INTO {Q(table.Name)} ({columns}) SELECT {columns} FROM {Q(Prefix + table.Name)} AS k WHERE {deleted}");
				if (n > 0)
					restored[table.Name] = n;
			}

			var filled = new Dictionary<string, (long Values, List<string> Columns)>();
			var kept = new Dictionary<string, (int Values, List<string> Columns)>();
			foreach (var table in _tables)
			{
				var keyColumns = table.PrimaryKey!.Columns.Select(c => c.Name).ToHashSet();
				var valueColumns = table.Columns.Where(c => !keyColumns.Contains(c.Name)).ToList();
				var fills = await CountFillsAsync(table, valueColumns);
				for (var i = 0; i < valueColumns.Count; i++)
				{
					if (fills[i] == 0)
						continue;
					var entry = filled.GetValueOrDefault(table.Name, (0, []));
					entry.Columns.Add(valueColumns[i].Name);
					filled[table.Name] = (entry.Values + fills[i], entry.Columns);
				}

				foreach (var column in valueColumns)
				{
					var c = Q(column.Name);
					var t = Q(table.Name);
					var rule = Rules.GetValueOrDefault((table.Name, column.Name));
					var changed = $"{KeyMatch(table, t, "k")} AND {NotEmpty(column, "k." + c)} AND ({t}.{c} IS NULL OR {t}.{c} <> k.{c})";

					// A group key a module re-issued for a group that already had one: read which new key replaced which
					// stored one before the put-back below erases the new keys from the stored members.
					var regroup = rule?.Kind == ColumnRuleKind.GroupKey
						? await PairsAsync($"SELECT DISTINCT {t}.{c}, k.{c} FROM {t} JOIN {Q(Prefix + table.Name)} AS k ON {changed} AND {t}.{c} IS NOT NULL")
						: [];
					if (rule?.Kind != ColumnRuleKind.CaptureStates)
					{
						var putBack = rule?.Kind == ColumnRuleKind.LowerOnly
							? $"{KeyMatch(table, t, "k")} AND {NotEmpty(column, "k." + c)} AND ({t}.{c} IS NULL OR {t}.{c} > k.{c})"
							: changed;
						var n = await ExecAsync(_db, $"UPDATE {t} SET {c} = k.{c} FROM {Q(Prefix + table.Name)} AS k WHERE {putBack}");
						if (n > 0)
						{
							var entry = kept.GetValueOrDefault(table.Name, (0, []));
							entry.Columns.Add(column.Name);
							kept[table.Name] = (entry.Values + n, entry.Columns);
						}
					}

					if (regroup.Count > 0)
					{
						// The rest of each re-keyed group joins the key its stored members keep. A new key that took
						// members of two stored groups merged them, and one that is itself a stored key would merge
						// two groups; both are left split, and said.
						var rejoined = 0;
						foreach (var group in regroup.GroupBy(p => p.New))
						{
							if (group.Count() != 1 || await CountAsync($"SELECT COUNT(*) FROM {Q(Prefix + table.Name)} WHERE {c} = {group.Key}") > 0)
							{
								byRule.Add($"{table.Name}.{column.Name}: new group {group.Key} would merge stored groups ({string.Join(", ", group.Select(p => p.Stored))}) - left split");
								continue;
							}

							rejoined += await ExecAsync(_db, $"UPDATE {t} SET {c} = {group.Single().Stored} WHERE {c} = {group.Key}");
						}

						if (rejoined > 0)
							byRule.Add($"{table.Name}.{column.Name}: {rejoined} row(s) joined the stored group their new group overlapped (GroupKey)");
						continue;
					}

					if (rule == null || rule.Kind == ColumnRuleKind.GroupKey)
						continue;
					var taken = await CountAsync($"SELECT COUNT(*) FROM {t} JOIN {Q(Prefix + table.Name)} AS k ON {changed}");
					if (taken > 0)
						byRule.Add($"{table.Name}.{column.Name}: {taken} value(s) changed ({rule.Kind})");
				}
			}

			foreach (var table in _tables)
				await ExecAsync(_db, $"DROP TABLE {Q(Prefix + table.Name)}");

			// The modules' tracked entities now disagree with the rows; nothing after this point may save them.
			_db.ChangeTracker.Clear();

			if (filled.Count > 0)
			{
				await @out.WriteLineAsync("\nFilled empty fields of existing rows:");
				foreach (var (table, (values, columns)) in filled.OrderBy(kv => kv.Key))
					await @out.WriteLineAsync($"  {table,-28} {values,6} value(s) ({string.Join(", ", columns)})");
			}

			if (byRule.Count > 0)
			{
				await @out.WriteLineAsync("\nChanged under a rule (KeepExistingGuard.Rules, RowRules):");
				foreach (var line in byRule)
					await @out.WriteLineAsync($"  {line}");
			}

			if (restored.Count == 0 && kept.Count == 0)
			{
				await @out.WriteLineAsync("\nKept existing data: the modules changed and removed nothing that was already there.");
				return;
			}

			await @out.WriteLineAsync("\nKept existing data (pass --allow-overwrite to let a run change it):");
			foreach (var (table, n) in restored.OrderBy(kv => kv.Key))
				await @out.WriteLineAsync($"  {table,-28} {n,6} row(s) the modules deleted, put back");
			foreach (var (table, (values, columns)) in kept.OrderBy(kv => kv.Key))
				await @out.WriteLineAsync($"  {table,-28} {values,6} value(s) the modules changed, put back ({string.Join(", ", columns)})");
		}

		private async Task<long> CountAsync(string sql)
		{
			await using var command = Command(sql);
			return Convert.ToInt64(await command.ExecuteScalarAsync());
		}

		private async Task<List<(long New, long Stored)>> PairsAsync(string sql)
		{
			await using var command = Command(sql);
			await using var reader = await command.ExecuteReaderAsync();
			var pairs = new List<(long, long)>();
			while (await reader.ReadAsync())
				pairs.Add((Convert.ToInt64(reader.GetValue(0)), Convert.ToInt64(reader.GetValue(1))));
			return pairs;
		}

		private System.Data.Common.DbCommand Command(string sql)
		{
			var command = _db.Database.GetDbConnection().CreateCommand();
			command.Transaction = _db.Database.CurrentTransaction?.GetDbTransaction();
			command.CommandText = sql;
			return command;
		}

		/// <summary>
		///     Per value column, the rows that existed before the run, held an empty value then and hold a value now.
		/// </summary>
		private async Task<long[]> CountFillsAsync(ITable table, IReadOnlyList<IColumn> columns)
		{
			if (columns.Count == 0)
				return [];

			var sums = columns.Select(c =>
				$"COALESCE(SUM(CASE WHEN NOT ({NotEmpty(c, "k." + Q(c.Name))}) AND {NotEmpty(c, "t." + Q(c.Name))} THEN 1 ELSE 0 END), 0)");
			await using var command = Command(
				$"SELECT {string.Join(", ", sums)} FROM {Q(table.Name)} AS t JOIN {Q(Prefix + table.Name)} AS k ON {KeyMatch(table, "t", "k")}");
			await using var reader = await command.ExecuteReaderAsync();
			var counts = new long[columns.Count];
			if (await reader.ReadAsync())
			{
				for (var i = 0; i < counts.Length; i++)
					counts[i] = Convert.ToInt64(reader.GetValue(i));
			}

			return counts;
		}

		/// <summary>
		///     A table before any table whose foreign key references it, so a restored child finds its restored parent.
		/// </summary>
		private static List<ITable> OrderPrincipalsFirst(List<ITable> tables)
		{
			var ordered = new List<ITable>();
			var placed = new HashSet<ITable>();
			var visiting = new HashSet<ITable>();

			foreach (var table in tables.OrderBy(t => t.Name, StringComparer.Ordinal))
				Visit(table);
			return ordered;

			void Visit(ITable table)
			{
				if (placed.Contains(table) || !visiting.Add(table))
					return; // a cycle (a self-reference) is left to the deferred foreign keys
				foreach (var fk in table.ForeignKeyConstraints)
				{
					if (fk.PrincipalTable is ITable principal && principal != table && tables.Contains(principal))
						Visit(principal);
				}

				visiting.Remove(table);
				placed.Add(table);
				ordered.Add(table);
			}
		}

		/// <summary>
		///     For a table in <see cref="RowRules" />, the condition on a stored row <c>k</c> that the table now holds the row
		///     its module moved it to; null for any other table.
		/// </summary>
		private static string? Moved(string table)
		{
			if (!RowRules.TryGetValue(table, out var rule))
				return null;
			var same = string.Concat(rule.Same.Select(c => $" AND r.{Q(c)} IS NOT DISTINCT FROM k.{Q(c)}"));
			return $"k.{Q(rule.Column)} IS NULL AND EXISTS (SELECT 1 FROM {Q(table)} AS r WHERE r.{Q(rule.Column)} IS NOT NULL{same})";
		}

		private static string KeyMatch(ITable table, string left, string right) =>
			string.Join(" AND ", table.PrimaryKey!.Columns.Select(c => $"{left}.{Q(c.Name)} = {right}.{Q(c.Name)}"));

		private static string NotEmpty(IColumn column, string expr)
		{
			if (Rules.GetValueOrDefault((column.Table.Name, column.Name)) is { Kind: ColumnRuleKind.EmptyAtOrBelow } rule)
				return $"{expr} IS NOT NULL AND {expr} > {rule.Threshold}";
			var type = Nullable.GetUnderlyingType(column.ProviderClrType) ?? column.ProviderClrType;
			if (type == typeof(string))
				return $"{expr} IS NOT NULL AND {expr} <> ''";
			if (type == typeof(byte[]))
				return $"{expr} IS NOT NULL AND length({expr}) > 0";
			if (type == typeof(bool))
				return $"{expr} IS NOT NULL AND {expr} <> FALSE"; // SQLite reads FALSE as 0, Postgres as its boolean
			if (type.IsPrimitive || type == typeof(decimal))
				return $"{expr} IS NOT NULL AND {expr} <> 0";
			return $"{expr} IS NOT NULL";
		}

		private static string Q(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";

		private static Task<int> ExecAsync(DatabaseContext db, string sql)
		{
			// Every identifier comes from the EF model, never from input, and an identifier cannot be a parameter.
#pragma warning disable EF1002
			return db.Database.ExecuteSqlRawAsync(sql);
#pragma warning restore EF1002
		}
	}
}
