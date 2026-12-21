using Frelis.SPO.Abstractions.Data;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.Data;

/// <summary>Typed row access of a provider connection (D-107): entities are read and written by slot through <see cref="ISpoRowReader"/> and <see cref="ISpoRowWriter"/>, without boxed value arrays.</summary>
/// <remarks>
/// <para>
/// Internal to Core and the providers; a connection that does not implement it is used through the boxed rows of <see cref="ISpoConnection"/>.
/// The statements are the ones <see cref="ISpoConnection"/> renders for the same call (same SQL text, same parameter names), so golden SQL does
/// not change. Every value is a parameter.
/// </para>
/// <para>
/// Each method runs the same code for sync and async: with <c>async: false</c> it never awaits, so the returned task is complete (D-47).
/// The row callbacks run synchronously for each row while the reader is positioned on it; they must not keep the reader.
/// </para>
/// </remarks>
internal interface ISpoRowConnection
{
    /// <summary>The number of row commands prepared during the last save transaction on this connection (P1.F6a.2).</summary>
    int LastSaveCommandCount { get; }

    /// <summary>The checked physical column layout, or null when the default bindings apply.</summary>
    object? RowBindingIdentity => null;

    /// <summary>Binds a table for typed row access; called once per entity and model.</summary>
    /// <param name="table">The table.</param>
    /// <param name="columnSlots">The slot of each column, in schema column order; -1 for a column without one.</param>
    SpoRowTable BindRows(SchemaTable table, IReadOnlyList<int> columnSlots);

    /// <summary>Reads the row with the given key, if there is one, and returns the result of <paramref name="read"/>.</summary>
    /// <typeparam name="TState">The state passed to the row reader callback.</typeparam>
    /// <typeparam name="TResult">The materialized result. A missing row returns its default value.</typeparam>
    /// <param name="async">Whether to run asynchronously.</param>
    /// <param name="rows">The table, bound by <see cref="BindRows"/> on this kind of connection.</param>
    /// <param name="key">The key: one value per primary-key column, in key order.</param>
    /// <param name="state">The state for the callback, passed without a per-call closure.</param>
    /// <param name="read">Called once for the row; not called when there is none.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <param name="cached">The statement of this shape that the layer's cache holds (card P1.F6b.2): its text is used as it is and only the key's values are bound; null renders the statement.</param>
    /// <param name="keyed">The table the statement is rendered from when it carries more than the key: the query filter behind the key, the withheld columns (card P1.F6.3b)
    /// and, for a company-owned table (card P1.F6.3), the active companies whose condition follows the key and whose values are bound behind the key's; null renders from <paramref name="rows"/>' table.</param>
    ValueTask<TResult?> ReadRowAsync<TState, TResult>(bool async, SpoRowTable rows, SpoKeyValue key, TState state,
        Func<TState, ISpoRowReader, TResult> read, CancellationToken cancellationToken, StatementCacheEntry? cached = null, SchemaTable? keyed = null);

    /// <summary>Renders the read-by-key statement of a bound table cold, as a cache entry: the text and the layout of its key parameters (card P1.F6b.2).</summary>
    /// <param name="rows">The table, bound by <see cref="BindRows"/>.</param>
    /// <param name="key">A key of the table; only its shape matters, the text never holds a value.</param>
    /// <param name="keyed">As for <see cref="ReadRowAsync"/>: only the number of its companies shapes the text, never their values.</param>
    StatementCacheEntry RenderReadByKey(SpoRowTable rows, SpoKeyValue key, SchemaTable? keyed = null);

    /// <summary>Runs a query that selects whole rows of the bound table and hands each row to <paramref name="onRow"/>, in order.</summary>
    /// <param name="async">Whether to run asynchronously.</param>
    /// <param name="rows">The table, bound by <see cref="BindRows"/>; it is the query's table.</param>
    /// <param name="query">The query; it names no columns and has no grouping, so its first columns are the table's in schema order.</param>
    /// <param name="onRow">Called once per row.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    ValueTask QueryAsync(bool async, SpoRowTable rows, SpoQuery query, Action<ISpoRowReader> onRow, CancellationToken cancellationToken);

    /// <summary>Runs a projection query and hands each row to <paramref name="onRow"/> by ordinal (<c>0..columns.Length - 1</c>), in order (P1.F6a.5).</summary>
    /// <param name="async">Whether to run asynchronously.</param>
    /// <param name="query">The projection query.</param>
    /// <param name="columns">The projected schema columns, in result ordinal order.</param>
    /// <param name="ordinals">The ordinals <c>0..columns.Length - 1</c>.</param>
    /// <param name="onRow">Called once per row.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    ValueTask QueryProjectionAsync(bool async, SpoQuery query, SchemaColumn?[] columns, int[] ordinals, Action<ISpoRowReader> onRow, CancellationToken cancellationToken);

    /// <summary>Inserts one row whose every column <paramref name="write"/> writes.</summary>
    /// <param name="async">Whether to run asynchronously.</param>
    /// <param name="transaction">The transaction to run in.</param>
    /// <param name="rows">The table, bound by <see cref="BindRows"/>.</param>
    /// <param name="write">Writes the row's values; a value it rejects throws before anything is written.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    ValueTask InsertAsync(bool async, ISpoTransaction transaction, SpoRowTable rows, Action<ISpoRowWriter> write, CancellationToken cancellationToken);

    /// <summary>Inserts <paramref name="count"/> rows of one table with one multi-row <c>INSERT</c> (card P1.F6.9); <paramref name="write"/> writes row <c>i</c>.</summary>
    /// <param name="async">Whether to run asynchronously.</param>
    /// <param name="transaction">The transaction to run in.</param>
    /// <param name="rows">The table, bound by <see cref="BindRows"/>.</param>
    /// <param name="count">The number of rows; at least 1, and <c>count</c> times the table's column count within the provider's parameter limit.</param>
    /// <param name="write">Writes the values of the row with the given index (0 to <paramref name="count"/> - 1) into the writer it gets; a value it rejects throws before anything is written.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <remarks>One statement, so the rows are written together or not at all (the statement's own atomicity; PostgreSQL ends the transaction's use on an error).</remarks>
    ValueTask InsertManyAsync(bool async, ISpoTransaction transaction, SpoRowTable rows, int count, Action<ISpoRowWriter, int> write, CancellationToken cancellationToken);

    /// <summary>Changes the given columns of the row with the given key; <paramref name="write"/> writes their values (writes to other slots are ignored).</summary>
    /// <param name="async">Whether to run asynchronously.</param>
    /// <param name="transaction">The transaction to run in.</param>
    /// <param name="rows">The table, bound by <see cref="BindRows"/>.</param>
    /// <param name="key">The key: one value per primary-key column, in key order.</param>
    /// <param name="columns">The columns to change, by schema position, in the order the statement sets them; each has a slot.</param>
    /// <param name="write">Writes the new values.</param>
    /// <param name="versionColumn">The version column, or null for a table without one; then the row is changed by key alone.</param>
    /// <param name="expectedVersion">The version the caller read; null when <paramref name="versionColumn"/> is null.</param>
    /// <param name="keyed">As for <see cref="ReadRowAsync"/>: a company-owned table's copy with the active companies, null for any other table. A row
    /// of a company that is not active is not changed (0). The statement is kept per number of companies.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The number of rows affected: 1, or 0 when there is no such row or its version differs.</returns>
    ValueTask<int> UpdateAsync(bool async, ISpoTransaction transaction, SpoRowTable rows, SpoKeyValue key, IReadOnlyList<int> columns, Action<ISpoRowWriter> write,
        string? versionColumn, long? expectedVersion, SchemaTable? keyed, CancellationToken cancellationToken);

    /// <summary>Whether the connection sends several single-row UPDATE or DELETE statements in one round trip (card P1.F6.10); a database in the process (SQLite) does not, and runs its cached statement per row.</summary>
    bool BatchesWrites => false;

    /// <summary>
    /// Runs <paramref name="count"/> single-row UPDATE statements of one shape in one round trip, so each statement's own row count says which row was not found
    /// or had another version. <paramref name="write"/> writes the values of the row at the given index; <paramref name="affected"/> receives the rows
    /// changed by each statement.
    /// </summary>
    ValueTask UpdateManyAsync(bool async, ISpoTransaction transaction, SpoRowTable rows, SpoKeyValue[] keys, IReadOnlyList<int> columns, int count,
        Action<ISpoRowWriter, int> write, string? versionColumn, long[]? expectedVersions, int[] affected, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    /// <summary>Runs <paramref name="count"/> single-row DELETE statements of one shape in one round trip; <paramref name="affected"/> receives the rows deleted by each statement.</summary>
    ValueTask DeleteManyAsync(bool async, ISpoTransaction transaction, SpoRowTable rows, SpoKeyValue[] keys, int count,
        string? versionColumn, long[]? expectedVersions, int[] affected, CancellationToken cancellationToken) =>
        throw new NotSupportedException();
}
