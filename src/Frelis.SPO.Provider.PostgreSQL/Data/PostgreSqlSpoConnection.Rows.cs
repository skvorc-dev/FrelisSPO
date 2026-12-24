using Npgsql;
using NpgsqlTypes;
using Frelis.SPO.Abstractions.Data;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.PostgreSQL.Sql;

namespace Frelis.SPO.Provider.PostgreSQL.Data;

// Typed row access (D-107): the same statements as the boxed members, with values read and written by slot through PostgreSqlRowReader
// and PostgreSqlRowWriter. One method serves sync and async; with async: false it never awaits (D-47).
internal sealed partial class PostgreSqlSpoConnection : ISpoRowConnection
{
    public int LastSaveCommandCount { get; internal set; }

    public SpoRowTable BindRows(SchemaTable table, IReadOnlyList<int> columnSlots) => new PostgreSqlRowTable(table, columnSlots, ActiveRenderer, ExistingColumns);

    public StatementCacheEntry RenderReadByKey(SpoRowTable rows, SpoKeyValue key, SchemaTable? keyed = null)
    {
        var bound = (PostgreSqlRowTable)rows;
        var stored = StoredKey(bound.Table, key);
        var statement = ActiveRenderer.ReadRow(keyed ?? bound.Table, stored);
        // The key's parameters, then the company condition's array (card P1.F6.3).
        var layout = new StatementParameter[statement.Parameters.Count];
        for (var i = 0; i < layout.Length; i++)
            layout[i] = new StatementParameter(PostgreSqlDialect.Instance.ParameterMarker(i),
                i < stored.Length ? stored[i].Column.StorageType : SpoStorageType.Guid, false,
                Field: i < stored.Length ? ParameterField.Of(stored[i].Column) : statement.FieldAt(i));
        return new StatementCacheEntry(statement.Text, layout);
    }

    private NpgsqlCommand KeyCommand(PostgreSqlRowTable bound, SpoKeyValue key, StatementCacheEntry? cached, SchemaTable? keyed)
    {
        var stored = StoredKey(bound.Table, key);
        return Command(CurrentInner, cached is null ? ActiveRenderer.ReadRow(keyed ?? bound.Table, stored) : cached.Bind(ValuesOf(stored, keyed)));
    }

    private NpgsqlCommand? TypedKeyCommand(PostgreSqlRowTable bound, SpoKeyValue key, StatementCacheEntry cached, SchemaTable? keyed)
    {
        if (!CanBindTypedKey(bound.PrimaryKeyColumns, key))
            return null;
        var command = Connection.CreateCommand();
        command.Transaction = CurrentInner;
        command.CommandText = cached.Sql;
        AddTypedKey(command, bound.PrimaryKeyColumns, key);
        // The company condition's array (card P1.F6.3) follows the typed key, as cached.Bind lays it out.
        if (keyed is not null)
        {
            var companies = ActiveRenderer.CompanyParameters(keyed);
            for (var i = 0; i < companies.Length; i++)
                command.Parameters.Add(new NpgsqlParameter(PostgreSqlDialect.Instance.ParameterMarker(bound.PrimaryKeyColumns.Length + i), companies[i]));
        }
        if (ValueMarks.Enabled)
            ParameterField.Bind(command, cached.Parameters.Select(static parameter => parameter.Field).ToArray());
        return command;
    }

    /// <summary>Whether every value of <paramref name="key"/> can be sent as the typed parameter of its column with no conversion: a GUID, 32-bit or 64-bit integer column, or a text column whose value holds no NUL, given the CLR type the column stores.</summary>
    /// <remarks>Anything else (an enum, a decimal or a time, a value of another type, a key of the wrong size) is left to <see cref="PostgreSqlValueConverter.ToStored"/>, so the errors stay the converter's.</remarks>
    internal static bool CanBindTypedKey(SchemaColumn[] keyColumns, SpoKeyValue key)
    {
        if (keyColumns.Length == 0 || key.Count != keyColumns.Length)
            return false;
        for (var i = 0; i < keyColumns.Length; i++)
        {
            var column = keyColumns[i];
            if (column.EnumFormat.IsText() || column.ExistingStorage is not null)
                return false;
            var fits = column.StorageType switch
            {
                SpoStorageType.Guid => key.ValueAt(i) is Guid,
                SpoStorageType.Int32 => key.ValueAt(i) is int,
                SpoStorageType.Int64 => key.ValueAt(i) is long,
                SpoStorageType.String => key.ValueAt(i) is string text && !text.Contains('\0') && !Frelis.SPO.Core.Data.UnicodeText.HasLoneSurrogate(text),
                _ => false,
            };
            if (!fits)
                return false;
        }
        return true;
    }

    /// <summary>Adds one <see cref="NpgsqlParameter{T}"/> per key value, named <c>@p0</c>, <c>@p1</c> in the order of the key; the value is unboxed from the key and never boxed again.</summary>
    /// <remarks>Call only after <see cref="CanBindTypedKey"/> returned true.</remarks>
    internal static void AddTypedKey(NpgsqlCommand command, SchemaColumn[] keyColumns, SpoKeyValue key)
    {
        for (var i = 0; i < keyColumns.Length; i++)
        {
            var name = PostgreSqlDialect.Instance.ParameterMarker(i);
            var value = key.ValueAt(i);
            command.Parameters.Add(keyColumns[i].StorageType switch
            {
                SpoStorageType.Guid => new NpgsqlParameter<Guid>(name, (Guid)value) { NpgsqlDbType = NpgsqlDbType.Uuid },
                SpoStorageType.Int32 => new NpgsqlParameter<int>(name, (int)value) { NpgsqlDbType = NpgsqlDbType.Integer },
                SpoStorageType.Int64 => new NpgsqlParameter<long>(name, (long)value) { NpgsqlDbType = NpgsqlDbType.Bigint },
                _ => (NpgsqlParameter)new NpgsqlParameter<string>(name, (string)value) { NpgsqlDbType = NpgsqlDbType.Text },
            });
        }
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
        var bound = (PostgreSqlRowTable)rows;
        // The cached statement binds typed parameters straight from the key; anything else takes the converter's path, which also
        // raises every error (card P1.F6.A15b).
        using var command = (cached is null ? null : TypedKeyCommand(bound, key, cached, keyed)) ?? KeyCommand(bound, key, cached, keyed);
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
                    var row = new PostgreSqlRowReader(bound.Binding);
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
        catch (PostgresException ex) when (PostgreSqlDialect.QueryError(ex, command.CommandText, bound.Table.Name) is { } error)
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
        var bound = (PostgreSqlRowTable)rows;
        if (query.Columns is not null || query.Grouping is not null || !ReferenceEquals(query.Table, bound.Table))
            throw new ArgumentException(nameof(query), nameof(query));
        using var command = Command(CurrentInner, ActiveRenderer.Select(query));
        var traced = Trace?.Start(command);
        try
        {
            var reader = async ? await command.ExecuteReaderAsync(cancellationToken) : command.ExecuteReader();
            try
            {
                var row = new PostgreSqlRowReader(bound.Binding);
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
        catch (PostgresException ex) when (PostgreSqlDialect.QueryError(ex, command.CommandText, query.Table.Name) is { } error)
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
        using var command = Command(CurrentInner, ActiveRenderer.Select(query));
        var traced = Trace?.Start(command);
        try
        {
            var reader = async ? await command.ExecuteReaderAsync(cancellationToken) : command.ExecuteReader();
            try
            {
                var row = new PostgreSqlRowReader(new PostgreSqlRowBinding(query.Table.Name, ActiveRenderer.BoundProjectionColumns(query, columns, ordinals), ordinals, []));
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
        catch (PostgresException ex) when (PostgreSqlDialect.QueryError(ex, command.CommandText, query.Table.Name) is { } error)
        {
            throw error;
        }
    }

    public async ValueTask InsertAsync(bool async, ISpoTransaction transaction, SpoRowTable rows, Action<ISpoRowWriter> write, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(write);
        var bound = (PostgreSqlRowTable)rows;
        var prepared = ((PostgreSqlSpoTransaction)transaction).GetInsert(bound);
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
        catch (PostgresException ex) when (PostgreSqlDialect.MapKeyTooLong(ex, bound.Table) is { } tooLong)
        {
            throw tooLong;
        }
        catch (PostgresException ex) when (PostgreSqlDialect.ValueError(ex, bound.Table.Name) is { } valueError)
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
        var bound = (PostgreSqlRowTable)rows;
        var table = bound.Table;
        var keyColumns = bound.PrimaryKeyColumns;
        if (keyColumns.Length == 0)
            throw new InvalidOperationException(Resources.PostgreSqlMessages.KeyColumnRequired(table.Name));
        if (key.Count != keyColumns.Length)
            throw new ArgumentException(Resources.PostgreSqlMessages.KeyValueCountMismatch(table.Name, keyColumns.Length, key.Count), nameof(key));

        SchemaColumn? versionSchema = null;
        if (versionColumn is not null)
        {
            versionSchema = bound.FindColumn(versionColumn)
                ?? throw new ArgumentException(Resources.PostgreSqlMessages.UnknownColumn(table.Name, versionColumn), nameof(versionColumn));
        }

        if (columns.Count == 0)
        {
            for (var i = 0; i < keyColumns.Length; i++)
                _ = PostgreSqlValueConverter.ToStored(keyColumns[i], key.ValueAt(i), table.Name);
            if (versionSchema is not null)
                _ = PostgreSqlValueConverter.ToStored(versionSchema, expectedVersion, table.Name);
            return 0;
        }

        var prepared = ((PostgreSqlSpoTransaction)transaction).GetUpdate(bound, columns, versionSchema, keyed);
        for (var i = 0; i < keyColumns.Length; i++)
        {
            var stored = PostgreSqlValueConverter.ToStored(keyColumns[i], key.ValueAt(i), table.Name);
            prepared.KeyParameters[i].Value = stored is PostgreSqlExistingParameter boundKey ? boundKey.Value : stored;
        }
        if (prepared.KeyParameters.Length > keyColumns.Length)
        {
            var companies = ActiveRenderer.CompanyParameters(keyed!); // Safe: the plan has company parameters only for a keyed table with companies.
            for (var i = 0; i < companies.Length; i++)
                prepared.KeyParameters[keyColumns.Length + i].Value = companies[i];
        }
        if (versionSchema is not null)
            prepared.VersionParameter!.Value = PostgreSqlValueConverter.ToStored(versionSchema, expectedVersion, table.Name);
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
        catch (PostgresException ex) when (PostgreSqlDialect.ValueError(ex, table.Name) is { } valueError)
        {
            throw valueError;
        }
    }

    internal NpgsqlCommand RowCommand(NpgsqlTransaction? transaction, string text)
    {
        var command = Connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = text;
        return command;
    }
}
