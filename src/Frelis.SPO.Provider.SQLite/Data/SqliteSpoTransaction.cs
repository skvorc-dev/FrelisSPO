using Microsoft.Data.Sqlite;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Provider.SQLite.Data;

/// <summary>A SQLite transaction; disposing it without a commit rolls it back.</summary>
/// <remarks>
/// SQLite has no truly asynchronous I/O in the driver, so the async members check cancellation and then run the same code.
/// On the application's own transaction (CONN-01) it is a savepoint: commit releases it and leaves the application's transaction open,
/// and disposing without a commit rolls back to it, so a failed save leaves nothing behind while the application's other work stays.
/// Row commands prepared during the save live here and are disposed when the transaction ends (P1.F6a.2).
/// </remarks>
internal sealed partial class SqliteSpoTransaction(SqliteTransaction inner, SqliteSpoConnection owner, SpoSavepoint? own = null) : ISpoTransaction
{
    private static readonly Frelis.SPO.Core.Sql.ISqlDialect Sql = Frelis.SPO.Provider.SQLite.Sql.SqliteDialect.Instance;
    private readonly bool savepoint = own is not null;
    private bool completed;
    private Dictionary<SqliteRowTable, SqlitePreparedInsert>? _inserts;
    private SqliteRowTable? _lastInsertTable;
    private SqlitePreparedInsert? _lastInsert;
    private Dictionary<SqliteRowUpdatePlan, SqlitePreparedUpdate>? _updates;
    private SqliteRowTable? _lastUpdateTable;
    private SpoRowUpdateKey _lastUpdateKey;
    private SqlitePreparedUpdate? _lastUpdate;

    public SqliteTransaction Inner { get; } = inner;

    // SQLite has one writer at a time: its own transactions are serializable. The application's transaction is not asked.
    public Frelis.SPO.Abstractions.ObjectSpace.SpoIsolationLevel? Isolation => savepoint ? null : Frelis.SPO.Abstractions.ObjectSpace.SpoIsolationLevel.Serializable;

    /// <summary>The number of row commands created in this transaction (P1.F6a.2).</summary>
    internal int PreparedCommandCount { get; private set; }

    public static SqliteSpoTransaction BeginSavepoint(SqliteTransaction applicationTransaction, SqliteSpoConnection owner)
    {
        var own = owner.NextOwnSavepoint();
        Run(applicationTransaction, Sql.CreateSavepoint(own));
        return new SqliteSpoTransaction(applicationTransaction, owner, own);
    }

    internal SqlitePreparedInsert GetInsert(SqliteRowTable table)
    {
        if (_lastInsert is not null && ReferenceEquals(_lastInsertTable, table))
            return _lastInsert;

        _inserts ??= owner.Pooled?.Inserts ?? new(ReferenceEqualityComparer.Instance);
        if (_inserts.TryGetValue(table, out var prepared))
        {
            prepared.Command.Transaction = Inner;
        }
        else
        {
            var command = owner.RowCommand(Inner, table.InsertText);
            var writer = new SqliteRowWriter(command, table.Binding);
            PreparedCommandCount++;
            owner.LastSaveCommandCount++;
            prepared = new SqlitePreparedInsert(command, writer);
            _inserts[table] = prepared;
        }
        _lastInsertTable = table;
        _lastInsert = prepared;
        return prepared;
    }

    internal SqlitePreparedUpdate GetUpdate(SqliteRowTable table, IReadOnlyList<int> columns, SchemaColumn? versionColumn, SchemaTable? keyed = null)
    {
        var key = new SpoRowUpdateKey(new SpoColumnMask(columns), versionColumn?.Name, SpoRowUpdateKey.CompaniesOf(keyed));
        if (_lastUpdate is not null && ReferenceEquals(_lastUpdateTable, table) && _lastUpdateKey.Equals(key))
            return _lastUpdate;

        var plan = table.UpdatePlan(key, columns, versionColumn, keyed);
        _updates ??= owner.Pooled?.Updates ?? new(ReferenceEqualityComparer.Instance);
        if (_updates.TryGetValue(plan, out var prepared))
        {
            prepared.Command.Transaction = Inner;
        }
        else
        {
            var command = owner.RowCommand(Inner, plan.Text);
            var writer = new SqliteRowWriter(command, plan.Binding);
            // The key's parameters, then the company condition's (card P1.F6.3): the active companies, typed by their values, set on each use.
            var keyParameters = new SqliteParameter[table.PrimaryKeyColumns.Length + plan.CompanyParameters.Length];
            for (var i = 0; i < table.PrimaryKeyColumns.Length; i++)
            {
                var parameter = command.CreateParameter();
                parameter.ParameterName = plan.KeyParameters[i];
                parameter.SqliteType = SqliteRowWriter.TypeOf(table.PrimaryKeyColumns[i]);
                command.Parameters.Add(parameter);
                ParameterField.Bind(parameter, table.PrimaryKeyColumns[i]);
                keyParameters[i] = parameter;
            }
            SqliteParameter? versionParameter = null;
            if (plan.VersionColumn is { } vc && plan.VersionParameter is { } vpName)
            {
                versionParameter = command.CreateParameter();
                versionParameter.ParameterName = vpName;
                versionParameter.SqliteType = SqliteRowWriter.TypeOf(vc);
                command.Parameters.Add(versionParameter);
                if (plan.VersionColumn is { } linkedVersion)
                    ParameterField.Bind(versionParameter, linkedVersion);
            }
            for (var i = 0; i < plan.CompanyParameters.Length; i++)
            {
                var parameter = command.CreateParameter();
                parameter.ParameterName = plan.CompanyParameters[i];
                command.Parameters.Add(parameter);
                keyParameters[table.PrimaryKeyColumns.Length + i] = parameter;
            }
            PreparedCommandCount++;
            owner.LastSaveCommandCount++;
            prepared = new SqlitePreparedUpdate(command, writer, keyParameters, versionParameter);
            _updates[plan] = prepared;
        }
        _lastUpdateTable = table;
        _lastUpdateKey = key;
        _lastUpdate = prepared;
        return prepared;
    }

    public void Commit()
    {
        try
        {
            owner.CommitHooks?.BeforeCommit?.Invoke();
            if (savepoint)
                Run(Inner, Sql.ReleaseSavepoint(own!.Value)!); // Safe: savepoint mode has its own savepoint, and SQLite has a release statement.
            else
                Inner.Commit();
            completed = true;
            owner.TransactionEnded(this);
            owner.CommitHooks?.AfterCommit?.Invoke();
        }
        finally
        {
            DisposeCommands();
        }
    }

    public Task CommitAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Commit();
        return Task.CompletedTask;
    }

    public void Rollback()
    {
        try
        {
            if (savepoint)
                UndoOwnSavepoint();
            else
                Inner.Rollback();
            completed = true;
            owner.TransactionEnded(this);
        }
        finally
        {
            DisposeCommands();
        }
    }

    public Task RollbackAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Rollback();
        return Task.CompletedTask;
    }

    // D-86: savepoints inside this transaction, for a commit inside a block and a block inside a block. The names are generated.
    public void CreateSavepoint(SpoSavepoint savepoint) => Run(Inner, Sql.CreateSavepoint(savepoint));

    public Task CreateSavepointAsync(SpoSavepoint savepoint, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CreateSavepoint(savepoint);
        return Task.CompletedTask;
    }

    public void ReleaseSavepoint(SpoSavepoint savepoint) => Run(Inner, Sql.ReleaseSavepoint(savepoint)!); // Safe: SQLite has a release statement.

    public Task ReleaseSavepointAsync(SpoSavepoint savepoint, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ReleaseSavepoint(savepoint);
        return Task.CompletedTask;
    }

    // ROLLBACK TO keeps the savepoint on the stack; the release takes it off.
    public void RollbackToSavepoint(SpoSavepoint savepoint)
    {
        Run(Inner, Sql.RollbackToSavepoint(savepoint));
        Run(Inner, Sql.ReleaseSavepoint(savepoint)!); // Safe: SQLite has a release statement.
    }

    public Task RollbackToSavepointAsync(SpoSavepoint savepoint, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RollbackToSavepoint(savepoint);
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        try
        {
            if (savepoint)
            {
                if (!completed)
                    UndoOwnSavepoint();
            }
            else
                Inner.Dispose();
            completed = true;
            owner.TransactionEnded(this);
        }
        finally
        {
            DisposeCommands();
        }
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    private void DisposeCommands()
    {
        _lastInsertTable = null;
        _lastInsert = null;
        _lastUpdateTable = null;
        _lastUpdate = null;
        if (owner.Pooled is { } pooled)
        {
            // The row commands stay prepared on the pooled connection for the next transaction (audit finding 6).
            _inserts = null;
            _updates = null;
            _insertBatches = null;
            pooled.EndRowCommands();
            return;
        }
        DisposeInsertBatches();
        if (_inserts is not null)
        {
            foreach (var entry in _inserts.Values)
                entry.Command.Dispose();
            _inserts.Clear();
        }
        if (_updates is not null)
        {
            foreach (var entry in _updates.Values)
                entry.Command.Dispose();
            _updates.Clear();
        }
    }

    // If the application already ended its transaction there is nothing left to undo.
    private void UndoOwnSavepoint()
    {
        try
        {
            RollbackToSavepoint(own!.Value); // Safe: only called in savepoint mode.
        }
        catch (Exception ex) when (ex is SqliteException or InvalidOperationException)
        {
        }
    }

    private static void Run(SqliteTransaction transaction, string sql)
    {
        using var command = transaction.Connection!.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}

internal sealed record SqlitePreparedInsert(SqliteCommand Command, SqliteRowWriter Writer);

internal sealed record SqlitePreparedUpdate(
    SqliteCommand Command,
    SqliteRowWriter Writer,
    SqliteParameter[] KeyParameters,
    SqliteParameter? VersionParameter);
