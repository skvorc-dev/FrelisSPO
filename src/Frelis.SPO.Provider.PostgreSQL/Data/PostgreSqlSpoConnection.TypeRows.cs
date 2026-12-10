using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Provider.PostgreSQL.Sql;

namespace Frelis.SPO.Provider.PostgreSQL.Data;

internal sealed partial class PostgreSqlSpoConnection : ITypeRowConnection
{
    // Card P1.F20.7: the lock mode conflicts with itself and with every insert, so two activations add their rows one after the other, and
    // the second sees the first one's rows. The sequence only moves forward: setval runs when the largest id has reached its last value.
    public async ValueTask<bool> PrepareTypeRowAsync(bool async, ISpoTransaction transaction, SchemaTable table, string idColumn, string nameColumn,
        string name, CancellationToken cancellationToken)
    {
        var dialect = PostgreSqlDialect.Instance;
        var quotedTable = dialect.QuoteTable(table.Name);
        var id = dialect.QuoteIdentifier(idColumn);
        using var command = Connection.CreateCommand();
        command.Transaction = ((PostgreSqlSpoTransaction)transaction).Inner;
        command.CommandText = $"LOCK TABLE {quotedTable} IN SHARE ROW EXCLUSIVE MODE";
        if (async)
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        else
            command.ExecuteNonQuery();
        command.CommandText = $"SELECT EXISTS (SELECT 1 FROM {quotedTable} WHERE {dialect.QuoteIdentifier(nameColumn)} = @name)";
        command.Parameters.AddWithValue("@name", name);
        if (true.Equals(async ? await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) : command.ExecuteScalar()))
            return true;
        command.Parameters.Clear();
        command.CommandText = $"""
            SELECT setval(g.s, g.m) FROM (SELECT pg_get_serial_sequence(@table, @column)::regclass AS s, (SELECT max({id}) FROM {quotedTable}) AS m) AS g
            WHERE g.s IS NOT NULL AND g.m > 0 AND g.m >= COALESCE(pg_sequence_last_value(g.s), 0)
            """;
        command.Parameters.AddWithValue("@table", quotedTable);
        command.Parameters.AddWithValue("@column", idColumn);
        if (async)
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        else
            command.ExecuteNonQuery();
        return false;
    }
}
