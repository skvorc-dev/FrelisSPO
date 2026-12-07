using Npgsql;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// The retry of reads on PostgreSQL (card P1.F23.6): an I/O error is the lost connection.
// One test listens to the spo.retry.attempts meter, which is process-wide, so the class runs beside nothing.
[Collection(ProcessListenerCollection.Name)]
public sealed class RetryTests(PostgreSqlFixture fixture) : Conformance.RetryTests(fixture), IClassFixture<PostgreSqlFixture>
{
    protected override Exception LostConnection() => new NpgsqlException("connection lost", new IOException("reset"));
}
