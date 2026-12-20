using System.Globalization;
using Npgsql;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Provider.PostgreSQL.Sql;

namespace Frelis.SPO.Provider.PostgreSQL.Migrations;

/// <summary>Turns tenant mode on or off for existing PostgreSQL tables with <c>ALTER TABLE</c> (D-88, card P1.F10.3b-2).</summary>
/// <remarks>
/// <para>
/// The shape of every table comes from the catalog of the same database: the primary key, unique constraints, foreign keys (by shape,
/// never by name: a database created before card P1.F10.2 has PostgreSQL's own names such as <c>&lt;table&gt;_&lt;col&gt;_fkey</c>)
/// and indexes with the text of their condition from <c>pg_get_expr</c>. Every name read from it is validated as an identifier and
/// quoted by the dialect. A condition is reused only as this database's own text for the same index. A part FrankenSPO does not
/// rebuild (an expression or <c>INCLUDE</c> index, another access method, operator class, collation or sort order, an exclusion or
/// deferrable key, a foreign key with an action or <c>MATCH FULL</c>) fails closed (SPO1152), named by table and part.
/// </para>
/// <para>
/// The checks run before any DDL: a series key longer than the tenant-mode limit (SPO1150) and, turning the mode off, a table with
/// more than one tenant (SPO1151). Then the foreign keys are dropped, then indexes, unique constraints and primary keys; the tenant
/// column is added (filled with the given tenant, then without a default) or dropped; the counter table's series key gets its new
/// length; keys, indexes and last the foreign keys are created again, which checks every row. A switched table has the tenant column
/// last, where a created one has it first; the schema check does not compare the order of columns.
/// </para>
/// </remarks>
internal static class PostgreSqlTenantSwitch
{
    private const string Provider = "PostgreSQL";
    private static readonly PostgreSqlDialect Dialect = PostgreSqlDialect.Instance;
    private static readonly StringComparer Names = StringComparer.Ordinal;

    public static void Run(NpgsqlConnection connection, NpgsqlTransaction transaction, SpoMigrationOperation operation, string? tablePrefix, string? companyColumn = null, Action<string>? write = null)
    {
        // D-135: the switch reads the shape of its tables in the current schema only; a table in a named schema is refused, not half done.
        if (operation.Tables.Concat(operation.Links).FirstOrDefault(static t => t.Contains('.', StringComparison.Ordinal)) is { } elsewhere)
            throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.Refused, "PostgreSQL", operation.Kind.ToString(), elsewhere, null);
        var enable = operation.Kind == SpoMigrationOperationKind.EnableTenantMode;
        var kind = operation.Kind.ToString();
        var tenant = operation.Name!;
        var sequence = (tablePrefix ?? string.Empty) + SequenceTable.Name;
        var names = TenantSwitchPlan.TableNames(operation, tablePrefix,
            table => Exists(connection, transaction, table) ? Columns(connection, transaction, table).Contains(tenant, Names) : null);

        var tables = new List<TenantSwitchPlan.Table>(names.Count);
        foreach (var name in names)
        {
            Check(name, name, kind);
            if (!Exists(connection, transaction, name))
                throw TenantSwitchPlan.NotConvertible(Provider, kind, name, name);
            tables.Add(Read(connection, transaction, name, kind));
        }
        var targets = TenantSwitchPlan.Targets(tables, tenant, enable, Names, Provider, kind);

        // Before any DDL: what the switch would make invalid is refused with nothing changed.
        foreach (var table in tables)
        {
            if (enable && Names.Equals(table.Name, sequence))
            {
                var hasCompany = companyColumn is not null && table.Columns.Contains(companyColumn, Names);
                var tooLong = $"SELECT 1 FROM {Q(table.Name)} WHERE length({Q(SequenceTable.Key)}) > {N(SeriesKey.MaxLengthFor(true, hasCompany))} LIMIT 1";
                if (write is not null)
                    CheckNoRows(write, tooLong, "A series key exceeds the tenant limit.");
                else if (HasRow(connection, transaction, tooLong))
                    throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.KeyTooLong, Provider, kind, table.Name, SequenceTable.Key);
            }
            if (!enable)
            {
                var multipleTenants = $"SELECT DISTINCT {Q(tenant)} FROM {Q(table.Name)} LIMIT 1 OFFSET 1";
                if (write is not null)
                    CheckNoRows(write, multipleTenants, "A table contains multiple tenants.");
                else if (HasRow(connection, transaction, multipleTenants))
                    throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.MultipleTenants, Provider, kind, table.Name);
            }
        }

        write ??= sql => Execute(connection, transaction, sql);
        foreach (var target in targets)
            foreach (var key in target.Before.ForeignKeys)
                write($"ALTER TABLE {Q(target.Before.Name)} DROP CONSTRAINT {Q(key.Name)}");
        foreach (var target in targets)
        {
            var table = Q(target.Before.Name);
            foreach (var index in target.Before.Indexes)
                write($"DROP INDEX {Q(index.Name)}");
            foreach (var unique in target.Before.Uniques)
                write($"ALTER TABLE {table} DROP CONSTRAINT {Q(unique.Name)}");
            write($"ALTER TABLE {table} DROP CONSTRAINT {Q(target.Before.PrimaryKey.Name)}");
        }

        var renderer = new PostgreSqlMigrationRenderer(null);
        foreach (var target in targets)
        {
            var table = target.Before.Name;
            if (enable)
            {
                var column = new SpoMigrationColumn(tenant, SpoStorageType.Guid, false) { Format = operation.GuidFormat, DefaultValue = operation.ExistingRowsTenant!.Value };
                foreach (var sql in renderer.Render(new SpoMigrationOperation(SpoMigrationOperationKind.AddColumn, table) { Column = column }))
                    write(sql);
                write($"ALTER TABLE {Q(table)} ALTER COLUMN {Q(tenant)} DROP DEFAULT");
            }
            else
                write($"ALTER TABLE {Q(table)} DROP COLUMN {Q(tenant)}");
            if (Names.Equals(table, sequence))
            {
                var hasCompany = companyColumn is not null && target.Before.Columns.Contains(companyColumn, Names);
                var key = new SpoMigrationColumn(SequenceTable.Key, SpoStorageType.String, false) { MaxLength = SeriesKey.MaxLengthFor(enable, hasCompany) };
                foreach (var sql in renderer.Render(new SpoMigrationOperation(SpoMigrationOperationKind.ChangeMaxLength, table) { Column = key }))
                    write(sql);
            }
        }

        foreach (var target in targets)
        {
            var table = target.Before.Name;
            write($"ALTER TABLE {Q(table)} ADD CONSTRAINT {Q(target.PrimaryKey.Name)} PRIMARY KEY ({List(target.PrimaryKey.Columns)})");
            foreach (var (before, after) in target.Uniques)
                write($"ALTER TABLE {Q(table)} ADD CONSTRAINT {Q(UniqueName(table, before, after))} UNIQUE ({List(after.Columns)})");
            foreach (var (before, after) in target.Indexes)
            {
                var name = TenantSwitch.IndexName(before.Name, table, before.Columns, after.Columns, before.Unique, Dialect.MaxIdentifierLength);
                write($"CREATE {(after.Unique ? "UNIQUE " : string.Empty)}INDEX {Q(name)} ON {Q(table)} ({List(after.Columns)})" +
                    (after.Condition is null ? string.Empty : " WHERE " + after.Condition));
            }
        }
        // Named by the convention (P1.F10.2) and deferrable, as every foreign key a migration adds; adding one checks every row.
        foreach (var target in targets)
            foreach (var key in target.ForeignKeys)
                Execute(connection, transaction,
                    $"ALTER TABLE {Q(target.Before.Name)} ADD CONSTRAINT {Q(TenantSwitch.ForeignKeyName(target.Before.Name, key.Columns, Dialect.MaxIdentifierLength))} " +
                    $"FOREIGN KEY ({List(key.Columns)}) REFERENCES {Q(key.ReferencedTable)} ({List(key.ReferencedColumns)}) DEFERRABLE INITIALLY IMMEDIATE");
    }

    // PostgreSQL names an unnamed unique constraint <table>_<columns>_key; that name follows the new columns when it fits, any other
    // name is kept.
    internal static string UniqueName(string table, TenantSwitchPlan.Key before, TenantSwitchPlan.Key after)
    {
        static string Default(string table, IEnumerable<string> columns) => table + "_" + string.Join("_", columns) + "_key";
        var name = Default(table, after.Columns);
        return before.Name == Default(table, before.Columns) && name.Length <= Dialect.MaxIdentifierLength ? name : before.Name;
    }

    internal static TenantSwitchPlan.Table Read(NpgsqlConnection connection, NpgsqlTransaction transaction, string table, string kind)
    {
        var columns = Columns(connection, transaction, table);
        foreach (var column in columns)
            Check(table, column, kind);

        TenantSwitchPlan.Key? primaryKey = null;
        var uniques = new List<TenantSwitchPlan.Key>();
        var foreignKeys = new List<TenantSwitchPlan.ForeignKey>();
        const string constraints = """
            SELECT k.conname::text, k.contype::text, k.condeferrable, k.confupdtype::text, k.confdeltype::text, k.confmatchtype::text,
              coalesce(r.relname::text, ''), coalesce(r.relnamespace = t.relnamespace, true),
              coalesce(ix.indexprs IS NOT NULL OR ix.indpred IS NOT NULL OR ix.indnkeyatts <> ix.indnatts, false),
              ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY AS x(attnum, ord)
                JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord),
              ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY AS x(attnum, ord)
                JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord)
            FROM pg_constraint k JOIN pg_class t ON t.oid = k.conrelid
            LEFT JOIN pg_class r ON r.oid = k.confrelid
            LEFT JOIN pg_index ix ON ix.indexrelid = k.conindid AND k.contype IN ('p', 'u')
            WHERE t.relnamespace = to_regnamespace(current_schema()) AND t.relname = @t AND k.contype IN ('p', 'u', 'f', 'x')
            ORDER BY k.conname
            """;
        using (var command = Command(connection, transaction, constraints, table))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                var name = reader.GetString(0);
                var type = reader.GetString(1);
                var keyColumns = reader.GetFieldValue<string[]>(9);
                Check(table, name, kind);
                foreach (var column in keyColumns)
                    Check(table, column, kind);
                if (type == "x")
                    throw TenantSwitchPlan.NotConvertible(Provider, kind, table, name);
                if (type == "f")
                {
                    var referenced = reader.GetString(6);
                    var referencedColumns = reader.GetFieldValue<string[]>(10);
                    Check(table, referenced, kind);
                    foreach (var column in referencedColumns)
                        Check(table, column, kind);
                    // FrankenSPO writes foreign keys without an action and with MATCH SIMPLE (D-83); another schema is outside the switch.
                    if (reader.GetString(3) != "a" || reader.GetString(4) != "a" || reader.GetString(5) != "s" || !reader.GetBoolean(7))
                        throw TenantSwitchPlan.NotConvertible(Provider, kind, table, name);
                    foreignKeys.Add(new TenantSwitchPlan.ForeignKey(name, keyColumns, referenced, referencedColumns));
                    continue;
                }
                if (reader.GetBoolean(2) || reader.GetBoolean(8))
                    throw TenantSwitchPlan.NotConvertible(Provider, kind, table, name);
                if (type == "p")
                    primaryKey = new TenantSwitchPlan.Key(name, keyColumns);
                else
                    uniques.Add(new TenantSwitchPlan.Key(name, keyColumns));
            }
        }
        if (primaryKey is null)
            throw TenantSwitchPlan.NotConvertible(Provider, kind, table, table);

        var indexes = new List<TenantSwitchPlan.Index>();
        // An index that belongs to a key or unique constraint is rebuilt with it. Plain means: key columns only, b-tree, ascending,
        // the default operator class and the column's own collation.
        const string indexQuery = """
            SELECT i.relname::text, x.indisunique, pg_get_expr(x.indpred, x.indrelid),
              ARRAY(SELECT a.attname::text FROM unnest(x.indkey::int2[]) WITH ORDINALITY AS k(attnum, ord)
                JOIN pg_attribute a ON a.attrelid = x.indrelid AND a.attnum = k.attnum WHERE k.ord <= x.indnkeyatts ORDER BY k.ord),
              (x.indexprs IS NULL AND x.indnkeyatts = x.indnatts AND m.amname = 'btree'
                AND NOT EXISTS (SELECT 1 FROM unnest(x.indoption::int2[]) AS o(v) WHERE o.v <> 0)
                AND NOT EXISTS (SELECT 1 FROM unnest(x.indclass::oid[]) AS c(v) JOIN pg_opclass p ON p.oid = c.v WHERE NOT p.opcdefault)
                AND NOT EXISTS (SELECT 1 FROM unnest(x.indkey::int2[], x.indcollation::oid[]) AS k(attnum, coll)
                  JOIN pg_attribute a ON a.attrelid = x.indrelid AND a.attnum = k.attnum WHERE k.coll <> 0 AND k.coll <> a.attcollation))
            FROM pg_index x JOIN pg_class t ON t.oid = x.indrelid JOIN pg_class i ON i.oid = x.indexrelid JOIN pg_am m ON m.oid = i.relam
            WHERE t.relnamespace = to_regnamespace(current_schema()) AND t.relname = @t
              AND NOT EXISTS (SELECT 1 FROM pg_constraint k WHERE k.conindid = x.indexrelid AND k.conrelid = x.indrelid AND k.contype IN ('p', 'u', 'x'))
            ORDER BY i.relname
            """;
        using (var command = Command(connection, transaction, indexQuery, table))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                var name = reader.GetString(0);
                Check(table, name, kind);
                if (!reader.GetBoolean(4))
                    throw TenantSwitchPlan.NotConvertible(Provider, kind, table, name);
                var indexColumns = reader.GetFieldValue<string[]>(3);
                foreach (var column in indexColumns)
                    Check(table, column, kind);
                indexes.Add(new TenantSwitchPlan.Index(name, indexColumns, reader.GetBoolean(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
            }
        }

        // The tables whose foreign keys refer to this one; one of another schema is named with its schema, so it is never in the switch.
        var referencedBy = new List<string>();
        const string incoming = """
            SELECT DISTINCT CASE WHEN t.relnamespace = r.relnamespace THEN t.relname::text ELSE n.nspname::text || '.' || t.relname::text END
            FROM pg_constraint k JOIN pg_class t ON t.oid = k.conrelid JOIN pg_class r ON r.oid = k.confrelid JOIN pg_namespace n ON n.oid = t.relnamespace
            WHERE k.contype = 'f' AND r.relnamespace = to_regnamespace(current_schema()) AND r.relname = @t AND t.oid <> r.oid
            """;
        using (var command = Command(connection, transaction, incoming, table))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
                referencedBy.Add(reader.GetString(0));
        }

        return new TenantSwitchPlan.Table(table, columns, primaryKey, uniques, indexes, foreignKeys, referencedBy);
    }

    internal static List<string> Columns(NpgsqlConnection connection, NpgsqlTransaction transaction, string table)
    {
        const string sql = """
            SELECT a.attname::text FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid
            WHERE c.relnamespace = to_regnamespace(current_schema()) AND c.relname = @t AND a.attnum > 0 AND NOT a.attisdropped ORDER BY a.attnum
            """;
        var columns = new List<string>();
        using var command = Command(connection, transaction, sql, table);
        using var reader = command.ExecuteReader();
        while (reader.Read())
            columns.Add(reader.GetString(0));
        return columns;
    }

    internal static bool Exists(NpgsqlConnection connection, NpgsqlTransaction transaction, string table) =>
        HasRow(connection, transaction, "SELECT 1 FROM pg_class c WHERE c.relnamespace = to_regnamespace(current_schema()) AND c.relname = @t AND c.relkind = 'r'", table);

    // Named apart from Exists(table): with the same name, a call with SQL alone bound to the table overload and checked nothing.
    internal static bool HasRow(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, string? table = null)
    {
        using var command = Command(connection, transaction, sql, table);
        return command.ExecuteScalar() is not (null or DBNull);
    }

    internal static void CheckNoRows(Action<string> write, string select, string message) =>
        write($"DO $spo_guard$ BEGIN IF EXISTS ({select}) THEN RAISE EXCEPTION '{message}'; END IF; END; $spo_guard$");

    // A name from the catalog reaches SQL only as a validated, quoted identifier; anything else fails closed and names the table.
    internal static void Check(string table, string name, string kind)
    {
        try
        {
            _ = Q(name);
        }
        catch (ArgumentException ex)
        {
            throw TenantSwitchPlan.NotConvertible(Provider, kind, table, null, ex);
        }
    }

    private static string Q(string identifier) => Dialect.QuoteIdentifier(identifier);

    private static string List(IEnumerable<string> columns) => string.Join(", ", columns.Select(Q));

    private static string N(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static NpgsqlCommand Command(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, string? table)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        if (table is not null)
            command.Parameters.AddWithValue("t", table);
        return command;
    }

    internal static void Execute(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql)
    {
        using var command = Command(connection, transaction, sql, null);
        command.ExecuteNonQuery();
    }
}
