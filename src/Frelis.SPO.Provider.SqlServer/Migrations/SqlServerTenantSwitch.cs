using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Provider.SqlServer.Schema;
using Frelis.SPO.Provider.SqlServer.Sql;

namespace Frelis.SPO.Provider.SqlServer.Migrations;

/// <summary>Turns tenant mode on or off for existing SQL Server tables with <c>ALTER TABLE</c> (D-88, card P1.F10.3b-2).</summary>
/// <remarks>
/// <para>
/// The shape of every table comes from the catalog of the same database: the primary key, unique constraints, foreign keys (by shape,
/// never by name) and indexes with their <c>filter_definition</c>. Every name read from it is validated as an identifier and quoted by
/// the dialect; a collation must be a plain name. A filter is reused only as this database's own text for the same index. A part
/// FrankenSPO does not rebuild (an index that is not a plain row index, a descending or included column, a foreign key with an action
/// or to another schema) fails closed (SPO1152), named by table and part.
/// </para>
/// <para>
/// Key lengths: in tenant mode the 16-byte tenant column shares every key and index, so an undeclared key text is <c>nvarchar(442)</c>
/// instead of <c>nvarchar(450)</c> and the series key of the counter table is 432 instead of 440 characters
/// (<see cref="SqlServerIndexSizes"/>, P1.F10.3a). Turning the mode on checks the stored texts first (SPO1150) and then shrinks the
/// columns; turning it off grows them back, except a column the target model declares with that very length (an undeclared
/// <c>nvarchar(442)</c> and a declared <c>[SpoMaxLength(442)]</c> look the same in the catalog).
/// </para>
/// <para>
/// The order: checks (SPO1150, SPO1151), then the foreign keys are dropped, then indexes, unique constraints and primary keys; the
/// tenant column is added (filled with the given tenant, then without a default) or dropped; key texts get their new length; keys,
/// indexes and last the foreign keys are created again, which checks every row. A switched table has the tenant column last, where a
/// created one has it first; the schema check does not compare the order of columns.
/// </para>
/// </remarks>
internal static partial class SqlServerTenantSwitch
{
    private const string Provider = "SQL Server";
    private static readonly StringComparer Names = StringComparer.Ordinal;

    /// <param name="connection">The connection.</param>
    /// <param name="transaction">The migration transaction.</param>
    /// <param name="operation">The switch.</param>
    /// <param name="dialect">The dialect with the schema.</param>
    /// <param name="tablePrefix">The application prefix.</param>
    /// <param name="model">The model the migrations lead to, for the declared lengths when the mode is turned off; null keeps none.</param>
    public static void Run(SqlConnection connection, SqlTransaction transaction, SpoMigrationOperation operation, SqlServerDialect dialect, string? tablePrefix,
        SchemaModel? model, Action<string>? write = null)
    {
        var enable = operation.Kind == SpoMigrationOperationKind.EnableTenantMode;
        var kind = operation.Kind.ToString();
        var tenant = operation.Name!;
        var sequence = (tablePrefix ?? string.Empty) + SequenceTable.Name;
        var context = new Context(connection, transaction, dialect, kind);
        var names = TenantSwitchPlan.TableNames(operation, tablePrefix,
            table => context.Exists(table) ? context.Columns(table).Exists(c => Names.Equals(c.Name, tenant)) : null);

        var tables = new List<TenantSwitchPlan.Table>(names.Count);
        var columns = new Dictionary<string, List<Column>>(Names);
        foreach (var name in names)
        {
            context.Check(name, name);
            if (!context.Exists(name))
                throw TenantSwitchPlan.NotConvertible(Provider, kind, name, name);
            columns[name] = context.Columns(name);
            tables.Add(context.Read(name, columns[name]));
        }
        var targets = TenantSwitchPlan.Targets(tables, tenant, enable, Names, Provider, kind);

        // The text columns whose length changes, from the shape before the switch: every key text of 450 characters (or 442 in company
        // mode) on, or 442 (434 in company mode) off unless declared so, and the series key of the counter table.
        var companyMode = model?.CompanyColumn is not null;
        var fromKeyLength = enable
            ? (companyMode ? SqlServerIndexSizes.TenantIndexedStringLength : SqlServerIndexSizes.IndexedStringLength)
            : (companyMode ? SqlServerIndexSizes.CompanyIndexedStringLength : SqlServerIndexSizes.TenantIndexedStringLength);
        var toKeyLength = enable
            ? (companyMode ? SqlServerIndexSizes.CompanyIndexedStringLength : SqlServerIndexSizes.TenantIndexedStringLength)
            : (companyMode ? SqlServerIndexSizes.TenantIndexedStringLength : SqlServerIndexSizes.IndexedStringLength);
        var lengths = new List<(string Table, Column Column, int Length)>();
        foreach (var table in tables)
        {
            var keyed = new HashSet<string>(table.PrimaryKey.Columns.Concat(table.Uniques.SelectMany(static u => u.Columns))
                .Concat(table.Indexes.SelectMany(static i => i.Columns)).Concat(table.ForeignKeys.SelectMany(static k => k.Columns)), Names);
            foreach (var column in columns[table.Name].Where(c => c.Type == "nvarchar" && keyed.Contains(c.Name)))
            {
                if (Names.Equals(table.Name, sequence) && Names.Equals(column.Name, SequenceTable.Key))
                {
                    var hasCompany = model?.CompanyColumn is not null && table.Columns.Contains(model.CompanyColumn, Names);
                    lengths.Add((table.Name, column, SeriesKey.MaxLengthFor(enable, hasCompany)));
                }
                else if (column.Length == fromKeyLength && Declared(model, table.Name, column.Name) != column.Length)
                {
                    lengths.Add((table.Name, column, toKeyLength));
                }
            }
        }

        // Before any DDL: what the switch would make invalid is refused with nothing changed.
        foreach (var table in tables)
        {
            if (enable)
            {
                foreach (var (_, column, length) in lengths.Where(l => Names.Equals(l.Table, table.Name) && l.Length < l.Column.Length))
                {
                    var tooLong = $"SELECT TOP (1) 1 FROM {dialect.QuoteTable(table.Name)} WHERE DATALENGTH({dialect.QuoteIdentifier(column.Name)}) > {N(2 * length)}";
                    if (write is not null)
                        CheckNoRows(write, tooLong, "A key exceeds the tenant limit.");
                    else if (context.HasRow(tooLong))
                        throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.KeyTooLong, Provider, kind, table.Name, column.Name);
                }
            }
            else
            {
                var multipleTenants = $"SELECT 1 FROM (SELECT DISTINCT TOP (2) {dialect.QuoteIdentifier(tenant)} AS t FROM {dialect.QuoteTable(table.Name)}) s HAVING COUNT(*) > 1";
                if (write is not null)
                    CheckNoRows(write, multipleTenants, "A table contains multiple tenants.");
                else if (context.HasRow(multipleTenants))
                    throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.MultipleTenants, Provider, kind, table.Name);
            }
        }

        string T(string table) => dialect.QuoteTable(table);
        string Q(string name) => dialect.QuoteIdentifier(name);
        string List(IEnumerable<string> names) => string.Join(", ", names.Select(Q));

        write ??= context.Execute;
        foreach (var target in targets)
            foreach (var key in target.Before.ForeignKeys)
                write($"ALTER TABLE {T(target.Before.Name)} DROP CONSTRAINT {Q(key.Name)}");
        foreach (var target in targets)
        {
            var table = target.Before.Name;
            foreach (var index in target.Before.Indexes)
                write($"DROP INDEX {Q(index.Name)} ON {T(table)}");
            foreach (var unique in target.Before.Uniques)
                write($"ALTER TABLE {T(table)} DROP CONSTRAINT {Q(unique.Name)}");
            write($"ALTER TABLE {T(table)} DROP CONSTRAINT {Q(target.Before.PrimaryKey.Name)}");
        }

        var renderer = new SqlServerMigrationRenderer(dialect, null);
        foreach (var target in targets)
        {
            var table = target.Before.Name;
            if (enable)
            {
                var column = new SpoMigrationColumn(tenant, SpoStorageType.Guid, false) { Format = operation.GuidFormat, DefaultValue = operation.ExistingRowsTenant!.Value };
                foreach (var sql in renderer.Render(new SpoMigrationOperation(SpoMigrationOperationKind.AddColumn, table) { Column = column }))
                    write(sql);
                // The default filled the rows that are there; a created table in tenant mode has none.
                write($"ALTER TABLE {T(table)} DROP CONSTRAINT {Q(SqlServerDialect.ConstraintName("df", table, [tenant]))}");
            }
            else
            {
                foreach (var sql in renderer.Render(new SpoMigrationOperation(SpoMigrationOperationKind.DropColumn, table) { Name = tenant }))
                    write(sql);
            }
        }
        // ALTER COLUMN states the whole column again: type, the column's own collation and its nullability.
        foreach (var (table, column, length) in lengths)
            write($"ALTER TABLE {T(table)} ALTER COLUMN {Q(column.Name)} nvarchar({N(length)}) COLLATE {ValidatedCollation(column.Collation, table, column.Name, kind)} {(column.Nullable ? "NULL" : "NOT NULL")}");

        foreach (var target in targets)
        {
            var table = target.Before.Name;
            var key = target.PrimaryKey;
            write($"ALTER TABLE {T(table)} ADD CONSTRAINT {Q(key.Name)} PRIMARY KEY {(key.Clustered ? "CLUSTERED" : "NONCLUSTERED")} ({List(key.Columns)})");
            foreach (var (before, after) in target.Uniques)
                write($"ALTER TABLE {T(table)} ADD CONSTRAINT {Q(Rename(table, before.Name, before.Columns, after.Columns, true))} " +
                    $"UNIQUE {(after.Clustered ? "CLUSTERED" : "NONCLUSTERED")} ({List(after.Columns)})");
            foreach (var (before, after) in target.Indexes)
                write($"CREATE {(after.Unique ? "UNIQUE " : string.Empty)}{(after.Clustered ? "CLUSTERED" : "NONCLUSTERED")} INDEX " +
                    $"{Q(Rename(table, before.Name, before.Columns, after.Columns, before.Unique))} ON {T(table)} ({List(after.Columns)})" +
                    (after.Condition is null ? string.Empty : " WHERE " + after.Condition));
        }
        // Named by the convention (P1.F10.2); adding a foreign key checks every row.
        foreach (var target in targets)
            foreach (var key in target.ForeignKeys)
                write($"ALTER TABLE {T(target.Before.Name)} ADD CONSTRAINT {Q(SqlServerDialect.ConstraintName("fk", target.Before.Name, key.Columns))} " +
                    $"FOREIGN KEY ({List(key.Columns)}) REFERENCES {T(key.ReferencedTable)} ({List(key.ReferencedColumns)})");
    }

    // A name of the convention follows the new columns: an index of the model (SchemaNames.Index) or a unique key of a created table
    // (ux_, SqlServerDialect.ConstraintName); any other name is kept.
    internal static string Rename(string table, string name, IReadOnlyList<string> before, IReadOnlyList<string> after, bool unique) =>
        name == SqlServerDialect.ConstraintName("ux", table, before)
            ? SqlServerDialect.ConstraintName("ux", table, after)
            : TenantSwitch.IndexName(name, table, before, after, unique, SqlServerDialect.IdentifierLimit);

    internal static int? Declared(SchemaModel? model, string table, string column) =>
        model?.Tables.FirstOrDefault(t => Names.Equals(t.Name, table))?.Columns.FirstOrDefault(c => Names.Equals(c.Name, column))?.MaxLength;

    private static string N(int value) => value.ToString(CultureInfo.InvariantCulture);

    // A collation SQL Server names with letters, digits and underscores; anything else is not written back.
    [GeneratedRegex("^[A-Za-z0-9_]+$", RegexOptions.CultureInvariant)]
    private static partial Regex PlainCollation();

    internal static string ValidatedCollation(string? collation, string table, string column, string kind)
    {
        if (collation is null)
            return SqlServerActivationChecks.RequiredCollation;
        if (!PlainCollation().IsMatch(collation))
            throw TenantSwitchPlan.NotConvertible(Provider, kind, table, column);
        return collation;
    }

    internal sealed record Column(string Name, string Type, int Length, bool Nullable, string? Collation);

    internal static void CheckNoRows(Action<string> write, string select, string message) =>
        write($"IF EXISTS ({select}) THROW 51001, '{message}', 1");

    internal sealed class Context(SqlConnection connection, SqlTransaction transaction, SqlServerDialect dialect, string kind)
    {
        public bool Exists(string table) => HasRow("SELECT OBJECT_ID(@t, N'U')", table);

        public bool HasRow(string sql, string? table = null)
        {
            using var command = Command(sql, table);
            return command.ExecuteScalar() is not (null or DBNull);
        }

        public void Execute(string sql)
        {
            using var command = Command(sql, null);
            command.ExecuteNonQuery();
        }

        // A name from the catalog reaches SQL only as a validated, quoted identifier; anything else fails closed and names the table.
        public void Check(string table, string name)
        {
            try
            {
                _ = dialect.QuoteIdentifier(name);
            }
            catch (ArgumentException ex)
            {
                throw TenantSwitchPlan.NotConvertible(Provider, kind, table, null, ex);
            }
        }

        public List<Column> Columns(string table)
        {
            var columns = new List<Column>();
            using var command = Command(
                "SELECT c.name, t.name, c.max_length, c.is_nullable, c.collation_name FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id " +
                "WHERE c.object_id = OBJECT_ID(@t) ORDER BY c.column_id", table);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var type = reader.GetString(1);
                var bytes = reader.GetInt16(2);
                columns.Add(new Column(reader.GetString(0), type, type is "nvarchar" or "nchar" && bytes > 0 ? bytes / 2 : bytes, reader.GetBoolean(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4)));
            }
            return columns;
        }

        public TenantSwitchPlan.Table Read(string table, List<Column> columns)
        {
            foreach (var column in columns)
            {
                Check(table, column.Name);
                if (column.Collation is { } collation)
                    _ = ValidatedCollation(collation, table, column.Name, kind);
            }

            var indexColumns = new Dictionary<int, List<string>>();
            using (var command = Command(
                "SELECT ic.index_id, c.name, ic.is_descending_key, ic.is_included_column FROM sys.index_columns ic " +
                "JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id WHERE ic.object_id = OBJECT_ID(@t) " +
                "ORDER BY ic.index_id, ic.key_ordinal", table))
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    var id = reader.GetInt32(0);
                    var name = reader.GetString(1);
                    // A descending or included column is not rebuilt; the empty name marks its index, which is refused below by its own name.
                    if (reader.GetBoolean(2) || reader.GetBoolean(3))
                        name = string.Empty;
                    if (!indexColumns.TryGetValue(id, out var list))
                        indexColumns[id] = list = [];
                    list.Add(name);
                }
            }

            TenantSwitchPlan.Key? primaryKey = null;
            var uniques = new List<TenantSwitchPlan.Key>();
            var indexes = new List<TenantSwitchPlan.Index>();
            using (var command = Command(
                "SELECT i.index_id, i.name, i.is_primary_key, i.is_unique_constraint, i.is_unique, i.type, i.filter_definition FROM sys.indexes i " +
                "WHERE i.object_id = OBJECT_ID(@t) AND i.type > 0 AND i.is_hypothetical = 0 ORDER BY i.name", table))
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    var name = reader.GetString(1);
                    Check(table, name);
                    var type = reader.GetByte(5);
                    var keyColumns = indexColumns.GetValueOrDefault(reader.GetInt32(0)) ?? [];
                    // Only row-store indexes of plain ascending key columns: clustered (1) or nonclustered (2).
                    if (type is not (1 or 2) || keyColumns.Count == 0 || keyColumns.Contains(string.Empty))
                        throw TenantSwitchPlan.NotConvertible(Provider, kind, table, name);
                    var clustered = type == 1;
                    if (reader.GetBoolean(2))
                        primaryKey = new TenantSwitchPlan.Key(name, keyColumns, clustered);
                    else if (reader.GetBoolean(3))
                        uniques.Add(new TenantSwitchPlan.Key(name, keyColumns, clustered));
                    else
                        indexes.Add(new TenantSwitchPlan.Index(name, keyColumns, reader.GetBoolean(4), reader.IsDBNull(6) ? null : reader.GetString(6), clustered));
                }
            }
            if (primaryKey is null)
                throw TenantSwitchPlan.NotConvertible(Provider, kind, table, table);

            var foreignKeys = new List<(int Id, string Name, string Table, List<string> Columns, List<string> Referenced)>();
            using (var command = Command(
                "SELECT f.object_id, f.name, OBJECT_NAME(f.referenced_object_id), OBJECT_SCHEMA_NAME(f.referenced_object_id), f.delete_referential_action, " +
                "f.update_referential_action FROM sys.foreign_keys f WHERE f.parent_object_id = OBJECT_ID(@t) ORDER BY f.name", table))
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    var name = reader.GetString(1);
                    var referenced = reader.GetString(2);
                    Check(table, name);
                    Check(table, referenced);
                    // FrankenSPO writes foreign keys without an action (D-83); a table of another schema is outside the switch.
                    if (reader.GetByte(4) != 0 || reader.GetByte(5) != 0 || !string.Equals(reader.GetString(3), dialect.SchemaName, StringComparison.Ordinal))
                        throw TenantSwitchPlan.NotConvertible(Provider, kind, table, name);
                    foreignKeys.Add((reader.GetInt32(0), name, referenced, [], []));
                }
            }
            using (var command = Command(
                "SELECT k.constraint_object_id, pc.name, rc.name FROM sys.foreign_key_columns k " +
                "JOIN sys.columns pc ON pc.object_id = k.parent_object_id AND pc.column_id = k.parent_column_id " +
                "JOIN sys.columns rc ON rc.object_id = k.referenced_object_id AND rc.column_id = k.referenced_column_id " +
                "WHERE k.parent_object_id = OBJECT_ID(@t) ORDER BY k.constraint_object_id, k.constraint_column_id", table))
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    var key = foreignKeys.Find(k => k.Id == reader.GetInt32(0));
                    var from = reader.GetString(1);
                    var to = reader.GetString(2);
                    Check(table, from);
                    Check(table, to);
                    key.Columns?.Add(from);
                    key.Referenced?.Add(to);
                }
            }

            // The tables whose foreign keys refer to this one; one of another schema is named with its schema, so it is never in the switch.
            var referencedBy = new List<string>();
            using (var command = Command(
                "SELECT DISTINCT CASE WHEN OBJECT_SCHEMA_NAME(f.parent_object_id) = @s THEN OBJECT_NAME(f.parent_object_id) " +
                "ELSE OBJECT_SCHEMA_NAME(f.parent_object_id) + N'.' + OBJECT_NAME(f.parent_object_id) END FROM sys.foreign_keys f " +
                "WHERE f.referenced_object_id = OBJECT_ID(@t) AND f.parent_object_id <> f.referenced_object_id", table))
            {
                command.Parameters.Add(new SqlParameter("@s", SqlDbType.NVarChar, 128) { Value = dialect.SchemaName });
                using var reader = command.ExecuteReader();
                while (reader.Read())
                    referencedBy.Add(reader.GetString(0));
            }

            return new TenantSwitchPlan.Table(table, [.. columns.Select(static c => c.Name)], primaryKey, uniques, indexes,
                foreignKeys.ConvertAll(static k => new TenantSwitchPlan.ForeignKey(k.Name, k.Columns, k.Table, k.Referenced)), referencedBy);
        }

        private SqlCommand Command(string sql, string? table)
        {
            var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            if (table is not null)
                command.Parameters.Add(new SqlParameter("@t", SqlDbType.NVarChar, 600) { Value = dialect.QuoteTable(table) });
            return command;
        }
    }
}
