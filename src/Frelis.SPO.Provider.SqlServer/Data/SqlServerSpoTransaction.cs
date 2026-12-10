using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SqlServer.Schema;

namespace Frelis.SPO.Provider.SqlServer.Data;

/// <summary>A SQL Server transaction; disposing it without a commit rolls it back.</summary>
/// <remarks>
/// On the application's own transaction (CONN-01) it is a savepoint: commit keeps what was written and leaves the application's
/// transaction open (SQL Server has no statement that releases a savepoint), and disposing without a commit rolls back to it.
/// A transaction that SQL Server has doomed cannot roll back to a savepoint; that case is handled with the error map (step F12b).
/// </remarks>
internal sealed partial class SqlServerSpoTransaction(SqlTransaction inner, SqlServerSpoConnection owner, SpoSavepoint? own = null) : ISpoTransaction
{
    private readonly bool savepoint = own is not null;
    private bool completed;
    private Dictionary<SqlServerRowTable, SqlServerPreparedInsert>? _inserts;
    private SqlServerRowTable? _lastInsertTable;
    private SqlServerPreparedInsert? _lastInsert;
    private Dictionary<SqlServerRowUpdatePlan, SqlServerPreparedUpdate>? _updates;
    private SqlServerRowTable? _lastUpdateTable;
    private SpoRowUpdateKey _lastUpdateKey;
    private SqlServerPreparedUpdate? _lastUpdate;


    public SqlTransaction Inner { get; } = inner;

    /// <summary>The level the transaction was begun with; null on the application's transaction.</summary>
    public Frelis.SPO.Abstractions.ObjectSpace.SpoIsolationLevel? Isolation { get; init; }

    /// <summary>
    /// The session's <c>LOCK_TIMEOUT</c> from before a transaction block set its own (-1 is "wait for ever"); put back when the
    /// transaction or, on the application's transaction, the block's savepoint ends (D-86). Null when nothing was set.
    /// </summary>
    internal int? LockTimeoutToRestore { get; set; }

    /// <summary>The audit guard was opened for a purge; the session value is cleared when the transaction or its savepoint ends (D-92).</summary>
    internal bool AuditPurgeEnabled { get; set; }

    // SQL Server keeps the level of a transaction for the session after the transaction has ended: later statements outside a
    // transaction would run at it. A transaction that asked for more than read committed therefore sets the session back.
    private bool NeedsIsolationReset => !savepoint && Isolation is not (null or Frelis.SPO.Abstractions.ObjectSpace.SpoIsolationLevel.ReadCommitted);

    // LOCK_TIMEOUT is a setting of the session too, not of the transaction: neither a commit nor a rollback puts it back.
    private bool NeedsSessionReset => NeedsIsolationReset || LockTimeoutToRestore is not null || AuditPurgeEnabled;

    // The outcome of the transaction is decided by now, so a failure here must not change it: the next transaction sets its own
    // level and its own lock wait.
    private async Task ResetSession(bool async)
    {
        var text = NeedsIsolationReset ? "SET TRANSACTION ISOLATION LEVEL READ COMMITTED" : null;
        if (LockTimeoutToRestore is { } previous)
        {
            // An integer the server gave, rendered with the invariant culture.
            var lockTimeout = "SET LOCK_TIMEOUT " + previous.ToString(System.Globalization.CultureInfo.InvariantCulture);
            text = text is null ? lockTimeout : text + "; " + lockTimeout;
            LockTimeoutToRestore = null;
        }
        if (AuditPurgeEnabled)
        {
            text = text is null ? SqlServerAuditGuard.DisablePurge : text + "; " + SqlServerAuditGuard.DisablePurge;
            AuditPurgeEnabled = false;
        }
        if (text is null)
            return;
        try
        {
            var command = owner.Connection.CreateCommand();
            try
            {
                // On the application's transaction, while it is still open, a command must name it.
                command.Transaction = savepoint && Inner.Connection is not null ? Inner : null;
                command.CommandText = text;
                if (async)
                    await command.ExecuteNonQueryAsync(CancellationToken.None);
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
        catch (Exception ex) when (ex is SqlException or InvalidOperationException)
        {
        }
    }

    public static async Task<SqlServerSpoTransaction> BeginSavepointAsync(SqlTransaction applicationTransaction, SqlServerSpoConnection owner, bool async, CancellationToken cancellationToken)
    {
        var own = owner.NextOwnSavepoint();
        await Run(applicationTransaction, owner.Dialect.CreateSavepoint(own), async, cancellationToken);
        return new SqlServerSpoTransaction(applicationTransaction, owner, own);
    }

    /// <summary>The number of row commands created in this transaction (P1.F6a.2).</summary>
    internal int PreparedCommandCount { get; private set; }

    internal SqlServerPreparedInsert GetInsert(SqlServerRowTable table)
    {
        if (_lastInsert is not null && ReferenceEquals(_lastInsertTable, table))
            return _lastInsert;

        if (_inserts is null || !_inserts.TryGetValue(table, out var prepared))
        {
            var command = owner.RowCommand(Inner, table.InsertText);
            var writer = new SqlServerRowWriter(command, table.Binding);
            PreparedCommandCount++;
            owner.LastSaveCommandCount++;
            prepared = new SqlServerPreparedInsert(command, writer);
            (_inserts ??= new(ReferenceEqualityComparer.Instance))[table] = prepared;
        }
        _lastInsertTable = table;
        _lastInsert = prepared;
        return prepared;
    }

    internal SqlServerPreparedUpdate GetUpdate(SqlServerRowTable table, IReadOnlyList<int> columns, SchemaColumn? versionColumn, SchemaTable? keyed = null)
    {
        var key = new SpoRowUpdateKey(new SpoColumnMask(columns), versionColumn?.Name, SpoRowUpdateKey.CompaniesOf(keyed));
        if (_lastUpdate is not null && ReferenceEquals(_lastUpdateTable, table) && _lastUpdateKey.Equals(key))
            return _lastUpdate;

        var plan = table.UpdatePlan(key, columns, versionColumn, keyed);
        if (_updates is null || !_updates.TryGetValue(plan, out var prepared))
        {
            var command = owner.RowCommand(Inner, plan.Text);
            var writer = new SqlServerRowWriter(command, plan.Binding);
            // The key's parameters, then the company condition's (card P1.F6.3): the active companies, uniqueidentifier as in the boxed statement,
            // set on each use.
            var keyParameters = new SqlParameter[table.PrimaryKeyColumns.Length + plan.CompanyParameters.Length];
            for (var i = 0; i < table.PrimaryKeyColumns.Length; i++)
            {
                var keyColumn = table.PrimaryKeyColumns[i];
                var parameter = keyColumn.ExistingStorage is not null ? SqlServerParameters.Create(plan.KeyParameters[i], keyColumn, 0)
                    : new SqlParameter { ParameterName = plan.KeyParameters[i] };
                command.Parameters.Add(parameter);
                ParameterField.Bind(parameter, table.PrimaryKeyColumns[i]);
                keyParameters[i] = parameter;
            }
            SqlParameter? versionParameter = null;
            if (plan.VersionParameter is { } vpName)
            {
                versionParameter = new SqlParameter { ParameterName = vpName };
                command.Parameters.Add(versionParameter);
                if (plan.VersionColumn is { } linkedVersion)
                    ParameterField.Bind(versionParameter, linkedVersion);
            }
            for (var i = 0; i < plan.CompanyParameters.Length; i++)
            {
                var parameter = new SqlParameter { ParameterName = plan.CompanyParameters[i], SqlDbType = System.Data.SqlDbType.UniqueIdentifier };
                command.Parameters.Add(parameter);
                keyParameters[table.PrimaryKeyColumns.Length + i] = parameter;
            }
            PreparedCommandCount++;
            owner.LastSaveCommandCount++;
            prepared = new SqlServerPreparedUpdate(command, writer, keyParameters, versionParameter);
            (_updates ??= new(ReferenceEqualityComparer.Instance))[plan] = prepared;
        }
        _lastUpdateTable = table;
        _lastUpdateKey = key;
        _lastUpdate = prepared;
        return prepared;
    }

    public void Commit() => CommitCore(async: false, default).GetAwaiter().GetResult();

    public Task CommitAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return CommitCore(async: true, cancellationToken);
    }

    private async Task CommitCore(bool async, CancellationToken cancellationToken)
    {
        // A savepoint needs no statement to keep its work: the application's commit decides.
        if (!savepoint)
        {
            if (async)
                await Inner.CommitAsync(cancellationToken);
            else
                Inner.Commit();
        }
        if (NeedsSessionReset)
            await ResetSession(async);
        completed = true;
        owner.TransactionEnded(this);
        DisposeCommands();
    }

    public void Rollback() => RollbackCore(async: false, default).GetAwaiter().GetResult();

    public Task RollbackAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return RollbackCore(async: true, cancellationToken);
    }

    private async Task RollbackCore(bool async, CancellationToken cancellationToken)
    {
        if (savepoint)
            await UndoOwnSavepoint(async, cancellationToken);
        else if (Inner.Connection is not null)
        {
            try
            {
                if (async)
                    await Inner.RollbackAsync(cancellationToken);
                else
                    Inner.Rollback();
            }
            catch (Exception ex) when (ex is SqlException or InvalidOperationException && Inner.Connection is null)
            {
            }
        }
        if (NeedsSessionReset)
            await ResetSession(async);
        completed = true;
        owner.TransactionEnded(this);
        DisposeCommands();
    }

    // D-86: savepoints inside this transaction, for a commit inside a block and a block inside a block. The names are generated.
    public void CreateSavepoint(SpoSavepoint savepoint) => Run(Inner, owner.Dialect.CreateSavepoint(savepoint), async: false, default).GetAwaiter().GetResult();

    public Task CreateSavepointAsync(SpoSavepoint savepoint, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Run(Inner, owner.Dialect.CreateSavepoint(savepoint), async: true, cancellationToken);
    }

    // SQL Server has no statement that releases a savepoint: its work stays until the transaction ends or an outer rollback takes it.
    public void ReleaseSavepoint(SpoSavepoint savepoint)
    {
    }

    public Task ReleaseSavepointAsync(SpoSavepoint savepoint, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    public void RollbackToSavepoint(SpoSavepoint savepoint) => RollbackToSavepointCore(savepoint, async: false, default).GetAwaiter().GetResult();

    public Task RollbackToSavepointAsync(SpoSavepoint savepoint, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return RollbackToSavepointCore(savepoint, async: true, cancellationToken);
    }

    private async Task RollbackToSavepointCore(SpoSavepoint target, bool async, CancellationToken cancellationToken)
    {
        // A doomed transaction (XACT_STATE() = -1), an ended transaction (0) or an invalidated SqlTransaction (Connection is null)
        // cannot roll back to a savepoint and must fail the block instead of continuing.
        if (!await IsUsableAsync(async, cancellationToken))
            throw new InvalidOperationException(Resources.SqlServerMessages.TransactionDoomed);
        await Run(Inner, owner.Dialect.RollbackToSavepoint(target), async, cancellationToken);
    }

    /// <summary>
    /// Reads whether this SQL Server transaction can still continue (<c>Inner.Connection is not null</c> and <c>XACT_STATE() = 1</c>).
    /// </summary>
    internal async Task<bool> IsUsableAsync(bool async, CancellationToken cancellationToken)
    {
        if (Inner.Connection is not { } connection || connection.State != System.Data.ConnectionState.Open)
            return false;
        try
        {
            var command = connection.CreateCommand();
            try
            {
                command.Transaction = Inner;
                command.CommandText = "SELECT XACT_STATE()";
                var state = async ? await command.ExecuteScalarAsync(cancellationToken) : command.ExecuteScalar();
                return Convert.ToInt32(state, System.Globalization.CultureInfo.InvariantCulture) == 1;
            }
            finally
            {
                if (async)
                    await command.DisposeAsync();
                else
                    command.Dispose();
            }
        }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException)
        {
            return false;
        }
    }

    public void Dispose() => DisposeCore(async: false).GetAwaiter().GetResult();

    public async ValueTask DisposeAsync() => await DisposeCore(async: true);

    private async Task DisposeCore(bool async)
    {
        // Not completed: disposing rolls back, and the session's level and lock wait are still the transaction's.
        var reset = NeedsSessionReset && !completed;
        if (savepoint)
        {
            if (!completed)
                await UndoOwnSavepoint(async, default);
        }
        else if (async)
            await Inner.DisposeAsync();
        else
            Inner.Dispose();
        if (reset)
            await ResetSession(async);
        completed = true;
        owner.TransactionEnded(this);
        DisposeCommands();
    }

    private void DisposeCommands()
    {
        DisposeInsertBatches();
        _lastInsertTable = null;
        _lastInsert = null;
        _lastUpdateTable = null;
        _lastUpdate = null;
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

    // If the application already ended or doomed its transaction there is nothing usable left to roll back to a savepoint.
    private async Task UndoOwnSavepoint(bool async, CancellationToken cancellationToken)
    {
        try
        {
            if (await IsUsableAsync(async, cancellationToken))
                await Run(Inner, owner.Dialect.RollbackToSavepoint(own!.Value), async, cancellationToken); // Safe: only called in savepoint mode.
        }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException)
        {
        }
    }

    private static async Task Run(SqlTransaction transaction, string sql, bool async, CancellationToken cancellationToken)
    {
        // Safe: a transaction that is still usable has its connection; a finished one throws InvalidOperationException below.
        var command = (transaction.Connection ?? throw new InvalidOperationException()).CreateCommand();
        try
        {
            command.Transaction = transaction;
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
}

internal sealed record SqlServerPreparedInsert(SqlCommand Command, SqlServerRowWriter Writer);

internal sealed record SqlServerPreparedUpdate(
    SqlCommand Command,
    SqlServerRowWriter Writer,
    SqlParameter[] KeyParameters,
    SqlParameter? VersionParameter);
