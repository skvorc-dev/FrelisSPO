using Microsoft.Data.Sqlite;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// The typed transient error on SQLite (card P1.F23.5): SQLITE_IOERR is the lost connection; SQLite has no error that says "never sent".
public sealed class TransientErrorTests(SqliteFixture fixture) : Conformance.TransientErrorTests(fixture), IClassFixture<SqliteFixture>
{
    protected override Exception LostConnection() => new SqliteException("disk I/O error " + Marker, 10);

    protected override Exception LockTimeout() => new SqliteException("database is locked " + Marker, 5);
}
