using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// The retry of a whole commit on SQL Server (card P1.F23.6): error 10054 (connection reset by the peer) is the lost connection, 10061 (connection
// refused) the one where nothing was sent.
public sealed class CommitRetryTests(SqlServerFixture fixture) : Conformance.CommitRetryTests(fixture), IClassFixture<SqlServerFixture>
{
    protected override Exception LostConnection() => SqlServerTestErrors.Create(10054);

    protected override Exception? RefusedConnection() => SqlServerTestErrors.Create(10061);
}
