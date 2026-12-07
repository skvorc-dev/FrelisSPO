using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// The retry of reads on SQL Server (card P1.F23.6): error 10054 (connection reset by the peer) is the lost connection.
// One test listens to the spo.retry.attempts meter, which is process-wide, so the class runs beside nothing.
[Collection(ProcessListenerCollection.Name)]
public sealed class RetryTests(SqlServerFixture fixture) : Conformance.RetryTests(fixture), IClassFixture<SqlServerFixture>
{
    protected override Exception LostConnection() => SqlServerTestErrors.Create(10054);
}
