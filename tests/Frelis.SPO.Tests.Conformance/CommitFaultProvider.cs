using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// Wraps any provider so a test can make a commit fail before it reaches the database, or lose its acknowledgement after it did.
/// </summary>
/// <remarks>
/// Provider-neutral on purpose: the uncertain-commit tests run on every provider without a provider-specific seam. A wrapper hides the
/// marker interfaces of the provider it wraps; <see cref="Wrap"/> keeps the one for microsecond timestamps, which a model needs to
/// stamp audit times the provider can store.
/// </remarks>
public class CommitFaultProvider(ISpoProvider inner, Action? beforeCommit = null, Action? afterCommit = null,
    Action<SpoQuery>? onQuery = null, int? maxParameters = null, Action? onBegin = null, Action<bool>? onDispose = null, Action<string>? onWrite = null, Action<string>? onSavepoint = null, Action<SpoKeyValue>? onLock = null, Action<string, int>? onRows = null) : ISpoProvider
{
    /// <summary>Wraps a provider and keeps its timestamp precision, so the model stamps times as it does for the provider itself.</summary>
    public static CommitFaultProvider Wrap(ISpoProvider inner, Action? beforeCommit = null, Action? afterCommit = null,
        Action<SpoQuery>? onQuery = null, int? maxParameters = null, Action? onBegin = null, Action<bool>? onDispose = null, Action<string>? onWrite = null, Action<string>? onSavepoint = null, Action<SpoKeyValue>? onLock = null, Action<string, int>? onRows = null) =>
        inner is Frelis.SPO.Core.Model.IMicrosecondTimestamps
            ? new Microsecond(inner, beforeCommit, afterCommit, onQuery, maxParameters, onBegin, onDispose, onWrite, onSavepoint, onLock, onRows)
            : new CommitFaultProvider(inner, beforeCommit, afterCommit, onQuery, maxParameters, onBegin, onDispose, onWrite, onSavepoint, onLock, onRows);

    private sealed class Microsecond(ISpoProvider inner, Action? beforeCommit, Action? afterCommit, Action<SpoQuery>? onQuery, int? maxParameters,
        Action? onBegin, Action<bool>? onDispose, Action<string>? onWrite, Action<string>? onSavepoint, Action<SpoKeyValue>? onLock, Action<string, int>? onRows)
        : CommitFaultProvider(inner, beforeCommit, afterCommit, onQuery, maxParameters, onBegin, onDispose, onWrite, onSavepoint, onLock, onRows), Frelis.SPO.Core.Model.IMicrosecondTimestamps;

    /// <summary>Whether the connection keeps what update scripts need, so a test can fail a write of a script (card CR-29).</summary>
    public bool ForwardsUpdates { get; set; }

    /// <summary>Whether the test connection has the library's internal row-lock seam in addition to the public provider contract.</summary>
    public bool ForwardsRowLocks { get; set; } = true;

    /// <summary>
    /// Whether the callbacks also see the statements on the middle tier's request log (spo_requests); false leaves them out (card P1.F26.24b).
    /// </summary>
    public bool SeesRequestLog { get; set; }

    /// <summary>
    /// Whether a statement started while a row stream of the same connection is still open throws, as PostgreSQL and SQL Server do
    /// (one open reader per connection). SQLite allows it, so this makes the server-free runs catch such a read (card P1.F16.8).
    /// </summary>
    public bool RefuseOverlappingReads { get; set; }

    /// <summary>Runs while the stream is open, immediately before each row is returned.</summary>
    public Action? OnStreamRow { get; set; }

    /// <summary>
    /// Runs in front of every typed read (a row by key, a query of rows, a projection) of a connection that has typed row access, so a test can make a read
    /// fail as a connection would (card P1.F23.5). Not set: nothing runs.
    /// </summary>
    public Action? OnRead { get; set; }

    /// <summary>Reports a query and whether it uses the asynchronous provider method.</summary>
    public Action<SpoQuery, bool>? OnQueryMode { get; set; }

    /// <summary>Lets a connection with typed row access say that its driver has closed it, as one does after a hard cancellation.</summary>
    public Func<bool>? SaysClosed { get; set; }

    public string Name => inner.Name;

    public IReadOnlySet<SpoCapability> Capabilities => inner.Capabilities;

    public int MaxIdentifierLength => inner.MaxIdentifierLength;

    public int MaxParameters => maxParameters ?? inner.MaxParameters;

    public bool HasConnectionSource => inner.HasConnectionSource;

    public ISpoConnection Open() => Wrap(inner.Open());

    public ISpoConnection Open(string connectionString) => Wrap(inner.Open(connectionString));

    // With onRows the connection also has typed row access, so a test sees the batches of the object space and can make one fail (card P1.F6.10).
    private ISpoConnection Wrap(ISpoConnection opened)
    {
        if (!ForwardsRowLocks)
            return new Connection(opened, beforeCommit, afterCommit, onQuery, onBegin, onDispose, onWrite, onSavepoint, onLock) { OnQueryMode = OnQueryMode };
        if (ForwardsUpdates && opened is IUpdateTableConnection tables && opened is IMigrationStateConnection state)
            return new UpdateConnection(opened, tables, state, beforeCommit, afterCommit, onQuery, onBegin, onDispose, onWrite, onSavepoint, onLock) { OnQueryMode = OnQueryMode, SeesRequestLog = SeesRequestLog };
        if (onRows is not null && opened is ISpoRowConnection)
            return new RowConnection(opened, beforeCommit, afterCommit, onQuery, onBegin, onDispose, onWrite, onSavepoint, onLock, onRows) { SaysClosed = SaysClosed, OnQueryMode = OnQueryMode, SeesRequestLog = SeesRequestLog, RefuseOverlappingReads = RefuseOverlappingReads, OnStreamRow = OnStreamRow, OnRead = OnRead };
        if (opened is IRawReadConnection raw)
            return new RawReadConnection(opened, raw, beforeCommit, afterCommit, onQuery, onBegin, onDispose, onWrite, onSavepoint, onLock) { OnQueryMode = OnQueryMode, SeesRequestLog = SeesRequestLog, RefuseOverlappingReads = RefuseOverlappingReads, OnStreamRow = OnStreamRow };
        return new LockedConnection(opened, beforeCommit, afterCommit, onQuery, onBegin, onDispose, onWrite, onSavepoint, onLock) { OnQueryMode = OnQueryMode, SeesRequestLog = SeesRequestLog, RefuseOverlappingReads = RefuseOverlappingReads, OnStreamRow = OnStreamRow };
    }

    private class Connection(ISpoConnection inner, Action? beforeCommit, Action? afterCommit, Action<SpoQuery>? onQuery, Action? onBegin, Action<bool>? onDispose, Action<string>? onWrite, Action<string>? onSavepoint, Action<SpoKeyValue>? onLock) : ISpoConnection
    {
        protected static ISpoTransaction Unwrap(ISpoTransaction transaction) => ((Transaction)transaction).Inner;

        public bool SeesRequestLog { get; init; }

        public bool RefuseOverlappingReads { get; init; }

        public Action? OnStreamRow { get; init; }

        public Action? OnRead { get; init; }

        public Action<SpoQuery, bool>? OnQueryMode { get; init; }

        private int openStreams;

        private void CheckNoOpenStream()
        {
            if (RefuseOverlappingReads && Volatile.Read(ref openStreams) > 0)
                throw new InvalidOperationException("A command is already in progress: a row stream of this connection is still open.");
        }

        public IEnumerable<IReadOnlyList<object?>> Stream(SpoQuery query)
        {
            CheckNoOpenStream();
            if (!IsServerTable(query.Table))
                onQuery?.Invoke(query);
            // The rows are read up front; the stream only reports when the caller is done with it.
            var rows = inner.Query(query);
            return Tracked(rows);
        }

        private IEnumerable<IReadOnlyList<object?>> Tracked(IReadOnlyList<IReadOnlyList<object?>> rows)
        {
            Interlocked.Increment(ref openStreams);
            try
            {
                foreach (var row in rows)
                {
                    OnStreamRow?.Invoke();
                    yield return row;
                }
            }
            finally
            {
                Interlocked.Decrement(ref openStreams);
            }
        }

        public async IAsyncEnumerable<IReadOnlyList<object?>> StreamAsync(SpoQuery query, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            CheckNoOpenStream();
            if (!IsServerTable(query.Table))
                onQuery?.Invoke(query);
            var rows = await inner.QueryAsync(query, cancellationToken).ConfigureAwait(false);
            Interlocked.Increment(ref openStreams);
            try
            {
                foreach (var row in rows)
                {
                    OnStreamRow?.Invoke();
                    yield return row;
                }
            }
            finally
            {
                Interlocked.Decrement(ref openStreams);
            }
        }

        public void EnsureSchema(SchemaModel model, SpoSchemaMode mode) => inner.EnsureSchema(model, mode);

        public Task EnsureSchemaAsync(SchemaModel model, SpoSchemaMode mode, CancellationToken cancellationToken) =>
            inner.EnsureSchemaAsync(model, mode, cancellationToken);

        public ISpoTransaction BeginTransaction()
        {
            onBegin?.Invoke();
            return new Transaction(inner.BeginTransaction(), beforeCommit, afterCommit, onSavepoint);
        }

        public async Task<ISpoTransaction> BeginTransactionAsync(CancellationToken cancellationToken)
        {
            onBegin?.Invoke();
            return new Transaction(await inner.BeginTransactionAsync(cancellationToken), beforeCommit, afterCommit, onSavepoint);
        }

        public ISpoTransaction BeginTransaction(SpoTransactionStart start)
        {
            onBegin?.Invoke();
            return new Transaction(inner.BeginTransaction(start), beforeCommit, afterCommit, onSavepoint);
        }

        public async Task<ISpoTransaction> BeginTransactionAsync(SpoTransactionStart start, CancellationToken cancellationToken)
        {
            onBegin?.Invoke();
            return new Transaction(await inner.BeginTransactionAsync(start, cancellationToken), beforeCommit, afterCommit, onSavepoint);
        }

        // The locked read of GetForUpdate goes to the wrapped provider; the write log names the lock and the table, never the key.
        public IReadOnlyList<object?>? ReadRowLocked(SchemaTable table, SpoKeyValue key, Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode mode, Frelis.SPO.Abstractions.ObjectSpace.SpoLockWait wait)
        {
            onWrite?.Invoke($"lock {mode} {table.Name}");
            onLock?.Invoke(key);
            return ((Frelis.SPO.Core.Data.IRowLockConnection)inner).ReadRowLocked(table, key, mode, wait);
        }

        public Task<IReadOnlyList<object?>?> ReadRowLockedAsync(SchemaTable table, SpoKeyValue key, Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode mode, Frelis.SPO.Abstractions.ObjectSpace.SpoLockWait wait, CancellationToken cancellationToken)
        {
            onWrite?.Invoke($"lock {mode} {table.Name}");
            onLock?.Invoke(key);
            return ((Frelis.SPO.Core.Data.IRowLockConnection)inner).ReadRowLockedAsync(table, key, mode, wait, cancellationToken);
        }

        public IReadOnlyList<object?>? ReadRow(SchemaTable table, SpoKeyValue key)
        {
            CheckNoOpenStream();
            return inner.ReadRow(table, key);
        }

        public Task<IReadOnlyList<object?>?> ReadRowAsync(SchemaTable table, SpoKeyValue key, CancellationToken cancellationToken)
        {
            CheckNoOpenStream();
            return inner.ReadRowAsync(table, key, cancellationToken);
        }

        // The write log names the statement, the table and, for an update, the columns it sets; never a value.
        private void Wrote(string statement, SchemaTable table, IReadOnlyList<SpoColumnValue>? changes = null)
        {
            CheckNoOpenStream();
            if (!IsServerTable(table))
                onWrite?.Invoke(changes is null ? $"{statement} {table.Name}" : $"{statement} {table.Name}: {string.Join(",", changes.Select(c => c.Column))}");
        }

        // Card P1.F26.24b: in remote mode the suite's provider is the test server's, which also reads and writes the request log of the middle tier
        // (spo_requests) around each commit, and opens a connection for each request, with the check of the type table (spo_types) that every open
        // of this wrapper runs (it hides the provider's schema token). Neither is a statement of the suite's model, so the logs leave both out, as
        // KeyRuleTests does for the request log, unless a remote test asks to see the request log.
        private bool IsServerTable(SchemaTable table) =>
            (!SeesRequestLog && table.Name.EndsWith(Frelis.SPO.Core.Schema.RequestTable.Name, StringComparison.Ordinal))
            || table.Name.EndsWith(Frelis.SPO.Core.Schema.TypeTable.Name, StringComparison.Ordinal);

        public IReadOnlyList<object?> Insert(ISpoTransaction transaction, SchemaTable table, IReadOnlyList<object?> values)
        {
            Wrote("insert", table);
            return inner.Insert(Unwrap(transaction), table, values);
        }

        public Task<IReadOnlyList<object?>> InsertAsync(ISpoTransaction transaction, SchemaTable table, IReadOnlyList<object?> values, CancellationToken cancellationToken)
        {
            Wrote("insert", table);
            return inner.InsertAsync(Unwrap(transaction), table, values, cancellationToken);
        }

        public int Update(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, IReadOnlyList<SpoColumnValue> changes, string? versionColumn, long? expectedVersion)
        {
            Wrote("update", table, changes);
            return inner.Update(Unwrap(transaction), table, key, changes, versionColumn, expectedVersion);
        }

        public Task<int> UpdateAsync(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, IReadOnlyList<SpoColumnValue> changes, string? versionColumn, long? expectedVersion, CancellationToken cancellationToken)
        {
            Wrote("update", table, changes);
            return inner.UpdateAsync(Unwrap(transaction), table, key, changes, versionColumn, expectedVersion, cancellationToken);
        }

        public int Delete(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, string? versionColumn = null, long? expectedVersion = null)
        {
            Wrote("delete", table);
            return inner.Delete(Unwrap(transaction), table, key, versionColumn, expectedVersion);
        }

        public Task<int> DeleteAsync(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, string? versionColumn, long? expectedVersion, CancellationToken cancellationToken)
        {
            Wrote("delete", table);
            return inner.DeleteAsync(Unwrap(transaction), table, key, versionColumn, expectedVersion, cancellationToken);
        }

        public long TakeNumbers(ISpoTransaction transaction, SpoNumberRequest request)
        {
            Wrote("number", request.Counters);
            return inner.TakeNumbers(Unwrap(transaction), request);
        }

        public Task<long> TakeNumbersAsync(ISpoTransaction transaction, SpoNumberRequest request, CancellationToken cancellationToken)
        {
            Wrote("number", request.Counters);
            return inner.TakeNumbersAsync(Unwrap(transaction), request, cancellationToken);
        }

        public IReadOnlyList<IReadOnlyList<object?>> Query(SpoQuery query)
        {
            CheckNoOpenStream();
            if (!IsServerTable(query.Table))
                onQuery?.Invoke(query);
            OnQueryMode?.Invoke(query, false);
            return inner.Query(query);
        }

        public Task<IReadOnlyList<IReadOnlyList<object?>>> QueryAsync(SpoQuery query, CancellationToken cancellationToken)
        {
            CheckNoOpenStream();
            if (!IsServerTable(query.Table))
                onQuery?.Invoke(query);
            OnQueryMode?.Invoke(query, true);
            return inner.QueryAsync(query, cancellationToken);
        }

        public long Count(SpoQuery query)
        {
            CheckNoOpenStream();
            return inner.Count(query);
        }

        public Task<long> CountAsync(SpoQuery query, CancellationToken cancellationToken)
        {
            CheckNoOpenStream();
            return inner.CountAsync(query, cancellationToken);
        }

        public object? Aggregate(SpoQuery query, SpoAggregate aggregate, string column) => inner.Aggregate(query, aggregate, column);

        public Task<object?> AggregateAsync(SpoQuery query, SpoAggregate aggregate, string column, CancellationToken cancellationToken) =>
            inner.AggregateAsync(query, aggregate, column, cancellationToken);

        public bool Any(SpoQuery query)
        {
            CheckNoOpenStream();
            return inner.Any(query);
        }

        public Task<bool> AnyAsync(SpoQuery query, CancellationToken cancellationToken)
        {
            CheckNoOpenStream();
            return inner.AnyAsync(query, cancellationToken);
        }

        public void Dispose()
        {
            onDispose?.Invoke(false);
            inner.Dispose();
        }

        public ValueTask DisposeAsync()
        {
            onDispose?.Invoke(true);
            return inner.DisposeAsync();
        }
    }

    // Preserve raw-read capability when the wrapped provider has it, so fault injection can also cover the audit write after a raw read.
    private sealed class LockedConnection(ISpoConnection opened, Action? beforeCommit, Action? afterCommit,
        Action<SpoQuery>? onQuery, Action? onBegin, Action<bool>? onDispose, Action<string>? onWrite, Action<string>? onSavepoint, Action<SpoKeyValue>? onLock)
        : Connection(opened, beforeCommit, afterCommit, onQuery, onBegin, onDispose, onWrite, onSavepoint, onLock), IRowLockConnection;

    private sealed class RawReadConnection(ISpoConnection opened, IRawReadConnection raw, Action? beforeCommit, Action? afterCommit,
        Action<SpoQuery>? onQuery, Action? onBegin, Action<bool>? onDispose, Action<string>? onWrite, Action<string>? onSavepoint, Action<SpoKeyValue>? onLock)
        : Connection(opened, beforeCommit, afterCommit, onQuery, onBegin, onDispose, onWrite, onSavepoint, onLock), IRawReadConnection, IRowLockConnection
    {
        public bool EnforcesReadOnly => raw.EnforcesReadOnly;
        public Task<IReadOnlyList<object?[]>> QueryRawAsync(bool async, IReadOnlyList<RawPart> parts,
            Func<IReadOnlyList<string>, IReadOnlyList<SchemaColumn>> columns, int? maxRows, CancellationToken cancellationToken) =>
            raw.QueryRawAsync(async, parts, columns, maxRows, cancellationToken);
    }

    // Typed row access over the wrapped connection. Writes are reported as "insert", "update" or "delete" with the number of rows of the statement, and a
    // callback may throw to make that statement fail. A provider without batched updates and deletes is given them here, as single-row statements with
    // a row count each, so the object space's batch logic runs against any database.
    private sealed class RowConnection : Connection, Frelis.SPO.Core.Data.ISpoRowConnection, Frelis.SPO.Core.Sql.ISqlDialectProvider, IRowLockConnection, IClosableConnection
    {
        private readonly ISpoConnection wrapped;
        private readonly Action<string, int> onRows;

        public Func<bool>? SaysClosed { get; init; }

        public bool IsClosed => SaysClosed?.Invoke() == true;

        public RowConnection(ISpoConnection opened, Action? beforeCommit, Action? afterCommit, Action<SpoQuery>? onQuery, Action? onBegin,
            Action<bool>? onDispose, Action<string>? onWrite, Action<string>? onSavepoint, Action<SpoKeyValue>? onLock, Action<string, int> onRows)
            : base(opened, beforeCommit, afterCommit, onQuery, onBegin, onDispose, onWrite, onSavepoint, onLock)
        {
            wrapped = opened;
            this.onRows = onRows;
        }

        private Frelis.SPO.Core.Data.ISpoRowConnection Rows => (Frelis.SPO.Core.Data.ISpoRowConnection)wrapped;

        public Frelis.SPO.Core.Sql.ISqlDialect Dialect => ((Frelis.SPO.Core.Sql.ISqlDialectProvider)wrapped).Dialect;

        public int LastSaveCommandCount => Rows.LastSaveCommandCount;

        public bool BatchesWrites => true;

        public Frelis.SPO.Core.Data.SpoRowTable BindRows(SchemaTable table, IReadOnlyList<int> columnSlots) => Rows.BindRows(table, columnSlots);

        public ValueTask<TResult?> ReadRowAsync<TState, TResult>(bool async, Frelis.SPO.Core.Data.SpoRowTable rows, SpoKeyValue key, TState state,
            Func<TState, Frelis.SPO.Abstractions.Data.ISpoRowReader, TResult> read, CancellationToken cancellationToken,
            Frelis.SPO.Core.Sql.StatementCacheEntry? cached = null, SchemaTable? keyed = null)
        {
            OnRead?.Invoke();
            return Rows.ReadRowAsync(async, rows, key, state, read, cancellationToken, cached, keyed);
        }

        public Frelis.SPO.Core.Sql.StatementCacheEntry RenderReadByKey(Frelis.SPO.Core.Data.SpoRowTable rows, SpoKeyValue key, SchemaTable? keyed = null) =>
            Rows.RenderReadByKey(rows, key, keyed);

        public ValueTask QueryAsync(bool async, Frelis.SPO.Core.Data.SpoRowTable rows, SpoQuery query, Action<Frelis.SPO.Abstractions.Data.ISpoRowReader> onRow, CancellationToken cancellationToken)
        {
            OnRead?.Invoke();
            return Rows.QueryAsync(async, rows, query, onRow, cancellationToken);
        }

        public ValueTask QueryProjectionAsync(bool async, SpoQuery query, SchemaColumn?[] columns, int[] ordinals, Action<Frelis.SPO.Abstractions.Data.ISpoRowReader> onRow, CancellationToken cancellationToken)
        {
            OnRead?.Invoke();
            return Rows.QueryProjectionAsync(async, query, columns, ordinals, onRow, cancellationToken);
        }

        public ValueTask InsertAsync(bool async, ISpoTransaction transaction, Frelis.SPO.Core.Data.SpoRowTable rows, Action<Frelis.SPO.Abstractions.Data.ISpoRowWriter> write, CancellationToken cancellationToken)
        {
            onRows("insert", 1);
            return Rows.InsertAsync(async, Unwrap(transaction), rows, write, cancellationToken);
        }

        public ValueTask InsertManyAsync(bool async, ISpoTransaction transaction, Frelis.SPO.Core.Data.SpoRowTable rows, int count,
            Action<Frelis.SPO.Abstractions.Data.ISpoRowWriter, int> write, CancellationToken cancellationToken)
        {
            onRows("insert", count);
            return Rows.InsertManyAsync(async, Unwrap(transaction), rows, count, write, cancellationToken);
        }

        public ValueTask<int> UpdateAsync(bool async, ISpoTransaction transaction, Frelis.SPO.Core.Data.SpoRowTable rows, SpoKeyValue key, IReadOnlyList<int> columns,
            Action<Frelis.SPO.Abstractions.Data.ISpoRowWriter> write, string? versionColumn, long? expectedVersion, SchemaTable? keyed, CancellationToken cancellationToken)
        {
            onRows("update", 1);
            return Rows.UpdateAsync(async, Unwrap(transaction), rows, key, columns, write, versionColumn, expectedVersion, keyed, cancellationToken);
        }

        public async ValueTask UpdateManyAsync(bool async, ISpoTransaction transaction, Frelis.SPO.Core.Data.SpoRowTable rows, SpoKeyValue[] keys, IReadOnlyList<int> columns, int count,
            Action<Frelis.SPO.Abstractions.Data.ISpoRowWriter, int> write, string? versionColumn, long[]? expectedVersions, int[] affected, CancellationToken cancellationToken)
        {
            onRows("update", count);
            for (var i = 0; i < count; i++)
            {
                var index = i;
                affected[i] = await Rows.UpdateAsync(async, Unwrap(transaction), rows, keys[i], columns, writer => write(writer, index), versionColumn,
                    expectedVersions?[i], null, cancellationToken);
            }
        }

        public ValueTask DeleteManyAsync(bool async, ISpoTransaction transaction, Frelis.SPO.Core.Data.SpoRowTable rows, SpoKeyValue[] keys, int count,
            string? versionColumn, long[]? expectedVersions, int[] affected, CancellationToken cancellationToken)
        {
            onRows("delete", count);
            for (var i = 0; i < count; i++)
                affected[i] = wrapped.Delete(Unwrap(transaction), rows.Table, keys[i], versionColumn, expectedVersions?[i]);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class UpdateConnection(ISpoConnection opened, IUpdateTableConnection tables, IMigrationStateConnection state, Action? beforeCommit,
        Action? afterCommit, Action<SpoQuery>? onQuery, Action? onBegin, Action<bool>? onDispose, Action<string>? onWrite, Action<string>? onSavepoint,
        Action<SpoKeyValue>? onLock)
        : Connection(opened, beforeCommit, afterCommit, onQuery, onBegin, onDispose, onWrite, onSavepoint, onLock), IUpdateTableConnection, IMigrationStateConnection, IRowLockConnection
    {
        public bool UpdateTableExists(SchemaTable table) => tables.UpdateTableExists(table);

        public void EnsureUpdateTable(SchemaTable table) => tables.EnsureUpdateTable(table);

        public IDisposable AcquireUpdateLock(SchemaTable table) => tables.AcquireUpdateLock(table);

        public MigrationDatabaseState ReadMigrationState(SchemaModel model) => state.ReadMigrationState(model);
    }

    internal sealed class Transaction(ISpoTransaction inner, Action? beforeCommit, Action? afterCommit, Action<string>? onSavepoint) : ISpoTransaction
    {
        public ISpoTransaction Inner => inner;

        public Frelis.SPO.Abstractions.ObjectSpace.SpoIsolationLevel? Isolation => inner.Isolation;

        public void Commit()
        {
            beforeCommit?.Invoke();
            inner.Commit();
            afterCommit?.Invoke();
        }

        public async Task CommitAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            beforeCommit?.Invoke();
            // Once the commit has started it is not cancelled (D-35); a token cancelled by the fault action is not observed.
            await inner.CommitAsync(CancellationToken.None);
            afterCommit?.Invoke();
        }

        public void Rollback() => inner.Rollback();

        public Task RollbackAsync(CancellationToken cancellationToken) => inner.RollbackAsync(cancellationToken);

        // The savepoint log names the action and the generated name; a test may throw from it to make that action fail.
        public void CreateSavepoint(SpoSavepoint savepoint)
        {
            onSavepoint?.Invoke("create " + savepoint.Name);
            inner.CreateSavepoint(savepoint);
        }

        public Task CreateSavepointAsync(SpoSavepoint savepoint, CancellationToken cancellationToken)
        {
            onSavepoint?.Invoke("create " + savepoint.Name);
            return inner.CreateSavepointAsync(savepoint, cancellationToken);
        }

        public void ReleaseSavepoint(SpoSavepoint savepoint)
        {
            onSavepoint?.Invoke("release " + savepoint.Name);
            inner.ReleaseSavepoint(savepoint);
        }

        public Task ReleaseSavepointAsync(SpoSavepoint savepoint, CancellationToken cancellationToken)
        {
            onSavepoint?.Invoke("release " + savepoint.Name);
            return inner.ReleaseSavepointAsync(savepoint, cancellationToken);
        }

        public void RollbackToSavepoint(SpoSavepoint savepoint)
        {
            onSavepoint?.Invoke("rollback " + savepoint.Name);
            inner.RollbackToSavepoint(savepoint);
        }

        public Task RollbackToSavepointAsync(SpoSavepoint savepoint, CancellationToken cancellationToken)
        {
            onSavepoint?.Invoke("rollback " + savepoint.Name);
            return inner.RollbackToSavepointAsync(savepoint, cancellationToken);
        }

        public void Dispose() => inner.Dispose();

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
