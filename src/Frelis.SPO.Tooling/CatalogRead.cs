using System.Data;
using System.Data.Common;

namespace Frelis.SPO.Tooling;

internal static class CatalogRead
{
    internal static T OpenConnection<T>(DbConnection connection) where T : DbConnection
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (connection is not T provider)
            throw new ArgumentException($"A {typeof(T).Name} is required.", nameof(connection));
        if (provider.State != ConnectionState.Open)
            throw new ArgumentException("The catalog connection must be open.", nameof(connection));
        return provider;
    }

    internal static string WithoutPrefix(string name, string? prefix) =>
        !string.IsNullOrEmpty(prefix) && name.StartsWith(prefix, StringComparison.Ordinal) ? name[prefix.Length..] : name;

    internal static async Task<List<T>> QueryAsync<T>(DbConnection connection, DbTransaction transaction, string sql,
        Action<DbCommand> bind, Func<DbDataReader, T> read, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        bind(command);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var rows = new List<T>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            rows.Add(read(reader));
        return rows;
    }

    internal static void Parameter(DbCommand command, string name, object? value, DbType? type = null)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        if (type.HasValue)
            parameter.DbType = type.Value;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }

    internal static string? NullableText(DbDataReader row, int ordinal) => row.IsDBNull(ordinal) ? null : row.GetString(ordinal);
}
