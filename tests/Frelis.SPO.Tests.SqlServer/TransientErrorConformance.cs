using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// The typed transient error on SQL Server (cards P1.F23.5 and P1.F12.16): error 10054 (connection reset by the peer) is the lost connection,
// 10061 (connection refused) the one where nothing was sent, 1222 the lock timeout.
public sealed class TransientErrorTests(SqlServerFixture fixture) : Conformance.TransientErrorTests(fixture), IClassFixture<SqlServerFixture>
{
    protected override Exception LostConnection() => SqlServerTestErrors.Create(10054);

    protected override Exception? RefusedConnection() => SqlServerTestErrors.Create(10061);

    protected override Exception LockTimeout() => SqlServerTestErrors.Create(1222);
}
