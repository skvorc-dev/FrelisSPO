using Microsoft.Data.Sqlite;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// The retry of reads on SQLite (card P1.F23.6): SQLITE_IOERR is the lost connection.
// One test listens to the spo.retry.attempts meter, which is process-wide, so the class runs beside nothing.
[Collection(ProcessListenerCollection.Name)]
public sealed class RetryTests(SqliteFixture fixture) : Conformance.RetryTests(fixture), IClassFixture<SqliteFixture>
{
    protected override Exception LostConnection() => new SqliteException("disk I/O error", 10);
}
