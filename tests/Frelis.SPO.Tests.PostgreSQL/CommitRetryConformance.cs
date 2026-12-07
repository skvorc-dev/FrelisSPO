using System.Net.Sockets;
using Npgsql;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// The retry of a whole commit on PostgreSQL (card P1.F23.6): an I/O error is the lost connection, a socket error the refused one.
public sealed class CommitRetryTests(PostgreSqlFixture fixture) : Conformance.CommitRetryTests(fixture), IClassFixture<PostgreSqlFixture>
{
    protected override Exception LostConnection() => new NpgsqlException("connection lost " + Marker, new IOException("reset " + Marker));

    protected override Exception? RefusedConnection() => new NpgsqlException("refused " + Marker, new SocketException((int)SocketError.ConnectionRefused));
}
