using System.Text.Json;
using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Provider.SqlServer.Resources;
using Frelis.SPO.Provider.SqlServer.Sql;

namespace Frelis.SPO.Provider.SqlServer.Schema;

/// <summary>Creates the model's tables in an empty schema, or checks an existing schema against the model (card P1.F12.5).</summary>
/// <remarks>
/// <para><see cref="SpoSchemaMode.CreateOrCheck"/> creates every table when the schema has none, and checks otherwise;
/// <see cref="SpoSchemaMode.CheckOnly"/> never writes. Every difference is collected before anything is thrown (CHK-01).
/// The migration modes come with card P1.F12.6.</para>
/// <para>DDL is transactional on SQL Server: the tables of a model are created in one transaction, or none is.</para>
/// <para>The catalog queries read <c>sys.</c> views of the provider's schema only. Table names travel as one JSON parameter, so a
/// statement never holds a name from the model as text.</para>
/// </remarks>
internal static class SqlServerSchemaInitializer
{
    public static void EnsureSchema(SqlConnection connection, SchemaModel model, SpoSchemaMode mode, SqlServerDialect dialect,
        SqlTransaction? applicationTransaction = null, SpoTraceScope? trace = null, ExistingColumnMap? bindings = null) =>
        EnsureSchemaCore(connection, model, mode, dialect, async: false, default, applicationTransaction, trace, bindings).GetAwaiter().GetResult();

    public static Task EnsureSchemaAsync(SqlConnection connection, SchemaModel model, SpoSchemaMode mode, SqlServerDialect dialect,
        CancellationToken cancellationToken, SqlTransaction? applicationTransaction = null, SpoTraceScope? trace = null, ExistingColumnMap? bindings = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return EnsureSchemaCore(connection, model, mode, dialect, async: true, cancellationToken, applicationTransaction, trace, bindings);
    }

    /// <summary>The most retries after a catalog-read deadlock (SQL Server error 1205) when opening or checking a schema (cards P1.F12.21, P1.F9.8).</summary>
    // An owned startup check can keep becoming the low-priority victim while several DDL transactions overlap.
    // The full delay budget is under 13 seconds with jitter, apart from the time spent executing the individual reads.
    internal const int CatalogReadRetries = 12;

    // Leave time for SQL Server's deadlock monitor and return before the driver's default command timeout.
    internal const int ActivationCatalogLockWaitMilliseconds = 7_000;
    internal const int ActivationCatalogLockRetries = 2;

    private const int DeadlockVictim = 1205;
    private const int LockWaitExpired = 1222;

    internal static bool IsDeadlockVictim(Exception ex) => IsCatalogError(ex, DeadlockVictim);

    private static bool IsCatalogError(Exception ex, int number) =>
        ex is SqlException sql && sql.Number == number
        || ex is SimulatedCatalogReadException simulated && simulated.Number == number;

    internal sealed class SimulatedCatalogReadException(int number = DeadlockVictim) : Exception
    {
        public int Number { get; } = number;
    }

    private static async Task EnsureSchemaCore(SqlConnection connection, SchemaModel model, SpoSchemaMode mode, SqlServerDialect dialect, bool async,
        CancellationToken cancellationToken, SqlTransaction? applicationTransaction, SpoTraceScope? trace, ExistingColumnMap? bindings)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(dialect);
        if (mode == SpoSchemaMode.Migrate)
        {
            // The runner owns its transaction: it takes the application lock first (MG-07). It is synchronous, so the async twin runs the same code.
            cancellationToken.ThrowIfCancellationRequested();
            Migrations.SqlServerMigrationRunner.Migrate(connection, model, dialect, canRetry: applicationTransaction is null, bindings: bindings);
            return;
        }

        // On the application's transaction the checks join it and never commit or dispose it (CONN-01), nor can they restart it after a deadlock.
        var owned = applicationTransaction is null;
        await RetryCatalogReadAsync(async, owned, async _ =>
        {
            bindings?.Clear();
            var creating = false;
            int? previousLockTimeout = null;
            var catalogSettingsApplied = false;
            var transaction = applicationTransaction
                ?? (async ? (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken) : connection.BeginTransaction());
            try
            {
                if (owned)
                {
                    var prior = await ReadLockTimeoutCore(connection, transaction, async, cancellationToken);
                    previousLockTimeout = prior;
                    var lockTimeout = prior < 0 ? ActivationCatalogLockWaitMilliseconds : Math.Min(prior, ActivationCatalogLockWaitMilliseconds);
                    catalogSettingsApplied = true;
                    await SetDeadlockPriorityCore(connection, transaction, low: true, async, cancellationToken, lockTimeout);
                }
                if (owned)
                    Interlocked.Increment(ref activationCatalogReads);
                var existing = await TableNamesCore(connection, transaction, dialect, async, cancellationToken);
                // The first catalog read can miss a table while another initializer is creating the schema. Recheck an incomplete
                // result under the same per-schema application lock that guards creation. A complete schema stays on the fast path.
                if (mode == SpoSchemaMode.CreateOrCheck && (existing.Count == 0 || model.Tables.Any(table => !existing.Contains(table.Name))))
                    existing = await RecheckTableNamesCore(connection, transaction, dialect, createIfEmpty: true, owned, async, cancellationToken);
                else if (mode == SpoSchemaMode.CheckOnly && model.Tables.Any(table => !existing.Contains(table.Name)))
                    existing = await RecheckTableNamesCore(connection, transaction, dialect, createIfEmpty: false, owned, async, cancellationToken);
                if (mode == SpoSchemaMode.RequireCurrent)
                {
                    await CheckExistingViewsCore(connection, transaction, model, dialect, async, cancellationToken);
                    // MG-03: the history rows only; no model table is read (migrations.md, schema modes).
                    var history = model.History ?? throw new InvalidOperationException("The model has no migration history to check.");
                    var historyExists = existing.Contains(history.TableName);
                    var rows = historyExists ? ReadHistoryRows(dialect, connection, transaction, history.TableName) : [];
                    history.RequireCurrent(existing.Count > 0, historyExists, rows);
                    if (bindings is not null && rows.Any(static row => row.Kind == "adopted"))
                        Verify(dialect, connection, transaction, model, bindings, checkAuditGuards: true);
                }
                else if (mode == SpoSchemaMode.CreateOrCheck && existing.Count == 0)
                {
                    await CheckExistingViewsCore(connection, transaction, model, dialect, async, cancellationToken);
                    if (catalogSettingsApplied)
                    {
                        await SetDeadlockPriorityCore(connection, transaction, low: false, async, cancellationToken, previousLockTimeout);
                        catalogSettingsApplied = false;
                    }
                    creating = true;
                    // A foreign key to a table that comes later in the model is added after all tables exist.
                    var created = new HashSet<string>(StringComparer.Ordinal);
                    var deferred = new List<string>();
                    foreach (var table in model.Tables)
                    {
                        await ExecuteCore(connection, transaction, dialect.RenderCreateTable(table, created, deferred), async, cancellationToken, trace);
                        foreach (var guard in SqlServerAuditGuard.CreateStatements(dialect, table))
                            await ExecuteCore(connection, transaction, guard, async, cancellationToken, trace);
                        created.Add(table.Name);
                    }
                    foreach (var statement in deferred)
                        await ExecuteCore(connection, transaction, statement, async, cancellationToken, trace);
                    // Card P1.F19.2: the views come after every table they read from, each after the views it reads from.
                    foreach (var view in model.Views)
                        await ExecuteCore(connection, transaction, dialect.CreateView(view.Name, view.Select), async, cancellationToken, trace);
                }
                else
                {
                    var differences = await DifferencesCore(connection, transaction, model.Tables, existing, mode, dialect, async, cancellationToken,
                        SchemaForeignKeyCheck.Applies(model, mode), bindings, trace);
                    await CollectViewsCore(connection, transaction, model.ViewsToCheck, dialect, differences, async, cancellationToken);
                    if (mode == SpoSchemaMode.CheckOnly)
                    {
                        var present = model.Tables.Where(table => existing.Contains(table.Name)).ToArray();
                        var invalid = await SqlServerAuditGuard.FindInvalidAsync(connection, transaction, dialect, present, async, cancellationToken);
                        differences.AddRange(AuditGuardDifferences(invalid));
                    }
                    if (differences.Count > 0)
                    {
                        foreach (var (table, column) in model.SoftDeleteStillIn(differences))
                            RefuseSoftDeletedRows(table, column, await SoftDeletedRowsCore(dialect, connection, transaction, table, column, async, cancellationToken));
                        throw new SpoSchemaMismatchException(differences);
                    }
                    if (mode == SpoSchemaMode.CreateOrCheck
                        && (await SqlServerAuditGuard.FindInvalidAsync(connection, transaction, dialect, model.Tables, async, cancellationToken)).Count != 0)
                    {
                        await LockCreationCore(connection, transaction, dialect, shared: false, async, cancellationToken);
                        if (catalogSettingsApplied)
                        {
                            await SetDeadlockPriorityCore(connection, transaction, low: false, async, cancellationToken, previousLockTimeout);
                            catalogSettingsApplied = false;
                        }
                        creating = true;
                        await RepairAuditGuardsCore(connection, transaction, dialect, model.Tables, async, cancellationToken, trace);
                    }
                }

                if (owned)
                {
                    if (catalogSettingsApplied)
                    {
                        await SetDeadlockPriorityCore(connection, transaction, low: false, async, cancellationToken, previousLockTimeout);
                        catalogSettingsApplied = false;
                    }
                    if (async)
                        await transaction.CommitAsync(cancellationToken);
                    else
                        transaction.Commit();
                }
                return true;
            }
            catch (Exception ex) when (creating && IsDeadlockVictim(ex))
            {
                // A deadlock after DDL started is not a pure catalog read; report the typed deadlock error without retrying the creation.
                throw new SpoDeadlockException(ex);
            }
            catch (Exception ex) when (creating && IsCatalogError(ex, LockWaitExpired))
            {
                throw new SpoLockTimeoutException(ex);
            }
            finally
            {
                if (owned)
                {
                    if (async)
                        await transaction.DisposeAsync();
                    else
                        transaction.Dispose();
                    if (catalogSettingsApplied)
                        await TryRestoreDeadlockPriorityAsync(connection, async, previousLockTimeout);
                }
            }
        }, cancellationToken, pause: null, retryActivationLockWait: true);
    }

    internal static void SetDeadlockPriority(SqlConnection connection, SqlTransaction? transaction, bool low) =>
        SetDeadlockPriorityCore(connection, transaction, low, async: false, default).GetAwaiter().GetResult();

    internal static void TryRestoreDeadlockPriority(SqlConnection connection) =>
        TryRestoreDeadlockPriorityAsync(connection, async: false).GetAwaiter().GetResult();

    private static async Task<int> ReadLockTimeoutCore(SqlConnection connection, SqlTransaction transaction, bool async, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT @@LOCK_TIMEOUT";
        return Convert.ToInt32(async ? await command.ExecuteScalarAsync(cancellationToken) : command.ExecuteScalar(),
            System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task SetDeadlockPriorityCore(SqlConnection connection, SqlTransaction? transaction, bool low, bool async,
        CancellationToken cancellationToken, int? lockTimeout = null)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var priority = low ? "SET DEADLOCK_PRIORITY LOW" : "SET DEADLOCK_PRIORITY NORMAL";
        command.CommandText = lockTimeout is { } milliseconds
            ? priority + "; SET LOCK_TIMEOUT " + milliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : priority;
        if (async)
            await command.ExecuteNonQueryAsync(cancellationToken);
        else
            command.ExecuteNonQuery();
    }

    private static async Task TryRestoreDeadlockPriorityAsync(SqlConnection connection, bool async, int? lockTimeout = null)
    {
        if (connection.State != System.Data.ConnectionState.Open)
            return;
        try
        {
            await SetDeadlockPriorityCore(connection, null, low: false, async, CancellationToken.None, lockTimeout);
        }
        catch (SqlException)
        {
            // Connection may have been broken by the error; pool reset restores session state on reuse.
        }
        catch (InvalidOperationException)
        {
            // Connection closed between the state check and the command.
        }
    }

    private static int activationLockWaitRestarts;
    private static int activationCatalogReads;

    /// <summary>How many catalog reads of an activation have begun, counting restarts; only for tests, which start a lock-hold budget when a read begins, not when activation does.</summary>
    internal static int ActivationCatalogReadsStarted => Volatile.Read(ref activationCatalogReads);

    /// <summary>How many catalog reads of an activation were restarted after a bounded lock wait; only for tests, which cannot see the restart from the server reliably under load.</summary>
    internal static int ActivationLockWaitRestarts => Volatile.Read(ref activationLockWaitRestarts);

    internal static Task<TResult> RetryCatalogReadAsync<TResult>(bool async, bool canRetry, Func<int, Task<TResult>> read, CancellationToken cancellationToken) =>
        RetryCatalogReadAsync(async, canRetry, read, cancellationToken, pause: null);

    internal static async Task<TResult> RetryCatalogReadAsync<TResult>(bool async, bool canRetry, Func<int, Task<TResult>> read,
        CancellationToken cancellationToken, Func<int, CancellationToken, Task>? pause, bool retryActivationLockWait = false)
    {
        for (var attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return await read(attempt);
            }
            catch (Exception ex) when (IsDeadlockVictim(ex))
            {
                if (!canRetry || attempt > CatalogReadRetries)
                    throw new SpoDeadlockException(ex);
            }
            catch (Exception ex) when (retryActivationLockWait && IsCatalogError(ex, LockWaitExpired))
            {
                if (!canRetry || attempt > ActivationCatalogLockRetries)
                    throw new SpoLockTimeoutException(SqlServerMessages.SchemaActivationLockTimeout, ex);
                Interlocked.Increment(ref activationLockWaitRestarts);
            }
            if (pause is not null)
                await pause(attempt, cancellationToken);
            else
                await PauseBeforeCatalogRetryAsync(async, attempt, cancellationToken);
        }
    }

    internal static TimeSpan CatalogRetryDelay(int attempt, double jitter)
    {
        var milliseconds = attempt switch
        {
            1 => 25,
            2 => 50,
            3 => 100,
            4 => 200,
            5 => 400,
            6 => 600,
            7 => 800,
            8 => 1000,
            9 => 1250,
            10 => 1500,
            11 => 1750,
            _ => 2000,
        };
        return TimeSpan.FromMilliseconds(milliseconds * (0.75 + (jitter * 0.5)));
    }

    private static async Task PauseBeforeCatalogRetryAsync(bool async, int attempt, CancellationToken cancellationToken)
    {
        var pause = CatalogRetryDelay(attempt, Random.Shared.NextDouble());
        if (async)
            await Task.Delay(pause, cancellationToken);
        else
        {
            cancellationToken.WaitHandle.WaitOne(pause);
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    /// <summary>Every difference between the model's tables and the schema, in model order; one catalog read for the columns and, in <c>CheckOnly</c>, one for the indexes.</summary>
    internal static async Task<List<SpoSchemaDifference>> DifferencesCore(SqlConnection connection, SqlTransaction? transaction, IReadOnlyList<SchemaTable> tables,
        HashSet<string> existing, SpoSchemaMode mode, SqlServerDialect dialect, bool async, CancellationToken cancellationToken, bool foreignKeys = false, ExistingColumnMap? bindings = null, SpoTraceScope? trace = null)
    {
        var present = tables.Where(t => existing.Contains(t.Name)).Select(t => t.Name).ToList();
        var columns = new Dictionary<string, Dictionary<string, SqlServerActualColumn>>(StringComparer.Ordinal);
        var indexes = new Dictionary<string, List<ActualIndex>>(StringComparer.Ordinal);
        var keys = foreignKeys ? new Dictionary<string, List<ActualForeignKey>>(StringComparer.Ordinal) : null;
        foreach (var name in present)
        {
            columns[name] = new Dictionary<string, SqlServerActualColumn>(StringComparer.Ordinal);
            indexes[name] = [];
            keys?.Add(name, []);
        }

        if (present.Count > 0)
        {
            var names = JsonSerializer.Serialize(present);
            var readDefaults = mode == SpoSchemaMode.CheckOnly && trace is not null && tables.Any(static t => t.Columns.Any(static c => c.DefaultExpression is not null));
            var readIdentity = tables.Any(static t => t.Columns.Any(static c => c.IsGenerated));
            var columnsSql = readIdentity ? dialect.DescribeTablesWithIdentity("@tables", readDefaults)
                : readDefaults ? dialect.DescribeTablesWithDefaults("@tables") : dialect.DescribeTables("@tables");
            await ReadCore(connection, transaction, columnsSql, names, async, cancellationToken, reader =>
            {
                var column = new SqlServerActualColumn(
                    reader.GetString(1),
                    SqlServerSchemaCheck.ActualType(reader.GetString(2), reader.GetInt32(3), reader.GetInt32(4), reader.GetInt32(5), reader.IsDBNull(6) ? null : reader.GetString(6)),
                    reader.GetInt32(7) == 0, reader.GetInt32(8) != 0, reader.GetInt32(9),
                    readDefaults && !reader.IsDBNull(10) ? reader.GetString(10) : null,
                    IsIdentity: readIdentity && reader.GetInt32(readDefaults ? 11 : 10) != 0,
                    HasInsteadOfInsertTrigger: readIdentity && reader.GetInt32(readDefaults ? 12 : 11) != 0);
                if (columns.TryGetValue(reader.GetString(0), out var ofTable))
                    ofTable[column.Name] = column;
            });
            if (mode == SpoSchemaMode.CheckOnly)
            {
                // One row per key column, in no order (P1.CI.FLAKE4b): grouped by index here, columns ordered by their key position.
                var found = new Dictionary<(string Table, string Index), CatalogIndex>();
                await ReadCore(connection, transaction, dialect.DescribeIndexes("@tables"), names, async, cancellationToken, reader =>
                {
                    var key = (reader.GetString(0), reader.GetString(1));
                    if (!found.TryGetValue(key, out var index))
                        found[key] = index = new CatalogIndex(reader.GetInt32(6) != 0, reader.GetInt32(2) == 0 || reader.IsDBNull(3) ? null : reader.GetString(3));
                    index.Columns.Add((reader.GetInt32(5), reader.GetString(4)));
                });
                foreach (var ((table, name), index) in found)
                {
                    if (indexes.TryGetValue(table, out var ofTable))
                        ofTable.Add(new ActualIndex(name, index.Columns.OrderBy(c => c.Position).Select(c => c.Name).ToArray(), index.IsUnique, index.Condition));
                }
            }
            // In tenant mode CheckOnly compares the foreign keys by shape too (card P1.F10.3a).
            if (keys is not null)
            {
                var found = new Dictionary<int, CatalogForeignKey>();
                await ReadCore(connection, transaction, dialect.DescribeForeignKeys("@tables"), names, async, cancellationToken, reader =>
                {
                    var id = reader.GetInt32(0);
                    if (!found.TryGetValue(id, out var key))
                        found[id] = key = new CatalogForeignKey(reader.GetString(1), reader.GetString(2));
                    key.Columns.Add((reader.GetInt32(5), reader.GetString(3), reader.GetString(4)));
                });
                foreach (var key in found.Values)
                {
                    if (!keys.TryGetValue(key.Table, out var ofTable))
                        continue;
                    var ordered = key.Columns.OrderBy(c => c.Position).ToArray();
                    ofTable.Add(new ActualForeignKey(ordered.Select(c => c.Name).ToArray(), key.ReferencedTable, ordered.Select(c => c.Referenced).ToArray()));
                }
            }
        }

        // Every difference of the model is collected before anything is thrown (CHK-01); nothing is written.
        var differences = new List<SpoSchemaDifference>();
        foreach (var table in tables)
        {
            if (!existing.Contains(table.Name))
                differences.Add(new SpoSchemaDifference(SpoSchemaMismatchKind.MissingTable, table.Name));
            else
                SqlServerSchemaCheck.Collect(columns[table.Name], indexes[table.Name], table, mode, differences, dialect, keys?[table.Name], bindings, trace);
        }
        return differences;
    }

    private sealed record CatalogIndex(bool IsUnique, string? Condition)
    {
        public List<(int Position, string Name)> Columns { get; } = [];
    }

    private sealed record CatalogForeignKey(string Table, string ReferencedTable)
    {
        public List<(int Position, string Name, string Referenced)> Columns { get; } = [];
    }

    // The run-record table of update scripts (D-187): created if missing, in a transaction of its own.
    internal static void EnsureTable(SqlServerDialect dialect, SqlConnection connection, SchemaTable table)
    {
        using var transaction = connection.BeginTransaction();
        if (!TableNames(dialect, connection, transaction).Contains(table.Name))
            ExecuteCore(connection, transaction, dialect.RenderCreateTable(table), async: false, default, null).GetAwaiter().GetResult();
        transaction.Commit();
    }

    // ---- synchronous building blocks of the Migrate runner (MG-07) ----

    /// <summary>The length of the history table's text key column, for the parameters that match it.</summary>
    internal const int HistoryKeyLength = SqlServerIndexSizes.HistoryKeyLength;

    internal static HashSet<string> TableNames(SqlServerDialect dialect, SqlConnection connection, SqlTransaction? transaction,
        SpoTraceScope? trace = null) =>
        TableNamesCore(connection, transaction, dialect, async: false, default, trace).GetAwaiter().GetResult();

    /// <summary>Creates every table of the model and the history table, and writes the install rows, in the caller's transaction.</summary>
    internal static void CreateStampedIn(SqlServerDialect dialect, SqlConnection connection, SqlTransaction transaction, SchemaModel model, SchemaHistory history)
    {
        var created = new HashSet<string>(StringComparer.Ordinal);
        var deferred = new List<string>();
        foreach (var table in model.Tables)
        {
            ExecuteCore(connection, transaction, dialect.RenderCreateTable(table, created, deferred), async: false, default, null).GetAwaiter().GetResult();
            foreach (var guard in SqlServerAuditGuard.CreateStatements(dialect, table))
                ExecuteCore(connection, transaction, guard, async: false, default, null).GetAwaiter().GetResult();
            created.Add(table.Name);
        }
        foreach (var statement in deferred)
            ExecuteCore(connection, transaction, statement, async: false, default, null).GetAwaiter().GetResult();
        foreach (var view in model.Views)
            ExecuteCore(connection, transaction, dialect.CreateView(view.Name, view.Select), async: false, default, null).GetAwaiter().GetResult();
        CreateHistoryTable(dialect, connection, transaction, history);
        foreach (var record in history.InstallRecords())
            InsertHistoryRow(dialect, connection, transaction, history, record);
    }

    /// <summary>Creates the model's tables and the stamped history in an empty schema, in a transaction of its own.</summary>
    internal static void CreateStamped(SqlConnection connection, SchemaModel model, SqlServerDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(model);
        var history = model.History ?? throw new InvalidOperationException("The model has no migration history to stamp.");
        using var transaction = connection.BeginTransaction();
        if (TableNames(dialect, connection, transaction).Count > 0)
            throw new InvalidOperationException("Only an empty database can be created and stamped.");
        CreateStampedIn(dialect, connection, transaction, model, history);
        transaction.Commit();
    }

    internal static void CreateHistoryTable(SqlServerDialect dialect, SqlConnection connection, SqlTransaction transaction, SchemaHistory history) =>
        ExecuteCore(connection, transaction, dialect.RenderHistoryTable(history.Table), async: false, default, null).GetAwaiter().GetResult();

    internal static void Verify(SqlServerDialect dialect, SqlConnection connection, SqlTransaction transaction, SchemaModel model, ExistingColumnMap? bindings = null,
        bool checkAuditGuards = false)
    {
        var differences = TableDifferences(dialect, connection, transaction, model.Tables, bindings);
        CollectViewsCore(connection, transaction, model.ViewsToCheck, dialect, differences, async: false, default).GetAwaiter().GetResult();
        if (checkAuditGuards)
        {
            var present = model.Tables.Where(table => !differences.Any(d => d.Kind == SpoSchemaMismatchKind.MissingTable && d.Table == table.Name)).ToArray();
            var invalid = SqlServerAuditGuard.FindInvalidAsync(connection, transaction, dialect, present, async: false, default).GetAwaiter().GetResult();
            differences.AddRange(AuditGuardDifferences(invalid));
        }
        if (differences.Count > 0)
            throw new SpoSchemaMismatchException(differences);
    }

    // Card P1.F19.5b: checks every model view for presence, column names and order, and column type in sys.views / sys.columns.
    internal static async Task CheckExistingViewsCore(SqlConnection connection, SqlTransaction? transaction, SchemaModel model,
        SqlServerDialect dialect, bool async, CancellationToken ct)
    {
        if (model.ExistingViews.Count == 0)
            return;
        var differences = new List<SpoSchemaDifference>();
        await CollectViewsCore(connection, transaction, model.ExistingViews, dialect, differences, async, ct);
        if (differences.Count > 0)
            throw new SpoSchemaMismatchException(differences);
    }

    private static async Task CollectViewsCore(SqlConnection connection, SqlTransaction? transaction, IReadOnlyList<SchemaView> views,
        SqlServerDialect dialect, List<SpoSchemaDifference> differences, bool async, CancellationToken ct)
    {
        foreach (var group in views.GroupBy(static view => view.Table.Schema))
            await CollectViewSchemaCore(connection, transaction, group, group.Key, dialect, differences, async, ct);
    }

    private static async Task CollectViewSchemaCore(SqlConnection connection, SqlTransaction? transaction, IEnumerable<SchemaView> views,
        string? schema, SqlServerDialect dialect, List<SpoSchemaDifference> differences, bool async, CancellationToken ct)
    {
        var catalogSchema = schema is null ? dialect.SchemaLiteral : "@schema";
        var existing = new HashSet<string>(StringComparer.Ordinal);
        await using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = transaction;
            cmd.CommandText = $"SELECT name FROM sys.views WHERE schema_id = SCHEMA_ID({catalogSchema})";
            if (schema is not null)
                cmd.Parameters.Add(new SqlParameter("@schema", System.Data.SqlDbType.NVarChar, 128) { Value = schema });
            await using var reader = async ? await cmd.ExecuteReaderAsync(ct) : cmd.ExecuteReader();
            while (async ? await reader.ReadAsync(ct) : reader.Read())
                existing.Add(reader.GetString(0));
        }
        var present = views.Select(static view => QualifiedName.Bare(view.Name)).Where(existing.Contains).ToArray();
        var colsByView = new Dictionary<string, List<(string Name, string Type)>>(StringComparer.Ordinal);
        if (present.Length > 0)
        {
            await using var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = dialect.DescribeViews("@views", schema is null ? null : "@schema");
            cmd.Parameters.Add(SqlServerCatalogNames.Bind("@views", JsonSerializer.Serialize(present)));
            if (schema is not null)
                cmd.Parameters.Add(new SqlParameter("@schema", System.Data.SqlDbType.NVarChar, 128) { Value = schema });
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
            view.CollectColumnDifferences(actual, StringComparer.Ordinal,
                (act, exp) => SqlServerViewTypes.Matches(act, dialect.ColumnType(exp)), differences);
        }
    }

    internal static void CheckTables(SqlServerDialect dialect, SqlConnection connection, SqlTransaction transaction, IReadOnlyList<SchemaTable> tables, ExistingColumnMap? bindings = null)
    {
        var differences = TableDifferences(dialect, connection, transaction, tables, bindings);
        if (differences.Count > 0)
            throw new SpoSchemaMismatchException(differences);
    }

    internal static List<SpoSchemaDifference> TableDifferences(SqlServerDialect dialect, SqlConnection connection, SqlTransaction? transaction, IReadOnlyList<SchemaTable> tables,
        ExistingColumnMap? bindings = null) =>
        // In tenant or company mode the composite foreign keys keep a reference inside its tenant or company, so the check after a migration compares them too.
        RetryCatalogReadAsync(async: false, canRetry: transaction is null,
            _ => DifferencesCore(connection, transaction, tables, TableNames(dialect, connection, transaction), SpoSchemaMode.CheckOnly, dialect, async: false, default,
                SchemaForeignKeyCheck.Applies(tables), bindings), default).GetAwaiter().GetResult();

    internal static async Task RepairAuditGuardsCore(SqlConnection connection, SqlTransaction transaction, SqlServerDialect dialect,
        IReadOnlyList<SchemaTable> tables, bool async, CancellationToken cancellationToken, SpoTraceScope? trace = null)
    {
        var invalid = await SqlServerAuditGuard.FindInvalidAsync(connection, transaction, dialect, tables, async, cancellationToken);
        if (invalid.Count == 0)
            return;
        foreach (var table in invalid)
        {
            try
            {
                foreach (var statement in SqlServerAuditGuard.RepairStatements(dialect, table))
                    await ExecuteCore(connection, transaction, statement, async, cancellationToken, trace);
            }
            catch (SqlException failure) when (SqlServerAuditGuard.MapRepairPermissionError(table.Name, failure) is { } mismatch)
            {
                throw mismatch;
            }
        }
        var remaining = await SqlServerAuditGuard.FindInvalidAsync(connection, transaction, dialect, tables, async, cancellationToken);
        if (remaining.Count != 0)
            throw new SpoSchemaMismatchException(AuditGuardDifferences(remaining));
    }

    private static SpoSchemaDifference[] AuditGuardDifferences(IEnumerable<SchemaTable> invalid) =>
        [.. invalid.Select(static table => new SpoSchemaDifference(SpoSchemaMismatchKind.AuditGuardMissing, table.Name))];

    /// <summary>The history rows as the check needs them: stream, version, model hash, kind and checksum (MG-03).</summary>
    internal static List<SpoHistoryRow> ReadHistoryRows(SqlServerDialect dialect, SqlConnection connection, SqlTransaction? transaction, string table)
    {
        var rows = new List<SpoHistoryRow>();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            $"SELECT {dialect.QuoteIdentifier("stream")}, {dialect.QuoteIdentifier("version")}, {dialect.QuoteIdentifier("model_hash")}, " +
            $"{dialect.QuoteIdentifier("kind")}, {dialect.QuoteIdentifier("checksum")} FROM {dialect.QuoteTable(table)}";
        using var reader = command.ExecuteReader();
        while (reader.Read())
            rows.Add(new SpoHistoryRow(reader.GetString(0), reader.GetInt64(1), reader.GetString(2)) { Kind = reader.GetString(3), Checksum = reader.GetString(4) });
        return rows;
    }

    /// <summary>One history row, every column, with values as typed parameters (the column names come from the history table's definition).</summary>
    internal static void InsertHistoryRow(SqlServerDialect dialect, SqlConnection connection, SqlTransaction transaction, SchemaHistory history, SchemaHistoryRecord record)
    {
        object[] values =
        [
            record.Stream, record.Version, record.Name, record.Kind, (object?)record.AdoptedFrom ?? DBNull.Value, record.Checksum,
            record.ModelHash, record.Additive, record.State, record.AppliedAt, record.FrameworkVersion, record.DurationMs,
        ];
        var columns = history.Table.Columns;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"INSERT INTO {dialect.QuoteTable(history.TableName)} ({string.Join(", ", columns.Select(c => dialect.QuoteIdentifier(c.Name)))}) " +
            $"VALUES ({string.Join(", ", Enumerable.Range(0, values.Length).Select(dialect.ParameterMarker))})";
        for (var i = 0; i < values.Length; i++)
        {
            var length = SqlServerIndexSizes.IsIndexed(history.Table, columns[i].Name) ? HistoryKeyLength : 0;
            var parameter = Data.SqlServerParameters.Create(dialect.ParameterMarker(i), columns[i], length);
            parameter.Value = values[i];
            command.Parameters.Add(parameter);
        }
        command.ExecuteNonQuery();
    }

    /// <summary>The names of the tables in the provider's schema.</summary>
    internal static async Task<HashSet<string>> TableNamesCore(SqlConnection connection, SqlTransaction? transaction, SqlServerDialect dialect, bool async,
        CancellationToken cancellationToken, SpoTraceScope? trace = null)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        await ReadCore(connection, transaction, dialect.ListTables(), null, async, cancellationToken, reader => names.Add(reader.GetString(0)), trace);
        return names;
    }

    private static async Task ReadCore(SqlConnection connection, SqlTransaction? transaction, string sql, string? tables, bool async,
        CancellationToken cancellationToken, Action<SqlDataReader> onRow, SpoTraceScope? trace = null)
    {
        var command = connection.CreateCommand();
        SpoTraceCommand? traced = null;
        try
        {
            command.Transaction = transaction;
            command.CommandText = sql;
            if (tables is not null)
                command.Parameters.Add(SqlServerCatalogNames.Bind("@tables", tables));
            traced = trace?.StartSchema(command);
            var reader = async ? await command.ExecuteReaderAsync(cancellationToken) : command.ExecuteReader();
            try
            {
                var count = 0;
                while (async ? await reader.ReadAsync(cancellationToken) : reader.Read())
                {
                    onRow(reader);
                    count++;
                }
                traced?.Finish(count);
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
    }

    // The statements that create the model's tables are traced (P1.F5.9).
    // Creating a schema takes seconds at most; a minute covers a slow server without waiting for ever on a stuck one.
    private const int CreationLockWaitMilliseconds = 60_000;

    // The creation lock is per database and schema. The creator keeps it until DDL commits or rolls back.
    internal static async Task LockCreationCore(SqlConnection connection, SqlTransaction transaction, SqlServerDialect dialect,
        bool shared, bool async, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "DECLARE @spo_result int, @spo_wait int = CASE WHEN @mode = 'Shared' AND @@LOCK_TIMEOUT BETWEEN 0 AND @timeout " +
            "THEN @@LOCK_TIMEOUT ELSE @timeout END; " +
            "EXEC @spo_result = sp_getapplock @Resource = @resource, @LockMode = @mode, @LockOwner = N'Transaction', @LockTimeout = @spo_wait; " +
            "SELECT @spo_result";
        command.Parameters.Add(new SqlParameter("@resource", System.Data.SqlDbType.NVarChar, 255) { Value = CreationLockResource(dialect) });
        command.Parameters.Add(new SqlParameter("@mode", System.Data.SqlDbType.VarChar, 9) { Value = shared ? "Shared" : "Exclusive" });
        command.Parameters.Add(new SqlParameter("@timeout", System.Data.SqlDbType.Int)
        {
            Value = shared ? ActivationCatalogLockWaitMilliseconds : CreationLockWaitMilliseconds,
        });
        var result = Convert.ToInt32(async ? await command.ExecuteScalarAsync(cancellationToken) : command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        if (result < 0)
            throw new SpoLockTimeoutException();
    }

    private static async Task<HashSet<string>> RecheckTableNamesCore(SqlConnection connection, SqlTransaction transaction,
        SqlServerDialect dialect, bool createIfEmpty, bool owned, bool async, CancellationToken cancellationToken)
    {
        await LockCreationCore(connection, transaction, dialect, shared: !createIfEmpty, async, cancellationToken);
        HashSet<string>? existing = null;
        try
        {
            existing = await TableNamesCore(connection, transaction, dialect, async, cancellationToken);
            return existing;
        }
        finally
        {
            // A supplied transaction may outlive the check. Keep its lock only when it will create tables.
            if (!owned && !(createIfEmpty && existing is { Count: 0 }) && transaction.Connection is not null)
                await ReleaseCreationLockCore(connection, transaction, dialect, async);
        }
    }

    private static async Task ReleaseCreationLockCore(SqlConnection connection, SqlTransaction transaction, SqlServerDialect dialect, bool async)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "EXEC sp_releaseapplock @Resource = @resource, @LockOwner = N'Transaction'";
        command.Parameters.Add(new SqlParameter("@resource", System.Data.SqlDbType.NVarChar, 255) { Value = CreationLockResource(dialect) });
        if (async)
            await command.ExecuteNonQueryAsync(CancellationToken.None);
        else
            command.ExecuteNonQuery();
    }

    internal static string CreationLockResource(SqlServerDialect dialect) => "spo_schema_create_" + Convert.ToHexStringLower(
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("Frelis.SPO.schema-create:" + dialect.SchemaName)), 0, 16);

    private static async Task ExecuteCore(SqlConnection connection, SqlTransaction transaction, string sql, bool async, CancellationToken cancellationToken,
        SpoTraceScope? trace)
    {
        var command = connection.CreateCommand();
        SpoTraceCommand? traced = null;
        try
        {
            command.Transaction = transaction;
            command.CommandText = sql;
            traced = trace?.StartSchema(command);
            var affected = async ? await command.ExecuteNonQueryAsync(cancellationToken) : command.ExecuteNonQuery();
            traced?.Finish(Math.Max(affected, 0));
        }
        catch (Exception ex) when (SpoTraceCommand.Failed(traced, ex))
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

    // D-90, card P1.F5d.1a: a file table's soft-delete column is not removed while it still marks rows.
    internal static void RefuseSoftDeletedRows(SqlServerDialect dialect, SqlConnection connection, SqlTransaction transaction,
        IEnumerable<(string Table, string Column)> removed)
    {
        foreach (var (table, column) in removed)
            RefuseSoftDeletedRows(table, column, SoftDeletedRowsCore(dialect, connection, transaction, table, column, async: false, default).GetAwaiter().GetResult());
    }

    private static void RefuseSoftDeletedRows(string table, string column, long rows)
    {
        if (rows > 0)
            throw new SpoSoftDeletedRowsException(table, column, rows);
    }

    private static async Task<long> SoftDeletedRowsCore(SqlServerDialect dialect, SqlConnection connection, SqlTransaction transaction, string table, string column,
        bool async, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT COUNT_BIG(*) FROM {dialect.QuoteTable(table)} WHERE {dialect.QuoteIdentifier(column)} = 1";
        return Convert.ToInt64(async ? await command.ExecuteScalarAsync(cancellationToken) : command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }
}
