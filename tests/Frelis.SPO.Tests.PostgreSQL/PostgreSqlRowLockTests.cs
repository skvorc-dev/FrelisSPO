using Npgsql;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Provider.PostgreSQL.Data;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

/// <summary>Row locks on a real PostgreSQL (D-86, card P1.F7.3): <c>FOR NO KEY UPDATE</c>, <c>FOR SHARE</c>, <c>NOWAIT</c> and <c>lock_timeout</c>.</summary>
[Collection(LockTestCollection.Name)]
public sealed class PostgreSqlRowLockTests(PostgreSqlFixture fixture) : Conformance.RowLockTests(fixture), IClassFixture<PostgreSqlFixture>
{
    // 55P03 lock_not_available: a lock_timeout that ran out, and NOWAIT on a locked row.
    protected override bool IsProviderLockError(Exception exception) => exception is PostgresException { SqlState: PostgresErrorCodes.LockNotAvailable };

    // pg_settings gives lock_timeout as a number of milliseconds, whatever unit it was set with; 0 is "wait for ever".
    protected override string LockWaitQuery => "SELECT setting::bigint FROM pg_settings WHERE name = 'lock_timeout'";

    protected override string SetSessionLockWait(int milliseconds) =>
        "SET lock_timeout = " + milliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture);

    protected override long LockWaitOf(ISpoObjectSpace space)
    {
        var connection = (PostgreSqlSpoConnection)((SpoObjectSpace)space).RowConnection!; // Safe: the PostgreSQL connection has the typed row path.
        if (connection.CurrentInner is { } transaction)
        {
            using var inside = new NpgsqlCommand(LockWaitQuery, transaction.Connection, transaction);
            return (long)inside.ExecuteScalar()!; // Safe: the setting always exists.
        }
        using var command = new NpgsqlCommand(LockWaitQuery, connection.Raw);
        return (long)command.ExecuteScalar()!; // Safe: the setting always exists.
    }
}
