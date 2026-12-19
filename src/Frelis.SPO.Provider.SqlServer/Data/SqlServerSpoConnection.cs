using System.Data;
using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SqlServer.Sql;
using Frelis.SPO.Provider.SqlServer.Resources;
using Frelis.SPO.Provider.SqlServer.Schema;

namespace Frelis.SPO.Provider.SqlServer.Data;

/// <summary>Row access on one SQL Server connection.</summary>
/// <remarks>
/// <para>The connection, the transaction, the activation checks, the schema and the boxed row members are here; the typed row path
/// is in the other part of the class.</para>
/// <para>When the database of the connection string does not exist, the wrapper is created without a connection: the schema mode
/// that arrives with <see cref="EnsureSchema"/> decides whether the database is created (<c>CreateOrCheck</c>, <c>Migrate</c>) or the
/// call fails (<c>SPO1102</c>).</para>
/// </remarks>
internal sealed partial class SqlServerSpoConnection(SqlServerProvider provider, SqlConnection? connection) : ISpoConnection, Frelis.SPO.Core.Data.IRawReadConnection, Frelis.SPO.Core.Data.IBulkConnection, Frelis.SPO.Core.Data.IRawWriteConnection, ISpoTracedConnection, Frelis.SPO.Core.Sql.ISqlDialectProvider,
    Frelis.SPO.Core.Data.ISpoSchemaToken, Frelis.SPO.Core.Migrations.IMigrationRepairConnection, Frelis.SPO.Core.Migrations.IMigrationStateConnection,
    Frelis.SPO.Core.Migrations.IMigrationReplayConnection, Frelis.SPO.Core.Migrations.IUpdateTableConnection, Frelis.SPO.Core.Data.IReferrerProbeConnection, Frelis.SPO.Core.Data.IApplicationTransactionConnection, Frelis.SPO.Core.Data.IRowLockConnection, Frelis.SPO.Core.Data.IExistingColumnConnection
{
    public Frelis.SPO.Core.Migrations.MigrationDatabaseState ReadMigrationState(SchemaModel model) =>
        Migrations.SqlServerMigrationRunner.ReadState(Connection, model, provider.Dialect);

    public void RepairChecksum(SchemaModel model, string stream, long version) =>
        Migrations.SqlServerMigrationRunner.RepairChecksum(Connection, model, stream, version, provider.Dialect);

    public void ReplayMigrations(SchemaModel model) => Migrations.SqlServerMigrationRunner.Replay(Connection, model, provider.Dialect);

    public Frelis.SPO.Core.Sql.ISqlDialect Dialect => provider.Dialect;

    private SqlConnection? connection = connection;
    private SqlServerSpoTransaction? _current;

    // SQL Server: arithmetic overflow, raised by SUM where LINQ's Sum throws OverflowException.
    private const int ArithmeticOverflow = 8115;

    private Frelis.SPO.Core.Sql.SqlRenderer Renderer => provider.Renderer;

    /// <summary>The trace of this connection, set by the model (P1.F5.9); null without one, and then a statement pays one null check.</summary>
    public SpoTraceScope? Trace { get; set; }

    /// <summary>False when the connection is the application's (CONN-01): disposing this wrapper then closes nothing.</summary>
    internal bool OwnsConnection { get; init; } = true;

    /// <summary>The application's open transaction, if it passed one; reads and commits join it and never commit it.</summary>
    internal SqlTransaction? ApplicationTransaction { get; init; }

    /// <summary>The database schema of FrankenSPO's tables.</summary>
    internal string Schema => provider.Schema;

    /// <summary>True while the database of the connection string is known not to exist.</summary>
    internal bool DatabaseMissing => connection is null;

    /// <summary>The open connection; a typed error while the database does not exist.</summary>
    internal SqlConnection Connection =>
        connection ?? throw new SpoSqlServerActivationException(SpoSqlServerActivationKind.DatabaseMissing, SqlServerMessages.DatabaseMissing);

    internal SqlTransaction? CurrentInner => _current?.Inner ?? ApplicationTransaction;

    /// <summary>True when the ObjectSpace writes inside the application's own transaction: a block is then a savepoint in it (D-59, D-86).</summary>
    public bool InApplicationTransaction => ApplicationTransaction is not null;

    private int ownSavepoints;

    /// <summary>The next savepoint of this wrapper on the application's transaction: depth 0, so it never meets a block's savepoint (D-86).</summary>
    internal SpoSavepoint NextOwnSavepoint() => new(0, ++ownSavepoints);

    internal void TransactionEnded(SqlServerSpoTransaction transaction)
    {
        if (ReferenceEquals(_current, transaction))
        {
            _current = null;
            transactionLockWait = null;
        }
    }

    // The LOCK_TIMEOUT this wrapper set for the running transaction block, in milliseconds; null when it set none (D-86).
    private long? transactionLockWait;

    /// <summary>Makes sure there is a database to work on: creates a missing one when <paramref name="mode"/> allows it.</summary>
    /// <exception cref="SpoSqlServerActivationException">The database does not exist and <paramref name="mode"/> does not create one (<c>SPO1102</c>).</exception>
    internal void EnsureDatabase(SpoSchemaMode mode)
    {
        if (connection is not null)
            return;
        if (mode is not (SpoSchemaMode.CreateOrCheck or SpoSchemaMode.Migrate))
            throw new SpoSqlServerActivationException(SpoSqlServerActivationKind.DatabaseMissing, SqlServerMessages.DatabaseMissing);
        connection = provider.CreateDatabaseAndOpen();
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
        // The model rules first: a model SQL Server cannot store creates no database.
        // A column no index can hold (SPO1121) is the more exact answer, so it is asked before the sizes of SQL Server's own rules.
        Frelis.SPO.Core.Schema.SchemaIndexCheck.RequireIndexable(model, provider.Dialect, "SQL Server");
        SqlServerActivationChecks.CheckModel(model);
        EnsureDatabase(mode);
        SqlServerSchemaInitializer.EnsureSchema(Connection, model, mode, provider.Dialect, ApplicationTransaction, Trace, BeginColumnCheck(mode));
    }

    public Task EnsureSchemaAsync(SchemaModel model, SpoSchemaMode mode, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(model);
        // A column no index can hold (SPO1121) is the more exact answer, so it is asked before the sizes of SQL Server's own rules.
        Frelis.SPO.Core.Schema.SchemaIndexCheck.RequireIndexable(model, provider.Dialect, "SQL Server");
        SqlServerActivationChecks.CheckModel(model);
        // Creating a missing database happens once in the life of a database; it runs on the caller's thread.
        EnsureDatabase(mode);
        return SqlServerSchemaInitializer.EnsureSchemaAsync(Connection, model, mode, provider.Dialect, cancellationToken, ApplicationTransaction, Trace, BeginColumnCheck(mode));
    }

    // The server, the database and the schema, without a statement: the identity of what was checked (D-122). No identity while the
    // database does not exist, and none for a CreateOrCheck inside the application's transaction, whose new tables are gone again if
    // the application rolls back.
    public string? DatabaseIdentity(SpoSchemaMode mode)
    {
        if (connection is null || (ApplicationTransaction is not null && mode == SpoSchemaMode.CreateOrCheck))
            return null;
        return string.Join('|', connection.DataSource, connection.Database, provider.Schema);
    }

    // Read only when the model checks at every open (D-117): one catalog fingerprint of the model's tables stands for the check.
    public string? ReadSchemaToken(SchemaModel model, SpoSchemaMode mode) =>
        connection is null || model.ExistingViews.Any(static v => v.Table.Schema is not null)
            ? null : SqlServerSchemaFingerprint.Read(connection, CurrentInner, model, mode, provider.Dialect);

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
        var isolation = start?.Isolation;
        SqlServerSpoTransaction transaction;
        if (ApplicationTransaction is { } application)
        {
            // The application's transaction is running already and cannot be given a level (D-59).
            if (isolation is not null)
                throw new SpoCapabilityMissingException(SpoCapability.TransactionIsolation, provider.Name);
            transaction = await SqlServerSpoTransaction.BeginSavepointAsync(application, this, async, cancellationToken);
        }
        else
        {
            // Read committed is the default: with READ_COMMITTED_SNAPSHOT on (an activation check) readers see row versions and do not
            // block writers. Repeatable read is snapshot isolation (ALLOW_SNAPSHOT_ISOLATION is an activation check too): one snapshot
            // for the whole transaction, again without blocking writers; SQL Server's own REPEATABLE READ would lock every row read.
            var level = isolation ?? Frelis.SPO.Abstractions.ObjectSpace.SpoIsolationLevel.ReadCommitted;
            var mapped = level switch
            {
                Frelis.SPO.Abstractions.ObjectSpace.SpoIsolationLevel.ReadCommitted => IsolationLevel.ReadCommitted,
                Frelis.SPO.Abstractions.ObjectSpace.SpoIsolationLevel.RepeatableRead => IsolationLevel.Snapshot,
                Frelis.SPO.Abstractions.ObjectSpace.SpoIsolationLevel.Serializable => IsolationLevel.Serializable,
                _ => throw new ArgumentOutOfRangeException(nameof(isolation)),
            };
            var inner = async
                ? (SqlTransaction)await Connection.BeginTransactionAsync(mapped, cancellationToken)
                : Connection.BeginTransaction(mapped);
            transaction = new SqlServerSpoTransaction(inner, this) { Isolation = level };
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

    // D-86: every statement of a transaction block waits at most the block's lock wait for a lock. LOCK_TIMEOUT belongs to the
    // session, so the value it had is read first and put back when the transaction (or the block's savepoint on the application's
    // transaction) ends, whatever its outcome. 0 is "do not wait".
    private async Task BoundLockWait(SqlServerSpoTransaction transaction, TimeSpan lockWait, bool async, CancellationToken cancellationToken)
    {
        var milliseconds = Math.Clamp((long)Math.Ceiling(lockWait.TotalMilliseconds), 0L, int.MaxValue);
        var previous = await ReadLockTimeout(async, cancellationToken);
        // Safe: the SQL Server dialect has the statement.
        await Execute(Dialect.LockWaitStatement(milliseconds)!, async, cancellationToken);
        transaction.LockTimeoutToRestore = previous;
        transactionLockWait = milliseconds;
    }

    private async Task<int> ReadLockTimeout(bool async, CancellationToken cancellationToken)
    {
        var command = Connection.CreateCommand();
        try
        {
            command.Transaction = CurrentInner;
            command.CommandText = "SELECT @@LOCK_TIMEOUT";
            return Convert.ToInt32(async ? await command.ExecuteScalarAsync(cancellationToken) : command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        }
        finally
        {
            if (async) await command.DisposeAsync();
            else command.Dispose();
        }
    }

    // A statement without parameters and without a result, in the running transaction: the lock wait.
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
            if (async) await command.DisposeAsync();
            else command.Dispose();
        }
    }

    public IReadOnlyList<object?>? ReadRowLocked(SchemaTable table, SpoKeyValue key, Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode mode, Frelis.SPO.Abstractions.ObjectSpace.SpoLockWait wait) =>
        ReadRowLockedCore(table, key, mode, wait, async: false, default).GetAwaiter().GetResult();

    public Task<IReadOnlyList<object?>?> ReadRowLockedAsync(SchemaTable table, SpoKeyValue key, Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode mode, Frelis.SPO.Abstractions.ObjectSpace.SpoLockWait wait, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ReadRowLockedCore(table, key, mode, wait, async: true, cancellationToken);
    }

    // D-86: the keyed read with a table hint (UPDLOCK or REPEATABLEREAD, ROWLOCK, and NOWAIT for no wait). A lock that cannot be
    // had fails the statement (error 1222) and leaves the transaction usable. A wait of its own is set for this statement and the
    // session's value is put back behind it, also when the statement failed.
    private async Task<IReadOnlyList<object?>?> ReadRowLockedCore(SchemaTable table, SpoKeyValue key, Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode mode, Frelis.SPO.Abstractions.ObjectSpace.SpoLockWait wait, bool async, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(table);
        var statement = ActiveRenderer.ReadRow(SqlServerMatchLimit.Checked(table), StoredKey(table, key), mode, wait.IsNoWait);
        long? own = mode == Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode.None || wait.IsNoWait || wait.Milliseconds == transactionLockWait ? null : wait.Milliseconds;
        if (own is not { } bound)
            return await ReadRowCore(table, statement, async, cancellationToken);

        var previous = transactionLockWait ?? await ReadLockTimeout(async, cancellationToken);
        // Safe: the SQL Server dialect has the statement.
        await Execute(Dialect.LockWaitStatement(bound)!, async, cancellationToken);
        try
        {
            return await ReadRowCore(table, statement, async, cancellationToken);
        }
        finally
        {
            try
            {
                await Execute("SET LOCK_TIMEOUT " + previous.ToString(System.Globalization.CultureInfo.InvariantCulture), async, CancellationToken.None);
            }
            catch (Exception ex) when (ex is SqlException or InvalidOperationException)
            {
            }
        }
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
        return ReadRowCore(table, ActiveRenderer.ReadRow(SqlServerMatchLimit.Checked(table), StoredKey(table, key)), async, cancellationToken);
    }

    private async Task<IReadOnlyList<object?>?> ReadRowCore(SchemaTable table, Frelis.SPO.Core.Sql.SqlStatement statement, bool async, CancellationToken cancellationToken)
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
                    row[i] = SqlServerValueConverter.FromStored(BoundColumn(table, table.Columns[i], i), table.Name, reader, i);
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
    }

    public IReadOnlyList<IReadOnlyList<object?>> Query(SpoQuery query) =>
        QueryCore(query, async: false, default).GetAwaiter().GetResult();

    public Task<IReadOnlyList<IReadOnlyList<object?>>> QueryAsync(SpoQuery query, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return QueryCore(query, async: true, cancellationToken);
    }

    // Card P1.F12.20: stream rows with SequentialAccess (every selected column read once and strictly in ordinal order);
    // every other read path keeps the default CommandBehavior.
    public IEnumerable<IReadOnlyList<object?>> Stream(SpoQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var command = Command(CurrentInner, ActiveRenderer.Select(SqlServerMatchLimit.Checked(query)));
        var columns = ActiveRenderer.BoundSelectedColumns(query);
        var traced = Trace?.Start(command);
        SqlDataReader reader;
        try
        {
            reader = command.ExecuteReader(CommandBehavior.SequentialAccess);
        }
        catch (Exception ex) when (SpoTraceCommand.Failed(traced, ex))
        {
            throw; // never reached: the filter only reports and lets the exception pass
        }
        catch (SqlException ex) when (query.Grouping is not null && ex.Number == ArithmeticOverflow)
        {
            command.Dispose();
            // A grouped SUM fails on overflow in SQL Server where LINQ's Sum throws OverflowException (G-01).
            throw new OverflowException(null, ex);
        }
        catch
        {
            command.Dispose();
            throw;
        }
        return StreamRows(command, reader, columns, query.Table.Name, query.Grouping is not null, traced);
    }

    private static IEnumerable<IReadOnlyList<object?>> StreamRows(
        SqlCommand command,
        SqlDataReader reader,
        IReadOnlyList<SchemaColumn> columns,
        string table,
        bool isGrouped,
        SpoTraceCommand? traced)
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
                    row = ReadRow(reader, columns, table);
                }
                catch (Exception ex) when (SpoTraceCommand.Failed(traced, ex))
                {
                    throw; // never reached: the filter only reports and lets the exception pass
                }
                catch (SqlException ex) when (isGrouped && ex.Number == ArithmeticOverflow)
                {
                    throw new OverflowException(null, ex);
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

    public async IAsyncEnumerable<IReadOnlyList<object?>> StreamAsync(
        SpoQuery query,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(query);
        var command = Command(CurrentInner, ActiveRenderer.Select(SqlServerMatchLimit.Checked(query)));
        var columns = ActiveRenderer.BoundSelectedColumns(query);
        var traced = Trace?.Start(command);
        var count = 0;
        SqlDataReader? reader = null;
        try
        {
            try
            {
                reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (SpoTraceCommand.Failed(traced, ex))
            {
                throw; // never reached: the filter only reports and lets the exception pass
            }
            catch (SqlException ex) when (query.Grouping is not null && ex.Number == ArithmeticOverflow)
            {
                throw new OverflowException(null, ex);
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
                    row = ReadRow(reader, columns, query.Table.Name);
                }
                catch (Exception ex) when (SpoTraceCommand.Failed(traced, ex))
                {
                    throw; // never reached: the filter only reports and lets the exception pass
                }
                catch (SqlException ex) when (query.Grouping is not null && ex.Number == ArithmeticOverflow)
                {
                    throw new OverflowException(null, ex);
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

    private static object?[] ReadRow(SqlDataReader reader, IReadOnlyList<SchemaColumn> columns, string table)
    {
        // Selected columns are read strictly once and in ascending ordinal order so SequentialAccess streams safely.
        var row = new object?[columns.Count];
        for (var i = 0; i < row.Length; i++)
            row[i] = SqlServerValueConverter.FromStored(columns[i], table, reader, i);
        return row;
    }

    private async Task<IReadOnlyList<IReadOnlyList<object?>>> QueryCore(SpoQuery query, bool async, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        using var command = Command(CurrentInner, ActiveRenderer.Select(SqlServerMatchLimit.Checked(query)));
        var columns = ActiveRenderer.BoundSelectedColumns(query);
        var traced = Trace?.Start(command);
        SqlDataReader reader;
        try
        {
            reader = async ? await command.ExecuteReaderAsync(cancellationToken) : command.ExecuteReader();
        }
        catch (Exception ex) when (SpoTraceCommand.Failed(traced, ex))
        {
            throw; // never reached: the filter only reports and lets the exception pass
        }
        catch (SqlException ex) when (query.Grouping is not null && ex.Number == ArithmeticOverflow)
        {
            // A grouped SUM fails on overflow in SQL Server where LINQ's Sum throws OverflowException (G-01).
            throw new OverflowException(null, ex);
        }
        try
        {
            var rows = new List<IReadOnlyList<object?>>();
            while (async ? await reader.ReadAsync(cancellationToken) : reader.Read())
            {
                if (rows.Count == 0)
                    traced?.FirstRow();
                rows.Add(ReadRow(reader, columns, query.Table.Name));
            }
            traced?.Finish(rows.Count);
            return rows;
        }
        catch (Exception ex) when (SpoTraceCommand.Failed(traced, ex))
        {
            throw; // never reached: the filter only reports and lets the exception pass
        }
        catch (SqlException ex) when (query.Grouping is not null && ex.Number == ArithmeticOverflow)
        {
            // The server sends the result's columns first and the overflow of a SUM with the group's row, so the error can arrive
            // here, while the rows are read, and not from the call that started the statement.
            throw new OverflowException(null, ex);
        }
        finally
        {
            if (async)
                await reader.DisposeAsync();
            else
                reader.Dispose();
        }
    }

    // SQL Server has no read-only transaction or session; a raw read is only guarded by the keyword check and needs AcceptNotEnforcedReadOnly.
    public bool EnforcesReadOnly => false;

    public async Task<IReadOnlyList<object?[]>> QueryRawAsync(bool async, IReadOnlyList<Frelis.SPO.Core.Sql.RawPart> parts,
        Func<IReadOnlyList<string>, IReadOnlyList<SchemaColumn>> columns, int? maxRows, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var command = Command(CurrentInner, ActiveRenderer.Raw(parts));
        var traced = Trace?.Start(command);
        SqlDataReader reader;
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
                    row[i] = Frelis.SPO.Core.Data.RawResult.Read(cols[i], reader.GetFieldType(ordinal), () => SqlServerValueConverter.FromStored(cols[ordinal], "raw", reader, ordinal));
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
        using var command = Command(CurrentInner, ActiveRenderer.Count(SqlServerMatchLimit.Checked(query)));
        var result = await ExecuteValueAsync(command, async, cancellationToken);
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
        using var command = Command(CurrentInner, ActiveRenderer.Aggregate(SqlServerMatchLimit.Checked(query), aggregate, column, out var schema));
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
                        ? SqlServerValueConverter.FromStored(schema, query.Table.Name, reader, 0)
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
        catch (SqlException ex) when (ex.Number == ArithmeticOverflow)
        {
            // SQL Server's SUM fails on overflow, where LINQ's Sum throws OverflowException (S-05b1).
            throw new OverflowException(null, ex);
        }
    }

    public async ValueTask<int> ProbeAsync(bool async, IReadOnlyList<(SchemaTable Table, SpoPredicate Where)> probes, CancellationToken cancellationToken)
    {
        using var command = Command(CurrentInner, ActiveRenderer.Probe(SqlServerMatchLimit.Checked(probes)));
        return Convert.ToInt32(await ExecuteValueAsync(command, async, cancellationToken), System.Globalization.CultureInfo.InvariantCulture);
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
        using var command = Command(CurrentInner, ActiveRenderer.Exists(SqlServerMatchLimit.Checked(query)));
        var result = await ExecuteValueAsync(command, async, cancellationToken);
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
            throw new ArgumentException(SqlServerMessages.ValueCountMismatch(table.Name, table.Columns.Count, values.Count), nameof(values));

        // Convert everything first so a rejected value writes nothing.
        var stored = new object[values.Count];
        for (var i = 0; i < stored.Length; i++)
            stored[i] = Bound(table, table.Columns[i], values[i], checkText: true);

        using var command = Command(((SqlServerSpoTransaction)transaction).Inner, ActiveRenderer.Insert(table, stored));
        var traced = Trace?.Start(command);
        try
        {
            if (table.Columns.FirstOrDefault(static c => c.IsGenerated) is { } identity)
            {
                var value = await InsertedKeyAsync(command, table, identity, async, cancellationToken);
                traced?.FirstRow();
                traced?.Finish(1);
                return [value];
            }
            var affected = async ? await command.ExecuteNonQueryAsync(cancellationToken) : command.ExecuteNonQuery();
            traced?.Finish(affected);
        }
        catch (Exception ex) when (SpoTraceCommand.Failed(traced, ex))
        {
            throw; // never reached: the filter only reports and lets the exception pass
        }
        catch (SqlException ex) when (SqlServerErrorMap.MapValueError(ex, table.Name) is { } valueError)
        {
            throw valueError;
        }
        return [];
    }

    private static async Task<object> InsertedKeyAsync(SqlCommand command, SchemaTable table, SchemaColumn column, bool async, CancellationToken ct)
    {
        var reader = async ? await command.ExecuteReaderAsync(ct) : command.ExecuteReader();
        await using (reader)
        {
            object? key = null;
            // A trigger can return result sets of its own. Only the identity SELECT of the insert batch supplies the key.
            do
            {
                if (reader.FieldCount == 1 && string.Equals(reader.GetName(0), SqlServerDialect.InsertedIdentity, StringComparison.Ordinal))
                {
                    if (async ? await reader.ReadAsync(ct) : reader.Read())
                        key = SqlServerValueConverter.FromStored(column, table.Name, reader, 0);
                }
            }
            while (async ? await reader.NextResultAsync(ct) : reader.NextResult());
            return key ?? throw new InvalidOperationException($"The insert into '{table.Name}' returned no generated key.");
        }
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
                ?? throw new ArgumentException(SqlServerMessages.UnknownColumn(table.Name, changes[i].Column), nameof(changes));
            assignments[i] = (column, Bound(table, column, changes[i].Value, checkText: true));
        }

        // Without a version column the row is matched by key alone (an entity without versioning, D-77, D-110).
        using var command = Command(((SqlServerSpoTransaction)transaction).Inner, ActiveRenderer.Update(SqlServerMatchLimit.Checked(table), assignments, storedKey, version));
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
        catch (SqlException ex) when (SqlServerErrorMap.MapAuditGuard(ex) is { } refused)
        {
            throw refused;
        }
        catch (SqlException ex) when (SqlServerErrorMap.MapValueError(ex, table.Name) is { } valueError)
        {
            throw valueError;
        }
    }

    // The version column must be one of this table's columns; its name comes from the entity metadata.
    private (SchemaColumn Column, object Value)? StoredVersion(SchemaTable table, string? versionColumn, long? expectedVersion)
    {
        if (versionColumn is null)
            return null;
        var column = FindColumn(table, versionColumn)
            ?? throw new ArgumentException(SqlServerMessages.UnknownColumn(table.Name, versionColumn), nameof(versionColumn));
        return (column, Bound(table, column, expectedVersion, checkText: false));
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

    // The statements of a bulk command; when the command returns columns (OUTPUT), the main statement (the last) is read for them (card P1.F22.3).
    // SQL Server refuses OUTPUT without INTO on a table with an enabled trigger: the statement then fails and nothing changes (fail closed).
    private async Task<Frelis.SPO.Core.Sql.BulkOutcome> ExecuteBulkRun(ISpoTransaction transaction, Frelis.SPO.Core.Sql.BulkCommand bulk, int keep, bool async, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(bulk);
        var affected = 0;
        var rows = new List<object?[]>();
        var statements = ActiveRenderer.Bulk(SqlServerMatchLimit.Checked(bulk));
        var columns = bulk.Returning?.Select(name => bulk.Table.Columns.First(c => string.Equals(c.Name, name, StringComparison.Ordinal))).ToList();
        for (var index = 0; index < statements.Count; index++)
        {
            using var command = Command(((SqlServerSpoTransaction)transaction).Inner, statements[index]);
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
                            row[i] = SqlServerValueConverter.FromStored(BoundColumn(bulk.Table, columns[i]), bulk.Table.Name, reader, i);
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
            catch (SqlException ex) when (SqlServerErrorMap.MapValueError(ex, bulk.Table.Name) is { } valueError)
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
        using var command = Command(((SqlServerSpoTransaction)transaction).Inner, ActiveRenderer.Raw(parts));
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
        catch (SqlException ex) when (SqlServerErrorMap.MapAuditGuard(ex) is { } refused)
        {
            throw refused;
        }
        catch (SqlException ex) when (SqlServerErrorMap.MapValueError(ex) is { } valueError)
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
        using var command = Command(((SqlServerSpoTransaction)transaction).Inner, ActiveRenderer.Delete(SqlServerMatchLimit.Checked(table), storedKey, version));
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
        catch (SqlException ex) when (SqlServerErrorMap.MapAuditGuard(ex) is { } refused)
        {
            throw refused;
        }
    }

    // A statement that returns one value (a count, an existence check): one row read.
    private async ValueTask<object?> ExecuteValueAsync(SqlCommand command, bool async, CancellationToken cancellationToken)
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
            (counters.Columns[at + 0], Bound(counters, counters.Columns[at + 0], request.EntityId, checkText: false)),
            (counters.Columns[at + 1], Bound(counters, counters.Columns[at + 1], request.FieldNumber, checkText: false)),
            (counters.Columns[at + 2], Bound(counters, counters.Columns[at + 2], request.SeriesKey, checkText: false)),
        ];
        var number = FindColumn(table, request.NumberColumn) ?? throw new ArgumentException(SqlServerMessages.UnknownColumn(table.Name, request.NumberColumn), nameof(request));
        var series = new (SchemaColumn Column, object Value)[request.Series.Count];
        for (var i = 0; i < series.Length; i++)
        {
            var column = FindColumn(table, request.Series[i].Column)
                ?? throw new ArgumentException(SqlServerMessages.UnknownColumn(table.Name, request.Series[i].Column), nameof(request));
            series[i] = (column, Bound(table, column, request.Series[i].Value, checkText: false));
        }
        using var command = Command(((SqlServerSpoTransaction)transaction).Inner, ActiveRenderer.TakeNumbers(counters, key, counters.Columns[at + 3], (long)request.Count, table, number, series,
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
            throw new InvalidOperationException(SqlServerMessages.KeyColumnRequired(table.Name));
        if (key.Count != table.PrimaryKey.Count)
            throw new ArgumentException(SqlServerMessages.KeyValueCountMismatch(table.Name, table.PrimaryKey.Count, key.Count), nameof(key));
        var stored = new (SchemaColumn Column, object Value)[key.Count];
        for (var i = 0; i < stored.Length; i++)
        {
            var column = BoundColumn(table, FindColumn(table, table.PrimaryKey[i])!);
            stored[i] = (column, Bound(table, column, key.Values[i], checkText: false));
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

    private SqlCommand Command(SqlTransaction? transaction, SqlStatement statement)
    {
        var command = Connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = statement.Text;
        for (var i = 0; i < statement.Parameters.Count; i++)
            command.Parameters.Add(SqlServerParameters.FromValue(SqlServerDialect.Marker(i), statement.Parameters[i]));
        ParameterField.Bind(command, statement.ParameterFields);
        return command;
    }

    // A stored value with its column, so that the command gives the parameter the column's type and size (card P1.F12.3). A value
    // that is saved is checked against a bounded text column; a value that only looks a row up is not.
    private SqlServerBound Bound(SchemaTable table, SchemaColumn column, object? value, bool checkText)
    {
        column = BoundColumn(table, column);
        var length = SqlServerParameters.TextLength(table, column);
        return new SqlServerBound(column, SqlServerValueConverter.ToStored(column, value, table.Name, checkText ? length : 0), length);
    }
}
