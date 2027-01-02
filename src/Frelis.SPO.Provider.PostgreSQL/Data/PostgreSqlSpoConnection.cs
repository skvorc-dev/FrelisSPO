using System.Runtime.ExceptionServices;
using System.Text;
using Npgsql;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.PostgreSQL.Migrations;
using Frelis.SPO.Provider.PostgreSQL.Resources;
using Frelis.SPO.Provider.PostgreSQL.Schema;
using Frelis.SPO.Provider.PostgreSQL.Sql;

namespace Frelis.SPO.Provider.PostgreSQL.Data;

/// <summary>Row access on one PostgreSQL connection taken from the application's data source.</summary>
/// <remarks>
/// SQL text comes from <see cref="SqlRenderer"/> through <see cref="PostgreSqlDialect"/>, from identifiers the dialect validates; every value and the key are parameters.
/// </remarks>
internal sealed partial class PostgreSqlSpoConnection : ISpoConnection, Frelis.SPO.Core.Data.IRawReadConnection, Frelis.SPO.Core.Data.IBulkConnection, Frelis.SPO.Core.Data.IRawWriteConnection, ISqlDialectProvider, IMigrationRepairConnection, IMigrationStateConnection, IMigrationReplayConnection, Frelis.SPO.Core.Migrations.IUpdateTableConnection,
    ISpoSchemaToken, ISpoTracedConnection, IReferrerProbeConnection, IApplicationTransactionConnection, IRowLockConnection, IExistingColumnConnection, Frelis.SPO.Core.Data.IClosableConnection
{
    private readonly PostgreSqlProvider? provider;
    private readonly Exception? missingDatabaseError;
    private NpgsqlConnection? connection;

    internal PostgreSqlSpoConnection(NpgsqlConnection connection)
        : this(null, connection, null)
    {
    }

    internal PostgreSqlSpoConnection(PostgreSqlProvider? provider, NpgsqlConnection? connection, Exception? missingDatabaseError = null)
    {
        this.provider = provider;
        this.connection = connection;
        this.missingDatabaseError = missingDatabaseError;
    }

    private NpgsqlConnection Connection => connection ?? throw ThrowMissingDatabase();

    private Exception ThrowMissingDatabase()
    {
        if (missingDatabaseError is not null)
            ExceptionDispatchInfo.Capture(missingDatabaseError).Throw();
        return new InvalidOperationException("No PostgreSQL connection is open.");
    }

    /// <summary>The driver closes the connection when a statement finds that the server ended it.</summary>
    public bool IsClosed => connection is { State: System.Data.ConnectionState.Closed or System.Data.ConnectionState.Broken };

    /// <summary>The trace of this connection, set by the model (P1.F5.9); null without one, and then a statement pays one null check.</summary>
    public SpoTraceScope? Trace { get; set; }

    public MigrationDatabaseState ReadMigrationState(SchemaModel model) => PostgreSqlMigrationRunner.ReadState(Connection, model);

    public void RepairChecksum(SchemaModel model, string stream, long version) => PostgreSqlMigrationRunner.RepairChecksum(Connection, model, stream, version);

    public void ReplayMigrations(SchemaModel model) => PostgreSqlMigrationRunner.Replay(Connection, model);

    internal static readonly SqlRenderer Renderer = new(PostgreSqlDialect.Instance, PostgreSqlValueConverter.ToStored);

    public ISqlDialect Dialect => PostgreSqlDialect.Instance;

    private PostgreSqlSpoTransaction? _current;

    /// <summary>False when the connection is the application's (CONN-01): disposing this wrapper then closes nothing.</summary>
    internal bool OwnsConnection { get; init; } = true;

    /// <summary>The application's open transaction, if it passed one; reads and saves join it and never commit it.</summary>
    internal NpgsqlTransaction? ApplicationTransaction { get; init; }

    internal NpgsqlTransaction? CurrentInner => _current?.Inner ?? ApplicationTransaction;

    /// <summary>True when the ObjectSpace writes inside the application's own transaction: a block is then a savepoint in it (D-59, D-86).</summary>
    public bool InApplicationTransaction => ApplicationTransaction is not null;

    private int ownSavepoints;

    /// <summary>The next savepoint of this wrapper on the application's transaction: depth 0, so it never meets a block's savepoint (D-86).</summary>
    internal SpoSavepoint NextOwnSavepoint() => new(0, ++ownSavepoints);

    internal void TransactionEnded(PostgreSqlSpoTransaction transaction)
    {
        if (ReferenceEquals(_current, transaction))
        {
            _current = null;
            transactionLockWait = null;
        }
    }

    /// <summary>The driver connection, for tests that ask the server about the session.</summary>
    internal NpgsqlConnection Raw => Connection;

    // The lock_timeout this wrapper set for the running transaction, in milliseconds; null when it set none (D-86).
    private long? transactionLockWait;

    /// <summary>The connection string of the source this connection came from, without a statement: the database's identity (D-122).</summary>
    internal string? Database { get; init; }

    // No identity while the database is missing, or for a CreateOrCheck inside the application's transaction: its new tables are gone again if the application rolls back.
    public string? DatabaseIdentity(SpoSchemaMode mode) =>
        connection is null || (ApplicationTransaction is not null && mode == SpoSchemaMode.CreateOrCheck) || string.IsNullOrEmpty(Database) ? null : Database;

    /// <summary>How this connection tells the model that a checked schema is unchanged when it checks at every open (D-117); set from the provider.</summary>
    internal PostgreSqlSchemaCheck SchemaCheck { get; init; } = PostgreSqlSchemaCheck.Fingerprint;

    // Read only when the model checks at every open. PostgreSQL has no built-in schema change counter: one catalog fingerprint of the model's tables stands for the check (see
    // PostgreSqlSchemaFingerprint), optionally behind the administrator's counter (PostgreSqlSchemaChangeCounter).
    public string? ReadSchemaToken(SchemaModel model, SpoSchemaMode mode)
    {
        if (connection is null)
            return null;
        return SchemaCheck switch
        {
            PostgreSqlSchemaCheck.Counter => PostgreSqlSchemaChangeCounter.Read(connection, CurrentInner, model, mode, out _),
            PostgreSqlSchemaCheck.Fingerprint => PostgreSqlSchemaFingerprint.Read(connection, CurrentInner, model, mode),
            _ => null,
        };
    }

    public Frelis.SPO.Core.Schema.ExistingColumnMap? ExistingColumns { get; set; }
    public object? RowBindingIdentity => ExistingColumns is { IsEmpty: false } ? ExistingColumns : null;

    private Frelis.SPO.Core.Sql.SqlRenderer? existingRenderer;

    private Frelis.SPO.Core.Sql.SqlRenderer ActiveRenderer => ExistingColumns is { IsEmpty: false } columns
        ? existingRenderer ??= Renderer.WithExistingColumns(columns)
        : Renderer;

    private SchemaColumn BoundColumn(SchemaTable table, SchemaColumn column, int ordinal = -1) =>
        ExistingColumns?.Bind(table, column, ordinal) ?? column;


    private Frelis.SPO.Core.Schema.ExistingColumnMap? BeginColumnCheck(SpoSchemaMode mode)
    {
        existingRenderer = null;
        return ExistingColumns = mode is SpoSchemaMode.CheckOnly or SpoSchemaMode.Migrate or SpoSchemaMode.RequireCurrent
            ? new Frelis.SPO.Core.Schema.ExistingColumnMap() : null;
    }

    public void EnsureSchema(SchemaModel model, SpoSchemaMode mode)
    {
        ArgumentNullException.ThrowIfNull(model);
        // The model rules first: an index PostgreSQL cannot use creates nothing (SPO1121).
        Frelis.SPO.Core.Schema.SchemaIndexCheck.RequireIndexable(model, PostgreSqlDialect.Instance, "PostgreSQL");
        EnsureDatabaseCore(mode, async: false, default).GetAwaiter().GetResult();
        PostgreSqlSchemaInitializer.EnsureSchema(Connection, model, mode, ApplicationTransaction, Trace, BeginColumnCheck(mode));
    }

    public async Task EnsureSchemaAsync(SchemaModel model, SpoSchemaMode mode, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(model);
        Frelis.SPO.Core.Schema.SchemaIndexCheck.RequireIndexable(model, PostgreSqlDialect.Instance, "PostgreSQL");
        await EnsureDatabaseCore(mode, async: true, cancellationToken).ConfigureAwait(false);
        await PostgreSqlSchemaInitializer.EnsureSchemaAsync(Connection, model, mode, cancellationToken, ApplicationTransaction, Trace, BeginColumnCheck(mode)).ConfigureAwait(false);
    }

    private async Task EnsureDatabaseCore(SpoSchemaMode mode, bool async, CancellationToken cancellationToken)
    {
        if (connection is not null)
            return;
        if (mode is not (SpoSchemaMode.CreateOrCheck or SpoSchemaMode.Migrate))
            throw ThrowMissingDatabase();
        if (provider is null || !provider.OwnsConnectionString)
            throw new SpoModelException(SpoModelException.ApplicationDatabaseNotCreated, PostgreSqlMessages.ApplicationDatabaseNotCreated(), missingDatabaseError!);
        connection = await provider.CreateDatabaseAndOpenCore(async, cancellationToken).ConfigureAwait(false);
    }

    public ISpoTransaction BeginTransaction() => BeginTransactionCore(async: false, null, default).GetAwaiter().GetResult();

    public Task<ISpoTransaction> BeginTransactionAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return BeginTransactionCore(async: true, null, cancellationToken);
    }

    public ISpoTransaction BeginTransaction(SpoTransactionStart start) => BeginTransactionCore(async: false, start, default).GetAwaiter().GetResult();

    public Task<ISpoTransaction> BeginTransactionAsync(SpoTransactionStart start, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return BeginTransactionCore(async: true, start, cancellationToken);
    }

    private async Task<ISpoTransaction> BeginTransactionCore(bool async, SpoTransactionStart? start, CancellationToken cancellationToken)
    {
        var open = Connection;
        var isolation = start?.Isolation;
        LastSaveCommandCount = 0;
        PostgreSqlSpoTransaction transaction;
        if (ApplicationTransaction is { } application)
        {
            // The application's transaction is running already and cannot be given a level (D-59).
            if (isolation is not null)
                throw new SpoCapabilityMissingException(SpoCapability.TransactionIsolation, "PostgreSQL");
            transaction = await PostgreSqlSpoTransaction.BeginSavepointAsync(application, this, async, cancellationToken);
        }
        else if (isolation is { } level)
        {
            // BEGIN with the level: it holds for this transaction only.
            var mapped = level switch
            {
                SpoIsolationLevel.ReadCommitted => System.Data.IsolationLevel.ReadCommitted,
                SpoIsolationLevel.RepeatableRead => System.Data.IsolationLevel.RepeatableRead,
                SpoIsolationLevel.Serializable => System.Data.IsolationLevel.Serializable,
                _ => throw new ArgumentOutOfRangeException(nameof(isolation)),
            };
            transaction = new PostgreSqlSpoTransaction(async ? await open.BeginTransactionAsync(mapped, cancellationToken) : open.BeginTransaction(mapped), this) { Isolation = level };
        }
        else
        {
            // No level: the database's default, read committed unless the server is configured otherwise (D-61).
            transaction = new PostgreSqlSpoTransaction(async ? await open.BeginTransactionAsync(cancellationToken) : open.BeginTransaction(), this);
        }
        _current = transaction;
        if (start is { Block: true } block)
        {
            try
            {
                await BoundLockWait(transaction, block.LockWait, async, cancellationToken);
            }
            catch
            {
                if (async) await transaction.DisposeAsync();
                else transaction.Dispose();
                throw;
            }
        }
        return transaction;
    }

    // D-86: every statement of a transaction block waits at most the block's lock wait for a lock. SET LOCAL holds to the end of the
    // transaction. On the application's own transaction the value it had is read first, and put back when the block's savepoint is
    // released (a rollback to the savepoint undoes the SET by itself). lock_timeout 0 would mean "wait for ever", so a block that
    // asks for no wait gets the shortest one, a millisecond.
    private async Task BoundLockWait(PostgreSqlSpoTransaction transaction, TimeSpan lockWait, bool async, CancellationToken cancellationToken)
    {
        var milliseconds = Math.Clamp((long)Math.Ceiling(lockWait.TotalMilliseconds), 1L, int.MaxValue);
        if (ApplicationTransaction is not null)
        {
            var read = Connection.CreateCommand();
            try
            {
                read.Transaction = transaction.Inner;
                read.CommandText = "SELECT current_setting('lock_timeout')";
                transaction.LockTimeoutToRestore = (async ? await read.ExecuteScalarAsync(cancellationToken) : read.ExecuteScalar()) as string;
            }
            finally
            {
                if (async) await read.DisposeAsync();
                else read.Dispose();
            }
        }
        // Safe: the PostgreSQL dialect has the statement.
        await Execute(Dialect.LockWaitStatement(milliseconds)!, async, cancellationToken);
        transactionLockWait = milliseconds;
    }

    // A statement without parameters and without a result, in the running transaction: savepoints and the lock wait.
    private async Task Execute(string sql, bool async, CancellationToken cancellationToken)
    {
        var command = Connection.CreateCommand();
        try
        {
            command.Transaction = CurrentInner;
            command.CommandText = sql;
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

    public IReadOnlyList<object?>? ReadRowLocked(SchemaTable table, SpoKeyValue key, SpoLockMode mode, SpoLockWait wait) =>
        ReadRowLockedCore(table, key, mode, wait, async: false, default).GetAwaiter().GetResult();

    public Task<IReadOnlyList<object?>?> ReadRowLockedAsync(SchemaTable table, SpoKeyValue key, SpoLockMode mode, SpoLockWait wait, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ReadRowLockedCore(table, key, mode, wait, async: true, cancellationToken);
    }

    // D-86: the keyed read with FOR NO KEY UPDATE or FOR SHARE. A lock that cannot be had fails the statement, and a failed
    // statement aborts a PostgreSQL transaction; behind a savepoint only this read is undone and the transaction stays usable, so a
    // block that catches the error cannot go on to "commit" an aborted transaction. A wait of its own is set for this statement and
    // put back behind it; no wait at all is the NOWAIT clause, never lock_timeout = 0.
    private async Task<IReadOnlyList<object?>?> ReadRowLockedCore(SchemaTable table, SpoKeyValue key, SpoLockMode mode, SpoLockWait wait, bool async, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(table);
        var statement = ActiveRenderer.ReadRow(table, StoredKey(table, key), mode, wait.IsNoWait);
        if (mode == SpoLockMode.None)
            return await ReadRowCore(table, statement, async, cancellationToken);

        var savepoint = NextOwnSavepoint();
        long? own = wait.IsNoWait || wait.Milliseconds == transactionLockWait ? null : wait.Milliseconds;
        // Safe below: the PostgreSQL dialect has a lock-wait statement and a release statement.
        await Execute(own is { } bound ? Dialect.CreateSavepoint(savepoint) + "; " + Dialect.LockWaitStatement(bound)! : Dialect.CreateSavepoint(savepoint), async, cancellationToken);
        IReadOnlyList<object?>? row;
        try
        {
            row = await ReadRowCore(table, statement, async, cancellationToken);
        }
        catch
        {
            try
            {
                await Execute(Dialect.RollbackToSavepoint(savepoint) + "; " + Dialect.ReleaseSavepoint(savepoint)!, async, CancellationToken.None);
            }
#pragma warning disable CA1031 // the lock error is the one the caller must get; if the rollback fails too, the next statement says so
            catch (Exception)
#pragma warning restore CA1031
            {
            }
            throw;
        }

        // The wait of the block again; a transaction without one goes back to the session's own value.
        var back = own is null ? null : transactionLockWait is { } blockWait ? Dialect.LockWaitStatement(blockWait)! : "SET LOCAL lock_timeout TO DEFAULT";
        await Execute(back is null ? Dialect.ReleaseSavepoint(savepoint)! : back + "; " + Dialect.ReleaseSavepoint(savepoint)!, async, cancellationToken);
        return row;
    }

    public IReadOnlyList<object?>? ReadRow(SchemaTable table, SpoKeyValue key) =>
        ReadRowCore(table, key, async: false, default).GetAwaiter().GetResult();

    public Task<IReadOnlyList<object?>?> ReadRowAsync(SchemaTable table, SpoKeyValue key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ReadRowCore(table, key, async: true, cancellationToken);
    }

    private Task<IReadOnlyList<object?>?> ReadRowCore(SchemaTable table, SpoKeyValue key, bool async, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(table);
        return ReadRowCore(table, ActiveRenderer.ReadRow(table, StoredKey(table, key)), async, cancellationToken);
    }

    private async Task<IReadOnlyList<object?>?> ReadRowCore(SchemaTable table, SqlStatement statement, bool async, CancellationToken cancellationToken)
    {
        using var command = Command(CurrentInner, statement);
        var traced = Trace?.Start(command);
        try
        {
            var reader = async ? await command.ExecuteReaderAsync(cancellationToken) : command.ExecuteReader();
            try
            {
                var hasRow = async ? await reader.ReadAsync(cancellationToken) : reader.Read();
                if (!hasRow)
                {
                    traced?.Finish(0);
                    return null;
                }
                traced?.FirstRow();
                var row = new object?[table.Columns.Count];
                for (var i = 0; i < row.Length; i++)
                    row[i] = PostgreSqlValueConverter.FromStored(BoundColumn(table, table.Columns[i], i), table.Name, reader, i);
                traced?.Finish(1);
                return row;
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
            throw; // never reached: the filter only reports and lets the exception pass
        }
        catch (PostgresException ex) when (PostgreSqlDialect.QueryError(ex, command.CommandText, table.Name) is { } error)
        {
            throw error;
        }
    }

    public IReadOnlyList<IReadOnlyList<object?>> Query(SpoQuery query) =>
        QueryCore(query, async: false, default).GetAwaiter().GetResult();

    public Task<IReadOnlyList<IReadOnlyList<object?>>> QueryAsync(SpoQuery query, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return QueryCore(query, async: true, cancellationToken);
    }

    // Card P1.F18.6a: one open reader, rows converted one at a time. The connection is busy until the sequence is disposed.
    public IEnumerable<IReadOnlyList<object?>> Stream(SpoQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var command = Command(CurrentInner, ActiveRenderer.Select(query));
        var columns = ActiveRenderer.BoundSelectedColumns(query);
        var traced = Trace?.Start(command);
        NpgsqlDataReader reader;
        try
        {
            reader = command.ExecuteReader();
        }
        catch (Exception ex) when (SpoTraceCommand.Failed(traced, ex))
        {
            command.Dispose();
            throw; // never reached: the filter only reports and lets the exception pass
        }
        catch (PostgresException ex) when (PostgreSqlDialect.QueryError(ex, command.CommandText, query.Table.Name) is { } error)
        {
            command.Dispose();
            throw error;
        }
        return Rows(command, reader, columns, query.Table.Name, traced);
    }

    private static IEnumerable<IReadOnlyList<object?>> Rows(NpgsqlCommand command, NpgsqlDataReader reader, IReadOnlyList<SchemaColumn> columns, string table, SpoTraceCommand? traced)
    {
        var count = 0;
        try
        {
            while (true)
            {
                object?[] row;
                try
                {
                    if (!reader.Read())
                        yield break;
                    if (count++ == 0)
                        traced?.FirstRow();
                    row = ReadStreamedRow(reader, columns, table);
                }
                catch (Exception ex) when (SpoTraceCommand.Failed(traced, ex))
                {
                    throw; // never reached: the filter only reports and lets the exception pass
                }
                catch (PostgresException ex) when (PostgreSqlDialect.QueryError(ex, command.CommandText, table) is { } error)
                {
                    throw error;
                }
                yield return row;
            }
        }
        finally
        {
            reader.Dispose();
            command.Dispose();
            traced?.Finish(count);
        }
    }

    public async IAsyncEnumerable<IReadOnlyList<object?>> StreamAsync(SpoQuery query, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(query);
        var command = Command(CurrentInner, ActiveRenderer.Select(query));
        var columns = ActiveRenderer.BoundSelectedColumns(query);
        var traced = Trace?.Start(command);
        var count = 0;
        NpgsqlDataReader? reader = null;
        try
        {
            try
            {
                reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (SpoTraceCommand.Failed(traced, ex))
            {
                throw; // never reached: the filter only reports and lets the exception pass
            }
            catch (PostgresException ex) when (PostgreSqlDialect.QueryError(ex, command.CommandText, query.Table.Name) is { } error)
            {
                throw error;
            }
            while (true)
            {
                object?[] row;
                try
                {
                    if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                        yield break;
                    if (count++ == 0)
                        traced?.FirstRow();
                    row = ReadStreamedRow(reader, columns, query.Table.Name);
                }
                catch (Exception ex) when (SpoTraceCommand.Failed(traced, ex))
                {
                    throw; // never reached: the filter only reports and lets the exception pass
                }
                catch (PostgresException ex) when (PostgreSqlDialect.QueryError(ex, command.CommandText, query.Table.Name) is { } error)
                {
                    throw error;
                }
                yield return row;
            }
        }
        finally
        {
            if (reader is not null)
            {
                await reader.DisposeAsync().ConfigureAwait(false);
                traced?.Finish(count);
            }
            await command.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static object?[] ReadStreamedRow(NpgsqlDataReader reader, IReadOnlyList<SchemaColumn> columns, string table)
    {
        var row = new object?[columns.Count];
        for (var i = 0; i < row.Length; i++)
            row[i] = PostgreSqlValueConverter.FromStored(columns[i], table, reader, i);
        return row;
    }

    private async Task<IReadOnlyList<IReadOnlyList<object?>>> QueryCore(SpoQuery query, bool async, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        using var command = Command(CurrentInner, ActiveRenderer.Select(query));
        var columns = ActiveRenderer.BoundSelectedColumns(query);
        var traced = Trace?.Start(command);
        NpgsqlDataReader reader;
        try
        {
            reader = async ? await command.ExecuteReaderAsync(cancellationToken) : command.ExecuteReader();
        }
        catch (Exception ex) when (SpoTraceCommand.Failed(traced, ex))
        {
            throw; // never reached: the filter only reports and lets the exception pass
        }
        catch (PostgresException ex) when (PostgreSqlDialect.QueryError(ex, command.CommandText, query.Table.Name) is { } error)
        {
            throw error;
        }
        try
        {
            var rows = new List<IReadOnlyList<object?>>();
            while (async ? await reader.ReadAsync(cancellationToken) : reader.Read())
            {
                if (rows.Count == 0)
                    traced?.FirstRow();
                var row = new object?[columns.Count];
                for (var i = 0; i < row.Length; i++)
                    row[i] = PostgreSqlValueConverter.FromStored(columns[i], query.Table.Name, reader, i);
                rows.Add(row);
            }
            traced?.Finish(rows.Count);
            return rows;
        }
        catch (Exception ex) when (SpoTraceCommand.Failed(traced, ex))
        {
            throw; // never reached: the filter only reports and lets the exception pass
        }
        catch (PostgresException ex) when (PostgreSqlDialect.QueryError(ex, command.CommandText, query.Table.Name) is { } error)
        {
            throw error;
        }
        finally
        {
            if (async)
                await reader.DisposeAsync();
            else
                reader.Dispose();
        }
    }

    public bool EnforcesReadOnly => true;

    private async Task Run(NpgsqlTransaction? transaction, string text, bool async, CancellationToken cancellationToken)
    {
        using var command = Connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = text;
        if (async)
            await command.ExecuteNonQueryAsync(cancellationToken);
        else
            command.ExecuteNonQuery();
    }

    // The database makes the read refuse every write, whatever the statement hides (a writable CTE, SELECT INTO, a function):
    // its own read-only transaction, or inside a block a subtransaction with the setting on, rolled back after the read, which also
    // restores read-write for the block (the setting cannot be switched back after the first query, a rollback to the savepoint can).
    public async Task<IReadOnlyList<object?[]>> QueryRawAsync(bool async, IReadOnlyList<Frelis.SPO.Core.Sql.RawPart> parts,
        Func<IReadOnlyList<string>, IReadOnlyList<SchemaColumn>> columns, int? maxRows, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var inner = CurrentInner;
        if (inner is null)
        {
            var own = async ? await Connection.BeginTransactionAsync(cancellationToken) : Connection.BeginTransaction();
            try
            {
                await Run(own, "SET TRANSACTION READ ONLY", async, cancellationToken);
                return await QueryRawCore(own, async, parts, columns, maxRows, cancellationToken);
            }
            finally
            {
                if (async)
                    await own.DisposeAsync();
                else
                    own.Dispose();
            }
        }

        await Run(inner, "SAVEPOINT spo_raw_read", async, cancellationToken);
        await Run(inner, "SET LOCAL transaction_read_only = on", async, cancellationToken);
        var succeeded = false;
        try
        {
            var rows = await QueryRawCore(inner, async, parts, columns, maxRows, cancellationToken);
            succeeded = true;
            return rows;
        }
        finally
        {
            try
            {
                await Run(inner, "ROLLBACK TO SAVEPOINT spo_raw_read", async, CancellationToken.None);
                await Run(inner, "RELEASE SAVEPOINT spo_raw_read", async, CancellationToken.None);
            }
            catch when (!succeeded)
            {
                // The statement's own failure is the one that matters; the block is not usable then anyway.
            }
        }
    }

    private async Task<IReadOnlyList<object?[]>> QueryRawCore(NpgsqlTransaction? inner, bool async, IReadOnlyList<Frelis.SPO.Core.Sql.RawPart> parts,
        Func<IReadOnlyList<string>, IReadOnlyList<SchemaColumn>> columns, int? maxRows, CancellationToken cancellationToken)
    {
        using var command = Command(inner, ActiveRenderer.Raw(parts));
        var traced = Trace?.Start(command);
        NpgsqlDataReader reader;
        try
        {
            reader = async ? await command.ExecuteReaderAsync(cancellationToken) : command.ExecuteReader();
        }
        catch (Exception ex) when (SpoTraceCommand.Failed(traced, ex))
        {
            throw; // never reached: the filter only reports and lets the exception pass
        }
        try
        {
            var cols = columns([.. Enumerable.Range(0, reader.FieldCount).Select(reader.GetName)]);
            var rows = new List<object?[]>();
            while ((maxRows is null || rows.Count < maxRows) && (async ? await reader.ReadAsync(cancellationToken) : reader.Read()))
            {
                if (rows.Count == 0)
                    traced?.FirstRow();
                var row = new object?[cols.Count];
                for (var i = 0; i < row.Length; i++)
                {
                    var ordinal = i;
                    row[i] = Frelis.SPO.Core.Data.RawResult.Read(cols[i], reader.GetFieldType(ordinal), () => PostgreSqlValueConverter.FromStored(cols[ordinal], "raw", reader, ordinal));
                }
                rows.Add(row);
            }
            traced?.Finish(rows.Count);
            return rows;
        }
        catch (Exception ex) when (SpoTraceCommand.Failed(traced, ex))
        {
            throw; // never reached: the filter only reports and lets the exception pass
        }
        finally
        {
            if (async)
                await reader.DisposeAsync();
            else
                reader.Dispose();
        }
    }

    public long Count(SpoQuery query) => CountCore(query, async: false, default).GetAwaiter().GetResult();

    public Task<long> CountAsync(SpoQuery query, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return CountCore(query, async: true, cancellationToken);
    }

    private async Task<long> CountCore(SpoQuery query, bool async, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        using var command = Command(CurrentInner, ActiveRenderer.Count(query));
        var result = await ExecuteValueAsync(command, async, cancellationToken, query.Table.Name);
        return Convert.ToInt64(result, System.Globalization.CultureInfo.InvariantCulture);
    }

    public object? Aggregate(SpoQuery query, SpoAggregate aggregate, string column) =>
        AggregateCore(query, aggregate, column, async: false, default).GetAwaiter().GetResult();

    public Task<object?> AggregateAsync(SpoQuery query, SpoAggregate aggregate, string column, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return AggregateCore(query, aggregate, column, async: true, cancellationToken);
    }

    private async Task<object?> AggregateCore(SpoQuery query, SpoAggregate aggregate, string column, bool async, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        using var command = Command(CurrentInner, ActiveRenderer.Aggregate(query, aggregate, column, out var schema));
        var traced = Trace?.Start(command);
        try
        {
            var reader = async ? await command.ExecuteReaderAsync(cancellationToken) : command.ExecuteReader();
            try
            {
                var hasRow = async ? await reader.ReadAsync(cancellationToken) : reader.Read();
                if (!hasRow)
                {
                    traced?.Finish(0);
                    return null;
                }
                traced?.FirstRow();
                object? result;
                if (reader.IsDBNull(0))
                    result = null;
                // A decimal average is SUM and COUNT divided as decimal, never numeric AVG (D-67).
                else if (schema.StorageType == SpoStorageType.Decimal && aggregate == SpoAggregate.Average)
                    result = DecimalStorage.Average(reader.GetDecimal(0), reader.GetInt64(1));
                // Min and Max come back in the column's own stored form, so they are read as that column; Sum and Average are numbers.
                else
                    result = aggregate is SpoAggregate.Min or SpoAggregate.Max
                        ? PostgreSqlValueConverter.FromStored(schema, query.Table.Name, reader, 0)
                        : reader.GetValue(0);
                traced?.Finish(1);
                return result;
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
            throw; // never reached: the filter only reports and lets the exception pass
        }
        catch (PostgresException ex) when (PostgreSqlDialect.QueryError(ex, command.CommandText, query.Table.Name) is { } error)
        {
            throw error;
        }
    }

    public async ValueTask<int> ProbeAsync(bool async, IReadOnlyList<(SchemaTable Table, SpoPredicate Where)> probes, CancellationToken cancellationToken)
    {
        using var command = Command(CurrentInner, ActiveRenderer.Probe(probes));
        return Convert.ToInt32(await ExecuteValueAsync(command, async, cancellationToken, probes[0].Table.Name), System.Globalization.CultureInfo.InvariantCulture);
    }

    public bool Any(SpoQuery query) => AnyCore(query, async: false, default).GetAwaiter().GetResult();

    public Task<bool> AnyAsync(SpoQuery query, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return AnyCore(query, async: true, cancellationToken);
    }

    private async Task<bool> AnyCore(SpoQuery query, bool async, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        using var command = Command(CurrentInner, ActiveRenderer.Exists(query));
        var result = await ExecuteValueAsync(command, async, cancellationToken, query.Table.Name);
        return Convert.ToInt64(result, System.Globalization.CultureInfo.InvariantCulture) != 0;
    }

    public IReadOnlyList<object?> Insert(ISpoTransaction transaction, SchemaTable table, IReadOnlyList<object?> values) =>
        InsertCore(transaction, table, values, async: false, default).GetAwaiter().GetResult();

    public Task<IReadOnlyList<object?>> InsertAsync(ISpoTransaction transaction, SchemaTable table, IReadOnlyList<object?> values, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return InsertCore(transaction, table, values, async: true, cancellationToken);
    }

    private async Task<IReadOnlyList<object?>> InsertCore(ISpoTransaction transaction, SchemaTable table, IReadOnlyList<object?> values, bool async, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count != table.Columns.Count)
            throw new ArgumentException(PostgreSqlMessages.ValueCountMismatch(table.Name, table.Columns.Count, values.Count), nameof(values));

        // Convert everything first so a rejected value writes nothing.
        var stored = new object[values.Count];
        for (var i = 0; i < stored.Length; i++)
            stored[i] = PostgreSqlValueConverter.ToStored(BoundColumn(table, table.Columns[i], i), values[i], table.Name);

        using var command = Command(((PostgreSqlSpoTransaction)transaction).Inner, ActiveRenderer.Insert(table, stored));
        var traced = Trace?.Start(command);
        try
        {
            if (table.Columns.Any(static c => c.IsGenerated))
            {
                // D-135, card P1.F20.2a: RETURNING gives the generated columns of the one new row, in schema column order.
                var reader = async ? await command.ExecuteReaderAsync(cancellationToken) : command.ExecuteReader();
                await using (reader)
                {
                    if (!(async ? await reader.ReadAsync(cancellationToken) : reader.Read()))
                        throw new InvalidOperationException($"The insert into '{table.Name}' returned no row.");
                    traced?.FirstRow();
                    var generated = table.Columns.Where(static c => c.IsGenerated).Select((column, i) => PostgreSqlValueConverter.FromStored(BoundColumn(table, column), table.Name, reader, i)).ToArray();
                    traced?.Finish(1);
                    return generated;
                }
            }
            var affected = async ? await command.ExecuteNonQueryAsync(cancellationToken) : command.ExecuteNonQuery();
            traced?.Finish(affected);
        }
        catch (Exception ex) when (SpoTraceCommand.Failed(traced, ex))
        {
            throw; // never reached: the filter only reports and lets the exception pass
        }
        catch (PostgresException ex) when (PostgreSqlDialect.MapKeyTooLong(ex, table) is { } tooLong)
        {
            throw tooLong;
        }
        catch (PostgresException ex) when (PostgreSqlDialect.ValueError(ex, table.Name) is { } valueError)
        {
            throw valueError;
        }
        return [];
    }

    public int Update(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, IReadOnlyList<SpoColumnValue> changes, string? versionColumn, long? expectedVersion) =>
        UpdateCore(transaction, table, key, changes, versionColumn, expectedVersion, async: false, default).GetAwaiter().GetResult();

    public Task<int> UpdateAsync(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, IReadOnlyList<SpoColumnValue> changes, string? versionColumn, long? expectedVersion, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return UpdateCore(transaction, table, key, changes, versionColumn, expectedVersion, async: true, cancellationToken);
    }

    private async Task<int> UpdateCore(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, IReadOnlyList<SpoColumnValue> changes, string? versionColumn, long? expectedVersion, bool async, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(changes);
        var storedKey = StoredKey(table, key);
        var version = StoredVersion(table, versionColumn, expectedVersion);
        if (changes.Count == 0)
            return 0;

        var assignments = new (SchemaColumn Column, object Value)[changes.Count];
        for (var i = 0; i < changes.Count; i++)
        {
            var column = FindColumn(table, changes[i].Column)
                ?? throw new ArgumentException(PostgreSqlMessages.UnknownColumn(table.Name, changes[i].Column), nameof(changes));
            assignments[i] = (column, PostgreSqlValueConverter.ToStored(BoundColumn(table, column), changes[i].Value, table.Name));
        }

        // Without a version column the row is matched by key alone (an entity without versioning, D-77, D-110).
        using var command = Command(((PostgreSqlSpoTransaction)transaction).Inner, ActiveRenderer.Update(table, assignments, storedKey, version));
        var traced = Trace?.Start(command);
        try
        {
            var affected = async ? await command.ExecuteNonQueryAsync(cancellationToken) : command.ExecuteNonQuery();
            traced?.Finish(affected);
            return affected;
        }
        catch (Exception ex) when (SpoTraceCommand.Failed(traced, ex))
        {
            throw; // never reached: the filter only reports and lets the exception pass
        }
        catch (PostgresException ex) when (PostgreSqlDialect.ValueError(ex, table.Name) is { } valueError)
        {
            throw valueError;
        }
    }

    // The version column must be one of this table's columns; its name comes from the entity metadata.
    private static (SchemaColumn Column, object Value)? StoredVersion(SchemaTable table, string? versionColumn, long? expectedVersion)
    {
        if (versionColumn is null)
            return null;
        var column = FindColumn(table, versionColumn)
            ?? throw new ArgumentException(PostgreSqlMessages.UnknownColumn(table.Name, versionColumn), nameof(versionColumn));
        return (column, PostgreSqlValueConverter.ToStored(column, expectedVersion, table.Name));
    }

    public int ExecuteBulk(ISpoTransaction transaction, Frelis.SPO.Core.Sql.BulkCommand command) =>
        ExecuteBulkCore(transaction, command, async: false, default).GetAwaiter().GetResult();

    public Task<int> ExecuteBulkAsync(ISpoTransaction transaction, Frelis.SPO.Core.Sql.BulkCommand command, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ExecuteBulkCore(transaction, command, async: true, cancellationToken);
    }

    private async Task<int> ExecuteBulkCore(ISpoTransaction transaction, Frelis.SPO.Core.Sql.BulkCommand bulk, bool async, CancellationToken cancellationToken) =>
        (await ExecuteBulkRun(transaction, bulk, 0, async, cancellationToken)).Affected;

    public Frelis.SPO.Core.Sql.BulkOutcome ExecuteBulkReturning(ISpoTransaction transaction, Frelis.SPO.Core.Sql.BulkCommand command, int keep) =>
        ExecuteBulkRun(transaction, command, keep, async: false, default).GetAwaiter().GetResult();

    public Task<Frelis.SPO.Core.Sql.BulkOutcome> ExecuteBulkReturningAsync(ISpoTransaction transaction, Frelis.SPO.Core.Sql.BulkCommand command, int keep, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ExecuteBulkRun(transaction, command, keep, async: true, cancellationToken);
    }

    // The statements of a bulk command; when the command returns columns, the main statement (the last) is read for them (card P1.F22.3).
    private async Task<Frelis.SPO.Core.Sql.BulkOutcome> ExecuteBulkRun(ISpoTransaction transaction, Frelis.SPO.Core.Sql.BulkCommand bulk, int keep, bool async, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(bulk);
        var affected = 0;
        var rows = new List<object?[]>();
        var statements = ActiveRenderer.Bulk(bulk);
        var columns = bulk.Returning?.Select(name => bulk.Table.Columns.First(c => string.Equals(c.Name, name, StringComparison.Ordinal))).ToList();
        for (var index = 0; index < statements.Count; index++)
        {
            using var command = Command(((PostgreSqlSpoTransaction)transaction).Inner, statements[index]);
            var traced = Trace?.Start(command);
            try
            {
                if (columns is not null && index == statements.Count - 1)
                {
                    affected = 0;
                    await using var reader = async ? await command.ExecuteReaderAsync(cancellationToken) : command.ExecuteReader();
                    while (async ? await reader.ReadAsync(cancellationToken) : reader.Read())
                    {
                        affected++;
                        if (rows.Count >= keep)
                            continue;
                        var row = new object?[columns.Count];
                        for (var i = 0; i < row.Length; i++)
                            row[i] = PostgreSqlValueConverter.FromStored(BoundColumn(bulk.Table, columns[i]), bulk.Table.Name, reader, i);
                        rows.Add(row);
                    }
                }
                else
                    affected = async ? await command.ExecuteNonQueryAsync(cancellationToken) : command.ExecuteNonQuery(); // the main statement is the last one
                traced?.Finish(affected);
            }
            catch (Exception ex) when (SpoTraceCommand.Failed(traced, ex))
            {
                throw; // never reached: the filter only reports and lets the exception pass
            }
            catch (PostgresException ex) when (PostgreSqlDialect.ValueError(ex, bulk.Table.Name) is { } valueError)
            {
                throw valueError;
            }
        }
        return new Frelis.SPO.Core.Sql.BulkOutcome(affected, rows);
    }

    public int ExecuteRaw(ISpoTransaction transaction, IReadOnlyList<Frelis.SPO.Core.Sql.RawPart> parts) =>
        ExecuteRawCore(transaction, parts, async: false, default).GetAwaiter().GetResult();

    public Task<int> ExecuteRawAsync(ISpoTransaction transaction, IReadOnlyList<Frelis.SPO.Core.Sql.RawPart> parts, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ExecuteRawCore(transaction, parts, async: true, cancellationToken);
    }

    private async Task<int> ExecuteRawCore(ISpoTransaction transaction, IReadOnlyList<Frelis.SPO.Core.Sql.RawPart> parts, bool async, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(parts);
        using var command = Command(((PostgreSqlSpoTransaction)transaction).Inner, ActiveRenderer.Raw(parts));
        var traced = Trace?.Start(command);
        try
        {
            var affected = async ? await command.ExecuteNonQueryAsync(cancellationToken) : command.ExecuteNonQuery();
            traced?.Finish(affected);
            return affected;
        }
        catch (Exception ex) when (SpoTraceCommand.Failed(traced, ex))
        {
            throw; // never reached: the filter only reports and lets the exception pass
        }
        catch (PostgresException ex) when (PostgreSqlDialect.ValueError(ex, null) is { } valueError)
        {
            throw valueError;
        }
    }

    public int Delete(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, string? versionColumn = null, long? expectedVersion = null) =>
        DeleteCore(transaction, table, key, versionColumn, expectedVersion, async: false, default).GetAwaiter().GetResult();

    public Task<int> DeleteAsync(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, string? versionColumn, long? expectedVersion, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return DeleteCore(transaction, table, key, versionColumn, expectedVersion, async: true, cancellationToken);
    }

    private async Task<int> DeleteCore(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, string? versionColumn, long? expectedVersion, bool async, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(table);
        var storedKey = StoredKey(table, key);
        var version = StoredVersion(table, versionColumn, expectedVersion);
        // Without a version column the row is matched by key alone; with one, a row whose version moved on is not deleted (D-52).
        using var command = Command(((PostgreSqlSpoTransaction)transaction).Inner, ActiveRenderer.Delete(table, storedKey, version));
        var traced = Trace?.Start(command);
        try
        {
            var affected = async ? await command.ExecuteNonQueryAsync(cancellationToken) : command.ExecuteNonQuery();
            traced?.Finish(affected);
            return affected;
        }
        catch (Exception ex) when (SpoTraceCommand.Failed(traced, ex))
        {
            throw; // never reached: the filter only reports and lets the exception pass
        }
    }

    // A statement that returns one value (a count, an existence check): one row read.
    private async ValueTask<object?> ExecuteValueAsync(NpgsqlCommand command, bool async, CancellationToken cancellationToken, string? queried = null)
    {
        var traced = Trace?.Start(command);
        try
        {
            var value = async ? await command.ExecuteScalarAsync(cancellationToken) : command.ExecuteScalar();
            traced?.FirstRow();
            traced?.Finish(1);
            return value;
        }
        catch (Exception ex) when (SpoTraceCommand.Failed(traced, ex))
        {
            throw; // never reached: the filter only reports and lets the exception pass
        }
        catch (PostgresException ex) when (PostgreSqlDialect.QueryError(ex, command.CommandText, queried) is { } error)
        {
            throw error;
        }
    }

    // D-87: one statement on the counter table; the entity id, the field number, the series key, the series values and the count
    // are parameters, in their stored forms.
    public long TakeNumbers(ISpoTransaction transaction, SpoNumberRequest request) =>
        TakeNumbersCore(transaction, request, async: false, default).GetAwaiter().GetResult();

    public Task<long> TakeNumbersAsync(ISpoTransaction transaction, SpoNumberRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return TakeNumbersCore(transaction, request, async: true, cancellationToken);
    }

    private async Task<long> TakeNumbersCore(ISpoTransaction transaction, SpoNumberRequest request, bool async, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (counters, table) = (request.Counters, request.Table);
        // In tenant and company mode the counter table starts with the tenant and company columns (D-88); the renderer binds them itself.
        var at = (counters.TenantColumn is null ? 0 : 1) + (counters.CompanyColumn is null ? 0 : 1);
        (SchemaColumn Column, object Value)[] key =
        [
            (counters.Columns[at + 0], PostgreSqlValueConverter.ToStored(counters.Columns[at + 0], request.EntityId, counters.Name)),
            (counters.Columns[at + 1], PostgreSqlValueConverter.ToStored(counters.Columns[at + 1], request.FieldNumber, counters.Name)),
            (counters.Columns[at + 2], PostgreSqlValueConverter.ToStored(counters.Columns[at + 2], request.SeriesKey, counters.Name)),
        ];
        var number = FindColumn(table, request.NumberColumn) ?? throw new ArgumentException(PostgreSqlMessages.UnknownColumn(table.Name, request.NumberColumn), nameof(request));
        var series = new (SchemaColumn Column, object Value)[request.Series.Count];
        for (var i = 0; i < series.Length; i++)
        {
            var column = FindColumn(table, request.Series[i].Column)
                ?? throw new ArgumentException(PostgreSqlMessages.UnknownColumn(table.Name, request.Series[i].Column), nameof(request));
            series[i] = (column, PostgreSqlValueConverter.ToStored(column, request.Series[i].Value, table.Name));
        }
        using var command = Command(((PostgreSqlSpoTransaction)transaction).Inner, ActiveRenderer.TakeNumbers(counters, key, counters.Columns[at + 3], (long)request.Count, table, number, series,
            request.Floor > 0 ? request.Floor : null, request.Exact, request.Tenant, request.Company));
        // Setting a counter that is already at or past the number changes no row: 0.
        return await ExecuteValueAsync(command, async, cancellationToken) is { } value and not DBNull ? Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture) : 0;
    }

    public void Dispose() => DisposeCore(async: false).GetAwaiter().GetResult();

    public async ValueTask DisposeAsync() => await DisposeCore(async: true);

    private async Task DisposeCore(bool async)
    {
        if (_current is not null)
        {
            if (async)
                await _current.DisposeAsync();
            else
                _current.Dispose();
        }
        if (!OwnsConnection || connection is null)
            return;
        if (async)
            await connection.DisposeAsync();
        else
            connection.Dispose();
    }

    // The key columns in key order with their stored values; the key must hold one value per column. Names come from the schema, never from the key.
    private (SchemaColumn Column, object Value)[] StoredKey(SchemaTable table, SpoKeyValue key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (table.PrimaryKey.Count == 0)
            throw new InvalidOperationException(PostgreSqlMessages.KeyColumnRequired(table.Name));
        if (key.Count != table.PrimaryKey.Count)
            throw new ArgumentException(PostgreSqlMessages.KeyValueCountMismatch(table.Name, table.PrimaryKey.Count, key.Count), nameof(key));
        var stored = new (SchemaColumn Column, object Value)[key.Count];
        for (var i = 0; i < stored.Length; i++)
        {
            var column = BoundColumn(table, FindColumn(table, table.PrimaryKey[i])!);
            stored[i] = (column, PostgreSqlValueConverter.ToStored(column, key.Values[i], table.Name));
        }
        return stored;
    }

    private static SchemaColumn? FindColumn(SchemaTable table, string name)
    {
        var columns = table.Columns;
        for (var i = 0; i < columns.Count; i++)
        {
            if (string.Equals(columns[i].Name, name, StringComparison.OrdinalIgnoreCase))
                return columns[i];
        }
        return null;
    }

    private NpgsqlCommand Command(NpgsqlTransaction? transaction, SqlStatement statement)
    {
        var command = Connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = statement.Text;
        for (var i = 0; i < statement.Parameters.Count; i++)
        {
            var name = PostgreSqlDialect.Instance.ParameterMarker(i);
            command.Parameters.Add(statement.Parameters[i] is PostgreSqlExistingParameter bound
                ? new NpgsqlParameter(name, bound.ParameterType) { Value = bound.Value }
                : new NpgsqlParameter(name, statement.Parameters[i]));
        }
        ParameterField.Bind(command, statement.ParameterFields);
        return command;
    }
}
