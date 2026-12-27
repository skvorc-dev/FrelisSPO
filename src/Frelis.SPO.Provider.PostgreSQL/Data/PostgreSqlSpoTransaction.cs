using Npgsql;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Provider.PostgreSQL.Data;

/// <summary>A PostgreSQL transaction; disposing it without a commit rolls it back.</summary>
/// <remarks>
/// On the application's own transaction (CONN-01) it is a savepoint: commit releases it and leaves the application's transaction open, and
/// disposing without a commit rolls back to it. That also clears the aborted state a failed statement leaves in the application's transaction.
/// Row commands prepared during the save live here and are disposed when the transaction ends (P1.F6a.2).
/// </remarks>
internal sealed partial class PostgreSqlSpoTransaction(NpgsqlTransaction inner, PostgreSqlSpoConnection owner, SpoSavepoint? own = null) : ISpoTransaction
{
    private static readonly Frelis.SPO.Core.Sql.ISqlDialect Sql = Frelis.SPO.Provider.PostgreSQL.Sql.PostgreSqlDialect.Instance;
    private readonly bool savepoint = own is not null;
    private bool completed;
    private Dictionary<PostgreSqlRowTable, PostgreSqlPreparedInsert>? _inserts;
    private PostgreSqlRowTable? _lastInsertTable;
    private PostgreSqlPreparedInsert? _lastInsert;
    private Dictionary<PostgreSqlRowUpdatePlan, PostgreSqlPreparedUpdate>? _updates;
    private PostgreSqlRowTable? _lastUpdateTable;
    private SpoRowUpdateKey _lastUpdateKey;
    private PostgreSqlPreparedUpdate? _lastUpdate;

    public NpgsqlTransaction Inner { get; } = inner;

    /// <summary>
    /// On the application's transaction: the <c>lock_timeout</c> it had before a block set its own, put back when the block's
    /// savepoint is released (D-86); null when nothing was set.
    /// </summary>
    internal string? LockTimeoutToRestore { get; set; }

    internal bool AuditPurgeEnabled { get; set; }

    /// <summary>The level the transaction was begun with; null for the database's default and on the application's transaction.</summary>
    public Frelis.SPO.Abstractions.ObjectSpace.SpoIsolationLevel? Isolation { get; init; }

    /// <summary>The number of row commands created in this transaction (P1.F6a.2).</summary>
    internal int PreparedCommandCount { get; private set; }

    public static async Task<PostgreSqlSpoTransaction> BeginSavepointAsync(NpgsqlTransaction applicationTransaction, PostgreSqlSpoConnection owner, bool async, CancellationToken cancellationToken)
    {
        var own = owner.NextOwnSavepoint();
        await Run(applicationTransaction, Sql.CreateSavepoint(own), async, cancellationToken);
        return new PostgreSqlSpoTransaction(applicationTransaction, owner, own);
    }

    internal PostgreSqlPreparedInsert GetInsert(PostgreSqlRowTable table)
    {
        if (_lastInsert is not null && ReferenceEquals(_lastInsertTable, table))
            return _lastInsert;

        if (_inserts is null || !_inserts.TryGetValue(table, out var prepared))
        {
            var command = owner.RowCommand(Inner, table.InsertText);
            var writer = new PostgreSqlRowWriter(command, table.Binding);
            PreparedCommandCount++;
            owner.LastSaveCommandCount++;
            prepared = new PostgreSqlPreparedInsert(command, writer);
            (_inserts ??= new(ReferenceEqualityComparer.Instance))[table] = prepared;
        }
        _lastInsertTable = table;
        _lastInsert = prepared;
        return prepared;
    }

    internal PostgreSqlPreparedUpdate GetUpdate(PostgreSqlRowTable table, IReadOnlyList<int> columns, SchemaColumn? versionColumn, SchemaTable? keyed = null)
    {
        var key = new SpoRowUpdateKey(new SpoColumnMask(columns), versionColumn?.Name, SpoRowUpdateKey.CompaniesOf(keyed));
        if (_lastUpdate is not null && ReferenceEquals(_lastUpdateTable, table) && _lastUpdateKey.Equals(key))
            return _lastUpdate;

        var plan = table.UpdatePlan(key, columns, versionColumn, keyed);
        if (_updates is null || !_updates.TryGetValue(plan, out var prepared))
        {
            var command = owner.RowCommand(Inner, plan.Text);
            var writer = new PostgreSqlRowWriter(command, plan.Binding);
            // The key's parameters, then the company condition's (card P1.F6.3): the active companies (one array), typed by their value as the boxed
            // statement's, set on each use.
            var keyParameters = new NpgsqlParameter[table.PrimaryKeyColumns.Length + plan.CompanyParameters.Length];
            for (var i = 0; i < table.PrimaryKeyColumns.Length; i++)
            {
                var parameter = table.PrimaryKeyColumns[i].ExistingStorage is { } storage
                    ? new NpgsqlParameter(plan.KeyParameters[i], PostgreSqlExistingParameter.TypeOf(storage))
                    : new NpgsqlParameter { ParameterName = plan.KeyParameters[i] };
                command.Parameters.Add(parameter);
                ParameterField.Bind(parameter, table.PrimaryKeyColumns[i]);
                keyParameters[i] = parameter;
            }
            NpgsqlParameter? versionParameter = null;
            if (plan.VersionParameter is { } vpName)
            {
                versionParameter = new NpgsqlParameter { ParameterName = vpName };
                command.Parameters.Add(versionParameter);
                if (plan.VersionColumn is { } linkedVersion)
                    ParameterField.Bind(versionParameter, linkedVersion);
            }
            for (var i = 0; i < plan.CompanyParameters.Length; i++)
            {
                var parameter = new NpgsqlParameter { ParameterName = plan.CompanyParameters[i] };
                command.Parameters.Add(parameter);
                keyParameters[table.PrimaryKeyColumns.Length + i] = parameter;
            }
            PreparedCommandCount++;
            owner.LastSaveCommandCount++;
            prepared = new PostgreSqlPreparedUpdate(command, writer, keyParameters, versionParameter);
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
        try
        {
            if (savepoint)
            {
                // A rollback restores transaction-local settings. Releasing a savepoint keeps them.
                if (AuditPurgeEnabled)
                    await Run(Inner, "SET LOCAL spo.audit_purge = 'off'", async, cancellationToken);
                // Releasing keeps what was done behind the savepoint, the block's lock wait included: the application's own value first.
                if (LockTimeoutToRestore is { } previous)
                    await RestoreLockTimeout(previous, async, cancellationToken);
                await Run(Inner, Sql.ReleaseSavepoint(own!.Value)!, async, cancellationToken); // Safe: savepoint mode has its own savepoint, and PostgreSQL has a release statement.
            }
            else if (async)
                await Inner.CommitAsync(cancellationToken);
            else
                Inner.Commit();
            completed = true;
            owner.TransactionEnded(this);
        }
        finally
        {
            DisposeCommands();
        }
    }

    // The value is text the server gave (for example "5s"), so it goes back as a parameter, never as SQL text.
    private async Task RestoreLockTimeout(string previous, bool async, CancellationToken cancellationToken)
    {
        var command = Inner.Connection!.CreateCommand(); // Safe: the application's transaction is open while the block's savepoint is.
        try
        {
            command.Transaction = Inner;
            command.CommandText = "SELECT set_config('lock_timeout', @p0, true)";
            command.Parameters.Add(new NpgsqlParameter("@p0", previous));
            if (async)
                await command.ExecuteScalarAsync(cancellationToken);
            else
                command.ExecuteScalar();
        }
        finally
        {
            if (async)
                await command.DisposeAsync();
            else
                command.Dispose();
        }
    }

    public void Rollback() => RollbackCore(async: false, default).GetAwaiter().GetResult();

    public Task RollbackAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return RollbackCore(async: true, cancellationToken);
    }

    private async Task RollbackCore(bool async, CancellationToken cancellationToken)
    {
        try
        {
            if (savepoint)
                await UndoOwnSavepoint(async, cancellationToken);
            else if (async)
                await Inner.RollbackAsync(cancellationToken);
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

    // D-86: savepoints inside this transaction, for a commit inside a block and a block inside a block. The names are generated.
    public void CreateSavepoint(SpoSavepoint savepoint) => Run(Inner, Sql.CreateSavepoint(savepoint), async: false, default).GetAwaiter().GetResult();

    public Task CreateSavepointAsync(SpoSavepoint savepoint, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Run(Inner, Sql.CreateSavepoint(savepoint), async: true, cancellationToken);
    }

    // Safe below: PostgreSQL has a release statement.
    public void ReleaseSavepoint(SpoSavepoint savepoint) => Run(Inner, Sql.ReleaseSavepoint(savepoint)!, async: false, default).GetAwaiter().GetResult();

    public Task ReleaseSavepointAsync(SpoSavepoint savepoint, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Run(Inner, Sql.ReleaseSavepoint(savepoint)!, async: true, cancellationToken);
    }

    public void RollbackToSavepoint(SpoSavepoint savepoint) => RollbackToSavepointCore(savepoint, async: false, default).GetAwaiter().GetResult();

    public Task RollbackToSavepointAsync(SpoSavepoint savepoint, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return RollbackToSavepointCore(savepoint, async: true, cancellationToken);
    }

    // The rollback also clears the aborted state a failed statement left; ROLLBACK TO keeps the savepoint, the release ends it.
    private async Task RollbackToSavepointCore(SpoSavepoint savepoint, bool async, CancellationToken cancellationToken)
    {
        await Run(Inner, Sql.RollbackToSavepoint(savepoint), async, cancellationToken);
        await Run(Inner, Sql.ReleaseSavepoint(savepoint)!, async, cancellationToken);
    }

    public void Dispose() => DisposeCore(async: false).GetAwaiter().GetResult();

    public async ValueTask DisposeAsync() => await DisposeCore(async: true);

    private async Task DisposeCore(bool async)
    {
        try
        {
            if (savepoint)
            {
                if (!completed)
                    await UndoOwnSavepoint(async, default);
            }
            else if (async)
                await Inner.DisposeAsync();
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

    // If the application already ended its transaction there is nothing left to undo.
    private async Task UndoOwnSavepoint(bool async, CancellationToken cancellationToken)
    {
        try
        {
            await RollbackToSavepointCore(own!.Value, async, cancellationToken); // Safe: only called in savepoint mode.
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException)
        {
        }
    }

    private static async Task Run(NpgsqlTransaction transaction, string sql, bool async, CancellationToken cancellationToken)
    {
        var command = transaction.Connection!.CreateCommand();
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

internal sealed record PostgreSqlPreparedInsert(NpgsqlCommand Command, PostgreSqlRowWriter Writer);

internal sealed record PostgreSqlPreparedUpdate(
    NpgsqlCommand Command,
    PostgreSqlRowWriter Writer,
    NpgsqlParameter[] KeyParameters,
    NpgsqlParameter? VersionParameter);
