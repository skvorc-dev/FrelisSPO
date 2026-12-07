using Microsoft.Data.Sqlite;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// The retry of a whole commit on SQLite (card P1.F23.6): SQLITE_IOERR is the lost connection; SQLite has no error that says "never sent".
public sealed class CommitRetryTests(SqliteFixture fixture) : Conformance.CommitRetryTests(fixture), IClassFixture<SqliteFixture>
{
    protected override Exception LostConnection() => new SqliteException("disk I/O error " + Marker, 10);
}
