using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Provider.SQLite.Sql;

namespace Frelis.SPO.Provider.SQLite.Migrations;

/// <summary>Turns tenant mode on or off for existing SQLite tables by rebuilding them (D-88, card P1.F10.3b-1).</summary>
/// <remarks>
/// <para>
/// The shape of every table comes from the catalog of the same database: columns with their declared types and defaults, the primary
/// key, foreign keys by shape and indexes with their conditions. Every name read from it is validated as an identifier and quoted by the
/// dialect; a declared type must be plain words; a default and an index condition are reused only as this database's own text for the
/// same table, never taken from the snapshot or from input. A part FrankenSPO does not rebuild (an expression index, a check, a
/// generated column, an <c>ON DELETE</c> action, a foreign key to a table outside the switch, a trigger on a rebuilt table, a partial index whose condition cannot be read exactly, a view the new shape leaves unreadable) fails closed (SPO1152).
/// </para>
/// <para>
/// The checks run before any DDL: a series key longer than the tenant-mode limit (SPO1150) and, turning the mode off, a table with
/// more than one tenant (SPO1151). Then every table is created under a temporary name, filled, the old tables are dropped, the new ones
/// renamed and their indexes created. SQLite changes the shape of a table only this way, and only with foreign-key enforcement off,
/// which can be set only outside a transaction: the caller turns it off before the migration transaction begins
/// (<see cref="SqliteMigrationExecutor.NeedsForeignKeysOff"/>), and the executor's <c>foreign_key_check</c> decides at the end.
/// </para>
/// </remarks>
internal static partial class SqliteTenantSwitch
{
    private const string Provider = "SQLite";
    private static readonly SqliteDialect Dialect = SqliteDialect.Instance;

    public static void Run(SqliteConnection connection, SqliteTransaction transaction, SpoMigrationOperation operation, string? tablePrefix, string? companyColumn = null, Action<string>? write = null)
    {
        var enable = operation.Kind == SpoMigrationOperationKind.EnableTenantMode;
        var kind = operation.Kind.ToString();
        var tenant = operation.Name!;
        var prefix = tablePrefix ?? string.Empty;
        var names = new List<string>(operation.Tables.Select(t => prefix + t));
        // FrankenSPO's counter table goes with the switch when it exists in the shape before it. A model in tenant mode creates it in the
        // tenant shape (SqliteMigrationExecutor.TenantShaped), so on a replay it can be switched already, and is left as it is.
        var sequence = prefix + SequenceTable.Name;
        if (!names.Contains(sequence, StringComparer.OrdinalIgnoreCase) && Exists(connection, transaction, sequence)
            && HasColumn(connection, transaction, sequence, tenant) != enable)
            names.Add(sequence);

        var tables = new List<CatalogTable>(names.Count);
        foreach (var name in names)
        {
            Check(name, name, kind);
            if (!Exists(connection, transaction, name))
                throw NotConvertible(kind, name, name);
            tables.Add(Read(connection, transaction, name, kind));
        }
        var byName = tables.ToDictionary(static t => t.Name, StringComparer.OrdinalIgnoreCase);

        // Before any DDL: what the switch would make invalid is refused with nothing changed.
        foreach (var table in tables)
        {
            var hasTenant = table.Columns.Exists(c => Same(c.Name, tenant));
            if (enable == hasTenant)
                throw NotConvertible(kind, table.Name, tenant);
            if (enable && Same(table.Name, sequence))
            {
                var hasCompany = companyColumn is not null && table.Columns.Exists(c => Same(c.Name, companyColumn));
                var tooLong = LongerThanSql(table.Name, SequenceTable.Key, SeriesKey.MaxLengthFor(true, hasCompany));
                if (write is not null)
                    CheckNoRows(write, tooLong);
                else if (Scalar(connection, transaction, tooLong, null) is not null)
                    throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.KeyTooLong, Provider, kind, table.Name, SequenceTable.Key);
            }
            if (!enable)
            {
                var multipleTenants = $"SELECT 0 FROM (SELECT DISTINCT {Q(tenant)} FROM {Q(table.Name)} LIMIT 1 OFFSET 1)";
                if (write is not null)
                    CheckNoRows(write, multipleTenants);
                else if (Scalar(connection, transaction, multipleTenants, null) is not null)
                    throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.MultipleTenants, Provider, kind, table.Name);
            }
        }

        var targets = tables.ConvertAll(table => enable ? Enable(table, tenant, operation, byName, kind) : Disable(table, tenant, byName, kind));
        Rebuild(connection, transaction, tables.ConvertAll(static t => t.Name), targets, "spo_tenant_switch_", kind, write);
    }

    /// <summary>
    /// Replaces the tables with their targets: each is created under a temporary name and filled, the old tables are dropped, the new
    /// ones renamed and their indexes created. A unique index that the rows that are there break fails as SPO1152, named by table and index.
    /// </summary>
    /// <param name="temporary">The start of the temporary names: a name no application table has, in the prefix-free system namespace of FrankenSPO.</param>
    internal static void Rebuild(SqliteConnection connection, SqliteTransaction transaction, IReadOnlyList<string> tables, IReadOnlyList<Target> targets,
        string temporary, string kind, Action<string>? write = null)
    {
        string Temporary(int position) => temporary + position.ToString(CultureInfo.InvariantCulture);
        // Dropping a table drops its triggers and the rebuild does not write them again: refused before anything changes.
        foreach (var table in tables)
            if (Scalar(connection, transaction, "SELECT 1 FROM sqlite_master WHERE type = 'trigger' AND tbl_name = $t LIMIT 1", table) is not null)
                throw NotConvertible(kind, table, table);
        // Views that read now are read again after the rebuild: one that names a column the new shape lacks fails the migration.
        var views = new List<string>();
        using (var command = Command(connection, transaction, "SELECT name FROM sqlite_master WHERE type = 'view'", null))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
                views.Add(reader.GetString(0));
        }
        views.RemoveAll(view => !Reads(connection, transaction, view));
        var scripting = write is not null;
        write ??= sql => Execute(connection, transaction, sql);
        for (var i = 0; i < targets.Count; i++)
        {
            write(targets[i].Create(Temporary(i)));
            write(targets[i].Copy(Temporary(i)));
        }
        foreach (var table in tables)
            write($"DROP TABLE {Q(table)}");
        // A view that reads a rebuilt table (an application's own, which no migration drops) names a table that does not exist between
        // the drop and the rename; the rename would refuse it. The legacy mode skips that check, and the view reads the new table by name.
        var legacy = Convert.ToInt64(Scalar(connection, transaction, "PRAGMA legacy_alter_table", null), CultureInfo.InvariantCulture);
        write("PRAGMA legacy_alter_table = ON");
        try
        {
            for (var i = 0; i < targets.Count; i++)
                write($"ALTER TABLE {Q(Temporary(i))} RENAME TO {Q(targets[i].Name)}");
        }
        finally
        {
            write($"PRAGMA legacy_alter_table = {(legacy != 0 ? "ON" : "OFF")}");
        }
        foreach (var target in targets)
        {
            if (target.Sequence is { } sequence)
                RestoreSequence(connection, transaction, target.Name, sequence, scripting ? write : null);
        }
        foreach (var target in targets)
            foreach (var (name, sql) in target.Indexes)
            {
                try
                {
                    write(sql);
                }
                catch (SqliteException ex) when (ex.SqliteErrorCode == ConstraintError)
                {
                    throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.TableNotConvertible, Provider, kind, target.Name, name, ex);
                }
            }
        // After the indexes: a view may name one (INDEXED BY) and reads only once it is back.
        foreach (var view in views)
        {
            if (scripting)
                write($"SELECT * FROM {QuoteCatalogName(view)} LIMIT 0");
            else if (!Reads(connection, transaction, view))
                throw NotConvertible(kind, tables.Count > 0 ? tables[0] : view, view);
        }
    }

    private static void RestoreSequence(SqliteConnection connection, SqliteTransaction transaction, string table, long sequence, Action<string>? script)
    {
        if (script is not null)
        {
            // A script connection is read-only, so the restoration is part of the script; the high-water value stays max(seq, saved).
            var name = "'" + table.Replace("'", "''", StringComparison.Ordinal) + "'";
            var value = sequence.ToString(CultureInfo.InvariantCulture);
            script($"UPDATE sqlite_sequence SET seq = max(seq, {value}) WHERE name = {name}");
            script($"INSERT INTO sqlite_sequence (name, seq) SELECT {name}, {value} WHERE NOT EXISTS (SELECT 1 FROM sqlite_sequence WHERE name = {name})");
            return;
        }
        using var update = Command(connection, transaction, "UPDATE sqlite_sequence SET seq = max(seq, $seq) WHERE name = $t", table);
        update.Parameters.AddWithValue("$seq", sequence);
        if (update.ExecuteNonQuery() != 0)
            return;

        using var insert = Command(connection, transaction, "INSERT INTO sqlite_sequence (name, seq) VALUES ($t, $seq)", table);
        insert.Parameters.AddWithValue("$seq", sequence);
        insert.ExecuteNonQuery();
    }

    // A name read from the catalog is not an application name: it may hold a space or a quote, so it is escaped, not validated.
    private static string QuoteCatalogName(string name) => "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private static bool Reads(SqliteConnection connection, SqliteTransaction transaction, string view)
    {
        try
        {
            Execute(connection, transaction, $"SELECT * FROM {QuoteCatalogName(view)} LIMIT 0");
            return true;
        }
        catch (SqliteException)
        {
            return false;
        }
    }

    /// <summary>SQLITE_CONSTRAINT: creating a unique index over rows that hold the same values twice.</summary>
    private const int ConstraintError = 19;

    private static Target Enable(CatalogTable table, string tenant, SpoMigrationOperation operation, Dictionary<string, CatalogTable> all, string kind)
    {
        var tenantSchema = new SchemaColumn(tenant, SpoStorageType.Guid, false,
            Enum.TryParse<SpoGuidFormat>(operation.GuidFormat, out var format) ? format : default);
        var literal = SqliteMigrationRenderer.Literal(
            new SpoMigrationColumn(tenant, SpoStorageType.Guid, false) { Format = operation.GuidFormat, DefaultValue = operation.ExistingRowsTenant!.Value },
            tenantSchema, table.Name);
        var columns = new List<string> { $"{Q(tenant)} {Dialect.ColumnType(tenantSchema)} NOT NULL" };
        columns.AddRange(table.Columns.Select(Definition));
        var key = TenantSwitch.Lead(tenant, table.PrimaryKey);
        var foreignKeys = table.ForeignKeys.ConvertAll(fk =>
        {
            var referenced = Referenced(fk, all, table, kind);
            var from = TenantSwitch.Lead(tenant, fk.Columns);
            return (from, fk.Table, TenantSwitch.Lead(tenant, referenced));
        });
        var uniques = table.Uniques.ConvertAll(u => TenantSwitch.Lead(tenant, u));
        var indexes = table.Indexes.ConvertAll(index =>
        {
            var newColumns = TenantSwitch.Lead(tenant, index.Columns);
            return CreateIndex(TenantSwitch.IndexName(index.Name, table.Name, index.Columns, newColumns, index.Unique, Dialect.MaxIdentifierLength),
                table.Name, newColumns, index.Unique, index.Condition);
        });
        var copied = table.Columns.Select(c => Q(c.Name)).ToList();
        return new Target(table.Name, columns, key, foreignKeys, uniques, indexes,
            [Q(tenant), .. copied], [literal, .. copied]);
    }

    private static Target Disable(CatalogTable table, string tenant, Dictionary<string, CatalogTable> all, string kind)
    {
        var comparer = StringComparer.OrdinalIgnoreCase;
        string[] Without(IReadOnlyList<string> columns, string part) => TenantSwitch.Unlead(tenant, columns, comparer) ?? throw NotConvertible(kind, table.Name, part);
        var kept = table.Columns.Where(c => !Same(c.Name, tenant)).ToList();
        var key = Without(table.PrimaryKey, string.Join(", ", table.PrimaryKey));
        var foreignKeys = table.ForeignKeys.ConvertAll(fk =>
        {
            var part = string.Join(", ", fk.Columns);
            return (Without(fk.Columns, part), fk.Table, Without(Referenced(fk, all, table, kind), part));
        });
        var uniques = table.Uniques.ConvertAll(u => Without(u, string.Join(", ", u)));
        var indexes = table.Indexes.ConvertAll(index =>
        {
            var newColumns = Without(index.Columns, index.Name);
            return CreateIndex(TenantSwitch.IndexName(index.Name, table.Name, index.Columns, newColumns, index.Unique, Dialect.MaxIdentifierLength),
                table.Name, newColumns, index.Unique, index.Condition);
        });
        var copied = kept.Select(c => Q(c.Name)).ToList();
        return new Target(table.Name, [.. kept.Select(Definition)], key, foreignKeys, uniques, indexes, copied, copied);
    }

    // The referred columns of a foreign key; a key that names none refers to the primary key of its table. The referred table must be
    // one the switch rebuilds, or its key would not match the new foreign key.
    private static IReadOnlyList<string> Referenced(CatalogForeignKey key, Dictionary<string, CatalogTable> all, CatalogTable table, string kind)
    {
        if (!all.TryGetValue(key.Table, out var target))
            throw NotConvertible(kind, table.Name, string.Join(", ", key.Columns));
        return key.Referenced.Any(string.IsNullOrEmpty) ? target.PrimaryKey : key.Referenced;
    }

    internal static string Definition(CatalogColumn column)
    {
        var text = new StringBuilder(Q(column.Name));
        if (column.Type.Length > 0)
            text.Append(' ').Append(column.Type);
        if (column.NotNull)
            text.Append(" NOT NULL");
        if (column.Default is not null)
            text.Append(" DEFAULT ").Append(column.Default);
        // D-154: a FrankenSPO collation stays with its column, so its order and its indexes are what they were.
        if (column.Collation is not null)
            text.Append(" COLLATE ").Append(Q(column.Collation));
        return text.ToString();
    }

    internal static (string Name, string Sql) CreateIndex(string name, string table, IReadOnlyList<string> columns, bool unique, string? condition)
    {
        var text = new StringBuilder(unique ? "CREATE UNIQUE INDEX " : "CREATE INDEX ").Append(Q(name)).Append(" ON ").Append(Q(table))
            .Append(" (").Append(string.Join(", ", columns.Select(Q))).Append(')');
        if (condition is not null)
            text.Append(" WHERE ").Append(condition);
        return (name, text.ToString());
    }

    internal static CatalogTable Read(SqliteConnection connection, SqliteTransaction transaction, string table, string kind,
        bool allowGeneratedKey = false)
    {
        var sql = Scalar(connection, transaction, "SELECT sql FROM sqlite_master WHERE type = 'table' AND name = $t", table) as string ?? string.Empty;
        // FrankenSPO writes none of these; a table that has one would lose it in the rebuild, so the switch refuses it. Its own
        // collations (D-154) are read per column below and written again, so only another collation is refused.
        var tableDefinition = Unquoted(OwnCollation().Replace(sql, " "));
        var autoIncrement = allowGeneratedKey && AutoIncrement().IsMatch(tableDefinition)
            && !tableDefinition.Contains("--", StringComparison.Ordinal) && !tableDefinition.Contains("/*", StringComparison.Ordinal);
        foreach (Match part in Unsupported().Matches(tableDefinition))
            if (!autoIncrement || !Same(part.Value, "AUTOINCREMENT"))
                throw NotConvertible(kind, table, part.Value.ToUpperInvariant());

        var columns = new List<(int Position, CatalogColumn Column)>();
        var key = new List<(int Position, string Name)>();
        var collations = new List<Core.Text.TextCollation>();
        using (var command = Command(connection, transaction, "SELECT name, type, \"notnull\", dflt_value, pk, hidden, cid FROM pragma_table_xinfo($t)", table))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                var name = reader.GetString(0);
                Check(table, name, kind);
                if (reader.GetInt64(5) != 0)
                    throw NotConvertible(kind, table, name);
                var type = reader.GetString(1);
                if (!PlainType().IsMatch(type))
                    throw NotConvertible(kind, table, name);
                columns.Add((reader.GetInt32(6), new CatalogColumn(name, type, reader.GetInt64(2) != 0, reader.IsDBNull(3) ? null : reader.GetString(3))
                {
                    Collation = OwnCollationOf(connection, table, name, kind, collations),
                }));
                if (reader.GetInt32(4) > 0)
                    key.Add((reader.GetInt32(4), name));
            }
        }
        if (key.Count == 0)
            throw NotConvertible(kind, table, table);
        string? generatedKey = null;
        long? sequence = null;
        if (autoIncrement)
        {
            if (key.Count != 1 || !columns.Any(c => Same(c.Column.Name, key[0].Name) && Same(c.Column.Type, "INTEGER")
                && c.Column.Default is null && c.Column.Collation is null))
                throw NotConvertible(kind, table, "AUTOINCREMENT");
            generatedKey = key[0].Name;
            if (Scalar(connection, transaction, "SELECT seq FROM sqlite_sequence WHERE name = $t", table) is long prior)
                sequence = prior;
        }
        // The rebuild copies rows and builds indexes in these collations, so the connection gets them even when no model declared them;
        // SQLite takes a collation only while no statement is active.
        foreach (var collation in collations)
            connection.CreateCollation(collation.SqlName, collation.Comparison);

        var foreignKeys = new List<(long Id, CatalogForeignKey Key)>();
        using (var command = Command(connection, transaction,
            "SELECT id, \"table\", \"from\", \"to\", on_update, on_delete FROM pragma_foreign_key_list($t) ORDER BY id, seq", table))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                var id = reader.GetInt64(0);
                var referenced = reader.GetString(1);
                var from = reader.GetString(2);
                var to = reader.IsDBNull(3) ? string.Empty : reader.GetString(3);
                Check(table, referenced, kind);
                Check(table, from, kind);
                if (to.Length > 0)
                    Check(table, to, kind);
                if (!string.Equals(reader.GetString(4), "NO ACTION", StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(reader.GetString(5), "NO ACTION", StringComparison.OrdinalIgnoreCase))
                    throw NotConvertible(kind, table, from);
                if (foreignKeys.Count == 0 || foreignKeys[^1].Id != id)
                    foreignKeys.Add((id, new CatalogForeignKey(referenced, [], [])));
                foreignKeys[^1].Key.Columns.Add(from);
                foreignKeys[^1].Key.Referenced.Add(to);
            }
        }

        var indexes = new List<CatalogIndex>();
        var uniques = new List<List<string>>();
        var found = new List<(string Name, bool Unique, string Origin, bool Partial)>();
        using (var command = Command(connection, transaction, "SELECT name, \"unique\", origin, partial FROM pragma_index_list($t)", table))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
                found.Add((reader.GetString(0), reader.GetInt64(1) != 0, reader.GetString(2), reader.GetInt64(3) != 0));
        }
        foreach (var (name, unique, origin, partial) in found)
        {
            if (origin == "pk")
            {
                // The rebuild writes a plain PRIMARY KEY; a descending key is another key (an INTEGER one stops being a rowid alias).
                using var keyCommand = Command(connection, transaction, "SELECT 1 FROM pragma_index_xinfo($t) WHERE key = 1 AND \"desc\" <> 0 LIMIT 1", name);
                if (keyCommand.ExecuteScalar() is not null)
                    throw NotConvertible(kind, table, table);
                continue;
            }
            var indexColumns = new List<string>();
            using (var command = Command(connection, transaction, "SELECT cid, name, \"desc\", coll FROM pragma_index_xinfo($t) WHERE key = 1 ORDER BY seqno", name))
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    // An expression, a descending column or a collation other than the column's own is not rebuilt.
                    if (reader.GetInt64(0) < 0 || reader.IsDBNull(1) || reader.GetInt64(2) != 0
                        || !string.Equals(reader.GetString(3), columns.Find(c => Same(c.Column.Name, reader.GetString(1))).Column?.Collation ?? "BINARY",
                            StringComparison.OrdinalIgnoreCase))
                        throw NotConvertible(kind, table, origin == "c" ? name : table);
                    var column = reader.GetString(1);
                    Check(table, column, kind);
                    indexColumns.Add(column);
                }
            }
            if (origin == "u")
            {
                uniques.Add(indexColumns);
                continue;
            }
            Check(table, name, kind);
            // The condition is the text behind the WHERE of this database's own statement (as the schema check reads it); identifiers
            // hold neither ")" nor a space, so the column list ends at the first ") WHERE ".
            var statement = Scalar(connection, transaction, "SELECT sql FROM sqlite_master WHERE type = 'index' AND name = $t", name) as string ?? string.Empty;
            // SQLite says whether the index is partial; only then is a condition read. A comment could hide a false column-list end or
            // the real condition, and a condition that is not read would drop it, so both fail closed.
            string? condition = null;
            if (partial)
            {
                var unquoted = Unquoted(statement);
                var where = IndexCondition().Match(statement);
                if (!where.Success || unquoted.Contains("/*", StringComparison.Ordinal) || unquoted.Contains("--", StringComparison.Ordinal))
                    throw NotConvertible(kind, table, name);
                condition = statement[where.Length..].Trim();
            }
            indexes.Add(new CatalogIndex(name, indexColumns, unique, condition));
        }

        return new CatalogTable(table, [.. columns.OrderBy(static c => c.Position).Select(static c => c.Column)],
            [.. key.OrderBy(static k => k.Position).Select(static k => k.Name)], foreignKeys.ConvertAll(static f => f.Key), uniques, indexes) { GeneratedKey = generatedKey, Sequence = sequence };
    }

    // A column's FrankenSPO collation (D-154) as SQLite keeps it, or null for the default; the name is validated before it reaches SQL.
    private static string? OwnCollationOf(SqliteConnection connection, string table, string column, string kind, List<Core.Text.TextCollation> collations)
    {
        var name = Text.SqliteCollationVersions.ColumnCollation(connection, table, column);
        if (name is null || string.Equals(name, "BINARY", StringComparison.OrdinalIgnoreCase))
            return null;
        if (!OwnCollationName().IsMatch(name)
            || Core.Text.TextCollation.TryResolveSqlName(name, Core.Text.TextCollation.InvariantGlobalization) is not { } collation)
            throw NotConvertible(kind, table, column);
        collations.Add(collation);
        return collation.SqlName;
    }

    // The declaration without its quoted names and literals, so a keyword inside a name or a default does not count.
    private static string Unquoted(string sql) => QuotedPart().Replace(sql, " ");

    internal static string LongerThanSql(string table, string column, int length) =>
        $"SELECT 0 FROM {Q(table)} WHERE length({Q(column)}) > {length.ToString(CultureInfo.InvariantCulture)} LIMIT 1";

    internal static void CheckNoRows(Action<string> write, string select)
    {
        write("CREATE TEMP TABLE \"spo_script_guard\" (\"ok\" INTEGER CHECK (\"ok\" = 1))");
        write($"INSERT OR ROLLBACK INTO \"spo_script_guard\" SELECT 0 FROM ({select}) LIMIT 1");
        write("DROP TABLE \"spo_script_guard\"");
    }

    internal static bool HasColumn(SqliteConnection connection, SqliteTransaction transaction, string table, string column)
    {
        using var command = Command(connection, transaction, "SELECT 1 FROM pragma_table_info($t) WHERE lower(name) = lower($c)", table);
        command.Parameters.AddWithValue("$c", column);
        return command.ExecuteScalar() is not null;
    }

    internal static bool Exists(SqliteConnection connection, SqliteTransaction transaction, string table) =>
        Scalar(connection, transaction, "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $t", table) is not null;

    // A name from the catalog reaches SQL only as a validated, quoted identifier; anything else fails closed and names the table.
    internal static void Check(string table, string name, string kind)
    {
        try
        {
            _ = Q(name);
        }
        catch (ArgumentException ex)
        {
            throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.TableNotConvertible, Provider, kind, table, null, ex);
        }
    }

    internal static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    internal static SpoMigrationOperationException NotConvertible(string kind, string table, string part) =>
        new(SpoMigrationOperationFailureKind.TableNotConvertible, Provider, kind, table, part);

    internal static string Q(string identifier) => Dialect.QuoteIdentifier(identifier);

    internal static SqliteCommand Command(SqliteConnection connection, SqliteTransaction transaction, string sql, string? name)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        if (name is not null)
            command.Parameters.AddWithValue("$t", name);
        return command;
    }

    internal static object? Scalar(SqliteConnection connection, SqliteTransaction transaction, string sql, string? name)
    {
        using var command = Command(connection, transaction, sql, name);
        return command.ExecuteScalar();
    }

    internal static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        using var command = Command(connection, transaction, sql, null);
        command.ExecuteNonQuery();
    }

    // The column list ends at the first ")" (identifiers hold none); the condition is everything after the WHERE behind it.
    [GeneratedRegex(@"^[^)]*\)\s*WHERE\s+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex IndexCondition();

    // A declared type FrankenSPO can write again as it is: words, and a size such as NUMERIC(18, 2).
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_ ]*(\([0-9]+(\s*,\s*[0-9]+)?\))?$|^$", RegexOptions.CultureInvariant)]
    private static partial Regex PlainType();

    [GeneratedRegex(@"\bPRIMARY\s+KEY\s+AUTOINCREMENT\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex AutoIncrement();

    [GeneratedRegex(@"\b(CHECK|COLLATE|AUTOINCREMENT|GENERATED|WITHOUT|STRICT|ON\s+DELETE|ON\s+UPDATE|ON\s+CONFLICT|DEFERRABLE)\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Unsupported();

    // A FrankenSPO collation as RenderCreateTable writes it (D-154); TextCollation.SqlNameOf gives lower-case letters, digits and "_".
    [GeneratedRegex("\\bCOLLATE\\s+\"spo_[a-z0-9_]+\"", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex OwnCollation();

    [GeneratedRegex("^spo_[a-z0-9_]+$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex OwnCollationName();

    [GeneratedRegex("\"(?:[^\"]|\"\")*\"|'(?:[^']|'')*'|`[^`]*`|\\[[^\\]]*\\]", RegexOptions.CultureInvariant)]
    private static partial Regex QuotedPart();

    internal sealed record CatalogColumn(string Name, string Type, bool NotNull, string? Default)
    {
        /// <summary>The column's FrankenSPO collation by SQL name (D-154), or null for SQLite's default.</summary>
        public string? Collation { get; init; }
    }

    internal sealed record CatalogForeignKey(string Table, List<string> Columns, List<string> Referenced);

    internal sealed record CatalogIndex(string Name, IReadOnlyList<string> Columns, bool Unique, string? Condition);

    internal sealed record CatalogTable(string Name, List<CatalogColumn> Columns, IReadOnlyList<string> PrimaryKey, List<CatalogForeignKey> ForeignKeys,
        List<List<string>> Uniques, List<CatalogIndex> Indexes)
    {
        internal string? GeneratedKey { get; init; }
        internal long? Sequence { get; init; }
    }

    internal sealed record Target(string Name, IReadOnlyList<string> Columns, IReadOnlyList<string> PrimaryKey,
        List<(string[] Columns, string Table, string[] Referenced)> ForeignKeys, List<string[]> Uniques, List<(string Name, string Sql)> Indexes,
        IReadOnlyList<string> Into, IReadOnlyList<string> Select)
    {
        internal string? GeneratedKey { get; init; }
        internal long? Sequence { get; init; }

        public string Create(string temporary)
        {
            var parts = new List<string>(Columns);
            if (GeneratedKey is { } generatedKey)
            {
                var prefix = Q(generatedKey) + " ";
                var index = parts.FindIndex(part => part.StartsWith(prefix, StringComparison.Ordinal));
                parts[index] += " PRIMARY KEY AUTOINCREMENT";
            }
            else
                parts.Add($"PRIMARY KEY ({string.Join(", ", PrimaryKey.Select(Q))})");
            parts.AddRange(Uniques.Select(u => $"UNIQUE ({string.Join(", ", u.Select(Q))})"));
            // Named by the convention of the final table (P1.F10.2), and referring to the final names, which the rename keeps.
            parts.AddRange(ForeignKeys.Select(fk =>
                $"CONSTRAINT {Q(TenantSwitch.ForeignKeyName(Name, fk.Columns, Dialect.MaxIdentifierLength))} FOREIGN KEY ({string.Join(", ", fk.Columns.Select(Q))}) " +
                $"REFERENCES {Q(fk.Table)} ({string.Join(", ", fk.Referenced.Select(Q))})"));
            return $"CREATE TABLE {Q(temporary)} ({string.Join(", ", parts)})";
        }

        public string Copy(string temporary) =>
            $"INSERT INTO {Q(temporary)} ({string.Join(", ", Into)}) SELECT {string.Join(", ", Select)} FROM {Q(Name)}";
    }
}
