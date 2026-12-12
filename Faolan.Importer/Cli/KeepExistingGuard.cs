using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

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
	///         Empty is NULL, zero (numbers, enums and booleans) or the empty string, the same rule the hand merges
	///         used: an existing empty value may be filled, any other existing value is put back. The comparison is per
	///         column, so one row can take a fill in one column and keep its value in another.
	///     </para>
	///     <para>
	///         It works in SQL on the open transaction: <see cref="CaptureAsync" /> copies every mapped table into a
	///         temporary table before the first module, <see cref="RestoreAsync" /> re-inserts deleted rows (principal
	///         tables first) and then puts back changed values. A restored row that collides with a unique index a
	///         module's new row took fails the run, which rolls back: that is a conflict to look at, not to guess.
	///     </para>
	/// </remarks>
	public sealed class KeepExistingGuard
	{
		private const string Prefix = "keep__";

		private readonly DatabaseContext _db;
		private readonly IReadOnlyList<ITable> _tables;

		private KeepExistingGuard(DatabaseContext db, IReadOnlyList<ITable> tables)
		{
			_db = db;
			_tables = tables;
		}

		/// <summary>
		///     Copies every mapped table that has a primary key. Call it inside the run's transaction, before any module.
		/// </summary>
		public static async Task<KeepExistingGuard> CaptureAsync(DatabaseContext db)
		{
			var model = db.GetService<IDesignTimeModel>().Model.GetRelationalModel();
			var tables = OrderPrincipalsFirst(model.Tables.Where(t => t.PrimaryKey != null).ToList());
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
			foreach (var table in _tables)
			{
				var columns = string.Join(", ", table.Columns.Select(c => Q(c.Name)));
				var n = await ExecAsync(_db,
					$"INSERT INTO {Q(table.Name)} ({columns}) SELECT {columns} FROM {Q(Prefix + table.Name)} AS k " +
					$"WHERE NOT EXISTS (SELECT 1 FROM {Q(table.Name)} AS t WHERE {KeyMatch(table, "t", "k")})");
				if (n > 0)
					restored[table.Name] = n;
			}

			var kept = new Dictionary<string, (int Values, List<string> Columns)>();
			foreach (var table in _tables)
			{
				var keyColumns = table.PrimaryKey!.Columns.Select(c => c.Name).ToHashSet();
				foreach (var column in table.Columns.Where(c => !keyColumns.Contains(c.Name)))
				{
					var c = Q(column.Name);
					var n = await ExecAsync(_db,
						$"UPDATE {Q(table.Name)} SET {c} = k.{c} FROM {Q(Prefix + table.Name)} AS k " +
						$"WHERE {KeyMatch(table, Q(table.Name), "k")} AND {NotEmpty(column, "k." + c)} " +
						$"AND ({Q(table.Name)}.{c} IS NULL OR {Q(table.Name)}.{c} <> k.{c})");
					if (n == 0)
						continue;
					var entry = kept.GetValueOrDefault(table.Name, (0, []));
					entry.Columns.Add(column.Name);
					kept[table.Name] = (entry.Values + n, entry.Columns);
				}
			}

			foreach (var table in _tables)
				await ExecAsync(_db, $"DROP TABLE {Q(Prefix + table.Name)}");

			// The modules' tracked entities now disagree with the rows; nothing after this point may save them.
			_db.ChangeTracker.Clear();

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

		/// <summary>
		///     A table before any table whose foreign key references it, so a restored child finds its restored parent.
		/// </summary>
		private static List<ITable> OrderPrincipalsFirst(List<ITable> tables)
		{
			var ordered = new List<ITable>();
			var placed = new HashSet<ITable>();
			var visiting = new HashSet<ITable>();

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

			foreach (var table in tables.OrderBy(t => t.Name, StringComparer.Ordinal))
				Visit(table);
			return ordered;
		}

		private static string KeyMatch(ITable table, string left, string right) =>
			string.Join(" AND ", table.PrimaryKey!.Columns.Select(c => $"{left}.{Q(c.Name)} = {right}.{Q(c.Name)}"));

		private static string NotEmpty(IColumn column, string expr)
		{
			var type = Nullable.GetUnderlyingType(column.ProviderClrType) ?? column.ProviderClrType;
			if (type == typeof(string))
				return $"{expr} IS NOT NULL AND {expr} <> ''";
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
