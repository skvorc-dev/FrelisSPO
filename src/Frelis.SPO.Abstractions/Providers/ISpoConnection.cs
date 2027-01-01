using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Abstractions.Providers;

/// <summary>A provider connection with row access by key (a <see cref="SpoKeyValue"/>: one value per primary-key column, D-60).</summary>
/// <remarks>
/// Values are CLR values of the column's <see cref="SpoStorageType"/> (<c>int</c> for Int32, <c>long</c> for Int64, and so on) in schema column
/// order; enums arrive already converted to their integer. Every value reaches the database as a parameter. A connection is not thread-safe.
/// Query operations take the portable query model. New members are added only with default implementations (D-64).
/// </remarks>
public interface ISpoConnection : IDisposable, IAsyncDisposable
{
    /// <summary>Prepares or checks the database schema according to the requested mode.</summary>
    /// <param name="model">The schema the model needs.</param>
    /// <param name="mode">The mode that determines whether to create, migrate or check the database.</param>
    void EnsureSchema(SchemaModel model, SpoSchemaMode mode);

    /// <summary>Prepares or checks the database schema according to the requested mode.</summary>
    /// <param name="model">The schema the model needs.</param>
    /// <param name="mode">The mode that determines whether to create, migrate or check the database.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    Task EnsureSchemaAsync(SchemaModel model, SpoSchemaMode mode, CancellationToken cancellationToken);

    /// <summary>Starts a transaction; later reads on this connection take part in it.</summary>
    ISpoTransaction BeginTransaction();

    /// <summary>Starts a transaction; later reads on this connection take part in it.</summary>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    Task<ISpoTransaction> BeginTransactionAsync(CancellationToken cancellationToken);

    /// <summary>Starts a transaction with what Frelis SPO asks of it, the lock wait first of all (D-86).</summary>
    /// <param name="start">The wishes for this transaction.</param>
    /// <remarks>
    /// The default implementation starts a plain transaction and the provider's own lock wait applies; it
    /// refuses an isolation level (<see cref="SpoCapabilityMissingException"/>, <see cref="SpoCapability.TransactionIsolation"/>),
    /// because it has no way to set one.
    /// </remarks>
    ISpoTransaction BeginTransaction(SpoTransactionStart start) =>
        start.Isolation is null ? BeginTransaction() : throw new SpoCapabilityMissingException(SpoCapability.TransactionIsolation, GetType().Name);

    /// <summary>Starts a transaction with what Frelis SPO asks of it; the async twin of <see cref="BeginTransaction(SpoTransactionStart)"/>.</summary>
    /// <param name="start">The wishes for this transaction.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    Task<ISpoTransaction> BeginTransactionAsync(SpoTransactionStart start, CancellationToken cancellationToken) =>
        start.Isolation is null ? BeginTransactionAsync(cancellationToken) : throw new SpoCapabilityMissingException(SpoCapability.TransactionIsolation, GetType().Name);

    /// <summary>Reads one row by its key.</summary>
    /// <param name="table">The table; it needs a primary key.</param>
    /// <param name="key">The key: one value per primary-key column, in key order.</param>
    /// <returns>The values in schema column order, or null when there is no such row.</returns>
    IReadOnlyList<object?>? ReadRow(SchemaTable table, SpoKeyValue key);

    /// <summary>Reads one row by its key.</summary>
    /// <param name="table">The table; it needs a primary key.</param>
    /// <param name="key">The key: one value per primary-key column, in key order.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    Task<IReadOnlyList<object?>?> ReadRowAsync(SchemaTable table, SpoKeyValue key, CancellationToken cancellationToken);

    /// <summary>Inserts one row.</summary>
    /// <param name="transaction">The transaction to run in.</param>
    /// <param name="table">The table.</param>
    /// <param name="values">One value per column, in schema column order.</param>
    /// <returns>One value per column the database generated for this row, in schema column order; empty when it generated none.</returns>
    IReadOnlyList<object?> Insert(ISpoTransaction transaction, SchemaTable table, IReadOnlyList<object?> values);

    /// <summary>Inserts one row.</summary>
    /// <param name="transaction">The transaction to run in.</param>
    /// <param name="table">The table.</param>
    /// <param name="values">One value per column, in schema column order.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <returns>One value per column the database generated for this row, in schema column order; empty when it generated none.</returns>
    Task<IReadOnlyList<object?>> InsertAsync(ISpoTransaction transaction, SchemaTable table, IReadOnlyList<object?> values, CancellationToken cancellationToken);

    /// <summary>Changes the given columns of the row with the given key.</summary>
    /// <param name="transaction">The transaction to run in.</param>
    /// <param name="table">The table; it needs a primary key.</param>
    /// <param name="key">The key: one value per primary-key column, in key order.</param>
    /// <param name="changes">The columns to change; other columns stay as they are.</param>
    /// <param name="versionColumn">The version column, or null for a table without one; then the row is changed by key alone.</param>
    /// <param name="expectedVersion">The version the caller read; null when <paramref name="versionColumn"/> is null.</param>
    /// <returns>The number of rows affected: 1, or 0 when there is no such row or its version differs.</returns>
    int Update(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, IReadOnlyList<SpoColumnValue> changes, string? versionColumn, long? expectedVersion);

    /// <summary>Changes the given columns of the row with the given key.</summary>
    /// <param name="transaction">The transaction to run in.</param>
    /// <param name="table">The table; it needs a primary key.</param>
    /// <param name="key">The key: one value per primary-key column, in key order.</param>
    /// <param name="changes">The columns to change; other columns stay as they are.</param>
    /// <param name="versionColumn">The version column, or null for a table without one; then the row is changed by key alone.</param>
    /// <param name="expectedVersion">The version the caller read; null when <paramref name="versionColumn"/> is null.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <returns>The number of rows affected: 1, or 0 when there is no such row or its version differs.</returns>
    Task<int> UpdateAsync(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, IReadOnlyList<SpoColumnValue> changes, string? versionColumn, long? expectedVersion, CancellationToken cancellationToken);

    /// <summary>Deletes the row with the given key.</summary>
    /// <param name="transaction">The transaction to run in.</param>
    /// <param name="table">The table; it needs a primary key.</param>
    /// <param name="key">The key: one value per primary-key column, in key order.</param>
    /// <param name="versionColumn">The version column to check, or null for a delete by key alone (D-52).</param>
    /// <param name="expectedVersion">The version the row must still have; required with <paramref name="versionColumn"/>.</param>
    /// <returns>The number of rows affected: 1, or 0 when there is no such row, or when its version differs.</returns>
    int Delete(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, string? versionColumn = null, long? expectedVersion = null);

    /// <summary>Deletes the row with the given key.</summary>
    /// <param name="transaction">The transaction to run in.</param>
    /// <param name="table">The table; it needs a primary key.</param>
    /// <param name="key">The key: one value per primary-key column, in key order.</param>
    /// <param name="versionColumn">The version column to check, or null for a delete by key alone (D-52).</param>
    /// <param name="expectedVersion">The version the row must still have; required with <paramref name="versionColumn"/>.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <returns>The number of rows affected: 1, or 0 when there is no such row, or when its version differs.</returns>
    Task<int> DeleteAsync(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, string? versionColumn, long? expectedVersion, CancellationToken cancellationToken);

    /// <summary>Runs a query and returns its rows, each with the values of the query's columns (all columns in schema order unless the query names some).</summary>
    /// <param name="query">The neutral query; values are parameters, column names come from its table.</param>
    /// <remarks>Reads take part in the connection's current transaction.</remarks>
    IReadOnlyList<IReadOnlyList<object?>> Query(SpoQuery query);

    /// <summary>Runs a query and returns its rows, each with the values of the query's columns (all columns in schema order unless the query names some).</summary>
    /// <param name="query">The neutral query.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    Task<IReadOnlyList<IReadOnlyList<object?>>> QueryAsync(SpoQuery query, CancellationToken cancellationToken);

    /// <summary>Runs a query and returns its rows one by one as they arrive, with one reader open until the sequence is disposed (card P1.F18.6a).</summary>
    /// <param name="query">The neutral query.</param>
    /// <remarks>
    /// The connection is busy until the sequence ends or is disposed: no other statement may run on it meanwhile. The default reads
    /// <see cref="Query"/> into memory and walks it, so a provider outside this repository keeps working without streaming.
    /// </remarks>
    IEnumerable<IReadOnlyList<object?>> Stream(SpoQuery query) => Query(query);

    /// <summary>The async twin of <see cref="Stream"/>; the default buffers <see cref="QueryAsync"/> (card P1.F18.6a).</summary>
    /// <param name="query">The neutral query.</param>
    /// <param name="cancellationToken">Cancels the read between rows.</param>
    async IAsyncEnumerable<IReadOnlyList<object?>> StreamAsync(SpoQuery query, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (var row in await QueryAsync(query, cancellationToken).ConfigureAwait(false))
            yield return row;
    }

    /// <summary>Counts the rows a query selects, after its Skip and Take, without reading them.</summary>
    /// <param name="query">The neutral query; its ordering only matters together with Skip or Take.</param>
    /// <returns>The number of rows.</returns>
    long Count(SpoQuery query);

    /// <summary>Counts the rows a query selects, after its Skip and Take, without reading them.</summary>
    /// <param name="query">The neutral query.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    Task<long> CountAsync(SpoQuery query, CancellationToken cancellationToken);

    /// <summary>Computes one aggregate of a column over the rows the query selects, after Where, Skip and Take (D-32, S-05b1).</summary>
    /// <param name="query">The query; its columns are ignored.</param>
    /// <param name="aggregate">The aggregate.</param>
    /// <param name="column">The column, by name; the table must have it.</param>
    /// <returns>A <c>long</c> for an integer <c>Sum</c>, a <c>double</c> for a floating-point <c>Sum</c> and for <c>Average</c>, the stored value's CLR type for <c>Min</c> and <c>Max</c>; null when no row has a value.</returns>
    /// <remarks>Throws <see cref="OverflowException"/> when an integer sum does not fit a 64-bit integer, as LINQ does.</remarks>
    object? Aggregate(SpoQuery query, SpoAggregate aggregate, string column);

    /// <summary>Computes one aggregate of a column; see <see cref="Aggregate"/>.</summary>
    /// <param name="query">The query; its columns are ignored.</param>
    /// <param name="aggregate">The aggregate.</param>
    /// <param name="column">The column, by name.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    Task<object?> AggregateAsync(SpoQuery query, SpoAggregate aggregate, string column, CancellationToken cancellationToken);

    /// <summary>Tells whether a query selects at least one row, after its Skip and Take.</summary>
    /// <param name="query">The neutral query.</param>
    /// <returns>True when there is a row.</returns>
    bool Any(SpoQuery query);

    /// <summary>Tells whether a query selects at least one row, after its Skip and Take.</summary>
    /// <param name="query">The neutral query.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    Task<bool> AnyAsync(SpoQuery query, CancellationToken cancellationToken);

    /// <summary>
    /// Takes the next <see cref="SpoNumberRequest.Count"/> numbers of one series of a sequential property and returns the first of
    /// them (D-87): one statement that creates the counter of the series when it has none yet, continuing behind the highest
    /// number stored in the entity's table, or moves it on. The counter row stays locked until the transaction ends, so the
    /// numbers are gap-free: a transaction that rolls back gives them back.
    /// </summary>
    /// <param name="transaction">The transaction of the save.</param>
    /// <param name="request">The series and how many numbers to take.</param>
    /// <returns>The first number; the others follow it without a gap.</returns>
    /// <remarks>The default implementation says that the provider does not assign sequential numbers.</remarks>
    long TakeNumbers(ISpoTransaction transaction, SpoNumberRequest request) =>
        throw new NotSupportedException($"{GetType().Name} does not assign sequential numbers.");

    /// <summary>Async twin of <see cref="TakeNumbers"/>.</summary>
    /// <param name="transaction">The transaction of the save.</param>
    /// <param name="request">The series and how many numbers to take.</param>
    /// <param name="cancellationToken">Cancels the statement.</param>
    /// <returns>The first number.</returns>
    Task<long> TakeNumbersAsync(ISpoTransaction transaction, SpoNumberRequest request, CancellationToken cancellationToken) =>
        throw new NotSupportedException($"{GetType().Name} does not assign sequential numbers.");
}
