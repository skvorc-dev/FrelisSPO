using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Provider.SQLite;

namespace ProviderAdapter;

// Deliberately forwards only public provider contracts, including the connection and transaction.
public sealed class ContractProvider : ISpoProvider
{
    private readonly ISpoProvider sqlite = new SqliteProvider();

    public string Name => "ContractSQLite";
    public IReadOnlySet<SpoCapability> Capabilities { get; } = new HashSet<SpoCapability>
    {
        SpoCapability.AtomicSaveChanges, SpoCapability.Savepoints,
    };
    public int MaxIdentifierLength => sqlite.MaxIdentifierLength;
    public int MaxParameters => sqlite.MaxParameters;

    public ISpoConnection Open(string connectionString) => new Connection(sqlite.Open(connectionString));

    private sealed class Connection(ISpoConnection inner) : ISpoConnection
    {
        public void EnsureSchema(SchemaModel model, SpoSchemaMode mode) => inner.EnsureSchema(model, mode);
        public Task EnsureSchemaAsync(SchemaModel model, SpoSchemaMode mode, CancellationToken token) =>
            inner.EnsureSchemaAsync(model, mode, token);
        public ISpoTransaction BeginTransaction() => new Transaction(inner.BeginTransaction());
        public async Task<ISpoTransaction> BeginTransactionAsync(CancellationToken token) =>
            new Transaction(await inner.BeginTransactionAsync(token));
        public IReadOnlyList<object?>? ReadRow(SchemaTable table, SpoKeyValue key) => inner.ReadRow(table, key);
        public Task<IReadOnlyList<object?>?> ReadRowAsync(SchemaTable table, SpoKeyValue key, CancellationToken token) =>
            inner.ReadRowAsync(table, key, token);
        public IReadOnlyList<object?> Insert(ISpoTransaction transaction, SchemaTable table, IReadOnlyList<object?> values) =>
            inner.Insert(Unwrap(transaction), table, values);
        public Task<IReadOnlyList<object?>> InsertAsync(ISpoTransaction transaction, SchemaTable table, IReadOnlyList<object?> values,
            CancellationToken token) => inner.InsertAsync(Unwrap(transaction), table, values, token);
        public int Update(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, IReadOnlyList<SpoColumnValue> changes,
            string? versionColumn, long? expectedVersion) =>
            inner.Update(Unwrap(transaction), table, key, changes, versionColumn, expectedVersion);
        public Task<int> UpdateAsync(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, IReadOnlyList<SpoColumnValue> changes,
            string? versionColumn, long? expectedVersion, CancellationToken token) =>
            inner.UpdateAsync(Unwrap(transaction), table, key, changes, versionColumn, expectedVersion, token);
        public int Delete(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, string? versionColumn = null,
            long? expectedVersion = null) => inner.Delete(Unwrap(transaction), table, key, versionColumn, expectedVersion);
        public Task<int> DeleteAsync(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, string? versionColumn,
            long? expectedVersion, CancellationToken token) =>
            inner.DeleteAsync(Unwrap(transaction), table, key, versionColumn, expectedVersion, token);
        public IReadOnlyList<IReadOnlyList<object?>> Query(SpoQuery query) => inner.Query(query);
        public Task<IReadOnlyList<IReadOnlyList<object?>>> QueryAsync(SpoQuery query, CancellationToken token) =>
            inner.QueryAsync(query, token);
        public long Count(SpoQuery query) => inner.Count(query);
        public Task<long> CountAsync(SpoQuery query, CancellationToken token) => inner.CountAsync(query, token);
        public object? Aggregate(SpoQuery query, SpoAggregate aggregate, string column) => inner.Aggregate(query, aggregate, column);
        public Task<object?> AggregateAsync(SpoQuery query, SpoAggregate aggregate, string column, CancellationToken token) =>
            inner.AggregateAsync(query, aggregate, column, token);
        public bool Any(SpoQuery query) => inner.Any(query);
        public Task<bool> AnyAsync(SpoQuery query, CancellationToken token) => inner.AnyAsync(query, token);
        public void Dispose() => inner.Dispose();
        public ValueTask DisposeAsync() => inner.DisposeAsync();

        private static ISpoTransaction Unwrap(ISpoTransaction transaction) => ((Transaction)transaction).Inner;
    }

    private sealed class Transaction(ISpoTransaction inner) : ISpoTransaction
    {
        internal ISpoTransaction Inner { get; } = inner;

        public void Commit() => Inner.Commit();
        public Task CommitAsync(CancellationToken token) => Inner.CommitAsync(token);
        public void Rollback() => Inner.Rollback();
        public Task RollbackAsync(CancellationToken token) => Inner.RollbackAsync(token);
        public void CreateSavepoint(SpoSavepoint savepoint) => Inner.CreateSavepoint(savepoint);
        public Task CreateSavepointAsync(SpoSavepoint savepoint, CancellationToken token) => Inner.CreateSavepointAsync(savepoint, token);
        public void ReleaseSavepoint(SpoSavepoint savepoint) => Inner.ReleaseSavepoint(savepoint);
        public Task ReleaseSavepointAsync(SpoSavepoint savepoint, CancellationToken token) => Inner.ReleaseSavepointAsync(savepoint, token);
        public void RollbackToSavepoint(SpoSavepoint savepoint) => Inner.RollbackToSavepoint(savepoint);
        public Task RollbackToSavepointAsync(SpoSavepoint savepoint, CancellationToken token) =>
            Inner.RollbackToSavepointAsync(savepoint, token);
        public void Dispose() => Inner.Dispose();
        public ValueTask DisposeAsync() => Inner.DisposeAsync();
    }
}
