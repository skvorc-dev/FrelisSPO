using Npgsql;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.PostgreSQL.Sql;

namespace Frelis.SPO.Provider.PostgreSQL.Schema;

/// <summary>Creates the schema in an empty database, or checks that an existing one matches the model.</summary>
/// <remarks>
/// <see cref="SpoSchemaMode.CreateOrCheck"/> creates the schema only in an empty database and otherwise needs an exact match.
/// <see cref="SpoSchemaMode.CheckOnly"/> runs no DDL, ignores extra tables, and allows extra columns that are nullable or have a default.
/// Any difference throws <see cref="SpoSchemaMismatchException"/> and nothing is changed.
/// </remarks>
internal static class PostgreSqlSchemaInitializer
{
    public static void EnsureSchema(NpgsqlConnection connection, SchemaModel model, SpoSchemaMode mode, NpgsqlTransaction? applicationTransaction = null,
        Frelis.SPO.Core.Diagnostics.SpoTraceScope? trace = null, ExistingColumnMap? bindings = null) =>
        EnsureSchemaCore(connection, model, mode, async: false, default, applicationTransaction, trace, bindings).GetAwaiter().GetResult();

    public static Task EnsureSchemaAsync(NpgsqlConnection connection, SchemaModel model, SpoSchemaMode mode, CancellationToken cancellationToken,
        NpgsqlTransaction? applicationTransaction = null, Frelis.SPO.Core.Diagnostics.SpoTraceScope? trace = null, ExistingColumnMap? bindings = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return EnsureSchemaCore(connection, model, mode, async: true, cancellationToken, applicationTransaction, trace, bindings);
    }

    private static async Task EnsureSchemaCore(NpgsqlConnection connection, SchemaModel model, SpoSchemaMode mode, bool async, CancellationToken cancellationToken,
        NpgsqlTransaction? applicationTransaction = null, Frelis.SPO.Core.Diagnostics.SpoTraceScope? trace = null, ExistingColumnMap? bindings = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(model);
        if (mode == SpoSchemaMode.Migrate)
        {
            // The runner owns its transaction: it takes the advisory lock first (MG-07). The executors are synchronous, so the async twin runs the same code.
            cancellationToken.ThrowIfCancellationRequested();
            Frelis.SPO.Provider.PostgreSQL.Migrations.PostgreSqlMigrationRunner.Migrate(connection, model, bindings);
            return;
        }
        var dialect = PostgreSqlDialect.Instance;

        // On the application's transaction the checks join it and never commit or dispose it (CONN-01).
        var owned = applicationTransaction is null;
        var transaction = applicationTransaction ?? (async ? await connection.BeginTransactionAsync(cancellationToken) : connection.BeginTransaction());
        try
        {
            var schemas = SchemasOf(model.Tables);
            var existing = await TableNamesCore(connection, transaction, dialect, async, cancellationToken, schemas);
            if (mode == SpoSchemaMode.RequireCurrent)
            {
                await CheckExistingViewsCore(connection, transaction, model, dialect, async, cancellationToken);
                // MG-03: the history rows only; no model table is read (migrations.md, schema modes).
                var history = model.History ?? throw new InvalidOperationException("The model has no migration history to check.");
                var historyExists = existing.Contains(history.TableName);
                var rows = historyExists ? await ReadHistoryRowsCore(connection, transaction, history.TableName, dialect, async, cancellationToken) : [];
                history.RequireCurrent(existing.Count > 0, historyExists, rows);
                if (bindings is not null && rows.Any(static row => row.Kind == "adopted"))
                    Verify(connection, transaction, model, bindings, checkAuditGuards: true);
                if (owned)
                {
                    if (async)
                        await transaction.CommitAsync(cancellationToken);
                    else
                        transaction.Commit();
                }
                return;
            }
            if (mode == SpoSchemaMode.CreateOrCheck && existing.Count == 0 && owned && PostgreSqlCollations.CreateStatements(model.Tables).Count > 0)
            {
                // Card P1.F9.13: the collations get a transaction of their own, before the long one. On the application's transaction there
                // is only that one, and they are created in it.
                if (async)
                {
                    await transaction.CommitAsync(cancellationToken);
                    await transaction.DisposeAsync();
                }
                else
                {
                    transaction.Commit();
                    transaction.Dispose();
                }
                await CreateCollationsFirstCore(connection, model, async, cancellationToken, trace, lockTimeout: null);
                transaction = async ? await connection.BeginTransactionAsync(cancellationToken) : connection.BeginTransaction();
                existing = await TableNamesCore(connection, transaction, dialect, async, cancellationToken);
            }
            if (mode == SpoSchemaMode.CreateOrCheck && existing.Count == 0)
            {
                // Two applications that open an empty database at the same moment would both create the tables, and one would fail
                // in the catalog. One of them creates; the other waits here, reads again and finds a schema to check.
                await LockCreationCore(connection, transaction, async, cancellationToken);
                existing = await TableNamesCore(connection, transaction, dialect, async, cancellationToken, schemas);
            }
            if (mode == SpoSchemaMode.CreateOrCheck && existing.Count == 0)
            {
                await CheckExistingViewsCore(connection, transaction, model, dialect, async, cancellationToken);
                // A foreign key to a table that comes later in the model is added after all tables exist (a cycle through a nullable key).
                var created = new HashSet<string>(dialect.NameComparer);
                var deferred = new List<string>();
                foreach (var missing in await MissingSchemasCore(connection, transaction, schemas, async, cancellationToken))
                    await ExecuteCore(connection, transaction, dialect.RenderCreateSchema(missing), async, cancellationToken, trace);
                foreach (var statement in PostgreSqlCollations.CreateStatements(model.Tables))
                    await ExecuteCore(connection, transaction, statement, async, cancellationToken, trace);
                foreach (var table in model.Tables)
                {
                    await CreateTableCore(connection, transaction, table, created, deferred, async, cancellationToken, trace);
                }
                foreach (var statement in deferred)
                    await ExecuteCore(connection, transaction, statement, async, cancellationToken, trace);
                // Card P1.F19.2: the views come after every table they read from, each after the views it reads from.
                foreach (var view in model.Views)
                    await ExecuteCore(connection, transaction, dialect.CreateView(view.Name, view.Select), async, cancellationToken, trace);
                if (owned)
                {
                    if (async)
                        await transaction.CommitAsync(cancellationToken);
                    else
                        transaction.Commit();
                }
                return;
            }

            // One catalog read for every table of the model that exists (PERF-02), then the checks in model order, in memory.
            var present = model.Tables.Where(t => existing.Contains(t.Name)).Select(t => t.Name).ToList();
            var actual = await ReadColumnsCore(connection, transaction, present, dialect, async, cancellationToken,
                mode == SpoSchemaMode.CheckOnly && trace is not null && model.Tables.Any(static t => t.Columns.Any(static c => c.DefaultExpression is not null)));
            var indexes = mode == SpoSchemaMode.CheckOnly ? await ReadIndexesCore(connection, transaction, model.Tables, existing, dialect, async, cancellationToken) : null;
            var foreignKeys = SchemaForeignKeyCheck.Applies(model, mode)
                ? await ReadForeignKeysCore(connection, transaction, model.Tables, existing, dialect, async, cancellationToken)
                : null;
            await MarkGeneratedCore(connection, transaction, model.Tables, existing, actual, dialect, async, cancellationToken);
            // Every difference of the model is collected before anything is thrown (CHK-01); nothing is written.
            var differences = new List<SpoSchemaDifference>();
            differences.AddRange((await MissingSchemasCore(connection, transaction, schemas, async, cancellationToken))
                .Select(static missing => new SpoSchemaDifference(SpoSchemaMismatchKind.MissingSchema, missing)));
            foreach (var table in model.Tables)
            {
                if (!existing.Contains(table.Name))
                    differences.Add(new SpoSchemaDifference(SpoSchemaMismatchKind.MissingTable, table.Name));
                else
                    CollectTable(actual[table.Name], table, mode, dialect, differences, indexes, foreignKeys, bindings, trace);
            }
            await CollectViewsCore(connection, transaction, model.ViewsToCheck, dialect, differences, async, cancellationToken);
            var presentTables = model.Tables.Where(table => existing.Contains(table.Name)).ToArray();
            if (mode == SpoSchemaMode.CheckOnly)
            {
                var invalid = await PostgreSqlAuditGuard.FindInvalidAsync(connection, transaction, presentTables, async, cancellationToken);
                differences.AddRange(AuditGuardDifferences(invalid));
            }
            if (differences.Count > 0)
            {
                foreach (var (table, column) in model.SoftDeleteStillIn(differences))
                    RefuseSoftDeletedRows(table, column, await SoftDeletedRowsCore(connection, transaction, table, column, async, cancellationToken));
                throw new SpoSchemaMismatchException(differences);
            }
            if (mode == SpoSchemaMode.CreateOrCheck)
                await RepairAuditGuardsCore(connection, transaction, model.Tables, async, cancellationToken, lockCreation: true, trace);
            if (owned)
            {
                if (async)
                    await transaction.CommitAsync(cancellationToken);
                else
                    transaction.Commit();
            }
        }
        finally
        {
            if (owned)
            {
                if (async)
                    await transaction.DisposeAsync();
                else
                    transaction.Dispose();
            }
        }
    }

    // D-90, card P1.F5d.1a: a file table's soft-delete column is not removed while it still marks rows.
    internal static void RefuseSoftDeletedRows(NpgsqlConnection connection, NpgsqlTransaction transaction, IEnumerable<(string Table, string Column)> removed)
    {
        foreach (var (table, column) in removed)
            RefuseSoftDeletedRows(table, column, SoftDeletedRowsCore(connection, transaction, table, column, async: false, default).GetAwaiter().GetResult());
    }

    private static void RefuseSoftDeletedRows(string table, string column, long rows)
    {
        if (rows > 0)
            throw new SpoSoftDeletedRowsException(table, column, rows);
    }

    private static async Task<long> SoftDeletedRowsCore(NpgsqlConnection connection, NpgsqlTransaction transaction, string table, string column, bool async,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT COUNT(*) FROM {PostgreSqlDialect.Instance.QuoteIdentifier(table)} WHERE {PostgreSqlDialect.Instance.QuoteIdentifier(column)}";
        return Convert.ToInt64(async ? await command.ExecuteScalarAsync(cancellationToken) : command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Creates the collations of <paramref name="model"/> in a short transaction of their own, when the schema has no table yet (card
    /// P1.F9.13). <c>CREATE COLLATION</c> locks <c>pg_collation</c>, one lock for the whole database, until its transaction ends: inside the
    /// schema-creation transaction every other schema of the database waits for all the tables, past its <c>lock_timeout</c>.
    /// </summary>
    /// <remarks>
    /// The statements of the schema creation stay and then find each collation, which takes no such lock. A creation that fails afterwards
    /// leaves the collations behind; <c>IF NOT EXISTS</c> makes the next one pass. A collation a later migration adds is still created in
    /// the migration's transaction.
    /// </remarks>
    internal static void CreateCollationsFirst(NpgsqlConnection connection, SchemaModel model, TimeSpan lockTimeout) =>
        CreateCollationsFirstCore(connection, model, async: false, default, trace: null, lockTimeout).GetAwaiter().GetResult();

    private static async Task CreateCollationsFirstCore(NpgsqlConnection connection, SchemaModel model, bool async, CancellationToken cancellationToken,
        Frelis.SPO.Core.Diagnostics.SpoTraceScope? trace, TimeSpan? lockTimeout)
    {
        var statements = PostgreSqlCollations.CreateStatements(model.Tables);
        if (statements.Count == 0)
            return;
        var dialect = PostgreSqlDialect.Instance;
        var transaction = async ? await connection.BeginTransactionAsync(cancellationToken) : connection.BeginTransaction();
        try
        {
            if ((await TableNamesCore(connection, transaction, dialect, async, cancellationToken)).Count > 0)
                return;
            if (lockTimeout is { } timeout)
                await ExecuteCore(connection, transaction, $"SET LOCAL lock_timeout = '{(int)timeout.TotalMilliseconds}ms'", async, cancellationToken);
            // Two creators of one schema would both insert the collation: the second waits here and then finds it, or the tables.
            await LockCreationCore(connection, transaction, async, cancellationToken);
            if ((await TableNamesCore(connection, transaction, dialect, async, cancellationToken)).Count > 0)
                return;
            foreach (var statement in statements)
                await ExecuteCore(connection, transaction, statement, async, cancellationToken, trace);
            if (async)
                await transaction.CommitAsync(cancellationToken);
            else
                transaction.Commit();
        }
        finally
        {
            // Without a commit this rolls back, which also releases the lock.
            if (async)
                await transaction.DisposeAsync();
            else
                transaction.Dispose();
        }
    }

    // An advisory lock owned by the transaction: it goes with the commit or the rollback. Advisory locks are per database, so the
    // schema is part of the key: two schemas of one database are two applications.
    internal const string LockCreationSql = "SELECT pg_advisory_xact_lock(hashtextextended('Frelis.SPO.schema-create:' || current_schema(), 0))";

    private static async Task LockCreationCore(NpgsqlConnection connection, NpgsqlTransaction transaction, bool async, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = LockCreationSql;
        if (async)
            await command.ExecuteNonQueryAsync(cancellationToken);
        else
            command.ExecuteNonQuery();
    }

    // The differences of one existing table, in model order: columns, then the key, then extra columns by name (CHK-01).
    // The type text the catalog query reports for a model column: with its Frelis SPO collation when it declares one (D-154).
    private static string ExpectedType(PostgreSqlDialect dialect, SchemaColumn column) =>
        PostgreSqlCollations.NameOf(column) is { } collation ? $"{dialect.ColumnType(column)} COLLATE \"{collation}\"" : dialect.ColumnType(column);

    private static void CollectTable(IReadOnlyDictionary<string, ActualColumn> actual, SchemaTable table, SpoSchemaMode mode, PostgreSqlDialect dialect,
        List<SpoSchemaDifference> differences, IReadOnlyDictionary<string, List<ActualIndex>>? indexes,
        IReadOnlyDictionary<string, List<ActualForeignKey>>? foreignKeys = null, ExistingColumnMap? bindings = null, SpoTraceScope? trace = null)
    {
        var expected = new HashSet<string>(table.Columns.Select(c => dialect.FoldName(c.Name)), dialect.NameComparer);

        foreach (var column in table.Columns)
        {
            if (!actual.TryGetValue(column.Name, out var found))
                differences.Add(new SpoSchemaDifference(SpoSchemaMismatchKind.MissingColumn, table.Name, column.Name));
            else
            {
                AcceptedColumnTypes.Check(ExistingColumnProvider.PostgreSQL, table, column, ExpectedType(dialect, column), found.Type,
                    found.NotNull == !column.IsNullable, differences, bindings);
                if (mode == SpoSchemaMode.CheckOnly && trace is not null && column.DefaultExpression is not null)
                    ColumnDefaultSql.WarnIfDifferent(table, column, found.DefaultExpression, trace, dialect.ColumnType(column));
            }
            // D-135: a key the model says the database generates, and the database does not.
            if (column.IsGenerated && actual.TryGetValue(column.Name, out var key) && !key.Generated)
                differences.Add(new SpoSchemaDifference(SpoSchemaMismatchKind.KeyDiffers, table.Name, column.Name));
        }

        if (mode == SpoSchemaMode.CheckOnly)
        {
            var keyInDatabase = actual.Values.Where(c => c.KeyPosition > 0).OrderBy(c => c.KeyPosition).Select(c => c.Name);
            var keyDifference = new SpoSchemaDifference(SpoSchemaMismatchKind.KeyDiffers, table.Name, string.Join(", ", table.PrimaryKey));
            if (!keyInDatabase.SequenceEqual(table.PrimaryKey, dialect.NameComparer) && !differences.Contains(keyDifference))
                differences.Add(keyDifference);
            if (indexes is not null && table.Indexes.Count > 0)
                SchemaIndexCheck.Collect(table, indexes.TryGetValue(table.Name, out var found) ? found : [],
                    index => index.Condition is null ? null : dialect.RenderIndexCondition(index.Condition), dialect.NameComparer, differences);
            // In tenant mode the foreign keys are compared by shape too (card P1.F10.3a).
            if (foreignKeys is not null)
                SchemaForeignKeyCheck.Collect(table, foreignKeys.TryGetValue(table.Name, out var keys) ? keys : [], dialect.NameComparer, differences);
        }

        var extras = actual.Values.Where(c => !expected.Contains(dialect.FoldName(c.Name))).OrderBy(c => c.Name, StringComparer.Ordinal);
        if (mode == SpoSchemaMode.CheckOnly && table.IsGeneratedLinkTable && extras.Any())
            differences.Add(new SpoSchemaDifference(SpoSchemaMismatchKind.GeneratedLinkTableHasExtraColumns, table.Name));
        var rejected = mode == SpoSchemaMode.CheckOnly && !table.IsGeneratedLinkTable ? extras.Where(c => c.NotNull && !c.HasDefault) : extras;
        differences.AddRange(rejected.Select(extra => new SpoSchemaDifference(SpoSchemaMismatchKind.ExtraColumn, table.Name, extra.Name)));
    }

    // D-135, card P1.F20.1: which of the read columns the database generates. Only tables the model gives a generated key are asked about,
    // so a model without one sends no further statement.
    private static async Task MarkGeneratedCore(NpgsqlConnection connection, NpgsqlTransaction transaction, IReadOnlyList<SchemaTable> tables,
        HashSet<string> existing, Dictionary<string, Dictionary<string, ActualColumn>> actual, PostgreSqlDialect dialect, bool async, CancellationToken cancellationToken)
    {
        var names = tables.Where(t => existing.Contains(t.Name) && t.Columns.Any(static c => c.IsGenerated)).Select(t => t.Name).ToArray();
        if (names.Length == 0)
            return;
        var command = connection.CreateCommand();
        try
        {
            command.Transaction = transaction;
            var marker = dialect.ParameterMarker(0);
            command.CommandText = dialect.DescribeGeneratedColumns(marker, names.Any(static t => t.Contains('.', StringComparison.Ordinal)));
            command.Parameters.Add(new NpgsqlParameter(marker, names));
            var reader = async ? await command.ExecuteReaderAsync(cancellationToken) : command.ExecuteReader();
            try
            {
                while (async ? await reader.ReadAsync(cancellationToken) : reader.Read())
                    if (actual.TryGetValue(reader.GetString(0), out var columns) && columns.TryGetValue(reader.GetString(1), out var column))
                        columns[column.Name] = column with { Generated = true };
            }
            finally
            {
                if (async)
                    await reader.DisposeAsync();
                else
                    reader.Dispose();
            }
        }
        finally
        {
            if (async)
                await command.DisposeAsync();
            else
                command.Dispose();
        }
    }

    /// <summary>Reads the columns of every named table in one catalog statement (PERF-02); a table without rows has no entry.</summary>
    private static async Task<Dictionary<string, Dictionary<string, ActualColumn>>> ReadColumnsCore(
        NpgsqlConnection connection, NpgsqlTransaction transaction, IReadOnlyList<string> tables, PostgreSqlDialect dialect, bool async, CancellationToken cancellationToken, bool readDefaults = false)
    {
        var result = new Dictionary<string, Dictionary<string, ActualColumn>>(dialect.NameComparer);
        foreach (var table in tables)
            result[table] = new Dictionary<string, ActualColumn>(dialect.NameComparer);
        if (tables.Count == 0)
            return result;

        var command = connection.CreateCommand();
        try
        {
            command.Transaction = transaction;
            var marker = dialect.ParameterMarker(0);
            command.CommandText = PostgreSqlDialect.DescribeTables(marker, tables.Any(static t => t.Contains('.', StringComparison.Ordinal)), readDefaults);
            command.Parameters.Add(new NpgsqlParameter(marker, tables.ToArray()));
            var reader = async ? await command.ExecuteReaderAsync(cancellationToken) : command.ExecuteReader();
            try
            {
                while (async ? await reader.ReadAsync(cancellationToken) : reader.Read())
                {
                    var table = reader.GetString(0);
                    var column = new ActualColumn(reader.GetString(1), reader.GetString(2), reader.GetInt32(3) != 0, reader.GetInt32(4) != 0, reader.GetInt32(5),
                        readDefaults && !reader.IsDBNull(6) ? reader.GetString(6) : null);
                    if (result.TryGetValue(table, out var columns))
                        columns[column.Name] = column;
                }
            }
            finally
            {
                if (async)
                    await reader.DisposeAsync();
                else
                    reader.Dispose();
            }
        }
        finally
        {
            if (async)
                await command.DisposeAsync();
            else
                command.Dispose();
        }
        return result;
    }

    /// <summary>
    /// Reads the indexes of the existing tables that have an index in the model, in one catalog statement; no statement when no
    /// such table exists. A table without an index in the catalog has no entry.
    /// </summary>
    private static async Task<Dictionary<string, List<ActualIndex>>> ReadIndexesCore(NpgsqlConnection connection, NpgsqlTransaction transaction,
        IReadOnlyList<SchemaTable> tables, HashSet<string> existing, PostgreSqlDialect dialect, bool async, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, List<ActualIndex>>(dialect.NameComparer);
        var names = tables.Where(t => t.Indexes.Count > 0 && existing.Contains(t.Name)).Select(t => t.Name).Distinct(dialect.NameComparer).ToArray();
        if (names.Length == 0)
            return result;

        var command = connection.CreateCommand();
        try
        {
            command.Transaction = transaction;
            var marker = dialect.ParameterMarker(0);
            command.CommandText = dialect.DescribeIndexes(marker, names.Any(static t => t.Contains('.', StringComparison.Ordinal)));
            command.Parameters.Add(new NpgsqlParameter(marker, names));
            var reader = async ? await command.ExecuteReaderAsync(cancellationToken) : command.ExecuteReader();
            try
            {
                while (async ? await reader.ReadAsync(cancellationToken) : reader.Read())
                {
                    var table = reader.GetString(0);
                    if (!result.TryGetValue(table, out var list))
                        result[table] = list = [];
                    var columns = reader.GetFieldValue<string[]>(4);
                    var expectedCollations = reader.GetFieldValue<string[]>(5);
                    var indexCollations = reader.GetFieldValue<string[]>(6);
                    List<IndexKeyCollationDifference>? mismatches = null;
                    for (var key = 0; key < columns.Length; key++)
                        if (expectedCollations[key].Length != 0)
                            (mismatches ??= []).Add(new(columns[key], expectedCollations[key],
                                indexCollations[key].Length == 0 ? null : indexCollations[key]));
                    list.Add(new ActualIndex(reader.GetString(1), columns, reader.GetInt32(2) != 0,
                        reader.IsDBNull(3) ? null : reader.GetString(3)) { CollationDifferences = mismatches ?? [] });
                }
            }
            finally
            {
                if (async)
                    await reader.DisposeAsync();
                else
                    reader.Dispose();
            }
        }
        finally
        {
            if (async)
                await command.DisposeAsync();
            else
                command.Dispose();
        }
        return result;
    }

    /// <summary>
    /// Reads the foreign keys of the existing tables that have one in the model, in one catalog statement; no statement when no such
    /// table exists. A table without a foreign key in the catalog has no entry.
    /// </summary>
    private static async Task<Dictionary<string, List<ActualForeignKey>>> ReadForeignKeysCore(NpgsqlConnection connection, NpgsqlTransaction transaction,
        IReadOnlyList<SchemaTable> tables, HashSet<string> existing, PostgreSqlDialect dialect, bool async, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, List<ActualForeignKey>>(dialect.NameComparer);
        var names = tables.Where(t => t.ForeignKeys.Count > 0 && existing.Contains(t.Name)).Select(t => t.Name).Distinct(dialect.NameComparer).ToArray();
        if (names.Length == 0)
            return result;

        var command = connection.CreateCommand();
        try
        {
            command.Transaction = transaction;
            var marker = dialect.ParameterMarker(0);
            var qualified = tables.Any(static t => t.Schema is not null);
            var referred = qualified ? dialect.ParameterMarker(1) : null;
            command.CommandText = dialect.DescribeForeignKeys(marker, qualified, referred);
            command.Parameters.Add(new NpgsqlParameter(marker, names));
            if (referred is not null)
                command.Parameters.Add(new NpgsqlParameter(referred, tables.Select(static t => t.Name).ToArray()));
            var reader = async ? await command.ExecuteReaderAsync(cancellationToken) : command.ExecuteReader();
            try
            {
                while (async ? await reader.ReadAsync(cancellationToken) : reader.Read())
                {
                    var table = reader.GetString(0);
                    if (!result.TryGetValue(table, out var list))
                        result[table] = list = [];
                    list.Add(new ActualForeignKey(reader.GetString(2).Split(','), reader.GetString(1), reader.GetString(3).Split(',')));
                }
            }
            finally
            {
                if (async)
                    await reader.DisposeAsync();
                else
                    reader.Dispose();
            }
        }
        finally
        {
            if (async)
                await command.DisposeAsync();
            else
                command.Dispose();
        }
        return result;
    }

    // The column names of each named table as the catalog reports them, for the injection tests: the names are parameters.
    internal static IReadOnlyDictionary<string, IReadOnlyList<string>> CatalogColumnNamesForTests(NpgsqlConnection connection, IReadOnlyList<string> tables)
    {
        var transaction = connection.BeginTransaction();
        try
        {
            var columns = ReadColumnsCore(connection, transaction, tables, PostgreSqlDialect.Instance, async: false, default).GetAwaiter().GetResult();
            return columns.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<string>)pair.Value.Keys.ToList(), PostgreSqlDialect.Instance.NameComparer);
        }
        finally
        {
            transaction.Dispose();
        }
    }

    // D-135: the named schemas the tables are in; empty for a model without them, which then sends what it always sent.
    internal static string[] SchemasOf(IEnumerable<SchemaTable> tables) => [.. tables.Select(static t => t.Schema).OfType<string>().Distinct(StringComparer.Ordinal)];

    internal static async Task<List<string>> MissingSchemasCore(NpgsqlConnection connection, NpgsqlTransaction transaction, string[] schemas, bool async, CancellationToken cancellationToken)
    {
        if (schemas.Length == 0)
            return [];
        var found = new HashSet<string>(StringComparer.Ordinal);
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT nspname::text FROM pg_namespace WHERE nspname = ANY(@schemas::text[])";
            command.Parameters.Add(new NpgsqlParameter("schemas", schemas));
            await using var reader = async ? await command.ExecuteReaderAsync(cancellationToken) : command.ExecuteReader();
            while (async ? await reader.ReadAsync(cancellationToken) : reader.Read())
                found.Add(reader.GetString(0));
        }
        return [.. schemas.Where(s => !found.Contains(s))];
    }

    private static async Task<HashSet<string>> TableNamesCore(NpgsqlConnection connection, NpgsqlTransaction transaction, ISqlDialect dialect, bool async, CancellationToken cancellationToken,
        string[]? schemas = null, SpoTraceScope? trace = null)
    {
        var names = new HashSet<string>(dialect.NameComparer);
        var command = connection.CreateCommand();
        SpoTraceCommand? traced = null;
        try
        {
            command.Transaction = transaction;
            command.CommandText = dialect.ListTables();
            traced = trace?.StartSchema(command);
            var reader = async ? await command.ExecuteReaderAsync(cancellationToken) : command.ExecuteReader();
            try
            {
                while (async ? await reader.ReadAsync(cancellationToken) : reader.Read())
                    names.Add(reader.GetString(0));
                traced?.Finish(names.Count);
            }
            finally
            {
                if (async)
                    await reader.DisposeAsync();
                else
                    reader.Dispose();
            }
        }
        catch (Exception ex) when (SpoTraceCommand.Failed(traced, ex))
        {
            throw;
        }
        finally
        {
            if (async)
                await command.DisposeAsync();
            else
                command.Dispose();
        }
        if (schemas is { Length: > 0 })
        {
            await using var named = connection.CreateCommand();
            named.Transaction = transaction;
            named.CommandText = PostgreSqlDialect.ListSchemaTables("@schemas");
            named.Parameters.Add(new NpgsqlParameter("schemas", schemas));
            await using var reader = async ? await named.ExecuteReaderAsync(cancellationToken) : named.ExecuteReader();
            while (async ? await reader.ReadAsync(cancellationToken) : reader.Read())
                names.Add(reader.GetString(0));
        }
        return names;
    }

    /// <summary>
    /// Creates an empty database from the model and stamps it with its history (MG-03). CreateOrCheck and CheckOnly never call this
    /// (D-68); the Migrate mode will (MG-07).
    /// </summary>
    internal static void CreateStamped(NpgsqlConnection connection, SchemaModel model)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(model);
        var history = model.History ?? throw new InvalidOperationException("The model has no migration history to stamp.");
        var dialect = PostgreSqlDialect.Instance;
        CreateCollationsFirstCore(connection, model, async: false, default, trace: null, lockTimeout: null).GetAwaiter().GetResult();
        using var transaction = connection.BeginTransaction();
        if (TableNamesCore(connection, transaction, dialect, async: false, default).GetAwaiter().GetResult().Count > 0)
            throw new InvalidOperationException("Only an empty database can be created and stamped.");
        var created = new HashSet<string>(dialect.NameComparer);
        var deferred = new List<string>();
        CreateSchemas(connection, transaction, model.Tables);
        foreach (var statement in PostgreSqlCollations.CreateStatements(model.Tables))
            ExecuteCore(connection, transaction, statement, async: false, default).GetAwaiter().GetResult();
        foreach (var table in model.Tables)
            CreateTableCore(connection, transaction, table, created, deferred, async: false, default).GetAwaiter().GetResult();
        foreach (var statement in deferred)
            ExecuteCore(connection, transaction, statement, async: false, default).GetAwaiter().GetResult();
        ExecuteCore(connection, transaction, dialect.RenderCreateTable(history.Table), async: false, default).GetAwaiter().GetResult();
        foreach (var record in history.InstallRecords())
            InsertHistoryRowCore(connection, transaction, history, record, dialect, async: false, default).GetAwaiter().GetResult();
        transaction.Commit();
    }

    // The run-record table of update scripts (D-187): created if missing, in a transaction of its own.
    internal static void EnsureTable(NpgsqlConnection connection, SchemaTable table)
    {
        using var transaction = connection.BeginTransaction();
        if (!TableNames(connection, transaction).Contains(table.Name))
            ExecuteCore(connection, transaction, PostgreSqlDialect.Instance.RenderCreateTable(table), async: false, default).GetAwaiter().GetResult();
        transaction.Commit();
    }

    // ---- synchronous building blocks of the Migrate runner (MG-07) ----

    internal static HashSet<string> TableNames(NpgsqlConnection connection, NpgsqlTransaction transaction,
        string[]? schemas = null, SpoTraceScope? trace = null) =>
        TableNamesCore(connection, transaction, PostgreSqlDialect.Instance, async: false, default, schemas, trace).GetAwaiter().GetResult();

    internal static List<SpoHistoryRow> ReadHistoryRows(NpgsqlConnection connection, NpgsqlTransaction? transaction, string table) =>
        ReadHistoryRowsCore(connection, transaction!, table, PostgreSqlDialect.Instance, async: false, default).GetAwaiter().GetResult();

    internal static void InsertHistoryRow(NpgsqlConnection connection, NpgsqlTransaction transaction, SchemaHistory history, SchemaHistoryRecord record) =>
        InsertHistoryRowCore(connection, transaction, history, record, PostgreSqlDialect.Instance, async: false, default).GetAwaiter().GetResult();

    /// <summary>Creates the model's tables, the history table and the install rows inside <paramref name="transaction"/>.</summary>
    internal static void CreateStampedIn(NpgsqlConnection connection, NpgsqlTransaction transaction, SchemaModel model, SchemaHistory history)
    {
        var dialect = PostgreSqlDialect.Instance;
        var created = new HashSet<string>(dialect.NameComparer);
        var deferred = new List<string>();
        // D-135: the first Migrate of an empty database creates the named schemas before any table goes into them.
        CreateSchemas(connection, transaction, model.Tables);
        foreach (var statement in PostgreSqlCollations.CreateStatements(model.Tables))
            ExecuteCore(connection, transaction, statement, async: false, default).GetAwaiter().GetResult();
        foreach (var table in model.Tables)
            CreateTableCore(connection, transaction, table, created, deferred, async: false, default).GetAwaiter().GetResult();
        foreach (var statement in deferred)
            ExecuteCore(connection, transaction, statement, async: false, default).GetAwaiter().GetResult();
        foreach (var view in model.Views)
            ExecuteCore(connection, transaction, dialect.CreateView(view.Name, view.Select), async: false, default).GetAwaiter().GetResult();
        ExecuteCore(connection, transaction, dialect.RenderCreateTable(history.Table), async: false, default).GetAwaiter().GetResult();
        foreach (var record in history.InstallRecords())
            InsertHistoryRow(connection, transaction, history, record);
    }

    private static void CreateSchemas(NpgsqlConnection connection, NpgsqlTransaction transaction, IReadOnlyList<SchemaTable> tables)
    {
        foreach (var missing in MissingSchemasCore(connection, transaction, SchemasOf(tables), async: false, default).GetAwaiter().GetResult())
            ExecuteCore(connection, transaction, PostgreSqlDialect.Instance.RenderCreateSchema(missing), async: false, default).GetAwaiter().GetResult();
    }

    /// <summary>The verify step: every table and view of the model exists and passes the <c>CheckOnly</c> structure check (migrations.md).</summary>
    internal static void Verify(NpgsqlConnection connection, NpgsqlTransaction transaction, SchemaModel model, ExistingColumnMap? bindings = null,
        bool checkAuditGuards = false)
    {
        var differences = TableDifferences(connection, transaction, model.Tables, bindings);
        CollectViewsCore(connection, transaction, model.ViewsToCheck, PostgreSqlDialect.Instance, differences, async: false, default).GetAwaiter().GetResult();
        if (checkAuditGuards)
        {
            var present = model.Tables.Where(table => !differences.Any(d => d.Kind == SpoSchemaMismatchKind.MissingTable && d.Table == table.Name)).ToArray();
            var invalid = PostgreSqlAuditGuard.FindInvalidAsync(connection, transaction, present, async: false, default).GetAwaiter().GetResult();
            differences.AddRange(AuditGuardDifferences(invalid));
        }
        if (differences.Count > 0)
            throw new SpoSchemaMismatchException(differences);
    }

    // Card P1.F19.5b: checks every model view for presence, column names and order, and column storage type.
    internal static async Task CheckExistingViewsCore(NpgsqlConnection connection, NpgsqlTransaction transaction, SchemaModel model,
        PostgreSqlDialect dialect, bool async, CancellationToken ct)
    {
        if (model.ExistingViews.Count == 0)
            return;
        var differences = new List<SpoSchemaDifference>();
        await CollectViewsCore(connection, transaction, model.ExistingViews, dialect, differences, async, ct);
        if (differences.Count > 0)
            throw new SpoSchemaMismatchException(differences);
    }

    private static async Task CollectViewsCore(NpgsqlConnection connection, NpgsqlTransaction transaction, IReadOnlyList<SchemaView> views,
        PostgreSqlDialect dialect, List<SpoSchemaDifference> differences, bool async, CancellationToken ct)
    {
        foreach (var group in views.GroupBy(static view => view.Table.Schema))
            await CollectViewSchemaCore(connection, transaction, group, group.Key, dialect, differences, async, ct);
    }

    private static async Task CollectViewSchemaCore(NpgsqlConnection connection, NpgsqlTransaction transaction, IEnumerable<SchemaView> views,
        string? schema, PostgreSqlDialect dialect, List<SpoSchemaDifference> differences, bool async, CancellationToken ct)
    {
        var catalogSchema = schema is null ? "current_schema()" : "quote_ident(@schema)";
        var existing = new HashSet<string>(dialect.NameComparer);
        await using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = transaction;
            cmd.CommandText = $"SELECT c.relname::text FROM pg_class c WHERE c.relnamespace = to_regnamespace({catalogSchema}) AND c.relkind = 'v'";
            if (schema is not null)
                cmd.Parameters.Add(new NpgsqlParameter("schema", schema));
            await using var reader = async ? await cmd.ExecuteReaderAsync(ct) : cmd.ExecuteReader();
            while (async ? await reader.ReadAsync(ct) : reader.Read())
                existing.Add(reader.GetString(0));
        }
        var present = views.Select(static view => QualifiedName.Bare(view.Name)).Where(existing.Contains).ToArray();
        var colsByView = new Dictionary<string, List<(string Name, string Type)>>(dialect.NameComparer);
        if (present.Length > 0)
        {
            await using var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText =
                "SELECT c.relname::text, a.attname::text, format_type(a.atttypid, a.atttypmod) " +
                "FROM pg_class c JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum > 0 AND NOT a.attisdropped " +
                $"WHERE c.relnamespace = to_regnamespace({catalogSchema}) AND c.relkind = 'v' AND c.relname::text = ANY(@views::text[]) " +
                "ORDER BY c.relname, a.attnum";
            cmd.Parameters.Add(new NpgsqlParameter("views", present));
            if (schema is not null)
                cmd.Parameters.Add(new NpgsqlParameter("schema", schema));
            await using var reader = async ? await cmd.ExecuteReaderAsync(ct) : cmd.ExecuteReader();
            while (async ? await reader.ReadAsync(ct) : reader.Read())
            {
                var vn = reader.GetString(0);
                if (!colsByView.TryGetValue(vn, out var list))
                    colsByView[vn] = list = [];
                list.Add((reader.GetString(1), reader.GetString(2)));
            }
        }
        foreach (var view in views)
        {
            var name = QualifiedName.Bare(view.Name);
            if (!existing.Contains(name))
            {
                differences.Add(new SpoSchemaDifference(SpoSchemaMismatchKind.MissingView, view.Name));
                continue;
            }
            var actual = colsByView.GetValueOrDefault(name) ?? [];
            view.CollectColumnDifferences(actual, dialect.NameComparer, (act, exp) => ViewTypeMatches(act, dialect.ColumnType(exp)), differences);
        }
    }

    // Lengths and precisions are not compared: an expression column has none. An integer column may read as another integer type, because an
    // aggregate widens (COUNT(*) and SUM of an integer are bigint), and a bigint as numeric (SUM of a bigint); a numeric is never taken for a
    // smaller integer, where a fraction (an average) could hide. Any other kind of type is a difference (card P1.F19.5b).
    private static bool ViewTypeMatches(string actual, string expected)
    {
        if (string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            return true;
        static string BaseType(string t)
        {
            var paren = t.IndexOf('(');
            var core = (paren >= 0 ? t[..paren] : t).Trim().ToLowerInvariant();
            return core switch
            {
                "character varying" or "varchar" or "character" or "char" or "text" => "text",
                "int4" or "integer" => "integer",
                "int8" or "bigint" => "bigint",
                "int2" or "smallint" => "smallint",
                "bool" or "boolean" => "boolean",
                "float8" or "double precision" => "double precision",
                "float4" or "real" => "real",
                "decimal" or "numeric" => "numeric",
                "timestamptz" or "timestamp with time zone" => "timestamp with time zone",
                "time without time zone" or "time" => "time",
                _ => core,
            };
        }
        var (a, e) = (BaseType(actual), BaseType(expected));
        if (a == e)
            return true;
        static bool IsInteger(string t) => t is "smallint" or "integer" or "bigint";
        return IsInteger(e) && (IsInteger(a) || (a == "numeric" && e == "bigint"));
    }

    /// <summary>The <c>CheckOnly</c> check of the given tables, which must exist (a missing one is reported as such).</summary>
    internal static void CheckTables(NpgsqlConnection connection, NpgsqlTransaction transaction, IReadOnlyList<SchemaTable> tables, ExistingColumnMap? bindings = null)
    {
        var differences = TableDifferences(connection, transaction, tables, bindings);
        if (differences.Count > 0)
            throw new SpoSchemaMismatchException(differences);
    }

    /// <summary>Every difference of the given tables against the <c>CheckOnly</c> rules, in model order (CHK-01, MG-08).</summary>
    internal static List<SpoSchemaDifference> TableDifferences(NpgsqlConnection connection, NpgsqlTransaction transaction, IReadOnlyList<SchemaTable> tables,
        ExistingColumnMap? bindings = null)
    {
        var dialect = PostgreSqlDialect.Instance;
        var existing = TableNames(connection, transaction, SchemasOf(tables));
        var present = tables.Where(t => existing.Contains(t.Name)).Select(t => t.Name).ToList();
        var actual = ReadColumnsCore(connection, transaction, present, dialect, async: false, default).GetAwaiter().GetResult();
        var indexes = ReadIndexesCore(connection, transaction, tables, existing, dialect, async: false, default).GetAwaiter().GetResult();
        // In tenant or company mode the composite foreign keys keep a reference inside its tenant or company, so the check after a migration compares them too.
        var foreignKeys = SchemaForeignKeyCheck.Applies(tables)
            ? ReadForeignKeysCore(connection, transaction, tables, existing, dialect, async: false, default).GetAwaiter().GetResult()
            : null;
        MarkGeneratedCore(connection, transaction, tables, existing, actual, dialect, async: false, default).GetAwaiter().GetResult();
        var differences = new List<SpoSchemaDifference>();
        foreach (var table in tables)
        {
            if (!existing.Contains(table.Name))
                differences.Add(new SpoSchemaDifference(SpoSchemaMismatchKind.MissingTable, table.Name));
            else
                CollectTable(actual[table.Name], table, SpoSchemaMode.CheckOnly, dialect, differences, indexes, foreignKeys, bindings);
        }
        return differences;
    }

    internal static async Task RepairAuditGuardsCore(NpgsqlConnection connection, NpgsqlTransaction transaction,
        IReadOnlyList<SchemaTable> tables, bool async, CancellationToken cancellationToken, bool lockCreation = false, SpoTraceScope? trace = null)
    {
        var invalid = await PostgreSqlAuditGuard.FindInvalidAsync(connection, transaction, tables, async, cancellationToken);
        if (invalid.Count == 0)
            return;
        if (lockCreation)
        {
            await LockCreationCore(connection, transaction, async, cancellationToken);
            invalid = await PostgreSqlAuditGuard.FindInvalidAsync(connection, transaction, tables, async, cancellationToken);
        }
        foreach (var (table, guard) in invalid)
        {
            try
            {
                foreach (var statement in guard.Install(table))
                    await ExecuteCore(connection, transaction, statement, async, cancellationToken, trace);
            }
            catch (PostgresException failure) when (PostgreSqlAuditGuard.MapRepairPermissionError(table, failure) is { } mismatch)
            {
                throw mismatch;
            }
        }
        if (invalid.Count != 0)
        {
            var remaining = await PostgreSqlAuditGuard.FindInvalidAsync(connection, transaction, tables, async, cancellationToken);
            if (remaining.Count != 0)
                throw new SpoSchemaMismatchException(AuditGuardDifferences(remaining));
        }
    }

    private static SpoSchemaDifference[] AuditGuardDifferences(IEnumerable<(string Table, PostgreSqlAuditGuard.Trigger Guard)> invalid) =>
        [.. invalid.Select(static entry => entry.Table).Distinct(StringComparer.Ordinal)
            .Select(static table => new SpoSchemaDifference(SpoSchemaMismatchKind.AuditGuardMissing, table))];

    internal static void CreateHistoryTable(NpgsqlConnection connection, NpgsqlTransaction transaction, SchemaHistory history) =>
        ExecuteCore(connection, transaction, PostgreSqlDialect.Instance.RenderCreateTable(history.Table), async: false, default).GetAwaiter().GetResult();

    // The history rows as the check needs them: stream, version and model hash (MG-03).
    private static async Task<List<SpoHistoryRow>> ReadHistoryRowsCore(NpgsqlConnection connection, NpgsqlTransaction transaction, string table,
        ISqlDialect dialect, bool async, CancellationToken cancellationToken)
    {
        var rows = new List<SpoHistoryRow>();
        var command = connection.CreateCommand();
        try
        {
            command.Transaction = transaction;
            command.CommandText = $"SELECT {dialect.QuoteIdentifier("stream")}, {dialect.QuoteIdentifier("version")}, {dialect.QuoteIdentifier("model_hash")}, " +
                $"{dialect.QuoteIdentifier("kind")}, {dialect.QuoteIdentifier("checksum")} " +
                $"FROM {dialect.QuoteIdentifier(table)}";
            var reader = async ? await command.ExecuteReaderAsync(cancellationToken) : command.ExecuteReader();
            try
            {
                while (async ? await reader.ReadAsync(cancellationToken) : reader.Read())
                    rows.Add(new SpoHistoryRow(reader.GetString(0), reader.GetInt64(1), reader.GetString(2)) { Kind = reader.GetString(3), Checksum = reader.GetString(4) });
            }
            finally
            {
                if (async)
                    await reader.DisposeAsync();
                else
                    reader.Dispose();
            }
        }
        finally
        {
            if (async)
                await command.DisposeAsync();
            else
                command.Dispose();
        }
        return rows;
    }

    // One history row, every column, with values as parameters (the column names come from the history table's definition).
    private static async Task InsertHistoryRowCore(NpgsqlConnection connection, NpgsqlTransaction transaction, SchemaHistory history,
        SchemaHistoryRecord record, ISqlDialect dialect, bool async, CancellationToken cancellationToken)
    {
        object[] values =
        [
            record.Stream, record.Version, record.Name, record.Kind, (object?)record.AdoptedFrom ?? DBNull.Value, record.Checksum,
            record.ModelHash, record.Additive, record.State, record.AppliedAt, record.FrameworkVersion, record.DurationMs,
        ];
        var columns = string.Join(", ", history.Table.Columns.Select(c => dialect.QuoteIdentifier(c.Name)));
        var markers = string.Join(", ", Enumerable.Range(0, values.Length).Select(dialect.ParameterMarker));
        var command = connection.CreateCommand();
        try
        {
            command.Transaction = transaction;
            command.CommandText = $"INSERT INTO {dialect.QuoteIdentifier(history.TableName)} ({columns}) VALUES ({markers})";
            for (var i = 0; i < values.Length; i++)
                command.Parameters.Add(new NpgsqlParameter(dialect.ParameterMarker(i), values[i]));
            if (async)
                await command.ExecuteNonQueryAsync(cancellationToken);
            else
                command.ExecuteNonQuery();
        }
        finally
        {
            if (async)
                await command.DisposeAsync();
            else
                command.Dispose();
        }
    }

    // Every path that creates a table of the model goes through here, so an audit table is never without its guard (D-92, card P1.F15.17).
    private static async Task CreateTableCore(NpgsqlConnection connection, NpgsqlTransaction transaction, SchemaTable table, ISet<string> created,
        List<string> deferred, bool async, CancellationToken cancellationToken, Frelis.SPO.Core.Diagnostics.SpoTraceScope? trace = null)
    {
        await ExecuteCore(connection, transaction, PostgreSqlDialect.Instance.RenderCreateTable(table, created, deferred), async, cancellationToken, trace);
        foreach (var guard in PostgreSqlAuditGuard.CreateStatements(table.Name, table.AuditKind))
            await ExecuteCore(connection, transaction, guard, async, cancellationToken, trace);
        created.Add(table.Name);
    }

    // The statements that create the model's tables are traced (P1.F5.9); the callers without a trace are the migration paths.
    private static async Task ExecuteCore(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, bool async, CancellationToken cancellationToken,
        Frelis.SPO.Core.Diagnostics.SpoTraceScope? trace = null)
    {
        var command = connection.CreateCommand();
        Frelis.SPO.Core.Diagnostics.SpoTraceCommand? traced = null;
        try
        {
            command.Transaction = transaction;
            command.CommandText = sql;
            traced = trace?.StartSchema(command);
            var affected = async ? await command.ExecuteNonQueryAsync(cancellationToken) : command.ExecuteNonQuery();
            traced?.Finish(Math.Max(affected, 0));
        }
        catch (Exception ex) when (Frelis.SPO.Core.Diagnostics.SpoTraceCommand.Failed(traced, ex))
        {
            throw; // never reached: the filter only reports and lets the exception pass
        }
        finally
        {
            if (async)
                await command.DisposeAsync();
            else
                command.Dispose();
        }
    }

    /// <summary>A column as the database reports it: storage type, nullability, default and position in the primary key (0 if none).</summary>
    private sealed record ActualColumn(string Name, string Type, bool NotNull, bool HasDefault, int KeyPosition, string? DefaultExpression)
    {
        /// <summary>Whether the database generates the value (D-135); read only for the tables the model gives a generated key.</summary>
        public bool Generated { get; init; }
    }
}
