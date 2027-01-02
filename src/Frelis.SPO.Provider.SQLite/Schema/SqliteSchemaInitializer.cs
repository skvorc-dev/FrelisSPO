using Microsoft.Data.Sqlite;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SQLite.Migrations;
using Frelis.SPO.Provider.SQLite.Sql;

namespace Frelis.SPO.Provider.SQLite.Schema;

/// <summary>Creates the schema in an empty database, or checks that an existing one matches the model.</summary>
/// <remarks>
/// <see cref="SpoSchemaMode.CreateOrCheck"/> creates the schema only in an empty database and otherwise needs an exact match.
/// <see cref="SpoSchemaMode.CheckOnly"/> runs no DDL, ignores extra tables, and allows extra columns that are nullable or have a default.
/// Any difference throws <see cref="SpoSchemaMismatchException"/> and nothing is changed.
/// </remarks>
internal static class SqliteSchemaInitializer
{
    public static void EnsureSchema(SqliteConnection connection, SchemaModel model, SpoSchemaMode mode, SqliteTransaction? applicationTransaction = null,
        Frelis.SPO.Core.Diagnostics.SpoTraceScope? trace = null, ExistingColumnMap? bindings = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(model);
        if (mode == SpoSchemaMode.Migrate)
        {
            // The runner owns its transaction: it takes the write lock first (MG-07).
            SqliteMigrationRunner.Migrate(connection, model, bindings);
            return;
        }
        var dialect = SqliteDialect.Instance;

        // On the application's transaction the checks join it and never commit it (CONN-01).
        using var owned = applicationTransaction is null ? connection.BeginTransaction() : null;
        var transaction = applicationTransaction ?? owned!;
        var existing = TableNames(connection, transaction, dialect);
        if (mode == SpoSchemaMode.RequireCurrent)
        {
            CheckExistingViews(connection, transaction, model, dialect);
            // MG-03: the history rows only; no model table is read (migrations.md, schema modes).
            var history = model.History ?? throw new InvalidOperationException("The model has no migration history to check.");
            var historyExists = existing.Contains(history.TableName);
            var rows = historyExists ? ReadHistoryRows(connection, transaction, history.TableName, dialect) : [];
            history.RequireCurrent(existing.Count > 0, historyExists, rows);
            if (bindings is not null && rows.Any(static row => row.Kind == "adopted"))
                SqliteMigrationRunner.VerifyModel(connection, transaction, model, dialect, bindings);
            owned?.Commit();
            return;
        }
        if (mode == SpoSchemaMode.CreateOrCheck && existing.Count == 0)
        {
            CheckExistingViews(connection, transaction, model, dialect);
            foreach (var table in model.Tables)
            {
                Execute(connection, transaction, dialect.RenderCreateTable(table), trace);
                foreach (var index in dialect.RenderCreateIndexes(table))
                    Execute(connection, transaction, index, trace);
            }
            // Card P1.F19.2: the views come after every table they read from, each after the views it reads from.
            foreach (var view in model.Views)
                Execute(connection, transaction, dialect.CreateView(view.Name, view.Select), trace);
            Text.SqliteCollationVersions.Record(connection, transaction, Text.SqliteCollationVersions.Used(model));
            owned?.Commit();
            return;
        }

        // Every difference of the model is collected before anything is thrown (CHK-01); nothing is written.
        var differences = new List<SpoSchemaDifference>();
        foreach (var table in model.Tables)
        {
            if (!existing.Contains(table.Name))
                differences.Add(new SpoSchemaDifference(SpoSchemaMismatchKind.MissingTable, table.Name));
            else
                differences.AddRange(Differences(connection, transaction, table, mode, dialect, SchemaForeignKeyCheck.Applies(model, mode), bindings, trace));
        }
        // Card P1.F19.5b: check every model view for presence, column names/order, and reported storage types (no DDL).
        CollectViewDifferences(connection, transaction, model, dialect, differences);
        // D-154: an index of a collation whose data changed is rebuilt here, or reported under CheckOnly; never while another difference stands.
        if (mode == SpoSchemaMode.CheckOnly || differences.Count == 0)
            Text.SqliteCollationVersions.Check(connection, transaction, Text.SqliteCollationVersions.Used(model), mode, differences);
        if (differences.Count > 0)
        {
            RefuseSoftDeletedRows(connection, transaction, model.SoftDeleteStillIn(differences));
            throw new SpoSchemaMismatchException(differences);
        }
        owned?.Commit();
    }

    // D-90, card P1.F5d.1a: a file table's soft-delete column is not removed while it still marks rows.
    internal static void RefuseSoftDeletedRows(SqliteConnection connection, SqliteTransaction transaction, IEnumerable<(string Table, string Column)> removed)
    {
        foreach (var (table, column) in removed)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"SELECT COUNT(*) FROM {SqliteDialect.Instance.QuoteIdentifier(table)} WHERE {SqliteDialect.Instance.QuoteIdentifier(column)} <> 0";
            var rows = Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
            if (rows > 0)
                throw new SpoSoftDeletedRowsException(table, column, rows);
        }
    }

    /// <summary>Throws <see cref="SpoSchemaMismatchException"/> with every difference of one table, if there is any.</summary>
    internal static void Check(SqliteConnection connection, SqliteTransaction transaction, SchemaTable table, SpoSchemaMode mode, ISqlDialect dialect,
        ExistingColumnMap? bindings = null)
    {
        var differences = Differences(connection, transaction, table, mode, dialect, bindings: bindings);
        if (differences.Count > 0)
            throw new SpoSchemaMismatchException(differences);
    }

    // The differences of one existing table, in model order: columns, then the key, then extra columns by name.
    // In tenant mode CheckOnly also compares the foreign keys by shape (card P1.F10.3a).
    internal static List<SpoSchemaDifference> Differences(SqliteConnection connection, SqliteTransaction transaction, SchemaTable table, SpoSchemaMode mode,
        ISqlDialect dialect, bool foreignKeys = false, ExistingColumnMap? bindings = null, SpoTraceScope? trace = null)
    {
        var actual = ReadColumns(connection, transaction, table.Name, dialect,
            [.. table.Columns.Where(static c => c.IsDatabaseFilled).Select(static c => c.Name)],
            mode == SpoSchemaMode.CheckOnly && trace is not null && table.Columns.Any(static c => c.DefaultExpression is not null));
        var expected = new HashSet<string>(table.Columns.Select(c => dialect.FoldName(c.Name)), dialect.NameComparer);
        var differences = new List<SpoSchemaDifference>();

        foreach (var column in table.Columns)
        {
            if (!actual.TryGetValue(column.Name, out var found))
            {
                differences.Add(new SpoSchemaDifference(SpoSchemaMismatchKind.MissingColumn, table.Name, column.Name));
                continue;
            }
            // D-135: an existing rowid key is usually declared without NOT NULL, and it can never hold NULL.
            var rowid = column.IsGenerated && IsRowIdKey(connection, transaction, table.Name, actual, found, dialect);
            AcceptedColumnTypes.Check(ExistingColumnProvider.SQLite, table, column, dialect.ColumnType(column), found.Type,
                (rowid || found.NotNull == !column.IsNullable) && CollationMatches(connection, table.Name, found.Name, column), differences, bindings);
            if (mode == SpoSchemaMode.CheckOnly && trace is not null)
                ColumnDefaultSql.WarnIfDifferent(table, column, found.DefaultExpression, trace);
            if (column.IsGenerated && !rowid)
                differences.Add(new SpoSchemaDifference(SpoSchemaMismatchKind.KeyDiffers, table.Name, column.Name));
        }

        if (mode == SpoSchemaMode.CheckOnly)
        {
            var keyInDatabase = actual.Values.Where(c => c.KeyPosition > 0).OrderBy(c => c.KeyPosition).Select(c => c.Name);
            var keyDifference = new SpoSchemaDifference(SpoSchemaMismatchKind.KeyDiffers, table.Name, string.Join(", ", table.PrimaryKey));
            if (!keyInDatabase.SequenceEqual(table.PrimaryKey, dialect.NameComparer) && !differences.Contains(keyDifference))
                differences.Add(keyDifference);
            if (table.Indexes.Count > 0 && dialect is SqliteDialect sqlite)
                SchemaIndexCheck.Collect(table, ReadIndexes(connection, transaction, table.Name, sqlite),
                    index => index.Condition is null ? null : sqlite.RenderIndexCondition(index.Condition), dialect.NameComparer, differences);
            if (foreignKeys && table.ForeignKeys.Count > 0 && dialect is SqliteDialect withKeys)
                SchemaForeignKeyCheck.Collect(table, ReadForeignKeys(connection, transaction, table.Name, withKeys), dialect.NameComparer, differences);
        }

        var extras = actual.Values.Where(c => !expected.Contains(dialect.FoldName(c.Name))).OrderBy(c => c.Name, StringComparer.Ordinal);
        if (mode == SpoSchemaMode.CheckOnly && table.IsGeneratedLinkTable && extras.Any())
            differences.Add(new SpoSchemaDifference(SpoSchemaMismatchKind.GeneratedLinkTableHasExtraColumns, table.Name));
        var rejected = mode == SpoSchemaMode.CheckOnly && !table.IsGeneratedLinkTable ? extras.Where(c => c.NotNull && !c.HasDefault) : extras;
        differences.AddRange(rejected.Select(extra => new SpoSchemaDifference(SpoSchemaMismatchKind.ExtraColumn, table.Name, extra.Name)));
        return differences;
    }

    // D-135, card P1.F20.1: the key SQLite generates is the rowid: one INTEGER column that is the whole primary key and has no index of
    // its own, with or without AUTOINCREMENT.
    private static bool IsRowIdKey(SqliteConnection connection, SqliteTransaction transaction, string table, Dictionary<string, ActualColumn> actual,
        ActualColumn column, ISqlDialect dialect)
    {
        if (column.KeyPosition != 1 || actual.Values.Count(static c => c.KeyPosition > 0) != 1
            || !string.Equals(column.Type, "INTEGER", StringComparison.OrdinalIgnoreCase) || dialect is not SqliteDialect sqlite)
            return false;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        // The table name comes from validated metadata and is a parameter.
        var marker = sqlite.ParameterMarker(0);
        command.CommandText = sqlite.CountPrimaryKeyIndexes(marker);
        command.Parameters.AddWithValue(marker, table);
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) == 0;
    }

    // D-154: a text column must have the Frelis SPO collation the model declares, and one the model does not declare must not have one. Any other
    // collation an application gave a column of its own (NOCASE, RTRIM, a collation of its connection hook) is left as it was before.
    private static bool CollationMatches(SqliteConnection connection, string table, string column, SchemaColumn expected)
    {
        if (expected.StorageType != SpoStorageType.String)
            return true;
        var actual = Text.SqliteCollationVersions.ColumnCollation(connection, table, column) ?? "BINARY";
        var wanted = Sql.SqliteDialect.CollationOf(expected);
        return wanted is null
            ? !actual.StartsWith(Frelis.SPO.Core.Text.TextCollation.SqlPrefix, StringComparison.OrdinalIgnoreCase)
            : string.Equals(actual, wanted, StringComparison.OrdinalIgnoreCase);
    }

    private static Dictionary<string, ActualColumn> ReadColumns(SqliteConnection connection, SqliteTransaction transaction, string table, ISqlDialect dialect,
        string[] filled, bool readDefaults)
    {
        var columns = new Dictionary<string, ActualColumn>(dialect.NameComparer);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        // The table name comes from validated metadata and is a parameter.
        var marker = dialect.ParameterMarker(0);
        // D-135: a column the database fills may be a computed one, which only the extended pragma lists (hidden 2 or 3).
        command.CommandText = (filled.Length, readDefaults) switch
        {
            (0, false) => dialect.DescribeTable(marker),
            (0, true) => $"SELECT name, type, \"notnull\", dflt_value IS NOT NULL, pk, 0, dflt_value FROM pragma_table_info({marker})",
            (_, false) => $"SELECT name, type, \"notnull\", dflt_value IS NOT NULL, pk, hidden FROM pragma_table_xinfo({marker}) WHERE hidden <> 1",
            _ => SqliteDialect.DescribeCatalogColumns(marker),
        };
        command.Parameters.AddWithValue(marker, table);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            // A computed column the model does not name stays out, as in the plain pragma.
            if (filled.Length != 0 && reader.GetInt32(5) != 0 && !filled.Contains(reader.GetString(0), dialect.NameComparer))
                continue;
            var column = new ActualColumn(reader.GetString(0), reader.GetString(1), reader.GetInt64(2) != 0, reader.GetInt64(3) != 0, reader.GetInt32(4),
                readDefaults && !reader.IsDBNull(6) ? reader.GetString(6) : null);
            columns[column.Name] = column;
        }
        return columns;
    }

    // Card P1.F19.5b: lists views in sqlite_master and checks each model view for presence, column names and order, and pass-through types
    // (SQLite reports an empty type for expression columns, which is accepted while names and order are still verified).
    internal static void CheckExistingViews(SqliteConnection connection, SqliteTransaction transaction, SchemaModel model, ISqlDialect dialect)
    {
        if (model.ExistingViews.Count == 0)
            return;
        var differences = new List<SpoSchemaDifference>();
        CollectViews(connection, transaction, model.ExistingViews, dialect, differences);
        if (differences.Count > 0)
            throw new SpoSchemaMismatchException(differences);
    }

    internal static void CollectViewDifferences(SqliteConnection connection, SqliteTransaction transaction, SchemaModel model, ISqlDialect dialect,
        List<SpoSchemaDifference> differences) => CollectViews(connection, transaction, model.ViewsToCheck, dialect, differences);

    private static void CollectViews(SqliteConnection connection, SqliteTransaction transaction, IReadOnlyList<SchemaView> views, ISqlDialect dialect,
        List<SpoSchemaDifference> differences)
    {
        if (views.Count == 0)
            return;
        var existingViews = new HashSet<string>(dialect.NameComparer);
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'view'";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                existingViews.Add(reader.GetString(0));
        }
        foreach (var view in views)
        {
            if (!existingViews.Contains(view.Name))
            {
                differences.Add(new SpoSchemaDifference(SpoSchemaMismatchKind.MissingView, view.Name));
                continue;
            }
            var actual = new List<(string Name, string Type)>();
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                var marker = dialect.ParameterMarker(0);
                command.CommandText = dialect.DescribeTable(marker);
                command.Parameters.AddWithValue(marker, view.Name);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                    actual.Add((reader.GetString(0), reader.GetString(1)));
            }
            view.CollectColumnDifferences(actual, dialect.NameComparer,
                (actualType, expected) => actualType.Length == 0 || string.Equals(actualType, dialect.ColumnType(expected), StringComparison.OrdinalIgnoreCase),
                differences);
        }
    }

    // The indexes a statement created (not the ones SQLite makes for a UNIQUE or PRIMARY KEY clause). The condition is the text
    // behind the WHERE of the statement: SQLite keeps the statement as it was written and has no other place for it.
    private static List<ActualIndex> ReadIndexes(SqliteConnection connection, SqliteTransaction transaction, string table, SqliteDialect dialect)
    {
        var found = new List<(string Name, bool Unique, string Sql)>();
        var marker = dialect.ParameterMarker(0);
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = dialect.DescribeIndexes(marker);
            command.Parameters.AddWithValue(marker, table);
            using var reader = command.ExecuteReader();
            while (reader.Read())
                found.Add((reader.GetString(0), reader.GetInt64(1) != 0, reader.GetString(2)));
        }

        var indexes = new List<ActualIndex>(found.Count);
        foreach (var (name, unique, sql) in found)
        {
            var columns = new List<string>();
            var collations = new List<string?>();
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = dialect.DescribeIndexColumns(marker);
                command.Parameters.AddWithValue(marker, name);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    columns.Add(reader.IsDBNull(0) ? string.Empty : reader.GetString(0));
                    collations.Add(reader.IsDBNull(1) ? null : reader.GetString(1));
                }
            }
            List<IndexKeyCollationDifference>? mismatches = null;
            for (var key = 0; key < columns.Count; key++)
            {
                var column = columns[key];
                if (column.Length != 0 && collations[key] is { } actual
                    && Text.SqliteCollationVersions.ColumnCollation(connection, table, column) is { } expected
                    && !string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                    (mismatches ??= []).Add(new(column, expected, actual));
            }
            // The column list ends at the first ")" that is followed by WHERE; an identifier holds neither character.
            var where = sql.IndexOf(") WHERE ", StringComparison.OrdinalIgnoreCase);
            indexes.Add(new ActualIndex(name, columns, unique, where < 0 ? null : sql[(where + 8)..]) { CollationDifferences = mismatches ?? [] });
        }
        return indexes;
    }

    // One entry per constraint, its columns in key order. A key that names no referred column (it refers to the primary key
    // implicitly) has an empty name there and never matches a key of the model, which always names them.
    private static List<ActualForeignKey> ReadForeignKeys(SqliteConnection connection, SqliteTransaction transaction, string table, SqliteDialect dialect)
    {
        var keys = new List<(long Id, string Table, List<string> Columns, List<string> Referenced)>();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var marker = dialect.ParameterMarker(0);
        command.CommandText = dialect.DescribeForeignKeys(marker);
        command.Parameters.AddWithValue(marker, table);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var id = reader.GetInt64(0);
            if (keys.Count == 0 || keys[^1].Id != id)
                keys.Add((id, reader.GetString(1), [], []));
            keys[^1].Columns.Add(reader.GetString(2));
            keys[^1].Referenced.Add(reader.IsDBNull(3) ? string.Empty : reader.GetString(3));
        }
        return keys.ConvertAll(static k => new ActualForeignKey(k.Columns, k.Table, k.Referenced));
    }

    internal static HashSet<string> TableNames(SqliteConnection connection, SqliteTransaction transaction, ISqlDialect dialect,
        SpoTraceScope? trace = null)
    {
        var names = new HashSet<string>(dialect.NameComparer);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = dialect.ListTables();
        var traced = trace?.StartSchema(command);
        try
        {
            using var reader = command.ExecuteReader();
            while (reader.Read())
                names.Add(reader.GetString(0));
            traced?.Finish(names.Count);
        }
        catch (Exception ex) when (SpoTraceCommand.Failed(traced, ex))
        {
            throw;
        }
        return names;
    }

    /// <summary>
    /// Creates an empty database from the model and stamps it with its history (MG-03). CreateOrCheck and CheckOnly never call this
    /// (D-68); the Migrate mode will (MG-07).
    /// </summary>
    internal static void CreateStamped(SqliteConnection connection, SchemaModel model)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(model);
        var history = model.History ?? throw new InvalidOperationException("The model has no migration history to stamp.");
        var dialect = SqliteDialect.Instance;
        // D-154: SQLite refuses a CREATE TABLE that names a collation the connection does not have.
        var collations = Text.SqliteCollationVersions.Used(model);
        Text.SqliteText.Register(connection, collations.Values);
        using var transaction = connection.BeginTransaction();
        if (TableNames(connection, transaction, dialect).Count > 0)
            throw new InvalidOperationException("Only an empty database can be created and stamped.");
        foreach (var table in model.Tables)
        {
            Execute(connection, transaction, dialect.RenderCreateTable(table));
            foreach (var index in dialect.RenderCreateIndexes(table))
                Execute(connection, transaction, index);
        }
        Execute(connection, transaction, dialect.RenderCreateTable(history.Table));
        foreach (var record in history.InstallRecords())
            InsertHistoryRow(connection, transaction, history, record, dialect);
        Text.SqliteCollationVersions.Record(connection, transaction, collations);
        transaction.Commit();
    }

    // The history rows as the checks need them: stream, version, model hash, kind and checksum (MG-03, MG-07).
    internal static List<SpoHistoryRow> ReadHistoryRows(SqliteConnection connection, SqliteTransaction? transaction, string table, ISqlDialect dialect)
    {
        var rows = new List<SpoHistoryRow>();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT {dialect.QuoteIdentifier("stream")}, {dialect.QuoteIdentifier("version")}, {dialect.QuoteIdentifier("model_hash")}, " +
            $"{dialect.QuoteIdentifier("kind")}, {dialect.QuoteIdentifier("checksum")} " +
            $"FROM {dialect.QuoteIdentifier(table)}";
        using var reader = command.ExecuteReader();
        while (reader.Read())
            rows.Add(new SpoHistoryRow(reader.GetString(0), reader.GetInt64(1), reader.GetString(2)) { Kind = reader.GetString(3), Checksum = reader.GetString(4) });
        return rows;
    }

    // One history row, every column, with values as parameters (the column names come from the history table's definition).
    internal static void InsertHistoryRow(SqliteConnection connection, SqliteTransaction transaction, SchemaHistory history, SchemaHistoryRecord record, ISqlDialect dialect)
    {
        object[] values =
        [
            record.Stream, record.Version, record.Name, record.Kind, (object?)record.AdoptedFrom ?? DBNull.Value, record.Checksum,
            record.ModelHash, record.Additive ? 1L : 0L, record.State, record.AppliedAt, record.FrameworkVersion, record.DurationMs,
        ];
        var columns = string.Join(", ", history.Table.Columns.Select(c => dialect.QuoteIdentifier(c.Name)));
        var markers = string.Join(", ", Enumerable.Range(0, values.Length).Select(dialect.ParameterMarker));
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"INSERT INTO {dialect.QuoteIdentifier(history.TableName)} ({columns}) VALUES ({markers})";
        for (var i = 0; i < values.Length; i++)
            command.Parameters.Add(new SqliteParameter(dialect.ParameterMarker(i), values[i]));
        command.ExecuteNonQuery();
    }

    // The statements that create the model's tables are traced (P1.F5.9); the callers without a trace are the migration paths.
    internal static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql, Frelis.SPO.Core.Diagnostics.SpoTraceScope? trace = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        var traced = trace?.StartSchema(command);
        try
        {
            var affected = command.ExecuteNonQuery();
            traced?.Finish(Math.Max(affected, 0));
        }
        catch (Exception ex) when (Frelis.SPO.Core.Diagnostics.SpoTraceCommand.Failed(traced, ex))
        {
            throw; // never reached: the filter only reports and lets the exception pass
        }
    }

    /// <summary>A column as the database reports it: storage type, nullability, default and position in the primary key (0 if none).</summary>
    private sealed record ActualColumn(string Name, string Type, bool NotNull, bool HasDefault, int KeyPosition, string? DefaultExpression);
}
