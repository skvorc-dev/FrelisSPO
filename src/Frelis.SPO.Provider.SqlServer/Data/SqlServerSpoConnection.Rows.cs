using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.Data;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SqlServer.Sql;

namespace Frelis.SPO.Provider.SqlServer.Data;

// Typed row access (D-107): the same statements as the boxed members, with values read and written by slot through SqlServerRowReader
// and SqlServerRowWriter. One method serves sync and async; with async: false it never awaits (D-47).
internal sealed partial class SqlServerSpoConnection : ISpoRowConnection
{
    public int LastSaveCommandCount { get; internal set; }

    public SpoRowTable BindRows(SchemaTable table, IReadOnlyList<int> columnSlots) => new SqlServerRowTable(table, columnSlots, ActiveRenderer, ExistingColumns);

    public StatementCacheEntry RenderReadByKey(SpoRowTable rows, SpoKeyValue key, SchemaTable? keyed = null)
    {
        var bound = (SqlServerRowTable)rows;
        var stored = StoredKey(bound.Table, key);
        var statement = ActiveRenderer.ReadRow(keyed ?? bound.Table, stored);
        // The key's parameters, then the company condition's (card P1.F6.3).
        var layout = new StatementParameter[statement.Parameters.Count];
        for (var i = 0; i < layout.Length; i++)
            layout[i] = new StatementParameter(SqlServerDialect.Marker(i), i < stored.Length ? stored[i].Column.StorageType : SpoStorageType.Guid, false,
                Field: i < stored.Length ? ParameterField.Of(stored[i].Column) : statement.FieldAt(i));
        return new StatementCacheEntry(statement.Text, layout);
    }

    // The values of a cached keyed statement: the key's, then the active companies of a company-owned table (card P1.F6.3).
    private object[] ValuesOf((SchemaColumn Column, object Value)[] stored, SchemaTable? keyed)
    {
        var companies = keyed is null ? [] : ActiveRenderer.CompanyParameters(keyed);
        var values = new object[stored.Length + companies.Length];
        for (var i = 0; i < stored.Length; i++)
            values[i] = stored[i].Value;
        companies.CopyTo(values, stored.Length);
        return values;
    }

    public async ValueTask<TResult?> ReadRowAsync<TState, TResult>(bool async, SpoRowTable rows, SpoKeyValue key, TState state,
        Func<TState, ISpoRowReader, TResult> read, CancellationToken cancellationToken, StatementCacheEntry? cached = null, SchemaTable? keyed = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(read);
        var bound = (SqlServerRowTable)rows;
        var stored = StoredKey(bound.Table, key);
        using var command = Command(CurrentInner, cached is null ? ActiveRenderer.ReadRow(keyed ?? bound.Table, stored) : cached.Bind(ValuesOf(stored, keyed)));
        var traced = Trace?.Start(command);
        TResult? result = default;
        try
        {
            var reader = async ? await command.ExecuteReaderAsync(cancellationToken) : command.ExecuteReader();
            try
            {
                var found = async ? await reader.ReadAsync(cancellationToken) : reader.Read();
                if (found)
                {
                    traced?.FirstRow();
                    var row = new SqlServerRowReader(bound.Binding);
                    row.Attach(reader);
                    result = read(state, row);
                }
                traced?.Finish(found ? 1 : 0);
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
        catch (SqlException ex) when (SqlServerErrorMap.QueryError(ex, command.CommandText, bound.Table.Name) is { } error)
        {
            throw error;
        }
        return result;
    }

    public async ValueTask QueryAsync(bool async, SpoRowTable rows, SpoQuery query, Action<ISpoRowReader> onRow, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(onRow);
        var bound = (SqlServerRowTable)rows;
        if (query.Columns is not null || query.Grouping is not null || !ReferenceEquals(query.Table, bound.Table))
            throw new ArgumentException(nameof(query), nameof(query));
        using var command = Command(CurrentInner, ActiveRenderer.Select(SqlServerMatchLimit.Checked(query)));
        var traced = Trace?.Start(command);
        try
        {
            var reader = async ? await command.ExecuteReaderAsync(cancellationToken) : command.ExecuteReader();
            try
            {
                var row = new SqlServerRowReader(bound.Binding);
                row.Attach(reader);
                var count = 0;
                while (async ? await reader.ReadAsync(cancellationToken) : reader.Read())
                {
                    if (count++ == 0)
                        traced?.FirstRow();
                    onRow(row);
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
            throw; // never reached: the filter only reports and lets the exception pass
        }
        catch (SqlException ex) when (SqlServerErrorMap.QueryError(ex, command.CommandText, query.Table.Name) is { } error)
        {
            throw error;
        }
    }

    public async ValueTask QueryProjectionAsync(bool async, SpoQuery query, SchemaColumn?[] columns, int[] ordinals, Action<ISpoRowReader> onRow, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(ordinals);
        ArgumentNullException.ThrowIfNull(onRow);
        using var command = Command(CurrentInner, ActiveRenderer.Select(SqlServerMatchLimit.Checked(query)));
        var traced = Trace?.Start(command);
        try
        {
            var reader = async ? await command.ExecuteReaderAsync(cancellationToken) : command.ExecuteReader();
            try
            {
                var row = new SqlServerRowReader(new SqlServerRowBinding(query.Table.Name, ActiveRenderer.BoundProjectionColumns(query, columns, ordinals), ordinals, [], []));
                row.Attach(reader);
                var count = 0;
                while (async ? await reader.ReadAsync(cancellationToken) : reader.Read())
                {
                    if (count++ == 0)
                        traced?.FirstRow();
                    onRow(row);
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
            throw; // never reached: the filter only reports and lets the exception pass
        }
        catch (SqlException ex) when (SqlServerErrorMap.QueryError(ex, command.CommandText, query.Table.Name) is { } error)
        {
            throw error;
        }
    }

    public async ValueTask InsertAsync(bool async, ISpoTransaction transaction, SpoRowTable rows, Action<ISpoRowWriter> write, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(write);
        var bound = (SqlServerRowTable)rows;
        var prepared = ((SqlServerSpoTransaction)transaction).GetInsert(bound);
        // Every value is converted while it is written, so a rejected value throws before the statement runs.
        prepared.Writer.BeginRow();
        write(prepared.Writer);
        prepared.Writer.EndRow();
        var traced = Trace?.Start(prepared.Command);
        try
        {
            var affected = async ? await prepared.Command.ExecuteNonQueryAsync(cancellationToken) : prepared.Command.ExecuteNonQuery();
            traced?.Finish(affected);
        }
        catch (Exception ex) when (SpoTraceCommand.Failed(traced, ex))
        {
            throw; // never reached: the filter only reports and lets the exception pass
        }
        catch (SqlException ex) when (SqlServerErrorMap.MapValueError(ex, bound.Table.Name) is { } valueError)
        {
            throw valueError;
        }
    }

    public async ValueTask<int> UpdateAsync(bool async, ISpoTransaction transaction, SpoRowTable rows, SpoKeyValue key, IReadOnlyList<int> columns,
        Action<ISpoRowWriter> write, string? versionColumn, long? expectedVersion, SchemaTable? keyed, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(write);
        ArgumentNullException.ThrowIfNull(key);
        var bound = (SqlServerRowTable)rows;
        var table = bound.Table;
        var keyColumns = bound.PrimaryKeyColumns;
        if (keyColumns.Length == 0)
            throw new InvalidOperationException(Resources.SqlServerMessages.KeyColumnRequired(table.Name));
        if (key.Count != keyColumns.Length)
            throw new ArgumentException(Resources.SqlServerMessages.KeyValueCountMismatch(table.Name, keyColumns.Length, key.Count), nameof(key));

        SchemaColumn? versionSchema = null;
        if (versionColumn is not null)
        {
            versionSchema = bound.FindColumn(versionColumn)
                ?? throw new ArgumentException(Resources.SqlServerMessages.UnknownColumn(table.Name, versionColumn), nameof(versionColumn));
        }

        if (columns.Count == 0)
        {
            for (var i = 0; i < keyColumns.Length; i++)
                _ = SqlServerValueConverter.ToStored(keyColumns[i], key.ValueAt(i), table.Name);
            if (versionSchema is not null)
                _ = SqlServerValueConverter.ToStored(versionSchema, expectedVersion, table.Name);
            return 0;
        }

        var prepared = ((SqlServerSpoTransaction)transaction).GetUpdate(bound, columns, versionSchema, keyed);
        for (var i = 0; i < keyColumns.Length; i++)
            prepared.KeyParameters[i].Value = SqlServerValueConverter.ToStored(keyColumns[i], key.ValueAt(i), table.Name);
        if (prepared.KeyParameters.Length > keyColumns.Length)
        {
            var companies = ActiveRenderer.CompanyParameters(keyed!); // Safe: the plan has company parameters only for a keyed table with companies.
            for (var i = 0; i < companies.Length; i++)
                prepared.KeyParameters[keyColumns.Length + i].Value = companies[i] is SqlServerBound boundCompany ? boundCompany.Value : companies[i];
        }
        if (versionSchema is not null)
            prepared.VersionParameter!.Value = SqlServerValueConverter.ToStored(versionSchema, expectedVersion, table.Name);
        prepared.Writer.BeginRow();
        write(prepared.Writer);
        prepared.Writer.EndRow();
        var traced = Trace?.Start(prepared.Command);
        try
        {
            var affected = async ? await prepared.Command.ExecuteNonQueryAsync(cancellationToken) : prepared.Command.ExecuteNonQuery();
            traced?.Finish(affected);
            return affected;
        }
        catch (Exception ex) when (SpoTraceCommand.Failed(traced, ex))
        {
            throw; // never reached: the filter only reports and lets the exception pass
        }
        catch (SqlException ex) when (SqlServerErrorMap.MapValueError(ex, table.Name) is { } valueError)
        {
            throw valueError;
        }
    }

    internal SqlCommand RowCommand(SqlTransaction? transaction, string text)
    {
        var command = Connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = text;
        return command;
    }
}
